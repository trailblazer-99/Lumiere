using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Protocol;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;

namespace Lumiere.Application.Streaming.Host;

public sealed record ActiveViewerSessionInfo(
    Guid SessionId,
    PeerId ViewerPeerId,
    string ViewerDisplayName,
    string MediaTitle,
    ActivePlaybackTier Tier,
    TransportLinkType LinkType,
    long BytesServed,
    DateTimeOffset StartedAtUtc,
    string ProfileLabel = "Full Direct",
    long CurrentUploadBps = 0,
    int PeerRttMs = 0);

public sealed record HostPerformanceSnapshot(
    bool IsSharingEnabled,
    bool AllowLiveTranscoding,
    int ActiveViewerCount,
    int ConnectedPeerCount,
    long TotalUploadBps,
    long TotalBytesServed,
    long MaxUploadBitsPerSecond,
    int MaxConcurrentPeers,
    int AverageRttMs);

/// <summary>
/// Headless Host media catalog and streaming coordinator. Completely decoupled from Host's local PlaybackSession.
/// </summary>
public sealed class HostShareManager : IAsyncDisposable
{
    private readonly IChunkFileReader _fileReader;
    private readonly ICanonicalShareResolver _shareResolver;
    private readonly IHardwareTranscoder _transcoder;
    private readonly IBandwidthLimiter _bandwidthLimiter;
    private readonly IHostPowerGuard _powerGuard;
    private readonly IMediaPosterProvider? _posterProvider;
    private readonly IAdaptiveSegmentCache? _adaptiveCache;
    private readonly IEmbeddedSubtitleExtractor? _embeddedSubtitleExtractor;

    private readonly ConcurrentDictionary<Guid, ActiveHostStream> _activeStreams = new();
    private readonly ConcurrentDictionary<PeerId, PeerRuntimeState> _connectedPeers = new();
    private readonly Dictionary<SharedTranscodeKey, SharedTranscodeEntry> _sharedTranscodes = new();
    private readonly object _policyLock = new();
    private readonly object _transcodeAdmissionLock = new();
    private readonly object _wakeLockSync = new();
    private const int MaxActiveStreamsPerPeer = 8;
    private const int MaxFanOutJoinSequence = 10;
    private int _reservedTranscodes;

    private ShareSessionPolicy _policy = new();
    private IDisposable? _wakeLock;
    private int _disposed;

    private readonly record struct SharedTranscodeKey(
        Guid VirtualMediaId,
        string ProfileId,
        bool VideoCopyOnly,
        long StartBucket2s,
        bool AllowHdr10Output);

    private sealed class SharedTranscodeEntry
    {
        public required SharedTranscodeKey Key { get; init; }
        public required ITranscodeSession Session { get; init; }
        public HashSet<Guid> SessionIds { get; } = new();
        public int MaxSeqServed;
        public bool IsDisposed;
    }

    private sealed class PeerRuntimeState
    {
        public required IPeerConnection Connection { get; init; }
        public required TrustedPeerRecord Trust { get; set; }
        public bool SupportsHdr10 { get; set; }
    }

    private sealed class ActiveHostStream : IAsyncDisposable
    {
        public required Guid SessionId { get; init; }
        public required PeerId ViewerPeerId { get; init; }
        public required string ViewerDisplayName { get; init; }
        public required ResolvedShareFile ResolvedFile { get; init; }
        public required ActivePlaybackTier Tier { get; set; }
        public required TransportLinkType LinkType { get; init; }
        public required DateTimeOffset StartedAtUtc { get; init; }
        public required IPeerConnection Connection { get; init; }
        public string ProfileLabel { get; set; } = "Full Direct";
        public ITranscodeSession? TranscodeSession { get; set; }
        public SharedTranscodeKey? SharedTranscodeKey { get; set; }
        public string? CachedProfileId { get; set; }
        public long CachedFileSizeBytes { get; set; }
        public DateTimeOffset CachedSourceLastModifiedUtc { get; set; }
        public int CachedStartSegmentOffset { get; set; }
        public int CachedTotalSegments { get; set; }

        private long _latestSeekEpoch;
        private long _bytesServed;
        private long _bytesWindow;
        private long _lastSampleTicks = Stopwatch.GetTimestamp();
        private long _lastSampledBps;
        private CancellationTokenSource _epochCts = new();
        private readonly object _epochLock = new();

        public uint LatestSeekEpoch => (uint)Interlocked.Read(ref _latestSeekEpoch);
        public long BytesServed => Interlocked.Read(ref _bytesServed);

        public void AddBytesServed(long count)
        {
            Interlocked.Add(ref _bytesServed, count);
            Interlocked.Add(ref _bytesWindow, count);
        }

        public long SampleUploadBps()
        {
            long now = Stopwatch.GetTimestamp();
            long prev = Interlocked.Exchange(ref _lastSampleTicks, now);
            double elapsedSec = (double)(now - prev) / Stopwatch.Frequency;
            if (elapsedSec < 0.2)
            {
                return Interlocked.Read(ref _lastSampledBps);
            }

            long bytes = Interlocked.Exchange(ref _bytesWindow, 0);
            long bps = bytes > 0 ? (long)((bytes * 8.0) / elapsedSec) : 0;
            Interlocked.Exchange(ref _lastSampledBps, bps);
            return bps;
        }

        public CancellationToken GetTokenForEpoch(uint requestEpoch)
        {
            lock (_epochLock)
            {
                if (requestEpoch < (uint)_latestSeekEpoch)
                {
                    return new CancellationToken(canceled: true);
                }

                return _epochCts.Token;
            }
        }

        public void AdvanceEpoch(uint newEpoch)
        {
            lock (_epochLock)
            {
                if (newEpoch <= (uint)_latestSeekEpoch)
                {
                    return;
                }

                Interlocked.Exchange(ref _latestSeekEpoch, newEpoch);
                var old = _epochCts;
                _epochCts = new CancellationTokenSource();
                try { old.Cancel(); } catch { }
                old.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (_epochLock)
            {
                try { _epochCts.Cancel(); } catch { }
                _epochCts.Dispose();
            }

            // Shared live transcode sessions are refcounted and disposed by HostShareManager.DetachTranscodeAsync.
            TranscodeSession = null;
            return ValueTask.CompletedTask;
        }
    }

