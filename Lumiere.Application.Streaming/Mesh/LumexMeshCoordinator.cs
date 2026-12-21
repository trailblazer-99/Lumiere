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
    private readonly ConcurrentDictionary<PeerId, DateTimeOffset> _pendingOfferTimestamps = new();
    private readonly ConcurrentDictionary<PeerId, DateTimeOffset> _lastAcceptedOfferTimestamps = new();
    private readonly object _seenSignalSync = new();
    private readonly HashSet<string> _seenSignalIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenSignalOrder = new();
    private const int MaxSeenSignalIds = 512;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly SemaphoreSlim _iceFetchLock = new(1, 1);

    private long _fastPollUntilUtcTicks;
    private IReadOnlyList<IceServerDescriptor> _cachedProxyRelayServers = Array.Empty<IceServerDescriptor>();
    private DateTimeOffset _cachedProxyIceExpiryUtc = DateTimeOffset.MinValue;
    private bool _proxyTurnQuotaExceeded;
    private bool _lastIceFetchFailed;

    private DeviceIdentity? _identity;
    private PeerLinkEndpoints _endpoints = new(
        string.Empty,
        ["stun.l.google.com:19302", "stun.cloudflare.com:3478"],
        null,
        null,
        null,
        null);

    private bool _started;
    private int _disposed;
    private Task? _shutdownTask;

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
        _hostShare.DiagnosticLogged += (_, msg) => LogDiagnostic(msg);
    }

    public event EventHandler? MeshStateChanged;
    public event EventHandler<string>? DiagnosticLogged;

    private void LogDiagnostic(string message) => DiagnosticLogged?.Invoke(this, message);

    public DeviceIdentity? LocalIdentity => _identity;
    public HostShareManager Host => _hostShare;
    public ViewerStreamCoordinator Viewer => _viewer;

    public bool HasActiveConnectionsOrStreams =>
        _peerLinks.Values.Any(p => p.IsOnline);

    public int ActiveOnlinePeerCount => _peerLinks.Values.Count(p => p.IsOnline);

    public void UpdateNetworkEndpoints(PeerLinkEndpoints endpoints)
    {
        _endpoints = endpoints;
        if (!string.IsNullOrWhiteSpace(endpoints.TurnServerUrl))
        {
            // Explicit custom TURN overrides automatic proxy relay until cleared.
            _cachedProxyRelayServers = Array.Empty<IceServerDescriptor>();
            _cachedProxyIceExpiryUtc = DateTimeOffset.MinValue;
            _proxyTurnQuotaExceeded = false;
        }
    }

    public async Task InitializeAsync(string defaultDisplayName, CancellationToken ct = default)
    {
        if (_started)
        {
            return;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_started)
            {
                return;
            }

            _identity = await _peerStore.GetOrCreateDeviceIdentityAsync(defaultDisplayName, ct).ConfigureAwait(false);
            _signaling.BindIdentity(_identity);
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

            if (_signaling.IsConfigured && peers.Any(p => !p.IsRevoked))
            {
                ActivateFastSignalingWindow(TimeSpan.FromSeconds(30));
                _ = ReconnectSavedPeersAsync(_lifetimeCts.Token);
            }

            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task UpdateLocalDisplayNameAsync(string displayName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return;
        }

        string normalized = displayName.Trim();
        await _peerStore.UpdateLocalDisplayNameAsync(normalized, ct).ConfigureAwait(false);
        if (_identity != null && !string.Equals(_identity.DisplayName, normalized, StringComparison.Ordinal))
        {
            _identity = _identity with { DisplayName = normalized };
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }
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
            ShortAuthString: string.Empty,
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

        // Verify cryptographic binding between claimed HostPeerId and HostPublicKeyBase64.
        try
        {
            if (PeerId.FromPublicKeyBase64(mailbox.HostPublicKeyBase64) != mailbox.HostPeerId)
            {
                LogDiagnostic($"Rejected pairing invite: HostPeerId does not match HostPublicKeyBase64.");
                return null;
            }
        }
        catch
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
        ActivateFastSignalingWindow(TimeSpan.FromSeconds(30));
        MeshStateChanged?.Invoke(this, EventArgs.Empty);

        // Initiate direct connection right after pairing without crashing callers if NAT/proxy is briefly slow.
        _ = ConnectToTrustedPeerInBackgroundAsync(trust.Id, _lifetimeCts.Token);
        return (trust, sas);
    }

    public async Task<TrustedPeerRecord?> PollPairingCompletionAsync(string inviteCode, CancellationToken ct = default) =>
        (await PollPairingCompletionWithSasAsync(inviteCode, ct).ConfigureAwait(false))?.Peer;

    public async Task<(TrustedPeerRecord Peer, string ShortAuthString)?> PollPairingCompletionWithSasAsync(string inviteCode, CancellationToken ct = default)
    {
        var identity = _identity;
        if (identity == null || !_signaling.IsConfigured)
        {
            return null;
        }

        string normalized = inviteCode.Trim().ToUpperInvariant();
        var mailbox = await _signaling.PollPairingAsync(normalized, ct).ConfigureAwait(false);
        if (mailbox?.JoinerPeerId == null || string.IsNullOrWhiteSpace(mailbox.JoinerPublicKeyBase64))
        {
            return null;
        }

        // Verify cryptographic binding between claimed JoinerPeerId and JoinerPublicKeyBase64.
        try
        {
            if (PeerId.FromPublicKeyBase64(mailbox.JoinerPublicKeyBase64) != mailbox.JoinerPeerId.Value)
            {
                LogDiagnostic($"Rejected pairing completion: JoinerPeerId does not match JoinerPublicKeyBase64.");
                return null;
            }
        }
        catch
        {
            return null;
        }

        string sas = PeerId.ComputeShortAuthString(identity.Id, mailbox.JoinerPeerId.Value, Encoding.UTF8.GetBytes(normalized));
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
        ActivateFastSignalingWindow(TimeSpan.FromSeconds(30));
        MeshStateChanged?.Invoke(this, EventArgs.Empty);
        await PollSignalingOnceAsync(ct).ConfigureAwait(false);
        return (trust, sas);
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

            _pendingOfferTimestamps[peerId] = DateTimeOffset.UtcNow;
            PeerLinkEndpoints effectiveEndpoints = await ResolveEffectiveEndpointsAsync(ct).ConfigureAwait(false);
            var (offerPayload, _) = await _transport.CreateOfferAsync(identity.Id, peerId, effectiveEndpoints, ct).ConfigureAwait(false);
            LogDiagnostic($"Offer created for peer {ShortId(peerId)} ({SummarizeSdpCandidates(offerPayload)}, relayUrls={CountRelayUrls(effectiveEndpoints)})");
            string offerMsgId = Guid.NewGuid().ToString("N");
            var offerCreatedAt = DateTimeOffset.UtcNow;
            string cipher = SealEnvelopePayload(offerPayload, identity.Id, peerId, "offer", offerMsgId, offerCreatedAt, entry.Trust.PublicKeyBase64, identity.PrivateKeyPkcs8Base64);
            await _signaling.PostSignalAsync(
                new SignalingEnvelope(offerMsgId, identity.Id, peerId, "offer", cipher, offerCreatedAt),
                ct).ConfigureAwait(false);

            entry.StatusDetail = "Waiting for peer response...";
            ActivateFastSignalingWindow(TimeSpan.FromSeconds(30));
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
            _ = PollSignalingBurstThenMarkTimeoutAsync(peerId, _lifetimeCts.Token);
            return true;
        }
        catch (Exception ex)
        {
            _pendingOfferTimestamps.TryRemove(peerId, out _);
            entry.Status = PeerLinkStatus.Failed;
            entry.StatusDetail = ex.Message;
            LogDiagnostic($"ConnectToPeerAsync failed for {ShortId(peerId)}: {ex.Message}");
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public Task DisconnectPeerAsync(PeerId peerId) =>
        DisconnectPeerCoreAsync(peerId, notifyRemote: true);

    private async Task DisconnectPeerCoreAsync(PeerId peerId, bool notifyRemote)
    {
        _pendingOfferTimestamps.TryRemove(peerId, out _);
        _lastAcceptedOfferTimestamps.TryRemove(peerId, out _);

        IPeerConnection? connection = null;
        if (_peerLinks.TryGetValue(peerId, out var entry))
        {
            connection = entry.Connection;
            entry.Connection = null;
            entry.Status = PeerLinkStatus.Offline;
            entry.StatusDetail = null;
        }

        if (notifyRemote && connection != null && connection.IsConnected)
        {
            try
            {
                using var notifyCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
                byte[] msg = WireControlEnvelope.Encode(ControlMessageTypes.PeerDisconnecting, new { PeerId = _identity?.Id.Value });
                await connection.SendControlAsync(msg, notifyCts.Token).ConfigureAwait(false);
            }
            catch { }
        }

        if (_viewer.ActivePeerId == peerId)
        {
            try { await _viewer.StopAsync().ConfigureAwait(false); } catch { }
        }

        await _hostShare.DisconnectPeerAsync(peerId).ConfigureAwait(false);

        if (connection != null)
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        MeshStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RevokeAndUnpairPeerAsync(PeerId peerId, CancellationToken ct = default)
    {
        await _hostShare.RevokePeerAsync(peerId).ConfigureAwait(false);
        await _peerStore.RemoveTrustedPeerAsync(peerId, ct).ConfigureAwait(false);
        _peerCatalogs.TryRemove(peerId, out _);
        _pendingOfferTimestamps.TryRemove(peerId, out _);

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

    public bool IsPeerConnectedOrConnecting(PeerId peerId)
    {
        return _peerLinks.TryGetValue(peerId, out var entry) &&
               (entry.IsOnline || entry.Status == PeerLinkStatus.Connecting || entry.Connection != null);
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

    private void ActivateFastSignalingWindow(TimeSpan duration)
    {
        long target = DateTimeOffset.UtcNow.Add(duration).UtcTicks;
        while (true)
        {
            long current = Interlocked.Read(ref _fastPollUntilUtcTicks);
            if (target <= current)
            {
                break;
            }
            if (Interlocked.CompareExchange(ref _fastPollUntilUtcTicks, target, current) == current)
            {
                break;
            }
        }
    }

    private async Task ConnectToTrustedPeerInBackgroundAsync(PeerId peerId, CancellationToken ct)
    {
        try
        {
            await ConnectToPeerAsync(peerId, ct).ConfigureAwait(false);
        }
        catch
        {
            // Keep background startup/pairing attempts non-fatal; explicit UI connect reports exceptions.
        }
    }

    private async Task ReconnectSavedPeersAsync(CancellationToken ct)
    {
        try
        {
            await PollSignalingOnceAsync(ct).ConfigureAwait(false);
        }
        catch { }

        foreach (var entry in _peerLinks.Values)
        {
            if (ct.IsCancellationRequested ||
                entry.Trust.IsRevoked ||
                entry.IsOnline ||
                entry.Connection != null ||
                entry.Status == PeerLinkStatus.Connecting)
            {
                continue;
            }

            await ConnectToTrustedPeerInBackgroundAsync(entry.Trust.Id, ct).ConfigureAwait(false);
        }
    }

    private void AttachPeerConnection(TrustedPeerRecord trust, IPeerConnection connection)
    {
        var entry = _peerLinks.GetOrAdd(trust.Id, _ => new PeerLinkEntry { Trust = trust });
        var previousConnection = entry.Connection;
        entry.Connection = connection;
        entry.Status = connection.IsConnected ? PeerLinkStatus.Connected : PeerLinkStatus.Connecting;
        entry.StatusDetail = connection.IsConnected ? null : "Finalizing encrypted DataChannels...";

        if (previousConnection != null && !ReferenceEquals(previousConnection, connection))
        {
            _ = SafeDisposeConnectionAsync(previousConnection);
        }

        _hostShare.RegisterPeerConnection(entry.Trust, connection);

        int readySignaled = 0;

        void NotifyConnectionReady()
        {
            if (Interlocked.Exchange(ref readySignaled, 1) != 0)
            {
                return;
            }

            if (ReferenceEquals(entry.Connection, connection))
            {
                entry.Status = PeerLinkStatus.Connected;
                entry.StatusDetail = null;
            }

            LogDiagnostic($"Connected to peer {ShortId(entry.Trust.Id)} via {connection.LinkType}");
            _pendingOfferTimestamps.TryRemove(entry.Trust.Id, out _);
            _lastAcceptedOfferTimestamps.TryRemove(entry.Trust.Id, out _);
            _ = SyncCatalogWithPeerAsync(entry.Trust, connection, _lifetimeCts.Token);
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }

        EventHandler? onConnected = null;
        EventHandler<ReadOnlyMemory<byte>>? onControl = null;
        EventHandler<ReadOnlyMemory<byte>>? onBulk = null;
        EventHandler<string>? onDisconnected = null;

        onControl = (_, bytes) =>
        {
            _ = HandleIncomingControlAsync(entry.Trust, connection, bytes.ToArray());
        };

        onBulk = (_, bytes) =>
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

        onConnected = (_, _) =>
        {
            if (onConnected != null)
            {
                connection.Connected -= onConnected;
            }
            NotifyConnectionReady();
        };

        onDisconnected = (_, reason) =>
        {
            if (onConnected != null) connection.Connected -= onConnected;
            if (onControl != null) connection.ControlMessageReceived -= onControl;
            if (onBulk != null) connection.BulkFrameReceived -= onBulk;
            if (onDisconnected != null) connection.Disconnected -= onDisconnected;

            if (ReferenceEquals(entry.Connection, connection))
            {
                entry.Connection = null;
                entry.Status = PeerLinkStatus.Offline;
                entry.StatusDetail = string.IsNullOrWhiteSpace(reason) ? null : reason;
            }
            _ = HandlePeerCleanupAfterDisconnectAsync(entry.Trust.Id);
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        };

        connection.ControlMessageReceived += onControl;
        connection.BulkFrameReceived += onBulk;
        connection.Disconnected += onDisconnected;

        if (connection.IsConnected)
        {
            NotifyConnectionReady();
        }
        else
        {
            connection.Connected += onConnected;
            // Re-check in case Connected raced between wiring handlers and checking IsConnected.
            if (connection.IsConnected)
            {
                connection.Connected -= onConnected;
                NotifyConnectionReady();
            }
        }
    }

    private async Task<PeerLinkEndpoints> ResolveEffectiveEndpointsAsync(CancellationToken ct)
    {
        PeerLinkEndpoints baseEndpoints = _endpoints;
        if (!string.IsNullOrWhiteSpace(baseEndpoints.TurnServerUrl) ||
            baseEndpoints.RelayServers is { Count: > 0 } ||
            !_signaling.IsConfigured)
        {
            return baseEndpoints;
        }

        if (_cachedProxyRelayServers.Count > 0 && DateTimeOffset.UtcNow < _cachedProxyIceExpiryUtc)
        {
            return baseEndpoints with { RelayServers = _cachedProxyRelayServers };
        }

        await _iceFetchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedProxyRelayServers.Count > 0 && DateTimeOffset.UtcNow < _cachedProxyIceExpiryUtc)
            {
                return baseEndpoints with { RelayServers = _cachedProxyRelayServers };
            }

            if (_cachedProxyRelayServers.Count == 0 && DateTimeOffset.UtcNow < _cachedProxyIceExpiryUtc)
            {
                return baseEndpoints;
            }

            IceServerConfigResponse? cfg = null;
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    using var fetchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    fetchCts.CancelAfter(TimeSpan.FromSeconds(15));
                    cfg = await _signaling.FetchIceServersAsync(fetchCts.Token).ConfigureAwait(false);
                    if (cfg != null)
                    {
                        break;
                    }
                    LogDiagnostic($"ICE relay fetch attempt {attempt} returned null.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogDiagnostic($"ICE relay fetch attempt {attempt} failed: {ex.Message}");
                }

                if (attempt == 1 && !ct.IsCancellationRequested)
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
            }

            if (cfg is { Configured: true, IceServers.Count: > 0 })
            {
                _proxyTurnQuotaExceeded = false;
                _lastIceFetchFailed = false;
                _cachedProxyRelayServers = cfg.IceServers;
                int safeTtlSec = Math.Clamp((int)(cfg.TtlSeconds * 0.75), 60, 43200);
                _cachedProxyIceExpiryUtc = DateTimeOffset.UtcNow.AddSeconds(safeTtlSec);
                LogDiagnostic($"ICE relay fetched: {CountRelayUrls(baseEndpoints with { RelayServers = cfg.IceServers })} URL(s), ttl={cfg.TtlSeconds}s");
                return baseEndpoints with { RelayServers = _cachedProxyRelayServers };
            }

            _cachedProxyRelayServers = Array.Empty<IceServerDescriptor>();
            if (cfg == null)
            {
                _lastIceFetchFailed = true;
                _proxyTurnQuotaExceeded = false;
                _cachedProxyIceExpiryUtc = DateTimeOffset.UtcNow.AddSeconds(30);
                LogDiagnostic("ICE relay unavailable (transient fetch failure/timeout); proceeding with STUN only for 30s.");
            }
            else
            {
                _lastIceFetchFailed = false;
                _proxyTurnQuotaExceeded = cfg.QuotaExceeded;
                _cachedProxyIceExpiryUtc = DateTimeOffset.UtcNow.AddMinutes(5);
                LogDiagnostic($"ICE relay disabled by proxy (configured={cfg.Configured}, quotaExceeded={cfg.QuotaExceeded}).");
            }
            return baseEndpoints;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _lastIceFetchFailed = true;
            _cachedProxyIceExpiryUtc = DateTimeOffset.UtcNow.AddSeconds(30);
            LogDiagnostic($"ICE relay resolution error: {ex.Message}");
            return baseEndpoints;
        }
        finally
        {
            _iceFetchLock.Release();
        }
    }

    private static string ShortId(PeerId id) =>
        id.Value.Length > 8 ? id.Value[..8] : id.Value;

    private static int CountRelayUrls(PeerLinkEndpoints endpoints)
    {
        if (endpoints.RelayServers == null) return 0;
        int total = 0;
        foreach (var r in endpoints.RelayServers)
        {
            total += r.Urls?.Count ?? 0;
        }
        return total;
    }

    private static string SummarizeSdpCandidates(string sdp)
    {
        int host = 0, srflx = 0, relay = 0;
        foreach (string line in sdp.Split('\n'))
        {
            if (!line.Contains("candidate:", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains("typ relay", StringComparison.OrdinalIgnoreCase)) relay++;
            else if (line.Contains("typ srflx", StringComparison.OrdinalIgnoreCase)) srflx++;
            else if (line.Contains("typ host", StringComparison.OrdinalIgnoreCase)) host++;
        }
        return $"host={host},srflx={srflx},relay={relay}";
    }

    private async Task HandlePeerCleanupAfterDisconnectAsync(PeerId peerId)
    {
        try
        {
            if (_viewer.ActivePeerId == peerId)
            {
                await _viewer.StopAsync().ConfigureAwait(false);
            }
            await _hostShare.DisconnectPeerAsync(peerId).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task SafeDisposeConnectionAsync(IPeerConnection conn)
    {
        try
        {
            await conn.DisposeAsync().ConfigureAwait(false);
        }
        catch { }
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

            if (_hostShare.IsSharingEnabled && !trust.IsRevoked && trust.Permissions.HasFlag(SharePermissions.BrowseCatalog))
            {
                var localSnap = _localCatalog.BuildLocalCatalogSnapshot(identity.Id, trust.Id, trust);
                var pushBytes = WireControlEnvelope.Encode(ControlMessageTypes.CatalogResponse, new CatalogSyncResponseMessage(localSnap));
                await connection.SendControlAsync(pushBytes, ct).ConfigureAwait(false);
            }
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
                if (!_hostShare.IsSharingEnabled || trust.IsRevoked || !trust.Permissions.HasFlag(SharePermissions.BrowseCatalog))
                {
                    return;
                }

                var localSnap = _localCatalog.BuildLocalCatalogSnapshot(_identity.Id, trust.Id, trust);
                var resp = WireControlEnvelope.Encode(ControlMessageTypes.CatalogResponse, new CatalogSyncResponseMessage(localSnap));
                await connection.SendControlAsync(resp, _lifetimeCts.Token).ConfigureAwait(false);
                return;
            }

            if (envelope.Type == ControlMessageTypes.CatalogResponse)
            {
                var catRes = envelope.DeserializePayload<CatalogSyncResponseMessage>();
                if (catRes?.Snapshot != null && catRes.Snapshot.OwnerPeerId == trust.Id)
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

            if (envelope.Type == ControlMessageTypes.PeerDisconnecting)
            {
                await DisconnectPeerCoreAsync(trust.Id, notifyRemote: false).ConfigureAwait(false);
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

        await _pollLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_identity == null || !_signaling.IsConfigured || _peerLinks.IsEmpty)
            {
                return;
            }

            var envelopes = await _signaling.PollSignalsAsync(_identity.Id, ct).ConfigureAwait(false);
            foreach (var env in envelopes)
            {
                try
                {
                    await ProcessSignalingEnvelopeAsync(env, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Isolate malformed/expired signal envelopes so remaining peers still connect.
                }
            }
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task PollSignalingBurstThenMarkTimeoutAsync(PeerId peerId, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(25), ct).ConfigureAwait(false);
            if (_peerLinks.TryGetValue(peerId, out var entry) && entry.Status == PeerLinkStatus.Connecting)
            {
                entry.Status = PeerLinkStatus.Offline;
                entry.StatusDetail = _proxyTurnQuotaExceeded
                    ? "Shared monthly relay quota reached. Use Tailscale/ZeroTier or personal TURN in Lumex Settings."
                    : _lastIceFetchFailed
                        ? "Could not reach relay service (retry in a moment or use Tailscale/ZeroTier in Lumex Settings)."
                        : "Peer did not respond (if mobile hotspot blocks UDP, try Tailscale/ZeroTier in Lumex Settings).";
                LogDiagnostic($"Connect timed out for peer {ShortId(peerId)} (quotaExceeded={_proxyTurnQuotaExceeded}, iceFetchFailed={_lastIceFetchFailed}).");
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

                bool fastMode = DateTimeOffset.UtcNow.UtcTicks < Interlocked.Read(ref _fastPollUntilUtcTicks) ||
                                _peerLinks.Values.Any(p => p.Status == PeerLinkStatus.Connecting);
                TimeSpan delay = fastMode
                    ? TimeSpan.FromMilliseconds(750)
                    : _peerLinks.Values.Any(p => !p.Trust.IsRevoked && !p.IsOnline)
                        ? TimeSpan.FromSeconds(4)
                        : TimeSpan.FromSeconds(10);

                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task ProcessSignalingEnvelopeAsync(SignalingEnvelope env, CancellationToken ct)
    {
        if (_identity == null ||
            env.ToPeerId != _identity.Id ||
            !_peerLinks.TryGetValue(env.FromPeerId, out var entry) ||
            entry.Trust.IsRevoked)
        {
            return;
        }

        if (Math.Abs((DateTimeOffset.UtcNow - env.CreatedAtUtc).TotalMinutes) > 5.0 ||
            !TryMarkSignalSeen(env.MessageId))
        {
            return;
        }

        try
        {
            if (env.Kind == "offer")
            {
                string payload = UnsealEnvelopePayload(env, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                if (string.IsNullOrEmpty(payload))
                {
                    return;
                }

                if (entry.IsOnline)
                {
                    return;
                }

                // Ignore duplicate inbound offers arriving while our fresh Answer is still handshaking.
                if (entry.Connection != null &&
                    entry.Status == PeerLinkStatus.Connecting &&
                    _lastAcceptedOfferTimestamps.TryGetValue(env.FromPeerId, out var acceptedAt) &&
                    (DateTimeOffset.UtcNow - acceptedAt) < TimeSpan.FromSeconds(10))
                {
                    LogDiagnostic($"Ignoring duplicate offer from {ShortId(env.FromPeerId)} while active answer is handshaking.");
                    return;
                }

                // Deterministic WebRTC glare tie-breaker: impolite peer keeps its fresh outbound offer; polite peer yields.
                if (!entry.IsOnline &&
                    _pendingOfferTimestamps.TryGetValue(env.FromPeerId, out var offerSentAt) &&
                    (DateTimeOffset.UtcNow - offerSentAt) < TimeSpan.FromSeconds(12) &&
                    string.CompareOrdinal(_identity.Id.Value, env.FromPeerId.Value) > 0)
                {
                    return;
                }

                PeerLinkEndpoints effectiveEndpoints = await ResolveEffectiveEndpointsAsync(ct).ConfigureAwait(false);
                _lastAcceptedOfferTimestamps[env.FromPeerId] = DateTimeOffset.UtcNow;
                var (conn, answer) = await _transport.AcceptOfferAsync(_identity.Id, env.FromPeerId, payload, effectiveEndpoints, ct).ConfigureAwait(false);
                LogDiagnostic($"Answer created for peer {ShortId(env.FromPeerId)} (offer:{SummarizeSdpCandidates(payload)} -> answer:{SummarizeSdpCandidates(answer)})");
                _pendingOfferTimestamps.TryRemove(env.FromPeerId, out _);
                AttachPeerConnection(entry.Trust, conn);

                string answerMsgId = Guid.NewGuid().ToString("N");
                var answerCreatedAt = DateTimeOffset.UtcNow;
                string cipher = SealEnvelopePayload(answer, _identity.Id, env.FromPeerId, "answer", answerMsgId, answerCreatedAt, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                await _signaling.PostSignalAsync(
                    new SignalingEnvelope(answerMsgId, _identity.Id, env.FromPeerId, "answer", cipher, answerCreatedAt),
                    ct).ConfigureAwait(false);
                ActivateFastSignalingWindow(TimeSpan.FromSeconds(20));
            }
            else if (env.Kind == "answer")
            {
                string payload = UnsealEnvelopePayload(env, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
                if (string.IsNullOrEmpty(payload))
                {
                    return;
                }

                _pendingOfferTimestamps.TryRemove(env.FromPeerId, out _);
                var conn = await _transport.CompleteOfferAsync(env.FromPeerId, env.FromPeerId.Value, payload, ct).ConfigureAwait(false);
                AttachPeerConnection(entry.Trust, conn);
            }
            else if (env.Kind == "candidate")
            {
                string payload = UnsealEnvelopePayload(env, entry.Trust.PublicKeyBase64, _identity.PrivateKeyPkcs8Base64);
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
            LogDiagnostic($"ProcessSignalingEnvelopeAsync({env.Kind}) failed for {ShortId(env.FromPeerId)}: {ex.Message}");
            MeshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool TryMarkSignalSeen(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        lock (_seenSignalSync)
        {
            if (!_seenSignalIds.Add(messageId))
            {
                return false;
            }

            _seenSignalOrder.Enqueue(messageId);
            while (_seenSignalOrder.Count > MaxSeenSignalIds)
            {
                _seenSignalIds.Remove(_seenSignalOrder.Dequeue());
            }

            return true;
        }
    }

    /// <summary>
    /// Seals signaling payloads with ephemeral ECDH P-256 + static ECDH P-256 (forward secrecy),
    /// directional HKDF info, and AES-GCM Associated Data bound to envelope metadata (anti-replay/reflection).
    /// </summary>
    internal static string SealEnvelopePayload(
        string plaintext,
        PeerId fromPeerId,
        PeerId toPeerId,
        string kind,
        string messageId,
        DateTimeOffset createdAtUtc,
        string peerPublicKeyBase64,
        string localPrivateKeyPkcs8Base64)
    {
        byte[] aad = BuildEnvelopeAad(fromPeerId, toPeerId, kind, messageId, createdAtUtc);
        byte[] localPrivBytes = Convert.FromBase64String(localPrivateKeyPkcs8Base64);
        byte[] ephemSecret = Array.Empty<byte>();
        byte[] staticSecret = Array.Empty<byte>();
        byte[] ikm = Array.Empty<byte>();
        byte[] key = Array.Empty<byte>();
        try
        {
            using var localStatic = ECDiffieHellman.Create();
            localStatic.ImportPkcs8PrivateKey(localPrivBytes, out _);

            using var peerStatic = ECDiffieHellman.Create();
            peerStatic.ImportSubjectPublicKeyInfo(Convert.FromBase64String(peerPublicKeyBase64), out _);

            using var ephem = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            byte[] ephemSpki = ephem.PublicKey.ExportSubjectPublicKeyInfo();

            ephemSecret = ephem.DeriveRawSecretAgreement(peerStatic.PublicKey);
            staticSecret = localStatic.DeriveRawSecretAgreement(peerStatic.PublicKey);
            ikm = new byte[ephemSecret.Length + staticSecret.Length];
            ephemSecret.CopyTo(ikm, 0);
            staticSecret.CopyTo(ikm, ephemSecret.Length);

            key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, info: aad);
            byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] cipher = new byte[plainBytes.Length];
            byte[] tag = new byte[16];

            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plainBytes, cipher, tag, aad);

            byte[] packed = new byte[2 + ephemSpki.Length + 12 + 16 + cipher.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(packed.AsSpan(0, 2), (ushort)ephemSpki.Length);
            ephemSpki.CopyTo(packed, 2);
            nonce.CopyTo(packed, 2 + ephemSpki.Length);
            tag.CopyTo(packed, 2 + ephemSpki.Length + 12);
            cipher.CopyTo(packed, 2 + ephemSpki.Length + 28);
            return "v2:" + Convert.ToBase64String(packed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(localPrivBytes);
            CryptographicOperations.ZeroMemory(ephemSecret);
            CryptographicOperations.ZeroMemory(staticSecret);
            CryptographicOperations.ZeroMemory(ikm);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal static string UnsealEnvelopePayload(
        SignalingEnvelope envelope,
        string peerPublicKeyBase64,
        string localPrivateKeyPkcs8Base64)
    {
        if (string.IsNullOrEmpty(envelope.CiphertextBase64) ||
            !envelope.CiphertextBase64.StartsWith("v2:", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        byte[] localPrivBytes = Array.Empty<byte>();
        byte[] ephemSecret = Array.Empty<byte>();
        byte[] staticSecret = Array.Empty<byte>();
        byte[] ikm = Array.Empty<byte>();
        byte[] key = Array.Empty<byte>();
        try
        {
            byte[] packed = Convert.FromBase64String(envelope.CiphertextBase64[3..]);
            if (packed.Length < 30)
            {
                return string.Empty;
            }

            int ephemLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(packed.AsSpan(0, 2));
            if (ephemLen <= 0 || ephemLen > 512 || packed.Length < 2 + ephemLen + 28)
            {
                return string.Empty;
            }

            byte[] aad = BuildEnvelopeAad(envelope.FromPeerId, envelope.ToPeerId, envelope.Kind, envelope.MessageId, envelope.CreatedAtUtc);
            localPrivBytes = Convert.FromBase64String(localPrivateKeyPkcs8Base64);

            using var localStatic = ECDiffieHellman.Create();
            localStatic.ImportPkcs8PrivateKey(localPrivBytes, out _);

            using var peerStatic = ECDiffieHellman.Create();
            peerStatic.ImportSubjectPublicKeyInfo(Convert.FromBase64String(peerPublicKeyBase64), out _);

            using var ephemPub = ECDiffieHellman.Create();
            ephemPub.ImportSubjectPublicKeyInfo(packed.AsSpan(2, ephemLen), out _);

            ephemSecret = localStatic.DeriveRawSecretAgreement(ephemPub.PublicKey);
            staticSecret = localStatic.DeriveRawSecretAgreement(peerStatic.PublicKey);
            ikm = new byte[ephemSecret.Length + staticSecret.Length];
            ephemSecret.CopyTo(ikm, 0);
            staticSecret.CopyTo(ikm, ephemSecret.Length);

            key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, info: aad);
            int headerLen = 2 + ephemLen;
            int cipherLen = packed.Length - headerLen - 28;
            byte[] plain = new byte[cipherLen];

            using var aes = new AesGcm(key, 16);
            aes.Decrypt(packed.AsSpan(headerLen, 12), packed.AsSpan(headerLen + 28), packed.AsSpan(headerLen + 12, 16), plain, aad);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(localPrivBytes);
            CryptographicOperations.ZeroMemory(ephemSecret);
            CryptographicOperations.ZeroMemory(staticSecret);
            CryptographicOperations.ZeroMemory(ikm);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] BuildEnvelopeAad(
        PeerId fromPeerId,
        PeerId toPeerId,
        string kind,
        string messageId,
        DateTimeOffset createdAtUtc) =>
        Encoding.UTF8.GetBytes($"LumexSignalV2|{fromPeerId.Value}|{toPeerId.Value}|{kind}|{messageId}|{createdAtUtc.ToUnixTimeSeconds()}");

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
    /// Fast deterministic shutdown designed to complete well inside MainWindow's exit timeout
    /// while closing active WebRTC DataChannels/PeerConnections cleanly.
    /// </summary>
    public Task ShutdownAsync(TimeSpan budget)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        Task? inFlight;
        lock (_initLock)
        {
            _shutdownTask ??= ShutdownCoreAsync(budget);
            inFlight = _shutdownTask;
        }

        return inFlight;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await ShutdownAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);

        try { _lifetimeCts.Dispose(); } catch { }
        try { _initLock.Dispose(); } catch { }
        try { _connectLock.Dispose(); } catch { }
        try { _pollLock.Dispose(); } catch { }
        try { _iceFetchLock.Dispose(); } catch { }
    }

    private async Task ShutdownCoreAsync(TimeSpan budget)
    {
        try { _lifetimeCts.Cancel(); } catch { }

        foreach (var kvp in _pendingPosters)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingPosters.Clear();

        using var cts = new CancellationTokenSource(budget);
        try
        {
            var notifyTasks = _peerLinks.Values
                .Where(l => l.IsOnline && l.Connection != null)
                .Select(async l =>
                {
                    try
                    {
                        byte[] msg = WireControlEnvelope.Encode(ControlMessageTypes.PeerDisconnecting, new { PeerId = _identity?.Id.Value });
                        await l.Connection!.SendControlAsync(msg, cts.Token).ConfigureAwait(false);
                    }
                    catch { }
                });
            await Task.WhenAll(notifyTasks).WaitAsync(TimeSpan.FromMilliseconds(150)).ConfigureAwait(false);
        }
        catch { }

        try
        {
            var peerCloseTasks = _peerLinks.Values
                .Select(l => l.Connection)
                .Where(c => c != null)
                .Select(c => SafeDisposeAsync(c!));

            await Task.WhenAll(
                _viewer.StopAsync(),
                SafeDisposeAsync(_hostShare),
                Task.WhenAll(peerCloseTasks)).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }

        try
        {
            await Task.WhenAll(
                SafeDisposeAsync(_transport),
                SafeDisposeAsync(_viewer)).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    private static async Task SafeDisposeAsync(IAsyncDisposable disposable)
    {
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch { }
    }
}
