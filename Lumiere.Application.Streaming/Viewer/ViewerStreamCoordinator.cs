using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<byte[]>> _pendingSubtitles = new();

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

    private SeekAwareBufferController? _bufferController;
    private CancellationTokenSource? _telemetryLoopCts;
    private Func<double>? _positionProvider;
    private double _streamStartOffsetSeconds;
    private double _segmentDurationSeconds = 2.0;
    private int _highestSegmentRequested = -1;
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
        _activeAutoDowngradeProbeBps = null;
        return (await StartStreamInternalAsync(
            connection,
            peerDisplayName,
            item,
            viewerCaps,
            preference,
            overrideDirectOverRelay,
            startPositionSeconds,
            probedThroughputBps: null,
            forcedFallbackTier: null,
            forcedFallbackProfile: null,
            preserveStepDownCooldown: false,
            seedEwmaBps: 0,
            expectedCurrentSessionId: null,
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

            await StopInternalAsync().ConfigureAwait(false);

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

            // Guarantee automatic Direct -> Variable step-down even when talking to an older host peer that ignores ProbedThroughputBps.
            if (forcedFallbackTier == ActivePlaybackTier.VariableSegmented &&
                _hostAllowsTranscode &&
                _activeTier != ActivePlaybackTier.VariableSegmented)
            {
                _activeTier = ActivePlaybackTier.VariableSegmented;
                _activeProfile = forcedFallbackProfile ?? PlaybackTierSelector.PickBestVariableProfile(probedThroughputBps ?? 6_000_000L);
            }

            _isRelayWarning = _activeTier != ActivePlaybackTier.VariableSegmented &&
                              connection.LinkType == TransportLinkType.TurnRelayed &&
                              !overrideDirectOverRelay;

            var subtitleUris = await RegisterSidecarSubtitlesAsync(connection, preRes.Manifest, ct).ConfigureAwait(false);
            double normalizedStartSeconds = Math.Max(0.0, startPositionSeconds);
            double actualStartSeconds = _activeTier == ActivePlaybackTier.DirectByteRange ? 0.0 : normalizedStartSeconds;
            _streamStartOffsetSeconds = actualStartSeconds;
            Volatile.Write(ref _highestSegmentRequested, -1);

            Uri playbackUri = await OpenTierTransportUriAsync(
                connection,
                preRes.Manifest,
                _activeTier,
                _activeProfile,
                actualStartSeconds,
                ct).ConfigureAwait(false);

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
            ct: ct).ConfigureAwait(false);

        if (prepared != null)
        {
            StreamReloadRequested?.Invoke(this, prepared);
        }
    }

    internal async Task AutoDowngradeToVariableAsync(AbrProfile? targetProfile, long ewmaBps, CancellationToken ct = default)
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
            preserveStepDownCooldown: true,
            seedEwmaBps: ewmaBps,
            expectedCurrentSessionId: sourceSessionId,
            ct: ct).ConfigureAwait(false);

        if (prepared != null)
        {
            StreamReloadRequested?.Invoke(this, prepared);
        }
    }

    public async Task SwitchToVariableQualityFallbackAsync(CancellationToken ct = default)
    {
        var targetPref = _userPreference == StreamQualityPreference.FullQualityDirect
            ? StreamQualityPreference.Auto
            : StreamQualityPreference.Locked1080pBalanced;

        await SwitchQualityPreferenceAsync(targetPref, overrideDirectOverRelay: false, ct).ConfigureAwait(false);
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
                if (_pendingSegments.TryRemove((int)header.OffsetOrSequence, out var segTcs))
                {
                    segTcs.TrySetResult(payload.ToArray());
                }
                break;

            case BulkFrameKind.SubtitlePayload:
                var foundKey = default(Guid);
                foreach (var kvp in _pendingSubtitles)
                {
                    foundKey = kvp.Key;
                    break;
                }
                if (foundKey != default && _pendingSubtitles.TryRemove(foundKey, out var subTcs))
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
            _bufferController = new SeekAwareBufferController(_activeSessionId, media.VirtualMediaId, media.FileSizeBytes, connection);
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
            _activeProfile ??= AbrProfile.StandardLadder[^1];
            _outputPreservesHdr = false;
        }
        _segmentDurationSeconds = openRes.SegmentDurationSeconds > 0 ? openRes.SegmentDurationSeconds : 2.0;
        if (!string.IsNullOrWhiteSpace(openRes.WarningOrError))
        {
            _lastWarningMessage = openRes.WarningOrError;
        }

        return _httpBridge.RegisterVariableStream(
            _activeSessionId,
            _sessionToken,
            Math.Max(1.0, media.Duration.TotalSeconds - startSeconds),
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

        var tcs = _pendingSegments.GetOrAdd(sequenceNumber, _ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
        ulong reqId = (ulong)Interlocked.Increment(ref _nextReqId);
        var msg = WireControlEnvelope.Encode(
            ControlMessageTypes.SegmentRequest,
            new SegmentRequestMessage(_activeSessionId, reqId, 0, sequenceNumber));

        await connection.SendControlAsync(msg, ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var reg = timeout.Token.Register(() => tcs.TrySetCanceled(timeout.Token));
        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<(Uri SubtitleUri, string Language, string Title)>> RegisterSidecarSubtitlesAsync(
        IPeerConnection connection,
        VirtualMediaItem media,
        CancellationToken ct)
    {
        var result = new List<(Uri, string, string)>();
        foreach (var sub in media.SidecarSubtitles)
        {
            var localSubId = sub.SubtitleVirtualId;
            var uri = _httpBridge.RegisterSubtitle(
                _activeSessionId,
                _sessionToken,
                localSubId,
                sub.Format,
                async subCt =>
                {
                    var tcs = _pendingSubtitles.GetOrAdd(localSubId, _ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));
                    ulong reqId = (ulong)Interlocked.Increment(ref _nextReqId);
                    var req = WireControlEnvelope.Encode(
                        ControlMessageTypes.SubtitleRequest,
                        new SubtitleRequestMessage(_activeSessionId, localSubId, reqId));
                    await connection.SendControlAsync(req, subCt).ConfigureAwait(false);
                    return await tcs.Task.ConfigureAwait(false);
                });

            result.Add((uri, sub.Language, sub.Title));
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return result;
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

                long instantBps = _bufferController?.SampleIntervalThroughputBps() ?? 0;
                double bufferSec = _bufferController?.EstimateBufferHealthSeconds(_activeMedia.AverageBitrateBps) ?? 8.0;
                bool isTransferIdle = _bufferController?.IsTransferIdle ?? false;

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
                    DateTimeOffset.UtcNow,
                    IsTransferIdle: isTransferIdle));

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
                    _bufferController?.TotalBytesReceived ?? 0,
                    _activeMedia.FileSizeBytes,
                    _isRelayWarning,
                    _isLowBwWarning,
                    decision.DirectQualityAvailableHint,
                    warn,
                    _activeEncoderName,
                    DateTimeOffset.UtcNow);

                TelemetryUpdated?.Invoke(this, snapshot);

                if (decision.ShouldSwitch && _userPreference == StreamQualityPreference.Auto)
                {
                    // On automatic Direct/Hybrid -> Variable downgrade, step down cleanly with probed throughput so the host does not re-select Direct.
                    if (_activeTier != ActivePlaybackTier.VariableSegmented && decision.TargetTier == ActivePlaybackTier.VariableSegmented)
                    {
                        var targetProfile = decision.TargetVariableProfile;
                        long ewma = decision.SmoothedEwmaThroughputBps;
                        _ = Task.Run(() => AutoDowngradeToVariableAsync(targetProfile, ewma, CancellationToken.None));
                        break;
                    }
                }
            }
        }, ct);
    }

    private async Task StopInternalAsync()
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

        foreach (var kvp in _pendingSubtitles)
        {
            kvp.Value.TrySetCanceled();
        }
        _pendingSubtitles.Clear();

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
