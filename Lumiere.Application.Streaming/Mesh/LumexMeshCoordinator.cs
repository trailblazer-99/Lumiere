using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Host;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Protocol;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;

namespace Lumiere.Application.Streaming.Mesh;

public enum PeerLinkStatus
{
    Offline = 0,
    Connecting = 1,
    Connected = 2,
    Failed = 3
}

public interface ILocalShareCatalogProvider
{
    VirtualCatalogSnapshot BuildLocalCatalogSnapshot(PeerId ownerPeerId, PeerId? targetPeerId, TrustedPeerRecord? trust);
    IReadOnlyList<VirtualMediaItem> GetLocalPoolableLibraryItems();
}

/// <summary>
/// Central symmetric coordinator managing two-way peer pairing, catalog pooling, discovery, and clean shutdown.
/// </summary>
public sealed class LumexMeshCoordinator : IAsyncDisposable
{
    private readonly ITrustedPeerStore _peerStore;
    private readonly ISignalingChannel _signaling;
    private readonly IPeerTransport _transport;
    private readonly HostShareManager _hostShare;
    private readonly ViewerStreamCoordinator _viewer;
    private readonly ILocalShareCatalogProvider _localCatalog;

    private readonly ConcurrentDictionary<PeerId, PeerLinkEntry> _peerLinks = new();
    private readonly ConcurrentDictionary<PeerId, VirtualCatalogSnapshot> _peerCatalogs = new();
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<byte[]>> _pendingPosters = new();
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    private DeviceIdentity? _identity;
    private PeerLinkEndpoints _endpoints = new(
        string.Empty,
        ["stun.l.google.com:19302", "stun.cloudflare.com:3478"],
        null,
        null,
        null,
        null);

    private long _fastPollUntilUtcTicks;

    private bool _started;
    private int _disposed;

    private sealed class PeerLinkEntry
    {
        public required TrustedPeerRecord Trust { get; set; }
        public IPeerConnection? Connection { get; set; }
        public PeerLinkStatus Status { get; set; } = PeerLinkStatus.Offline;
        public string? StatusDetail { get; set; }
        public bool IsOnline => Connection?.IsConnected == true && Status == PeerLinkStatus.Connected;
        public TransportLinkType LinkType => Connection?.LinkType ?? TransportLinkType.Offline;
    }

    public LumexMeshCoordinator(
        ITrustedPeerStore peerStore,
        ISignalingChannel signaling,
        IPeerTransport transport,
        HostShareManager hostShare,
        ViewerStreamCoordinator viewer,
        ILocalShareCatalogProvider localCatalog)
    {
        _peerStore = peerStore;
        _signaling = signaling;
        _transport = transport;
        _hostShare = hostShare;
        _viewer = viewer;
        _localCatalog = localCatalog;
    }

    public event EventHandler? MeshStateChanged;

    public DeviceIdentity? LocalIdentity => _identity;
    public HostShareManager Host => _hostShare;
    public ViewerStreamCoordinator Viewer => _viewer;

    public bool HasActiveConnectionsOrStreams =>
        _hostShare.GetActiveViewers().Count > 0 ||
        _viewer.ActiveSessionId != Guid.Empty ||
        _peerLinks.Values.Any(p => p.IsOnline);

    public int ActiveOnlinePeerCount => _peerLinks.Values.Count(p => p.IsOnline);

    public void UpdateNetworkEndpoints(PeerLinkEndpoints endpoints) => _endpoints = endpoints;

