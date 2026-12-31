using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Protocol;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;

namespace Lumiere.Application.Streaming.Viewer;

public sealed record PreparedPeerPlayback(
    Guid SessionId,
    Uri PlaybackUri,
    VirtualMediaItem Media,
    IReadOnlyList<(Uri SubtitleUri, string Language, string Title)> SubtitleUris,
    ActivePlaybackTier InitialTier,
    AbrProfile? InitialProfile,
    TransportLinkType LinkType,
    string PeerDisplayName,
    string? WarningMessage,
    double StartPositionSeconds = 0.0,
    PeerId OwnerPeerId = default,
    bool OutputPreservesHdr = true);

/// <summary>
/// Viewer-side stream orchestrator driving pre-flight negotiation, ABR telemetry ticks, and tier transitions.
/// </summary>
public sealed class ViewerStreamCoordinator : IAsyncDisposable
{
    private readonly ILocalHttpStreamBridge _httpBridge;
    private readonly AbrDecisionEngine _abrEngine = new();
    private readonly SessionStateMachine _stateMachine = new();

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> _pendingSegments = new();
    private readonly ConcurrentDictionary<int, long> _segmentTransferStartedTicks = new();
    private readonly ConcurrentDictionary<int, double> _segmentTransferElapsedSec = new();
    private readonly ConcurrentDictionary<int, Task<byte[]>> _inFlightSegmentDownloads = new();
    private readonly ConcurrentDictionary<int, byte[]> _prefetchedSegments = new();
    private readonly ConcurrentQueue<int> _prefetchedOrder = new();
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<byte[]>> _pendingSubtitlesByRequestId = new();
    private Guid _cachedSubtitleMediaId;
    private readonly ConcurrentDictionary<Guid, byte[]> _cachedSubtitleBytesById = new();
    private readonly ConcurrentDictionary<PeerId, (long EwmaBps, TransportLinkType LinkType, DateTimeOffset MeasuredAtUtc)> _lastMeasuredBpsByPeer = new();
    private const int VariablePrefetchAheadSegments = 2;
    private const int MaxPrefetchedSegmentCacheCount = 8;
    public static readonly TimeSpan VariablePostOpenGracePeriod = TimeSpan.FromSeconds(8.0);
    public static readonly TimeSpan DirectPostOpenGracePeriod = TimeSpan.FromSeconds(8.0);
    private static readonly TimeSpan PeerThroughputMemoryTtl = TimeSpan.FromMinutes(20);

    private TaskCompletionSource<PreflightResponseMessage>? _pendingPreflight;
    private TaskCompletionSource<TranscodeOpenResponseMessage>? _pendingTranscodeOpen;
    private TaskCompletionSource<byte[]>? _initSegmentTcs;
    private long _nextReqId = 1;

    private Guid _activeSessionId;
    private string _sessionToken = string.Empty;
    private IPeerConnection? _activeConnection;
    private VirtualMediaItem? _activeMedia;
    private string _activePeerName = string.Empty;
    private PeerCapabilities _viewerCaps = new();
    private StreamQualityPreference _userPreference = StreamQualityPreference.Auto;
    private ActivePlaybackTier _activeTier = ActivePlaybackTier.DirectByteRange;
    private AbrProfile? _activeProfile;
    private string _activeEncoderName = "Untouched Direct";
    private bool _outputPreservesHdr = true;
    private bool _hostAllowsTranscode;
    private bool _overrideDirectOverRelay;
    private bool _isRelayWarning;
    private bool _isLowBwWarning;
    private string? _lastWarningMessage;
    private long? _activeAutoDowngradeProbeBps;
    private DateTimeOffset _sessionStartedUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _variableTierOpenedUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _directTierOpenedUtc = DateTimeOffset.MinValue;

    private SeekAwareBufferController? _bufferController;
    private CancellationTokenSource? _telemetryLoopCts;
    private Func<double>? _positionProvider;
    private double _streamStartOffsetSeconds;
    private double _segmentDurationSeconds = 2.0;
    private int _highestSegmentRequested = -1;
    private int _totalVariableSegments = int.MaxValue;
    private long _variableInstantBps;
    private long _variableTotalBytesReceived;
    private long _variableLastDownloadTicks;
    private double _variableLastDownloadSec;
    private int _disposed;

    public ViewerStreamCoordinator(ILocalHttpStreamBridge httpBridge)
    {
        _httpBridge = httpBridge;
    }

    public event EventHandler<StreamTelemetrySnapshot>? TelemetryUpdated;
    public event EventHandler<PreparedPeerPlayback>? StreamReloadRequested;

    public StreamSessionState State => _stateMachine.CurrentState;
    public Guid ActiveSessionId => _activeSessionId;
    public PeerId? ActivePeerId => _activeSessionId != Guid.Empty ? _activeConnection?.RemotePeerId : null;
    public StreamQualityPreference CurrentPreference => _userPreference;
    public double StreamStartOffsetSeconds => _streamStartOffsetSeconds;

    public void AttachPositionProvider(Func<double> getPositionSeconds) => _positionProvider = getPositionSeconds;

