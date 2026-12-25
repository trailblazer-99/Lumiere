using System;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Services.Display;

internal readonly record struct FreezeSnapshotData(byte[]? Bgra, int Width, int Height);

internal sealed record FrameServerModeSwitchHost(
    Func<PlaybackSession?> GetSession,
    Func<MediaPlayerElement?> GetGlobalVideoPlayer,
    Func<Stretch> GetVideoStretch,
    Func<Grid?> GetFloatingVideoContainer,
    Func<bool> IsCleanedUp,
    Func<bool> IsFullscreenVideoActive,
    Func<bool> IsFullscreenTransitioning,
    Func<AppWindowPresenterKind?> GetPresenterKind,
    Func<bool> HasActiveTransitionFreezeBitmap,
    Func<long> GetTransitionFreezeGeneration,
    Action<bool> SetSwitchingControlsIndicatorVisible,
    Action ApplyFullscreenSchemeUiVisuals,
    Action RefreshFullscreenOverlayGlassActivity,
    Action SyncFrameServerVideoSurface,
    Action RenderFrameServerSwapChain,
    Action TryRunHdrPipelineOnFullscreenPlayer,
    Action<bool> DisposeTransitionFreezeResources,
    Action FlushTransitionFreezeVisual,
    Func<MediaItem, Grid, int, Task<FreezeSnapshotData>?, Task<long>> CaptureAndAttachTransitionFreezeAsync,
    Func<long, Task?, bool, bool, bool, long, double, Task> WaitForPlaybackSurfaceReadyAndDismissFreezeAsync);

/// <summary>
/// Orchestrates inline FrameServer toggles, freeze-frame handoffs, and source-reload fallbacks.
/// </summary>
internal sealed class FrameServerModeSwitchCoordinator
{
    private readonly FrameServerModeSwitchHost _host;
    private long _schemeSwitchGeneration;