    public async Task InitializeAsync(string defaultDisplayName, CancellationToken ct = default)
    {
        if (_started)
        {
            return;
        }

        _identity = await _peerStore.GetOrCreateDeviceIdentityAsync(defaultDisplayName, ct).ConfigureAwait(false);
        var peers = await _peerStore.GetTrustedPeersAsync(ct).ConfigureAwait(false);

        foreach (var peer in peers)
        {
            var cachedCatalog = await _peerStore.GetCachedCatalogAsync(peer.Id, ct).ConfigureAwait(false);
            if (cachedCatalog != null)
            {
                _peerCatalogs[peer.Id] = cachedCatalog;
            }

            _peerLinks[peer.Id] = new PeerLinkEntry { Trust = peer };
        }

        SyncHostPeerAcls();
        _started = true;
        _ = RunSignalingPollLoopAsync(_lifetimeCts.Token);
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<PairingInvite> CreatePairingInviteAsync(CancellationToken ct = default)
    {
        var identity = _identity ?? throw new InvalidOperationException("LumexMeshCoordinator must be initialized before pairing.");
        string code = GenerateInviteCode(8);
        var inviteRecord = new PairingMailboxRecord(
            InviteCode: code,
            HostPeerId: identity.Id,
            HostDisplayName: identity.DisplayName,
            HostPublicKeyBase64: identity.PublicKeyBase64,
            HostSignalAddressJson: string.Empty,
            JoinerPeerId: null,
            JoinerDisplayName: null,
            JoinerPublicKeyBase64: null,
            JoinerSignalAddressJson: null,
            ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(10));

        if (_signaling.IsConfigured)
        {
            await _signaling.PublishPairingAsync(inviteRecord, ct).ConfigureAwait(false);
        }

        return new PairingInvite(
            code,
            identity.Id,
            identity.DisplayName,
            identity.PublicKeyBase64,
            ShortAuthString: code[..6],
            inviteRecord.ExpiresAtUtc,
            SingleUse: true);
    }

    public async Task<(TrustedPeerRecord Peer, string ShortAuthString)?> AcceptPairingInviteAsync(string inviteCode, CancellationToken ct = default)
    {
        var identity = _identity ?? throw new InvalidOperationException("LumexMeshCoordinator must be initialized before pairing.");
        if (!_signaling.IsConfigured)
        {
            return null;
        }

        string normalized = inviteCode.Trim().ToUpperInvariant();
        var mailbox = await _signaling.AcceptPairingAsync(
            normalized,
            identity.Id,
            identity.DisplayName,
            identity.PublicKeyBase64,
            string.Empty,
            ct).ConfigureAwait(false);

        if (mailbox == null || mailbox.HostPeerId == identity.Id)
        {
            return null;
        }

        string sas = PeerId.ComputeShortAuthString(identity.Id, mailbox.HostPeerId, Encoding.UTF8.GetBytes(normalized));
        var trust = new TrustedPeerRecord
        {
            Id = mailbox.HostPeerId,
            DisplayName = mailbox.HostDisplayName,
            PublicKeyBase64 = mailbox.HostPublicKeyBase64,
            PairedAtUtc = DateTimeOffset.UtcNow,
            LastSeenUtc = DateTimeOffset.UtcNow
        };

        await _peerStore.SaveTrustedPeerAsync(trust, ct).ConfigureAwait(false);
        _peerLinks[trust.Id] = new PeerLinkEntry { Trust = trust, Status = PeerLinkStatus.Connecting, StatusDetail = "Establishing P2P link..." };
        SyncHostPeerAcls();
        BoostSignalingPolling(TimeSpan.FromSeconds(25));
        MeshStateChanged?.Invoke(this, EventArgs.Empty);

        // Initiate direct connection right after pairing.
        _ = ConnectToPeerAsync(trust.Id, CancellationToken.None);
        return (trust, sas);
    }

    public async Task<TrustedPeerRecord?> PollPairingCompletionAsync(string inviteCode, CancellationToken ct = default)
    {
        var identity = _identity;
        if (identity == null || !_signaling.IsConfigured)
        {
            return null;
        }

        var mailbox = await _signaling.PollPairingAsync(inviteCode.Trim().ToUpperInvariant(), ct).ConfigureAwait(false);
        if (mailbox?.JoinerPeerId == null || string.IsNullOrWhiteSpace(mailbox.JoinerPublicKeyBase64))
        {
            return null;
        }

        var trust = new TrustedPeerRecord
        {
            Id = mailbox.JoinerPeerId.Value,
            DisplayName = mailbox.JoinerDisplayName ?? "Lumiere Peer",
            PublicKeyBase64 = mailbox.JoinerPublicKeyBase64,
            PairedAtUtc = DateTimeOffset.UtcNow,
            LastSeenUtc = DateTimeOffset.UtcNow
        };

        await _peerStore.SaveTrustedPeerAsync(trust, ct).ConfigureAwait(false);
        _peerLinks[trust.Id] = new PeerLinkEntry { Trust = trust, Status = PeerLinkStatus.Connecting, StatusDetail = "Waiting for peer handshake..." };
        SyncHostPeerAcls();
        BoostSignalingPolling(TimeSpan.FromSeconds(25));
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
        await PollSignalingOnceAsync(ct).ConfigureAwait(false);
        return trust;
    }

    public async Task<bool> ConnectToPeerAsync(PeerId peerId, CancellationToken ct = default)
    {
        var identity = _identity;
        if (identity == null || !_peerLinks.TryGetValue(peerId, out var entry) || entry.Trust.IsRevoked)
        {
            return false;
        }

        if (entry.IsOnline)
        {
            return true;
        }

        entry.Status = PeerLinkStatus.Connecting;
        entry.StatusDetail = "Sending encrypted P2P offer...";
        MeshStateChanged?.Invoke(this, EventArgs.Empty);

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (entry.IsOnline)
            {
                return true;
            }

            if (!_signaling.IsConfigured)
            {
                entry.Status = PeerLinkStatus.Failed;
                entry.StatusDetail = "Signaling proxy is not configured.";
                MeshStateChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }

            var (offerPayload, _) = await _transport.CreateOfferAsync(identity.Id, peerId, _endpoints, ct).ConfigureAwait(false);
            string cipher = SealPayloadForPeer(offerPayload, entry.Trust.PublicKeyBase64, identity.PrivateKeyPkcs8Base64);
            await _signaling.PostSignalAsync(
                new SignalingEnvelope(Guid.NewGuid().ToString("N"), identity.Id, peerId, "offer", cipher, DateTimeOffset.UtcNow),
                ct).ConfigureAwait(false);

            entry.StatusDetail = "Waiting for peer response...";
            BoostSignalingPolling(TimeSpan.FromSeconds(25));
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
            _ = PollSignalingBurstThenMarkTimeoutAsync(peerId, _lifetimeCts.Token);
            return true;
        }
        catch (Exception ex)
        {
            entry.Status = PeerLinkStatus.Failed;
            entry.StatusDetail = ex.Message;
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectPeerAsync(PeerId peerId)
    {
        if (_peerLinks.TryGetValue(peerId, out var entry))
        {
            if (entry.Connection != null)
            {
                try { await entry.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
                entry.Connection = null;
            }
            entry.Status = PeerLinkStatus.Offline;
            entry.StatusDetail = null;
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RevokeAndUnpairPeerAsync(PeerId peerId, CancellationToken ct = default)
    {
        await _hostShare.RevokePeerAsync(peerId).ConfigureAwait(false);
        await _peerStore.RemoveTrustedPeerAsync(peerId, ct).ConfigureAwait(false);
        _peerCatalogs.TryRemove(peerId, out _);

        if (_peerLinks.TryRemove(peerId, out var entry) && entry.Connection != null)
        {
            try { await entry.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        SyncHostPeerAcls();
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UpdatePeerPermissionsAsync(TrustedPeerRecord updated, CancellationToken ct = default)
    {
        await _peerStore.SaveTrustedPeerAsync(updated, ct).ConfigureAwait(false);
        if (_peerLinks.TryGetValue(updated.Id, out var entry))
        {
            entry.Trust = updated;
        }
        _hostShare.UpdatePeerTrust(updated);
        SyncHostPeerAcls();
        await BroadcastCatalogToOnlinePeersAsync(ct).ConfigureAwait(false);
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SyncHostPeerAcls()
    {
        _hostShare.SyncTrustedPeers(_peerLinks.Values.Select(p => p.Trust));
    }

    public async Task BroadcastCatalogToOnlinePeersAsync(CancellationToken ct = default)
    {
        var identity = _identity;
        if (identity == null)
        {
            return;
        }

        foreach (var kvp in _peerLinks)
        {
            if (!kvp.Value.IsOnline || kvp.Value.Connection == null)
            {
                continue;
            }

            var snapshot = _localCatalog.BuildLocalCatalogSnapshot(identity.Id, kvp.Key, kvp.Value.Trust);
            var bytes = WireControlEnvelope.Encode(ControlMessageTypes.CatalogResponse, new CatalogSyncResponseMessage(snapshot));
            try
            {
                await kvp.Value.Connection.SendControlAsync(bytes, ct).ConfigureAwait(false);
            }
            catch { }
        }
    }

    public IReadOnlyList<PooledMediaEntry> BuildPooledCatalog()
    {
        var identity = _identity;
        if (identity == null)
        {
            return Array.Empty<PooledMediaEntry>();
        }

        var localItems = _localCatalog.GetLocalPoolableLibraryItems();
        var peerTuples = _peerLinks.Values.Select(entry =>
        {
            _peerCatalogs.TryGetValue(entry.Trust.Id, out var snap);
            return (entry.Trust, entry.IsOnline, entry.LinkType, snap);
        });

        return PooledCatalogMerger.Merge(identity.Id, identity.DisplayName, localItems, peerTuples);
    }

    public IReadOnlyList<(TrustedPeerRecord Peer, PeerLinkStatus Status, TransportLinkType LinkType, int SharedCount, string? StatusDetail)> GetPeerSummaries()
    {
        return _peerLinks.Values
            .Select(entry =>
            {
                int count = _peerCatalogs.TryGetValue(entry.Trust.Id, out var snap) ? snap.Items.Count : 0;
                PeerLinkStatus effective = entry.IsOnline
                    ? PeerLinkStatus.Connected
                    : entry.Status;
                return (entry.Trust, effective, entry.LinkType, count, entry.StatusDetail);
            })
            .OrderByDescending(x => x.effective == PeerLinkStatus.Connected)
            .ThenByDescending(x => x.effective == PeerLinkStatus.Connecting)
            .ThenBy(x => x.Trust.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IPeerConnection? TryGetActiveConnection(PeerId peerId)
    {
        return _peerLinks.TryGetValue(peerId, out var entry) && entry.IsOnline ? entry.Connection : null;
    }

    public async Task<byte[]?> FetchPeerPosterAsync(PeerId peerId, Guid virtualMediaId, CancellationToken ct = default)
    {
        var conn = TryGetActiveConnection(peerId);
        if (conn == null)
        {
            return null;
        }

        Guid requestId = Guid.NewGuid();
        var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingPosters[requestId] = tcs;

        try
        {
            var reqBytes = WireControlEnvelope.Encode(
                ControlMessageTypes.PosterRequest,
                new PosterRequestMessage(requestId, virtualMediaId));
            await conn.SendControlAsync(reqBytes, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            byte[] data = await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return data.Length > 0 ? data : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _pendingPosters.TryRemove(requestId, out _);
        }
    }

    public async Task<PreparedPeerPlayback> StartPooledStreamAsync(
        PooledMediaSource source,
        PeerCapabilities viewerCaps,
        StreamQualityPreference preference,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default)
    {
        var conn = TryGetActiveConnection(source.OwnerPeerId);
        if (conn == null)
        {
            throw new InvalidOperationException($"Peer '{source.OwnerDisplayName}' is not currently connected.");
        }

        return await _viewer.StartStreamAsync(
            conn,
            source.OwnerDisplayName,
            source.Item,
            viewerCaps,
            preference,
            overrideDirectOverRelay,
            0.0,
            ct).ConfigureAwait(false);
    }

    private void AttachPeerConnection(TrustedPeerRecord trust, IPeerConnection connection)
    {
        var entry = _peerLinks.GetOrAdd(trust.Id, _ => new PeerLinkEntry { Trust = trust });
        entry.Connection = connection;
        entry.Status = connection.IsConnected ? PeerLinkStatus.Connected : PeerLinkStatus.Connecting;
        entry.StatusDetail = connection.IsConnected ? null : "Finalizing encrypted DataChannels...";

        _hostShare.RegisterPeerConnection(entry.Trust, connection);

        connection.Connected += (_, _) =>
        {
            if (ReferenceEquals(entry.Connection, connection))
            {
                entry.Status = PeerLinkStatus.Connected;
                entry.StatusDetail = null;
                _ = SyncCatalogWithPeerAsync(entry.Trust, connection, _lifetimeCts.Token);
                MeshStateChanged?.Invoke(this, EventArgs.Empty);
            }
        };

        connection.ControlMessageReceived += (_, bytes) =>
        {
            _ = HandleIncomingControlAsync(entry.Trust, connection, bytes.ToArray());
        };

        connection.BulkFrameReceived += (_, bytes) =>
        {
            if (BulkFrameHeader.TryRead(bytes.Span, out var header))
            {
                ReadOnlySpan<byte> payload = bytes.Span.Slice(BulkFrameHeader.EncodedSize, header.PayloadLength);
                if (header.Kind == BulkFrameKind.PosterThumbnail)
                {
                    if (_pendingPosters.TryRemove(header.SessionId, out var posterTcs))
                    {
                        posterTcs.TrySetResult(payload.ToArray());
                    }
                    return;
                }

                _viewer.HandleBulkFrame(in header, payload);
            }
        };

        connection.Disconnected += (_, reason) =>
        {
            if (ReferenceEquals(entry.Connection, connection))
            {
                entry.Connection = null;
                entry.Status = PeerLinkStatus.Offline;
                entry.StatusDetail = string.IsNullOrWhiteSpace(reason) ? null : reason;
            }
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        };

        if (connection.IsConnected)
        {
            _ = SyncCatalogWithPeerAsync(entry.Trust, connection, _lifetimeCts.Token);
        }
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task SyncCatalogWithPeerAsync(TrustedPeerRecord trust, IPeerConnection connection, CancellationToken ct)
    {
        try
        {
            var identity = _identity;
            if (identity == null)
            {
                return;
            }

            long knownRev = _peerCatalogs.TryGetValue(trust.Id, out var existing) ? existing.Revision : 0;
            var reqBytes = WireControlEnvelope.Encode(ControlMessageTypes.CatalogRequest, new CatalogSyncRequestMessage(knownRev));
            await connection.SendControlAsync(reqBytes, ct).ConfigureAwait(false);

            var localSnap = _localCatalog.BuildLocalCatalogSnapshot(identity.Id, trust.Id, trust);
            var pushBytes = WireControlEnvelope.Encode(ControlMessageTypes.CatalogResponse, new CatalogSyncResponseMessage(localSnap));
            await connection.SendControlAsync(pushBytes, ct).ConfigureAwait(false);
        }
        catch { }
    }

    private async Task HandleIncomingControlAsync(TrustedPeerRecord trust, IPeerConnection connection, byte[] utf8Bytes)
    {
        try
        {
            var envelope = WireControlEnvelope.Decode(utf8Bytes);
            if (envelope == null)
            {
                return;
            }

            if (envelope.Type == ControlMessageTypes.CatalogRequest && _identity != null)
            {
                var localSnap = _localCatalog.BuildLocalCatalogSnapshot(_identity.Id, trust.Id, trust);
                var resp = WireControlEnvelope.Encode(ControlMessageTypes.CatalogResponse, new CatalogSyncResponseMessage(localSnap));
                await connection.SendControlAsync(resp, _lifetimeCts.Token).ConfigureAwait(false);
                return;
            }

            if (envelope.Type == ControlMessageTypes.CatalogResponse)
            {
                var catRes = envelope.DeserializePayload<CatalogSyncResponseMessage>();
                if (catRes?.Snapshot != null)
                {
                    _peerCatalogs[trust.Id] = catRes.Snapshot;
                    await _peerStore.SaveCachedCatalogAsync(catRes.Snapshot, _lifetimeCts.Token).ConfigureAwait(false);
                    MeshStateChanged?.Invoke(this, EventArgs.Empty);
                }
                return;
            }

            if (envelope.Type is ControlMessageTypes.PreflightResponse or ControlMessageTypes.TranscodeOpenResponse)
            {
                _viewer.HandleControlMessage(envelope);
                return;
            }

            await _hostShare.HandleControlMessageAsync(trust.Id, trust, connection, envelope, _lifetimeCts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    internal async Task PollSignalingOnceAsync(CancellationToken ct = default)
    {
        if (_identity == null || !_signaling.IsConfigured || _peerLinks.IsEmpty)
        {
            return;
        }

        var envelopes = await _signaling.PollSignalsAsync(_identity.Id, ct).ConfigureAwait(false);
        foreach (var env in envelopes)
        {
            await ProcessSignalingEnvelopeAsync(env, ct).ConfigureAwait(false);
        }
    }

    private void BoostSignalingPolling(TimeSpan duration)
    {
        long target = DateTimeOffset.UtcNow.Add(duration).Ticks;
        Interlocked.Exchange(ref _fastPollUntilUtcTicks, target);
    }

    private async Task PollSignalingBurstThenMarkTimeoutAsync(PeerId peerId, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(18), ct).ConfigureAwait(false);
            if (_peerLinks.TryGetValue(peerId, out var entry) && entry.Status == PeerLinkStatus.Connecting)
            {
                entry.Status = PeerLinkStatus.Offline;
                entry.StatusDetail = "Peer did not respond (ensure Lumiere is open on the other PC).";
                MeshStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch { }
    }

    private async Task RunSignalingPollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollSignalingOnceAsync(ct).ConfigureAwait(false);

                bool fastMode = DateTimeOffset.UtcNow.Ticks < Interlocked.Read(ref _fastPollUntilUtcTicks) ||
                                _peerLinks.Values.Any(p => p.Status == PeerLinkStatus.Connecting);
                TimeSpan delay = fastMode ? TimeSpan.FromMilliseconds(750) : TimeSpan.FromSeconds(10);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task ProcessSignalingEnvelopeAsync(SignalingEnvelope env, CancellationToken ct)
    {
        if (_identity == null || !_peerLinks.TryGetValue(env.FromPeerId, out var entry) || entry.Trust.IsRevoked)
        {
            return;
        }

        try
        {
            if (env.Kind == "offer")
            {
                string payload = UnsealPayloadFromPeer(env.CiphertextBase64, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                if (string.IsNullOrEmpty(payload))
                {
                    return;
                }
                var (conn, answer) = await _transport.AcceptOfferAsync(_identity.Id, env.FromPeerId, payload, _endpoints, ct).ConfigureAwait(false);
                AttachPeerConnection(entry.Trust, conn);
                string cipher = SealPayloadForPeer(answer, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                await _signaling.PostSignalAsync(
                    new SignalingEnvelope(Guid.NewGuid().ToString("N"), _identity.Id, env.FromPeerId, "answer", cipher, DateTimeOffset.UtcNow),
                    ct).ConfigureAwait(false);
                BoostSignalingPolling(TimeSpan.FromSeconds(15));
            }
            else if (env.Kind == "answer")
            {
                string payload = UnsealPayloadFromPeer(env.CiphertextBase64, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                if (string.IsNullOrEmpty(payload))
                {
                    return;
                }
                var conn = await _transport.CompleteOfferAsync(env.FromPeerId, env.FromPeerId.Value, payload, ct).ConfigureAwait(false);
                AttachPeerConnection(entry.Trust, conn);
            }
            else if (env.Kind == "candidate")
            {
                string payload = UnsealPayloadFromPeer(env.CiphertextBase64, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                if (string.IsNullOrEmpty(payload))
                {
                    return;
                }
                await _transport.AddIceCandidateAsync(env.FromPeerId, payload, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            entry.Status = PeerLinkStatus.Failed;
            entry.StatusDetail = ex.Message;
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static string SealPayloadForPeer(string plaintext, string peerPublicKeyBase64, string localPrivateKeyPkcs8Base64)
    {
        byte[] key = DeriveSharedAesKey(peerPublicKeyBase64, localPrivateKeyPkcs8Base64);
        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = new byte[plainBytes.Length];
        byte[] tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        byte[] packed = new byte[12 + 16 + cipher.Length];
        nonce.CopyTo(packed, 0);
        tag.CopyTo(packed, 12);
        cipher.CopyTo(packed, 28);
        return Convert.ToBase64String(packed);
    }

    internal static string UnsealPayloadFromPeer(string ciphertextBase64, string peerPublicKeyBase64, string localPrivateKeyPkcs8Base64)
    {
        try
        {
            byte[] packed = Convert.FromBase64String(ciphertextBase64);
            if (packed.Length < 28)
            {
                return string.Empty;
            }

            byte[] key = DeriveSharedAesKey(peerPublicKeyBase64, localPrivateKeyPkcs8Base64);
            byte[] plain = new byte[packed.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(packed.AsSpan(0, 12), packed.AsSpan(28), packed.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static byte[] DeriveSharedAesKey(string peerPublicKeyBase64, string localPrivateKeyPkcs8Base64)
    {
        using var localEcdh = ECDiffieHellman.Create();
        localEcdh.ImportPkcs8PrivateKey(Convert.FromBase64String(localPrivateKeyPkcs8Base64), out _);

        using var peerEcdh = ECDiffieHellman.Create();
        peerEcdh.ImportSubjectPublicKeyInfo(Convert.FromBase64String(peerPublicKeyBase64), out _);

        byte[] rawSecret = localEcdh.DeriveRawSecretAgreement(peerEcdh.PublicKey);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, rawSecret, 32, info: Encoding.UTF8.GetBytes("LumexSignalV1"));
    }

    private static string GenerateInviteCode(int length)
    {
        const string alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
        Span<byte> rng = stackalloc byte[length];
        RandomNumberGenerator.Fill(rng);
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = alphabet[rng[i] % alphabet.Length];
        }
        return new string(chars);
    }

    /// <summary>
    /// Fast deterministic shutdown designed to complete well inside MainWindow's 850 ms exit timeout.
    /// </summary>
    public async Task ShutdownAsync(TimeSpan budget)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try { _lifetimeCts.Cancel(); } catch { }

        using var cts = new CancellationTokenSource(budget);
        try
        {
            var stopTask = Task.WhenAll(
                _viewer.StopAsync(),
                _hostShare.DisposeAsync().AsTask());
            await stopTask.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try { _lifetimeCts.Cancel(); } catch { }
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        try
        {
            await Task.WhenAll(_viewer.StopAsync(), _hostShare.DisposeAsync().AsTask()).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }

        foreach (var kvp in _pendingPosters)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingPosters.Clear();

        _lifetimeCts.Dispose();
        _connectLock.Dispose();
        await _transport.DisposeAsync().ConfigureAwait(false);
        await _viewer.DisposeAsync().ConfigureAwait(false);
    }
}