    public async Task<PreparedPeerPlayback> StartStreamAsync(
        IPeerConnection connection,
        string peerDisplayName,
        VirtualMediaItem item,
        PeerCapabilities viewerCaps,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        double startPositionSeconds = 0.0,
        CancellationToken ct = default)
    {
        long? rememberedBps = null;
        if (preference == StreamQualityPreference.Auto &&
            _lastMeasuredBpsByPeer.TryGetValue(connection.RemotePeerId, out var mem) &&
            mem.LinkType == connection.LinkType &&
            (DateTimeOffset.UtcNow - mem.MeasuredAtUtc) < PeerThroughputMemoryTtl &&
            mem.EwmaBps > 100_000L &&
            item.AverageBitrateBps > 0 &&
            mem.EwmaBps < (long)(item.AverageBitrateBps * 1.15))
        {
            rememberedBps = mem.EwmaBps;
        }

        _activeAutoDowngradeProbeBps = rememberedBps;
        return (await StartStreamInternalAsync(
            connection,
            peerDisplayName,
            item,
            viewerCaps,
            preference,
            overrideDirectOverRelay,
            startPositionSeconds,
            probedThroughputBps: rememberedBps,
            forcedFallbackTier: null,
            forcedFallbackProfile: null,
            preserveStepDownCooldown: false,
            seedEwmaBps: rememberedBps ?? 0,
            expectedCurrentSessionId: null,
            resetStartupRampTimer: true,
            ct: ct).ConfigureAwait(false))!;
    }

    private async Task<PreparedPeerPlayback?> StartStreamInternalAsync(
        IPeerConnection connection,
        string peerDisplayName,
        VirtualMediaItem item,
        PeerCapabilities viewerCaps,
        StreamQualityPreference preference,
        bool overrideDirectOverRelay,
        double startPositionSeconds,
        long? probedThroughputBps,
        ActivePlaybackTier? forcedFallbackTier,
        AbrProfile? forcedFallbackProfile,
        bool preserveStepDownCooldown,
        long seedEwmaBps,
        Guid? expectedCurrentSessionId,
        bool resetStartupRampTimer,
        CancellationToken ct)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (expectedCurrentSessionId.HasValue &&
                (_activeSessionId != expectedCurrentSessionId.Value || _userPreference != preference))
            {
                return null;
            }

            if (_cachedSubtitleMediaId != item.VirtualMediaId)
            {
                _cachedSubtitleBytesById.Clear();
                _cachedSubtitleMediaId = item.VirtualMediaId;
            }

            await StopInternalAsync(preserveSubtitleCache: true).ConfigureAwait(false);

            _stateMachine.TransitionOrThrow(StreamSessionState.Handshaking);
            _stateMachine.TransitionOrThrow(StreamSessionState.PreflightProbing);

            _activeConnection = connection;
            _activeMedia = item;
            _activePeerName = peerDisplayName;
            _viewerCaps = viewerCaps;
            _userPreference = preference;
            _overrideDirectOverRelay = overrideDirectOverRelay;
            _activeSessionId = Guid.NewGuid();
            _sessionToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            if (resetStartupRampTimer || _sessionStartedUtc == DateTimeOffset.MinValue)
            {
                _sessionStartedUtc = DateTimeOffset.UtcNow;
            }
            _abrEngine.Reset(seedEwmaBps, preserveStepDownCooldown ? DateTimeOffset.UtcNow : null);

            _pendingPreflight = new TaskCompletionSource<PreflightResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var preReq = WireControlEnvelope.Encode(
                ControlMessageTypes.PreflightRequest,
                new PreflightRequestMessage(item.VirtualMediaId, viewerCaps, preference, overrideDirectOverRelay, probedThroughputBps));

            await connection.SendControlAsync(preReq, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(12));
            using var reg = timeoutCts.Token.Register(() => _pendingPreflight.TrySetCanceled(timeoutCts.Token));

            var preRes = await _pendingPreflight.Task.ConfigureAwait(false);
            if (!preRes.Allowed || preRes.Manifest == null)
            {
                _stateMachine.TryTransition(StreamSessionState.Failed);
                throw new InvalidOperationException(preRes.DenialReason ?? "Peer rejected streaming request.");
            }

            _activeMedia = preRes.Manifest;
            _hostAllowsTranscode = preRes.HostAllowsLiveTranscode;
            _activeTier = preRes.RecommendedTier;
            _activeProfile = preRes.InitialProfile;
            _lastWarningMessage = preRes.WarningMessage;

            // Honor forced fallback or Auto step-up target even when host's own preflight margin picked a different variable rung.
            if (forcedFallbackTier == ActivePlaybackTier.VariableSegmented &&
                _hostAllowsTranscode &&
                (_activeTier != ActivePlaybackTier.VariableSegmented ||
                 (forcedFallbackProfile != null && !string.Equals(_activeProfile?.Id, forcedFallbackProfile.Id, StringComparison.OrdinalIgnoreCase))))
            {
                _activeTier = ActivePlaybackTier.VariableSegmented;
                _activeProfile = forcedFallbackProfile ?? PlaybackTierSelector.PickBestVariableProfile(probedThroughputBps ?? 6_000_000L);
            }

            _isRelayWarning = _activeTier != ActivePlaybackTier.VariableSegmented &&
                              connection.LinkType == TransportLinkType.TurnRelayed &&
                              !overrideDirectOverRelay;

            double normalizedStartSeconds = Math.Max(0.0, startPositionSeconds);
            double actualStartSeconds = _activeTier == ActivePlaybackTier.DirectByteRange ? 0.0 : normalizedStartSeconds;
            _streamStartOffsetSeconds = actualStartSeconds;
            Volatile.Write(ref _highestSegmentRequested, -1);

            var activeSubtitles = FilterSubtitlesForTier(preRes.Manifest, _activeTier);
            var subtitleUris = await RegisterSidecarSubtitlesAsync(connection, activeSubtitles, actualStartSeconds, ct).ConfigureAwait(false);

