using Microsoft.UI;
using Windows.UI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.Media.Playback;
using Windows.Storage;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _positionTimer;

    private Models.IVideoStagePage? _activeVideoStagePage;

    private int _mpoRebindGeneration;

    internal Models.IVideoStagePage? ActiveVideoStagePage =>
        ContentFrame?.Content is Models.IVideoStagePage stage &&
        !stage.IsNavigatedFrom &&
        stage.IsHostingVideoOnScreen
            ? stage
            : null;

    internal void ResetFloatingVideoContainerToCollapsed()
    {
        Services.Display.LumenVideoFrameService.Instance.IsMiniPlayerDocked = false;
        Services.Display.LumenVideoFrameService.Instance.MiniPlayerCornerRadius = 0f;
        if (FloatingVideoContainer == null)
        {
            return;
        }

        VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
        Visual elementVisual = ElementCompositionPreview.GetElementVisual(FloatingVideoContainer);
        if (elementVisual != null)
        {
            elementVisual.StopAnimation("Offset");
            elementVisual.StopAnimation("Scale");
            elementVisual.StopAnimation("Opacity");
            VisualDiagnosticsHelper.ResetAndValidateVisualTransform(elementVisual);
        }

        FloatingVideoContainer.Clip = null;
        FloatingVideoContainer.ClearValue(Panel.BackgroundProperty);
        FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
        Grid.SetRow(FloatingVideoContainer, 0);
        Grid.SetRowSpan(FloatingVideoContainer, 1);
        FloatingVideoContainer.Width = double.NaN;
        FloatingVideoContainer.Height = double.NaN;
        FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
        FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
        FloatingVideoContainer.Margin = new Thickness(0.0);
        Canvas.SetZIndex(FloatingVideoContainer, 10);
        FloatingVideoContainer.IsHitTestVisible = false;
        if (FloatingVideoContainer.Visibility != Visibility.Collapsed)
        {
            FloatingVideoContainer.Visibility = Visibility.Collapsed;
        }
    }

    internal void ScheduleMpoSurfaceRebindIfNeeded(bool reparented, bool crossedMiniStageBoundary)
    {
        if ((!reparented && !crossedMiniStageBoundary) || _isCleanedUp || GlobalVideoPlayer == null)
        {
            return;
        }
        if (Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo)
        {
            return;
        }

        MediaPlayer? activePlayer = _playback?.Session?.MediaPlayer ?? GlobalVideoPlayer.MediaPlayer;
        if (activePlayer == null)
        {
            return;
        }

        bool isPausedOrIdle = activePlayer.PlaybackSession?.PlaybackState != MediaPlaybackState.Playing;
        if (!isPausedOrIdle && !crossedMiniStageBoundary)
        {
            return;
        }

        int rebindGen = Interlocked.Increment(ref _mpoRebindGeneration);
        var expectedParent = GlobalVideoPlayer.Parent;
        DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            if (_isCleanedUp ||
                rebindGen != Volatile.Read(ref _mpoRebindGeneration) ||
                _isFullscreenTransitioning ||
                _isPipTransitioning ||
                Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo)
            {
                return;
            }
            if (GlobalVideoPlayer == null || !ReferenceEquals(GlobalVideoPlayer.Parent, expectedParent))
            {
                return;
            }
            if (!GlobalVideoPlayer.IsLoaded || GlobalVideoPlayer.ActualWidth <= 1.0 || GlobalVideoPlayer.ActualHeight <= 1.0)
            {
                return;
            }

            MediaPlayer? currentPlayer = _playback?.Session?.MediaPlayer ?? GlobalVideoPlayer.MediaPlayer;
            if (currentPlayer == null)
            {
                return;
            }

            bool currentlyPausedOrIdle = currentPlayer.PlaybackSession?.PlaybackState != MediaPlaybackState.Playing;
            if (currentlyPausedOrIdle || crossedMiniStageBoundary)
            {
                ModeSwitchCoordinator.RebindMpoVideoSurface(currentPlayer);
            }
        });
    }

    internal void DockGlobalVideoPlayerToPageHost(Panel host)
    {
        if (GlobalVideoPlayer == null || host == null)
        {
            return;
        }

        bool fromFloatingMini = ReferenceEquals(GlobalVideoPlayer.Parent, FloatingVideoContainer);
        bool reparented = GlobalVideoPlayer.Parent != host;
        if (reparented)
        {
            if (GlobalVideoPlayer.Parent is Panel p) p.Children.Remove(GlobalVideoPlayer);
            else if (GlobalVideoPlayer.Parent is Border b) b.Child = null;
            else if (GlobalVideoPlayer.Parent is ContentControl cc) cc.Content = null;
            if (GlobalVideoPlayer.Parent == null && !host.Children.Contains(GlobalVideoPlayer))
            {
                host.Children.Insert(0, GlobalVideoPlayer);
            }
        }

        var placement = VideoAspectLayoutHelper.ComputeStagePlacement(
            host.ActualWidth,
            host.ActualHeight,
            AppServices.PlaybackViewModel.SelectedAspectRatio,
            AppServices.PlaybackViewModel.VideoStretch);
        GlobalVideoPlayer.Width = placement.Width;
        GlobalVideoPlayer.Height = placement.Height;
        GlobalVideoPlayer.HorizontalAlignment = double.IsNaN(placement.Width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        GlobalVideoPlayer.VerticalAlignment = double.IsNaN(placement.Height) ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        GlobalVideoPlayer.Stretch = placement.Stretch;
        GlobalVideoPlayer.CornerRadius = new CornerRadius(0.0);
        GlobalVideoPlayer.Margin = new Thickness(0.0);
        GlobalVideoPlayer.Visibility = Visibility.Visible;
        GlobalVideoPlayer.IsHitTestVisible = true;

        if (_playback?.Session?.MediaPlayer != null && GlobalVideoPlayer.MediaPlayer != _playback.Session.MediaPlayer)
        {
            try
            {
                GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        ResetFloatingVideoContainerToCollapsed();
        TransportControls?.SetMiniVideoPlayer(null);
        SyncFrameServerVideoSurfaceFast();
        ScheduleMpoSurfaceRebindIfNeeded(reparented, fromFloatingMini);
    }

    internal void UndockGlobalVideoPlayerToFloatingContainer(Panel? sourceHostPanel)
    {
        bool hadSourceHost = sourceHostPanel != null && GlobalVideoPlayer != null && sourceHostPanel.Children.Contains(GlobalVideoPlayer);
        if (hadSourceHost)
        {
            sourceHostPanel!.Children.Remove(GlobalVideoPlayer!);
        }

        ResetFloatingVideoContainerToCollapsed();

        if (GlobalVideoPlayer != null && FloatingVideoContainer != null && GlobalVideoPlayer.Parent != FloatingVideoContainer)
        {
            ReparentGlobalVideoPlayer(FloatingVideoContainer);
        }

        SyncFrameServerVideoSurfaceFast();
        if (IsVideoPlaybackActive && !_isFullscreenTransitioning && !_isPipTransitioning)
        {
            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                SyncFloatingVideoPlayer(force: true);
            });
        }
    }

    private readonly DispatcherTimer _videoControlsTimer;

    private readonly Dictionary<UIElement, double> _targetOpacities = new Dictionary<UIElement, double>();

    private static readonly TimeSpan PositionSaveInterval = TimeSpan.FromSeconds(5L);

    private static readonly TimeSpan VideoFrameCaptureInterval = TimeSpan.FromSeconds(5L);

    private DateTime _lastPositionSaveTime = DateTime.MinValue;

    private DateTime _lastVideoFrameCaptureTime = DateTime.MinValue;

    private bool _isVideoFrameCaptureInProgress;

    private bool _isCursorHidden;

    private bool _lastLayoutWasVideoActive;

    public void RestartVideoControlsTimer()
    {
        _videoControlsTimer?.Stop();
        _videoControlsTimer?.Start();
    }

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    private void SetCursorVisibility(bool visible)
    {
        try
        {
            if (visible && _isCursorHidden)
            {
                ShowCursor(bShow: true);
                _isCursorHidden = false;
            }
            else if (!visible && !_isCursorHidden)
            {
                ShowCursor(bShow: false);
                _isCursorHidden = true;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void NotifyActivityInFullscreen()
    {
        AppWindow appWindow = AppWindow;
        if (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen)
        {
            if (!_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
            {
                ShowVideoControls();
                _videoControlsTimer.Stop();
                _videoControlsTimer.Start();
            }
            return;
        }
        AppWindow appWindow2 = AppWindow;
        if ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            ShowMiniPlayerControls();
            _miniPlayerInteractionTimer?.Stop();
            _miniPlayerInteractionTimer?.Start();
        }
    }

    private void WireTransportBar()
    {
        TransportControls.PlayPauseRequested += (object? _, EventArgs _) =>
        {
            if ((object)_playback.CurrentTrack == null)
            {
                MediaItem mediaItem = MediaLibraryService.AudioTracks.FirstOrDefault();
                if ((object)mediaItem != null)
                {
                    _playback.PlayTrack(mediaItem);
                }
            }
            else
            {
                _playback.TogglePlayPauseCommand.Execute(null);
            }
        };
        TransportControls.PreviousRequested += (object? _, EventArgs _) =>
        {
            _playback.PreviousCommand.Execute(null);
        };
        TransportControls.NextRequested += (object? _, EventArgs _) =>
        {
            _playback.NextCommand.Execute(null);
        };
        TransportControls.ShuffleRequested += (object? _, EventArgs _) =>
        {
            _playback.ToggleShuffleCommand.Execute(null);
        };
        TransportControls.RepeatRequested += (_, _) => _playback.CycleRepeatModeCommand.Execute(null);
        bool _isStoppingPlayback = false;
        TransportControls.StopRequested += (object? _, EventArgs _) =>
        {
            if (!_isStoppingPlayback)
            {
                _isStoppingPlayback = true;
                DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
                {
                    try
                    {
                        AppWindow appWindow = AppWindow;
                        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
                        {
                            await SetFullScreenModeAsync(isFullScreen: false);
                        }
                        else
                        {
                            AppWindow appWindow2 = AppWindow;
                            if ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                            {
                                TogglePipMode();
                            }
                        }
                        _playback.Stop();
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        _isStoppingPlayback = false;
                    }
                }, "WireTransportBar", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 1096);
            }
        };
        bool _wasPlayingBeforeScrub = false;
        TransportControls.ScrubbingPositionChanged += (object? _, double seconds) =>
        {
            if (_playback.IsPlaying)
            {
                _wasPlayingBeforeScrub = true;
                _playback.Session.Pause();
            }
            _playback.Seek(seconds);
        };
        TransportControls.ScrubbingEnded += (object? _, double _) =>
        {
            if (_wasPlayingBeforeScrub)
            {
                _playback.Session.Play();
                _wasPlayingBeforeScrub = false;
            }
            _playback.Session.SaveCurrentResumePosition();
        };
        TransportControls.PositionChanged += (object? _, double seconds) =>
        {
            _playback.Seek(seconds);
            _playback.Session.SaveCurrentResumePosition();
        };
        TransportControls.VolumeChanged += (object? _, double volume) =>
        {
            _playback.SetVolume(volume);
        };
        TransportControls.MuteToggled += (object? _, EventArgs _) =>
        {
            ToggleMute();
        };
        TransportControls.QueueRequested += (object? _, EventArgs _) =>
        {
            MediaItem currentTrack = _playback.CurrentTrack;
            if ((object)currentTrack != null && currentTrack.IsVideo && (currentTrack.IsSeries || currentTrack.SeasonNumber > 0 || !string.IsNullOrWhiteSpace(currentTrack.SeriesTitle) || TvShowHelper.ExtractTvEpisodeInfo(currentTrack) != null))
            {
                EnsureTvEpisodeQueueOverlay()?.Toggle();
            }
            else
            {
                if ((object)_queueFlyout == null)
                {
                    _queueFlyout = CreateQueueFlyout();
                }
                _queueFlyout.ShowAt(TransportControls.QueueButtonControl);
            }
        };
        TransportControls.TvEpisodeQueueRequested += (object? _, EventArgs _) =>
        {
            EnsureTvEpisodeQueueOverlay()?.Toggle();
        };
        TransportControls.PipRequested += (object? _, EventArgs _) =>
        {
            TogglePipMode();
        };
        TransportControls.FullscreenRequested += OnFullscreenRequested;
        TransportControls.BarGridTapped += (object? _, EventArgs _) =>
        {
            MediaItem currentTrack = _playback.CurrentTrack;
            if ((object)currentTrack != null && currentTrack.IsVideo)
            {
                _playback.IsVideoPlayerActive = true;
                if (ContentFrame.CurrentSourcePageType != typeof(VideoPage))
                {
                    RootNavigationView.SelectedItem = FindNavItem("videos");
                    NavigateTo(typeof(VideoPage));
                }
            }
        };
        TransportControls.TrackClicked += async (object? _, EventArgs _) =>
        {
            try
            {
                MediaItem currentTrack = _playback.CurrentTrack;
                if ((object)currentTrack != null)
                {
                    if (currentTrack.IsVideo)
                    {
                        _playback.IsVideoPlayerActive = true;
                    }
                    if (IsFullscreenVideoActive || _isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.Fullscreen || CurrentPresentationMode == PresentationMode.TransitioningToWindowed)
                    {
                        await SetFullScreenModeAsync(isFullScreen: false);
                    }
                    NavigateForTrack(currentTrack);
                }
            }
            catch (Exception)
            {
            }
        };
        TransportControls.InfoButtonClicked += (object? _, EventArgs _) =>
        {
            ToggleMetadataOverlayGlobal();
        };
    }

    private void OnPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        try
        {
            if (e.PropertyName == nameof(PlaybackViewModel.Volume))
            {
                if (TransportControls.Volume != _playback.Volume)
                {
                    TransportControls.Volume = _playback.Volume;
                }
                if (AppWindow?.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                {
                    UpdateMiniVolumeIcon();
                }
                return;
            }
            if (e.PropertyName == nameof(PlaybackViewModel.IsMuted))
            {
                if (TransportControls.IsMuted != _playback.IsMuted)
                {
                    TransportControls.IsMuted = _playback.IsMuted;
                }
                if (AppWindow?.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                {
                    UpdateMiniVolumeIcon();
                }
                return;
            }
            if (e.PropertyName == "PositionSeconds")
            {
                if (TransportControls.Position != _playback.PositionSeconds)
                {
                    TransportControls.Position = _playback.PositionSeconds;
                }
                return;
            }
            if (e.PropertyName == "IsPlaying")
            {
                TransportControls.IsPlaying = _playback.IsPlaying;
                UpdateMiniPlayPauseIcon();
                if (_playback.IsPlaying)
                {
                    _positionTimer.Start();
                    if (PlaybackInfoBadge != null)
                    {
                        PlaybackInfoBadge.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    _positionTimer.Stop();
                    if (PlaybackInfoBadge != null)
                    {
                        PlaybackInfoBadge.Visibility = Visibility.Collapsed;
                    }
                }
                if (IsCinematicAdaptiveActive())
                {
                    SyncCinematicAdaptiveTransition();
                }
                return;
            }
            if (e.PropertyName == "CurrentTrack" || e.PropertyName == "PositionSeconds" || e.PropertyName == "Volume" || e.PropertyName == "IsMuted" || e.PropertyName == "IsShuffleEnabled" || e.PropertyName == "RepeatMode" || e.PropertyName == "Queue")
            {
                SyncTransportBar();
                try
                {
                    Bindings.Update();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            if (e.PropertyName == "CurrentTrack")
            {
                MediaItem currentTrack = _playback.CurrentTrack;
                if ((object)currentTrack != null)
                {
                    AppWindow appWindow3 = AppWindow;
                    if (((object)appWindow3 == null || appWindow3.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay) && !_wasInPipMode && _expectedPresenterKind != AppWindowPresenterKind.CompactOverlay && CurrentPresentationMode != PresentationMode.Pip)
                    {
                        if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen)
                        {
                            // In the middle of presentation transition: suppress re-entrant transition and navigation
                            return;
                        }

                        if (IsFullscreenVideoActive || CurrentPresentationMode == PresentationMode.Fullscreen)
                        {
                            DispatcherQueue.TryEnqueue(async () =>
                            {
                                if (_isFullscreenTransitioning) return;
                                await SetFullScreenModeAsync(isFullScreen: false);
                                if (!_isFullscreenTransitioning)
                                {
                                    NavigateForTrack(currentTrack);
                                }
                            });
                        }
                        else if (ContentFrame?.CurrentSourcePageType != typeof(NowPlayingPage))
                        {
                            NavigateForTrack(currentTrack);
                        }
                    }
                }
            }
            if (e.PropertyName == "CurrentTrack" || e.PropertyName == "IsVideoPlayerActive" || e.PropertyName == "VideoStretch" || e.PropertyName == "SelectedAspectRatio")
            {
                UpdateLayoutForVideoMode();
                if (IsCinematicAdaptiveActive())
                {
                    SyncCinematicAdaptiveTransition();
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private void SyncTransportBar()
    {
        TransportControls.CurrentTrack = _playback.CurrentTrack;
        TransportControls.UpdateTrackInfo();
        TransportControls.IsPlaying = _playback.IsPlaying;
        TransportControls.Position = _playback.PositionSeconds;
        TransportControls.Volume = _playback.Volume;
        TransportControls.IsMuted = _playback.IsMuted;
        TransportControls.IsShuffleEnabled = _playback.IsShuffleEnabled;
        TransportControls.RepeatMode = _playback.RepeatMode;
        UpdateMiniPlayPauseIcon();
        UpdateTransportBarVisibility();
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            UpdateMiniPlayer();
        }
    }

    private void OnPositionTimerTick(object? sender, object e)
    {
        try
        {
            MediaItem currentTrack = _playback.CurrentTrack;
            if (!_playback.IsPlaying || (object)currentTrack == null)
            {
                return;
            }
            _playback.PositionSeconds = _playback.Session.PositionSeconds;
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay && !_isMiniSliderSeeking)
            {
                double totalSeconds = currentTrack.Duration.TotalSeconds;
                if (totalSeconds <= 0.0)
                {
                    MediaPlaybackSession mediaPlaybackSession = _playback.Session?.MediaPlayer?.PlaybackSession;
                    if ((object)mediaPlaybackSession != null && mediaPlaybackSession.NaturalDuration.TotalSeconds > 0.0)
                    {
                        totalSeconds = mediaPlaybackSession.NaturalDuration.TotalSeconds;
                    }
                }
                if (MiniPositionSlider != null)
                {
                    if (totalSeconds > 0.0 && Math.Abs(MiniPositionSlider.Maximum - totalSeconds) > 0.5)
                    {
                        MiniPositionSlider.Maximum = totalSeconds;
                    }
                    _isProgrammaticMiniSliderChange = true;
                    MiniPositionSlider.Value = Math.Clamp(_playback.PositionSeconds, 0.0, MiniPositionSlider.Maximum);
                    _isProgrammaticMiniSliderChange = false;
                }
                if (MiniPositionText != null)
                {
                    MiniPositionText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(_playback.PositionSeconds));
                }
                if (MiniDurationText != null && totalSeconds > 0.0)
                {
                    MiniDurationText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(totalSeconds));
                }
            }
            DateTime utcNow = DateTime.UtcNow;
            if (utcNow - _lastPositionSaveTime >= PositionSaveInterval)
            {
                try
                {
                    if (AppServices.Settings.Current.ResumePlaybackPosition && AppServices.Settings.Current.RememberPlaybackPositionPerTrack && !string.IsNullOrEmpty(currentTrack.Id))
                    {
                        ApplicationData.Current.LocalSettings.Values["TrackPos_" + currentTrack.Id] = _playback.PositionSeconds;
                        _lastPositionSaveTime = utcNow;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            if (currentTrack.IsVideo && (IsFullscreenVideoActive || TransportControls?.IsFullscreenPresentation == true))
            {
                _ = ThemeHelper.UpdateLiveSceneSpecularColorAsync();
            }
        }
        catch (Exception)
        {
        }
    }

    public async Task TriggerVideoFrameCapture()
    {
        try
        {
            if (_isVideoFrameCaptureInProgress || DateTime.UtcNow - _lastVideoFrameCaptureTime < VideoFrameCaptureInterval || !(ContentFrame.Content is VideoPage videoPage))
            {
                return;
            }
            bool hasResolvedPoster = !string.IsNullOrWhiteSpace(_playback?.CurrentTrack?.PosterUrl) ||
                                     !string.IsNullOrWhiteSpace(_playback?.CurrentTrack?.BackdropUrl);
            if (hasResolvedPoster && TransportControls?.HasActiveArtImage == true)
            {
                return;
            }
            _isVideoFrameCaptureInProgress = true;
            try
            {
                ImageSource imageSource = await videoPage.CaptureCurrentFrameAsync();
                if (imageSource != null)
                {
                    TransportControls?.SetArtImageSource(imageSource);
                    _lastVideoFrameCaptureTime = DateTime.UtcNow;
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _isVideoFrameCaptureInProgress = false;
            }
        }
        catch (Exception)
        {
        }
    }

    public void StopActiveVideoPlayback()
    {
        try
        {
            MediaItem mediaItem = _playback?.CurrentTrack;
            if ((object)mediaItem == null || !mediaItem.IsVideo)
            {
                PlaybackViewModel playback = _playback;
                if (playback == null || !playback.IsVideoPlayerActive)
                {
                    return;
                }
            }
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                SetFullScreenMode(isFullScreen: false);
            }
            else
            {
                AppWindow appWindow2 = AppWindow;
                if ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                {
                    TogglePipMode();
                }
            }
            _playback?.Stop();
            if (FloatingVideoContainer != null)
            {
                FloatingVideoContainer.Visibility = Visibility.Collapsed;
                FloatingVideoContainer.Clip = null;
            }
            if (FullscreenVideoContainer != null)
            {
                FullscreenVideoContainer.Visibility = Visibility.Collapsed;
            }
            TransportControls?.SetMiniVideoPlayer(null);
        }
        catch (Exception)
        {
        }
    }

    private void DockVideoPlayerDesktop()
    {
        MediaItem currentTrack = _playback.CurrentTrack;
        bool flag = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
        Models.IVideoStagePage? stage = ActiveVideoStagePage;
        Panel? host = stage?.GetVideoHostPanel();
        if (!(GlobalVideoPlayer != null))
        {
            return;
        }
        GlobalVideoPlayer.IsHitTestVisible = false;
        GlobalVideoPlayer.Visibility = Visibility.Visible;
        if (flag && stage != null && host != null)
        {
            _activeVideoStagePage = stage;
            if (stage is VideoPage videoPage2)
            {
                VisualDiagnosticsHelper.ValidateVideoHostIntegrity(videoPage2, host, FloatingVideoContainer, RootNavigationView);
            }
            else
            {
                VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(host, host.Name);
            }
            DockGlobalVideoPlayerToPageHost(host);
            SyncFloatingVideoPlayer(force: true);
        }
        else if (FloatingVideoContainer != null && GlobalVideoPlayer.Parent != FloatingVideoContainer)
        {
            ReparentGlobalVideoPlayer(FloatingVideoContainer);
        }
        if (_playback?.Session?.MediaPlayer != null && GlobalVideoPlayer.MediaPlayer != _playback.Session.MediaPlayer)
        {
            try
            {
                GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void UpdateLayoutForVideoMode()
    {
        try
        {
            AppWindow appWindow = AppWindow;
            if (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode || TransportControls.IsInPipMode || _expectedPresenterKind == AppWindowPresenterKind.CompactOverlay)
            {
                return;
            }
            AppWindow appWindow2 = AppWindow;
            bool flag = (((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen) && _expectedPresenterKind != AppWindowPresenterKind.Overlapped;
            MediaItem currentTrack = _playback.CurrentTrack;
            bool flag2 = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
            if (_isFullscreenTransitioning)
            {
                return;
            }
            bool flag3 = (RootGrid != null && RootGrid.RowDefinitions.Count > 1 && RootGrid.RowDefinitions[1].Height.GridUnitType == GridUnitType.Pixel && RootGrid.RowDefinitions[1].Height.Value == 0.0) || (TransportControls != null && Grid.GetRow(TransportControls) == 0 && Grid.GetRowSpan(TransportControls) > 1) || (RootNavigationView != null && RootNavigationView.Visibility == Visibility.Collapsed) || (AppTitleBar != null && AppTitleBar.Visibility == Visibility.Collapsed);
            if (!flag2 && !_lastLayoutWasVideoActive && !flag && !flag3)
            {
                return;
            }
            _lastLayoutWasVideoActive = flag2;
            if (flag2)
            {
                if (flag)
                {
                    AppServices.HdrPipeline.SetFullscreenState(isFullscreen: true);
                    TransportControls?.SetMiniVideoPlayer(null);
                    if (GlobalVideoPlayer != null && GlobalVideoPlayer.MediaPlayer == null && _playback?.Session?.MediaPlayer != null)
                    {
                        try
                        {
                            GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                    if (FloatingVideoContainer != null)
                    {
                        FloatingVideoContainer.Visibility = ((ActiveVideoStagePage != null) ? Visibility.Collapsed : Visibility.Visible);
                    }
                    SystemBackdrop = null;
                    ApplyFullscreenWindowChromeState(isFullscreen: true);
                    if (RootGrid != null)
                    {
                        RootGrid.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0)));
                    }
                    EnsureFullscreenVideoContainerLoaded();
                    EnsureFullscreenMetadataOverlayLoaded();
                    if (FullscreenVideoContainer != null)
                    {
                        Canvas.SetZIndex(FullscreenVideoContainer, 50);
                        FullscreenVideoContainer.RequestedTheme = ElementTheme.Dark;
                        FullscreenVideoContainer.Visibility = Visibility.Visible;
                        FullscreenVideoContainer.Background = _cachedTransparentBrush ?? (_cachedTransparentBrush = new SolidColorBrush(Colors.Transparent));
                    }
                    SaveAndClearRowDefinitions();
                    if (FloatingVideoContainer != null)
                    {
                        Grid.SetRow(FloatingVideoContainer, 0);
                        Grid.SetRowSpan(FloatingVideoContainer, 2);
                        FloatingVideoContainer.Margin = new Thickness(0.0);
                        FloatingVideoContainer.Width = double.NaN;
                        FloatingVideoContainer.Height = double.NaN;
                        FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                        FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                        FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                        FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
                        FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
                    }
                    UpdateFullscreenPlayerLayout();
                    MoveTransportControlsToFullscreenOverlay();
                    if (RootNavigationView != null)
                    {
                        RootNavigationView.Visibility = Visibility.Collapsed;
                    }
                    if (AppTitleBar != null)
                    {
                        AppTitleBar.Visibility = Visibility.Collapsed;
                    }
                    if (VideoBackButton != null)
                    {
                        VideoBackButton.Visibility = Visibility.Collapsed;
                    }
                    ShowVideoControls();
                    _videoControlsTimer.Stop();
                    _videoControlsTimer.Start();
                    TryRunHdrPipelineOnFullscreenPlayer();
                    ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreenVideo: true);
                    ApplyFullscreenSpecularOverlays(isFullscreenVideo: true);
                    TransportControls?.RefreshTheme();
                    TvEpisodeQueueOverlay?.UpdateTheming();
                    _ = ApplyLumenRefractionPreferenceAsync(Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo);
                    return;
                }
                AppServices.HdrPipeline.SetFullscreenState(isFullscreen: false);
                _videoControlsTimer.Stop();
                if (FullscreenVideoContainer != null)
                {
                    FullscreenVideoContainer.Visibility = Visibility.Collapsed;
                }
                if (FullscreenControlsOverlay != null)
                {
                    FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                    FullscreenControlsOverlay.Opacity = 0.0;
                }
                if (flag3)
                {
                    ApplyFullscreenWindowChromeState(isFullscreen: false);
                    RestoreRowDefinitions();
                    MoveTransportControlsToNormalLayout();
                    if (FloatingVideoContainer != null)
                    {
                        if (ActiveVideoStagePage != null)
                        {
                            Grid.SetRow(FloatingVideoContainer, 0);
                            Grid.SetRowSpan(FloatingVideoContainer, 1);
                            FloatingVideoContainer.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            // For non-video library pages, immediately sync dock coordinates to the transport bar
                            // rather than resetting to unanchored Top/Left (0,0)
                            SyncFloatingVideoPlayer(force: true);
                        }
                    }
                    int num;
                    if (_expectedPresenterKind != AppWindowPresenterKind.CompactOverlay)
                    {
                        num = (_wasInPipMode ? 1 : 0);
                        if (num == 0 && RootNavigationView != null)
                        {
                            RootNavigationView.Visibility = Visibility.Visible;
                            RootNavigationView.Opacity = 1.0;
                            Visual elementVisual = ElementCompositionPreview.GetElementVisual(RootNavigationView);
                            elementVisual.Opacity = 1f;
                            elementVisual.StopAnimation("Opacity");
                            RootNavigationView.ClearValue(Control.BackgroundProperty);
                            UpdateNavigationViewLayoutDeferred();
                            UpdateTransportBarVisibility();
                        }
                    }
                    else
                    {
                        num = 1;
                    }
                    if (ContentFrame != null)
                    {
                        ContentFrame.ClearValue(Control.BackgroundProperty);
                    }
                    if (VideoBackButton != null)
                    {
                        VideoBackButton.Visibility = Visibility.Collapsed;
                    }
                    if (num == 0 && AppTitleBar != null)
                    {
                        AppTitleBar.Visibility = Visibility.Visible;
                        AppTitleBar.Opacity = 1.0;
                        Visual elementVisual2 = ElementCompositionPreview.GetElementVisual(AppTitleBar);
                        elementVisual2.Opacity = 1f;
                        elementVisual2.StopAnimation("Opacity");
                        AppTitleBar.Background = null;
                    }
                    UpdateRootGridBackground();
                    ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreenVideo: false);
                    ApplyFullscreenSpecularOverlays(isFullscreenVideo: false);
                    TransportControls?.RefreshTheme();
                    TvEpisodeQueueOverlay?.UpdateTheming();
                    _ = ApplyLumenRefractionPreferenceAsync(Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo);
                }
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    SyncFloatingVideoPlayer(force: true);
                });
                return;
            }
            if (flag)
            {
                if (!_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
                {
                    _videoControlsTimer.Stop();
                    if (FullscreenVideoContainer != null)
                    {
                        FullscreenVideoContainer.Visibility = Visibility.Collapsed;
                    }
                    if (FullscreenControlsOverlay != null)
                    {
                        FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                        FullscreenControlsOverlay.Opacity = 0.0;
                    }
                    if (FloatingVideoContainer != null)
                    {
                        FloatingVideoContainer.Visibility = Visibility.Collapsed;
                        FloatingVideoContainer.Clip = null;
                        Grid.SetRow(FloatingVideoContainer, 0);
                        Grid.SetRowSpan(FloatingVideoContainer, 1);
                        FloatingVideoContainer.Width = double.NaN;
                        FloatingVideoContainer.Height = double.NaN;
                        FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                        FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                        FloatingVideoContainer.Margin = new Thickness(0.0);
                        FloatingVideoContainer.IsHitTestVisible = false;
                        Canvas.SetZIndex(FloatingVideoContainer, 10);
                    }
                    TransportControls?.SetMiniVideoPlayer(null);
                    SetFullScreenMode(isFullScreen: false);
                }
                return;
            }
            TransportControls?.SetMiniVideoPlayer(null);
            if (FloatingVideoContainer != null)
            {
                FloatingVideoContainer.Visibility = Visibility.Collapsed;
                FloatingVideoContainer.Clip = null;
                Grid.SetRow(FloatingVideoContainer, 0);
                Grid.SetRowSpan(FloatingVideoContainer, 1);
                FloatingVideoContainer.Width = double.NaN;
                FloatingVideoContainer.Height = double.NaN;
                FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                FloatingVideoContainer.Margin = new Thickness(0.0);
                FloatingVideoContainer.IsHitTestVisible = false;
                Canvas.SetZIndex(FloatingVideoContainer, 10);
            }
            if (FullscreenVideoContainer != null)
            {
                FullscreenVideoContainer.Visibility = Visibility.Collapsed;
            }
            if (FullscreenControlsOverlay != null)
            {
                FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                FullscreenControlsOverlay.Opacity = 0.0;
            }
            if (_isStreamingFullScreen)
            {
                return;
            }
            if (flag3)
            {
                RestoreRowDefinitions();
                MoveTransportControlsToNormalLayout();
                int num2;
                if (_expectedPresenterKind != AppWindowPresenterKind.CompactOverlay)
                {
                    num2 = (_wasInPipMode ? 1 : 0);
                    if (num2 == 0 && RootNavigationView != null)
                    {
                        RootNavigationView.Visibility = Visibility.Visible;
                        RootNavigationView.Opacity = 1.0;
                        Visual elementVisual3 = ElementCompositionPreview.GetElementVisual(RootNavigationView);
                        elementVisual3.Opacity = 1f;
                        elementVisual3.StopAnimation("Opacity");
                        RootNavigationView.ClearValue(Control.BackgroundProperty);
                        UpdateNavigationViewLayoutDeferred();
                        UpdateTransportBarVisibility();
                    }
                }
                else
                {
                    num2 = 1;
                }
                if (ContentFrame != null)
                {
                    ContentFrame.ClearValue(Control.BackgroundProperty);
                }
                if (VideoBackButton != null)
                {
                    VideoBackButton.Visibility = Visibility.Collapsed;
                }
                if (num2 == 0 && AppTitleBar != null)
                {
                    AppTitleBar.Visibility = Visibility.Visible;
                    AppTitleBar.Opacity = 1.0;
                    Visual elementVisual4 = ElementCompositionPreview.GetElementVisual(AppTitleBar);
                    elementVisual4.Opacity = 1f;
                    elementVisual4.StopAnimation("Opacity");
                    AppTitleBar.Background = null;
                }
                if (FullscreenControlsOverlay != null)
                {
                    FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                    FullscreenControlsOverlay.Opacity = 0.0;
                }
                ApplyConfiguredTheme();
                UpdateRootGridBackground();
            }
            else
            {
                UpdateTransportBarVisibility();
            }
        }
        catch (Exception)
        {
        }
    }

    private void MoveTransportControlsToFullscreenOverlay()
    {
        if (!(TransportControls == null) && !(RootGrid == null))
        {
            Grid.SetRow(TransportControls, 0);
            Grid.SetRowSpan(TransportControls, 2);
            TransportControls.HorizontalAlignment = HorizontalAlignment.Stretch;
            TransportControls.VerticalAlignment = VerticalAlignment.Bottom;
            TransportControls.Visibility = Visibility.Visible;
            _targetOpacities[TransportControls] = 1.0;
            TransportControls.Opacity = 1.0;
            TransportControls.IsHitTestVisible = true;
            TransportControls.SetBorderThickness(new Thickness(0.0));
            TransportControls.SetFullscreenPresentation(isFullscreen: true);
            TransportControls.ClearValue(Control.BackgroundProperty);
            Canvas.SetZIndex(TransportControls, 70);
            if (ContentFrameHost != null) ContentFrameHost.Margin = new Thickness(0);
            if (SettingsNavItem != null) SettingsNavItem.Margin = new Thickness(0);
            Visual fsTransportVisual = ElementCompositionPreview.GetElementVisual(TransportControls);
            fsTransportVisual.StopAnimation("Opacity");
            fsTransportVisual.Opacity = 1f;
            if (TvEpisodeQueueOverlay != null)
            {
                Grid.SetRow(TvEpisodeQueueOverlay, 0);
                Grid.SetRowSpan(TvEpisodeQueueOverlay, 2);
                TvEpisodeQueueOverlay.HorizontalAlignment = HorizontalAlignment.Stretch;
                TvEpisodeQueueOverlay.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
    }

    public void OpenEqualiserDialog() => TransportControls?.TriggerEqualiser();

    private void UpdateFullscreenPlayerLayout()
    {
        if (GlobalVideoPlayer == null || FullscreenVideoContainer == null)
        {
            return;
        }
        AspectRatioOption selectedAspectRatio = _playback.SelectedAspectRatio;
        Stretch videoStretch = _playback.VideoStretch;
        var placement = VideoAspectLayoutHelper.ComputeStagePlacement(
            FullscreenVideoContainer.ActualWidth,
            FullscreenVideoContainer.ActualHeight,
            selectedAspectRatio,
            videoStretch);
        GlobalVideoPlayer.Width = placement.Width;
        GlobalVideoPlayer.Height = placement.Height;
        GlobalVideoPlayer.HorizontalAlignment = double.IsNaN(placement.Width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        GlobalVideoPlayer.VerticalAlignment = double.IsNaN(placement.Height) ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        GlobalVideoPlayer.Stretch = placement.Stretch;
    }

    private void MoveTransportControlsToNormalLayout()
    {
        if (!(TransportControls == null) && !(RootGrid == null))
        {
            Grid.SetRow(TransportControls, 1);
            Grid.SetRowSpan(TransportControls, 1);
            TransportControls.HorizontalAlignment = HorizontalAlignment.Stretch;
            TransportControls.VerticalAlignment = VerticalAlignment.Stretch;
            _targetOpacities[TransportControls] = 1.0;
            TransportControls.Opacity = 1.0;
            TransportControls.IsHitTestVisible = true;
            Visual normalTransportVisual = ElementCompositionPreview.GetElementVisual(TransportControls);
            normalTransportVisual.StopAnimation("Opacity");
            normalTransportVisual.Opacity = 1f;
            UpdateTransportBarVisibility();
            TransportControls.SetBorderThickness(new Thickness(0.0, 1.0, 0.0, 0.0));
            TransportControls.ClearValue(Control.BackgroundProperty);
            Canvas.SetZIndex(TransportControls, 590);
            UpdateTransportBarHeightSpacing();
            TransportControls.RefreshResponsiveLayout();
            if (TvEpisodeQueueOverlay != null)
            {
                Grid.SetRow(TvEpisodeQueueOverlay, 0);
                Grid.SetRowSpan(TvEpisodeQueueOverlay, 2);
                TvEpisodeQueueOverlay.HorizontalAlignment = HorizontalAlignment.Stretch;
                TvEpisodeQueueOverlay.VerticalAlignment = VerticalAlignment.Stretch;
            }
        }
    }

    private void TryRunHdrPipelineOnFullscreenPlayer()
    {
        try
        {
            MediaPlayer mediaPlayer = _playback.Session.MediaPlayer;
            MediaPlaybackItem item = null;
            if (mediaPlayer.Source is MediaPlaybackItem mediaPlaybackItem)
            {
                item = mediaPlaybackItem;
            }
            else if (mediaPlayer.Source is MediaPlaybackList mediaPlaybackList)
            {
                item = mediaPlaybackList.CurrentItem;
            }
            AppServices.HdrPipeline.ConfigurePipeline(mediaPlayer, item);
        }
        catch (Exception)
        {
        }
    }

    private async Task ExitVideoPlayback()
    {
        try
        {
            TvEpisodeQueueOverlay?.Hide();
            if (!_isNavigating)
            {
                AppWindow appWindow = AppWindow;
                bool isFullscreen = _isStreamingFullScreen ||
                                    ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) ||
                                    _expectedPresenterKind == AppWindowPresenterKind.FullScreen ||
                                    _isFullscreenTransitioning ||
                                    CurrentPresentationMode == PresentationMode.Fullscreen ||
                                    IsFullscreenVideoActive ||
                                    (FullscreenVideoContainer != null && FullscreenVideoContainer.Visibility == Visibility.Visible);
                if (isFullscreen)
                {
                    await SetFullScreenModeAsync(isFullScreen: false);
                }
                AppServices.Playback.Stop();
                AppServices.PlaybackViewModel.IsVideoPlayerActive = false;
                if (ContentFrame?.Content is VideoPage videoPage && !videoPage.IsNavigatedFrom)
                {
                    videoPage.SetFullscreenPresentation(isFullscreen: false);
                    videoPage.SyncMediaPlayer(forceRefresh: true);
                }
                else if (ContentFrame?.CanGoBack ?? false)
                {
                    ContentFrame.GoBack();
                }
                else
                {
                    NavigateTo(typeof(HomePage));
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnVideoControlsTimerTick(object? sender, object e)
    {
        HideVideoControls();
    }

    private void RevealFullscreenControlsAfterMorph()
    {
        if (FullscreenControlsOverlay != null)
        {
            _targetOpacities[FullscreenControlsOverlay] = 1.0;
            FullscreenControlsOverlay.IsHitTestVisible = true;
        }
        if (TransportControls != null)
        {
            _targetOpacities[TransportControls] = 1.0;
            TransportControls.IsHitTestVisible = true;
        }
        _videoControlsTimer.Stop();
        _videoControlsTimer.Start();
        SetCursorVisibility(visible: true);
        RefreshFullscreenOverlayGlassActivity();
    }

    private void ShowVideoControls()
    {
        AppWindow appWindow = AppWindow;
        if ((((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen) && !_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
        {
            if (FullscreenControlsOverlay != null)
            {
                FadeElement(FullscreenControlsOverlay, 1.0);
            }
            if (TransportControls != null)
            {
                FadeElement(TransportControls, 1.0);
            }
            SetCursorVisibility(visible: true);
            RefreshFullscreenOverlayGlassActivity();
        }
    }

    private void HideVideoControls()
    {
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen && !_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
        {
            if (IsFullscreenOverlayFlyoutOpen)
            {
                // Never auto-hide controls or mouse cursor while user is interacting with open flyouts
                return;
            }
            if (FullscreenControlsOverlay != null)
            {
                FadeElement(FullscreenControlsOverlay, 0.0);
            }
            if (TransportControls != null)
            {
                FadeElement(TransportControls, 0.0);
            }
            _videoControlsTimer.Stop();
            SetCursorVisibility(visible: false);
            HideMetadataOverlayGlobal();
            RefreshFullscreenOverlayGlassActivity();
        }
    }

    private void FadeElement(UIElement? element, double targetOpacity, double durationMs = 200.0, bool collapseOnHide = true)
    {
        if (element == null)
        {
            return;
        }
        try
        {
            _targetOpacities[element] = targetOpacity;
            Visual visual = ElementCompositionPreview.GetElementVisual(element);
            if (visual == null)
            {
                return;
            }
            Compositor compositor = visual.Compositor;
            if (compositor == null)
            {
                return;
            }
            if (!ThemeHelper.IsAnimationEnabled || durationMs <= 0.0)
            {
                visual.StopAnimation("Opacity");
                if (targetOpacity > 0.01)
                {
                    element.Visibility = Visibility.Visible;
                    element.Opacity = targetOpacity;
                    visual.Opacity = (float)targetOpacity;
                    element.IsHitTestVisible = true;
                    RefreshFullscreenOverlayGlassActivity();
                    return;
                }
                if (collapseOnHide)
                {
                    element.Visibility = Visibility.Collapsed;
                }
                element.Opacity = 0.0;
                visual.Opacity = 0f;
                element.IsHitTestVisible = false;
                RefreshFullscreenOverlayGlassActivity();
                return;
            }
            if (targetOpacity > 0.01)
            {
                if (element.Visibility == Visibility.Collapsed)
                {
                    visual.Opacity = 0f;
                }
                element.Opacity = 1.0;
                element.Visibility = Visibility.Visible;
                element.IsHitTestVisible = true;
            }
            else
            {
                element.IsHitTestVisible = false;
            }
            ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
            scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(durationMs);
            CubicBezierEasingFunction easingFunction = ((targetOpacity > 0.01) ? compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)) : compositor.CreateCubicBezierEasingFunction(new Vector2(1f, 0f), new Vector2(1f, 1f)));
            scalarKeyFrameAnimation.InsertKeyFrame(0f, visual.Opacity);
            scalarKeyFrameAnimation.InsertKeyFrame(1f, (float)targetOpacity, easingFunction);
            CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Opacity", scalarKeyFrameAnimation);
            batch.Completed += (object s, CompositionBatchCompletedEventArgs e) =>
            {
                try
                {
                    element.DispatcherQueue?.TryEnqueue(() =>
                    {
                        try
                        {
                            if (_targetOpacities.TryGetValue(element, out var value))
                            {
                                if (value <= 0.01)
                                {
                                    if (collapseOnHide)
                                    {
                                        element.Visibility = Visibility.Collapsed;
                                    }
                                    element.Opacity = 0.0;
                                    visual.Opacity = 0f;
                                }
                                else
                                {
                                    element.Opacity = value;
                                    element.Visibility = Visibility.Visible;
                                    visual.Opacity = (float)value;
                                }
                            }
                            RefreshFullscreenOverlayGlassActivity();
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    });
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                finally
                {
                    try
                    {
                        batch.Dispose();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            };
            batch.End();
        }
        catch (Exception)
        {
        }
    }

    private void AnimateFullscreenControlsOverlay(UIElement? overlay, bool show, int durationMs = 160, bool collapseOnHide = false)
    {
        if (overlay == null)
        {
            return;
        }
        double targetOpacity = show ? 1.0 : 0.0;
        _targetOpacities[overlay] = targetOpacity;
        Visual visual = ElementCompositionPreview.GetElementVisual(overlay);
        if (visual == null)
        {
            return;
        }
        Compositor compositor = visual.Compositor;
        if (compositor == null)
        {
            return;
        }
        visual.StopAnimation("Offset");
        visual.StopAnimation("Opacity");
        if (!ThemeHelper.IsAnimationEnabled || durationMs <= 0)
        {
            if (show)
            {
                overlay.Visibility = Visibility.Visible;
                overlay.Opacity = 1.0;
                overlay.IsHitTestVisible = true;
                visual.Opacity = 1f;
                visual.Offset = Vector3.Zero;
            }
            else
            {
                if (collapseOnHide)
                {
                    overlay.Visibility = Visibility.Collapsed;
                }
                overlay.Opacity = 0.0;
                overlay.IsHitTestVisible = false;
                visual.Opacity = 0f;
                visual.Offset = new Vector3(0f, -18f, 0f);
            }
            RefreshFullscreenOverlayGlassActivity();
            return;
        }
        if (show)
        {
            if (overlay.Visibility != Visibility.Visible || visual.Opacity < 0.05f)
            {
                visual.Opacity = 0f;
                visual.Offset = new Vector3(0f, -18f, 0f);
            }
            overlay.Opacity = 1.0;
            overlay.Visibility = Visibility.Visible;
            overlay.IsHitTestVisible = true;
        }
        else
        {
            overlay.IsHitTestVisible = false;
        }
        CubicBezierEasingFunction easingFunction = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
        ScalarKeyFrameAnimation opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, visual.Opacity);
        opacityAnim.InsertKeyFrame(1f, (float)targetOpacity, easingFunction);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

        Vector3KeyFrameAnimation offsetAnim = compositor.CreateVector3KeyFrameAnimation();
        offsetAnim.InsertKeyFrame(0f, visual.Offset);
        offsetAnim.InsertKeyFrame(1f, show ? Vector3.Zero : new Vector3(0f, -18f, 0f), easingFunction);
        offsetAnim.Duration = TimeSpan.FromMilliseconds(durationMs);

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Offset", offsetAnim);
        batch.Completed += (object _, CompositionBatchCompletedEventArgs _) =>
        {
            try
            {
                overlay.DispatcherQueue?.TryEnqueue(() =>
                {
                    try
                    {
                        if (_targetOpacities.TryGetValue(overlay, out double finalTarget))
                        {
                            if (finalTarget <= 0.01)
                            {
                                if (collapseOnHide)
                                {
                                    overlay.Visibility = Visibility.Collapsed;
                                }
                                overlay.Opacity = 0.0;
                                visual.Opacity = 0f;
                            }
                            else
                            {
                                overlay.Opacity = finalTarget;
                                overlay.Visibility = Visibility.Visible;
                                visual.Opacity = (float)finalTarget;
                                visual.Offset = Vector3.Zero;
                            }
                        }
                        RefreshFullscreenOverlayGlassActivity();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                });
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            finally
            {
                try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        };
        batch.End();
    }

    public void ApplyTransportBarVisibility(bool show)
    {
        UpdateTransportBarVisibility(show);
    }

    public void UpdateTransportBarVisibility(bool? isExplicitVisible = null)
    {
        if (TransportControls == null)
        {
            return;
        }
        bool wasVisible = TransportControls.Visibility == Visibility.Visible;
        if (MiniPlayerGrid != null && MiniPlayerGrid.Visibility == Visibility.Visible)
        {
            TransportControls.Visibility = Visibility.Collapsed;
            UpdateTransportBarHeightSpacing();
            return;
        }
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
        {
            if (_isStreamingFullScreen || IsStreamingSection)
            {
                TransportControls.Visibility = Visibility.Collapsed;
            }
        }
        else if (AppServices.Settings.Current.AutoHideTransportBarInStreaming && IsStreamingSection)
        {
            TransportControls.Visibility = Visibility.Collapsed;
        }
        else
        {
            bool flag = (isExplicitVisible.HasValue ? isExplicitVisible.Value : (AppServices.Settings.Current.AlwaysShowTransportBar || _playback.CurrentTrack != null));
            TransportControls.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
            if (flag && !_isFullscreenTransitioning)
            {
                _targetOpacities[TransportControls] = 1.0;
                TransportControls.Opacity = 1.0;
                TransportControls.IsHitTestVisible = true;
                Visual transportVisual = ElementCompositionPreview.GetElementVisual(TransportControls);
                if (transportVisual != null)
                {
                    transportVisual.StopAnimation("Opacity");
                    transportVisual.Opacity = 1f;
                }
            }
        }
        UpdateTransportBarHeightSpacing();
        if (!wasVisible &&
            TransportControls.Visibility == Visibility.Visible &&
            _playback?.CurrentTrack?.IsVideo == true &&
            _playback.IsVideoPlayerActive &&
            ActiveVideoStagePage == null)
        {
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                SyncFloatingVideoPlayer(force: true);
            });
        }
    }

    private void OnPlaybackInitiated(object? sender, EventArgs e)
    {
        VideoHoverPreviewControl?.ClosePreview();
    }
}
