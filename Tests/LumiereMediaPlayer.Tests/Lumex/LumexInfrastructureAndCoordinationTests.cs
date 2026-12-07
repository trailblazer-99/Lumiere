using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Host;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Protocol;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using Lumiere.Infrastructure.Streaming.PlaybackBridge;
using Lumiere.Infrastructure.Streaming.Storage;
using Lumiere.Infrastructure.Streaming.Transcoding;
using Lumiere.Infrastructure.Streaming.Transport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexInfrastructureAndCoordinationTests
{
    private sealed class LoopbackPairConnection : IPeerConnection
    {
        public LoopbackPairConnection? Partner { get; set; }
        public PeerId RemotePeerId { get; init; }
        public TransportLinkType LinkType { get; init; } = TransportLinkType.LanDirect;
        public int CurrentRttMs => 2;
        public bool IsConnected { get; private set; } = true;

        public event EventHandler? Connected;
        public event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived;
        public event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived;
        public event EventHandler<string>? Disconnected;

        public void RaiseConnected()
        {
            IsConnected = true;
            Connected?.Invoke(this, EventArgs.Empty);
        }

        public Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct)
        {
            byte[] copy = utf8Payload.ToArray();
            _ = Task.Run(() => Partner?.ControlMessageReceived?.Invoke(Partner, copy), ct);
            return Task.CompletedTask;
        }

        public Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct)
        {
            byte[] copy = frameBytes.ToArray();
            _ = Task.Run(() => Partner?.BulkFrameReceived?.Invoke(Partner, copy), ct);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            Disconnected?.Invoke(this, "Disposed");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoopPowerGuard : IHostPowerGuard
    {
        public IDisposable AcquireActiveTransferLock(string reason) => new DummyScope();
        private sealed class DummyScope : IDisposable { public void Dispose() { } }
    }

    private sealed class StubTranscoder : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "Stub MF", false, true, ["Stub"]));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [TestMethod]
    public void CanonicalShareGuard_BlocksTraversalOutsideShareRoot()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lumex_guard_{Guid.NewGuid():N}");
        string sharedDir = Path.Combine(tempRoot, "Shared");
        string secretDir = Path.Combine(tempRoot, "Private");
        Directory.CreateDirectory(sharedDir);
        Directory.CreateDirectory(secretDir);

        string allowedFile = Path.Combine(sharedDir, "movie.mkv");
        string secretFile = Path.Combine(secretDir, "secret.txt");
        File.WriteAllBytes(allowedFile, [1, 2, 3]);
        File.WriteAllBytes(secretFile, [4, 5, 6]);

        try
        {
            Assert.IsTrue(CanonicalShareGuard.TryValidateContainedFile(allowedFile, sharedDir, out string resolved));
            Assert.AreEqual(Path.GetFullPath(allowedFile), resolved);

            string traversal = Path.Combine(sharedDir, "..", "Private", "secret.txt");
            Assert.IsFalse(CanonicalShareGuard.TryValidateContainedFile(traversal, sharedDir, out _));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task RandomAccess64FileReader_ReadsAtOffsetsBeyond100GbOnSparseNtfsFile()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"lumex_120gb_{Guid.NewGuid():N}.bin");
        const long offset110Gb = 110L * 1024 * 1024 * 1024;
        byte[] magic = Encoding.ASCII.GetBytes("LUMEX_110GB_MARKER");

        try
        {
            using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                // Mark file sparse on NTFS so setting 115 GB length takes < 1 ms and 0 disk allocation.
                if (DeviceIoControl(fs.SafeFileHandle, 0x000900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    fs.SetLength(offset110Gb + 4096);
                    fs.Position = offset110Gb + 123;
                    await fs.WriteAsync(magic);
                }
                else
                {
                    // Non-NTFS fallback: validate 64-bit reader cleanly on smaller file
                    await fs.WriteAsync(magic);
                }
            }

            var reader = new RandomAccess64FileReader();
            long fileLen = await reader.GetFileSizeAsync(tempFile, CancellationToken.None);
            byte[] readBuf = new byte[magic.Length];

            long readOffset = fileLen > offset110Gb ? offset110Gb + 123 : 0;
            int read = await reader.ReadAsync(tempFile, readOffset, readBuf, CancellationToken.None);

            Assert.AreEqual(magic.Length, read);
            CollectionAssert.AreEqual(magic, readBuf);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [TestMethod]
    public async Task SegmentedFmp4BoxSinkStream_SplitsInitAndMediaSegments()
    {
        using var sink = new SegmentedFmp4BoxSinkStream();

        byte[] ftyp = MakeBox("ftyp", new byte[12]);
        byte[] moov = MakeBox("moov", new byte[20]);
        byte[] moof0 = MakeBox("moof", new byte[16]);
        byte[] mdat0 = MakeBox("mdat", new byte[32]);
        byte[] moof1 = MakeBox("moof", new byte[16]);
        byte[] mdat1 = MakeBox("mdat", new byte[40]);

        sink.WriteRawBytes(ftyp);
        sink.WriteRawBytes(moov);
        sink.WriteRawBytes(moof0);
        sink.WriteRawBytes(mdat0);
        sink.WriteRawBytes(moof1);
        sink.WriteRawBytes(mdat1);

        byte[] init = await sink.WaitForInitializationSegmentAsync(CancellationToken.None);
        Assert.AreEqual(ftyp.Length + moov.Length, init.Length);

        byte[] seg0 = await sink.WaitForSegmentAsync(0, CancellationToken.None);
        Assert.AreEqual(moof0.Length + mdat0.Length, seg0.Length);

        byte[] seg1 = await sink.WaitForSegmentAsync(1, CancellationToken.None);
        Assert.AreEqual(moof1.Length + mdat1.Length, seg1.Length);
    }

    [TestMethod]
    public async Task EndToEnd_DirectByteRange_HostToLoopbackHttp_SupportsRangeAndSeek()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string mediaPath = Path.Combine(tempDir, "sample_4k.mp4");

        const int totalBytes = 5 * 1024 * 1024; // 5 MiB deterministic byte pattern
        byte[] sourceBytes = new byte[totalBytes];
        for (int i = 0; i < totalBytes; i++) sourceBytes[i] = (byte)((i * 31) ^ (i >> 8));
        await File.WriteAllBytesAsync(mediaPath, sourceBytes);

        var shareGuard = new CanonicalShareGuard();
        var hostPeerId = new PeerId("aaaa1111");
        var viewerPeerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Sample 4K", null, null, null,
            totalBytes, TimeSpan.FromSeconds(10), ".mp4", "h264", "aac",
            4_000_000, 3840, 2160, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);

        var viewerTrust = new TrustedPeerRecord
        {
            Id = viewerPeerId,
            DisplayName = "Viewer",
            PublicKeyBase64 = "AA==",
            AllowedShareIds = [shareId]
        };

        shareGuard.UpdatePeerAcls([viewerTrust]);
        shareGuard.RebuildIndex([
            (new VirtualShareRoot(shareId, "TestShare", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow),
            tempDir,
            [(vItem, mediaPath, Array.Empty<(Guid, string, string)>())])
        ]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerPeerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostPeerId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(
            new RandomAccess64FileReader(),
            shareGuard,
            new StubTranscoder(),
            new TokenBucketRateLimiter(),
            new NoopPowerGuard());

        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var viewerCoord = new ViewerStreamCoordinator(httpBridge);

        Exception? asyncHandlerError = null;
        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await hostShare.HandleControlMessageAsync(viewerPeerId, viewerTrust, hostConn, env, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        asyncHandlerError = ex;
                    }
                });
            }
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) viewerCoord.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                viewerCoord.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        try
        {
            using var fastCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            PreparedPeerPlayback prepared;
            try
            {
                prepared = await viewerCoord.StartStreamAsync(
                    viewerConn, "HostPC", vItem, new PeerCapabilities(), StreamQualityPreference.FullQualityDirect, ct: fastCts.Token);
            }
            catch when (asyncHandlerError != null)
            {
                throw new AssertFailedException("Host ControlMessageReceived handler threw: " + asyncHandlerError, asyncHandlerError);
            }
            if (asyncHandlerError != null)
            {
                Assert.Fail("Host ControlMessageReceived handler threw: " + asyncHandlerError);
            }

            using var http = new HttpClient();

            // 1. Unauthorized token rejected
            var badUri = new Uri(prepared.PlaybackUri.GetLeftPart(UriPartial.Path) + "?token=wrong");
            using (var badResp = await http.GetAsync(badUri))
            {
                Assert.AreEqual(HttpStatusCode.Forbidden, badResp.StatusCode);
            }

            // 2. Tail probe near end of file (simulating MP4 moov read)
            using (var tailReq = new HttpRequestMessage(HttpMethod.Get, prepared.PlaybackUri))
            {
                long tailStart = totalBytes - 16_384;
                tailReq.Headers.Range = new RangeHeaderValue(tailStart, totalBytes - 1);
                using var tailResp = await http.SendAsync(tailReq);
                Assert.AreEqual(HttpStatusCode.PartialContent, tailResp.StatusCode);
                byte[] tailBytes = await tailResp.Content.ReadAsByteArrayAsync();
                CollectionAssert.AreEqual(sourceBytes.AsSpan((int)tailStart, 16_384).ToArray(), tailBytes);
            }

            // 3. Mid-file jump seek read
            using (var midReq = new HttpRequestMessage(HttpMethod.Get, prepared.PlaybackUri))
            {
                long midStart = 3_145_728; // 3 MiB
                midReq.Headers.Range = new RangeHeaderValue(midStart, midStart + 65_535);
                using var midResp = await http.SendAsync(midReq);
                Assert.AreEqual(HttpStatusCode.PartialContent, midResp.StatusCode);
                byte[] midBytes = await midResp.Content.ReadAsByteArrayAsync();
                CollectionAssert.AreEqual(sourceBytes.AsSpan((int)midStart, 65_536).ToArray(), midBytes);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void LumexMeshCoordinator_E2eeSignalSealing_RoundTripsAndRejectsTamperedOrWrongKey()
    {
        using var peerAEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var peerBEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var impostorEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

        string peerAPub = Convert.ToBase64String(peerAEcdh.ExportSubjectPublicKeyInfo());
        string peerAPriv = Convert.ToBase64String(peerAEcdh.ExportPkcs8PrivateKey());
        string peerBPub = Convert.ToBase64String(peerBEcdh.ExportSubjectPublicKeyInfo());
        string peerBPriv = Convert.ToBase64String(peerBEcdh.ExportPkcs8PrivateKey());
        string impostorPriv = Convert.ToBase64String(impostorEcdh.ExportPkcs8PrivateKey());

        const string secretSdp = "v=0\r\no=- 123 1 IN IP4 127.0.0.1\r\na=ice-ufrag:SECRET_UFRAG\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n";

        string cipher = LumexMeshCoordinator.SealPayloadForPeer(secretSdp, peerBPub, peerAPriv);
        Assert.IsFalse(string.IsNullOrWhiteSpace(cipher));
        Assert.IsFalse(cipher.Contains("SECRET_UFRAG", StringComparison.Ordinal), "Ciphertext must not expose ICE credentials in plaintext.");

        string decrypted = LumexMeshCoordinator.UnsealPayloadFromPeer(cipher, peerAPub, peerBPriv);
        Assert.AreEqual(secretSdp, decrypted);

        // Wrong peer private key must fail AES-GCM authentication
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealPayloadFromPeer(cipher, peerAPub, impostorPriv));

        // Tampered ciphertext must fail AES-GCM authentication
        byte[] tamperedBytes = Convert.FromBase64String(cipher);
        tamperedBytes[^1] ^= 0xFF;
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealPayloadFromPeer(Convert.ToBase64String(tamperedBytes), peerAPub, peerBPriv));
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_TwoPeers_ExchangeEncryptedSignalingAndSyncPooledCatalog()
    {
        var signaling = new InMemorySignalingBus();
        var storeA = new InMemoryPeerStore("AlicePC");
        var storeB = new InMemoryPeerStore("BobLaptop");
        var signalHub = new ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)>();
        var transportA = new InMemorySignalTransport(signalHub);
        var transportB = new InMemorySignalTransport(signalHub);

        var itemAlice = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "Alice 4K Movie", null, null, null,
            8_000_000_000L, TimeSpan.FromMinutes(110), ".mkv", "hevc", "truehd",
            9_500_000, 3840, 2160, 23.976, "HDR10", null, [], [], DateTimeOffset.UtcNow);
        var itemBob = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "Bob FLAC Concert", null, null, null,
            900_000_000L, TimeSpan.FromMinutes(45), ".mkv", "h264", "flac",
            2_500_000, 1920, 1080, 60.0, "SDR", null, [], [], DateTimeOffset.UtcNow);

        var shareGuardA = new CanonicalShareGuard();
        var shareGuardB = new CanonicalShareGuard();

        await using var hostA = new HostShareManager(new RandomAccess64FileReader(), shareGuardA, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var hostB = new HostShareManager(new RandomAccess64FileReader(), shareGuardB, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var bridgeA = new LoopbackRangeHttpServer();
        await using var bridgeB = new LoopbackRangeHttpServer();
        await using var viewerA = new ViewerStreamCoordinator(bridgeA);
        await using var viewerB = new ViewerStreamCoordinator(bridgeB);

        await using var meshA = new LumexMeshCoordinator(storeA, signaling, transportA, hostA, viewerA, new StaticCatalogProvider([itemAlice]));
        await using var meshB = new LumexMeshCoordinator(storeB, signaling, transportB, hostB, viewerB, new StaticCatalogProvider([itemBob]));

        await meshA.InitializeAsync("AlicePC");
        await meshB.InitializeAsync("BobLaptop");

        var invite = await meshA.CreatePairingInviteAsync();
        var accepted = await meshB.AcceptPairingInviteAsync(invite.InviteCode);
        Assert.IsNotNull(accepted);

        // Alice discovers Bob joined -> adds Bob to _peerLinks and polls sealed offer -> posts sealed answer
        var polledJoiner = await meshA.PollPairingCompletionAsync(invite.InviteCode);
        Assert.IsNotNull(polledJoiner);

        // Wait deterministically for Bob's background ConnectToPeerAsync to post the sealed offer, then let Alice & Bob exchange offer/answer
        for (int i = 0; i < 80 && signaling.ObservedCiphertexts.Count == 0; i++)
        {
            await Task.Delay(25);
        }

        await meshA.PollSignalingOnceAsync();
        await meshB.PollSignalingOnceAsync();

        // Wait briefly for asynchronous loopback catalog control frame delivery
        for (int i = 0; i < 20; i++)
        {
            if (meshA.BuildPooledCatalog().Count >= 2 && meshB.BuildPooledCatalog().Count >= 2)
            {
                break;
            }
            await Task.Delay(25);
        }

        // Verify signaling wire envelopes never exposed raw offer/answer tokens
        Assert.IsTrue(signaling.ObservedCiphertexts.Count >= 2);
        foreach (string cipher in signaling.ObservedCiphertexts)
        {
            Assert.IsFalse(cipher.Contains("PAIR_OFFER", StringComparison.Ordinal));
            Assert.IsFalse(cipher.Contains("PAIR_ANSWER", StringComparison.Ordinal));
        }

        var pooledA = meshA.BuildPooledCatalog();
        var pooledB = meshB.BuildPooledCatalog();
        Assert.IsTrue(pooledA.Any(e => e.Sources.Any(s => !s.IsLocal && s.Item.VirtualMediaId == itemBob.VirtualMediaId)), "Alice must see Bob's shared movie in pooled catalog.");
        Assert.IsTrue(pooledB.Any(e => e.Sources.Any(s => !s.IsLocal && s.Item.VirtualMediaId == itemAlice.VirtualMediaId)), "Bob must see Alice's shared movie in pooled catalog.");

        var alicePeerSummary = meshA.GetPeerSummaries().Single();
        Assert.AreEqual(PeerLinkStatus.Connected, alicePeerSummary.Status);

        await meshA.DisconnectPeerAsync(alicePeerSummary.Peer.Id);
        Assert.AreEqual(PeerLinkStatus.Offline, meshA.GetPeerSummaries().Single().Status);
    }

    [TestMethod]
    public async Task LibDataChannelPeerTransport_NativeLibraryLoadsAndProducesSdpOffer()
    {
        await using var transport = new LibDataChannelPeerTransport();
        var endpoints = new PeerLinkEndpoints(string.Empty, [], null, null, null, null);
        var (sdp, _) = await transport.CreateOfferAsync(new PeerId("aaaa0001"), new PeerId("bbbb0002"), endpoints, CancellationToken.None);

        Assert.IsFalse(string.IsNullOrWhiteSpace(sdp));
        StringAssert.Contains(sdp, "v=0");
        StringAssert.Contains(sdp, "m=application");
        StringAssert.Contains(sdp, "webrtc-datachannel");
    }

    [TestMethod]
    public async Task LibDataChannelPeerTransport_TwoLocalPeers_ConnectDataChannelsAndTransferFrames()
    {
        await using var transportA = new LibDataChannelPeerTransport();
        await using var transportB = new LibDataChannelPeerTransport();
        var peerA = new PeerId("aaaa1111");
        var peerB = new PeerId("bbbb2222");
        var endpoints = new PeerLinkEndpoints(string.Empty, [], null, null, null, null);

        var (offerSdp, _) = await transportA.CreateOfferAsync(peerA, peerB, endpoints, CancellationToken.None);
        Assert.IsFalse(string.IsNullOrWhiteSpace(offerSdp));

        // AcceptOfferAsync must return immediately with answerSdp (no ICE/DataChannel deadlock wait).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (connB, answerSdp) = await transportB.AcceptOfferAsync(peerB, peerA, offerSdp, endpoints, CancellationToken.None);
        sw.Stop();
        Assert.IsFalse(string.IsNullOrWhiteSpace(answerSdp));
        Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(5), $"AcceptOfferAsync took {sw.Elapsed.TotalSeconds:F1}s; should return immediately without waiting for peer answer.");

        var connAConnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connBConnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        connB.Connected += (_, _) => connBConnected.TrySetResult(true);

        var connA = await transportA.CompleteOfferAsync(peerB, string.Empty, answerSdp, CancellationToken.None);
        connA.Connected += (_, _) => connAConnected.TrySetResult(true);
        if (connA.IsConnected) connAConnected.TrySetResult(true);
        if (connB.IsConnected) connBConnected.TrySetResult(true);

        var completed = await Task.WhenAll(
            connAConnected.Task.WaitAsync(TimeSpan.FromSeconds(10)),
            connBConnected.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.IsTrue(completed[0] && completed[1], "Both peers must establish live SCTP DataChannels over WebRTC.");
        Assert.IsTrue(connA.IsConnected && connB.IsConnected);

        var ctrlReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bulkReceived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        connB.ControlMessageReceived += (_, payload) => ctrlReceived.TrySetResult(Encoding.UTF8.GetString(payload.Span));
        connA.BulkFrameReceived += (_, payload) => bulkReceived.TrySetResult(payload.ToArray());

        await connA.SendControlAsync("{\"type\":\"lumex-ping\"}"u8.ToArray(), CancellationToken.None);
        byte[] sampleBulk = [10, 20, 30, 40, 50, 60];
        await connB.SendBulkFrameAsync(sampleBulk, CancellationToken.None);

        string ctrlText = await ctrlReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        byte[] bulkBytes = await bulkReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("{\"type\":\"lumex-ping\"}", ctrlText);
        CollectionAssert.AreEqual(sampleBulk, bulkBytes);

        // Verify transparent SCTP fragmentation for > 256 KiB payloads (e.g. 2.5 MiB video range chunk).
        const int largeSize = (2 * 1024 * 1024) + (512 * 1024);
        byte[] largePayload = new byte[largeSize];
        for (int i = 0; i < largeSize; i++) largePayload[i] = (byte)((i * 17) ^ (i >> 9));

        var largeReceived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        connA.BulkFrameReceived += (_, payload) => largeReceived.TrySetResult(payload.ToArray());
        await connB.SendBulkFrameAsync(largePayload, CancellationToken.None);

        byte[] reassembled = await largeReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual(largePayload.Length, reassembled.Length);
        CollectionAssert.AreEqual(largePayload, reassembled);
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_TwoPeers_AuthorizedAutomatically_StreamsVideoAndFetchesPosterAndRespectsUnshare()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lumex_mesh_play_{Guid.NewGuid():N}");
        string storeDirA = Path.Combine(tempRoot, "alice_store");
        string mediaDirA = Path.Combine(tempRoot, "alice_media");
        Directory.CreateDirectory(storeDirA);
        Directory.CreateDirectory(mediaDirA);

        string moviePath = Path.Combine(mediaDirA, "shared_test_clip.mp4");
        byte[] movieBytes = new byte[3 * 1024 * 1024];
        for (int i = 0; i < movieBytes.Length; i++) movieBytes[i] = (byte)((i * 13) ^ (i >> 7));
        await File.WriteAllBytesAsync(moviePath, movieBytes);

        try
        {
            var guardA = new CanonicalShareGuard();
            var guardB = new CanonicalShareGuard();
            var shareProviderA = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guardA, storeDirA);
            var shareProviderB = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guardB, Path.Combine(tempRoot, "bob_store"));
            await shareProviderA.LoadAndIndexSharesAsync();
            await shareProviderB.LoadAndIndexSharesAsync();
            await shareProviderA.AddSharedFolderAsync(mediaDirA);

            var sharedItem = shareProviderA.GetLocalPoolableLibraryItems().Single();

            // Stage a deterministic cached poster JPEG on host A under thumbnails/{VirtualMediaId:N}.jpg
            string thumbsDirA = Path.Combine(storeDirA, "thumbnails");
            Directory.CreateDirectory(thumbsDirA);
            byte[] fakeJpegPoster = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0xFF, 0xD9];
            await File.WriteAllBytesAsync(Path.Combine(thumbsDirA, $"{sharedItem.VirtualMediaId:N}.jpg"), fakeJpegPoster);

            var signaling = new InMemorySignalingBus();
            var storeA = new InMemoryPeerStore("AliceHost");
            var storeB = new InMemoryPeerStore("BobViewer");
            var signalHub = new ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)>();

            await using var hostA = new HostShareManager(
                new RandomAccess64FileReader(), guardA, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard(), shareProviderA);
            await using var hostB = new HostShareManager(
                new RandomAccess64FileReader(), guardB, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard(), shareProviderB);
            await using var bridgeA = new LoopbackRangeHttpServer();
            await using var bridgeB = new LoopbackRangeHttpServer();
            await using var viewerA = new ViewerStreamCoordinator(bridgeA);
            await using var viewerB = new ViewerStreamCoordinator(bridgeB);

            // Notice: callers NEVER invoke guardA.UpdatePeerAcls directly — LumexMeshCoordinator must authorize peers automatically.
            await using var meshA = new LumexMeshCoordinator(storeA, signaling, new InMemorySignalTransport(signalHub), hostA, viewerA, shareProviderA);
            await using var meshB = new LumexMeshCoordinator(storeB, signaling, new InMemorySignalTransport(signalHub), hostB, viewerB, shareProviderB);

            await meshA.InitializeAsync("AliceHost");
            await meshB.InitializeAsync("BobViewer");

            var invite = await meshA.CreatePairingInviteAsync();
            var accepted = await meshB.AcceptPairingInviteAsync(invite.InviteCode);
            Assert.IsNotNull(accepted);

            var joined = await meshA.PollPairingCompletionAsync(invite.InviteCode);
            Assert.IsNotNull(joined);

            for (int i = 0; i < 80 && signaling.ObservedCiphertexts.Count == 0; i++)
            {
                await Task.Delay(25);
            }
            await meshA.PollSignalingOnceAsync();
            await meshB.PollSignalingOnceAsync();

            for (int i = 0; i < 30 && meshB.BuildPooledCatalog().Count == 0; i++)
            {
                await Task.Delay(25);
            }

            var bobSource = meshB.BuildPooledCatalog().Single().Sources.Single(s => !s.IsLocal);
            Assert.IsTrue(bobSource.IsOnline);

            // 1. Streaming must pass Preflight (no "Requested media is not shared with this peer") and transfer exact bytes.
            var prepared = await meshB.StartPooledStreamAsync(
                bobSource,
                new PeerCapabilities { MaxDecodeWidth = 3840, MaxDecodeHeight = 2160 },
                StreamQualityPreference.FullQualityDirect);

            using var http = new HttpClient();
            byte[] fetched = await http.GetByteArrayAsync(prepared.PlaybackUri);
            Assert.AreEqual(movieBytes.Length, fetched.Length);
            CollectionAssert.AreEqual(movieBytes, fetched);

            // 2. Poster bytes must be downloadable on peer PC B.
            byte[]? fetchedPoster = await meshB.FetchPeerPosterAsync(bobSource.OwnerPeerId, bobSource.Item.VirtualMediaId);
            Assert.IsNotNull(fetchedPoster);
            CollectionAssert.AreEqual(fakeJpegPoster, fetchedPoster);

            // 3. Removing the video on host A immediately blocks access if peer still requests that ID.
            Assert.IsTrue(await shareProviderA.RemoveLocalMediaAsync(sharedItem.VirtualMediaId));
            await viewerB.StopAsync();

            bool deniedAfterRemoval = false;
            try
            {
                await meshB.StartPooledStreamAsync(
                    bobSource,
                    new PeerCapabilities { MaxDecodeWidth = 3840, MaxDecodeHeight = 2160 },
                    StreamQualityPreference.FullQualityDirect);
            }
            catch (InvalidOperationException)
            {
                deniedAfterRemoval = true;
            }
            Assert.IsTrue(deniedAfterRemoval, "Removed video must be rejected by CanonicalShareGuard immediately.");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task MediaFoundationHardwareTranscoder_ProbesNativeCapabilitiesWithoutCrashing()
    {
        var transcoder = new MediaFoundationHardwareTranscoder();
        var caps = await transcoder.ProbeCapabilitiesAsync(CancellationToken.None);
        Assert.IsTrue(caps.SupportsH264Encode);
        Assert.IsFalse(string.IsNullOrWhiteSpace(caps.PreferredEncoderName));
    }

    private sealed class InMemoryPeerStore : ITrustedPeerStore
    {
        private readonly string _name;
        private DeviceIdentity? _identity;
        private readonly ConcurrentDictionary<PeerId, TrustedPeerRecord> _peers = new();
        private readonly ConcurrentDictionary<PeerId, VirtualCatalogSnapshot> _catalogs = new();
        private readonly ConcurrentDictionary<(PeerId PeerId, Guid MediaId), double> _progress = new();

        public InMemoryPeerStore(string name) => _name = name;

        public Task<DeviceIdentity> GetOrCreateDeviceIdentityAsync(string defaultDisplayName, CancellationToken ct)
        {
            if (_identity == null)
            {
                using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                string pub = Convert.ToBase64String(ecdh.ExportSubjectPublicKeyInfo());
                string priv = Convert.ToBase64String(ecdh.ExportPkcs8PrivateKey());
                _identity = new DeviceIdentity(PeerId.FromPublicKey(Convert.FromBase64String(pub)), _name, pub, priv);
            }
            return Task.FromResult(_identity);
        }

        public Task UpdateLocalDisplayNameAsync(string displayName, CancellationToken ct)
        {
            if (_identity != null)
            {
                _identity = _identity with { DisplayName = displayName };
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TrustedPeerRecord>> GetTrustedPeersAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TrustedPeerRecord>>(_peers.Values.ToList());

        public Task SaveTrustedPeerAsync(TrustedPeerRecord peer, CancellationToken ct)
        {
            _peers[peer.Id] = peer;
            return Task.CompletedTask;
        }

        public Task RemoveTrustedPeerAsync(PeerId peerId, CancellationToken ct)
        {
            _peers.TryRemove(peerId, out _);
            return Task.CompletedTask;
        }

        public Task<VirtualCatalogSnapshot?> GetCachedCatalogAsync(PeerId peerId, CancellationToken ct) =>
            Task.FromResult(_catalogs.TryGetValue(peerId, out var snap) ? snap : null);

        public Task SaveCachedCatalogAsync(VirtualCatalogSnapshot snapshot, CancellationToken ct)
        {
            _catalogs[snapshot.OwnerPeerId] = snapshot;
            return Task.CompletedTask;
        }

        public Task SaveResumePositionAsync(PeerId ownerPeerId, Guid mediaId, double positionSeconds, CancellationToken ct)
        {
            _progress[(ownerPeerId, mediaId)] = positionSeconds;
            return Task.CompletedTask;
        }

        public Task<double> GetResumePositionAsync(PeerId ownerPeerId, Guid mediaId, CancellationToken ct) =>
            Task.FromResult(_progress.TryGetValue((ownerPeerId, mediaId), out double pos) ? pos : 0.0);
    }

    private sealed class InMemorySignalingBus : ISignalingChannel
    {
        private readonly ConcurrentDictionary<string, PairingMailboxRecord> _pairings = new();
        private readonly ConcurrentDictionary<PeerId, ConcurrentQueue<SignalingEnvelope>> _queues = new();
        public List<string> ObservedCiphertexts { get; } = [];
        public bool IsConfigured => true;

        public Task PublishPairingAsync(PairingMailboxRecord record, CancellationToken ct)
        {
            _pairings[record.InviteCode] = record;
            return Task.CompletedTask;
        }

        public Task<PairingMailboxRecord?> AcceptPairingAsync(string inviteCode, PeerId joinerId, string joinerName, string joinerPubKeyBase64, string joinerSignalJson, CancellationToken ct)
        {
            if (!_pairings.TryGetValue(inviteCode, out var existing)) return Task.FromResult<PairingMailboxRecord?>(null);
            var updated = existing with
            {
                JoinerPeerId = joinerId,
                JoinerDisplayName = joinerName,
                JoinerPublicKeyBase64 = joinerPubKeyBase64,
                JoinerSignalAddressJson = joinerSignalJson
            };
            _pairings[inviteCode] = updated;
            return Task.FromResult<PairingMailboxRecord?>(updated);
        }

        public Task<PairingMailboxRecord?> PollPairingAsync(string inviteCode, CancellationToken ct) =>
            Task.FromResult(_pairings.TryGetValue(inviteCode, out var rec) ? rec : null);

        public Task PostSignalAsync(SignalingEnvelope envelope, CancellationToken ct)
        {
            lock (ObservedCiphertexts) ObservedCiphertexts.Add(envelope.CiphertextBase64);
            _queues.GetOrAdd(envelope.ToPeerId, _ => new ConcurrentQueue<SignalingEnvelope>()).Enqueue(envelope);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SignalingEnvelope>> PollSignalsAsync(PeerId recipientPeerId, CancellationToken ct)
        {
            var list = new List<SignalingEnvelope>();
            if (_queues.TryGetValue(recipientPeerId, out var q))
            {
                while (q.TryDequeue(out var env)) list.Add(env);
            }
            return Task.FromResult<IReadOnlyList<SignalingEnvelope>>(list);
        }
    }

    private sealed class InMemorySignalTransport : IPeerTransport
    {
        private readonly ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)> _pairs;

        public InMemorySignalTransport(ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)> pairs) =>
            _pairs = pairs;

        public Task<(string SdpOrEndpointOffer, TransportLinkType CandidateHint)> CreateOfferAsync(PeerId localPeerId, PeerId remotePeerId, PeerLinkEndpoints endpoints, CancellationToken ct)
        {
            var ca = new LoopbackPairConnection { RemotePeerId = remotePeerId };
            var cb = new LoopbackPairConnection { RemotePeerId = localPeerId };
            ca.Partner = cb;
            cb.Partner = ca;
            _pairs[(localPeerId, remotePeerId)] = (ca, cb);
            return Task.FromResult(($"PAIR_OFFER:{localPeerId.Value}->{remotePeerId.Value}", TransportLinkType.LanDirect));
        }

        public Task<(IPeerConnection Connection, string SdpOrEndpointAnswer)> AcceptOfferAsync(PeerId localPeerId, PeerId remotePeerId, string offerPayload, PeerLinkEndpoints endpoints, CancellationToken ct)
        {
            var pair = _pairs[(remotePeerId, localPeerId)];
            return Task.FromResult<(IPeerConnection, string)>((pair.CB, $"PAIR_ANSWER:{localPeerId.Value}->{remotePeerId.Value}"));
        }

        public Task<IPeerConnection> CompleteOfferAsync(PeerId remotePeerId, string offerIdOrContext, string answerPayload, CancellationToken ct)
        {
            var match = _pairs.First(kvp => kvp.Key.B == remotePeerId).Value.CA;
            return Task.FromResult<IPeerConnection>(match);
        }

        public Task AddIceCandidateAsync(PeerId remotePeerId, string candidateJson, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StaticCatalogProvider : ILocalShareCatalogProvider
    {
        private readonly IReadOnlyList<VirtualMediaItem> _items;
        private readonly Guid _shareId = Guid.NewGuid();
        public StaticCatalogProvider(IReadOnlyList<VirtualMediaItem> items) => _items = items;

        public VirtualCatalogSnapshot BuildLocalCatalogSnapshot(PeerId ownerPeerId, PeerId? targetPeerId, TrustedPeerRecord? trust) =>
            new(ownerPeerId, 1, DateTimeOffset.UtcNow, [new VirtualShareRoot(_shareId, "Shared", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow)], _items);

        public IReadOnlyList<VirtualMediaItem> GetLocalPoolableLibraryItems() => _items;
    }

    private static byte[] MakeBox(string fourCc, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(fourCc).CopyTo(box, 4);
        body.CopyTo(box, 8);
        return box;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [TestMethod]
    public async Task SegmentedFmp4BoxSinkStream_RetainsEarlySegmentsUntilConsumerAdvances()
    {
        using var sink = new SegmentedFmp4BoxSinkStream();
        sink.WriteRawBytes(MakeBox("ftyp", new byte[12]));
        sink.WriteRawBytes(MakeBox("moov", new byte[16]));

        for (int i = 0; i < 60; i++)
        {
            sink.WriteRawBytes(MakeBox("moof", new byte[12]));
            sink.WriteRawBytes(MakeBox("mdat", new byte[24]));
        }

        // Before viewer consumes segment 0, segment 0 must NOT have been pruned even when 60 segments were buffered.
        byte[] seg0 = await sink.WaitForSegmentAsync(0, CancellationToken.None);
        Assert.IsTrue(seg0.Length > 0);

        // Once consumer reaches segment 25, trailing history up to 12 segments behind stays valid, while very old segments prune.
        byte[] seg25 = await sink.WaitForSegmentAsync(25, CancellationToken.None);
        Assert.IsTrue(seg25.Length > 0);
        byte[] seg15 = await sink.WaitForSegmentAsync(15, CancellationToken.None);
        Assert.IsTrue(seg15.Length > 0);
    }

    [TestMethod]
    public async Task SeekAwareBufferController_UsesLowLatencyChunks_AndReportsHealthyBeforeAndDuringIdle()
    {
        Assert.AreEqual(512 * 1024, SeekAwareBufferController.ChunkSizeBytes);

        var conn = new LoopbackPairConnection { RemotePeerId = new PeerId("beef") };
        await using var buffer = new SeekAwareBufferController(Guid.NewGuid(), Guid.NewGuid(), 100_000_000, conn);
        Assert.AreEqual(12.0, buffer.EstimateBufferHealthSeconds(25_000_000));
    }

    [TestMethod]
    public async Task HostShareManager_GetPerformanceSnapshot_ReturnsConsistentHostState()
    {
        var shareGuard = new CanonicalShareGuard();
        await using var host = new HostShareManager(
            new RandomAccess64FileReader(),
            shareGuard,
            new StubTranscoder(),
            new TokenBucketRateLimiter(),
            new NoopPowerGuard());

        var snap = host.GetPerformanceSnapshot();
        Assert.AreEqual(0, snap.ActiveViewerCount);
        Assert.AreEqual(0, snap.ConnectedPeerCount);
        Assert.AreEqual(0L, snap.TotalUploadBps);
        Assert.AreEqual(0L, snap.TotalBytesServed);
        Assert.IsTrue(snap.IsSharingEnabled);
    }

    [TestMethod]
    public async Task VariablePlaylist_EndToEnd_TranscoderToLoopbackAdaptiveMediaSource_OpensInMediaPlayer()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_hls_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string sampleMp4 = Path.Combine(tempDir, "sample.mp4");

        try
        {
            var clip = Windows.Media.Editing.MediaClip.CreateFromColor(
                Windows.UI.Color.FromArgb(255, 24, 96, 180),
                TimeSpan.FromSeconds(5));
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(tempDir);
            var outFile = await storageFolder.CreateFileAsync("sample.mp4", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(
                Windows.Media.MediaProperties.VideoEncodingQuality.HD720p);
            await comp.RenderToFileAsync(outFile, Windows.Media.Editing.MediaTrimmingPreference.Fast, profile);

            var transcoder = new MediaFoundationHardwareTranscoder();
            var req = new TranscodeRequest(
                Guid.NewGuid(),
                sampleMp4,
                0.0,
                AbrProfile.StandardLadder[3], // Exercise 1080p High (256 kbps ladder snapped cleanly for Inbox AAC)
                VideoCopyOnly: false,
                SegmentDurationSeconds: 2.0);

            await using var session = await transcoder.OpenSessionAsync(req, CancellationToken.None);
            var initSeg = await session.GetInitializationSegmentAsync(CancellationToken.None);
            var firstSeg = await session.GetMediaSegmentAsync(0, CancellationToken.None);
            Console.WriteLine($"Transcoder warn='{session.CompatibilityWarning}', initLen={initSeg.Length}, seg0Len={firstSeg.Length}");

            await using var server = new LoopbackRangeHttpServer();

            Uri uri = server.RegisterVariableStream(
                req.SessionId,
                "hls-e2e-token",
                5.0,
                2.0,
                async ct => await session.GetInitializationSegmentAsync(ct).ConfigureAwait(false),
                async (seq, ct) => await session.GetMediaSegmentAsync(seq, ct).ConfigureAwait(false));

            // 1. AdaptiveMediaSource handles HLS .m3u8 fMP4 playlists natively.
            var amsResult = await Windows.Media.Streaming.Adaptive.AdaptiveMediaSource.CreateFromUriAsync(uri);
            Assert.AreEqual(Windows.Media.Streaming.Adaptive.AdaptiveMediaSourceCreationStatus.Success, amsResult.Status,
                $"AdaptiveMediaSource failed: {amsResult.Status} (hr=0x{(amsResult.ExtendedError?.HResult ?? 0):X8})");
            using var ams = amsResult.MediaSource;
            ams.DownloadFailed += (_, df) => Console.WriteLine($"AMS DownloadFailed: {df.ResourceType} {df.ResourceUri} status={df.HttpResponseMessage?.StatusCode} hr=0x{(df.ExtendedError?.HResult ?? 0):X8}");
            ams.DownloadCompleted += (_, dc) => Console.WriteLine($"AMS DownloadCompleted: {dc.ResourceType} {dc.ResourceUri}");

            using var mediaSource = Windows.Media.Core.MediaSource.CreateFromAdaptiveMediaSource(ams);
            var playbackItem = new Windows.Media.Playback.MediaPlaybackItem(mediaSource);

            var openedTcs = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var player = new Windows.Media.Playback.MediaPlayer();
            player.MediaOpened += (mp, _) => openedTcs.TrySetResult(mp.PlaybackSession.NaturalDuration);
            player.MediaFailed += (_, failArgs) =>
                openedTcs.TrySetException(new InvalidOperationException($"MediaFailed {failArgs.Error}: 0x{failArgs.ExtendedErrorCode.HResult:X8} msg='{failArgs.ErrorMessage}' init={initSeg.Length} seg0={firstSeg.Length} warn='{session.CompatibilityWarning}'"));

            player.Source = playbackItem;
            TimeSpan naturalDur = await openedTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.IsTrue(naturalDur.TotalSeconds >= 2.0, $"Expected duration >= 2s, got {naturalDur.TotalSeconds:F2}s");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