            Uri playbackUri = await OpenTierTransportUriAsync(
                connection,
                preRes.Manifest,
                _activeTier,
                _activeProfile,
                actualStartSeconds,
                ct).ConfigureAwait(false);

            if (activeSubtitles.Count > 0)
            {
                Guid activeSid = _activeSessionId;
                var subsSnapshot = activeSubtitles;
                _ = Task.Run(() => PrefetchSidecarSubtitlesInBackgroundAsync(connection, activeSid, subsSnapshot));
            }

            StartTelemetryLoop();

            return new PreparedPeerPlayback(
                _activeSessionId,
                playbackUri,
                preRes.Manifest,
                subtitleUris,
                _activeTier,
                _activeProfile,
                connection.LinkType,
                peerDisplayName,
                _lastWarningMessage,
                normalizedStartSeconds,
                connection.RemotePeerId,
                _outputPreservesHdr);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task SwitchQualityPreferenceAsync(StreamQualityPreference nextPreference, bool overrideDirectOverRelay = false, CancellationToken ct = default)
    {
        if (_activeConnection == null || _activeMedia == null)
        {
            return;
        }

        double currentSeconds = _streamStartOffsetSeconds + (_positionProvider?.Invoke() ?? 0.0);
        var prepared = await StartStreamAsync(
            _activeConnection,
            _activePeerName,
            _activeMedia,
            _viewerCaps,
            nextPreference,
            overrideDirectOverRelay,
            currentSeconds,
            ct).ConfigureAwait(false);

        StreamReloadRequested?.Invoke(this, prepared);
    }

    public async Task SeekVariableStreamAsync(double targetMovieSeconds, CancellationToken ct = default)
    {
        if (_activeConnection == null || _activeMedia == null)
        {
            return;
        }

        double maxSeek = Math.Max(0.0, _activeMedia.Duration.TotalSeconds - 1.0);
        double clampedSeconds = Math.Clamp(targetMovieSeconds, 0.0, maxSeek);
        bool keepVariableDowngrade = _userPreference == StreamQualityPreference.Auto &&
                                     _activeTier == ActivePlaybackTier.VariableSegmented &&
                                     _activeAutoDowngradeProbeBps.HasValue;

        var prepared = await StartStreamInternalAsync(
            _activeConnection,
            _activePeerName,
            _activeMedia,
            _viewerCaps,
            _userPreference,
            _overrideDirectOverRelay,
            clampedSeconds,
            probedThroughputBps: keepVariableDowngrade ? _activeAutoDowngradeProbeBps : null,
            forcedFallbackTier: keepVariableDowngrade ? ActivePlaybackTier.VariableSegmented : null,
            forcedFallbackProfile: keepVariableDowngrade ? _activeProfile : null,
            preserveStepDownCooldown: keepVariableDowngrade,
            seedEwmaBps: keepVariableDowngrade ? _abrEngine.SmoothedEwmaThroughputBps : 0,
            expectedCurrentSessionId: null,
            resetStartupRampTimer: false,
            ct: ct).ConfigureAwait(false);

        if (prepared != null)
        {
            StreamReloadRequested?.Invoke(this, prepared);
        }
    }

    internal Task AutoDowngradeToVariableAsync(AbrProfile? targetProfile, long ewmaBps, CancellationToken ct = default)
        => AutoSwitchVariableAsync(targetProfile, ewmaBps, preserveStepDownCooldown: true, ct);

    internal async Task AutoSwitchVariableAsync(AbrProfile? targetProfile, long ewmaBps, bool preserveStepDownCooldown, CancellationToken ct = default)
    {
        var conn = _activeConnection;
        var media = _activeMedia;
        Guid sourceSessionId = _activeSessionId;
        if (conn == null || media == null || sourceSessionId == Guid.Empty)
        {
            return;
        }

        double currentSeconds = _streamStartOffsetSeconds + (_positionProvider?.Invoke() ?? 0.0);
        long fallbackProfileBps = targetProfile?.TotalBps ?? 6_000_000L;
        long bitrateCap = media.AverageBitrateBps > 0
            ? Math.Max(1L, (long)(media.AverageBitrateBps * 0.90))
            : fallbackProfileBps;
        long probeBps = Math.Max(1L, Math.Min(ewmaBps > 0 ? ewmaBps : fallbackProfileBps, bitrateCap));
        _activeAutoDowngradeProbeBps = probeBps;

        var prepared = await StartStreamInternalAsync(
            conn,
            _activePeerName,
            media,
            _viewerCaps,
            StreamQualityPreference.Auto,
            _overrideDirectOverRelay,
            currentSeconds,
            probedThroughputBps: probeBps,
            forcedFallbackTier: ActivePlaybackTier.VariableSegmented,
            forcedFallbackProfile: targetProfile,
            preserveStepDownCooldown: preserveStepDownCooldown,
            seedEwmaBps: ewmaBps,
            expectedCurrentSessionId: sourceSessionId,
            resetStartupRampTimer: false,
            ct: ct).ConfigureAwait(false);

        if (prepared != null)
        {
            StreamReloadRequested?.Invoke(this, prepared);
        }
    }