    public HostShareManager(
        IChunkFileReader fileReader,
        ICanonicalShareResolver shareResolver,
        IHardwareTranscoder transcoder,
        IBandwidthLimiter bandwidthLimiter,
        IHostPowerGuard powerGuard,
        IMediaPosterProvider? posterProvider = null,
        IAdaptiveSegmentCache? adaptiveCache = null,
        IEmbeddedSubtitleExtractor? embeddedSubtitleExtractor = null)
    {
        _fileReader = fileReader;
        _shareResolver = shareResolver;
        _transcoder = transcoder;
        _bandwidthLimiter = bandwidthLimiter;
        _powerGuard = powerGuard;
        _posterProvider = posterProvider;
        _adaptiveCache = adaptiveCache;
        _embeddedSubtitleExtractor = embeddedSubtitleExtractor;
    }

    public IAdaptiveSegmentCache? AdaptiveCache => _adaptiveCache;

    public event EventHandler? ActiveViewersChanged;
    public event EventHandler<string>? DiagnosticLogged;

    private void LogDiagnostic(string message) => DiagnosticLogged?.Invoke(this, message);

    public ShareSessionPolicy Policy
    {
        get { lock (_policyLock) { return _policy; } }
    }

    public bool IsSharingEnabled { get; private set; } = true;

    public void UpdatePolicy(ShareSessionPolicy policy, bool isSharingEnabled = true)
    {
        lock (_policyLock)
        {
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        }

        IsSharingEnabled = isSharingEnabled;
        _bandwidthLimiter.SetLimitBitsPerSecond(policy.GlobalMaxUploadBitsPerSecond);
    }

    public IReadOnlyList<ActiveViewerSessionInfo> GetActiveViewers()
    {
        return _activeStreams.Values
            .Select(s => new ActiveViewerSessionInfo(
                s.SessionId,
                s.ViewerPeerId,
                s.ViewerDisplayName,
                s.ResolvedFile.Metadata.Title,
                s.Tier,
                s.LinkType,
                s.BytesServed,
                s.StartedAtUtc,
                s.ProfileLabel,
                s.SampleUploadBps(),
                s.Connection.CurrentRttMs))
            .OrderBy(s => s.StartedAtUtc)
            .ToList();
    }

    public HostPerformanceSnapshot GetPerformanceSnapshot()
    {
        var policy = Policy;
        var viewers = GetActiveViewers();
        long totalBps = viewers.Sum(v => v.CurrentUploadBps);
        long totalServed = viewers.Sum(v => v.BytesServed);
        var connected = _connectedPeers.Values.Where(p => p.Connection.IsConnected).ToList();
        int avgRtt = connected.Count > 0 ? (int)Math.Round(connected.Average(p => p.Connection.CurrentRttMs)) : 0;

        return new HostPerformanceSnapshot(
            IsSharingEnabled,
            policy.AllowLiveTranscoding,
            viewers.Count,
            connected.Count,
            totalBps,
            totalServed,
            policy.GlobalMaxUploadBitsPerSecond,
            policy.MaxConcurrentPeers,
            avgRtt);
    }

    public void SyncTrustedPeers(IEnumerable<TrustedPeerRecord> trustedPeers)
    {
        var snapshot = trustedPeers.ToList();
        _shareResolver.UpdatePeerAcls(snapshot);
        foreach (var peer in snapshot)
        {
            if (_connectedPeers.TryGetValue(peer.Id, out var state))
            {
                state.Trust = peer;
            }
        }
    }

    public void RegisterPeerConnection(TrustedPeerRecord trust, IPeerConnection connection)
    {
        _connectedPeers[trust.Id] = new PeerRuntimeState
        {
            Connection = connection,
            Trust = trust
        };
    }

    public void UpdatePeerTrust(TrustedPeerRecord trust)
    {
        if (_connectedPeers.TryGetValue(trust.Id, out var state))
        {
            state.Trust = trust;
        }
    }

    public Task DisconnectPeerAsync(PeerId peerId) =>
        ClearPeerRuntimeStateAsync(peerId);

    public Task RevokePeerAsync(PeerId peerId) =>
        ClearPeerRuntimeStateAsync(peerId);