    public FrameServerModeSwitchCoordinator(FrameServerModeSwitchHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    internal long CurrentGeneration => Volatile.Read(ref _schemeSwitchGeneration);

    internal long AdvanceGeneration() => Interlocked.Increment(ref _schemeSwitchGeneration);

    internal (int SnapW, int SnapH) ComputeFreezeExtractSize()
    {
        var session = _host.GetSession();
        uint natW = session?.MediaPlayer?.PlaybackSession?.NaturalVideoWidth ?? 0;
        uint natH = session?.MediaPlayer?.PlaybackSession?.NaturalVideoHeight ?? 0;
        if (natW > 0 && natH > 0)
        {
            int snapW = Math.Clamp((int)natW, 160, 960);
            int snapH = Math.Clamp((int)Math.Round(snapW * ((double)natH / natW)), 90, 960);
            return (Math.Max(2, (snapW / 2) * 2), Math.Max(2, (snapH / 2) * 2));
        }
        return (960, 540);
    }

    internal Task<FreezeSnapshotData> PrewarmAndExtractFreezeSnapshotAsync(string filePath, double posSeconds)
    {
        var (snapW, snapH) = ComputeFreezeExtractSize();
        return Task.Run(() =>
        {
            try
            {
                MediaFoundationThumbnailExtractor.PrewarmReader(filePath);
                byte[]? bgra = MediaFoundationThumbnailExtractor.ExtractThumbnailBgra(filePath, posSeconds, snapW, snapH);
                return new FreezeSnapshotData(bgra, snapW, snapH);
            }
            catch
            {
                return new FreezeSnapshotData(null, snapW, snapH);
            }
        });
    }

    internal void RebindMpoVideoSurface(MediaPlayer? player)
    {
        var globalPlayer = _host.GetGlobalVideoPlayer();
        if (globalPlayer == null || player == null)
        {
            return;
        }

        try
        {
            if (ReferenceEquals(globalPlayer.MediaPlayer, player))
            {
                globalPlayer.SetMediaPlayer(null);
            }
            globalPlayer.SetMediaPlayer(player);
            globalPlayer.Stretch = _host.GetVideoStretch();
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[RebindMpoVideoSurface] Handled: {ex.Message}");
        }
    }

    internal async Task ShowSwitchingIndicatorIfSlowAsync(long switchGen, int delayMs = 180)
    {
        try
        {
            await Task.Delay(delayMs);
            if (!_host.IsCleanedUp() &&
                switchGen == Volatile.Read(ref _schemeSwitchGeneration) &&
                _host.IsFullscreenVideoActive())
            {
                _host.SetSwitchingControlsIndicatorVisible(true);
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    internal async Task ApplyLiquidGlassRefractionPreferenceAsync(bool enabled, bool refreshUiTheming = true)
    {
        var session = _host.GetSession();
        if (!refreshUiTheming)
        {
            try
            {
                if (session != null)
                {
                    await session.ApplyLiquidGlassRefractionModeAsync(enabled);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[ApplyLiquidGlassRefractionPreferenceAsync] Handled: {ex.Message}");
            }

            _host.SyncFrameServerVideoSurface();
            return;
        }

        _host.ApplyFullscreenSchemeUiVisuals();

        var currentTrack = session?.CurrentTrack;
        bool willToggleFrameServer = session != null &&
                                     currentTrack is { IsVideo: true } &&
                                     session.MediaPlayer?.Source != null &&
                                     session.MediaPlayer.IsVideoFrameServerEnabled != enabled;

        if (!willToggleFrameServer)
        {
            try
            {
                if (session != null)
                {
                    await session.ApplyLiquidGlassRefractionModeAsync(enabled);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[ApplyLiquidGlassRefractionPreferenceAsync] Handled: {ex.Message}");
            }

            _host.SyncFrameServerVideoSurface();
            if (enabled)
            {
                LiquidGlassVideoFrameService.Instance.PrewarmCurrentFullscreenFrostedFrame();
            }
            return;
        }

        await ExecuteBridgedModeSwitchAsync(
            session!,
            currentTrack!,
            enabled,
            prestartedPrepTask: null,
            prestartedFreezeTask: null,
            showPrepSlowBadge: true,
            requireFullscreen: false);
    }

    internal async Task<bool> TrySwitchToFrameServerInlineAsync(
        PlaybackSession session,
        bool requireFullscreen,
        long switchGen,
        long initialFrameVersion)
    {
        if (!session.TryToggleFrameServerInline(true))
        {
            return false;
        }

        _host.SyncFrameServerVideoSurface();

        var frameService = LiquidGlassVideoFrameService.Instance;
        if (!frameService.HasReadyPresenterFrame || frameService.FrameVersion <= initialFrameVersion)
        {
            var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnReady()
            {
                if (frameService.HasReadyPresenterFrame && frameService.FrameVersion > initialFrameVersion)
                {
                    readyTcs.TrySetResult(true);
                }
            }

            frameService.VideoPresenterFrameReady += OnReady;
            frameService.FrameUpdated += OnReady;
            try
            {
                OnReady();
                if (!readyTcs.Task.IsCompleted)
                {
                    await Task.WhenAny(readyTcs.Task, Task.Delay(240));
                }
            }
            finally
            {
                frameService.VideoPresenterFrameReady -= OnReady;
                frameService.FrameUpdated -= OnReady;
            }
        }

        bool presenterMismatch = requireFullscreen &&
                                 (_host.GetPresenterKind() != AppWindowPresenterKind.FullScreen || _host.IsFullscreenTransitioning());
        if (_host.IsCleanedUp() || presenterMismatch || switchGen != Volatile.Read(ref _schemeSwitchGeneration))
        {
            return true;
        }

        if (frameService.HasReadyPresenterFrame && frameService.FrameVersion > initialFrameVersion)
        {
            _host.RenderFrameServerSwapChain();
            _host.RefreshFullscreenOverlayGlassActivity();
            if (_host.IsFullscreenVideoActive())
            {
                _host.TryRunHdrPipelineOnFullscreenPlayer();
                frameService.PrewarmCurrentFullscreenFrostedFrame();
            }
            return true;
        }

        // Revert inline toggle cleanly if no FrameServer callback arrived so reload fallback can populate buffers.
        session.TryToggleFrameServerInline(false);
        RebindMpoVideoSurface(session.MediaPlayer);
        _host.SyncFrameServerVideoSurface();
        return false;
    }

    internal async Task ExecuteBridgedModeSwitchAsync(
        PlaybackSession session,
        MediaItem currentTrack,
        bool targetFrameServer,
        Task<(IMediaPlaybackSource? Source, int RequestVersion)>? prestartedPrepTask,
        Task<FreezeSnapshotData>? prestartedFreezeTask,
        bool showPrepSlowBadge,
        bool requireFullscreen,
        long? preallocatedGen = null)
    {
        long switchGen = preallocatedGen ?? Interlocked.Increment(ref _schemeSwitchGeneration);
        long initialFrameVersion = LiquidGlassVideoFrameService.Instance.FrameVersion;
        long freezeGen = 0;
        IMediaPlaybackSource? preparedSource = null;

        try
        {
            if (prestartedPrepTask == null)
            {
                bool presenterMismatchInline = requireFullscreen &&
                                               (_host.GetPresenterKind() != AppWindowPresenterKind.FullScreen || _host.IsFullscreenTransitioning());
                if (_host.IsCleanedUp() || presenterMismatchInline || switchGen != Volatile.Read(ref _schemeSwitchGeneration))
                {
                    return;
                }

                if (!targetFrameServer)
                {
                    var container = _host.GetFloatingVideoContainer();
                    if (container != null)
                    {
                        freezeGen = await _host.CaptureAndAttachTransitionFreezeAsync(currentTrack, container, 280, null);
                    }

                    if (session.TryToggleFrameServerInline(false))
                    {
                        RebindMpoVideoSurface(session.MediaPlayer);
                        _host.SyncFrameServerVideoSurface();
                        _host.RefreshFullscreenOverlayGlassActivity();
                        if (_host.IsFullscreenVideoActive())
                        {
                            _host.TryRunHdrPipelineOnFullscreenPlayer();
                        }
                        if (freezeGen != 0)
                        {
                            await _host.WaitForPlaybackSurfaceReadyAndDismissFreezeAsync(
                                freezeGen,
                                null,
                                false,
                                false,
                                false,
                                initialFrameVersion,
                                0.0);
                        }
                        return;
                    }
                    else if (freezeGen != 0 && freezeGen == _host.GetTransitionFreezeGeneration())
                    {
                        _host.DisposeTransitionFreezeResources(true);
                        freezeGen = 0;
                    }
                }
                else if (await TrySwitchToFrameServerInlineAsync(session, requireFullscreen, switchGen, initialFrameVersion))
                {
                    return;
                }
            }

            if (showPrepSlowBadge)
            {
                _ = ShowSwitchingIndicatorIfSlowAsync(switchGen, delayMs: 180);
            }

            var prepTask = prestartedPrepTask ?? session.PrepareModeSwitchSourceAsync(currentTrack);
            var (source, reqVer) = await prepTask;
            preparedSource = source;

            bool presenterMismatch = requireFullscreen &&
                                     (_host.GetPresenterKind() != AppWindowPresenterKind.FullScreen || _host.IsFullscreenTransitioning());
            if (preparedSource == null || _host.IsCleanedUp() || presenterMismatch || switchGen != Volatile.Read(ref _schemeSwitchGeneration))
            {
                session.DiscardPreparedSource(ref preparedSource);
                return;
            }

            if (!showPrepSlowBadge)
            {
                _ = ShowSwitchingIndicatorIfSlowAsync(switchGen, delayMs: 180);
            }

            var freezeContainer = _host.GetFloatingVideoContainer();
            if (freezeContainer != null)
            {
                int mfTimeout = targetFrameServer ? 500 : 320;
                freezeGen = await _host.CaptureAndAttachTransitionFreezeAsync(
                    currentTrack,
                    freezeContainer,
                    mfTimeout,
                    prestartedFreezeTask);
            }

            presenterMismatch = requireFullscreen &&
                                (_host.GetPresenterKind() != AppWindowPresenterKind.FullScreen || _host.IsFullscreenTransitioning());
            if (_host.IsCleanedUp() || presenterMismatch || switchGen != Volatile.Read(ref _schemeSwitchGeneration))
            {
                session.DiscardPreparedSource(ref preparedSource);
                if (freezeGen != 0 && freezeGen == _host.GetTransitionFreezeGeneration())
                {
                    _host.DisposeTransitionFreezeResources(true);
                }
                return;
            }

            if (_host.HasActiveTransitionFreezeBitmap())
            {
                _host.FlushTransitionFreezeVisual();
                await Task.Delay(16);
            }
            else if (_host.IsFullscreenVideoActive())
            {
                _host.SetSwitchingControlsIndicatorVisible(true);
            }

            presenterMismatch = requireFullscreen &&
                                (_host.GetPresenterKind() != AppWindowPresenterKind.FullScreen || _host.IsFullscreenTransitioning());
            if (_host.IsCleanedUp() || presenterMismatch || switchGen != Volatile.Read(ref _schemeSwitchGeneration))
            {
                session.DiscardPreparedSource(ref preparedSource);
                if (freezeGen != 0 && freezeGen == _host.GetTransitionFreezeGeneration())
                {
                    _host.DisposeTransitionFreezeResources(true);
                }
                return;
            }

            bool wasPlaying = false;
            try { wasPlaying = session.MediaPlayer?.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            var sourceToCommit = preparedSource;
            preparedSource = null;
            bool swapped = session.CommitPreparedFrameServerSwitch(
                sourceToCommit,
                reqVer,
                targetFrameServer,
                wasPlaying,
                out double committedResumePos);

            _host.SyncFrameServerVideoSurface();
            _host.RefreshFullscreenOverlayGlassActivity();

            if (freezeGen != 0)
            {
                await _host.WaitForPlaybackSurfaceReadyAndDismissFreezeAsync(
                    freezeGen,
                    null,
                    targetFrameServer,
                    wasPlaying,
                    swapped,
                    initialFrameVersion,
                    committedResumePos);
            }
            if (_host.IsFullscreenVideoActive())
            {
                _host.TryRunHdrPipelineOnFullscreenPlayer();
                if (targetFrameServer)
                {
                    LiquidGlassVideoFrameService.Instance.PrewarmCurrentFullscreenFrostedFrame();
                }
            }
        }
        catch (Exception ex)
        {
            session.DiscardPreparedSource(ref preparedSource);
            LumiereDiagnosticsLogger.Log($"[ExecuteBridgedModeSwitchAsync] Live switch handled: {ex.Message}");
            if (freezeGen != 0 && freezeGen == _host.GetTransitionFreezeGeneration())
            {
                _host.DisposeTransitionFreezeResources(true);
            }
        }
        finally
        {
            if (switchGen == Volatile.Read(ref _schemeSwitchGeneration))
            {
                Interlocked.Increment(ref _schemeSwitchGeneration);
                _host.SetSwitchingControlsIndicatorVisible(false);
            }
        }
    }
}