    public async Task SwitchToVariableQualityFallbackAsync(CancellationToken ct = default)
    {
        if (_userPreference == StreamQualityPreference.FullQualityDirect)
        {
            await SwitchQualityPreferenceAsync(StreamQualityPreference.Auto, overrideDirectOverRelay: false, ct).ConfigureAwait(false);
            return;
        }

        // Stay in Auto (never lock 1080p) and step down cleanly to the best rung for the measured throughput.
        long ewma = _abrEngine.SmoothedEwmaThroughputBps;
        var targetProfile = ewma > 0
            ? PlaybackTierSelector.PickBestVariableProfile(ewma, AbrProfile.StandardLadder[Math.Min(2, AbrProfile.StandardLadder.Count - 1)])
            : AbrProfile.StandardLadder[Math.Min(1, AbrProfile.StandardLadder.Count - 1)]; // 720p safe fallback if unknown
        await AutoDowngradeToVariableAsync(targetProfile, ewma, ct).ConfigureAwait(false);
    }

    public void HandleControlMessage(WireControlEnvelope envelope)
    {
        switch (envelope.Type)
        {
            case ControlMessageTypes.PreflightResponse:
                var pre = envelope.DeserializePayload<PreflightResponseMessage>();
                if (pre != null)
                {
                    _pendingPreflight?.TrySetResult(pre);
                }
                break;

            case ControlMessageTypes.TranscodeOpenResponse:
                var trans = envelope.DeserializePayload<TranscodeOpenResponseMessage>();
                if (trans != null && trans.SessionId == _activeSessionId)
                {
                    _pendingTranscodeOpen?.TrySetResult(trans);
                }
                break;

            case ControlMessageTypes.SegmentTransferStart:
                var startMsg = envelope.DeserializePayload<SegmentTransferStartMessage>();
                if (startMsg != null &&
                    startMsg.SessionId == _activeSessionId &&
                    _pendingSegments.ContainsKey(startMsg.SequenceNumber))
                {
                    _segmentTransferStartedTicks[startMsg.SequenceNumber] = Stopwatch.GetTimestamp();
                }
                break;
        }
    }

    public void HandleBulkFrame(in BulkFrameHeader header, ReadOnlySpan<byte> payload)
    {
        if (header.SessionId != _activeSessionId)
        {
            return;
        }

        switch (header.Kind)
        {
            case BulkFrameKind.DirectRangeChunk:
                _bufferController?.OnBulkFrameArrived(in header, payload);
                break;

            case BulkFrameKind.VariableInitSegment:
                _initSegmentTcs?.TrySetResult(payload.ToArray());
                break;

            case BulkFrameKind.VariableMediaSegment:
                int arrivedSeq = (int)header.OffsetOrSequence;
                if (_segmentTransferStartedTicks.TryRemove(arrivedSeq, out long transferStartTicks) && transferStartTicks > 0)
                {
                    double wireSec = (Stopwatch.GetTimestamp() - transferStartTicks) / (double)Stopwatch.Frequency;
                    _segmentTransferElapsedSec[arrivedSeq] = Math.Max(0.015, wireSec);
                }
                if (_pendingSegments.TryRemove(arrivedSeq, out var segTcs))
                {
                    segTcs.TrySetResult(payload.ToArray());
                }
                break;

            case BulkFrameKind.SubtitlePayload:
                if (_pendingSubtitlesByRequestId.TryRemove(header.RequestId, out var subTcs))
                {
                    subTcs.TrySetResult(payload.ToArray());
                }
                break;
        }
    }

    public async Task StopAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _activeAutoDowngradeProbeBps = null;
            await StopInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<Uri> OpenTierTransportUriAsync(
        IPeerConnection connection,
        VirtualMediaItem media,
        ActivePlaybackTier tier,
        AbrProfile? profile,
        double startSeconds,
        CancellationToken ct)
    {
        if (tier == ActivePlaybackTier.DirectByteRange)
        {
            _stateMachine.TransitionOrThrow(StreamSessionState.ActiveDirect);
            _activeEncoderName = "Untouched Direct";
            _outputPreservesHdr = true;
            _directTierOpenedUtc = DateTimeOffset.UtcNow;
            _bufferController = new SeekAwareBufferController(_activeSessionId, media.VirtualMediaId, media.FileSizeBytes, connection, media.AverageBitrateBps);
            string mime = GetMimeType(media.ContainerExtension);
            return _httpBridge.RegisterDirectStream(
                _activeSessionId,
                _sessionToken,
                media.FileSizeBytes,
                mime,
                (offset, len, token) => _bufferController.ReadRangeAsync(offset, len, token));
        }

        bool videoCopyOnly = tier == ActivePlaybackTier.HybridVideoCopyAudioTranscode;
        _stateMachine.TransitionOrThrow(videoCopyOnly ? StreamSessionState.ActiveHybrid : StreamSessionState.ActiveVariable);

        _initSegmentTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingTranscodeOpen = new TaskCompletionSource<TranscodeOpenResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        string profileId = profile?.Id ?? AbrProfile.StandardLadder[2].Id;
        var openReq = WireControlEnvelope.Encode(
            ControlMessageTypes.TranscodeOpenRequest,
            new TranscodeOpenRequestMessage(_activeSessionId, media.VirtualMediaId, startSeconds, profileId, videoCopyOnly));

        await connection.SendControlAsync(openReq, ct).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
        using var reg = timeoutCts.Token.Register(() =>
        {
            _pendingTranscodeOpen.TrySetCanceled(timeoutCts.Token);
            _initSegmentTcs.TrySetCanceled(timeoutCts.Token);
        });

        var openRes = await _pendingTranscodeOpen.Task.ConfigureAwait(false);
        if (!openRes.Success)
        {
            throw new InvalidOperationException(openRes.WarningOrError ?? "Failed to start remote Windows Media Foundation transcode session.");
        }

        // Wait for VariableInitSegment across the bulk channel so init.mp4 is never empty when HLS starts.
        byte[] initBytes = await _initSegmentTcs.Task.ConfigureAwait(false);

        _activeEncoderName = openRes.EncoderName;
        _outputPreservesHdr = openRes.OutputPreservesHdr;
        if (_activeTier == ActivePlaybackTier.HybridVideoCopyAudioTranscode &&
            !string.Equals(openRes.EncoderName, "MF Video Copy + AAC MFT", StringComparison.OrdinalIgnoreCase))
        {
            _activeTier = ActivePlaybackTier.VariableSegmented;
            _activeProfile ??= AbrProfile.StandardLadder[Math.Min(3, AbrProfile.StandardLadder.Count - 1)];
            _outputPreservesHdr = false;
        }
        _segmentDurationSeconds = openRes.SegmentDurationSeconds > 0 ? openRes.SegmentDurationSeconds : 2.0;
        if (!string.IsNullOrWhiteSpace(openRes.WarningOrError))
        {
            _lastWarningMessage = openRes.WarningOrError;
        }

        double remainingSeconds = Math.Max(1.0, media.Duration.TotalSeconds - startSeconds);
        _totalVariableSegments = Math.Max(1, (int)Math.Ceiling(remainingSeconds / _segmentDurationSeconds));
        Interlocked.Exchange(ref _variableInstantBps, 0);
        Interlocked.Exchange(ref _variableTotalBytesReceived, 0);
        Interlocked.Exchange(ref _variableLastDownloadTicks, 0);
        Volatile.Write(ref _variableLastDownloadSec, 0.0);
        _variableTierOpenedUtc = DateTimeOffset.UtcNow;

        return _httpBridge.RegisterVariableStream(
            _activeSessionId,
            _sessionToken,
            remainingSeconds,
            _segmentDurationSeconds,
            _ => Task.FromResult<ReadOnlyMemory<byte>>(initBytes),
            (seq, segCt) => FetchRemoteSegmentAsync(connection, seq, segCt));
    }

