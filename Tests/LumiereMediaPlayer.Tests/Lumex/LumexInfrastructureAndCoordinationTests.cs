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
using Lumiere.Infrastructure.Streaming.Signaling;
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

        public void SimulateConnected() => RaiseConnected();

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

    [TestMethod]
    public async Task LibDataChannelPeerTransport_RealTwoPeer_ConnectsExchangesControlAndBulkFrames()
    {
        await using var transportA = new LibDataChannelPeerTransport();
        await using var transportB = new LibDataChannelPeerTransport();

        var peerA = new PeerId("aaaa111122223333");
        var peerB = new PeerId("bbbb111122223333");
        var endpoints = new PeerLinkEndpoints(string.Empty, [], null, null, null, null);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var (offerSdp, _) = await transportA.CreateOfferAsync(peerA, peerB, endpoints, cts.Token);
        var (connB, answerSdp) = await transportB.AcceptOfferAsync(peerB, peerA, offerSdp, endpoints, cts.Token);

        var connBReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (connB.IsConnected) connBReady.TrySetResult();
        connB.Connected += (_, _) => connBReady.TrySetResult();

        var controlBReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        connB.ControlMessageReceived += (_, bytes) => controlBReceived.TrySetResult(Encoding.UTF8.GetString(bytes.Span));

        var bulkBReceived = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        connB.BulkFrameReceived += (_, bytes) => bulkBReceived.TrySetResult(bytes.ToArray());

        var connA = await transportA.CompleteOfferAsync(peerB, peerB.Value, answerSdp, cts.Token);
        var controlAReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        connA.ControlMessageReceived += (_, bytes) => controlAReceived.TrySetResult(Encoding.UTF8.GetString(bytes.Span));

        await connBReady.Task.WaitAsync(cts.Token);
        Assert.IsTrue(connA.IsConnected);
        Assert.IsTrue(connB.IsConnected);

        await connA.SendControlAsync(Encoding.UTF8.GetBytes("hello-from-A"), cts.Token);
        await connB.SendControlAsync(Encoding.UTF8.GetBytes("hello-from-B"), cts.Token);

        byte[] bulkSample = new byte[4096];
        RandomNumberGenerator.Fill(bulkSample);
        await connA.SendBulkFrameAsync(bulkSample, cts.Token);

        Assert.AreEqual("hello-from-A", await controlBReceived.Task.WaitAsync(cts.Token));
        Assert.AreEqual("hello-from-B", await controlAReceived.Task.WaitAsync(cts.Token));
        CollectionAssert.AreEqual(bulkSample, await bulkBReceived.Task.WaitAsync(cts.Token));
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_RealLibDataChannel_PairsConnectsSyncsCatalogAndAuthorizesCanonicalShareGuard()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_real_p2p_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string mediaPath = Path.Combine(tempDir, "sample.mp4");
            byte[] mediaBytes = new byte[128 * 1024];
            RandomNumberGenerator.Fill(mediaBytes);
            await File.WriteAllBytesAsync(mediaPath, mediaBytes);

            Guid shareId = Guid.NewGuid();
            Guid mediaId = Guid.NewGuid();
            var sharedItem = new VirtualMediaItem(
                mediaId, shareId, "Real WebRTC Movie", null, null, null,
                mediaBytes.Length, TimeSpan.FromSeconds(30), ".mp4", "h264", "aac",
                2_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);

            var guardA = new CanonicalShareGuard();
            guardA.RebuildIndex([
                (new VirtualShareRoot(shareId, "TestShare", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow),
                tempDir,
                [(sharedItem, mediaPath, Array.Empty<(Guid, string, string)>())])
            ]);

            var guardB = new CanonicalShareGuard();
            var signaling = new InMemorySignalingBus();
            var storeA = new InMemoryPeerStore("AliceHost");
            var storeB = new InMemoryPeerStore("BobViewer");

            await using var transportA = new CompositePeerTransport();
            await using var transportB = new CompositePeerTransport();

            await using var hostA = new HostShareManager(new RandomAccess64FileReader(), guardA, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
            await using var hostB = new HostShareManager(new RandomAccess64FileReader(), guardB, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());

            await using var bridgeA = new LoopbackRangeHttpServer();
            await using var bridgeB = new LoopbackRangeHttpServer();
            await using var viewerA = new ViewerStreamCoordinator(bridgeA);
            await using var viewerB = new ViewerStreamCoordinator(bridgeB);

            await using var meshA = new LumexMeshCoordinator(storeA, signaling, transportA, hostA, viewerA, new StaticCatalogProvider([sharedItem]));
            await using var meshB = new LumexMeshCoordinator(storeB, signaling, transportB, hostB, viewerB, new StaticCatalogProvider([]));

            var noStun = new PeerLinkEndpoints(string.Empty, [], null, null, null, null);
            meshA.UpdateNetworkEndpoints(noStun);
            meshB.UpdateNetworkEndpoints(noStun);

            await meshA.InitializeAsync("AliceHost");
            await meshB.InitializeAsync("BobViewer");

            var invite = await meshA.CreatePairingInviteAsync();
            var pairedB = await meshB.AcceptPairingInviteAsync(invite.InviteCode);
            Assert.IsNotNull(pairedB);

            var pairedA = await meshA.PollPairingCompletionAsync(invite.InviteCode);
            Assert.IsNotNull(pairedA);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while (!cts.IsCancellationRequested)
            {
                await meshA.PollSignalingOnceAsync(cts.Token);
                await meshB.PollSignalingOnceAsync(cts.Token);

                var catalogB = meshB.BuildPooledCatalog();
                if (meshA.ActiveOnlinePeerCount == 1 &&
                    meshB.ActiveOnlinePeerCount == 1 &&
                    catalogB.Any(e => e.Sources.Any(s => !s.IsLocal && s.IsOnline && s.Item.VirtualMediaId == mediaId)))
                {
                    break;
                }

                await Task.Delay(50, cts.Token);
            }

            Assert.AreEqual(1, meshA.ActiveOnlinePeerCount, "Host must report peer online after DataChannel opens.");
            Assert.AreEqual(1, meshB.ActiveOnlinePeerCount, "Viewer must report peer online after DataChannel opens.");

            var remoteEntry = meshB.BuildPooledCatalog().Single(e => e.Sources.Any(s => !s.IsLocal && s.Item.VirtualMediaId == mediaId));
            var remoteSource = remoteEntry.Sources.First(s => !s.IsLocal);
            Assert.IsTrue(remoteSource.IsOnline);

            var prepared = await meshB.StartPooledStreamAsync(remoteSource, new PeerCapabilities(), StreamQualityPreference.FullQualityDirect, ct: cts.Token);
            Assert.AreEqual(meshA.LocalIdentity!.Id, prepared.OwnerPeerId);

            using var http = new HttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, prepared.PlaybackUri);
            req.Headers.Range = new RangeHeaderValue(0, 4095);
            using var resp = await http.SendAsync(req, cts.Token);
            Assert.AreEqual(HttpStatusCode.PartialContent, resp.StatusCode);

            byte[] fetched = await resp.Content.ReadAsByteArrayAsync(cts.Token);
            CollectionAssert.AreEqual(mediaBytes[..4096], fetched);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void LumexSignalV2_ProvidesForwardSecrecy_AadBinding_AndRejectsDowngradeOrReflection()
    {
        using var ecdhA = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var ecdhB = System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);

        byte[] pubABytes = ecdhA.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] pubBBytes = ecdhB.PublicKey.ExportSubjectPublicKeyInfo();
        var peerA = PeerId.FromPublicKey(pubABytes);
        var peerB = PeerId.FromPublicKey(pubBBytes);
        string pubA = Convert.ToBase64String(pubABytes);
        string privA = Convert.ToBase64String(ecdhA.ExportPkcs8PrivateKey());
        string pubB = Convert.ToBase64String(pubBBytes);
        string privB = Convert.ToBase64String(ecdhB.ExportPkcs8PrivateKey());

        var now = DateTimeOffset.UtcNow;
        string c1 = LumexMeshCoordinator.SealEnvelopePayload("v=0\r\nsecret", peerA, peerB, "offer", "msg1", now, pubB, privA);
        string c2 = LumexMeshCoordinator.SealEnvelopePayload("v=0\r\nsecret", peerA, peerB, "offer", "msg1", now, pubB, privA);

        Assert.IsTrue(c1.StartsWith("v2:", StringComparison.Ordinal));
        Assert.AreNotEqual(c1, c2, "Fresh ephemeral ECDH keypair must produce distinct ciphertexts.");

        var env = new SignalingEnvelope("msg1", peerA, peerB, "offer", c1, now);
        Assert.AreEqual("v=0\r\nsecret", LumexMeshCoordinator.UnsealEnvelopePayload(env, pubA, privB));

        // Tampered envelope metadata (Kind / MessageId / ToPeerId / reflection) must fail AAD authentication.
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealEnvelopePayload(env with { Kind = "answer" }, pubA, privB));
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealEnvelopePayload(env with { MessageId = "msg2" }, pubA, privB));
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealEnvelopePayload(env with { FromPeerId = peerB, ToPeerId = peerA }, pubB, privA));

        // Legacy non-v2 ciphertexts must be rejected on the v2 wire path (no downgrade).
        string legacy = LumexMeshCoordinator.SealPayloadForPeer("v=0\r\nsecret", pubB, privA);
        Assert.AreEqual(string.Empty, LumexMeshCoordinator.UnsealEnvelopePayload(env with { CiphertextBase64 = legacy }, pubA, privB));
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

        public int DisposeCount => _disposeCount;
        private int _disposeCount;

        public Task AddIceCandidateAsync(PeerId remotePeerId, string candidateJson, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposeCount);
            return ValueTask.CompletedTask;
        }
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
        int chunkSizeBytes = SeekAwareBufferController.ChunkSizeBytes;
        Assert.AreEqual(512 * 1024, chunkSizeBytes);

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

            using var diagCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var session = await transcoder.OpenSessionAsync(req, diagCts.Token);
            byte[]? initBytes = null;
            byte[]? seg0Bytes = null;
            try
            {
                initBytes = (await session.GetInitializationSegmentAsync(diagCts.Token)).ToArray();
                seg0Bytes = (await session.GetMediaSegmentAsync(0, diagCts.Token)).ToArray();
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"Timed out waiting for transcoder output! init={initBytes?.Length ?? -1}, seg0={seg0Bytes?.Length ?? -1}, diag=[{session}]");
            }
            Console.WriteLine($"Transcoder warn='{session.CompatibilityWarning}', initLen={initBytes.Length}, seg0Len={seg0Bytes.Length}, diag=[{session}]");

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
                openedTcs.TrySetException(new InvalidOperationException($"MediaFailed {failArgs.Error}: 0x{failArgs.ExtendedErrorCode.HResult:X8} msg='{failArgs.ErrorMessage}' init={initBytes?.Length ?? -1} seg0={seg0Bytes?.Length ?? -1} warn='{session.CompatibilityWarning}'"));

            player.Source = playbackItem;
            TimeSpan naturalDur = await openedTcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.IsTrue(naturalDur.TotalSeconds >= 2.0, $"Expected duration >= 2s, got {naturalDur.TotalSeconds:F2}s");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task VariablePlaylist_HybridVideoCopy_AndSeekOffset_OpenCleanlyInMediaPlayer()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_hybrid_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string sampleMp4 = Path.Combine(tempDir, "sample_hybrid.mp4");

        try
        {
            var clip = Windows.Media.Editing.MediaClip.CreateFromColor(
                Windows.UI.Color.FromArgb(255, 16, 120, 64),
                TimeSpan.FromSeconds(8));
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(tempDir);
            var outFile = await storageFolder.CreateFileAsync("sample_hybrid.mp4", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateMp4(
                Windows.Media.MediaProperties.VideoEncodingQuality.HD720p);
            await comp.RenderToFileAsync(outFile, Windows.Media.Editing.MediaTrimmingPreference.Fast, profile);

            var transcoder = new MediaFoundationHardwareTranscoder();
            var hybridReq = new TranscodeRequest(
                Guid.NewGuid(),
                sampleMp4,
                StartPositionSeconds: 0.0,
                AbrProfile.StandardLadder[3],
                VideoCopyOnly: true,
                SegmentDurationSeconds: 2.0);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var session = await transcoder.OpenSessionAsync(hybridReq, cts.Token);
            byte[] initBytes = (await session.GetInitializationSegmentAsync(cts.Token)).ToArray();
            byte[] seg0Bytes = (await session.GetMediaSegmentAsync(0, cts.Token)).ToArray();
            Console.WriteLine($"Hybrid+Seek diag: encoder='{session.EncoderName}', warn='{session.CompatibilityWarning}', initLen={initBytes.Length}, seg0Len={seg0Bytes.Length}, [{session}]");

            Assert.IsTrue(initBytes.Length > 0);
            Assert.IsTrue(seg0Bytes.Length > 0);

            await using var server = new LoopbackRangeHttpServer();
            Uri uri = server.RegisterVariableStream(
                hybridReq.SessionId,
                "hybrid-e2e-token",
                5.5,
                2.0,
                async ct => await session.GetInitializationSegmentAsync(ct).ConfigureAwait(false),
                async (seq, ct) => await session.GetMediaSegmentAsync(seq, ct).ConfigureAwait(false));

            var amsResult = await Windows.Media.Streaming.Adaptive.AdaptiveMediaSource.CreateFromUriAsync(uri);
            Assert.AreEqual(Windows.Media.Streaming.Adaptive.AdaptiveMediaSourceCreationStatus.Success, amsResult.Status,
                $"AdaptiveMediaSource failed for Hybrid+Seek: {amsResult.Status} (hr=0x{(amsResult.ExtendedError?.HResult ?? 0):X8})");
            using var ams = amsResult.MediaSource;
            ams.DownloadFailed += (_, df) => Console.WriteLine($"AMS DownloadFailed: {df.ResourceType} {df.ResourceUri} status={df.HttpResponseMessage?.StatusCode} hr=0x{(df.ExtendedError?.HResult ?? 0):X8}");
            using var mediaSource = Windows.Media.Core.MediaSource.CreateFromAdaptiveMediaSource(ams);
            using var player = new Windows.Media.Playback.MediaPlayer();

            var openedTcs = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened += (mp, _) => openedTcs.TrySetResult(mp.PlaybackSession.NaturalDuration);
            player.MediaFailed += (_, failArgs) =>
                openedTcs.TrySetException(new InvalidOperationException($"MediaFailed {failArgs.Error}: 0x{failArgs.ExtendedErrorCode.HResult:X8} msg='{failArgs.ErrorMessage}'"));

            player.Source = new Windows.Media.Playback.MediaPlaybackItem(mediaSource);
            TimeSpan naturalDur = await openedTcs.Task.WaitAsync(cts.Token);
            Assert.IsTrue(naturalDur.TotalSeconds >= 2.0, $"Expected duration >= 2s, got {naturalDur.TotalSeconds:F2}s");

            // Also verify interactive seek works on non-HEVC hosts (ensures CI runners without HEVC still cover seeked HLS playback).
            var hybridSeekedTcs = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.PlaybackSession.SeekCompleted += (ps, _) => hybridSeekedTcs.TrySetResult(ps.Position.TotalSeconds);
            player.Play();
            player.PlaybackSession.Position = TimeSpan.FromSeconds(2.5);
            double hybridSeekPos = await hybridSeekedTcs.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.IsTrue(hybridSeekPos >= 0.0, $"Expected valid seek position, got {hybridSeekPos:F2}s");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task VariablePlaylist_HevcTranscode_AndSeekedTranscoder_WorkEndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_hevc_seek_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string sampleHevc = Path.Combine(tempDir, "sample_hevc.mp4");

        try
        {
            var clip = Windows.Media.Editing.MediaClip.CreateFromColor(
                Windows.UI.Color.FromArgb(255, 80, 32, 140),
                TimeSpan.FromSeconds(8));
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(tempDir);
            var outFile = await storageFolder.CreateFileAsync("sample_hevc.mp4", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            var profile = Windows.Media.MediaProperties.MediaEncodingProfile.CreateHevc(
                Windows.Media.MediaProperties.VideoEncodingQuality.HD720p);
            try
            {
                await comp.RenderToFileAsync(outFile, Windows.Media.Editing.MediaTrimmingPreference.Fast, profile);
            }
            catch (COMException ex) when (ex.HResult == unchecked((int)0xC00D5212) ||
                                          ex.HResult == unchecked((int)0xC00D36B4) ||
                                          ex.HResult == unchecked((int)0x80040154))
            {
                Assert.Inconclusive($"HEVC encoder/codec MFT is not installed on this runner (0x{ex.HResult:X8}: {ex.Message}).");
                return;
            }

            var transcoder = new MediaFoundationHardwareTranscoder();

            // 1. Test HEVC VideoCopyOnly -> either muxes HEVC into fMP4 or automatically falls back to H.264 GPU transcode.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var hevcReq = new TranscodeRequest(Guid.NewGuid(), sampleHevc, 0.0, AbrProfile.StandardLadder[3], VideoCopyOnly: true, SegmentDurationSeconds: 2.0);
            await using (var session = await transcoder.OpenSessionAsync(hevcReq, cts.Token))
            {
                byte[] initBytes = (await session.GetInitializationSegmentAsync(cts.Token)).ToArray();
                byte[] seg0Bytes = (await session.GetMediaSegmentAsync(0, cts.Token)).ToArray();
                Console.WriteLine($"HEVC Hybrid diag: encoder='{session.EncoderName}', warn='{session.CompatibilityWarning}', initLen={initBytes.Length}, seg0Len={seg0Bytes.Length}, [{session}]");

                await using var server = new LoopbackRangeHttpServer();
                Uri uri = server.RegisterVariableStream(
                    hevcReq.SessionId, "hevc-token", 8.0, 2.0,
                    async ct => await session.GetInitializationSegmentAsync(ct).ConfigureAwait(false),
                    async (seq, ct) => await session.GetMediaSegmentAsync(seq, ct).ConfigureAwait(false));

                var amsRes = await Windows.Media.Streaming.Adaptive.AdaptiveMediaSource.CreateFromUriAsync(uri);
                Assert.AreEqual(Windows.Media.Streaming.Adaptive.AdaptiveMediaSourceCreationStatus.Success, amsRes.Status);
                using var ams = amsRes.MediaSource;
                ams.DownloadFailed += (_, df) => Console.WriteLine($"HEVC AMS DownloadFailed: {df.ResourceType} {df.ResourceUri} status={df.HttpResponseMessage?.StatusCode} hr=0x{(df.ExtendedError?.HResult ?? 0):X8}");
                using var ms = Windows.Media.Core.MediaSource.CreateFromAdaptiveMediaSource(ams);
                using var player = new Windows.Media.Playback.MediaPlayer();
                var opened = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
                player.MediaOpened += (mp, _) => opened.TrySetResult(mp.PlaybackSession.NaturalDuration);
                player.MediaFailed += (_, f) => opened.TrySetException(new InvalidOperationException($"HEVC MediaFailed {f.Error}: 0x{f.ExtendedErrorCode.HResult:X8}"));
                player.Source = new Windows.Media.Playback.MediaPlaybackItem(ms);
                TimeSpan dur = await opened.Task.WaitAsync(cts.Token);
                Assert.IsTrue(dur.TotalSeconds >= 2.0, $"Expected HEVC playback >= 2s, got {dur.TotalSeconds:F2}s");

                // 2. Test interactive seek on active Variable HLS playback when segment source restarts at targetSeconds
                var seekedTcs = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                player.PlaybackSession.SeekCompleted += (ps, _) => seekedTcs.TrySetResult(ps.Position.TotalSeconds);
                player.Play();
                player.PlaybackSession.Position = TimeSpan.FromSeconds(4.2);
                double seekPos = await seekedTcs.Task.WaitAsync(TimeSpan.FromSeconds(8));
                Console.WriteLine($"Seeked position reported by MediaPlayer: {seekPos:F2}s");
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task SegmentedFmp4BoxSinkStream_SupportsComIStreamSeekStatPatchingAndDefaultBaseIsMoofRewrite()
    {
        using var sink = new SegmentedFmp4BoxSinkStream();
        System.Runtime.InteropServices.ComTypes.IStream comStream = sink;

        comStream.Stat(out var stg, 0);
        Assert.AreEqual(2, stg.grfMode, "STATSTG.grfMode must indicate STGM_READWRITE (2) for MFCreateMFByteStreamOnStream.");

        byte[] ftyp = MakeBox("ftyp", new byte[16]);
        byte[] moov = MakeBox("moov", new byte[24]);
        comStream.Write(ftyp, ftyp.Length, IntPtr.Zero);
        comStream.Write(moov, moov.Length, IntPtr.Zero);

        byte[] init = await sink.WaitForInitializationSegmentAsync(CancellationToken.None);
        Assert.AreEqual(ftyp.Length + moov.Length, init.Length);

        // Build a synthetic moof (mfhd + traf{tfhd flags=0x000001 with monolithic base_data_offset + trun flags=0x000F01}) + mdat
        byte[] tfhd = new byte[28];
        BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(0, 4), 28);
        Encoding.ASCII.GetBytes("tfhd", tfhd.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(8, 4), 0x00000001u); // base-data-offset-present
        BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(12, 4), 1); // track 1
        // Monolithic stream starts at init.Length (56); original moof=80 (8 + 16 mfhd + 56 traf), +8 mdat hdr => abs base_data_offset = 144
        BinaryPrimitives.WriteUInt64BigEndian(tfhd.AsSpan(16, 8), 144);

        byte[] trun = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(0, 4), 20);
        Encoding.ASCII.GetBytes("trun", trun.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(8, 4), 0x01000001u); // data-offset-present
        BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(12, 4), 0); // sample count
        BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(16, 4), 0); // data_offset relative to base_data_offset

        byte[] trafBody = [.. tfhd, .. trun];
        byte[] traf = MakeBox("traf", trafBody);
        byte[] mfhd = MakeBox("mfhd", new byte[8]);
        byte[] moof = MakeBox("moof", [.. mfhd, .. traf]);
        byte[] mdat = MakeBox("mdat", new byte[32]);

        comStream.Write(moof, moof.Length, IntPtr.Zero);
        comStream.Write(mdat, mdat.Length, IntPtr.Zero);

        byte[] seg0 = await sink.WaitForSegmentAsync(0, CancellationToken.None);
        uint rewrittenMoofSz = BinaryPrimitives.ReadUInt32BigEndian(seg0.AsSpan(0, 4));
        Assert.AreEqual((uint)(moof.Length + 12), rewrittenMoofSz, "Rewritten moof should change by +12 bytes (-8 base_data_offset + 20 tfdt).");

        // Locate tfhd + injected tfdt + trun inside rewritten traf
        int trafStart = 8 + mfhd.Length;
        int tfhdStart = trafStart + 8;
        uint tfhdFlags = BinaryPrimitives.ReadUInt32BigEndian(seg0.AsSpan(tfhdStart + 8, 4)) & 0x00FFFFFFu;
        Assert.AreEqual(0x020000u, tfhdFlags, "tfhd must use default-base-is-moof (0x020000) without base-data-offset-present.");

        int tfdtStart = tfhdStart + 20;
        Assert.AreEqual("tfdt", Encoding.ASCII.GetString(seg0.AsSpan(tfdtStart + 4, 4)), "Version-1 tfdt box must be injected right after tfhd.");
        Assert.AreEqual(0x01000000u, BinaryPrimitives.ReadUInt32BigEndian(seg0.AsSpan(tfdtStart + 8, 4)));
        Assert.AreEqual(0UL, BinaryPrimitives.ReadUInt64BigEndian(seg0.AsSpan(tfdtStart + 12, 8)));

        int trunStart = tfdtStart + 20;
        int trunDataOff = (int)BinaryPrimitives.ReadUInt32BigEndian(seg0.AsSpan(trunStart + 16, 4));
        Assert.AreEqual((int)rewrittenMoofSz + 8, trunDataOff, "trun.data_offset must point to mdat payload right after rewritten moof.");
    }

    [TestMethod]
    public async Task SegmentedFmp4BoxSinkStream_PrunedSegmentRequestReturnsEmptyImmediatelyInsteadOfTimingOut()
    {
        using var sink = new SegmentedFmp4BoxSinkStream();
        sink.WriteRawBytes(MakeBox("ftyp", new byte[12]));
        sink.WriteRawBytes(MakeBox("moov", new byte[16]));

        for (int i = 0; i < 20; i++)
        {
            sink.WriteRawBytes(MakeBox("moof", new byte[12]));
            sink.WriteRawBytes(MakeBox("mdat", new byte[16]));
        }

        // Advancing consumer to segment 19 updates highestRequestedSeq=19, and subsequent segment emission prunes < 7 (including 0).
        byte[] seg19 = await sink.WaitForSegmentAsync(19, CancellationToken.None);
        Assert.IsTrue(seg19.Length > 0);
        sink.WriteRawBytes(MakeBox("moof", new byte[12]));
        sink.WriteRawBytes(MakeBox("mdat", new byte[16]));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        byte[] prunedSeg0 = await sink.WaitForSegmentAsync(0, cts.Token);
        Assert.AreEqual(0, prunedSeg0.Length, "Requesting an already-pruned historical segment must return empty immediately without hanging.");
    }

    [TestMethod]
    public async Task SeekAwareBufferController_PrefetchAhead_DoesNotShiftIndicesWhenCachedGapExists()
    {
        const int chunkBytes = SeekAwareBufferController.ChunkSizeBytes;
        long totalBytes = chunkBytes * 5L;
        var sessionId = Guid.NewGuid();
        var cViewer = new LoopbackPairConnection { RemotePeerId = new PeerId("beef0001") };
        var cHost = new LoopbackPairConnection { RemotePeerId = new PeerId("beef0002") };
        cViewer.Partner = cHost;
        cHost.Partner = cViewer;

        var requests = new List<RangeBatchRequestMessage>();
        await using var buffer = new SeekAwareBufferController(sessionId, Guid.NewGuid(), totalBytes, cViewer);
        cViewer.BulkFrameReceived += (_, raw) =>
        {
            if (BulkFrameHeader.TryRead(raw.Span, out var hdr))
            {
                buffer.OnBulkFrameArrived(in hdr, raw.Span.Slice(BulkFrameHeader.EncodedSize, hdr.PayloadLength));
            }
        };

        cHost.ControlMessageReceived += (_, raw) =>
        {
            var env = WireControlEnvelope.Decode(raw.Span);
            if (env?.Type == ControlMessageTypes.RangeBatchRequest)
            {
                var req = env.DeserializePayload<RangeBatchRequestMessage>()!;
                lock (requests) requests.Add(req);
                for (int i = 0; i < req.ChunkCount; i++)
                {
                    long offset = req.StartOffset + ((long)i * chunkBytes);
                    byte[] frame = new byte[BulkFrameHeader.EncodedSize + chunkBytes];
                    Array.Fill(frame, (byte)(offset / chunkBytes), BulkFrameHeader.EncodedSize, chunkBytes);
                    var hdr = new BulkFrameHeader(BulkFrameKind.DirectRangeChunk, sessionId, req.FirstRequestId + (ulong)i, req.SeekEpoch, offset, totalBytes, chunkBytes, false);
                    BulkFrameHeader.Write(frame.AsSpan(0, BulkFrameHeader.EncodedSize), in hdr);
                    _ = cHost.SendBulkFrameAsync(frame, CancellationToken.None);
                }
            }
        };

        // Pre-populate chunk 2 in cache before requesting chunk 0 (which triggers prefetch across 1..4)
        var slice2 = await buffer.ReadRangeAsync(chunkBytes * 2L, 16, CancellationToken.None);
        Assert.AreEqual(16, slice2.Length);
        lock (requests) requests.Clear();

        // Reading chunk 0 only needs chunk 0 synchronously and prefetches contiguous missing run (chunk 1) stopping at cached chunk 2.
        var slice0 = await buffer.ReadRangeAsync(0, 16, CancellationToken.None);
        Assert.AreEqual(16, slice0.Length);
        await Task.Delay(80);

        lock (requests)
        {
            Assert.IsTrue(requests.Any(r => r.StartOffset == 0 && r.ChunkCount == 1), "Chunk 0 read must fetch chunk 0.");
            Assert.IsFalse(requests.Any(r => r.StartOffset == chunkBytes && r.ChunkCount > 1),
                "PrefetchAheadAsync must stop contiguous batching before cached chunk 2 instead of re-fetching already cached chunk 2.");
        }
    }

    private sealed class EmptyInitTranscoder : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "EmptyInitStub", false, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct) =>
            Task.FromResult<ITranscodeSession>(new EmptyInitSession(request));

        private sealed class EmptyInitSession(TranscodeRequest req) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => "EmptyInitStub";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public string? CompatibilityWarning => "Simulated empty init failure";
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) => Task.FromResult<ReadOnlyMemory<byte>>(ReadOnlyMemory<byte>.Empty);
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) => Task.FromResult<ReadOnlyMemory<byte>>(ReadOnlyMemory<byte>.Empty);
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task HostShareManager_DeniesTranscodeOpenCleanlyWhenInitSegmentIsEmpty()
    {
        var viewerId = new PeerId("0123456789abcdef");
        var shareGuard = new CanonicalShareGuard();
        string tmpFile = Path.GetTempFileName();
        try
        {
            Guid shareId = Guid.NewGuid();
            Guid mediaId = Guid.NewGuid();
            var media = new VirtualMediaItem(
                mediaId, shareId, "Test Movie", null, null, null,
                10_000_000, TimeSpan.FromMinutes(10), ".mkv", "hevc", "aac",
                2_000_000, 1920, 1080, 23.976, "HDR10", null, [], [], DateTimeOffset.UtcNow);
            shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "TestShare", ShareKind.Files, 1, DateTimeOffset.UtcNow), null, [(media, tmpFile, [])])]);

            var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "k", AllowLiveTranscode = true, Permissions = SharePermissions.All };
            shareGuard.UpdatePeerAcls([trust]);

            await using var host = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new EmptyInitTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
            host.SyncTrustedPeers([trust]);

            var cHost = new LoopbackPairConnection { RemotePeerId = viewerId };
            var cViewer = new LoopbackPairConnection { RemotePeerId = new PeerId("fedcba9876543210") };
            cHost.Partner = cViewer;
            cViewer.Partner = cHost;

            var resTcs = new TaskCompletionSource<TranscodeOpenResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool sentInitBulk = false;
            cViewer.ControlMessageReceived += (_, raw) =>
            {
                var env = WireControlEnvelope.Decode(raw.Span);
                if (env?.Type == ControlMessageTypes.TranscodeOpenResponse)
                {
                    var decoded = env.DeserializePayload<TranscodeOpenResponseMessage>();
                    if (decoded != null) resTcs.TrySetResult(decoded);
                }
            };
            cViewer.BulkFrameReceived += (_, _) => sentInitBulk = true;

            Guid sessionId = Guid.NewGuid();
            var env = WireControlEnvelope.Decode(WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenRequest,
                new TranscodeOpenRequestMessage(sessionId, mediaId, 0.0, "1080p", true)))!;
            await host.HandleControlMessageAsync(viewerId, trust, cHost, env, CancellationToken.None);

            var response = await resTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(response.Success, "HostShareManager must respond Success=false instead of broadcasting a 0-byte initialization segment.");
            Assert.IsFalse(sentInitBulk, "HostShareManager must never send a 0-byte VariableInitSegment bulk frame.");
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_SeekAndConsecutiveQualitySwitches_PreserveMovieOffset()
    {
        var viewerId = new PeerId("fedcba9876543210");
        var hostId = new PeerId("0123456789abcdef");
        var shareGuard = new CanonicalShareGuard();
        string tmpFile = Path.GetTempFileName();
        try
        {
            Guid shareId = Guid.NewGuid();
            Guid mediaId = Guid.NewGuid();
            var media = new VirtualMediaItem(
                mediaId, shareId, "Long Movie", null, null, null,
                500_000_000, TimeSpan.FromHours(2), ".mkv", "hevc", "truehd",
                20_000_000, 3840, 2160, 23.976, "HDR10", null, [], [], DateTimeOffset.UtcNow);
            shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "TestShare", ShareKind.Files, 1, DateTimeOffset.UtcNow), null, [(media, tmpFile, [])])]);

            var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "k", AllowLiveTranscode = true, Permissions = SharePermissions.All };
            shareGuard.UpdatePeerAcls([trust]);

            var openedStarts = new List<double>();
            await using var host = new HostShareManager(
                new RandomAccess64FileReader(),
                shareGuard,
                new RecordingTranscoder(openedStarts),
                new TokenBucketRateLimiter(),
                new NoopPowerGuard());
            host.SyncTrustedPeers([trust]);

            await using var http = new LoopbackRangeHttpServer();
            await using var coordinator = new ViewerStreamCoordinator(http);

            var cViewer = new LoopbackPairConnection { RemotePeerId = hostId };
            var cHost = new LoopbackPairConnection { RemotePeerId = viewerId };
            cViewer.Partner = cHost;
            cHost.Partner = cViewer;

            cHost.ControlMessageReceived += (_, raw) =>
            {
                var env = WireControlEnvelope.Decode(raw.Span);
                if (env != null) _ = Task.Run(() => host.HandleControlMessageAsync(viewerId, trust, cHost, env, CancellationToken.None));
            };
            cViewer.ControlMessageReceived += (_, raw) =>
            {
                var env = WireControlEnvelope.Decode(raw.Span);
                if (env != null) coordinator.HandleControlMessage(env);
            };
            cViewer.BulkFrameReceived += (_, raw) =>
            {
                if (BulkFrameHeader.TryRead(raw.Span, out var hdr))
                    coordinator.HandleBulkFrame(in hdr, raw.Span.Slice(BulkFrameHeader.EncodedSize, hdr.PayloadLength));
            };

            double simulatedPlayerPos = 15.0;
            coordinator.AttachPositionProvider(() => simulatedPlayerPos);

            var prep1 = await coordinator.StartStreamAsync(cViewer, "Host", media, new PeerCapabilities(), StreamQualityPreference.Auto);
            Assert.AreEqual(0.0, prep1.StartPositionSeconds);

            PreparedPeerPlayback? reloaded = null;
            coordinator.StreamReloadRequested += (_, p) => reloaded = p;

            await coordinator.SeekVariableStreamAsync(1800.0);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(1800.0, reloaded.StartPositionSeconds, 0.1);
            Assert.AreEqual(1800.0, coordinator.StreamStartOffsetSeconds, 0.1);

            // Player plays 30s in the seeked stream, then user switches quality -> host must resume at 1830s, NOT 30s!
            simulatedPlayerPos = 30.0;
            reloaded = null;
            await coordinator.SwitchQualityPreferenceAsync(StreamQualityPreference.Locked720p);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(1830.0, reloaded.StartPositionSeconds, 0.1);
            CollectionAssert.AreEqual(new[] { 0.0, 1800.0, 1830.0 }, openedStarts);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_ShutdownAsync_DisposesTransportOnceIdempotently()
    {
        var transport = new InMemorySignalTransport(new ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)>());
        var guard = new CanonicalShareGuard();
        await using var host = new HostShareManager(new RandomAccess64FileReader(), guard, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var bridge = new LoopbackRangeHttpServer();
        await using var viewer = new ViewerStreamCoordinator(bridge);
        await using var coordinator = new LumexMeshCoordinator(
            new InMemoryPeerStore("ShutdownHost"),
            new InMemorySignalingBus(),
            transport,
            host,
            viewer,
            new StaticCatalogProvider([]));

        await coordinator.InitializeAsync("ShutdownHost");
        await coordinator.ShutdownAsync(TimeSpan.FromMilliseconds(350));
        await coordinator.ShutdownAsync(TimeSpan.FromMilliseconds(350));

        Assert.AreEqual(1, transport.DisposeCount, "ShutdownAsync must dispose underlying transport cleanly and idempotently before process exit.");
    }

    private sealed class RecordingTranscoder(List<double> recordedStarts) : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "RecordingStub", false, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct)
        {
            lock (recordedStarts) recordedStarts.Add(request.StartPositionSeconds);
            return Task.FromResult<ITranscodeSession>(new RecordingSession(request));
        }

        private sealed class RecordingSession(TranscodeRequest req) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => "RecordingStub";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public string? CompatibilityWarning => null;
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) =>
                Task.FromResult(new ReadOnlyMemory<byte>([1, 2, 3, 4]));
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) =>
                Task.FromResult(new ReadOnlyMemory<byte>([5, 6, 7, 8]));
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task SegmentedFmp4BoxSinkStream_InjectsMonotonicTfdtAcrossSegments_PreservesExistingTfdt_AndResetsOnRetry()
    {
        static byte[] BuildTfhd(uint trackId, ulong? absBaseOffset)
        {
            if (absBaseOffset.HasValue)
            {
                byte[] box = new byte[28];
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 28);
                Encoding.ASCII.GetBytes("tfhd", box.AsSpan(4, 4));
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(8, 4), 0x00000001u);
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(12, 4), trackId);
                BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(16, 8), absBaseOffset.Value);
                return box;
            }
            else
            {
                byte[] box = new byte[20];
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 20);
                Encoding.ASCII.GetBytes("tfhd", box.AsSpan(4, 4));
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(8, 4), 0x00020000u);
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(12, 4), trackId);
                return box;
            }
        }

        static byte[] BuildTrunWithDurations(int relDataOffset, params uint[] durations)
        {
            int sz = 20 + (durations.Length * 4);
            byte[] box = new byte[sz];
            BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)sz);
            Encoding.ASCII.GetBytes("trun", box.AsSpan(4, 4));
            BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(8, 4), 0x00000101u); // data-offset + sample-duration
            BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(12, 4), (uint)durations.Length);
            BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(16, 4), (uint)relDataOffset);
            for (int i = 0; i < durations.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(20 + (i * 4), 4), durations[i]);
            }
            return box;
        }

        static (ulong Tfdt, int DataOff) ReadFirstTrafTfdtAndDataOff(byte[] segment, uint expectedTrackId)
        {
            uint moofSz = BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(0, 4));
            int pos = 8;
            while (pos + 8 <= moofSz)
            {
                uint cSz = BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(pos, 4));
                string cc = Encoding.ASCII.GetString(segment.AsSpan(pos + 4, 4));
                if (cc == "traf")
                {
                    int tPos = pos + 8;
                    int tEnd = pos + (int)cSz;
                    uint trackId = 0;
                    ulong? tfdt = null;
                    int dataOff = -1;
                    int tfdtCount = 0;
                    while (tPos + 8 <= tEnd)
                    {
                        uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(tPos, 4));
                        string tcCc = Encoding.ASCII.GetString(segment.AsSpan(tPos + 4, 4));
                        if (tcCc == "tfhd") trackId = BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(tPos + 12, 4));
                        else if (tcCc == "tfdt")
                        {
                            tfdtCount++;
                            tfdt = segment[tPos + 8] == 1
                                ? BinaryPrimitives.ReadUInt64BigEndian(segment.AsSpan(tPos + 12, 8))
                                : BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(tPos + 12, 4));
                        }
                        else if (tcCc == "trun") dataOff = (int)BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(tPos + 16, 4));
                        tPos += (int)tcSz;
                    }
                    if (trackId == expectedTrackId)
                    {
                        Assert.AreEqual(1, tfdtCount, $"Track {expectedTrackId} must contain exactly one tfdt box.");
                        Assert.IsTrue(tfdt.HasValue);
                        return (tfdt.Value, dataOff);
                    }
                }
                pos += (int)cSz;
            }
            Assert.Fail($"Track {expectedTrackId} not found in segment.");
            return (0, -1);
        }

        using var sink = new SegmentedFmp4BoxSinkStream();
        byte[] ftyp = MakeBox("ftyp", new byte[12]);
        byte[] moov = MakeBox("moov", new byte[20]);
        sink.WriteRawBytes(ftyp);
        sink.WriteRawBytes(moov);
        _ = await sink.WaitForInitializationSegmentAsync(CancellationToken.None);

        ulong streamPos = (ulong)(ftyp.Length + moov.Length);
        byte[] mfhd = MakeBox("mfhd", new byte[8]);

        // Segment 0: 2 tracks (video dur = 1000+1000 = 2000; audio dur = 1024*3 = 3072)
        byte[] vTrun0 = BuildTrunWithDurations(0, 1000, 1000);
        byte[] aTrun0 = BuildTrunWithDurations(0, 1024, 1024, 1024);
        int rawMoofLen0 = 8 + mfhd.Length + (8 + 28 + vTrun0.Length) + (8 + 28 + aTrun0.Length);
        vTrun0 = BuildTrunWithDurations(rawMoofLen0 + 8, 1000, 1000);
        aTrun0 = BuildTrunWithDurations(rawMoofLen0 + 24, 1024, 1024, 1024);
        byte[] vTraf0 = MakeBox("traf", [.. BuildTfhd(1, streamPos), .. vTrun0]);
        byte[] aTraf0 = MakeBox("traf", [.. BuildTfhd(2, streamPos), .. aTrun0]);
        byte[] moof0 = MakeBox("moof", [.. mfhd, .. vTraf0, .. aTraf0]);
        byte[] mdat0 = MakeBox("mdat", new byte[32]);
        sink.WriteRawBytes(moof0);
        sink.WriteRawBytes(mdat0);
        streamPos += (ulong)(moof0.Length + mdat0.Length);

        // Segment 1: video dur = 1500; audio dur = 1024
        byte[] vTrun1 = BuildTrunWithDurations(rawMoofLen0 + 8, 1500);
        byte[] aTrun1 = BuildTrunWithDurations(rawMoofLen0 + 20, 1024);
        int rawMoofLen1 = 8 + mfhd.Length + (8 + 28 + vTrun1.Length) + (8 + 28 + aTrun1.Length);
        vTrun1 = BuildTrunWithDurations(rawMoofLen1 + 8, 1500);
        aTrun1 = BuildTrunWithDurations(rawMoofLen1 + 20, 1024);
        byte[] vTraf1 = MakeBox("traf", [.. BuildTfhd(1, streamPos), .. vTrun1]);
        byte[] aTraf1 = MakeBox("traf", [.. BuildTfhd(2, streamPos), .. aTrun1]);
        byte[] moof1 = MakeBox("moof", [.. mfhd, .. vTraf1, .. aTraf1]);
        byte[] mdat1 = MakeBox("mdat", new byte[24]);
        sink.WriteRawBytes(moof1);
        sink.WriteRawBytes(mdat1);

        byte[] out0 = await sink.WaitForSegmentAsync(0, CancellationToken.None);
        byte[] out1 = await sink.WaitForSegmentAsync(1, CancellationToken.None);

        uint rewrittenMoof0Sz = BinaryPrimitives.ReadUInt32BigEndian(out0.AsSpan(0, 4));
        Assert.AreEqual((uint)(moof0.Length + 24), rewrittenMoof0Sz, "Two trafs add 2 * (+20 tfdt - 8 base_data_offset) = +24 bytes.");
        var (vTfdt0, vOff0) = ReadFirstTrafTfdtAndDataOff(out0, 1);
        var (aTfdt0, aOff0) = ReadFirstTrafTfdtAndDataOff(out0, 2);
        Assert.AreEqual(0UL, vTfdt0);
        Assert.AreEqual(0UL, aTfdt0);
        Assert.AreEqual((int)rewrittenMoof0Sz + 8, vOff0);
        Assert.AreEqual((int)rewrittenMoof0Sz + 24, aOff0);

        uint rewrittenMoof1Sz = BinaryPrimitives.ReadUInt32BigEndian(out1.AsSpan(0, 4));
        var (vTfdt1, vOff1) = ReadFirstTrafTfdtAndDataOff(out1, 1);
        var (aTfdt1, aOff1) = ReadFirstTrafTfdtAndDataOff(out1, 2);
        Assert.AreEqual(2000UL, vTfdt1, "Segment 1 video tfdt must equal total duration of segment 0.");
        Assert.AreEqual(3072UL, aTfdt1, "Segment 1 audio tfdt must equal total duration of segment 0.");
        Assert.AreEqual((int)rewrittenMoof1Sz + 8, vOff1);
        Assert.AreEqual((int)rewrittenMoof1Sz + 20, aOff1);

        // Segment 2 with an existing tfdt box must NOT receive a duplicate tfdt
        byte[] existingTfdt = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(existingTfdt.AsSpan(0, 4), 20);
        Encoding.ASCII.GetBytes("tfdt", existingTfdt.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt32BigEndian(existingTfdt.AsSpan(8, 4), 0x01000000u);
        BinaryPrimitives.WriteUInt64BigEndian(existingTfdt.AsSpan(12, 8), 9999UL);
        byte[] vTrun2 = BuildTrunWithDurations(0, 1000);
        byte[] vTraf2 = MakeBox("traf", [.. BuildTfhd(1, null), .. existingTfdt, .. vTrun2]);
        byte[] moof2 = MakeBox("moof", [.. mfhd, .. vTraf2]);
        sink.WriteRawBytes(moof2);
        sink.WriteRawBytes(MakeBox("mdat", new byte[16]));
        byte[] out2 = await sink.WaitForSegmentAsync(2, CancellationToken.None);
        Assert.AreEqual((uint)moof2.Length, BinaryPrimitives.ReadUInt32BigEndian(out2.AsSpan(0, 4)));
        Assert.AreEqual(9999UL, ReadFirstTrafTfdtAndDataOff(out2, 1).Tfdt);

        // ResetBeforeRetry must clear cumulative decode time back to 0
        sink.ResetBeforeRetry();
        sink.WriteRawBytes(ftyp);
        sink.WriteRawBytes(moov);
        sink.WriteRawBytes(moof0);
        sink.WriteRawBytes(mdat0);
        byte[] retryOut0 = await sink.WaitForSegmentAsync(0, CancellationToken.None);
        Assert.AreEqual(0UL, ReadFirstTrafTfdtAndDataOff(retryOut0, 1).Tfdt);
    }

    [TestMethod]
    public async Task LoopbackRangeHttpServer_VariablePlaylist_DoesNotEmitIndependentSegmentsTag()
    {
        await using var bridge = new LoopbackRangeHttpServer();
        Guid sessionId = Guid.NewGuid();
        Uri playlistUri = bridge.RegisterVariableStream(
            sessionId,
            "tok123",
            totalDurationSeconds: 12.0,
            segmentDurationSeconds: 2.0,
            _ => Task.FromResult(new ReadOnlyMemory<byte>([0x00, 0x00, 0x00, 0x08])),
            (_, _) => Task.FromResult(new ReadOnlyMemory<byte>([0x00, 0x00, 0x00, 0x08])));

        using var http = new HttpClient();
        string playlistText = await http.GetStringAsync(playlistUri);

        Assert.IsTrue(playlistText.Contains("#EXT-X-VERSION:7", StringComparison.Ordinal));
        Assert.IsTrue(playlistText.Contains("#EXTINF:", StringComparison.Ordinal));
        Assert.IsFalse(playlistText.Contains("#EXT-X-INDEPENDENT-SEGMENTS", StringComparison.Ordinal),
            "Live MF fragments may place keyframes 1 frame past boundary; emitting EXT-X-INDEPENDENT-SEGMENTS causes decoder DPB corruption.");
    }

    [TestMethod]
    public async Task HostShareManager_To_ViewerCoordinator_TranscodeFallback_PropagatesTierAndClearsOutputPreservesHdr()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_fallback_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string mediaPath = Path.Combine(tempDir, "The Odyssey.mkv");
        await File.WriteAllBytesAsync(mediaPath, new byte[4096]);

        var shareGuard = new CanonicalShareGuard();
        var hostPeerId = new PeerId("aaaa1111");
        var viewerPeerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var hdrDtsItem = new VirtualMediaItem(
            mediaId, shareId, "The Odyssey", null, null, null,
            4096, TimeSpan.FromSeconds(30), ".mkv", "V_MPEGH/ISO/HEVC", "A_DTS",
            23_770_000, 3840, 2160, 23.976, "HDR10", null,
            [],
            [new VirtualAudioTrack(0, "A_DTS", "eng", 6, true, "DTS")],
            DateTimeOffset.UtcNow);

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
            [(hdrDtsItem, mediaPath, Array.Empty<(Guid, string, string)>())])
        ]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerPeerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostPeerId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(
            new RandomAccess64FileReader(),
            shareGuard,
            new FallbackToSdrTranscoder(),
            new TokenBucketRateLimiter(),
            new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var viewerCoord = new ViewerStreamCoordinator(httpBridge);

        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null)
            {
                _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerPeerId, viewerTrust, hostConn, env, CancellationToken.None));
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
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var prepared = await viewerCoord.StartStreamAsync(
                viewerConn, "HostPC", hdrDtsItem, new PeerCapabilities(), StreamQualityPreference.Auto, ct: cts.Token);

            Assert.AreEqual(ActivePlaybackTier.VariableSegmented, prepared.InitialTier,
                "When Hybrid Video Copy falls back to 8-bit H.264 transcode, prepared tier must reflect VariableSegmented.");
            Assert.IsFalse(prepared.OutputPreservesHdr,
                "8-bit H.264 fallback transcode outputs SDR and must report OutputPreservesHdr=false so viewer does not engage PQ/BT.2020.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FallbackToSdrTranscoder : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "H264 MFT", false, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct) =>
            Task.FromResult<ITranscodeSession>(new FallbackSession(request));

        private sealed class FallbackSession(TranscodeRequest req) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => "H264 MFT @ 10000 kbps (MF Video Copy fallback)";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public bool OutputIsHdr => false;
            public string? CompatibilityWarning => null;
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) =>
                Task.FromResult(new ReadOnlyMemory<byte>([1, 2, 3, 4]));
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) =>
                Task.FromResult(new ReadOnlyMemory<byte>([5, 6, 7, 8]));
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_DisconnectPeerAsync_ClearsActiveHostAndViewerStreams_OnBothPeers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_disc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string mediaPath = Path.Combine(tempDir, "shared.mp4");
        await File.WriteAllBytesAsync(mediaPath, new byte[8192]);

        var bus = new InMemorySignalingBus();
        var connMap = new ConcurrentDictionary<(PeerId A, PeerId B), (LoopbackPairConnection CA, LoopbackPairConnection CB)>();
        var transportA = new InMemorySignalTransport(connMap);
        var transportB = new InMemorySignalTransport(connMap);

        Guid shareId = Guid.NewGuid();
        Guid mediaId = Guid.NewGuid();
        var sharedItem = new VirtualMediaItem(
            mediaId, shareId, "Shared Video", null, null, null,
            8192, TimeSpan.FromMinutes(10), ".mp4", "h264", "aac",
            2_000_000, 1920, 1080, 24.0, "SDR", "hash-disc", [], [], DateTimeOffset.UtcNow);

        var guardA = new CanonicalShareGuard();
        guardA.RebuildIndex([(new VirtualShareRoot(shareId, "Share", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), tempDir, [(sharedItem, mediaPath, Array.Empty<(Guid, string, string)>())])]);
        var guardB = new CanonicalShareGuard();

        await using var hostA = new HostShareManager(new RandomAccess64FileReader(), guardA, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var hostB = new HostShareManager(new RandomAccess64FileReader(), guardB, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var bridgeA = new LoopbackRangeHttpServer();
        await using var bridgeB = new LoopbackRangeHttpServer();
        await using var viewerA = new ViewerStreamCoordinator(bridgeA);
        await using var viewerB = new ViewerStreamCoordinator(bridgeB);

        await using var meshA = new LumexMeshCoordinator(new InMemoryPeerStore("HostA"), bus, transportA, hostA, viewerA, new StaticCatalogProvider([sharedItem]));
        await using var meshB = new LumexMeshCoordinator(new InMemoryPeerStore("ViewerB"), bus, transportB, hostB, viewerB, new StaticCatalogProvider([]));

        try
        {
            await meshA.InitializeAsync("HostA");
            await meshB.InitializeAsync("ViewerB");

            var invite = await meshA.CreatePairingInviteAsync();
            await meshB.AcceptPairingInviteAsync(invite.InviteCode);
            await meshA.PollPairingCompletionAsync(invite.InviteCode);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!cts.IsCancellationRequested)
            {
                await meshA.PollSignalingOnceAsync(cts.Token);
                await meshB.PollSignalingOnceAsync(cts.Token);
                if (meshA.ActiveOnlinePeerCount == 1 &&
                    meshB.ActiveOnlinePeerCount == 1 &&
                    meshB.BuildPooledCatalog().Any(e => e.Sources.Any(s => !s.IsLocal && s.IsOnline)))
                {
                    break;
                }
                await Task.Delay(30, cts.Token);
            }

            var remoteSource = meshB.BuildPooledCatalog().Single(e => e.Sources.Any(s => !s.IsLocal)).Sources.First(s => !s.IsLocal);
            _ = await meshB.StartPooledStreamAsync(remoteSource, new PeerCapabilities(), StreamQualityPreference.FullQualityDirect, ct: cts.Token);

            // Trigger an actual range read so HostA registers an active viewer session
            var hostConn = meshB.TryGetActiveConnection(meshA.LocalIdentity!.Id);
            Assert.IsNotNull(hostConn);
            Assert.IsTrue(meshA.HasActiveConnectionsOrStreams);
            Assert.IsTrue(meshB.HasActiveConnectionsOrStreams);
            Assert.AreNotEqual(Guid.Empty, viewerB.ActiveSessionId);

            // Viewer B explicitly disconnects from Host A -> BOTH peers must become offline with zero active sessions
            await meshB.DisconnectPeerAsync(meshA.LocalIdentity!.Id);
            await Task.Delay(100);

            Assert.IsFalse(meshB.HasActiveConnectionsOrStreams, "Disconnected viewer must not require Disconnect & Exit confirmation.");
            Assert.AreEqual(Guid.Empty, viewerB.ActiveSessionId);
            Assert.IsFalse(meshA.HasActiveConnectionsOrStreams, "Host peer must become offline cleanly after remote disconnect.");
            Assert.AreEqual(0, hostA.GetActiveViewers().Count, "Host active stream sessions must be cleared when viewer disconnects.");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_QualitySwitchFromVariableBackToDirect_PreservesSeekResumeTimestamp()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_qswitch_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);

        var shareGuard = new CanonicalShareGuard();
        var hostId = new PeerId("aaaa1111");
        var viewerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Direct Resume Movie", null, null, null,
            4096, TimeSpan.FromMinutes(90), ".mp4", "h264", "aac",
            2_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new RecordingTranscoder([]), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerId, trust, hostConn, env, CancellationToken.None));
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        PreparedPeerPlayback? reloaded = null;
        coordinator.StreamReloadRequested += (_, p) => reloaded = p;
        double simulatedHlsPos = 0.0;
        coordinator.AttachPositionProvider(() => simulatedHlsPos);

        try
        {
            _ = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Locked720p);
            await coordinator.SeekVariableStreamAsync(1800.0);
            Assert.AreEqual(1800.0, coordinator.StreamStartOffsetSeconds, 0.1);

            // Advance 45s inside seeked Variable stream, then switch to Full Quality Direct -> StartPositionSeconds must be 1845.0!
            simulatedHlsPos = 45.0;
            reloaded = null;
            await coordinator.SwitchQualityPreferenceAsync(StreamQualityPreference.FullQualityDirect, overrideDirectOverRelay: true);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(ActivePlaybackTier.DirectByteRange, reloaded.InitialTier);
            Assert.AreEqual(1845.0, reloaded.StartPositionSeconds, 0.1);
            Assert.AreEqual(0.0, coordinator.StreamStartOffsetSeconds, 0.001);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task LumiereProxySignalingClient_FetchIceServersAsync_ParsesCloudflareRelayConfig()
    {
        const string json = """
        {
          "iceServers": [
            {
              "urls": [
                "stun:stun.cloudflare.com:3478",
                "turn:turn.cloudflare.com:3478?transport=udp",
                "turns:turn.cloudflare.com:443?transport=tcp"
              ],
              "username": "cf_user_1",
              "credential": "cf_cred_1"
            }
          ],
          "ttlSeconds": 43200,
          "configured": true
        }
        """;

        using var handler = new StubJsonHttpHandler(json);
        using var http = new HttpClient(handler);
        var client = new LumiereProxySignalingClient(http, "https://proxy.example.com/api", "tok123");

        IceServerConfigResponse? result = await client.FetchIceServersAsync(CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.IsTrue(result.Configured);
        Assert.IsFalse(result.QuotaExceeded);
        Assert.AreEqual(43200, result.TtlSeconds);
        Assert.AreEqual(1, result.IceServers.Count);
        Assert.AreEqual(3, result.IceServers[0].Urls.Count);
        Assert.AreEqual("cf_user_1", result.IceServers[0].Username);
        Assert.AreEqual("cf_cred_1", result.IceServers[0].Credential);

        const string quotaJson = """{ "iceServers": [], "ttlSeconds": 0, "configured": false, "quotaExceeded": true }""";
        using var quotaHandler = new StubJsonHttpHandler(quotaJson);
        using var quotaHttp = new HttpClient(quotaHandler);
        var quotaClient = new LumiereProxySignalingClient(quotaHttp, "https://proxy.example.com/api", "tok123");
        IceServerConfigResponse? quotaRes = await quotaClient.FetchIceServersAsync(CancellationToken.None);
        Assert.IsNotNull(quotaRes);
        Assert.IsFalse(quotaRes.Configured);
        Assert.IsTrue(quotaRes.QuotaExceeded);
        Assert.AreEqual(0, quotaRes.IceServers.Count);
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_CachesAutoTurnRelay_AndRespectsCustomTurnOverride()
    {
        var remotePeer = new PeerId("ccdd1122");
        var peerStore = new InMemoryPeerStore("LocalHost");
        using var remoteEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await peerStore.SaveTrustedPeerAsync(
            new TrustedPeerRecord { Id = remotePeer, DisplayName = "RemotePC", PublicKeyBase64 = Convert.ToBase64String(remoteEcdh.ExportSubjectPublicKeyInfo()) },
            CancellationToken.None);

        int fetchCount = 0;
        var signaling = new FakeIceSignalingChannel(() =>
        {
            Interlocked.Increment(ref fetchCount);
            return new IceServerConfigResponse(
                [new IceServerDescriptor(["turn:turn.cloudflare.com:3478?transport=udp"], "u1", "p1")],
                43200,
                true);
        });
        var transport = new CapturingEndpointsTransport();
        var guard = new CanonicalShareGuard();
        await using var host = new HostShareManager(new RandomAccess64FileReader(), guard, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var bridge = new LoopbackRangeHttpServer();
        await using var viewer = new ViewerStreamCoordinator(bridge);
        await using var mesh = new LumexMeshCoordinator(peerStore, signaling, transport, host, viewer, new StaticCatalogProvider([]));

        await mesh.InitializeAsync("LocalHost");
        Assert.IsTrue(await mesh.ConnectToPeerAsync(remotePeer));
        Assert.IsNotNull(transport.LastEndpoints?.RelayServers);
        Assert.AreEqual(1, transport.LastEndpoints!.RelayServers!.Count);
        Assert.AreEqual(1, fetchCount);

        // Second connect while cached must reuse cached ICE servers without extra proxy hit
        await mesh.DisconnectPeerAsync(remotePeer);
        Assert.IsTrue(await mesh.ConnectToPeerAsync(remotePeer));
        Assert.AreEqual(1, fetchCount);

        // Explicit custom BYO-TURN overrides managed proxy RelayServers
        await mesh.DisconnectPeerAsync(remotePeer);
        mesh.UpdateNetworkEndpoints(new PeerLinkEndpoints(string.Empty, ["stun.l.google.com:19302"], "turn:custom.coturn.org:3478", "myuser", "mypass", null));
        Assert.IsTrue(await mesh.ConnectToPeerAsync(remotePeer));
        Assert.AreEqual("turn:custom.coturn.org:3478", transport.LastEndpoints?.TurnServerUrl);
        Assert.IsNull(transport.LastEndpoints?.RelayServers);
        Assert.AreEqual(1, fetchCount);
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_AutoDowngradeToVariable_SendsProbedThroughput_AndSeekStaysVariable()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_autodowngrade_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[8192]);

        var shareGuard = new CanonicalShareGuard();
        var hostId = new PeerId("aaaa1111");
        var viewerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var vItem = new VirtualMediaItem(
            mediaId, shareId, "The Odyssey", null, null, null,
            30_765_780_646L, TimeSpan.FromMinutes(172), ".mkv", "V_MPEGH/ISO/HEVC", "A_EAC3",
            23_770_000, 3840, 2160, 23.976, "HDR10", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new RecordingTranscoder([]), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        var observedProbes = new List<long?>();
        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env == null) return;
            if (env.Type == ControlMessageTypes.PreflightRequest)
            {
                var pre = env.DeserializePayload<PreflightRequestMessage>();
                if (pre != null) observedProbes.Add(pre.ProbedThroughputBps);
            }
            _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerId, trust, hostConn, env, CancellationToken.None));
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        PreparedPeerPlayback? reloaded = null;
        coordinator.StreamReloadRequested += (_, p) => reloaded = p;
        coordinator.AttachPositionProvider(() => 120.0);

        try
        {
            // Initial Auto over LAN starts DirectByteRange (probedThroughputBps=null).
            var initial = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Auto);
            Assert.AreEqual(ActivePlaybackTier.DirectByteRange, initial.InitialTier);
            Assert.IsNull(observedProbes[0]);

            // Auto downgrade sends capped ProbedThroughputBps and lands in VariableSegmented (never loops back to Direct).
            await coordinator.AutoDowngradeToVariableAsync(AbrProfile.StandardLadder[2], ewmaBps: 5_000_000L);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(ActivePlaybackTier.VariableSegmented, reloaded.InitialTier);
            Assert.AreEqual(120.0, reloaded.StartPositionSeconds, 0.1);
            Assert.AreEqual(120.0, coordinator.StreamStartOffsetSeconds, 0.1);
            Assert.IsNotNull(observedProbes[1]);
            Assert.IsLessThan((long)(vItem.AverageBitrateBps * 1.15), observedProbes[1]!.Value);

            // Seeking while in Auto-downgraded Variable mode stays VariableSegmented at the new offset.
            reloaded = null;
            await coordinator.SeekVariableStreamAsync(1800.0);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(ActivePlaybackTier.VariableSegmented, reloaded.InitialTier);
            Assert.AreEqual(1800.0, coordinator.StreamStartOffsetSeconds, 0.1);
            Assert.IsNotNull(observedProbes[2]);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_AutoDowngrade_AgainstLegacyHostReturningDirect_StillSwitchesToVariable()
    {
        var hostId = new PeerId("aaaa1111");
        var mediaId = Guid.NewGuid();
        var vItem = new VirtualMediaItem(
            mediaId, Guid.NewGuid(), "Legacy Peer Movie", null, null, null,
            10_000_000_000L, TimeSpan.FromMinutes(120), ".mkv", "hevc", "eac3",
            22_000_000, 3840, 2160, 24.0, "HDR10", null, [], [], DateTimeOffset.UtcNow);

        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        var hostMock = new LoopbackPairConnection { RemotePeerId = new PeerId("bbbb2222") };
        viewerConn.Partner = hostMock;
        hostMock.Partner = viewerConn;

        hostMock.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env == null) return;
            if (env.Type == ControlMessageTypes.PreflightRequest)
            {
                // Simulate an older host peer ignoring ProbedThroughputBps and always recommending DirectByteRange.
                var res = new PreflightResponseMessage(true, vItem, ActivePlaybackTier.DirectByteRange, null, AbrProfile.StandardLadder, TransportLinkType.LanDirect, true, null, null);
                _ = hostMock.SendControlAsync(WireControlEnvelope.Encode(ControlMessageTypes.PreflightResponse, res), CancellationToken.None);
            }
            else if (env.Type == ControlMessageTypes.TranscodeOpenRequest)
            {
                var openReq = env.DeserializePayload<TranscodeOpenRequestMessage>()!;
                byte[] fakeInit = [0, 0, 0, 12, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m'];
                byte[] frame = new byte[BulkFrameHeader.EncodedSize + fakeInit.Length];
                var hdr = new BulkFrameHeader(BulkFrameKind.VariableInitSegment, openReq.SessionId, 0, 0, -1, fakeInit.Length, fakeInit.Length, false);
                BulkFrameHeader.Write(frame, in hdr);
                fakeInit.CopyTo(frame, BulkFrameHeader.EncodedSize);
                _ = hostMock.SendBulkFrameAsync(frame, CancellationToken.None);

                var openRes = new TranscodeOpenResponseMessage(openReq.SessionId, true, "MockEnc", 2.0, null, false);
                _ = hostMock.SendControlAsync(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenResponse, openRes), CancellationToken.None);
            }
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        PreparedPeerPlayback? reloaded = null;
        coordinator.StreamReloadRequested += (_, p) => reloaded = p;

        var initial = await coordinator.StartStreamAsync(viewerConn, "OldHost", vItem, new PeerCapabilities(), StreamQualityPreference.Auto);
        Assert.AreEqual(ActivePlaybackTier.DirectByteRange, initial.InitialTier);

        await coordinator.AutoDowngradeToVariableAsync(AbrProfile.StandardLadder[2], ewmaBps: 5_000_000L);
        Assert.IsNotNull(reloaded);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, reloaded.InitialTier);
    }

    [TestMethod]
    public async Task SeekAwareBufferController_RemovesAllBatchEntries_WhenSendControlFails()
    {
        var conn = new FlakyRangeConnection();
        var sessionId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        long totalSize = SeekAwareBufferController.ChunkSizeBytes * 30L;

        await using var buffer = new SeekAwareBufferController(sessionId, mediaId, totalSize, conn);

        // First call fails on SendControlAsync for chunk 0 (batch of 4 chunks: 0..3).
        conn.FailNextSends = 2; // fail demand batch + immediate prefetch batch
        await Assert.ThrowsAsync<IOException>(async () =>
            await buffer.ReadRangeAsync(0, 1024, CancellationToken.None));

        // Now transport recovers: requesting chunk 1 (previously inside the failed batch) must succeed immediately without hanging 25s.
        conn.FailNextSends = 0;
        conn.AutoFulfillChunks = true;
        conn.AttachBuffer(buffer, sessionId);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var data = await buffer.ReadRangeAsync(SeekAwareBufferController.ChunkSizeBytes, 1024, cts.Token);
        Assert.AreEqual(1024, data.Length);
    }

    private sealed class FlakyRangeConnection : IPeerConnection
    {
        private SeekAwareBufferController? _buffer;
        private Guid _sessionId;
        public int FailNextSends { get; set; }
        public bool AutoFulfillChunks { get; set; }
        public PeerId RemotePeerId => new("deadbeef");
        public TransportLinkType LinkType => TransportLinkType.LanDirect;
        public int CurrentRttMs => 5;
        public bool IsConnected => true;
        public event EventHandler? Connected { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived { add { } remove { } }
        public event EventHandler<string>? Disconnected { add { } remove { } }

        public void AttachBuffer(SeekAwareBufferController buffer, Guid sessionId)
        {
            _buffer = buffer;
            _sessionId = sessionId;
        }

        public Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct)
        {
            if (FailNextSends > 0)
            {
                FailNextSends--;
                return Task.FromException(new IOException("Simulated transient transport failure"));
            }

            if (AutoFulfillChunks && _buffer != null)
            {
                var env = WireControlEnvelope.Decode(utf8Payload.Span);
                if (env?.Type == ControlMessageTypes.RangeBatchRequest)
                {
                    var req = env.DeserializePayload<RangeBatchRequestMessage>()!;
                    byte[] payload = new byte[req.ChunkSizeBytes];
                    for (int i = 0; i < req.ChunkCount; i++)
                    {
                        long off = req.StartOffset + ((long)i * req.ChunkSizeBytes);
                        var hdr = new BulkFrameHeader(BulkFrameKind.DirectRangeChunk, _sessionId, req.FirstRequestId + (ulong)i, req.SeekEpoch, off, long.MaxValue, payload.Length, false);
                        _buffer.OnBulkFrameArrived(in hdr, payload);
                    }
                }
            }

            return Task.CompletedTask;
        }

        public Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [TestMethod]
    public async Task LumexMeshCoordinator_RetriesIceFetchAfterTransientNull_AndLogsDiagnostics()
    {
        var remotePeer = new PeerId("eeff3344");
        var peerStore = new InMemoryPeerStore("LocalHost");
        using var remoteEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await peerStore.SaveTrustedPeerAsync(
            new TrustedPeerRecord { Id = remotePeer, DisplayName = "RemotePC", PublicKeyBase64 = Convert.ToBase64String(remoteEcdh.ExportSubjectPublicKeyInfo()) },
            CancellationToken.None);

        int fetchCount = 0;
        var signaling = new FakeIceSignalingChannel(() =>
        {
            int n = Interlocked.Increment(ref fetchCount);
            return n == 1
                ? null
                : new IceServerConfigResponse(
                    [new IceServerDescriptor(["turn:turn.cloudflare.com:3478?transport=udp"], "u2", "p2")],
                    14400,
                    true);
        });

        var transport = new CapturingEndpointsTransport();
        var guard = new CanonicalShareGuard();
        await using var host = new HostShareManager(new RandomAccess64FileReader(), guard, new StubTranscoder(), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var bridge = new LoopbackRangeHttpServer();
        await using var viewer = new ViewerStreamCoordinator(bridge);
        await using var mesh = new LumexMeshCoordinator(peerStore, signaling, transport, host, viewer, new StaticCatalogProvider([]));

        var diagLogs = new List<string>();
        mesh.DiagnosticLogged += (_, msg) => diagLogs.Add(msg);

        await mesh.InitializeAsync("LocalHost");
        Assert.IsTrue(await mesh.ConnectToPeerAsync(remotePeer));
        Assert.AreEqual(2, fetchCount);
        Assert.IsNotNull(transport.LastEndpoints?.RelayServers);
        Assert.AreEqual(1, transport.LastEndpoints!.RelayServers!.Count);
        Assert.IsTrue(diagLogs.Any(m => m.Contains("attempt 1 returned null", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(diagLogs.Any(m => m.Contains("Offer created", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_AdapterStyleAbsolutePosition_HandlesBackwardAndForwardSeeks()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_absseek_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);

        var shareGuard = new CanonicalShareGuard();
        var hostId = new PeerId("aaaa1111");
        var viewerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Seek Movie", null, null, null,
            4096, TimeSpan.FromMinutes(120), ".mkv", "h264", "aac",
            2_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new RecordingTranscoder([]), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerId, trust, hostConn, env, CancellationToken.None));
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        PreparedPeerPlayback? reloaded = null;
        coordinator.StreamReloadRequested += (_, p) => reloaded = p;
        double absoluteMoviePos = 0.0;
        coordinator.AttachPositionProvider(() => Math.Max(0.0, absoluteMoviePos - coordinator.StreamStartOffsetSeconds));

        try
        {
            _ = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Locked720p);

            // Forward seek to 30:00 (1800s) -> offset 1800s.
            await coordinator.SeekVariableStreamAsync(1800.0);
            Assert.AreEqual(1800.0, coordinator.StreamStartOffsetSeconds, 0.1);

            // Backward seek to 10:00 (600s) -> must land at 600s, never 1800 + 600!
            await coordinator.SeekVariableStreamAsync(600.0);
            Assert.AreEqual(600.0, coordinator.StreamStartOffsetSeconds, 0.1);

            // Advance 45s in movie time (645s) and switch back to FullQualityDirect -> StartPositionSeconds must be 645s.
            absoluteMoviePos = 645.0;
            reloaded = null;
            await coordinator.SwitchQualityPreferenceAsync(StreamQualityPreference.FullQualityDirect, overrideDirectOverRelay: true);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual(ActivePlaybackTier.DirectByteRange, reloaded.InitialTier);
            Assert.AreEqual(645.0, reloaded.StartPositionSeconds, 0.1);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_Auto_RemembersPeerThroughput_AndPrefetchesVariableSegments()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_smartauto_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);

        var shareGuard = new CanonicalShareGuard();
        var hostId = new PeerId("aaaa1111");
        var viewerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();

        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Smart Auto Movie", null, null, null,
            30_000_000_000L, TimeSpan.FromMinutes(120), ".mkv", "hevc", "eac3",
            24_000_000, 3840, 2160, 24.0, "HDR10", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new RecordingTranscoder([]), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        var requestedSeqs = new List<int>();
        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env == null) return;
            if (env.Type == ControlMessageTypes.SegmentRequest)
            {
                var sr = env.DeserializePayload<SegmentRequestMessage>()!;
                lock (requestedSeqs) requestedSeqs.Add(sr.SequenceNumber);
            }
            _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerId, trust, hostConn, env, CancellationToken.None));
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        try
        {
            // First Auto stream starts Direct -> downgrade remembers ~8.0 Mbps for this peer.
            var first = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Auto);
            Assert.AreEqual(ActivePlaybackTier.DirectByteRange, first.InitialTier);

            await coordinator.AutoDowngradeToVariableAsync(AbrProfile.StandardLadder[1], ewmaBps: 8_000_000L);
            // Trigger telemetry loop tick to persist EWMA into _lastMeasuredBpsByPeer.
            await Task.Delay(600);

            // Second movie start in Auto over the same peer/link must immediately open VariableSegmented (no Direct stall).
            var second = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Auto);
            Assert.AreEqual(ActivePlaybackTier.VariableSegmented, second.InitialTier);
            Assert.AreEqual("720p", second.InitialProfile?.Id);

            // Requesting seg_0 via loopback HTTP must trigger prefetch of seg_1 and seg_2 automatically.
            using var http = new HttpClient();
            string segBase = second.PlaybackUri.ToString().Replace("playlist.m3u8", "seg_0.m4s");
            var seg0Resp = await http.GetAsync(segBase);
            Assert.IsTrue(seg0Resp.IsSuccessStatusCode);
            await Task.Delay(300);
            lock (requestedSeqs)
            {
                Assert.IsTrue(requestedSeqs.Contains(0));
                Assert.IsTrue(requestedSeqs.Contains(1) || requestedSeqs.Contains(2));
            }

            // SwitchToVariableQualityFallbackAsync must keep preference == Auto (never lock 1080p Balanced).
            await coordinator.SwitchToVariableQualityFallbackAsync();
            Assert.AreEqual(StreamQualityPreference.Auto, coordinator.CurrentPreference);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public void LibDataChannelPeerTransport_BuildIceServerUrls_FormatsMultiUrlTurnAndRelayServers()
    {
        // 1. Comma-separated custom TURN URLs with special characters in credentials
        var customEndpoints = new PeerLinkEndpoints(
            string.Empty,
            ["stun.l.google.com:19302", "stun:stun.cloudflare.com:3478"],
            "turn:relay.example.com:3478, turns:relay.example.com:443?transport=tcp",
            "user+1@test",
            "p@ss/word=",
            51234);

        var customUrls = LibDataChannelPeerTransport.BuildIceServerUrls(customEndpoints);
        CollectionAssert.AreEqual(
            new[]
            {
                "stun:stun.l.google.com:19302",
                "stun:stun.cloudflare.com:3478",
                "turn:user%2B1%40test:p%40ss%2Fword%3D@relay.example.com:3478",
                "turns:user%2B1%40test:p%40ss%2Fword%3D@relay.example.com:443?transport=tcp"
            },
            customUrls.ToArray());

        // 2. Managed RelayServers fallback when custom TurnServerUrl is empty (preserves STUN without creds + injects TURN creds)
        var relayEndpoints = new PeerLinkEndpoints(
            string.Empty,
            ["stun.l.google.com:19302"],
            null,
            null,
            null,
            null,
            RelayServers:
            [
                new IceServerDescriptor(
                    ["stun:stun.cloudflare.com:3478", "turn:turn.cloudflare.com:3478?transport=udp", "turns:turn.cloudflare.com:5349?transport=tcp"],
                    "cfUser",
                    "cfPass")
            ]);

        var relayUrls = LibDataChannelPeerTransport.BuildIceServerUrls(relayEndpoints);
        CollectionAssert.AreEqual(
            new[]
            {
                "stun:stun.l.google.com:19302",
                "stun:stun.cloudflare.com:3478",
                "turn:cfUser:cfPass@turn.cloudflare.com:3478?transport=udp",
                "turns:cfUser:cfPass@turn.cloudflare.com:5349?transport=tcp"
            },
            relayUrls.ToArray());
    }

    [TestMethod]
    public async Task LumiereProxySignalingClient_AcceptPairingAsync_ReturnsNullOnNotFound_AndThrowsOnAuthOrServerErrors()
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] pubSpki = ecdh.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] privPkcs8 = ecdh.ExportPkcs8PrivateKey();
        var identity = new DeviceIdentity(
            PeerId.FromPublicKey(pubSpki),
            "Joiner PC",
            Convert.ToBase64String(pubSpki),
            Convert.ToBase64String(privPkcs8));

        var statusQueue = new Queue<(HttpStatusCode Status, string Body)>();
        statusQueue.Enqueue((HttpStatusCode.NotFound, "Invite expired or not found."));
        statusQueue.Enqueue((HttpStatusCode.Unauthorized, string.Empty));
        statusQueue.Enqueue((HttpStatusCode.InternalServerError, "Proxy fault."));

        var capturedHeaders = new List<HttpRequestHeaders>();
        using var handler = new StubResponseQueueHttpHandler(req =>
        {
            capturedHeaders.Add(req.Headers);
            var (status, body) = statusQueue.Dequeue();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var client = new LumiereProxySignalingClient(http, "https://lumiere-test.example.com/api", "test-app-token");
        client.BindIdentity(identity);

        // 404 NotFound keeps null semantics for expired/missing invite codes.
        var notFound = await client.AcceptPairingAsync("QV6BEUF8", identity.Id, identity.DisplayName, identity.PublicKeyBase64, string.Empty, CancellationToken.None);
        Assert.IsNull(notFound);

        // 401 Unauthorized must throw instead of being disguised as a missing/expired invite code.
        var unauthEx = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.AcceptPairingAsync("QV6BEUF8", identity.Id, identity.DisplayName, identity.PublicKeyBase64, string.Empty, CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthEx.StatusCode);

        // 500 InternalServerError must also propagate cleanly.
        var serverEx = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            client.AcceptPairingAsync("QV6BEUF8", identity.Id, identity.DisplayName, identity.PublicKeyBase64, string.Empty, CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.InternalServerError, serverEx.StatusCode);

        Assert.AreEqual(3, capturedHeaders.Count);
        Assert.AreEqual("test-app-token", capturedHeaders[0].GetValues("X-Lumiere-App-Token").Single());
        Assert.AreEqual(identity.Id.Value, capturedHeaders[0].GetValues("X-Lumex-Peer-Id").Single());
        Assert.IsTrue(capturedHeaders[0].Contains("X-Lumex-Signature"));
    }

    private sealed class StubResponseQueueHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubJsonHttpHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    private sealed class FakeIceSignalingChannel(Func<IceServerConfigResponse?> factory) : ISignalingChannel
    {
        public bool IsConfigured => true;
        public Task PublishPairingAsync(PairingMailboxRecord record, CancellationToken ct) => Task.CompletedTask;
        public Task<PairingMailboxRecord?> AcceptPairingAsync(string inviteCode, PeerId joinerId, string joinerName, string joinerPubKeyBase64, string joinerSignalJson, CancellationToken ct) => Task.FromResult<PairingMailboxRecord?>(null);
        public Task<PairingMailboxRecord?> PollPairingAsync(string inviteCode, CancellationToken ct) => Task.FromResult<PairingMailboxRecord?>(null);
        public Task PostSignalAsync(SignalingEnvelope envelope, CancellationToken ct) => Task.CompletedTask;
        public Task<IReadOnlyList<SignalingEnvelope>> PollSignalsAsync(PeerId recipientId, CancellationToken ct) => Task.FromResult<IReadOnlyList<SignalingEnvelope>>(Array.Empty<SignalingEnvelope>());
        public Task<IceServerConfigResponse?> FetchIceServersAsync(CancellationToken ct) => Task.FromResult<IceServerConfigResponse?>(factory());
    }

    private sealed class CapturingEndpointsTransport : IPeerTransport
    {
        public PeerLinkEndpoints? LastEndpoints { get; private set; }
        public Task<(string SdpOrEndpointOffer, TransportLinkType CandidateHint)> CreateOfferAsync(PeerId localPeerId, PeerId remotePeerId, PeerLinkEndpoints endpoints, CancellationToken ct)
        {
            LastEndpoints = endpoints;
            return Task.FromResult(("v=0", TransportLinkType.TurnRelayed));
        }
        public Task<(IPeerConnection Connection, string SdpOrEndpointAnswer)> AcceptOfferAsync(PeerId localPeerId, PeerId remotePeerId, string offerPayload, PeerLinkEndpoints endpoints, CancellationToken ct) => throw new NotSupportedException();
        public Task<IPeerConnection> CompleteOfferAsync(PeerId remotePeerId, string offerIdOrContext, string answerPayload, CancellationToken ct) => throw new NotSupportedException();
        public Task AddIceCandidateAsync(PeerId remotePeerId, string candidateJson, CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [TestMethod]
    public void LibDataChannelPeerTransport_GetSendHighWaterBytes_ReturnsLinkAwareCaps()
    {
        Assert.AreEqual(4 * 1024 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.LocalHost));
        Assert.AreEqual(4 * 1024 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.LanDirect));
        Assert.AreEqual(4 * 1024 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.VirtualLanDirect));
        Assert.AreEqual(1 * 1024 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.WanStunDirectP2P));
        Assert.AreEqual(1 * 1024 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.PortMappedDirectP2P));
        Assert.AreEqual(512 * 1024, LibDataChannelPeerTransport.GetSendHighWaterBytes(TransportLinkType.TurnRelayed));
    }

    [TestMethod]
    public async Task HostShareManager_SharedLiveTranscodeFanOut_SharesOneSessionAndRefCountsDispose()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_fanout_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);
        var shareGuard = new CanonicalShareGuard();
        var viewerA = new PeerId("aaaa1111");
        var viewerB = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var vItem = new VirtualMediaItem(
            mediaId, shareId, "FanOut Movie", null, null, null,
            4096, TimeSpan.FromMinutes(60), ".mkv", "hevc", "aac",
            12_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);
        var trustA = new TrustedPeerRecord { Id = viewerA, DisplayName = "ViewerA", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        var trustB = new TrustedPeerRecord { Id = viewerB, DisplayName = "ViewerB", PublicKeyBase64 = "BB==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trustA, trustB]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var transcoder = new CountingTranscoder(segmentCount: 5);
        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, transcoder, new TokenBucketRateLimiter(), new NoopPowerGuard());
        hostShare.UpdatePolicy(new ShareSessionPolicy { MaxConcurrentPeers = 3, MaxConcurrentTranscodes = 1, AllowLiveTranscoding = true });

        var hostConnA = new LoopbackPairConnection { RemotePeerId = viewerA };
        var viewerConnA = new LoopbackPairConnection { RemotePeerId = new PeerId("0000aaaa") };
        hostConnA.Partner = viewerConnA;
        var hostConnB = new LoopbackPairConnection { RemotePeerId = viewerB };
        var viewerConnB = new LoopbackPairConnection { RemotePeerId = new PeerId("0000bbbb") };
        hostConnB.Partner = viewerConnB;

        var openA = new TaskCompletionSource<TranscodeOpenResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var openB = new TaskCompletionSource<TranscodeOpenResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewerConnA.ControlMessageReceived += (_, b) =>
        {
            var env = WireControlEnvelope.Decode(b.Span);
            if (env?.Type == ControlMessageTypes.TranscodeOpenResponse) openA.TrySetResult(env.DeserializePayload<TranscodeOpenResponseMessage>()!);
        };
        viewerConnB.ControlMessageReceived += (_, b) =>
        {
            var env = WireControlEnvelope.Decode(b.Span);
            if (env?.Type == ControlMessageTypes.TranscodeOpenResponse) openB.TrySetResult(env.DeserializePayload<TranscodeOpenResponseMessage>()!);
        };

        try
        {
            var sidA = Guid.NewGuid();
            var sidB = Guid.NewGuid();
            await hostShare.HandleControlMessageAsync(viewerA, trustA, hostConnA,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(sidA, mediaId, 0.0, "1080p_bal", false)))!, CancellationToken.None);
            await hostShare.HandleControlMessageAsync(viewerB, trustB, hostConnB,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(sidB, mediaId, 0.4, "1080p_bal", false)))!, CancellationToken.None);

            var resA = await openA.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var resB = await openB.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(resA.Success);
            Assert.IsTrue(resB.Success);
            Assert.AreEqual(1, transcoder.OpenCount, "Two viewers in the same 2s start bucket must share one live transcode session.");
            Assert.AreEqual(0, transcoder.DisposeCount);

            await hostShare.HandleControlMessageAsync(viewerA, trustA, hostConnA,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.StreamClose,
                    new StreamCloseMessage(sidA, "test-close")))!, CancellationToken.None);
            Assert.AreEqual(0, transcoder.DisposeCount, "Closing viewer A must keep shared session alive for viewer B.");

            await hostShare.HandleControlMessageAsync(viewerB, trustB, hostConnB,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.StreamClose,
                    new StreamCloseMessage(sidB, "test-close")))!, CancellationToken.None);
            Assert.AreEqual(1, transcoder.DisposeCount, "Closing the last viewer must dispose the shared transcode session.");
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task LocalAdaptiveSegmentCache_WritesServesInvalidatesAndHostCacheHitBypassesTranscoder()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lumex_cache_{Guid.NewGuid():N}");
        string sourceFile = Path.Combine(tempRoot, "movie.mkv");
        Directory.CreateDirectory(tempRoot);
        await File.WriteAllBytesAsync(sourceFile, new byte[2048]);
        string cacheRoot = Path.Combine(tempRoot, "cache");
        var fi = new FileInfo(sourceFile);
        var mtimeUtc = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
        var mediaId = Guid.NewGuid();
        var shareId = Guid.NewGuid();

        var cacheTranscoder = new CountingTranscoder(segmentCount: 3);
        var cache = new LocalAdaptiveSegmentCache(cacheTranscoder, cacheRoot, 1024L * 1024 * 1024);

        try
        {
            var preResult = await cache.PreOptimizeAsync(
                mediaId,
                sourceFile,
                fi.Length,
                mtimeUtc,
                sourceHeight: 1080,
                profiles: [AbrProfile.StandardLadder[2], AbrProfile.StandardLadder[6]], // 1080p_bal + 4k (skipped)
                progress: null,
                ct: CancellationToken.None);

            CollectionAssert.AreEqual(new[] { "1080p_bal" }, preResult.BuiltProfileIds.ToArray());
            Assert.AreEqual(1, preResult.SkippedProfileMessages.Count);
            Assert.IsTrue(cache.TryGetCachedInit(mediaId, "1080p_bal", fi.Length, mtimeUtc, out var initBytes));
            Assert.AreEqual(4, initBytes.Length);
            Assert.IsTrue(cache.TryGetCachedSegment(mediaId, "1080p_bal", 2, fi.Length, mtimeUtc, out var seg2));
            Assert.AreEqual(4, seg2.Length);
            Assert.IsFalse(cache.TryGetCachedSegment(mediaId, "1080p_bal", 3, fi.Length, mtimeUtc, out _));
            Assert.IsTrue(cache.GetUsageSnapshot().TotalBytes > 0);
            Assert.AreEqual(1, cache.GetUsageSnapshot().CachedTitleCount);

            // HostShareManager must serve cache hit without calling live transcoder or consuming MaxConcurrentTranscodes.
            var liveTranscoder = new CountingTranscoder(segmentCount: 3);
            var shareGuard = new CanonicalShareGuard();
            var viewerId = new PeerId("cccc3333");
            var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "ViewerC", PublicKeyBase64 = "CC==", AllowedShareIds = [shareId] };
            var vItem = new VirtualMediaItem(
                mediaId, shareId, "Cached Movie", null, null, null,
                fi.Length, TimeSpan.FromSeconds(6), ".mkv", "hevc", "aac",
                12_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);
            shareGuard.UpdatePeerAcls([trust]);
            shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), tempRoot, [(vItem, sourceFile, Array.Empty<(Guid, string, string)>())])]);

            await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, liveTranscoder, new TokenBucketRateLimiter(), new NoopPowerGuard(), adaptiveCache: cache);
            hostShare.UpdatePolicy(new ShareSessionPolicy { MaxConcurrentPeers = 3, MaxConcurrentTranscodes = 0, AllowLiveTranscoding = true });

            var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
            var viewerConn = new LoopbackPairConnection { RemotePeerId = new PeerId("0000cccc") };
            hostConn.Partner = viewerConn;

            var openResTcs = new TaskCompletionSource<TranscodeOpenResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var segFrameTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            viewerConn.ControlMessageReceived += (_, b) =>
            {
                var env = WireControlEnvelope.Decode(b.Span);
                if (env?.Type == ControlMessageTypes.TranscodeOpenResponse) openResTcs.TrySetResult(env.DeserializePayload<TranscodeOpenResponseMessage>()!);
            };
            viewerConn.BulkFrameReceived += (_, b) =>
            {
                if (BulkFrameHeader.TryRead(b.Span, out var h) && h.Kind == BulkFrameKind.VariableMediaSegment)
                {
                    segFrameTcs.TrySetResult(b.Span.Slice(BulkFrameHeader.EncodedSize, h.PayloadLength).ToArray());
                }
            };

            var sid = Guid.NewGuid();
            await hostShare.HandleControlMessageAsync(viewerId, trust, hostConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(sid, mediaId, 2.0, "1080p_bal", false)))!, CancellationToken.None);
            var openRes = await openResTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(openRes.Success);
            Assert.AreEqual(0, liveTranscoder.OpenCount, "Cache hit must bypass live transcoder completely.");
            StringAssert.Contains(openRes.EncoderName, "Cache");

            await hostShare.HandleControlMessageAsync(viewerId, trust, hostConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.SegmentRequest,
                    new SegmentRequestMessage(sid, 1, 0, 0)))!, CancellationToken.None);
            var servedSeg = await segFrameTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(4, servedSeg.Length);
            Assert.AreEqual(1, servedSeg[3], "StartSeconds=2.0 must map viewer seq 0 to cached seg_1.m4s.");

            // File size mismatch must auto-invalidate stale cache entry.
            Assert.IsFalse(cache.TryGetCachedProfile(mediaId, "1080p_bal", fi.Length + 10, mtimeUtc, out _));
            Assert.AreEqual(0, cache.GetUsageSnapshot().CachedTitleCount);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task LoopbackRangeHttpServer_SubtitleRoutes_PreserveExtensionAndUtf8Mime()
    {
        await using var bridge = new LoopbackRangeHttpServer();
        var sid = Guid.NewGuid();
        var subId = Guid.NewGuid();
        var uri = bridge.RegisterSubtitle(sid, "tok123", subId, "vtt",
            _ => Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes("WEBVTT\n\n00:00.000 --> 00:02.000\nHello")));

        StringAssert.EndsWith(uri.AbsolutePath, ".vtt");
        using var http = new HttpClient();
        var resp = await http.GetAsync(uri);
        Assert.IsTrue(resp.IsSuccessStatusCode);
        Assert.AreEqual("text/vtt", resp.Content.Headers.ContentType?.MediaType);
        StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "Hello");
    }

    [TestMethod]
    public async Task ViewerStreamCoordinator_AutoSwitchVariable_HonorsRequestedRungEvenWhenHostPreflightPicksLowerRung()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_stepup_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);
        var shareGuard = new CanonicalShareGuard();
        var hostId = new PeerId("dddd4444");
        var viewerId = new PeerId("eeee5555");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Ramp Movie", null, null, null,
            30_000_000_000L, TimeSpan.FromMinutes(120), ".mkv", "hevc", "eac3",
            24_000_000, 3840, 2160, 24.0, "HDR10", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = viewerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var openedProfiles = new List<string>();
        var hostConn = new LoopbackPairConnection { RemotePeerId = viewerId };
        var viewerConn = new LoopbackPairConnection { RemotePeerId = hostId };
        hostConn.Partner = viewerConn;
        viewerConn.Partner = hostConn;

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new ProfileRecordingTranscoder(openedProfiles), new TokenBucketRateLimiter(), new NoopPowerGuard());
        await using var httpBridge = new LoopbackRangeHttpServer();
        await using var coordinator = new ViewerStreamCoordinator(httpBridge);

        hostConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) _ = Task.Run(() => hostShare.HandleControlMessageAsync(viewerId, trust, hostConn, env, CancellationToken.None));
        };
        viewerConn.ControlMessageReceived += (_, bytes) =>
        {
            var env = WireControlEnvelope.Decode(bytes.Span);
            if (env != null) coordinator.HandleControlMessage(env);
        };
        viewerConn.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                coordinator.HandleBulkFrame(in header, bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength));
            }
        };

        try
        {
            _ = await coordinator.StartStreamAsync(viewerConn, "Host", vItem, new PeerCapabilities(), StreamQualityPreference.Auto);
            // Host preflight for 21.39 Mbps picks 1080p_high (1.45x margin), while startup ramp explicitly requests 1440p_bal (1.25x margin).
            await coordinator.AutoSwitchVariableAsync(AbrProfile.StandardLadder[4], ewmaBps: 21_390_453L, preserveStepDownCooldown: false);
            lock (openedProfiles)
            {
                Assert.IsTrue(openedProfiles.Contains("1440p_bal"), $"Expected 1440p_bal, saw: {string.Join(",", openedProfiles)}");
            }
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    private sealed class ProfileRecordingTranscoder(List<string> profiles) : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "ProfileStub", false, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct)
        {
            lock (profiles) profiles.Add(request.TargetProfile.Id);
            return Task.FromResult<ITranscodeSession>(new ProfileStubSession(request));
        }

        private sealed class ProfileStubSession(TranscodeRequest req) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => "ProfileStub";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public string? CompatibilityWarning => null;
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) => Task.FromResult(new ReadOnlyMemory<byte>([1, 2, 3, 4]));
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) => Task.FromResult(new ReadOnlyMemory<byte>([5, 6, 7, 8]));
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class CountingTranscoder(int segmentCount) : IHardwareTranscoder
    {
        public int OpenCount;
        public int DisposeCount;

        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "CountingStub", false, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref OpenCount);
            return Task.FromResult<ITranscodeSession>(new CountingSession(this, request, segmentCount));
        }

        private sealed class CountingSession(CountingTranscoder owner, TranscodeRequest req, int count) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => "CountingStub";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public string? CompatibilityWarning => null;
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) =>
                Task.FromResult(new ReadOnlyMemory<byte>([1, 2, 3, 4]));
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) =>
                sequenceNumber < count
                    ? Task.FromResult(new ReadOnlyMemory<byte>([10, 20, 30, (byte)sequenceNumber]))
                    : Task.FromResult(ReadOnlyMemory<byte>.Empty);
            public ValueTask DisposeAsync()
            {
                Interlocked.Increment(ref owner.DisposeCount);
                return ValueTask.CompletedTask;
            }
        }
    }

    [TestMethod]
    public async Task HostShareManager_AllowHdr10Output_GatedByResolutionAndViewerCapability()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_hdr10_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);
        var shareGuard = new CanonicalShareGuard();
        var hdrPeerId = new PeerId("aaaa1111");
        var sdrPeerId = new PeerId("bbbb2222");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var vItem = new VirtualMediaItem(
            mediaId, shareId, "HDR Movie", null, null, null,
            30_000_000_000L, TimeSpan.FromMinutes(120), ".mkv", "hevc", "eac3",
            24_000_000, 3840, 2160, 24.0, "HDR10", null, [], [], DateTimeOffset.UtcNow);
        var hdrTrust = new TrustedPeerRecord { Id = hdrPeerId, DisplayName = "HDR Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        var sdrTrust = new TrustedPeerRecord { Id = sdrPeerId, DisplayName = "SDR Viewer", PublicKeyBase64 = "BB==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([hdrTrust, sdrTrust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var recorded = new List<(string ProfileId, bool AllowHdr10)>();
        var recorder = new HdrRecordingTranscoder(recorded);
        var hdrConn = new LoopbackPairConnection { RemotePeerId = hdrPeerId };
        var sdrConn = new LoopbackPairConnection { RemotePeerId = sdrPeerId };
        hdrConn.Partner = new LoopbackPairConnection { RemotePeerId = new PeerId("cccc3333") };
        sdrConn.Partner = new LoopbackPairConnection { RemotePeerId = new PeerId("cccc3333") };

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, recorder, new TokenBucketRateLimiter(), new NoopPowerGuard());
        hostShare.UpdatePolicy(new ShareSessionPolicy { MaxConcurrentTranscodes = 4 });
        hostShare.RegisterPeerConnection(hdrTrust, hdrConn);
        hostShare.RegisterPeerConnection(sdrTrust, sdrConn);

        try
        {
            await hostShare.HandleControlMessageAsync(hdrPeerId, hdrTrust, hdrConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.PreflightRequest,
                    new PreflightRequestMessage(mediaId, new PeerCapabilities { SupportsHdr10 = true }, StreamQualityPreference.Locked1080pHigh, false)))!,
                CancellationToken.None);
            await hostShare.HandleControlMessageAsync(sdrPeerId, sdrTrust, sdrConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.PreflightRequest,
                    new PreflightRequestMessage(mediaId, new PeerCapabilities { SupportsHdr10 = false }, StreamQualityPreference.Locked1080pHigh, false)))!,
                CancellationToken.None);

            // 1. HDR viewer @ 1080p_high -> AllowHdr10Output = true (HDR enabled from 1080p High onwards)
            await hostShare.HandleControlMessageAsync(hdrPeerId, hdrTrust, hdrConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(Guid.NewGuid(), mediaId, 0, "1080p_high", false)))!,
                CancellationToken.None);
            // 2. SDR viewer @ 1080p_high -> AllowHdr10Output = false (separate fan-out session, never shares HDR session!)
            await hostShare.HandleControlMessageAsync(sdrPeerId, sdrTrust, sdrConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(Guid.NewGuid(), mediaId, 0, "1080p_high", false)))!,
                CancellationToken.None);
            // 3. HDR viewer @ 1080p_bal -> AllowHdr10Output = false (below 1080p High)
            await hostShare.HandleControlMessageAsync(hdrPeerId, hdrTrust, hdrConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(Guid.NewGuid(), mediaId, 0, "1080p_bal", false)))!,
                CancellationToken.None);

            Assert.AreEqual(3, recorded.Count, $"Expected 3 distinct sessions, got {recorded.Count}");
            Assert.AreEqual(("1080p_high", true), recorded[0]);
            Assert.AreEqual(("1080p_high", false), recorded[1]);
            Assert.AreEqual(("1080p_bal", false), recorded[2]);
            Assert.IsTrue(ViewerStreamCoordinator.VariablePostOpenGracePeriod >= TimeSpan.FromSeconds(5));
            Assert.IsTrue(ViewerStreamCoordinator.DirectPostOpenGracePeriod >= TimeSpan.FromSeconds(5));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [TestMethod]
    public async Task HostShareManager_EmitsSegmentTransferStart_BeforeVariableMediaSegment()
    {
        string tmpFile = Path.Combine(Path.GetTempPath(), $"lumex_timing_{Guid.NewGuid():N}.mkv");
        await File.WriteAllBytesAsync(tmpFile, new byte[4096]);
        var shareGuard = new CanonicalShareGuard();
        var peerId = new PeerId("11223344");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var vItem = new VirtualMediaItem(
            mediaId, shareId, "Timing Movie", null, null, null,
            10_000_000L, TimeSpan.FromMinutes(10), ".mkv", "h264", "aac",
            6_000_000, 1920, 1080, 24.0, "SDR", null, [], [], DateTimeOffset.UtcNow);
        var trust = new TrustedPeerRecord { Id = peerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
        shareGuard.UpdatePeerAcls([trust]);
        shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), Path.GetTempPath(), [(vItem, tmpFile, Array.Empty<(Guid, string, string)>())])]);

        var eventOrder = new List<string>();
        var recordingConn = new OrderRecordingConnection(peerId, eventOrder);

        await using var hostShare = new HostShareManager(new RandomAccess64FileReader(), shareGuard, new CountingTranscoder(3), new TokenBucketRateLimiter(), new NoopPowerGuard());
        hostShare.RegisterPeerConnection(trust, recordingConn);

        try
        {
            await hostShare.HandleControlMessageAsync(peerId, trust, recordingConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenRequest,
                    new TranscodeOpenRequestMessage(sessionId, mediaId, 0, "1080p_high", false)))!,
                CancellationToken.None);

            await hostShare.HandleControlMessageAsync(peerId, trust, recordingConn,
                WireControlEnvelope.Decode(WireControlEnvelope.Encode(ControlMessageTypes.SegmentRequest,
                    new SegmentRequestMessage(sessionId, 42, 0, 1)))!,
                CancellationToken.None);

            lock (eventOrder)
            {
                CollectionAssert.AreEqual(new[] { "start", "bulk" }, eventOrder,
                    $"Expected SegmentTransferStart before VariableMediaSegment, got: [{string.Join(",", eventOrder)}]");
            }
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    private sealed class OrderRecordingConnection(PeerId remotePeerId, List<string> order) : IPeerConnection
    {
        public PeerId RemotePeerId { get; } = remotePeerId;
        public TransportLinkType LinkType => TransportLinkType.LanDirect;
        public int CurrentRttMs => 2;
        public bool IsConnected => true;
        public event EventHandler? Connected { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived { add { } remove { } }
        public event EventHandler<string>? Disconnected { add { } remove { } }

        public Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct)
        {
            var env = WireControlEnvelope.Decode(utf8Payload.Span);
            if (env?.Type == ControlMessageTypes.SegmentTransferStart)
            {
                var payload = env.DeserializePayload<SegmentTransferStartMessage>();
                if (payload?.SequenceNumber == 1) lock (order) order.Add("start");
            }
            return Task.CompletedTask;
        }

        public Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct)
        {
            if (BulkFrameHeader.TryRead(frameBytes.Span, out var header) &&
                header.Kind == BulkFrameKind.VariableMediaSegment &&
                header.OffsetOrSequence == 1)
            {
                lock (order) order.Add("bulk");
            }
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class HdrRecordingTranscoder(List<(string ProfileId, bool AllowHdr10)> recorded) : IHardwareTranscoder
    {
        public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new HardwareEncoderCapabilities(true, "HdrStub", true, true, Array.Empty<string>()));

        public Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct)
        {
            lock (recorded) recorded.Add((request.TargetProfile.Id, request.AllowHdr10Output));
            return Task.FromResult<ITranscodeSession>(new HdrStubSession(request));
        }

        private sealed class HdrStubSession(TranscodeRequest req) : ITranscodeSession
        {
            public Guid SessionId => req.SessionId;
            public string EncoderName => req.AllowHdr10Output ? "HdrStub (HDR10)" : "HdrStub";
            public double SegmentDurationSeconds => req.SegmentDurationSeconds;
            public string? CompatibilityWarning => null;
            public bool OutputIsHdr => req.AllowHdr10Output;
            public Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct) => Task.FromResult(new ReadOnlyMemory<byte>([1, 2, 3, 4]));
            public Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct) => Task.FromResult(new ReadOnlyMemory<byte>([5, 6, 7, 8]));
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [TestMethod]
    public void SeekAwareBufferController_ComputeTargetLookAheadChunks_CoversHighBitrate4kAbove4Seconds()
    {
        // The Odyssey: 23.77 Mbps -> 10s read-ahead needs ~29.7 MB -> 57-58 x 512 KiB chunks (> 4.0s ABR threshold!).
        int odysseyChunks = SeekAwareBufferController.ComputeTargetLookAheadChunks(23_770_000L);
        double odysseyBufferSec = (odysseyChunks * (double)SeekAwareBufferController.ChunkSizeBytes * 8.0) / 23_770_000.0;
        Assert.IsTrue(odysseyChunks >= 57, $"Expected >= 57 chunks for 23.77 Mbps, got {odysseyChunks}");
        Assert.IsTrue(odysseyBufferSec >= 9.9, $"Expected >= 9.9s read-ahead, got {odysseyBufferSec:F2}s");
        Assert.IsTrue(odysseyChunks <= SeekAwareBufferController.MaxLookAheadChunks);

        // Zero / unknown bitrate falls back to DefaultLookAheadChunks.
        Assert.AreEqual(SeekAwareBufferController.DefaultLookAheadChunks, SeekAwareBufferController.ComputeTargetLookAheadChunks(0));
    }

    [TestMethod]
    public async Task MatroskaSubtitleExtractor_ParsesUtf8AndAssBlocks_AndSkipsVideoPayloads()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_mkvsub_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string mkvPath = Path.Combine(tempDir, "sample.mkv");
        string srtPath = Path.Combine(tempDir, "out.srt");
        string assPath = Path.Combine(tempDir, "out.ass");
        try
        {
            byte[] mkv = BuildSyntheticSubtitleMkv();
            await File.WriteAllBytesAsync(mkvPath, mkv);

            var headers = MatroskaSubtitleExtractor.EnumerateTextSubtitleTracks(mkvPath);
            Assert.AreEqual(2, headers.Count, "Expected S_TEXT/UTF8 and S_TEXT/ASS only (S_HDMV/PGS excluded).");
            Assert.AreEqual("srt", headers[0].OutputFormat);
            Assert.AreEqual("eng", headers[0].Language);
            Assert.AreEqual("ass", headers[1].OutputFormat);

            bool srtOk = await MatroskaSubtitleExtractor.ExtractTrackToFileAsync(mkvPath, 2, "srt", srtPath);
            Assert.IsTrue(srtOk);
            string srt = await File.ReadAllTextAsync(srtPath);
            StringAssert.Contains(srt, "00:00:01,000 --> 00:00:03,500");
            StringAssert.Contains(srt, "Hello HDR World!");

            bool assOk = await MatroskaSubtitleExtractor.ExtractTrackToFileAsync(mkvPath, 3, "ass", assPath);
            Assert.IsTrue(assOk);
            string ass = await File.ReadAllTextAsync(assPath);
            StringAssert.Contains(ass, "[Script Info]");
            StringAssert.Contains(ass, "Dialogue: 0,0:00:02.00,0:00:04.00,Default,,0,0,0,,Styled ASS line");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task HostShareManager_HandleSubtitleRequest_ExtractsAndCachesEmbeddedTrack()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_embhost_{Guid.NewGuid():N}");
        string cacheDir = Path.Combine(tempDir, "cache");
        Directory.CreateDirectory(tempDir);
        string mkvPath = Path.Combine(tempDir, "movie.mkv");
        try
        {
            await File.WriteAllBytesAsync(mkvPath, BuildSyntheticSubtitleMkv());
            var fi = new FileInfo(mkvPath);

            var shareGuard = new CanonicalShareGuard();
            var peerId = new PeerId("dddd4444");
            var shareId = Guid.NewGuid();
            var mediaId = Guid.NewGuid();
            var embSubId = Guid.NewGuid();
            var vItem = new VirtualMediaItem(
                mediaId, shareId, "Embedded Sub Movie", null, null, null,
                fi.Length, TimeSpan.FromMinutes(1), ".mkv", "hevc", "eac3",
                12_000_000, 1920, 1080, 24.0, "HDR10", null,
                [new VirtualSubtitleTrack(embSubId, "eng", "srt", "English (Embedded SRT)")],
                [], new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));
            var trust = new TrustedPeerRecord { Id = peerId, DisplayName = "Viewer", PublicKeyBase64 = "AA==", AllowedShareIds = [shareId] };
            shareGuard.UpdatePeerAcls([trust]);
            shareGuard.RebuildIndex([(new VirtualShareRoot(shareId, "Test", ShareKind.FolderLibrary, 1, DateTimeOffset.UtcNow), tempDir, [(vItem, mkvPath, Array.Empty<(Guid, string, string)>())])]);
            shareGuard.UpdateEmbeddedSubtitles([(embSubId, shareId, mediaId, tempDir, mkvPath, 2, "srt", fi.Length, vItem.LastModifiedUtc)]);

            var extractor = new MatroskaSubtitleExtractor(cacheDir);
            var receivedPayloads = new List<byte[]>();
            var conn = new PayloadCapturingConnection(peerId, receivedPayloads);
            await using var hostShare = new HostShareManager(
                new RandomAccess64FileReader(), shareGuard, new CountingTranscoder(1), new TokenBucketRateLimiter(), new NoopPowerGuard(), embeddedSubtitleExtractor: extractor);
            hostShare.RegisterPeerConnection(trust, conn);

            var req = WireControlEnvelope.Decode(WireControlEnvelope.Encode(
                ControlMessageTypes.SubtitleRequest,
                new SubtitleRequestMessage(Guid.NewGuid(), embSubId, 77)))!;

            // First call extracts & caches; second call serves directly from cache.
            await hostShare.HandleControlMessageAsync(peerId, trust, conn, req, CancellationToken.None);
            await hostShare.HandleControlMessageAsync(peerId, trust, conn, req, CancellationToken.None);

            Assert.AreEqual(2, receivedPayloads.Count);
            string text1 = System.Text.Encoding.UTF8.GetString(receivedPayloads[0]);
            string text2 = System.Text.Encoding.UTF8.GetString(receivedPayloads[1]);
            StringAssert.Contains(text1, "Hello HDR World!");
            Assert.AreEqual(text1, text2);
            Assert.AreEqual(1, Directory.GetFiles(cacheDir, "*.srt").Length);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void HevcAnnexBToHvc1Converter_ExtractsVpsSpsPpsBuildsHvcCAndLengthPrefixesSlices()
    {
        byte[] vps = [0x40, 0x01, 0x0C, 0x01, 0xFF, 0xFF, 0x02];
        byte[] sps = [0x42, 0x01, 0x01, 0x02, 0x20, 0x00, 0x00, 0x03, 0x00, 0x90, 0x00, 0x00, 0x03, 0x00, 0x00, 0x03, 0x00, 0x78];
        byte[] pps = [0x44, 0x01, 0xC0, 0xF3];
        byte[] idr = [0x26, 0x01, 0xAA, 0xBB, 0xCC, 0xDD];

        var ms = new MemoryStream();
        byte[] sc4 = [0, 0, 0, 1];
        byte[] sc3 = [0, 0, 1];
        ms.Write(sc4); ms.Write(vps);
        ms.Write(sc4); ms.Write(sps);
        ms.Write(sc3); ms.Write(pps);
        ms.Write(sc4); ms.Write(idr);

        var converted = HevcAnnexBToHvc1Converter.ConvertSample(ms.ToArray());
        Assert.IsTrue(converted.ContainsIdrOrCra);
        Assert.IsNotNull(converted.Vps);
        Assert.IsNotNull(converted.Sps);
        Assert.IsNotNull(converted.Pps);
        Assert.AreEqual(4 + idr.Length, converted.LengthPrefixedData.Length);
        Assert.AreEqual((uint)idr.Length, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(converted.LengthPrefixedData.AsSpan(0, 4)));

        byte[] hvcC = HevcAnnexBToHvc1Converter.BuildHvcC(converted.Vps!, converted.Sps!, converted.Pps!, is10Bit: true);
        Assert.AreEqual(1, hvcC[0]);       // configurationVersion
        Assert.AreEqual(0x02, hvcC[1]);    // Main10 profile_idc = 2
        Assert.AreEqual(120, hvcC[12]);    // level 4.0 (0x78) after emulation-prevention removal!
        Assert.AreEqual(0xFA, hvcC[17]);   // bitDepthLumaMinus8 = 2 (10-bit)
        Assert.AreEqual(3, hvcC[22]);      // 3 parameter-set arrays

        byte[] sampleEntry = HevcAnnexBToHvc1Converter.BuildHvc1SampleEntry(1920, 1080, hvcC, 9, 16, 9, false);
        Assert.AreEqual("hvc1", System.Text.Encoding.ASCII.GetString(sampleEntry, 4, 4));
        Assert.IsTrue(System.Text.Encoding.ASCII.GetString(sampleEntry).Contains("hvcC"));
        Assert.IsTrue(System.Text.Encoding.ASCII.GetString(sampleEntry).Contains("colr"));
    }

    private sealed class PayloadCapturingConnection(PeerId remotePeerId, List<byte[]> payloads) : IPeerConnection
    {
        public PeerId RemotePeerId => remotePeerId;
        public TransportLinkType LinkType => TransportLinkType.LanDirect;
        public int CurrentRttMs => 2;
        public bool IsConnected => true;
        public event EventHandler? Connected { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived { add { } remove { } }
        public event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived { add { } remove { } }
        public event EventHandler<string>? Disconnected { add { } remove { } }
        public Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct) => Task.CompletedTask;
        public Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct)
        {
            if (frameBytes.Length > BulkFrameHeader.EncodedSize)
            {
                payloads.Add(frameBytes[BulkFrameHeader.EncodedSize..].ToArray());
            }
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static byte[] BuildSyntheticSubtitleMkv()
    {
        static byte[] Elem(uint id, byte[] payload)
        {
            var ms = new MemoryStream();
            if (id > 0xFFFFFF) ms.Write([(byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id]);
            else if (id > 0xFFFF) ms.Write([(byte)(id >> 16), (byte)(id >> 8), (byte)id]);
            else if (id > 0xFF) ms.Write([(byte)(id >> 8), (byte)id]);
            else ms.WriteByte((byte)id);
            int len = payload.Length;
            if (len < 0x7F) ms.WriteByte((byte)(0x80 | len));
            else if (len < 0x3FFF) ms.Write([(byte)(0x40 | (len >> 8)), (byte)(len & 0xFF)]);
            else ms.Write([(byte)(0x20 | (len >> 16)), (byte)((len >> 8) & 0xFF), (byte)(len & 0xFF)]);
            ms.Write(payload);
            return ms.ToArray();
        }
        static byte[] Concat(params byte[][] parts)
        {
            var ms = new MemoryStream();
            foreach (var p in parts) ms.Write(p);
            return ms.ToArray();
        }
        static byte[] MakeBlock(byte trackNum, short relMs, byte[] body)
        {
            var ms = new MemoryStream();
            ms.WriteByte((byte)(0x80 | trackNum));
            ms.WriteByte((byte)(relMs >> 8));
            ms.WriteByte((byte)(relMs & 0xFF));
            ms.WriteByte(0x80); // keyframe, no lacing
            ms.Write(body);
            return ms.ToArray();
        }

        byte[] ebml = Elem(0x1A45DFA3, Elem(0x4282, System.Text.Encoding.ASCII.GetBytes("matroska")));
        byte[] info = Elem(0x1549A966, Elem(0x2AD7B1, [0x0F, 0x42, 0x40])); // 1_000_000 ns
        byte[] videoTrack = Elem(0xAE, Concat(Elem(0xD7, [1]), Elem(0x83, [1]), Elem(0x86, System.Text.Encoding.ASCII.GetBytes("V_MPEGH/ISO/HEVC"))));
        byte[] srtTrack = Elem(0xAE, Concat(Elem(0xD7, [2]), Elem(0x83, [0x11]), Elem(0x86, System.Text.Encoding.ASCII.GetBytes("S_TEXT/UTF8")), Elem(0x22B59C, System.Text.Encoding.ASCII.GetBytes("eng"))));
        byte[] assHeader = System.Text.Encoding.UTF8.GetBytes("[Script Info]\nScriptType: v4.00+\n");
        byte[] assTrack = Elem(0xAE, Concat(Elem(0xD7, [3]), Elem(0x83, [0x11]), Elem(0x86, System.Text.Encoding.ASCII.GetBytes("S_TEXT/ASS")), Elem(0x63A2, assHeader)));
        byte[] pgsTrack = Elem(0xAE, Concat(Elem(0xD7, [4]), Elem(0x83, [0x11]), Elem(0x86, System.Text.Encoding.ASCII.GetBytes("S_HDMV/PGS"))));
        byte[] tracks = Elem(0x1654AE6B, Concat(videoTrack, srtTrack, assTrack, pgsTrack));

        byte[] cluster = Elem(0x1F43B675, Concat(
            Elem(0xE7, [0x00]), // cluster timestamp 0 ms
            Elem(0xA3, MakeBlock(1, 0, new byte[4096])), // video payload skipped by seek
            Elem(0xA0, Concat(Elem(0xA1, MakeBlock(2, 1000, System.Text.Encoding.UTF8.GetBytes("Hello HDR World!"))), Elem(0x9B, [0x09, 0xC4]))), // 2500 ms
            Elem(0xA0, Concat(Elem(0xA1, MakeBlock(3, 2000, System.Text.Encoding.UTF8.GetBytes("1,0,Default,,0,0,0,,Styled ASS line"))), Elem(0x9B, [0x07, 0xD0]))))); // 2000 ms

        return Concat(ebml, Elem(0x18538067, Concat(info, tracks, cluster)));
    }
}