    private async Task ClearPeerRuntimeStateAsync(PeerId peerId)
    {
        var sessionsToKill = _activeStreams.Values
            .Where(s => s.ViewerPeerId == peerId)
            .Select(s => s.SessionId)
            .ToList();

        foreach (var sid in sessionsToKill)
        {
            await CloseStreamSessionAsync(sid).ConfigureAwait(false);
        }

        if (_connectedPeers.TryRemove(peerId, out var state))
        {
            try
            {
                await state.Connection.DisposeAsync().ConfigureAwait(false);
            }
            catch { }
        }

        ActiveViewersChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task HandleControlMessageAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        WireControlEnvelope envelope,
        CancellationToken ct)
    {
        switch (envelope.Type)
        {
            case ControlMessageTypes.PreflightRequest:
                var preReq = envelope.DeserializePayload<PreflightRequestMessage>();
                if (preReq != null)
                {
                    await HandlePreflightAsync(fromPeerId, trust, connection, preReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.RangeBatchRequest:
                var rangeReq = envelope.DeserializePayload<RangeBatchRequestMessage>();
                if (rangeReq != null)
                {
                    await HandleRangeBatchAsync(fromPeerId, trust, connection, rangeReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.CancelBeforeEpoch:
                var cancelMsg = envelope.DeserializePayload<CancelBeforeEpochMessage>();
                if (cancelMsg != null && _activeStreams.TryGetValue(cancelMsg.SessionId, out var streamToCancel) && streamToCancel.ViewerPeerId == fromPeerId)
                {
                    streamToCancel.AdvanceEpoch(cancelMsg.NewSeekEpoch);
                }
                break;

            case ControlMessageTypes.TranscodeOpenRequest:
                var transReq = envelope.DeserializePayload<TranscodeOpenRequestMessage>();
                if (transReq != null)
                {
                    await HandleTranscodeOpenAsync(fromPeerId, trust, connection, transReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.SegmentRequest:
                var segReq = envelope.DeserializePayload<SegmentRequestMessage>();
                if (segReq != null)
                {
                    await HandleSegmentRequestAsync(fromPeerId, trust, connection, segReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.SubtitleRequest:
                var subReq = envelope.DeserializePayload<SubtitleRequestMessage>();
                if (subReq != null)
                {
                    await HandleSubtitleRequestAsync(fromPeerId, trust, connection, subReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.PosterRequest:
                var posterReq = envelope.DeserializePayload<PosterRequestMessage>();
                if (posterReq != null)
                {
                    await HandlePosterRequestAsync(fromPeerId, trust, connection, posterReq, ct).ConfigureAwait(false);
                }
                break;

            case ControlMessageTypes.StreamClose:
                var closeMsg = envelope.DeserializePayload<StreamCloseMessage>();
                if (closeMsg != null && _activeStreams.TryGetValue(closeMsg.SessionId, out var owned) && owned.ViewerPeerId == fromPeerId)
                {
                    await CloseStreamSessionAsync(closeMsg.SessionId).ConfigureAwait(false);
                }
                break;
        }
    }

    private async Task HandlePreflightAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        PreflightRequestMessage req,
        CancellationToken ct)
    {
        if (!IsSharingEnabled || trust.IsRevoked)
        {
            await SendPreflightDeniedAsync(connection, "Host sharing is paused or peer access was revoked.", ct).ConfigureAwait(false);
            return;
        }

        if (!_shareResolver.TryResolveMedia(req.VirtualMediaId, fromPeerId, out var resolved))
        {
            await SendPreflightDeniedAsync(connection, "Requested media is not shared with this peer.", ct).ConfigureAwait(false);
            return;
        }

        var policy = Policy;
        int distinctViewers = _activeStreams.Values.Select(s => s.ViewerPeerId).Distinct().Count();
        bool alreadyActive = _activeStreams.Values.Any(s => s.ViewerPeerId == fromPeerId);
        if (!alreadyActive && distinctViewers >= policy.MaxConcurrentPeers)
        {
            await SendPreflightDeniedAsync(connection, $"Host maximum concurrent peer limit ({policy.MaxConcurrentPeers}) reached.", ct).ConfigureAwait(false);
            return;
        }

        if (_connectedPeers.TryGetValue(fromPeerId, out var peerState))
        {
            peerState.SupportsHdr10 = req.ViewerCapabilities.SupportsHdr10;
        }

        bool allowTranscode = policy.AllowLiveTranscoding &&
                              trust.AllowLiveTranscode &&
                              trust.Permissions.HasFlag(SharePermissions.StreamVariable);

        var decision = PlaybackTierSelector.SelectInitialTier(
            resolved.Metadata,
            req.ViewerCapabilities,
            req.Preference,
            connection.LinkType,
            probedThroughputBps: req.ProbedThroughputBps,
            hostAllowsLiveTranscode: allowTranscode,
            viewerSupportsDirectOverRelayOverride: req.OverrideDirectOverRelay);

        LogDiagnostic($"Host Preflight: peer={(fromPeerId.Value.Length > 8 ? fromPeerId.Value[..8] : fromPeerId.Value)}, link={connection.LinkType}, pref={req.Preference}, probedBps={req.ProbedThroughputBps?.ToString() ?? "null"}, tier={decision.SelectedTier}, profile={decision.InitialVariableProfile?.Id ?? "none"}, allowTranscode={allowTranscode}");

        var response = new PreflightResponseMessage(
            Allowed: decision.CanStream,
            Manifest: resolved.Metadata,
            RecommendedTier: decision.SelectedTier,
            InitialProfile: decision.InitialVariableProfile,
            Ladder: AbrProfile.StandardLadder,
            LinkType: connection.LinkType,
            HostAllowsLiveTranscode: allowTranscode,
            WarningMessage: decision.WarningMessage,
            DenialReason: decision.DenialReason);

        var bytes = WireControlEnvelope.Encode(ControlMessageTypes.PreflightResponse, response);
        await connection.SendControlAsync(bytes, ct).ConfigureAwait(false);
    }

    private async Task HandleRangeBatchAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        RangeBatchRequestMessage req,
        CancellationToken ct)
    {
        if (!IsSharingEnabled || trust.IsRevoked || !trust.Permissions.HasFlag(SharePermissions.StreamDirect))
        {
            return;
        }

        var stream = GetOrCreateDirectSession(req.SessionId, fromPeerId, trust, connection, req.VirtualMediaId);
        if (stream == null)
        {
            return;
        }

        var epochToken = stream.GetTokenForEpoch(req.SeekEpoch);
        if (epochToken.IsCancellationRequested)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, epochToken);
        var token = linked.Token;

        int chunkCount = Math.Clamp(req.ChunkCount, 1, 32);
        int chunkSize = Math.Clamp(req.ChunkSizeBytes, 64 * 1024, ByteRangeRequest.MaxChunkSizeBytes);
        long totalSize = stream.ResolvedFile.Metadata.FileSizeBytes;

        byte[] rented = ArrayPool<byte>.Shared.Rent(BulkFrameHeader.EncodedSize + chunkSize);
        try
        {
            for (int i = 0; i < chunkCount; i++)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                long currentOffset = checked(req.StartOffset + ((long)i * chunkSize));
                if (currentOffset >= totalSize)
                {
                    break;
                }

                var rangeReq = new ByteRangeRequest(
                    req.VirtualMediaId,
                    req.FirstRequestId + (ulong)i,
                    req.SeekEpoch,
                    currentOffset,
                    chunkSize);

                int toRead = rangeReq.ClampLength(totalSize);
                if (toRead <= 0)
                {
                    break;
                }

                int read = await _fileReader.ReadAsync(
                    stream.ResolvedFile.CanonicalPath,
                    currentOffset,
                    rented.AsMemory(BulkFrameHeader.EncodedSize, toRead),
                    token).ConfigureAwait(false);

                if (read <= 0)
                {
                    break;
                }

                await _bandwidthLimiter.WaitForBudgetAsync(read, token).ConfigureAwait(false);

                bool isEos = currentOffset + read >= totalSize;
                var header = new BulkFrameHeader(
                    BulkFrameKind.DirectRangeChunk,
                    req.SessionId,
                    rangeReq.RequestId,
                    req.SeekEpoch,
                    currentOffset,
                    totalSize,
                    read,
                    isEos);

                BulkFrameHeader.Write(rented.AsSpan(0, BulkFrameHeader.EncodedSize), in header);
                await connection.SendBulkFrameAsync(
                    rented.AsMemory(0, BulkFrameHeader.EncodedSize + read),
                    token).ConfigureAwait(false);

                stream.AddBytesServed(read);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on instant seek cancellation.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private async Task HandleTranscodeOpenAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        TranscodeOpenRequestMessage req,
        CancellationToken ct)
    {
        var policy = Policy;
        bool allowed = IsSharingEnabled &&
                       !trust.IsRevoked &&
                       policy.AllowLiveTranscoding &&
                       trust.AllowLiveTranscode &&
                       trust.Permissions.HasFlag(SharePermissions.StreamVariable);

        if (!allowed)
        {
            var denied = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Disabled", 2.0, "Host has disabled live transcoding."));
            await connection.SendControlAsync(denied, ct).ConfigureAwait(false);
            return;
        }

        if (!_shareResolver.TryResolveMedia(req.VirtualMediaId, fromPeerId, out var resolved))
        {
            var missing = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Unavailable", 2.0, "Media item is no longer available."));
            await connection.SendControlAsync(missing, ct).ConfigureAwait(false);
            return;
        }

        if (!double.IsFinite(req.StartSeconds) || req.StartSeconds < 0)
        {
            var badStart = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Invalid", 2.0, "Invalid start position."));
            await connection.SendControlAsync(badStart, ct).ConfigureAwait(false);
            return;
        }

        double maxStart = resolved.Metadata.Duration.TotalSeconds > 0
            ? Math.Max(0.0, resolved.Metadata.Duration.TotalSeconds - 0.5)
            : req.StartSeconds;
        double safeStartSeconds = Math.Min(req.StartSeconds, maxStart);

        if (_activeStreams.TryGetValue(req.SessionId, out var existingStream) && existingStream.ViewerPeerId != fromPeerId)
        {
            var forbidden = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Forbidden", 2.0, "Session belongs to another peer."));
            await connection.SendControlAsync(forbidden, ct).ConfigureAwait(false);
            return;
        }

        if (existingStream == null && !CanAdmitNewSession(fromPeerId, policy))
        {
            var full = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Busy", 2.0, $"Host max concurrent peers ({policy.MaxConcurrentPeers}) or session limit reached."));
            await connection.SendControlAsync(full, ct).ConfigureAwait(false);
            return;
        }

        var profile = AbrProfile.StandardLadder.FirstOrDefault(p => string.Equals(p.Id, req.ProfileId, StringComparison.OrdinalIgnoreCase))
                      ?? AbrProfile.StandardLadder[2];
        bool viewerSupportsHdr10 = _connectedPeers.TryGetValue(fromPeerId, out var runtimePeer) && runtimePeer.SupportsHdr10;
        // Enable HDR10 from 1080p High onwards (TargetAudioBps >= 256 kbps matches 1080p_high, 1440p_bal, 1440p_high, 4k).
        bool allowHdr10Output = !req.VideoCopyOnly &&
                                viewerSupportsHdr10 &&
                                profile.MaxHeight >= 1080 &&
                                profile.TargetAudioBps >= 256_000;

        // 1. Serve pre-optimized adaptive copy directly from disk cache when available (bypasses GPU slots completely).
        if (!req.VideoCopyOnly &&
            _adaptiveCache != null &&
            TryGetSourceFileStamp(resolved.CanonicalPath, out long sourceFileSize, out var sourceLastModUtc) &&
            _adaptiveCache.TryGetCachedProfile(req.VirtualMediaId, profile.Id, sourceFileSize, sourceLastModUtc, out var cachedMeta) &&
            (!cachedMeta.OutputIsHdr || viewerSupportsHdr10) &&
            _adaptiveCache.TryGetCachedInit(req.VirtualMediaId, profile.Id, sourceFileSize, sourceLastModUtc, out var cachedInit) &&
            !cachedInit.IsEmpty)
        {
            var cachedStream = _activeStreams.GetOrAdd(req.SessionId, _ => new ActiveHostStream
            {
                SessionId = req.SessionId,
                ViewerPeerId = fromPeerId,
                ViewerDisplayName = trust.DisplayName,
                ResolvedFile = resolved,
                Tier = ActivePlaybackTier.VariableSegmented,
                LinkType = connection.LinkType,
                StartedAtUtc = DateTimeOffset.UtcNow,
                Connection = connection,
                ProfileLabel = $"{profile.Label} (Cached)"
            });

            if (cachedStream.ViewerPeerId != fromPeerId)
            {
                var forbidden = WireControlEnvelope.Encode(
                    ControlMessageTypes.TranscodeOpenResponse,
                    new TranscodeOpenResponseMessage(req.SessionId, false, "Forbidden", 2.0, "Session belongs to another peer."));
                await connection.SendControlAsync(forbidden, ct).ConfigureAwait(false);
                return;
            }

            await DetachTranscodeAsync(cachedStream).ConfigureAwait(false);
            EnsureWakeLock();
            cachedStream.Tier = ActivePlaybackTier.VariableSegmented;
            cachedStream.ProfileLabel = $"{profile.Label} (Cached)";
            cachedStream.CachedProfileId = profile.Id;
            cachedStream.CachedFileSizeBytes = sourceFileSize;
            cachedStream.CachedSourceLastModifiedUtc = sourceLastModUtc;
            cachedStream.CachedStartSegmentOffset = cachedMeta.SegmentDurationSeconds > 0
                ? Math.Max(0, (int)Math.Floor(safeStartSeconds / cachedMeta.SegmentDurationSeconds))
                : 0;
            cachedStream.CachedTotalSegments = cachedMeta.TotalSegments;
            ActiveViewersChanged?.Invoke(this, EventArgs.Empty);

            LogDiagnostic($"Host Cache HIT: start={safeStartSeconds:F1}s (segOff={cachedStream.CachedStartSegmentOffset}), profile={profile.Id}, initBytes={cachedInit.Length}");

            await SendBinaryFrameAsync(
                connection,
                BulkFrameKind.VariableInitSegment,
                req.SessionId,
                requestId: 0,
                seekEpoch: cachedStream.LatestSeekEpoch,
                offsetOrSeq: -1,
                totalSize: cachedInit.Length,
                payload: cachedInit,
                ct).ConfigureAwait(false);

            var cacheOpenRes = new TranscodeOpenResponseMessage(
                req.SessionId,
                Success: true,
                EncoderName: "Adaptive Cache (Pre-optimized)",
                SegmentDurationSeconds: cachedMeta.SegmentDurationSeconds,
                WarningOrError: null,
                OutputPreservesHdr: cachedMeta.OutputIsHdr);

            await connection.SendControlAsync(
                WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenResponse, cacheOpenRes),
                ct).ConfigureAwait(false);
            return;
        }

        // 2. Shared live transcode fan-out keyed by (VirtualMediaId, ProfileId, VideoCopyOnly, StartBucket2s, AllowHdr10Output).
        var sharedKey = new SharedTranscodeKey(
            req.VirtualMediaId,
            profile.Id,
            req.VideoCopyOnly,
            (long)Math.Round(safeStartSeconds / 2.0),
            allowHdr10Output);

        SharedTranscodeEntry? attachedEntry = null;
        bool slotReserved = false;
        lock (_transcodeAdmissionLock)
        {
            if (_sharedTranscodes.TryGetValue(sharedKey, out var existingEntry) &&
                !existingEntry.IsDisposed &&
                (existingEntry.SessionIds.Contains(req.SessionId) || Volatile.Read(ref existingEntry.MaxSeqServed) < MaxFanOutJoinSequence))
            {
                existingEntry.SessionIds.Add(req.SessionId);
                attachedEntry = existingEntry;
            }
            else
            {
                int activeUniqueTranscodes = _sharedTranscodes.Values.Count(e =>
                    !e.IsDisposed && !(e.SessionIds.Count == 1 && e.SessionIds.Contains(req.SessionId)));
                if (activeUniqueTranscodes + _reservedTranscodes < policy.MaxConcurrentTranscodes)
                {
                    _reservedTranscodes++;
                    slotReserved = true;
                }
            }
        }

        if (attachedEntry == null && !slotReserved)
        {
            var busy = WireControlEnvelope.Encode(
                ControlMessageTypes.TranscodeOpenResponse,
                new TranscodeOpenResponseMessage(req.SessionId, false, "Busy", 2.0, $"Host max concurrent transcodes ({policy.MaxConcurrentTranscodes}) reached."));
            await connection.SendControlAsync(busy, ct).ConfigureAwait(false);
            return;
        }

        bool attachedOwnershipCommitted = false;
        try
        {
            var stream = _activeStreams.GetOrAdd(req.SessionId, _ => new ActiveHostStream
            {
                SessionId = req.SessionId,
                ViewerPeerId = fromPeerId,
                ViewerDisplayName = trust.DisplayName,
                ResolvedFile = resolved,
                Tier = req.VideoCopyOnly ? ActivePlaybackTier.HybridVideoCopyAudioTranscode : ActivePlaybackTier.VariableSegmented,
                LinkType = connection.LinkType,
                StartedAtUtc = DateTimeOffset.UtcNow,
                Connection = connection,
                ProfileLabel = req.VideoCopyOnly ? "Hybrid Direct" : profile.Label
            });

            if (stream.ViewerPeerId != fromPeerId)
            {
                var forbidden = WireControlEnvelope.Encode(
                    ControlMessageTypes.TranscodeOpenResponse,
                    new TranscodeOpenResponseMessage(req.SessionId, false, "Forbidden", 2.0, "Session belongs to another peer."));
                await connection.SendControlAsync(forbidden, ct).ConfigureAwait(false);
                return;
            }

            if (stream.SharedTranscodeKey != sharedKey)
            {
                await DetachTranscodeAsync(stream).ConfigureAwait(false);
            }

            ClearStreamCacheBinding(stream);
            EnsureWakeLock();
            stream.Tier = req.VideoCopyOnly ? ActivePlaybackTier.HybridVideoCopyAudioTranscode : ActivePlaybackTier.VariableSegmented;
            stream.ProfileLabel = req.VideoCopyOnly ? "Hybrid Direct" : profile.Label;

            ITranscodeSession session;
            if (attachedEntry != null)
            {
                session = attachedEntry.Session;
                stream.TranscodeSession = session;
                stream.SharedTranscodeKey = sharedKey;
                attachedOwnershipCommitted = true;
                LogDiagnostic($"Host Transcode Fan-Out ATTACH: start={safeStartSeconds:F1}s, profile={profile.Id}, copy={req.VideoCopyOnly}, viewers={attachedEntry.SessionIds.Count}");
            }
            else
            {
                var createdSession = await _transcoder.OpenSessionAsync(
                    new TranscodeRequest(req.SessionId, resolved.CanonicalPath, safeStartSeconds, profile, req.VideoCopyOnly, AllowHdr10Output: allowHdr10Output),
                    ct).ConfigureAwait(false);

                ITranscodeSession? duplicateToDispose = null;
                lock (_transcodeAdmissionLock)
                {
                    if (_sharedTranscodes.TryGetValue(sharedKey, out var raceEntry) &&
                        !raceEntry.IsDisposed &&
                        Volatile.Read(ref raceEntry.MaxSeqServed) < MaxFanOutJoinSequence)
                    {
                        raceEntry.SessionIds.Add(req.SessionId);
                        attachedEntry = raceEntry;
                        session = raceEntry.Session;
                        duplicateToDispose = createdSession;
                    }
                    else
                    {
                        var newEntry = new SharedTranscodeEntry
                        {
                            Key = sharedKey,
                            Session = createdSession
                        };
                        newEntry.SessionIds.Add(req.SessionId);
                        _sharedTranscodes[sharedKey] = newEntry;
                        session = createdSession;
                    }
                }

                if (duplicateToDispose != null)
                {
                    await duplicateToDispose.DisposeAsync().ConfigureAwait(false);
                }

                stream.TranscodeSession = session;
                stream.SharedTranscodeKey = sharedKey;
                attachedOwnershipCommitted = true;
            }

            ActiveViewersChanged?.Invoke(this, EventArgs.Empty);

            var initBytes = await session.GetInitializationSegmentAsync(ct).ConfigureAwait(false);
            if (initBytes.IsEmpty)
            {
                LogDiagnostic($"Host TranscodeOpen FAILED: start={safeStartSeconds:F1}s, profile={profile.Id}, copy={req.VideoCopyOnly}, enc='{session.EncoderName}', warn='{session.CompatibilityWarning}', diag='{session.DiagnosticDetails}'");
                var failedInit = new TranscodeOpenResponseMessage(
                    req.SessionId,
                    Success: false,
                    EncoderName: session.EncoderName,
                    SegmentDurationSeconds: session.SegmentDurationSeconds,
                    WarningOrError: session.CompatibilityWarning ?? "Host transcoder failed to emit an initialization segment.",
                    OutputPreservesHdr: false);

                await connection.SendControlAsync(
                    WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenResponse, failedInit),
                    ct).ConfigureAwait(false);
                await CloseStreamSessionAsync(req.SessionId).ConfigureAwait(false);
                return;
            }

            if (stream.Tier == ActivePlaybackTier.HybridVideoCopyAudioTranscode &&
                !string.Equals(session.EncoderName, "MF Video Copy + AAC MFT", StringComparison.OrdinalIgnoreCase))
            {
                stream.Tier = ActivePlaybackTier.VariableSegmented;
                stream.ProfileLabel = profile.Label;
                ActiveViewersChanged?.Invoke(this, EventArgs.Empty);
            }

            string diagSuffix = !string.IsNullOrEmpty(session.DiagnosticDetails) ? $", diag='{session.DiagnosticDetails}'" : string.Empty;
            LogDiagnostic($"Host TranscodeOpen OK: start={safeStartSeconds:F1}s, profile={profile.Id}, copy={req.VideoCopyOnly}, enc='{session.EncoderName}', isHdr={session.OutputIsHdr}, initBytes={initBytes.Length}, warn='{session.CompatibilityWarning}'{diagSuffix}");

            await SendBinaryFrameAsync(
                connection,
                BulkFrameKind.VariableInitSegment,
                req.SessionId,
                requestId: 0,
                seekEpoch: stream.LatestSeekEpoch,
                offsetOrSeq: -1,
                totalSize: initBytes.Length,
                payload: initBytes,
                ct).ConfigureAwait(false);

            var openRes = new TranscodeOpenResponseMessage(
                req.SessionId,
                Success: true,
                EncoderName: session.EncoderName,
                SegmentDurationSeconds: session.SegmentDurationSeconds,
                WarningOrError: session.CompatibilityWarning,
                OutputPreservesHdr: session.OutputIsHdr);

            await connection.SendControlAsync(
                WireControlEnvelope.Encode(ControlMessageTypes.TranscodeOpenResponse, openRes),
                ct).ConfigureAwait(false);
        }
        finally
        {
            if (attachedEntry != null && !attachedOwnershipCommitted)
            {
                await DetachSessionIdFromKeyAsync(req.SessionId, sharedKey).ConfigureAwait(false);
            }

            if (slotReserved)
            {
                lock (_transcodeAdmissionLock)
                {
                    _reservedTranscodes = Math.Max(0, _reservedTranscodes - 1);
                }
            }
        }
    }

    private async Task HandleSegmentRequestAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        SegmentRequestMessage req,
        CancellationToken ct)
    {
        var policy = Policy;
        if (!IsSharingEnabled ||
            trust.IsRevoked ||
            !policy.AllowLiveTranscoding ||
            !trust.AllowLiveTranscode ||
            !trust.Permissions.HasFlag(SharePermissions.StreamVariable))
        {
            return;
        }

        if (!_activeStreams.TryGetValue(req.SessionId, out var stream) ||
            stream.ViewerPeerId != fromPeerId ||
            (stream.TranscodeSession == null && stream.CachedProfileId == null))
        {
            return;
        }

        var epochToken = stream.GetTokenForEpoch(req.SeekEpoch);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, epochToken);

        ReadOnlyMemory<byte> segBytes;
        var swSeg = Stopwatch.StartNew();
        long encWaitMs = 0;
        if (stream.CachedProfileId != null && _adaptiveCache != null)
        {
            int diskSeq = stream.CachedStartSegmentOffset + req.SequenceNumber;
            _adaptiveCache.TryGetCachedSegment(
                stream.ResolvedFile.VirtualMediaId,
                stream.CachedProfileId,
                diskSeq,
                stream.CachedFileSizeBytes,
                stream.CachedSourceLastModifiedUtc,
                out segBytes);
            encWaitMs = swSeg.ElapsedMilliseconds;
        }
        else if (stream.TranscodeSession != null)
        {
            if (stream.SharedTranscodeKey is { } key)
            {
                lock (_transcodeAdmissionLock)
                {
                    if (_sharedTranscodes.TryGetValue(key, out var entry) && req.SequenceNumber > entry.MaxSeqServed)
                    {
                        entry.MaxSeqServed = req.SequenceNumber;
                    }
                }
            }

            segBytes = await stream.TranscodeSession.GetMediaSegmentAsync(req.SequenceNumber, linked.Token).ConfigureAwait(false);
            encWaitMs = swSeg.ElapsedMilliseconds;
        }
        else
        {
            segBytes = ReadOnlyMemory<byte>.Empty;
        }
        if (segBytes.Length == 0)
        {
            LogDiagnostic($"Host SegmentEOS/Missing: seq={req.SequenceNumber}, profile={stream.ProfileLabel}");
            // Explicitly signal EOS/missing segment immediately so the viewer serves HTTP 404 instead of timing out for 25s.
            await SendBinaryFrameAsync(
                connection,
                BulkFrameKind.VariableMediaSegment,
                req.SessionId,
                req.RequestId,
                req.SeekEpoch,
                req.SequenceNumber,
                0,
                ReadOnlyMemory<byte>.Empty,
                linked.Token).ConfigureAwait(false);
            return;
        }

        // Signal the viewer right before bytes hit the wire so ABR measures actual transfer time
        // instead of host encode + prefetch queue wait time.
        try
        {
            var transferStartMsg = WireControlEnvelope.Encode(
                ControlMessageTypes.SegmentTransferStart,
                new SegmentTransferStartMessage(req.SessionId, req.RequestId, req.SequenceNumber));
            await connection.SendControlAsync(transferStartMsg, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Best-effort timing marker; never block segment delivery on control-channel hiccups.
        }

        var swSend = Stopwatch.StartNew();
        await _bandwidthLimiter.WaitForBudgetAsync(segBytes.Length, linked.Token).ConfigureAwait(false);
        await SendBinaryFrameAsync(
            connection,
            BulkFrameKind.VariableMediaSegment,
            req.SessionId,
            req.RequestId,
            req.SeekEpoch,
            req.SequenceNumber,
            segBytes.Length,
            segBytes,
            linked.Token).ConfigureAwait(false);
        long sendMs = swSend.ElapsedMilliseconds;

        if (req.SequenceNumber <= 2 || encWaitMs >= 1000 || sendMs >= 500)
        {
            LogDiagnostic($"Host Segment: seq={req.SequenceNumber}, profile={stream.ProfileLabel}, bytes={segBytes.Length}, encWaitMs={encWaitMs}, sendMs={sendMs}, link={connection.LinkType}");
        }

        stream.AddBytesServed(segBytes.Length);
    }

    private async Task HandleSubtitleRequestAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        SubtitleRequestMessage req,
        CancellationToken ct)
    {
        if (!IsSharingEnabled || trust.IsRevoked || !trust.Permissions.HasFlag(SharePermissions.BrowseCatalog))
        {
            await SendBinaryFrameAsync(connection, BulkFrameKind.SubtitlePayload, req.SessionId, req.RequestId, 0, 0, 0, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
            return;
        }

        string canonicalPath;
        bool isEmbedded = false;
        if (!_shareResolver.TryResolveSubtitle(req.SubtitleVirtualId, fromPeerId, out canonicalPath, out _))
        {
            if (_embeddedSubtitleExtractor != null &&
                _shareResolver.TryResolveEmbeddedSubtitle(req.SubtitleVirtualId, fromPeerId, out var embedded))
            {
                var sw = Stopwatch.StartNew();
                string? extracted = await _embeddedSubtitleExtractor.GetOrExtractSubtitlePathAsync(
                    embedded.VirtualMediaId,
                    embedded.CanonicalMediaPath,
                    embedded.TrackNumber,
                    embedded.Format,
                    embedded.FileSizeBytes,
                    embedded.LastModifiedUtc,
                    ct).ConfigureAwait(false);
                sw.Stop();

                if (string.IsNullOrEmpty(extracted))
                {
                    LogDiagnostic($"Host Subtitle (Embedded) EMPTY: id={req.SubtitleVirtualId}, track={embedded.TrackNumber}, ms={sw.ElapsedMilliseconds}");
                    await SendBinaryFrameAsync(connection, BulkFrameKind.SubtitlePayload, req.SessionId, req.RequestId, 0, 0, 0, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
                    return;
                }

                canonicalPath = extracted;
                isEmbedded = true;
                LogDiagnostic($"Host Subtitle (Embedded) OK: id={req.SubtitleVirtualId}, track={embedded.TrackNumber}, fmt={embedded.Format}, ms={sw.ElapsedMilliseconds}");
            }
            else
            {
                LogDiagnostic($"Host Subtitle MISSING: id={req.SubtitleVirtualId}");
                await SendBinaryFrameAsync(connection, BulkFrameKind.SubtitlePayload, req.SessionId, req.RequestId, 0, 0, 0, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
                return;
            }
        }

        long length = await _fileReader.GetFileSizeAsync(canonicalPath, ct).ConfigureAwait(false);
        int maxAllowed = isEmbedded ? 16 * 1024 * 1024 : 8 * 1024 * 1024;
        if (length <= 0 || length > maxAllowed)
        {
            LogDiagnostic($"Host Subtitle INVALID_SIZE: id={req.SubtitleVirtualId}, bytes={length}");
            await SendBinaryFrameAsync(connection, BulkFrameKind.SubtitlePayload, req.SessionId, req.RequestId, 0, 0, 0, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)length);
        try
        {
            int read = await _fileReader.ReadAsync(canonicalPath, 0, buffer.AsMemory(0, (int)length), ct).ConfigureAwait(false);
            LogDiagnostic($"Host Subtitle OK: id={req.SubtitleVirtualId}, bytes={read}");
            await _bandwidthLimiter.WaitForBudgetAsync(Math.Max(0, read), ct).ConfigureAwait(false);
            await SendBinaryFrameAsync(
                connection,
                BulkFrameKind.SubtitlePayload,
                req.SessionId,
                req.RequestId,
                0,
                0,
                Math.Max(0, read),
                read > 0 ? buffer.AsMemory(0, read) : ReadOnlyMemory<byte>.Empty,
                ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task HandlePosterRequestAsync(
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        PosterRequestMessage req,
        CancellationToken ct)
    {
        ReadOnlyMemory<byte> payload = ReadOnlyMemory<byte>.Empty;

        if (IsSharingEnabled &&
            !trust.IsRevoked &&
            trust.Permissions.HasFlag(SharePermissions.BrowseCatalog) &&
            _posterProvider != null &&
            _shareResolver.TryResolveMedia(req.VirtualMediaId, fromPeerId, out var resolved))
        {
            try
            {
                payload = await _posterProvider.GetPosterBytesAsync(req.VirtualMediaId, resolved.CanonicalPath, ct).ConfigureAwait(false);
            }
            catch
            {
                payload = ReadOnlyMemory<byte>.Empty;
            }
        }

        if (payload.Length > 512 * 1024)
        {
            payload = ReadOnlyMemory<byte>.Empty;
        }

        if (payload.Length > 0)
        {
            await _bandwidthLimiter.WaitForBudgetAsync(payload.Length, ct).ConfigureAwait(false);
        }

        await SendBinaryFrameAsync(
            connection,
            BulkFrameKind.PosterThumbnail,
            req.RequestId,
            requestId: 0,
            seekEpoch: 0,
            offsetOrSeq: 0,
            totalSize: payload.Length,
            payload: payload,
            ct).ConfigureAwait(false);
    }

    private ActiveHostStream? GetOrCreateDirectSession(
        Guid sessionId,
        PeerId fromPeerId,
        TrustedPeerRecord trust,
        IPeerConnection connection,
        Guid virtualMediaId)
    {
        if (_activeStreams.TryGetValue(sessionId, out var existing))
        {
            return existing.ViewerPeerId == fromPeerId ? existing : null;
        }

        if (!CanAdmitNewSession(fromPeerId, Policy))
        {
            return null;
        }

        if (!_shareResolver.TryResolveMedia(virtualMediaId, fromPeerId, out var resolved))
        {
            return null;
        }

        var created = new ActiveHostStream
        {
            SessionId = sessionId,
            ViewerPeerId = fromPeerId,
            ViewerDisplayName = trust.DisplayName,
            ResolvedFile = resolved,
            Tier = ActivePlaybackTier.DirectByteRange,
            LinkType = connection.LinkType,
            StartedAtUtc = DateTimeOffset.UtcNow,
            Connection = connection,
            ProfileLabel = "Full Direct"
        };

        if (_activeStreams.TryAdd(sessionId, created))
        {
            EnsureWakeLock();
            ActiveViewersChanged?.Invoke(this, EventArgs.Empty);
            return created;
        }

        return _activeStreams.TryGetValue(sessionId, out var race) && race.ViewerPeerId == fromPeerId ? race : null;
    }

    private bool CanAdmitNewSession(PeerId peerId, ShareSessionPolicy policy)
    {
        var activePeers = new HashSet<PeerId>();
        int peerStreamCount = 0;
        foreach (var s in _activeStreams.Values)
        {
            activePeers.Add(s.ViewerPeerId);
            if (s.ViewerPeerId == peerId)
            {
                peerStreamCount++;
            }
        }

        if (peerStreamCount >= MaxActiveStreamsPerPeer)
        {
            return false;
        }

        return activePeers.Contains(peerId) || activePeers.Count < policy.MaxConcurrentPeers;
    }

    private static async Task SendBinaryFrameAsync(
        IPeerConnection connection,
        BulkFrameKind kind,
        Guid sessionId,
        ulong requestId,
        uint seekEpoch,
        long offsetOrSeq,
        long totalSize,
        ReadOnlyMemory<byte> payload,
        CancellationToken ct)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(BulkFrameHeader.EncodedSize + payload.Length);
        try
        {
            var header = new BulkFrameHeader(kind, sessionId, requestId, seekEpoch, offsetOrSeq, totalSize, payload.Length, false);
            BulkFrameHeader.Write(rented.AsSpan(0, BulkFrameHeader.EncodedSize), in header);
            payload.CopyTo(rented.AsMemory(BulkFrameHeader.EncodedSize));
            await connection.SendBulkFrameAsync(rented.AsMemory(0, BulkFrameHeader.EncodedSize + payload.Length), ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static Task SendPreflightDeniedAsync(IPeerConnection connection, string reason, CancellationToken ct)
    {
        var resp = new PreflightResponseMessage(
            Allowed: false,
            Manifest: null,
            RecommendedTier: ActivePlaybackTier.DirectByteRange,
            InitialProfile: null,
            Ladder: AbrProfile.StandardLadder,
            LinkType: connection.LinkType,
            HostAllowsLiveTranscode: false,
            WarningMessage: null,
            DenialReason: reason);

        return connection.SendControlAsync(WireControlEnvelope.Encode(ControlMessageTypes.PreflightResponse, resp), ct);
    }

    private async Task CloseStreamSessionAsync(Guid sessionId)
    {
        if (_activeStreams.TryRemove(sessionId, out var stream))
        {
            await DetachTranscodeAsync(stream).ConfigureAwait(false);
            await stream.DisposeAsync().ConfigureAwait(false);
            ReleaseWakeLockIfIdle();
            ActiveViewersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private Task DetachTranscodeAsync(ActiveHostStream stream)
    {
        var key = stream.SharedTranscodeKey;
        stream.SharedTranscodeKey = null;
        stream.TranscodeSession = null;
        ClearStreamCacheBinding(stream);
        return key.HasValue ? DetachSessionIdFromKeyAsync(stream.SessionId, key.Value) : Task.CompletedTask;
    }

    private async Task DetachSessionIdFromKeyAsync(Guid sessionId, SharedTranscodeKey key)
    {
        ITranscodeSession? toDispose = null;
        lock (_transcodeAdmissionLock)
        {
            if (_sharedTranscodes.TryGetValue(key, out var entry))
            {
                entry.SessionIds.Remove(sessionId);
                if (entry.SessionIds.Count == 0 && !entry.IsDisposed)
                {
                    entry.IsDisposed = true;
                    _sharedTranscodes.Remove(key);
                    toDispose = entry.Session;
                }
            }
        }

        if (toDispose != null)
        {
            try { await toDispose.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private static void ClearStreamCacheBinding(ActiveHostStream stream)
    {
        stream.CachedProfileId = null;
        stream.CachedFileSizeBytes = 0;
        stream.CachedSourceLastModifiedUtc = DateTimeOffset.MinValue;
        stream.CachedStartSegmentOffset = 0;
        stream.CachedTotalSegments = 0;
    }

    private static bool TryGetSourceFileStamp(string canonicalPath, out long fileSizeBytes, out DateTimeOffset lastModifiedUtc)
    {
        fileSizeBytes = 0;
        lastModifiedUtc = DateTimeOffset.MinValue;
        try
        {
            var info = new System.IO.FileInfo(canonicalPath);
            if (!info.Exists)
            {
                return false;
            }

            fileSizeBytes = info.Length;
            lastModifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureWakeLock()
    {
        lock (_wakeLockSync)
        {
            if (_wakeLock == null)
            {
                _wakeLock = _powerGuard.AcquireActiveTransferLock("Lumex active peer stream");
            }
        }
    }

    private void ReleaseWakeLockIfIdle()
    {
        lock (_wakeLockSync)
        {
            if (_activeStreams.IsEmpty && _wakeLock != null)
            {
                _wakeLock.Dispose();
                _wakeLock = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var sid in _activeStreams.Keys.ToList())
        {
            await CloseStreamSessionAsync(sid).ConfigureAwait(false);
        }

        foreach (var peer in _connectedPeers.Values)
        {
            try { await peer.Connection.DisposeAsync().ConfigureAwait(false); } catch { }
        }

        _connectedPeers.Clear();
        ReleaseWakeLockIfIdle();
    }
}