    private async Task<ReadOnlyMemory<byte>> FetchRemoteSegmentAsync(IPeerConnection connection, int sequenceNumber, CancellationToken ct)
    {
        int prevHighest = Volatile.Read(ref _highestSegmentRequested);
        if (sequenceNumber > prevHighest)
        {
            Volatile.Write(ref _highestSegmentRequested, sequenceNumber);
        }

        byte[] data;
        if (_prefetchedSegments.TryRemove(sequenceNumber, out var cached))
        {
            data = cached;
        }
        else
        {
            data = await GetOrDownloadSegmentAsync(connection, sequenceNumber, ct).ConfigureAwait(false);
        }

        // Keep 2 upcoming segments pipelined ahead in RAM so AdaptiveMediaSource avoids waiting a full WAN RTT + encode time per segment.
        if (data.Length > 0)
        {
            Guid sid = _activeSessionId;
            int totalSegs = Volatile.Read(ref _totalVariableSegments);
            for (int ahead = 1; ahead <= VariablePrefetchAheadSegments; ahead++)
            {
                int nextSeq = sequenceNumber + ahead;
                if (nextSeq >= totalSegs) break;
                if (_prefetchedSegments.ContainsKey(nextSeq) || _inFlightSegmentDownloads.ContainsKey(nextSeq)) continue;
                _ = PrefetchSegmentInBackgroundAsync(connection, sid, nextSeq);
            }
        }

        return data;
    }

    private Task<byte[]> GetOrDownloadSegmentAsync(IPeerConnection connection, int sequenceNumber, CancellationToken ct)
    {
        Guid sid = _activeSessionId;
        var dlTask = _inFlightSegmentDownloads.GetOrAdd(
            sequenceNumber,
            seq => DownloadSegmentCoreAsync(connection, sid, seq));
        return dlTask.WaitAsync(ct);
    }

