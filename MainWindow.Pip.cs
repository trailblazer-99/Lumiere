using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;
using Windows.Media.Playback;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private SizeInt32? _prePipWindowSize;

    private PointInt32? _prePipWindowPosition;

    private bool _wasMaximizedBeforePip;

    private bool _isPipTransitioning;

    private int _pipTransitionCounter;

    private bool _wasInPipMode;

    private bool _wasFullscreenBeforePip;

    private void SavePrePipWindowBounds()
    {
        try
        {
            if (AppWindow == null)
            {
                return;
            }
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                return;
            }
            AppWindow appWindow2 = AppWindow;
            if ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                return;
            }
            if (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter)
            {
                _wasMaximizedBeforePip = overlappedPresenter.State == OverlappedPresenterState.Maximized || (_subclassHwnd != IntPtr.Zero && IsZoomed(_subclassHwnd));
            }
            else
            {
                _wasMaximizedBeforePip = AppServices.Settings.Current.WindowIsMaximized;
            }
            AppWindow appWindow3 = AppWindow;
            if (!_wasMaximizedBeforePip && appWindow3 != null && appWindow3.Size.Width >= 600 && appWindow3.Size.Height >= 450)
            {
                _prePipWindowSize = appWindow3.Size;
                _prePipWindowPosition = appWindow3.Position;
            }
            else if (!_wasMaximizedBeforePip && !_prePipWindowSize.HasValue)
            {
                int num = (int)AppServices.Settings.Current.WindowWidth;
                int num2 = (int)AppServices.Settings.Current.WindowHeight;
                if (num < 600 || num2 < 400)
                {
                    num = 1200;
                    num2 = 800;
                }
                _prePipWindowSize = new SizeInt32(num, num2);
                _prePipWindowPosition = new PointInt32(AppServices.Settings.Current.WindowPositionX, AppServices.Settings.Current.WindowPositionY);
            }
        }
        catch (Exception)
        {
        }
    }

    private void RestorePrePipWindowBounds()
    {
        try
        {
            if (AppWindow == null)
            {
                return;
            }
            _isRestoringBounds = true;
            _saveBoundsTimer?.Stop();
            if (_wasMaximizedBeforePip)
            {
                if (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter)
                {
                    overlappedPresenter.Maximize();
                }
                else if (_subclassHwnd != IntPtr.Zero)
                {
                    ShowWindow(_subclassHwnd, 3);
                }
                _wasMaximizedBeforePip = false;
                _prePipWindowSize = null;
                _prePipWindowPosition = null;
                return;
            }
            int num = _prePipWindowSize?.Width ?? ((int)AppServices.Settings.Current.WindowWidth);
            int num2 = _prePipWindowSize?.Height ?? ((int)AppServices.Settings.Current.WindowHeight);
            if (num < 600 || num2 < 400)
            {
                num = 1200;
                num2 = 800;
            }
            PointInt32 pointInt = _prePipWindowPosition ?? new PointInt32(AppServices.Settings.Current.WindowPositionX, AppServices.Settings.Current.WindowPositionY);
            if (pointInt.X > -2000 && pointInt.Y > -2000 && pointInt.X < 20000 && pointInt.Y < 20000)
            {
                AppWindow.MoveAndResize(new RectInt32(pointInt.X, pointInt.Y, num, num2));
            }
            else
            {
                AppWindow.Resize(new SizeInt32(num, num2));
            }
            if (AppWindow.Size.Width >= 500 && AppWindow.Size.Height >= 350)
            {
                _wasMaximizedBeforePip = false;
                _prePipWindowSize = null;
                _prePipWindowPosition = null;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            _isRestoringBounds = false;
        }
    }

    private void SetTransitionHitTestShield(bool shieldActive)
    {
        try
        {
            if (RootGrid != null)
            {
                RootGrid.IsHitTestVisible = !shieldActive;
            }
            if (GlobalVideoPlayer != null)
            {
                GlobalVideoPlayer.IsHitTestVisible = !shieldActive;
            }
            if (FloatingVideoContainer != null)
            {
                Grid floatingVideoContainer = FloatingVideoContainer;
                int isHitTestVisible;
                if (!shieldActive)
                {
                    AppWindow appWindow = AppWindow;
                    isHitTestVisible = (((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay) ? 1 : 0);
                }
                else
                {
                    isHitTestVisible = 0;
                }
                floatingVideoContainer.IsHitTestVisible = (byte)isHitTestVisible != 0;
            }
            if (shieldActive)
            {
                if (RootNavigationView != null)
                {
                    RootNavigationView.IsHitTestVisible = false;
                }
                if (AppTitleBar != null)
                {
                    AppTitleBar.IsHitTestVisible = false;
                }
                if (MiniPlayerGrid != null)
                {
                    MiniPlayerGrid.IsHitTestVisible = false;
                }
                return;
            }
            AppWindow appWindow2 = AppWindow;
            bool flag = ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode;
            AppWindow appWindow3 = AppWindow;
            bool flag2 = (object)appWindow3 != null && appWindow3.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            bool flag3 = _isStreamingFullScreen || ContentFrame?.Content is IStreamingWebViewPage;
            if (RootNavigationView != null)
            {
                RootNavigationView.IsHitTestVisible = !flag && (!flag2 | flag3);
            }
            if (AppTitleBar != null)
            {
                AppTitleBar.IsHitTestVisible = !flag && !flag2;
            }
            if (MiniPlayerGrid != null)
            {
                MiniPlayerGrid.IsHitTestVisible = flag;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void TogglePipMode()
    {
        DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
        {
            if (_isPipTransitioning || _isFullscreenTransitioning)
            {
                return;
            }
            _isPipTransitioning = true;
            AppWindow appWindow = AppWindow;
            bool flag = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode;
            bool skipCompletionInFinally = false;
            if (!flag)
            {
                BeginPresentationTransition(PresentationMode.TransitioningToPip);
            }
            SetTransitionHitTestShield(shieldActive: true);
            try
            {
                if (flag)
                {
                    ThemeHelper.StopFullscreenPopupWatcher();
                    ThemeHelper.InvalidateSubMenuGeometryCache();
                    bool restoreFullscreen = _wasFullscreenBeforePip;
                    _wasFullscreenBeforePip = false;
                    if (restoreFullscreen)
                    {
                        _presentationStateMachine.Reset(PresentationMode.Pip);
                        skipCompletionInFinally = true;
                        await EnterFullscreenAnimatedAsync();
                    }
                    else
                    {
                        BeginPresentationTransition(PresentationMode.TransitioningToWindowed);
                        int transitionSeq = ++_pipTransitionCounter;
                        _expectedPresenterKind = AppWindowPresenterKind.Overlapped;
                        SafeSetPresenter(AppWindowPresenterKind.Overlapped);
                        if (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter)
                        {
                            overlappedPresenter.IsResizable = true;
                            overlappedPresenter.IsMaximizable = true;
                            overlappedPresenter.IsMinimizable = true;
                        }
                        await Task.Delay(50);
                        if (transitionSeq == _pipTransitionCounter)
                        {
                            RestorePrePipWindowBounds();
                            await Task.Delay(40);
                            if (transitionSeq == _pipTransitionCounter)
                            {
                                TransportControls.IsInPipMode = false;
                                _wasInPipMode = false;
                                UpdateLayoutForPip(isPip: false);
                                try
                                {
                                    Activate();
                                    return;
                                }
                                catch
                                {
                                    return;
                                }
                            }
                        }
                    }
                }
                else
                {
                    int transitionSeq = ++_pipTransitionCounter;
                    bool isFromFullscreen = AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
                    _wasFullscreenBeforePip = isFromFullscreen;
                    ThemeHelper.StopFullscreenPopupWatcher();
                    ThemeHelper.InvalidateSubMenuGeometryCache();
                    if (isFromFullscreen)
                    {
                        _videoControlsTimer?.Stop();
                        if (FullscreenVideoContainer != null)
                        {
                            FullscreenVideoContainer.Visibility = Visibility.Collapsed;
                        }
                        if (FullscreenControlsOverlay != null)
                        {
                            FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
                        }
                        if (FullscreenMetadataOverlay != null)
                        {
                            FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
                        }
                        AppServices.HdrPipeline.SetFullscreenState(isFullscreen: false);
                    }
                    else
                    {
                        SavePrePipWindowBounds();
                    }
                    TransportControls.IsInPipMode = true;
                    _wasInPipMode = true;
                    _expectedPresenterKind = AppWindowPresenterKind.CompactOverlay;
                    UpdateLayoutForPip(isPip: true);
                    await Task.Delay(60);
                    if (transitionSeq == _pipTransitionCounter)
                    {
                        if (isFromFullscreen)
                        {
                            PrepareExtendedTitleBarForWindowedExit(isPipTarget: true);
                        }
                        SafeSetPresenter(AppWindowPresenterKind.CompactOverlay);
                        if (isFromFullscreen)
                        {
                            ApplyFullscreenWindowChromeState(isFullscreen: false, forceRefresh: true, isPipTarget: true);
                        }
                        await Task.Delay(30);
                        if (transitionSeq == _pipTransitionCounter)
                        {
                            UpdateMiniPlayer();
                            ApplyPipWindowSize(force: true);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _isPipTransitioning = false;
                int num;
                if (!skipCompletionInFinally)
                {
                    if (!_wasInPipMode)
                    {
                        AppWindow appWindow3 = AppWindow;
                        if ((object)appWindow3 == null || appWindow3.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay)
                        {
                            num = ((_expectedPresenterKind == AppWindowPresenterKind.FullScreen) ? 2 : 0);
                            goto IL_0510;
                        }
                    }
                    num = 5;
                    goto IL_0510;
                }
                goto IL_0524;
            IL_0524:
                SetTransitionHitTestShield(shieldActive: false);
                goto end_IL_04b1;
            IL_0510:
                PresentationMode steadyMode = (PresentationMode)num;
                CompletePresentationTransition(steadyMode);
                goto IL_0524;
            end_IL_04b1:;
            }
        }, "TogglePipMode", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 1338);
    }

    private void UpdateLayoutForPip(bool isPip)
    {
        try
        {
            try
            {
                if (AppWindow != null && AppWindow.TitleBar != null)
                {
                    AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                    AppWindow.TitleBar.PreferredHeightOption = ((!isPip) ? TitleBarHeightOption.Tall : TitleBarHeightOption.Standard);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                VideoHoverPreview?.ClosePreview();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _isSwiping = false;
            try
            {
                RootGrid?.ReleasePointerCaptures();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            if (isPip)
            {
                _wasInPipMode = true;
                ThemeHelper.StopFullscreenPopupWatcher();
                ThemeHelper.InvalidateSubMenuGeometryCache();
                if (RootNavigationView != null)
                {
                    RootNavigationView.Visibility = Visibility.Collapsed;
                    RootNavigationView.IsHitTestVisible = false;
                }
                if (TransportControls != null)
                {
                    TransportControls.Visibility = Visibility.Collapsed;
                    TransportControls.IsHitTestVisible = false;
                }
                if (AppTitleBar != null)
                {
                    AppTitleBar.Visibility = Visibility.Collapsed;
                    AppTitleBar.IsHitTestVisible = false;
                }
                if (FloatingVideoContainer != null)
                {
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
                SaveAndClearRowDefinitions();
                EnsureMiniPlayerOverlayLoaded();
                if (MiniPlayerGrid != null)
                {
                    Canvas.SetZIndex(MiniPlayerGrid, 500);
                    MiniPlayerGrid.Visibility = Visibility.Visible;
                    MiniPlayerGrid.IsHitTestVisible = true;
                }
                UpdateMiniPlayer();
                SyncMiniPlayerCaptionButtons();
                ShowMiniPlayerControls();
                _miniPlayerInteractionTimer?.Start();
                try
                {
                    if (!_prePipWindowSize.HasValue && !_wasMaximizedBeforePip)
                    {
                        SavePrePipWindowBounds();
                    }
                    ApplyPipWindowSize(force: true);
                    return;
                }
                catch
                {
                    return;
                }
            }
            _wasInPipMode = false;
            ThemeHelper.StopFullscreenPopupWatcher();
            ThemeHelper.InvalidateSubMenuGeometryCache();
            _miniPlayerInteractionTimer?.Stop();
            AppWindow appWindow = AppWindow;
            if (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen || _isFullscreenTransitioning)
            {
                return;
            }
            DockVideoPlayerDesktop();
            if (MiniVideoHost != null)
            {
                if (GlobalVideoPlayer != null && GlobalVideoPlayer.Parent == MiniVideoHost)
                {
                    MiniVideoHost.Children.Remove(GlobalVideoPlayer);
                }
                MiniVideoHost.Visibility = Visibility.Collapsed;
            }
            if (MiniPlayerGrid != null)
            {
                MiniPlayerGrid.Visibility = Visibility.Collapsed;
                MiniPlayerGrid.IsHitTestVisible = false;
            }
            RefreshMiniPlayerGlassyChrome();
            if (AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass && !IsVideoPlaybackActive)
            {
                Services.Display.LiquidGlassUiBackdropService.Instance.ScheduleCapture(LiquidGlassCaptureHost, 32);
            }
            if (MiniOverlayControls != null)
            {
                MiniOverlayControls.IsHitTestVisible = false;
            }
            if (MiniControlsDimmer != null)
            {
                MiniControlsDimmer.IsHitTestVisible = false;
            }
            try
            {
                MiniPositionSlider?.ReleasePointerCaptures();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                if (AppWindowTitleBar.IsCustomizationSupported() && AppWindow?.TitleBar != null)
                {
                    AppWindowTitleBar titleBar = AppWindow.TitleBar;
                    titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
                    titleBar.ButtonForegroundColor = null;
                    titleBar.ButtonHoverForegroundColor = null;
                    titleBar.ButtonPressedForegroundColor = null;
                    titleBar.ButtonInactiveForegroundColor = null;
                    titleBar.ButtonHoverBackgroundColor = null;
                    titleBar.ButtonPressedBackgroundColor = null;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            AppWindow appWindow2 = AppWindow;
            if ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                return;
            }
            if (AppWindow != null && AppWindow.Size.Width < 600)
            {
                RestorePrePipWindowBounds();
            }
            RestoreRowDefinitions();
            if (RootNavigationView != null)
            {
                RootNavigationView.Visibility = Visibility.Visible;
                RootNavigationView.IsHitTestVisible = true;
                RootNavigationView.Opacity = 1.0;
                try
                {
                    Visual elementVisual = ElementCompositionPreview.GetElementVisual(RootNavigationView);
                    elementVisual.Opacity = 1f;
                    elementVisual.StopAnimation("Opacity");
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                RootNavigationView.IsPaneVisible = true;
                if (IsStreamingSection)
                {
                    double paneWidth = RootGrid?.ActualWidth > 0 ? RootGrid.ActualWidth : (AppWindow?.Size.Width ?? 1280.0);
                    RootNavigationView.PaneDisplayMode = paneWidth < 540.0
                        ? NavigationViewPaneDisplayMode.LeftMinimal
                        : NavigationViewPaneDisplayMode.LeftCompact;
                    RootNavigationView.IsPaneOpen = paneWidth >= 540.0 && _isStreamingUserExpandedPane;
                }
                else
                {
                    RootNavigationView.IsPaneOpen = _isNavPaneExpanded;
                }
                if (AppSearchBox != null)
                {
                    AppSearchBox.Visibility = ((!RootNavigationView.IsPaneOpen) ? Visibility.Collapsed : Visibility.Visible);
                }
                bool canShowBack = ShouldShowNavigationBackButton();
                bool canGoBack = canShowBack || (ContentFrame?.CanGoBack ?? false);
                RootNavigationView.IsBackEnabled = canGoBack;
                RootNavigationView.IsBackButtonVisible = (canShowBack ? NavigationViewBackButtonVisible.Visible : NavigationViewBackButtonVisible.Collapsed);
                RootNavigationView.IsPaneToggleButtonVisible = true;
                RootNavigationView.ClearValue(Control.BackgroundProperty);
            }
            if (ContentFrame != null)
            {
                ContentFrame.IsHitTestVisible = true;
            }
            if (TransportControls != null)
            {
                TransportControls.IsHitTestVisible = true;
            }
            if (AppTitleBar != null)
            {
                AppTitleBar.Visibility = Visibility.Visible;
                AppTitleBar.IsHitTestVisible = true;
                AppTitleBar.Opacity = 1.0;
                AppTitleBar.Height = 48.0;
                try
                {
                    Visual elementVisual2 = ElementCompositionPreview.GetElementVisual(AppTitleBar);
                    elementVisual2.Opacity = 1f;
                    elementVisual2.StopAnimation("Opacity");
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                AppTitleBar.Background = null;
                try
                {
                    AppTitleBar.UpdateLayout();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                ApplyTitleBarDragRegion();
            }
            UpdateTitleBarLayout();
            DockVideoPlayerDesktop();
            RestorePrePipWindowBounds();
            UpdateLayoutForVideoMode();
            UpdateTransportBarVisibility();
            ApplyConfiguredTheme();
            UpdateRootGridBackground();
            ForceRefreshNavigationViewLayout();
            if (AppWindow?.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized } overlappedPresenter && (_subclassHwnd == IntPtr.Zero || !IsIconic(_subclassHwnd)))
            {
                overlappedPresenter.IsResizable = true;
                overlappedPresenter.IsMaximizable = true;
                overlappedPresenter.IsMinimizable = true;
                try
                {
                    Activate();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            int settleSeq = _pipTransitionCounter;
            DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
            {
                try
                {
                    if (settleSeq == _pipTransitionCounter && !_isPipTransitioning && !_wasInPipMode)
                    {
                        AppWindow appWindow3 = AppWindow;
                        if ((object)appWindow3 == null || appWindow3.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay)
                        {
                            if (AppTitleBar != null && DragRegion != null && RootGrid?.XamlRoot != null)
                            {
                                AppTitleBar.UpdateLayout();
                                ApplyTitleBarDragRegion();
                            }
                            SyncFloatingVideoPlayer(force: true);
                            await Task.Delay(100);
                            if (settleSeq == _pipTransitionCounter && !_isPipTransitioning && !_wasInPipMode)
                            {
                                AppWindow appWindow4 = AppWindow;
                                if ((object)appWindow4 == null || appWindow4.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay)
                                {
                                    SyncFloatingVideoPlayer(force: true);
                                }
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
            }, "UpdateLayoutForPip", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 4239);
        }
        catch (Exception)
        {
        }
    }

    private void ApplyPipWindowSize(bool force = false)
    {
        AppWindow appWindow = AppWindow;
        if ((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay)
        {
            return;
        }
        try
        {
            double num = RootGrid?.XamlRoot?.RasterizationScale ?? 1.0;
            if (num <= 0.0)
            {
                num = 1.0;
            }
            MediaItem currentTrack = _playback.CurrentTrack;
            if ((object)currentTrack != null && currentTrack.IsVideo)
            {
                int num2 = 16;
                int num3 = 9;
                MediaPlaybackSession mediaPlaybackSession = _playback.Session.MediaPlayer?.PlaybackSession;
                if ((object)mediaPlaybackSession != null && mediaPlaybackSession.NaturalVideoWidth != 0 && mediaPlaybackSession.NaturalVideoHeight != 0)
                {
                    num2 = (int)mediaPlaybackSession.NaturalVideoWidth;
                    num3 = (int)mediaPlaybackSession.NaturalVideoHeight;
                }
                int num4 = (int)Math.Round(384.0 * num);
                int num5 = Math.Clamp((int)Math.Round((double)num4 * ((double)num3 / (double)num2)), (int)Math.Round(180.0 * num), (int)Math.Round(380.0 * num));
                if (force || Math.Abs(AppWindow.Size.Width - num4) > 4 || Math.Abs(AppWindow.Size.Height - num5) > 4)
                {
                    AppWindow.Resize(new SizeInt32(num4, num5));
                }
            }
            else
            {
                int num6 = (int)Math.Round(340.0 * num);
                int num7 = (int)Math.Round(280.0 * num);
                if (force || Math.Abs(AppWindow.Size.Width - num6) > 4 || Math.Abs(AppWindow.Size.Height - num7) > 4)
                {
                    AppWindow.Resize(new SizeInt32(num6, num7));
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