    private async Task<byte[]> DownloadSegmentCoreAsync(IPeerConnection connection, Guid sessionId, int sequenceNumber)
    {
        var tcs = _pendingSegments.GetOrAdd(sequenceNumber, _ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
        ulong reqId = (ulong)Interlocked.Increment(ref _nextReqId);
        try
        {
            var msg = WireControlEnvelope.Encode(
                ControlMessageTypes.SegmentRequest,
                new SegmentRequestMessage(sessionId, reqId, 0, sequenceNumber));

            await connection.SendControlAsync(msg, CancellationToken.None).ConfigureAwait(false);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var reg = timeout.Token.Register(() => tcs.TrySetCanceled(timeout.Token));
            byte[] bytes = await tcs.Task.ConfigureAwait(false);

            if (sessionId == _activeSessionId && bytes.Length > 0)
            {
                Interlocked.Add(ref _variableTotalBytesReceived, bytes.Length);
                Interlocked.Exchange(ref _variableLastDownloadTicks, Stopwatch.GetTimestamp());
                // Only feed true wire-transfer duration (measured from host SegmentTransferStart -> full frame arrival)
                // into ABR pacing and EWMA. Excluding cold seq == 0 and host encWaitMs/queue wait prevents fast LANs
                // from collapsing 1080p High -> 720p -> 480p when prefetch requests queue behind the live encoder.
                if (sequenceNumber > 0 && _segmentTransferElapsedSec.TryRemove(sequenceNumber, out double wireSec))
                {
                    Volatile.Write(ref _variableLastDownloadSec, wireSec);
                    if (bytes.Length >= 16 * 1024)
                    {
                        long instantBps = Math.Min(1_000_000_000L, (long)((bytes.Length * 8.0) / wireSec));
                        Interlocked.Exchange(ref _variableInstantBps, instantBps);
                    }
                }
            }

            return bytes;
        }
        finally
        {
            _segmentTransferStartedTicks.TryRemove(sequenceNumber, out _);
            _segmentTransferElapsedSec.TryRemove(sequenceNumber, out _);
            _pendingSegments.TryRemove(new KeyValuePair<int, TaskCompletionSource<byte[]>>(sequenceNumber, tcs));
            _inFlightSegmentDownloads.TryRemove(sequenceNumber, out _);
        }
    }

    private async Task PrefetchSegmentInBackgroundAsync(IPeerConnection connection, Guid sessionId, int sequenceNumber)
    {
        try
        {
            if (sessionId != _activeSessionId || _prefetchedSegments.ContainsKey(sequenceNumber))
            {
                return;
            }

            byte[] bytes = await GetOrDownloadSegmentAsync(connection, sequenceNumber, CancellationToken.None).ConfigureAwait(false);
            if (sessionId != _activeSessionId || bytes.Length == 0)
            {
                return;
            }

            if (_prefetchedSegments.TryAdd(sequenceNumber, bytes))
            {
                _prefetchedOrder.Enqueue(sequenceNumber);
                while (_prefetchedSegments.Count > MaxPrefetchedSegmentCacheCount && _prefetchedOrder.TryDequeue(out int evict))
                {
                    _prefetchedSegments.TryRemove(evict, out _);
                }
            }
        }
        catch
        {
            // Best-effort prefetch; on-demand fetch retries cleanly.
        }
    }

    private (double BufferSeconds, bool IsPacingHealthy) EstimateVariableBufferHealth()
    {
        int current = Volatile.Read(ref _highestSegmentRequested);
        if (current < 0)
        {
            return (8.0, false);
        }

        int contiguousAhead = 0;
        for (int i = 1; i <= VariablePrefetchAheadSegments + 2; i++)
        {
            if (_prefetchedSegments.ContainsKey(current + i))
            {
                contiguousAhead++;
            }
            else if (_inFlightSegmentDownloads.ContainsKey(current + i))
            {
                contiguousAhead += 0;
                break;
            }
            else
            {
                break;
            }
        }

        double prefetchedSec = contiguousAhead * _segmentDurationSeconds;
        double lastDlSec = Volatile.Read(ref _variableLastDownloadSec);
        double pacingHeadroom = lastDlSec > 0
            ? Math.Clamp((_segmentDurationSeconds - lastDlSec) * 3.0, 0.5, 16.0)
            : 8.0;
        // Healthy pacing means look-ahead prefetch is full and segments arrive >= ~1.5x faster than real time.
        bool isPacingHealthy = contiguousAhead >= VariablePrefetchAheadSegments &&
                               lastDlSec > 0 &&
                               lastDlSec <= _segmentDurationSeconds * 0.65;
        return (prefetchedSec + pacingHeadroom, isPacingHealthy);
    }

    public static IReadOnlyList<VirtualSubtitleTrack> FilterSubtitlesForTier(VirtualMediaItem media, ActivePlaybackTier tier)
    {
        if (media.SidecarSubtitles.Count == 0)
        {
            return media.SidecarSubtitles;
        }

        bool isDirectMkv = tier == ActivePlaybackTier.DirectByteRange &&
                           (string.Equals(media.ContainerExtension, ".mkv", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(media.ContainerExtension, ".webm", StringComparison.OrdinalIgnoreCase));
        if (!isDirectMkv)
        {
            return media.SidecarSubtitles;
        }

        // Native MKV/WebM Direct demuxer already surfaces embedded subtitle tracks; skip duplicate external copies.
        var filtered = new List<VirtualSubtitleTrack>(media.SidecarSubtitles.Count);
        foreach (var sub in media.SidecarSubtitles)
        {
            bool isEmbedded = sub.IsEmbedded || sub.Title.Contains("(Embedded ", StringComparison.OrdinalIgnoreCase);
            if (!isEmbedded)
            {
                filtered.Add(sub);
            }
        }
        return filtered;
    }

    private async Task<IReadOnlyList<(Uri SubtitleUri, string Language, string Title)>> RegisterSidecarSubtitlesAsync(
        IPeerConnection connection,
        IReadOnlyList<VirtualSubtitleTrack> subtitles,
        double streamStartOffsetSeconds,
        CancellationToken ct)
    {
        var result = new List<(Uri, string, string)>();
        double shiftSeconds = Math.Max(0.0, streamStartOffsetSeconds);
        foreach (var sub in subtitles)
        {
            var localSubId = sub.SubtitleVirtualId;
            string localFormat = sub.Format;
            var uri = _httpBridge.RegisterSubtitle(
                _activeSessionId,
                _sessionToken,
                localSubId,
                localFormat,
                async subCt =>
                {
                    if (_cachedSubtitleBytesById.TryGetValue(localSubId, out var cachedBytes))
                    {
                        return SubtitleTimestampShifter.ShiftIfNeeded(cachedBytes, localFormat, shiftSeconds);
                    }

                    ulong reqId = (ulong)Interlocked.Increment(ref _nextReqId);
                    var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _pendingSubtitlesByRequestId[reqId] = tcs;
                    try
                    {
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(subCt);
                        timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
                        using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));

                        var req = WireControlEnvelope.Encode(
                            ControlMessageTypes.SubtitleRequest,
                            new SubtitleRequestMessage(_activeSessionId, localSubId, reqId));
                        await connection.SendControlAsync(req, timeoutCts.Token).ConfigureAwait(false);
                        byte[] bytes = await tcs.Task.ConfigureAwait(false);
                        if (bytes.Length > 0)
                        {
                            _cachedSubtitleBytesById[localSubId] = bytes;
                            return SubtitleTimestampShifter.ShiftIfNeeded(bytes, localFormat, shiftSeconds);
                        }
                        return bytes;
                    }
                    finally
                    {
                        _pendingSubtitlesByRequestId.TryRemove(reqId, out _);
                    }
                });

            result.Add((uri, sub.Language, sub.Title));
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return result;
    }

    private async Task PrefetchSidecarSubtitlesInBackgroundAsync(
        IPeerConnection connection,
        Guid sessionId,
        IReadOnlyList<VirtualSubtitleTrack> subtitles)
    {
        for (int i = 0; i < subtitles.Count; i++)
        {
            if (sessionId != _activeSessionId)
            {
                return;
            }

            var subId = subtitles[i].SubtitleVirtualId;
            if (_cachedSubtitleBytesById.ContainsKey(subId))
            {
                continue;
            }

            ulong reqId = (ulong)Interlocked.Increment(ref _nextReqId);
            var tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingSubtitlesByRequestId[reqId] = tcs;
            try
            {
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
                var req = WireControlEnvelope.Encode(
                    ControlMessageTypes.SubtitleRequest,
                    new SubtitleRequestMessage(sessionId, subId, reqId));
                await connection.SendControlAsync(req, timeoutCts.Token).ConfigureAwait(false);
                byte[] bytes = await tcs.Task.ConfigureAwait(false);
                if (sessionId == _activeSessionId && bytes.Length > 0)
                {
                    _cachedSubtitleBytesById[subId] = bytes;
                }
            }
            catch
            {
                // Best-effort prefetch; on-demand HTTP request retries cleanly.
            }
            finally
            {
                _pendingSubtitlesByRequestId.TryRemove(reqId, out _);
            }
        }
    }

    private void StartTelemetryLoop()
    {
        _telemetryLoopCts?.Cancel();
        _telemetryLoopCts?.Dispose();
        _telemetryLoopCts = new CancellationTokenSource();
        var ct = _telemetryLoopCts.Token;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(400)); // ~2.5 Hz smooth telemetry
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_activeConnection == null || _activeMedia == null)
                {
                    continue;
                }

                bool isVariable = _activeTier == ActivePlaybackTier.VariableSegmented;
                long instantBps;
                double bufferSec;
                bool isTransferIdle;
                bool isVariablePacingHealthy = false;
                long totalBytesReceived;
                if (isVariable)
                {
                    long lastTicks = Interlocked.Read(ref _variableLastDownloadTicks);
                    bool recentlyActive = lastTicks > 0 && ((Stopwatch.GetTimestamp() - lastTicks) / (double)Stopwatch.Frequency) < 6.0;
                    instantBps = recentlyActive ? Interlocked.Read(ref _variableInstantBps) : 0;
                    (bufferSec, isVariablePacingHealthy) = EstimateVariableBufferHealth();
                    isTransferIdle = _inFlightSegmentDownloads.IsEmpty && !recentlyActive && Interlocked.Read(ref _variableTotalBytesReceived) > 0;
                    if (isTransferIdle)
                    {
                        isVariablePacingHealthy = false;
                    }
                    totalBytesReceived = Interlocked.Read(ref _variableTotalBytesReceived);
                }
                else
                {
                    instantBps = _bufferController?.SampleIntervalThroughputBps() ?? 0;
                    bufferSec = _bufferController?.EstimateBufferHealthSeconds(_activeMedia.AverageBitrateBps) ?? 8.0;
                    isTransferIdle = _bufferController?.IsTransferIdle ?? false;
                    totalBytesReceived = _bufferController?.TotalBytesReceived ?? 0;
                }

                var nowUtc = DateTimeOffset.UtcNow;
                bool isInStartupRamp = _sessionStartedUtc != DateTimeOffset.MinValue &&
                                       (nowUtc - _sessionStartedUtc) < AbrDecisionEngine.StartupRampWindow;

                var decision = _abrEngine.Evaluate(new AbrEvaluationInput(
                    _activeTier,
                    _activeProfile,
                    _userPreference,
                    _activeConnection.LinkType,
                    _activeMedia.AverageBitrateBps,
                    instantBps,
                    bufferSec,
                    _hostAllowsTranscode,
                    _overrideDirectOverRelay,
                    nowUtc,
                    IsTransferIdle: isTransferIdle,
                    IsVariablePacingHealthy: isVariablePacingHealthy,
                    IsInStartupRamp: isInStartupRamp));

                if (decision.SmoothedEwmaThroughputBps > 100_000L)
                {
                    _lastMeasuredBpsByPeer[_activeConnection.RemotePeerId] = (decision.SmoothedEwmaThroughputBps, _activeConnection.LinkType, DateTimeOffset.UtcNow);
                }

                _isLowBwWarning = decision.ShowLowThroughputWarning;
                _isRelayWarning = decision.ShowRelayWarning;
                string? warn = (_isLowBwWarning || _isRelayWarning)
                    ? (decision.StatusReason ?? _lastWarningMessage)
                    : decision.StatusReason;

                string resLabel = _activeTier == ActivePlaybackTier.DirectByteRange || _activeTier == ActivePlaybackTier.HybridVideoCopyAudioTranscode
                    ? _activeMedia.ResolutionLabel
                    : (_activeProfile?.Label ?? _activeMedia.ResolutionLabel);

                var snapshot = new StreamTelemetrySnapshot(
                    _activeSessionId,
                    _activePeerName,
                    _activeConnection.LinkType,
                    _activeTier,
                    _activeTier == ActivePlaybackTier.DirectByteRange ? "Full Quality (Direct)" : _activeProfile?.Label ?? "Hybrid Direct",
                    resLabel,
                    _activeMedia.AverageBitrateBps,
                    instantBps,
                    decision.SmoothedEwmaThroughputBps,
                    bufferSec,
                    _activeConnection.CurrentRttMs,
                    totalBytesReceived,
                    _activeMedia.FileSizeBytes,
                    _isRelayWarning,
                    _isLowBwWarning,
                    decision.DirectQualityAvailableHint,
                    warn,
                    _activeEncoderName,
                    DateTimeOffset.UtcNow);

                TelemetryUpdated?.Invoke(this, snapshot);

                bool inVariablePostOpenGrace = _activeTier == ActivePlaybackTier.VariableSegmented &&
                                               _variableTierOpenedUtc != DateTimeOffset.MinValue &&
                                               (nowUtc - _variableTierOpenedUtc) < VariablePostOpenGracePeriod;
                bool inDirectPostOpenGrace = _activeTier == ActivePlaybackTier.DirectByteRange &&
                                             _directTierOpenedUtc != DateTimeOffset.MinValue &&
                                             (nowUtc - _directTierOpenedUtc) < DirectPostOpenGracePeriod;

                if (decision.ShouldSwitch && _userPreference == StreamQualityPreference.Auto && !inVariablePostOpenGrace && !inDirectPostOpenGrace)
                {
                    // Auto switches seamlessly both Direct/Hybrid -> Variable and between Variable rungs (480p <-> 720p <-> 1080p).
                    bool enteringVariable = _activeTier != ActivePlaybackTier.VariableSegmented && decision.TargetTier == ActivePlaybackTier.VariableSegmented;
                    bool changingRung = _activeTier == ActivePlaybackTier.VariableSegmented &&
                                        decision.TargetTier == ActivePlaybackTier.VariableSegmented &&
                                        decision.TargetVariableProfile != null &&
                                        !string.Equals(decision.TargetVariableProfile.Id, _activeProfile?.Id, StringComparison.OrdinalIgnoreCase);
                    if (enteringVariable || changingRung)
                    {
                        var targetProfile = decision.TargetVariableProfile;
                        long ewma = decision.SmoothedEwmaThroughputBps;
                        bool isStepUp = _activeTier == ActivePlaybackTier.VariableSegmented &&
                                        targetProfile != null &&
                                        _activeProfile != null &&
                                        targetProfile.TotalBps > _activeProfile.TotalBps;
                        _ = Task.Run(() => AutoSwitchVariableAsync(targetProfile, ewma, preserveStepDownCooldown: !isStepUp, CancellationToken.None));
                        break;
                    }
                }
            }
        }, ct);
    }

    private async Task StopInternalAsync(bool preserveSubtitleCache = false)
    {
        if (_telemetryLoopCts != null)
        {
            try { _telemetryLoopCts.Cancel(); } catch { }
            _telemetryLoopCts.Dispose();
            _telemetryLoopCts = null;
        }

        if (_activeSessionId != Guid.Empty)
        {
            _httpBridge.UnregisterSession(_activeSessionId);

            if (_activeConnection != null && _activeConnection.IsConnected)
            {
                try
                {
                    var closeMsg = WireControlEnvelope.Encode(
                        ControlMessageTypes.StreamClose,
                        new StreamCloseMessage(_activeSessionId, "ViewerStopped"));
                    await _activeConnection.SendControlAsync(closeMsg, CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }
        }

        if (_bufferController != null)
        {
            await _bufferController.DisposeAsync().ConfigureAwait(false);
            _bufferController = null;
        }

        foreach (var kvp in _pendingSegments)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingSegments.Clear();
        _segmentTransferStartedTicks.Clear();
        _segmentTransferElapsedSec.Clear();
        _inFlightSegmentDownloads.Clear();
        _prefetchedSegments.Clear();
        while (_prefetchedOrder.TryDequeue(out _)) { }
        _totalVariableSegments = int.MaxValue;
        Interlocked.Exchange(ref _variableInstantBps, 0);
        Interlocked.Exchange(ref _variableTotalBytesReceived, 0);
        Interlocked.Exchange(ref _variableLastDownloadTicks, 0);
        Volatile.Write(ref _variableLastDownloadSec, 0);
        _variableTierOpenedUtc = DateTimeOffset.MinValue;
        _directTierOpenedUtc = DateTimeOffset.MinValue;

        foreach (var kvp in _pendingSubtitlesByRequestId)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingSubtitlesByRequestId.Clear();
        if (!preserveSubtitleCache)
        {
            _cachedSubtitleBytesById.Clear();
            _cachedSubtitleMediaId = Guid.Empty;
        }

        _activeSessionId = Guid.Empty;
        _activeMedia = null;
        _activeConnection = null;
        _stateMachine.TryTransition(StreamSessionState.TornDown);
        _stateMachine.TryTransition(StreamSessionState.Idle);
    }

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".mkv" => "video/x-matroska",
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        ".avi" => "video/avi",
        ".ts" or ".m2ts" => "video/mp2t",
        ".flac" => "audio/flac",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        _ => "video/mp4"
    };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopInternalAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycleLock.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }

        _lifecycleLock.Dispose();
    }
}
