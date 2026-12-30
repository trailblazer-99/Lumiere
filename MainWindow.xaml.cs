using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Theme;
using LumiereMediaPlayer.ViewModels;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.BadgeNotifications;
using WinRT;
using WinRT.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.Media.Playback;
using Windows.Security.Credentials.UI;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;


namespace LumiereMediaPlayer;

public sealed partial class MainWindow : Window
{





    private readonly ISearchSuggestionController _searchController = AppServices.SearchSuggestionController;
    private readonly IVideoSurfaceController _videoSurfaceController = AppServices.VideoSurfaceController;
    private readonly PlaybackViewModel _playback = AppServices.PlaybackViewModel;


    private QueuePanel? _queuePanel;

    private Flyout? _queueFlyout;



    private AccentColorOption _lastAccentColor = AppServices.Settings.Current.AccentColor;

    private string? _lastCustomAccentColorHex = AppServices.Settings.Current.CustomAccentColorHex;

    private AppThemeOption _lastTheme = AppServices.Settings.Current.Theme;

    private AppThemeBackdrop _lastBackdrop = AppServices.Settings.Current.BackdropType;
    private LumenBackgroundMode _lastLumenBackgroundMode = AppServices.Settings.Current.LumenBackgroundMode;


    private readonly DispatcherTimer _miniPlayerInteractionTimer;


    private DateTime _lastPresenterChangeTime = DateTime.MinValue;






    private bool _isCleanedUp;

    private int _videoTapClickCount;

    private int _videoTapVersion;

    private int _edgeSeekStreak;

    private bool? _lastEdgeSeekForward;

    private DateTime _lastEdgeSeekTime = DateTime.MinValue;

    private DispatcherTimer? _edgeSeekFeedbackTimer;

    private bool _isFullscreenTransitioning;

    private long _lastFullscreenTransitionTicks;

    private bool _isStreamingFullScreen;
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private volatile bool _cachedFullscreenVideoActive;




    private readonly PresentationModeStateMachine _presentationStateMachine = new PresentationModeStateMachine();

    private SolidColorBrush? _cachedBlackBrush;

    private SolidColorBrush? _cachedTransparentBrush;

    private string _updateDownloadUri = string.Empty;











































    private bool _wasMaximizedBeforeFullscreen;





    private EventHandler? _settingsChangedHandler;

    private bool _isCloseFinalized;

    private readonly SemaphoreSlim _fullscreenLock = new SemaphoreSlim(1, 1);








    private bool _isShowingUpdateNotification;

    private static bool _isBadgeNotificationSupported = true;







    private bool _isHostLayoutPending;

    private CompositionGeometricClip? _floatingMiniPlayerClip;

    private bool _isClosingAnimated;

    private int _exitScheduled;




    private bool _isMiniSliderSeeking;

    private bool _isProgrammaticMiniSliderChange;

    private bool _isNavPaneExpanded = true;

    private bool _isStreamingUserExpandedPane;

    private bool _isUserExpandedDrawer;

    private bool _isUpdatingNavPaneResponsiveness;

    private DispatcherTimer? _navPaneResponsivenessTimer;

    private double _pendingNavPaneWidth = -1.0;

    private AppThemeBackdrop? _lastAppliedNavBackdrop;

    private ElementTheme? _lastAppliedNavTheme;

    private SplitView? _rootSplitView;

    private Grid? _paneRoot;

    private Grid? _contentGrid;

    private Rectangle? _lightDismissLayer;

    private RectangleGeometry? _origPaneRootClip;

    private bool _capturedOrigPaneClip;

    private ThemeShadow? _navPaneShadow;

    private ScrollViewer? _menuItemsScrollViewer;

    private FrameworkElement? _menuItemsHost;

    private bool _menuItemsLayoutHooked;

    private string _currentActiveNavTag = "home";



    private DispatcherTimer? _resizePerformanceTimer;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _lumenBrushRefreshTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _lumenUiCaptureSettleTimer;
    private LumenParameterChangeKind _pendingLumenRefreshKinds;
    private bool _lastBlurWasBelowAcrylicThreshold;

    private bool _isSyncingFloatingPlayer;
    private int _floatingSyncRetryCount;


    public PlaybackViewModel Playback => _playback;

    public TransportBar? TransportBarElement => TransportControls;

    public bool IsStreamingFullScreen => _isStreamingFullScreen;

    public bool IsStreamingSection => NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);


    public PresentationMode CurrentPresentationMode => _presentationStateMachine.CurrentMode;

    public bool IsFullscreenTransitioning
    {
        get
        {
            if (!_isFullscreenTransitioning && !_presentationStateMachine.IsTransitioning && CurrentPresentationMode != PresentationMode.TransitioningToFullscreen && CurrentPresentationMode != PresentationMode.TransitioningToWindowed)
            {
                return CurrentPresentationMode == PresentationMode.TransitioningToPip;
            }
            return true;
        }
    }

    public MediaPlayerElement GlobalVideoPlayer { get; }

    public Grid FloatingVideoContainer { get; }

    private VideoHoverPreviewHost? _videoHoverPreview;
    private TvEpisodeQueueOverlay? _tvEpisodeQueueOverlay;

    private VideoHoverPreviewHost? VideoHoverPreview => _videoHoverPreview;

    public VideoHoverPreviewHost? VideoHoverPreviewControl => _videoHoverPreview;

    public TvEpisodeQueueOverlay? TvEpisodeQueueOverlay => _tvEpisodeQueueOverlay;

    public TvEpisodeQueueOverlay? TvShowQueueOverlay => _tvEpisodeQueueOverlay;

    private bool _isInitializingWindow;
    private bool _startupAppearanceApplied;
    private bool _fullscreenOverlayWired;
    private bool _fullscreenMetadataWired;
    private bool _miniPlayerOverlayWired;

    internal VideoHoverPreviewHost? EnsureVideoHoverPreviewControl()
    {
        if (_videoHoverPreview != null)
        {
            return _videoHoverPreview;
        }
        if (RootGrid == null)
        {
            return null;
        }

        var host = new VideoHoverPreviewHost
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(host, 0);
        Grid.SetRowSpan(host, 2);
        Canvas.SetZIndex(host, 600);
        RootGrid.Children.Add(host);
        _videoHoverPreview = host;
        return host;
    }

    internal TvEpisodeQueueOverlay? EnsureTvEpisodeQueueOverlay()
    {
        if (_tvEpisodeQueueOverlay != null)
        {
            return _tvEpisodeQueueOverlay;
        }
        if (RootGrid == null)
        {
            return null;
        }

        var overlay = new TvEpisodeQueueOverlay
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(overlay, 0);
        Grid.SetRowSpan(overlay, 2);
        Canvas.SetZIndex(overlay, 580);
        RootGrid.Children.Add(overlay);
        _tvEpisodeQueueOverlay = overlay;
        return overlay;
    }

    internal void EnsureFullscreenMetadataOverlayLoaded()
    {
        var metadataOverlay = FullscreenMetadataOverlay;
        if (metadataOverlay != null && !_fullscreenMetadataWired)
        {
            _fullscreenMetadataWired = true;
            metadataOverlay.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                UpdateFullscreenMetadataGlassState();
            });
            if (CloseFullscreenMetadataButton != null)
            {
                CloseFullscreenMetadataButton.Click += (object _, RoutedEventArgs _) =>
                {
                    HideMetadataOverlayGlobal();
                };
            }
            if (FullscreenStreamingDetailsButton != null)
            {
                FullscreenStreamingDetailsButton.Click += OnFullscreenStreamingDetailsButtonClick;
            }
        }
    }

    internal Grid? EnsureFullscreenVideoContainerLoaded()
    {
        EnsureFullscreenMetadataOverlayLoaded();
        var container = FullscreenVideoContainer;
        if (container != null && !_fullscreenOverlayWired)
        {
            _fullscreenOverlayWired = true;
            container.PointerMoved += OnFullscreenPointerMoved;
            ApplyFullscreenSpecularOverlays(IsFullscreenVideoActive);
        }
        return container;
    }

    internal Grid? EnsureMiniPlayerOverlayLoaded()
    {
        var miniGrid = MiniPlayerGrid;
        if (miniGrid != null && !_miniPlayerOverlayWired)
        {
            _miniPlayerOverlayWired = true;
            SliderHelper.ApplyCircularThumb(MiniPositionSlider);
            if (MiniPositionSlider != null)
            {
                MiniPositionSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnMiniSliderPointerPressed), handledEventsToo: true);
                MiniPositionSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnMiniSliderPointerReleased), handledEventsToo: true);
                MiniPositionSlider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnMiniSliderPointerReleased), handledEventsToo: true);
            }
            if (MiniPlayerVisual != null && MiniPlayerVisual.Source == null)
            {
                try { MiniPlayerVisual.Source = new LottieLogo1(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        return miniGrid;
    }

    public bool IsVideoPlaybackActive =>
        _playback != null && _playback.IsVideoPlayerActive && _playback.CurrentTrack?.IsVideo == true;

    private FrameServerPresenterController? _frameServerPresenter;
    private FrameServerModeSwitchCoordinator? _modeSwitchCoordinator;

    private FrameServerPresenterController FrameServerPresenter =>
        _frameServerPresenter ??= new FrameServerPresenterController(
            () => DispatcherQueue,
            () => _isCleanedUp,
            () => IsVideoPlaybackActive,
            () => GlobalVideoPlayer,
            () => IsMiniVideoPreviewDocked
                ? Stretch.UniformToFill
                : (_playback?.VideoStretch ?? GlobalVideoPlayer?.Stretch ?? Stretch.Uniform),
            RefreshFullscreenStateCaches);

    private bool IsMiniVideoPreviewDocked =>
        IsVideoPlaybackActive &&
        !IsFullscreenVideoActive &&
        CurrentPresentationMode != PresentationMode.Pip &&
        !_wasInPipMode &&
        ActiveVideoStagePage == null &&
        FloatingVideoContainer != null &&
        FloatingVideoContainer.Visibility == Visibility.Visible;

    private FrameServerModeSwitchCoordinator ModeSwitchCoordinator =>
        _modeSwitchCoordinator ??= new FrameServerModeSwitchCoordinator(new FrameServerModeSwitchHost(
            GetSession: () => _playback?.Session as PlaybackSession,
            GetGlobalVideoPlayer: () => GlobalVideoPlayer,
            GetVideoStretch: () => AppServices.PlaybackViewModel.VideoStretch,
            GetFloatingVideoContainer: () => FloatingVideoContainer,
            IsCleanedUp: () => _isCleanedUp,
            IsFullscreenVideoActive: () => IsFullscreenVideoActive,
            IsFullscreenTransitioning: () => IsFullscreenTransitioning,
            GetPresenterKind: () => AppWindow?.Presenter?.Kind,
            HasActiveTransitionFreezeBitmap: () => _transitionFreezeBitmap != null,
            GetTransitionFreezeGeneration: () => Volatile.Read(ref _transitionFreezeGeneration),
            SetSwitchingControlsIndicatorVisible: SetSwitchingControlsIndicatorVisible,
            ApplyFullscreenSchemeUiVisuals: ApplyFullscreenSchemeUiVisuals,
            RefreshFullscreenOverlayGlassActivity: RefreshFullscreenOverlayGlassActivity,
            SyncFrameServerVideoSurface: SyncFrameServerVideoSurface,
            RenderFrameServerSwapChain: RenderFrameServerSwapChain,
            TryRunHdrPipelineOnFullscreenPlayer: TryRunHdrPipelineOnFullscreenPlayer,
            DisposeTransitionFreezeResources: detach => DisposeTransitionFreezeResources(detach),
            FlushTransitionFreezeVisual: () =>
            {
                try { FloatingVideoContainer?.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _transitionFreezeCanvas?.Invalidate();
            },
            CaptureAndAttachTransitionFreezeAsync: CaptureAndAttachTransitionFreezeAsync,
            WaitForPlaybackSurfaceReadyAndDismissFreezeAsync: WaitForPlaybackSurfaceReadyAndDismissFreezeAsync));

    private CanvasControl? _transitionFreezeCanvas;
    private CanvasBitmap? _transitionFreezeBitmap;
    private long _transitionFreezeGeneration;

    private void ApplyFullscreenSchemeUiVisuals() =>
        ApplyPresentationUiVisuals(IsFullscreenVideoActive, force: true);

    private void ApplyPresentationUiVisuals(bool isFullscreen, bool force = false)
    {
        ApplyFullscreenSpecularOverlays(isFullscreen);
        ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreen, force);
        TransportControls?.RefreshTheme();
    }

    private bool _isSwitchingControlsVisible;
    private bool _isSeekBackOverlayVisible;
    private bool _isSeekForwardOverlayVisible;
    private bool _miniControlsVisible;

    private void SetSwitchingControlsIndicatorVisible(bool visible)
    {
        if (SwitchingControlsBadge == null || SwitchingControlsProgress == null)
        {
            return;
        }

        try
        {
            _isSwitchingControlsVisible = visible;
            SwitchingControlsProgress.IsActive = visible;
            if (visible)
            {
                SwitchingControlsBadge.Visibility = Visibility.Visible;
                RefreshFullscreenSeekAndBadgeLumenChrome();
                if (ThemeHelper.IsFullscreenLumenActive)
                {
                    UpdateFullscreenTopButtonsGlassLegibility(null, default, enable: true);
                }
                FadeElement(SwitchingControlsBadge, 1.0, ThemeHelper.IsAnimationEnabled ? 110.0 : 0.0);
            }
            else
            {
                RefreshFullscreenSeekAndBadgeLumenChrome();
                FadeElement(SwitchingControlsBadge, 0.0, ThemeHelper.IsAnimationEnabled ? 90.0 : 0.0, collapseOnHide: true);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    internal Task ApplyLumenRefractionPreferenceAsync(bool enabled, bool refreshUiTheming = true) =>
        ModeSwitchCoordinator.ApplyLumenRefractionPreferenceAsync(enabled, refreshUiTheming);

    private Task<FreezeSnapshotData> PrewarmAndExtractFreezeSnapshotAsync(string filePath, double posSeconds) =>
        ModeSwitchCoordinator.PrewarmAndExtractFreezeSnapshotAsync(filePath, posSeconds);

    private void RebindMpoVideoSurface(MediaPlayer? player) =>
        ModeSwitchCoordinator.RebindMpoVideoSurface(player);

    private Task ExecuteBridgedModeSwitchAsync(
        PlaybackSession session,
        MediaItem currentTrack,
        bool targetFrameServer,
        Task<(IMediaPlaybackSource? Source, int RequestVersion)>? prestartedPrepTask,
        Task<FreezeSnapshotData>? prestartedFreezeTask,
        bool showPrepSlowBadge,
        bool requireFullscreen,
        long? preallocatedGen = null) =>
        ModeSwitchCoordinator.ExecuteBridgedModeSwitchAsync(
            session,
            currentTrack,
            targetFrameServer,
            prestartedPrepTask,
            prestartedFreezeTask,
            showPrepSlowBadge,
            requireFullscreen,
            preallocatedGen);

    internal void RefreshFullscreenOverlayGlassActivity()
    {
        if (!IsFullscreenVideoActive)
        {
            LumenVideoFrameService.Instance.SetFullscreenOverlaysVisible(true, hasCenterOverlay: false);
            return;
        }

        bool controlsVisible = (FullscreenControlsOverlay?.Visibility == Visibility.Visible && FullscreenControlsOverlay.Opacity > 0.01) ||
                               (TransportControls?.Visibility == Visibility.Visible && TransportControls.Opacity > 0.01);
        bool hasCenterOverlay = (TvEpisodeQueueOverlay?.Visibility == Visibility.Visible) ||
                                (FullscreenMetadataOverlay?.Visibility == Visibility.Visible) ||
                                IsFullscreenOverlayFlyoutOpen ||
                                ThemeHelper.HasOpenFullscreenPopups;
        LumenVideoFrameService.Instance.SetFullscreenOverlaysVisible(controlsVisible || hasCenterOverlay, hasCenterOverlay);
    }

    internal void SyncFrameServerVideoSurface() => FrameServerPresenter.SyncFrameServerVideoSurface();

    private Windows.Media.Playback.MediaPlayer? _hookedFullscreenOpenedPlayer;

    private void OnMediaPlayerRecycled(object? sender, Windows.Media.Playback.MediaPlayer freshPlayer)
    {
        try
        {
            if (_hookedFullscreenOpenedPlayer != null)
            {
                try { _hookedFullscreenOpenedPlayer.MediaOpened -= OnFullscreenMediaOpened; }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            _hookedFullscreenOpenedPlayer = freshPlayer;
            freshPlayer.MediaOpened += OnFullscreenMediaOpened;
            GlobalVideoPlayer?.SetMediaPlayer(freshPlayer);
            SyncFrameServerVideoSurface();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    internal void SyncFrameServerVideoSurfaceFast() => FrameServerPresenter.SyncFrameServerVideoSurfaceFast();

    private void RenderFrameServerSwapChain() => FrameServerPresenter.RenderFrameServerSwapChain();

    private void StopFrameServerRenderThread() => FrameServerPresenter.StopFrameServerRenderThread();

    private void DisposeFrameServerSwapChain() => FrameServerPresenter.DisposeFrameServerSwapChain();

    private void OnGlobalVideoPlayerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SyncFrameServerVideoSurfaceFast();
    }

    private void OnGlobalVideoPlayerLoaded(object sender, RoutedEventArgs e)
    {
        SyncFrameServerVideoSurfaceFast();
    }

    private void EnsureTransitionFreezeCanvas()
    {
        if (_transitionFreezeCanvas != null) return;
        var win2dDevice = LumenGraphicsDeviceProvider.GetDevice();
        bool useShared = LumenGraphicsDeviceProvider.IsSharedDevice(win2dDevice);
        _transitionFreezeCanvas = new CanvasControl
        {
            UseSharedDevice = useShared,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClearColor = Colors.Transparent,
            Visibility = Visibility.Collapsed
        };
        if (!useShared)
        {
            _transitionFreezeCanvas.CustomDevice = win2dDevice;
        }
        _transitionFreezeCanvas.Draw += OnTransitionFreezeCanvasDraw;
        _transitionFreezeCanvas.SizeChanged += (_, _) => _transitionFreezeCanvas?.Invalidate();
    }

    private void OnTransitionFreezeCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!sender.IsLoaded || sender.ActualWidth <= 1 || sender.ActualHeight <= 1)
        {
            return;
        }

        var snapshot = _transitionFreezeBitmap;
        if (snapshot == null || !ReferenceEquals(snapshot.Device, sender.Device))
        {
            return;
        }

        try
        {
            double canvasW = sender.ActualWidth;
            double canvasH = sender.ActualHeight;
            if (!double.IsFinite(canvasW) || !double.IsFinite(canvasH) || canvasW <= 1 || canvasH <= 1)
            {
                return;
            }

            var stretch = _playback?.VideoStretch ?? GlobalVideoPlayer?.Stretch ?? Stretch.Uniform;
            var destRect = LumenVideoFrameService.ComputeVideoRenderRect(
                canvasW,
                canvasH,
                snapshot.Size.Width,
                snapshot.Size.Height,
                stretch);

            args.DrawingSession.FillRectangle(0, 0, (float)canvasW, (float)canvasH, Colors.Black);
            if (destRect.Width > 0 && destRect.Height > 0 &&
                double.IsFinite(destRect.Width) && double.IsFinite(destRect.Height))
            {
                args.DrawingSession.DrawImage(snapshot, destRect);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void AttachTransitionFreezeToHost(Panel? targetPanel)
    {
        if (targetPanel == null || _transitionFreezeBitmap == null || _isCleanedUp)
        {
            return;
        }

        EnsureTransitionFreezeCanvas();
        if (_transitionFreezeCanvas == null)
        {
            return;
        }

        if (!ReferenceEquals(_transitionFreezeCanvas.Parent, targetPanel))
        {
            if (_transitionFreezeCanvas.Parent is Panel oldPanel)
            {
                oldPanel.Children.Remove(_transitionFreezeCanvas);
            }

            // Place cleanly above GlobalVideoPlayer & FrameServer swapchain while staying below interactive overlay buttons.
            int anchorIdx = -1;
            var fsPanel = _frameServerPresenter?.SwapChainPanel;
            if (fsPanel != null && ReferenceEquals(fsPanel.Parent, targetPanel))
            {
                anchorIdx = targetPanel.Children.IndexOf(fsPanel);
            }
            else if (GlobalVideoPlayer != null && ReferenceEquals(GlobalVideoPlayer.Parent, targetPanel))
            {
                anchorIdx = targetPanel.Children.IndexOf(GlobalVideoPlayer);
            }

            if (anchorIdx >= 0)
            {
                targetPanel.Children.Insert(Math.Min(anchorIdx + 1, targetPanel.Children.Count), _transitionFreezeCanvas);
            }
            else
            {
                targetPanel.Children.Add(_transitionFreezeCanvas);
            }
        }

        _targetOpacities[_transitionFreezeCanvas] = 1.0;
        var visual = ElementCompositionPreview.GetElementVisual(_transitionFreezeCanvas);
        if (visual != null)
        {
            visual.StopAnimation("Opacity");
            visual.Opacity = 1f;
        }
        _transitionFreezeCanvas.Opacity = 1.0;
        Canvas.SetZIndex(_transitionFreezeCanvas, 20);
        _transitionFreezeCanvas.Visibility = Visibility.Visible;
        _transitionFreezeCanvas.Invalidate();
    }

    private void DisposeTransitionFreezeResources(bool detachCanvas)
    {
        if (detachCanvas && _transitionFreezeCanvas != null)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(_transitionFreezeCanvas);
                if (visual != null)
                {
                    visual.StopAnimation("Opacity");
                    visual.Opacity = 0f;
                }
                _transitionFreezeCanvas.Visibility = Visibility.Collapsed;
                if (_transitionFreezeCanvas.Parent is Panel oldPanel)
                {
                    oldPanel.Children.Remove(_transitionFreezeCanvas);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        var oldBitmap = _transitionFreezeBitmap;
        _transitionFreezeBitmap = null;
        if (oldBitmap != null)
        {
            try { oldBitmap.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private async Task<long> CaptureAndAttachTransitionFreezeAsync(
        MediaItem? track,
        Panel? initialHost,
        int mfExtractTimeoutMs = 140,
        Task<FreezeSnapshotData>? prestartedSnapshotTask = null)
    {
        long gen = Interlocked.Increment(ref _transitionFreezeGeneration);
        DisposeTransitionFreezeResources(detachCanvas: false);

        CanvasBitmap? captured = LumenVideoFrameService.Instance.CloneCurrentUiFrameOnUiThread();

        if (captured == null &&
            track != null &&
            track.IsVideo &&
            !string.IsNullOrEmpty(track.SourcePath) &&
            File.Exists(track.SourcePath))
        {
            string filePath = track.SourcePath;
            double posSeconds = _playback?.Session?.PositionSeconds ?? 0.0;
            var (snapW, snapH) = prestartedSnapshotTask == null
                ? ModeSwitchCoordinator.ComputeFreezeExtractSize()
                : (0, 0);

            try
            {
                var extractTask = prestartedSnapshotTask ?? Task.Run(() =>
                {
                    byte[]? data = MediaFoundationThumbnailExtractor.ExtractThumbnailBgra(filePath, posSeconds, snapW, snapH);
                    return new FreezeSnapshotData(data, snapW, snapH);
                });
                var completed = await Task.WhenAny(extractTask, Task.Delay(Math.Max(50, mfExtractTimeoutMs)));
                if (ReferenceEquals(completed, extractTask) &&
                    !_isCleanedUp &&
                    gen == Volatile.Read(ref _transitionFreezeGeneration))
                {
                    FreezeSnapshotData snapshot = await extractTask;
                    if (snapshot.Bgra != null &&
                        snapshot.Width > 0 &&
                        snapshot.Height > 0 &&
                        snapshot.Bgra.Length == snapshot.Width * snapshot.Height * 4)
                    {
                        var device = LumenGraphicsDeviceProvider.GetDevice();
                        LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);
                        captured = CanvasBitmap.CreateFromBytes(
                            device,
                            snapshot.Bgra,
                            snapshot.Width,
                            snapshot.Height,
                            Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        if (_isCleanedUp || gen != Volatile.Read(ref _transitionFreezeGeneration))
        {
            if (captured != null)
            {
                try { captured.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            return gen;
        }

        _transitionFreezeBitmap = captured;
        if (captured != null && initialHost != null)
        {
            AttachTransitionFreezeToHost(initialHost);
        }
        return gen;
    }

    private async Task WaitForPlaybackSurfaceReadyAndDismissFreezeAsync(
        long bridgeGen,
        Task? refractionTask,
        bool targetFrameServer,
        bool wasPlaying,
        bool reloadedSource,
        long initialFrameVersion,
        double seekPositionSeconds = 0.0)
    {
        if (refractionTask != null)
        {
            int refractionWaitMs = seekPositionSeconds > 0.25 ? 2400 : 900;
            await Task.WhenAny(refractionTask, Task.Delay(refractionWaitMs));
        }

        if (_isCleanedUp || bridgeGen != Volatile.Read(ref _transitionFreezeGeneration))
        {
            return;
        }

        if (_transitionFreezeBitmap == null || _transitionFreezeCanvas == null)
        {
            if (targetFrameServer || reloadedSource)
            {
                SyncFrameServerVideoSurface();
            }
            return;
        }

        try
        {
            var mp = _playback?.Session?.MediaPlayer;
            var playbackSession = mp?.PlaybackSession;
            bool needsSeek = reloadedSource &&
                             (seekPositionSeconds > 0.25 ||
                              (playbackSession != null && playbackSession.Position > TimeSpan.FromMilliseconds(250)));

            if (targetFrameServer)
            {
                var frameService = LumenVideoFrameService.Instance;
                if (reloadedSource || !frameService.HasReadyUiFrame)
                {
                    if (needsSeek || !(frameService.HasReadyUiFrame && frameService.FrameVersion > initialFrameVersion))
                    {
                        var frameTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        bool seekCompleted = !needsSeek;
                        long postSeekMinVersion = initialFrameVersion;

                        void CheckFrameReady()
                        {
                            if (seekCompleted &&
                                LumenVideoFrameService.Instance.HasReadyUiFrame &&
                                (!reloadedSource || LumenVideoFrameService.Instance.FrameVersion > postSeekMinVersion))
                            {
                                frameTcs.TrySetResult(true);
                            }
                        }

                        void OnFirstFrame() => CheckFrameReady();
                        void OnSeekDone(MediaPlaybackSession _, object __)
                        {
                            seekCompleted = true;
                            postSeekMinVersion = Math.Max(initialFrameVersion, LumenVideoFrameService.Instance.FrameVersion);
                            CheckFrameReady();
                        }

                        frameService.VideoPresenterFrameReady += OnFirstFrame;
                        frameService.FrameUpdated += OnFirstFrame;
                        if (needsSeek && playbackSession != null)
                        {
                            playbackSession.SeekCompleted += OnSeekDone;
                        }
                        try
                        {
                            if (!needsSeek && frameService.HasReadyUiFrame && (!reloadedSource || frameService.FrameVersion > initialFrameVersion))
                            {
                                frameTcs.TrySetResult(true);
                            }
                            else
                            {
                                int timeoutMs = needsSeek
                                    ? (wasPlaying ? 2400 : 1200)
                                    : (wasPlaying ? 900 : 400);
                                await Task.WhenAny(frameTcs.Task, Task.Delay(timeoutMs));
                            }
                        }
                        finally
                        {
                            frameService.VideoPresenterFrameReady -= OnFirstFrame;
                            frameService.FrameUpdated -= OnFirstFrame;
                            if (needsSeek && playbackSession != null)
                            {
                                try { playbackSession.SeekCompleted -= OnSeekDone; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                            }
                        }
                    }
                }

                SyncFrameServerVideoSurface();
                RenderFrameServerSwapChain();
                await Task.Delay(16);
            }
            else if (reloadedSource)
            {
                if (playbackSession != null && (wasPlaying || needsSeek))
                {
                    var readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnSeekDone(MediaPlaybackSession _, object __) => readyTcs.TrySetResult(true);
                    void OnOpened(MediaPlayer _, object __)
                    {
                        if (!needsSeek)
                        {
                            readyTcs.TrySetResult(true);
                        }
                    }

                    playbackSession.SeekCompleted += OnSeekDone;
                    if (mp != null) mp.MediaOpened += OnOpened;
                    try
                    {
                        int timeoutMs = wasPlaying
                            ? (needsSeek ? 2400 : 500)
                            : (needsSeek ? 1200 : 300);
                        await Task.WhenAny(readyTcs.Task, Task.Delay(timeoutMs));
                    }
                    finally
                    {
                        try { playbackSession.SeekCompleted -= OnSeekDone; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                        if (mp != null) { try { mp.MediaOpened -= OnOpened; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); } }
                    }
                }
                await Task.Delay(needsSeek ? 28 : 18);
            }
            else
            {
                await Task.Delay(24);
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

        if (_isCleanedUp || bridgeGen != Volatile.Read(ref _transitionFreezeGeneration))
        {
            return;
        }

        SetSwitchingControlsIndicatorVisible(false);

        try
        {
            if (_transitionFreezeCanvas != null && _transitionFreezeCanvas.Visibility == Visibility.Visible)
            {
                if (ThemeHelper.IsAnimationEnabled)
                {
                    FadeElement(_transitionFreezeCanvas, 0.0, 55.0, collapseOnHide: false);
                    await Task.Delay(58);
                }
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

        if (!_isCleanedUp && bridgeGen == Volatile.Read(ref _transitionFreezeGeneration))
        {
            DisposeTransitionFreezeResources(detachCanvas: true);
        }
    }

    public bool IsAppMaximized
    {
        get
        {
            try
            {
                if (AppWindow?.Presenter is OverlappedPresenter presenter)
                {
                    if (presenter.State == OverlappedPresenterState.Maximized)
                    {
                        return true;
                    }
                }
                if (_subclassHwnd != IntPtr.Zero && IsZoomed(_subclassHwnd))
                {
                    return true;
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
            return false;
        }
    }

    public bool IsFullscreenVideoActive
    {
        get
        {
            // Media Foundation frame callbacks and worker threads cannot marshal WinRT AppWindow/UIElement proxies (0x8001010E).
            if (Environment.CurrentManagedThreadId != _uiThreadId)
            {
                return _cachedFullscreenVideoActive;
            }

            try
            {
                bool active = ComputeFullscreenVideoActiveOnUiThread();
                _cachedFullscreenVideoActive = active;
                return active;
            }
            catch (Exception ex) when (ex is COMException or ObjectDisposedException or InvalidOperationException)
            {
                return _cachedFullscreenVideoActive;
            }
        }
    }

    private bool ComputeFullscreenVideoActiveOnUiThread()
    {
        bool isFullscreen = AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        if (!isFullscreen) return false;
        if (!IsVideoPlaybackActive && !_isStreamingFullScreen)
        {
            PlaybackViewModel playback = _playback;
            if ((playback == null || playback.CurrentTrack?.IsVideo != true) && !(ContentFrame?.Content is VideoPage))
            {
                Grid fullscreenVideoContainer = FullscreenVideoContainer;
                if ((object)fullscreenVideoContainer == null)
                {
                    return false;
                }
                return fullscreenVideoContainer.Visibility == Visibility.Visible;
            }
        }
        return true;
    }

    internal void RefreshFullscreenStateCaches()
    {
        if (Environment.CurrentManagedThreadId != _uiThreadId)
        {
            return;
        }

        _ = IsFullscreenVideoActive;
        Helpers.ThemeHelper.RefreshFullscreenPresentationActiveCache();
    }

    private void SetStreamingFullScreenFlag(bool value)
    {
        _isStreamingFullScreen = value;
        RefreshFullscreenStateCaches();
        try
        {
            AppServices.Fullscreen.IsStreamingFullScreen = value;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void BeginPresentationTransition(PresentationMode transitionalMode)
    {
        if (!_presentationStateMachine.TryBeginTransition(transitionalMode, out string? failureReason, ignoreCooldown: true))
        {
            AppWindowPresenterKind? appWindowPresenterKind = AppWindow?.Presenter?.Kind;
            _presentationStateMachine.Reset(appWindowPresenterKind switch
            {
                AppWindowPresenterKind.FullScreen => PresentationMode.Fullscreen,
                AppWindowPresenterKind.CompactOverlay => PresentationMode.Pip,
                _ => PresentationMode.Windowed,
            });
            _presentationStateMachine.TryBeginTransition(transitionalMode, out failureReason, ignoreCooldown: true);
        }
    }

    private void CompletePresentationTransition(PresentationMode steadyMode, bool? isStreamingFs = null)
    {
        if (!_presentationStateMachine.TryCompleteTransition(steadyMode, out _))
        {
            _presentationStateMachine.Reset(steadyMode);
        }
        if (isStreamingFs.HasValue)
        {
            SetStreamingFullScreenFlag(isStreamingFs.Value);
        }
        try
        {
            if (AppServices.Fullscreen is FullscreenManager fullscreenManager)
            {
                fullscreenManager.NotifyStateChanged(steadyMode == PresentationMode.Fullscreen);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        RefreshFullscreenStateCaches();
        SyncLumenDesktopBackdrop();
        if (steadyMode == PresentationMode.Windowed)
        {
            if (!Helpers.ThemeChromePolicy.IsWindowedLumenChromeActive)
            {
                Helpers.LumenAppTextStyler.RestoreAll();
            }
            Helpers.ComboBoxHelper.RefreshAllComboBoxes();
        }
    }



    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private static int GetDoubleTapDelayMs()
    {
        try
        {
            uint doubleClickTime = GetDoubleClickTime();
            if (doubleClickTime != 0)
            {
                return (int)Math.Clamp(doubleClickTime, 250u, 750u);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return 300;
    }





























    public MainWindow()
    {
        StartupProfiler.Mark("MainWin.ctor.Enter");
        App.MainWindowInstance = this;
        (App.Services?.GetService(typeof(Services.Shell.MainWindowShellAdapter)) as Services.Shell.MainWindowShellAdapter)?.Attach(this);
        InitializeComponent();
        StartupProfiler.Mark("MainWin.InitComp");
        _lastBlurWasBelowAcrylicThreshold = LumenVideoFrameService.Instance.ActiveBlurAmount <= 2.0;
        LumenVideoFrameService.Instance.ParametersChangedDetailed += OnLumenParametersChanged;
        StartupProfiler.Mark("MainWin.Lumen");
        GlobalVideoPlayer = new MediaPlayerElement
        {
            Stretch = Stretch.Uniform,
            AreTransportControlsEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            AutoPlay = false
        };
        GlobalVideoPlayer.Tapped += OnGlobalVideoTapped;
        GlobalVideoPlayer.DoubleTapped += OnGlobalVideoDoubleTapped;
        GlobalVideoPlayer.PointerMoved += OnFullscreenPointerMoved;
        GlobalVideoPlayer.PointerWheelChanged += OnGlobalVideoPointerWheelChanged;
        GlobalVideoPlayer.SizeChanged += OnGlobalVideoPlayerSizeChanged;
        GlobalVideoPlayer.Loaded += OnGlobalVideoPlayerLoaded;
        FloatingVideoContainer = new Grid
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        FloatingVideoContainer.Tapped += (object _, TappedRoutedEventArgs _) =>
        {
            MediaItem track = _playback.CurrentTrack;
            if ((object)track != null)
            {
                AppWindow appWindow2 = AppWindow;
                bool isPip = ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode;
                DispatcherQueue.SafeEnqueue(() =>
                {
                    if (!(ContentFrame?.Content is VideoPage))
                    {
                        NavigateForTrack(track);
                    }
                    if (isPip)
                    {
                        TogglePipMode();
                    }
                }, ".ctor", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 754);
            }
        };
        Grid.SetRow(FloatingVideoContainer, 0);
        Grid.SetRowSpan(FloatingVideoContainer, 1);
        if (GlobalVideoPlayer.Parent is Panel gp) gp.Children.Remove(GlobalVideoPlayer);
        else if (GlobalVideoPlayer.Parent is Border gb) gb.Child = null;
        else if (GlobalVideoPlayer.Parent is ContentControl gcc) gcc.Content = null;
        if (GlobalVideoPlayer.Parent == null && !FloatingVideoContainer.Children.Contains(GlobalVideoPlayer))
        {
            FloatingVideoContainer.Children.Add(GlobalVideoPlayer);
        }
        if (!RootGrid.Children.Contains(FloatingVideoContainer))
        {
            int insertIdx = FullscreenTheaterScrim != null
                ? RootGrid.Children.IndexOf(FullscreenTheaterScrim)
                : -1;
            if (insertIdx >= 0)
            {
                RootGrid.Children.Insert(insertIdx, FloatingVideoContainer);
            }
            else
            {
                RootGrid.Children.Add(FloatingVideoContainer);
            }
        }
        RootGrid.SizeChanged += RootGrid_SizeChanged;
        try
        {
            AppServices.DisplayManager.InitializeForWindow(this);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        StartupProfiler.Mark("MainWin.DisplayMgr");
        try
        {
            AppServices.DisplayManager.AdvancedColorInfoChanged += OnAdvancedColorInfoChanged;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppServices.HdrPipeline.Initialize(this);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        StartupProfiler.Mark("MainWin.HdrInit");
        try
        {
            var initialPlayer = AppServices.PlaybackViewModel.Session.MediaPlayer;
            GlobalVideoPlayer.SetMediaPlayer(initialPlayer);
            _hookedFullscreenOpenedPlayer = initialPlayer;
            initialPlayer.MediaOpened += OnFullscreenMediaOpened;
            if (AppServices.PlaybackViewModel.Session is Services.PlaybackSession concreteSession)
            {
                concreteSession.MediaPlayerRecycled += OnMediaPlayerRecycled;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        StartupProfiler.Mark("MainWin.MediaPlayer");
        RootGrid.PreviewKeyDown += OnMainWindowKeyDown;
        _videoControlsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3L)
        };
        _videoControlsTimer.Tick += OnVideoControlsTimerTick;
        _miniPlayerInteractionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2500L)
        };
        _miniPlayerInteractionTimer.Tick += OnMiniPlayerInteractionTimerTick;
        _playback.PropertyChanged += OnPlaybackPropertyChanged;
        _playback.PlaybackInitiated += OnPlaybackInitiated;
        _positionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1L)
        };
        _positionTimer.Tick += OnPositionTimerTick;
        ConfigureWindow();
        StartupProfiler.Mark("MainWin.Configure");
        WireTransportBar();
        StartupProfiler.Mark("MainWin.WireTransport");
        _isInitializingWindow = true;
        try
        {
            if (string.Equals(Environment.GetEnvironmentVariable("LUMIERE_STARTUP_PAGE"), "settings", StringComparison.OrdinalIgnoreCase))
            {
                string environmentVariable = Environment.GetEnvironmentVariable("LUMIERE_STARTUP_TARGET");
                NavigateToSettingsPage(environmentVariable);
            }
            else
            {
                NavigateToHome();
            }
            StartupProfiler.Mark("MainWin.NavHome");
        }
        finally
        {
            _isInitializingWindow = false;
        }
        _settingsChangedHandler = (object? s, EventArgs e) =>
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                AppThemeOption theme = AppServices.Settings.Current.Theme;
                AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
                LumenBackgroundMode lumenBgMode = AppServices.Settings.Current.LumenBackgroundMode;
                AccentColorOption accentColor = AppServices.Settings.Current.AccentColor;
                string customAccentColorHex = AppServices.Settings.Current.CustomAccentColorHex;
                if (theme != _lastTheme || backdropType != _lastBackdrop)
                {
                    _lastTheme = theme;
                    _lastBackdrop = backdropType;
                    _lastLumenBackgroundMode = lumenBgMode;
                    ApplyConfiguredTheme();
                    ApplyBackdrop(backdropType);
                }
                else if (lumenBgMode != _lastLumenBackgroundMode)
                {
                    _lastLumenBackgroundMode = lumenBgMode;
                    if (backdropType == AppThemeBackdrop.Lumen)
                    {
                        RefreshLumenBackgroundMode();
                    }
                }
                if (accentColor != _lastAccentColor || !string.Equals(customAccentColorHex, _lastCustomAccentColorHex, StringComparison.OrdinalIgnoreCase))
                {
                    _lastCustomAccentColorHex = customAccentColorHex;
                    AnimateAccentColorChange(accentColor);
                }
                UpdateTransportBarVisibility();
                if (AppWindow?.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                {
                    UpdateMiniPlayer();
                }
            });
        };
        AppServices.Settings.SettingsChanged += _settingsChangedHandler;
        ApplyStartupAppearanceOnce();
        StartupProfiler.Mark("MainWin.Theme");
        StartupProfiler.Mark("MainWin.Accent");
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            try
            {
                UpdateLayoutForPip(isPip: true);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        StartupProfiler.Mark("MainWin.Backdrop");
        ((FrameworkElement)Content).Loaded += OnFirstFrameLoaded;
    }

    private void ApplyStartupAppearanceOnce()
    {
        try
        {
            var settings = AppServices.Settings.Current;
            AppThemeBackdrop activeBackdrop = settings.BackdropType;
            _lastBackdrop = activeBackdrop;
            _lastLumenBackgroundMode = settings.LumenBackgroundMode;
            _lastTheme = settings.Theme;

            ElementTheme effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
            _lastAppliedNavBackdrop = activeBackdrop;
            _lastAppliedNavTheme = effectiveTheme;
            _lastCinemaModeState = IsCinematicAdaptiveActive() ? IsVideoPlaybackActive : null;

            SyncLumenDesktopBackdrop();
            SystemBackdrop = ThemeHelper.CreateSystemBackdrop(activeBackdrop);
            try
            {
                IntPtr hwnd = WindowHelper.GetWindowHandle(this);
                bool isDarkMode = !ThemeHelper.ResolveIsLight(effectiveTheme);
                WindowBackdropManager.ConfigureDwmGlassSurface(hwnd, activeBackdrop, isDarkMode);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            StartupProfiler.Mark("Theme.SysBackdrop");

            if (RootGrid != null)
            {
                RootGrid.RequestedTheme = effectiveTheme;
            }
            FrameworkElement? activePage = ContentFrame?.Content as FrameworkElement;
            if (activePage != null)
            {
                activePage.RequestedTheme = effectiveTheme;
            }

            UpdateWindowFrameTheme(effectiveTheme);
            ThemeHelper.ApplyAccentResourcesOnly(settings.AccentColor);
            ThemeHelper.ApplyBackdropTheme(activeBackdrop, effectiveTheme);
            StartupProfiler.Mark("Theme.ApplyResources");

            LumenUiBackdropService.Instance.SetDefaultHost(ContentFrameHost);
            if (RootGrid != null)
            {
                WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, activeBackdrop, effectiveTheme);
            }
            if (activePage != null)
            {
                WindowBackdropManager.ApplyActiveSurfaceStyling(activePage, activeBackdrop, effectiveTheme);
                Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(activePage);
                if (activeBackdrop == AppThemeBackdrop.Lumen)
                {
                    WindowBackdropManager.RegisterScrollViewerCapture(activePage, () =>
                        LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 28));
                }
            }
            StartupProfiler.Mark("Theme.SurfaceWalk");

            UpdateRootGridBackground();
            UpdateNavigationPaneTheming();
            UpdateNavIconsState();
            UpdateTransportBarHeightSpacing();
            TransportControls?.RefreshTheme();
            RefreshAllLumenOverlayChrome();

            if (activeBackdrop == AppThemeBackdrop.Lumen && !IsVideoPlaybackActive)
            {
                LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 16);
            }
            else if (activeBackdrop != AppThemeBackdrop.Lumen)
            {
                LumenUiBackdropService.Instance.ClearSnapshot();
            }

            if (activePage != null)
            {
                activePage.DispatcherQueue?.TryEnqueue(() =>
                {
                    try
                    {
                        AccessibilityHelper.ApplyToPage(activePage, AppServices.Settings.Current);
                        UpdateTransportBarHeightSpacing();
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                });
            }

            _startupAppearanceApplied = true;
        }
        catch
        {
            try
            {
                ApplyConfiguredTheme();
                UpdateAccentColor();
                ApplyBackdrop(AppServices.Settings.Current.BackdropType);
                _startupAppearanceApplied = true;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void OnFirstFrameLoaded(object sender, RoutedEventArgs e)
    {
        StartupProfiler.Mark("OnFirstFrameLoaded");
        ((FrameworkElement)Content).Loaded -= OnFirstFrameLoaded;
        if (!_startupAppearanceApplied)
        {
            ThemeHelper.ApplyBackdropTheme(AppServices.Settings.Current.BackdropType, ThemeHelper.GetEffectiveElementTheme());
            RefreshFlyoutTheming();
        }
        if (AppServices.Settings.Current.BackdropType == AppThemeBackdrop.Lumen)
        {
            // Re-sync once RootGrid bounds and RasterizationScale have settled on the first frame.
            SyncLumenDesktopBackdrop();
        }
        if (App.Services != null)
        {
            try
            {
                var memDiag = AppServices.MemoryDiagnostics;
                memDiag.RegisterProvider("ImageBindCache", ImageBindHelper.GetMemoryStats);
                memDiag.RegisterProvider("MfThumbExtractor", MediaFoundationThumbnailExtractor.GetMemoryStats);
                memDiag.Start();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_isCleanedUp) return;
            try
            {
                HardwareDetectionService.EnsurePackagedGpuPreferenceSynced();
                var dev = LumenGraphicsDeviceProvider.GetDevice();
                var adapter = HardwareDetectionService.DetectActiveCanvasDeviceGpu(dev);
                var profile = Services.Display.LumenVideoFrameService.Instance.ActiveGpuProfile;
                var winPref = HardwareDetectionService.GetCurrentWindowsGpuPreference();
                Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[LumenPerf.Gpu] adapter='{adapter?.Description ?? "unknown"}' vramMB={adapter?.DedicatedVideoMemoryMB ?? 0} iGpu={adapter?.IsLowVramOrIntegrated ?? false} sw={adapter?.IsSoftwareAdapter ?? false} luid=0x{adapter?.AdapterLuid ?? 0:X} customDiscrete={LumenGraphicsDeviceProvider.IsUsingDiscreteCustomDevice} tier={profile.Tier} crossAdapter={profile.IsCrossAdapterCopy} maxSampler={profile.MaxSamplerOffsetCap} winPref={winPref}");
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        });
        SyncTransportBar();
        UpdateTransportBarVisibility();
        try
        {
            AppServices.Navigation.Initialize(RootNavigationView, ContentFrame);
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        if (PlaybackInfoBadge != null)
        {
            PlaybackInfoBadge.Visibility = ((!_playback.IsPlaying) ? Visibility.Collapsed : Visibility.Visible);
        }
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_isCleanedUp)
            {
                EnsureVideoHoverPreviewControl();
            }
        });
    }

    public void ShowUpdateNotification(AppUpdateInfo info)
    {
        if (info == null || _isShowingUpdateNotification)
        {
            return;
        }
        _isShowingUpdateNotification = true;
        try
        {
            _updateDownloadUri = info.DownloadUri;
            if (UpdateInfoBadge != null)
            {
                UpdateInfoBadge.Visibility = Visibility.Visible;
                if (SettingsNavItem != null)
                {
                    ToolTipService.SetToolTip(SettingsNavItem, $"Update available: v{info.LatestVersion} (currently v{info.CurrentVersion})");
                    AutomationProperties.SetName(SettingsNavItem, "Settings, 1 notification");
                }
            }
            SetAppBadgeGlyph();
        }
        finally
        {
            _isShowingUpdateNotification = false;
        }
    }

    public void ClearUpdateNotification()
    {
        if (UpdateInfoBadge != null)
        {
            UpdateInfoBadge.Visibility = Visibility.Collapsed;
            if (SettingsNavItem != null)
            {
                ToolTipService.SetToolTip(SettingsNavItem, null);
                AutomationProperties.SetName(SettingsNavItem, "Settings");
            }
        }
        ClearAppBadge();
    }

    private static bool _hasActiveAppBadge;

    private void SetAppBadgeGlyph()
    {
        if (!_isBadgeNotificationSupported)
        {
            return;
        }
        try
        {
            BadgeNotificationManager current = BadgeNotificationManager.Current;
            if (current != null)
            {
                current.SetBadgeAsGlyph(BadgeNotificationGlyph.Activity);
                _hasActiveAppBadge = true;
            }
            else
            {
                _isBadgeNotificationSupported = false;
            }
        }
        catch (UnauthorizedAccessException)
        {
            _isBadgeNotificationSupported = false;
        }
        catch (Exception)
        {
            _isBadgeNotificationSupported = false;
        }
    }

    private void ClearAppBadge()
    {
        if (!_isBadgeNotificationSupported || !_hasActiveAppBadge)
        {
            return;
        }
        _hasActiveAppBadge = false;
        try
        {
            BadgeNotificationManager current = BadgeNotificationManager.Current;
            if (current != null)
            {
                current.ClearBadge();
            }
            else
            {
                _isBadgeNotificationSupported = false;
            }
        }
        catch (UnauthorizedAccessException)
        {
            _isBadgeNotificationSupported = false;
        }
        catch (Exception)
        {
            _isBadgeNotificationSupported = false;
        }
    }









    private Flyout CreateQueueFlyout()
    {
        if ((object)_queuePanel == null)
        {
            _queuePanel = new QueuePanel();
        }
        ElementTheme effectiveElementTheme = ThemeHelper.GetEffectiveElementTheme();
        _queuePanel.RequestedTheme = effectiveElementTheme;
        Flyout flyout = new Flyout
        {
            Content = _queuePanel,
            Placement = FlyoutPlacementMode.TopEdgeAlignedRight
        };
        FlyoutHelper.SetFollowBackdrop(flyout, value: true);
        flyout.Opening += (object? s, object e) =>
        {
            if (s is Flyout flyout2)
            {
                ThemeHelper.ApplySystemBackdropToFlyout(flyout2);
                ThemeHelper.UpdateFlyoutPresenterInstance(flyout2);
            }
        };
        flyout.Opened += (object? s, object e) =>
        {
            if (s is Flyout flyout2)
            {
                ThemeHelper.UpdateFlyoutPresenterInstance(flyout2);
            }
        };
        AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
        Brush flyoutPresenterBackground = ThemeHelper.GetFlyoutPresenterBackground(backdropType, effectiveElementTheme);
        Brush flyoutBorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdropType, effectiveElementTheme);
        Style style = new Style(typeof(FlyoutPresenter));
        if (ThemeResourceHelper.TryGetResource<Style>("DefaultFlyoutPresenterStyle", out Style resource))
        {
            style.BasedOn = resource;
        }
        else
        {
            Application current = Application.Current;
            object value = default;
            if ((object)current != null && current.Resources?.TryGetValue("DefaultFlyoutPresenterStyle", out value) == true && value is Style basedOn)
            {
                style.BasedOn = basedOn;
            }
        }
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, effectiveElementTheme));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16.0)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, flyoutPresenterBackground));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, flyoutBorderBrush));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1.0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8.0)));
        flyout.FlyoutPresenterStyle = style;
        return flyout;
    }































    public void ClearSearchSuggestions()
    {
        try
        {
            if (AppSearchBox != null)
            {
                AppSearchBox.ItemsSource = null;
                AppSearchBox.IsSuggestionListOpen = false;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ShowRecentSearchSuggestions(AutoSuggestBox sender)
    {
        if (_isLocked)
        {
            sender.ItemsSource = null;
            return;
        }
        var recent = Services.Search.SearchHistoryService.GetRecentQueries();
        if (recent.Count == 0)
        {
            sender.ItemsSource = null;
            return;
        }
        var items = new List<Services.Search.SearchResult>(recent.Count + 1);
        foreach (string q in recent)
        {
            items.Add(new Services.Search.SearchResult
            {
                Title = $"\u23F2  {q}",
                Subtitle = "Recent search",
                Category = "Recent Searches",
                Tag = "recent_search:" + q
            });
        }
        items.Add(new Services.Search.SearchResult
        {
            Title = "Clear recent searches",
            Subtitle = "Remove saved search queries",
            Category = "Recent Searches",
            Tag = "clear_search_history"
        });
        sender.ItemsSource = items;
        sender.IsSuggestionListOpen = true;
    }

    private void OnSearchBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox box && string.IsNullOrWhiteSpace(box.Text))
        {
            ShowRecentSearchSuggestions(box);
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        try
        {
            if (_isLocked)
            {
                sender.ItemsSource = null;
                return;
            }
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            if (string.IsNullOrWhiteSpace(sender.Text))
            {
                ShowRecentSearchSuggestions(sender);
                return;
            }
            sender.ItemsSource = _searchController.BuildSuggestions(
                sender.Text,
                AppServices.Settings.Current.AiSemanticSearchEnabled,
                MediaLibraryService.AllTracks,
                MediaLibraryService.Playlists);
        }
        catch (Exception)
        {
        }
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try
        {
            if (_isLocked) return;

            if (args.ChosenSuggestion is Services.Search.SearchResult chosen)
            {
                if (chosen.Tag == "clear_search_history")
                {
                    Services.Search.SearchHistoryService.ClearHistory();
                    sender.ItemsSource = null;
                    sender.Text = string.Empty;
                    return;
                }
                if (chosen.Tag != null && chosen.Tag.StartsWith("recent_search:", StringComparison.Ordinal))
                {
                    string recentQuery = chosen.Tag.Substring("recent_search:".Length);
                    Services.Search.SearchHistoryService.RecordQuery(recentQuery);
                    sender.Text = recentQuery;
                    var suggestions = _searchController.BuildSuggestions(
                        recentQuery,
                        AppServices.Settings.Current.AiSemanticSearchEnabled,
                        MediaLibraryService.AllTracks,
                        MediaLibraryService.Playlists);
                    if (suggestions != null && suggestions.Count > 0)
                    {
                        sender.ItemsSource = suggestions;
                        sender.IsSuggestionListOpen = true;
                        return;
                    }
                    var fallbackAction = _searchController.ResolveSubmission(recentQuery, null, MediaLibraryService.AllTracks);
                    if (fallbackAction.ActionType == SearchActionType.PlayTrack && fallbackAction.Track != null)
                    {
                        _playback.PlayTrack(fallbackAction.Track);
                        NavigateForTrack(fallbackAction.Track);
                        sender.Text = string.Empty;
                    }
                    return;
                }
            }

            var action = _searchController.ResolveSubmission(args.QueryText, args.ChosenSuggestion, MediaLibraryService.AllTracks);
            string? queryToRecord = action.ActionType switch
            {
                SearchActionType.AiSearch => action.Query,
                SearchActionType.PlayTrack => string.IsNullOrWhiteSpace(args.QueryText) ? action.Track?.Title : args.QueryText,
                _ => args.QueryText
            };
            Services.Search.SearchHistoryService.RecordQuery(queryToRecord);

            switch (action.ActionType)
            {
                case SearchActionType.AiSearch:
                    if (!string.IsNullOrWhiteSpace(action.Query))
                    {
                        if (ContentFrame?.Content is VideoPage activeVideoPage)
                        {
                            activeVideoPage.ApplyAiSearchQuery(action.Query);
                        }
                        else if (MediaLibraryService.AudioTracks.Count == 0 && MediaLibraryService.VideoTracks.Count > 0)
                        {
                            NavigateTo(typeof(VideoPage), action.Query, isRootNavSwitch: true);
                        }
                        else
                        {
                            NavigateTo(typeof(MusicLibraryPage), action.Query, isRootNavSwitch: true);
                        }
                    }
                    break;
                case SearchActionType.PlayTrack when action.Track != null:
                    _playback.PlayTrack(action.Track);
                    NavigateForTrack(action.Track);
                    break;
                case SearchActionType.SelectNavTag:
                    NavigateToTag(action.Tag);
                    break;
            }
            sender.Text = string.Empty;
        }
        catch (Exception)
        {
        }
    }

    private void OnSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SearchResult searchResult)
        {
            if (searchResult.Tag == "clear_search_history")
            {
                sender.Text = string.Empty;
            }
            else if (searchResult.Tag != null && searchResult.Tag.StartsWith("recent_search:", StringComparison.Ordinal))
            {
                sender.Text = searchResult.Tag.Substring("recent_search:".Length);
            }
            else
            {
                sender.Text = searchResult.Title;
            }
        }
    }

    private void HandleSearchResult(SearchResult result)
    {
        if (result.Tag != null && result.Tag.StartsWith("ai_search:"))
        {
            string parameter = result.Tag.Substring("ai_search:".Length);
            NavigateTo(typeof(MusicLibraryPage), parameter, isRootNavSwitch: true);
            return;
        }
        if (result.Track != null)
        {
            _playback.PlayTrack(result.Track);
            NavigateForTrack(result.Track);
            return;
        }
        NavigateToTag(result.Tag);
    }

    private void NavigateToTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return;
        switch (tag)
        {
            case "home":
                NavigateToHome();
                break;
            case "music":
                NavigateToMusicLibrary();
                break;
            case "videos":
                NavigateToVideos();
                break;
            case "playlists":
                NavigateToPlaylists();
                break;
            case "nowPlaying":
                NavigateToNowPlaying();
                break;
            case "settings":
                NavigateToSettingsPage();
                break;
            case "streamMusic":
                NavigateToStreamingOption(typeof(StreamingMusicPage));
                break;
            case "streamMovies":
                NavigateToStreamingOption(typeof(StreamingMoviesPage));
                break;
            case "streamTvShows":
                NavigateToStreamingOption(typeof(StreamingTvShowsPage));
                break;
            case "streamYouTube":
                NavigateToStreamingOption(typeof(StreamingYouTubePage));
                break;
            case "streamTwitch":
                NavigateToStreamingOption(typeof(StreamingTwitchPage));
                break;
            case "streamNetflix":
                NavigateToStreamingOption(typeof(StreamingNetflixPage));
                break;
            case "streamPrimeVideo":
                NavigateToStreamingOption(typeof(StreamingPrimeVideoPage));
                break;
            case "streamSports":
                NavigateToStreamingOption(typeof(StreamingSportsPage));
                break;
            case "lumex":
                NavigateToLumex();
                break;
        }
        _isNavigating = true;
        try
        {
            if (tag == "settings")
            {
                SafeSetSelectedItem(SettingsNavItem);
            }
            else
            {
                NavigationViewItem navigationViewItem = FindNavItem(tag);
                if (navigationViewItem != null)
                {
                    SafeSetSelectedItem(navigationViewItem);
                }
            }
        }
        finally
        {
            _isNavigating = false;
        }
    }















    private void OnVideoPlayerHostLayoutChanged(object? sender, EventArgs e)
    {
        if (_isFullscreenTransitioning || _isNavigating || _isPresenterSwitching || _isHostLayoutPending)
        {
            return;
        }
        _isHostLayoutPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            _isHostLayoutPending = false;
            if (!_isFullscreenTransitioning && !_isNavigating && !_isPresenterSwitching)
            {
                SyncFloatingVideoPlayer(force: true);
            }
        });
    }


    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        StartupProfiler.Mark("OnWindowLoaded");
        AnimateWindowEntrance();
        UpdateTitleBarLayout();
        UpdateTransportBarVisibility();
        UpdateTransportBarHeightSpacing();
        StartupProfiler.Mark("Loaded.Chrome");
        if (TransportControls != null)
        {
            TransportControls.SizeChanged += (s, ev) => UpdateTransportBarHeightSpacing();
            if (TransportControls.MiniPlayerHost != null)
            {
                TransportControls.MiniPlayerHost.SizeChanged += (_, _) =>
                {
                    if (_playback?.IsVideoPlayerActive == true &&
                        ActiveVideoStagePage == null &&
                        !IsFullscreenVideoActive)
                    {
                        SyncFloatingVideoPlayer(force: true);
                    }
                };
            }
        }
        try
        {
            var lumexTelemetry = AppServices.LumexTelemetryViewModel;
            lumexTelemetry.PropertyChanged -= OnLumexTelemetryBannerChanged;
            lumexTelemetry.PropertyChanged += OnLumexTelemetryBannerChanged;
            var lumexMesh = AppServices.LumexMesh;
            lumexMesh.MeshStateChanged -= OnLumexMeshBadgeChanged;
            lumexMesh.MeshStateChanged += OnLumexMeshBadgeChanged;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            if (ContentFrame?.Content is Pages.HomePage homePage)
            {
                homePage.FocusPrimaryOpenFilesButton();
            }
            else
            {
                RootGrid.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        if (AppSearchBox != null && RootNavigationView != null)
        {
            AppSearchBox.Visibility = ((!RootNavigationView.IsPaneOpen) ? Visibility.Collapsed : Visibility.Visible);
        }
        if (AppServices.Settings.Current.EnableAppLock)
        {
            LockApp();
        }
        HookStreamingNavItemHitHandlers();
        UpdateCollapsedRailSearchVisibility();
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowGlobalPointerPressed), handledEventsToo: true);
        StartupProfiler.Mark("Loaded.End");
    }

    private void OnWindowGlobalPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isLocked) return;
        if (!(VideoHoverPreview != null) || VideoHoverPreview.Visibility != Visibility.Visible || VideoHoverPreview.IsExpanded || VideoHoverPreview.IsFlyoutOpen || VideoHoverPreview.IsElementInsideHost(e.OriginalSource as DependencyObject))
        {
            return;
        }
        try
        {
            Point position = e.GetCurrentPoint(RootGrid).Position;
            if (!VideoHoverPreview.IsPointOverCard(position))
            {
                VideoHoverPreview.DismissPreview();
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }






    private void RestoreWindowBounds()
    {
        try
        {
            _isRestoringBounds = true;
            _saveBoundsTimer?.Stop();
            WindowBoundsPersistenceService.RestoreWindowBounds(
                AppWindow,
                WindowNative.GetWindowHandle(this),
                AppServices.Settings.Current,
                static hwnd =>
                {
                    uint pvAttribute = 0u;
                    DwmSetWindowAttribute(hwnd, 33u, ref pvAttribute, 4u);
                });
        }
        finally
        {
            _isRestoringBounds = false;
        }
    }

    private void AnimateWindowEntrance()
    {
        if (!AppServices.Settings.Current.ReduceMotion)
        {
            Visual elementVisual = ElementCompositionPreview.GetElementVisual(RootGrid);
            Compositor compositor = elementVisual?.Compositor;
            if (!(elementVisual == null) && !(compositor == null))
            {
                elementVisual.Opacity = 0.5f;
                ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
                scalarKeyFrameAnimation.InsertKeyFrame(0f, 0.5f);
                scalarKeyFrameAnimation.InsertKeyFrame(1f, 1f);
                scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(150L);
                elementVisual.StartAnimation("Opacity", scalarKeyFrameAnimation);
            }
        }
    }

    private bool _bypassLumexClosePrompt;
    private bool _isLumexClosePromptOpen;

    private void OnLumexTelemetryBannerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.IsWarningBannerVisible) or
            nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.WarningBannerText) or
            nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.CanSwitchToVariableQuality))
        {
            var dq = DispatcherQueue;
            if (dq == null) return;
            void ApplyBannerState()
            {
                if (LumexWarningInfoBar == null) return;
                var vm = AppServices.LumexTelemetryViewModel;
                LumexWarningInfoBar.Message = vm.WarningBannerText;
                LumexWarningInfoBar.IsOpen = vm.IsWarningBannerVisible && vm.IsStreamingRemote;
                if (LumexSwitchVariableButton != null)
                {
                    LumexSwitchVariableButton.Visibility = vm.CanSwitchToVariableQuality ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            if (dq.HasThreadAccess) ApplyBannerState();
            else dq.TryEnqueue(ApplyBannerState);
        }
    }

    private void OnLumexMeshBadgeChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (LumexActivePeersBadge == null) return;
            int online = AppServices.LumexMesh.ActiveOnlinePeerCount;
            LumexActivePeersBadge.Value = online;
            LumexActivePeersBadge.Visibility = online > 0 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private async void OnLumexSwitchVariableClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (LumexWarningInfoBar != null) LumexWarningInfoBar.IsOpen = false;
            await AppServices.LumexTelemetryViewModel.SwitchToVariableFallbackCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Lumex] Failed switching to variable fallback: {ex.Message}");
        }
    }

    private async Task PromptCloseWithActivePeersAsync()
    {
        if (_isLumexClosePromptOpen) return;
        _isLumexClosePromptOpen = true;
        try
        {
            int peerCount = AppServices.LumexMesh.ActiveOnlinePeerCount;
            int streamCount = AppServices.LumexMesh.Host.GetActiveViewers().Count + (AppServices.LumexMesh.Viewer.ActiveSessionId != Guid.Empty ? 1 : 0);
            string detail = streamCount > 0
                ? $"There are currently {streamCount} active Lumex stream(s) and {peerCount} connected peer(s). Closing Lumiere will disconnect all peers."
                : $"Lumex currently has {peerCount} connected peer(s). Closing Lumiere will end your shared pool availability.";

            bool confirmed = await AppServices.Dialogs.ShowConfirmationAsync(
                "Active Lumex Peer Connections",
                detail,
                "Disconnect & Exit",
                "Keep Running",
                Content?.XamlRoot);

            if (!confirmed) return;

            await AppServices.LumexMesh.ShutdownAsync(TimeSpan.FromMilliseconds(350));
            _bypassLumexClosePrompt = true;
            AnimateWindowExitAndClose();
        }
        finally
        {
            _isLumexClosePromptOpen = false;
        }
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isCloseFinalized)
        {
            return;
        }
        if (!_bypassLumexClosePrompt)
        {
            try
            {
                if (AppServices.LumexMesh.HasActiveConnectionsOrStreams)
                {
                    args.Cancel = true;
                    _ = PromptCloseWithActivePeersAsync();
                    return;
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
        // Cancel synchronous AppWindow destruction inside WM_CLOSE/AppWindow.Closing so
        // Microsoft.UI.Windowing.Core unwinds cleanly before DispatcherQueue shutdown runs
        // (avoids CoreMessagingXP.dll 0xC000027B re-entrancy crashes on window close).
        args.Cancel = true;
        BeginDeferredShutdown();
    }

    private void CleanupBeforeClose()
    {
        if (_isCleanedUp)
        {
            return;
        }
        _isCleanedUp = true;
        try
        {
            AppServices.Settings?.SaveImmediate();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppServices.HdrPipeline.ResetContentState();
            AppServices.HdrPipeline.WaitForPendingBrightnessRestore(TimeSpan.FromMilliseconds(800L));
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            VideoHoverPreviewControl?.ClosePreview();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            App.CancelBackgroundTasks();
            MediaLibraryService.CancelScanning();
            _playback.Session.CancelThumbnailPrefetch();
            AppServices.LumexTelemetryViewModel.PropertyChanged -= OnLumexTelemetryBannerChanged;
            AppServices.LumexMesh.MeshStateChanged -= OnLumexMeshBadgeChanged;
            AppServices.LumexMesh.ShutdownAsync(TimeSpan.FromMilliseconds(350)).GetAwaiter().GetResult();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            Task.Run(() =>
            {
                AppleTvLifecycleService.Instance.FlushLifecycleOnExit();
            });
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        RestoreRowDefinitions();
        SetCursorVisibility(visible: true);
        _positionTimer.Stop();
        _videoControlsTimer.Stop();
        _miniPlayerInteractionTimer.Stop();
        _saveBoundsTimer?.Stop();
        _saveBoundsTimer = null;
        _edgeSeekFeedbackTimer?.Stop();
        _edgeSeekFeedbackTimer = null;
        StopToastTimers();
        _resizePerformanceTimer?.Stop();
        _resizePerformanceTimer = null;
        _navPaneResponsivenessTimer?.Stop();
        _navPaneResponsivenessTimer = null;
        _positionTimer.Tick -= OnPositionTimerTick;
        _videoControlsTimer.Tick -= OnVideoControlsTimerTick;
        _miniPlayerInteractionTimer.Tick -= OnMiniPlayerInteractionTimerTick;
        _playback.PropertyChanged -= OnPlaybackPropertyChanged;
        _playback.PlaybackInitiated -= OnPlaybackInitiated;
        if (_settingsChangedHandler != null)
        {
            if (AppServices.Settings is { } settingsService)
            {
                settingsService.SettingsChanged -= _settingsChangedHandler;
            }
            _settingsChangedHandler = null;
        }
        try
        {
            AppServices.DisplayManager.AdvancedColorInfoChanged -= OnAdvancedColorInfoChanged;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            if (AppServices.PlaybackViewModel.Session is Services.PlaybackSession concreteSession)
            {
                concreteSession.MediaPlayerRecycled -= OnMediaPlayerRecycled;
            }
            if (_hookedFullscreenOpenedPlayer != null)
            {
                _hookedFullscreenOpenedPlayer.MediaOpened -= OnFullscreenMediaOpened;
                _hookedFullscreenOpenedPlayer = null;
            }
            else
            {
                AppServices.PlaybackViewModel.Session.MediaPlayer.MediaOpened -= OnFullscreenMediaOpened;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            Activated -= OnWindowActivated;
            if (_subclassHwnd != IntPtr.Zero && _subclassProc != null)
            {
                RemoveWindowSubclass(_subclassHwnd, _subclassProc, 1001u);
                _subclassProc = null;
                _subclassHwnd = IntPtr.Zero;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppWindow.Closing -= OnWindowClosing;
            AppWindow.Changed -= OnAppWindowChanged;
            Closed -= OnWindowClosed;
            if (RootGrid != null)
            {
                RootGrid.SizeChanged -= RootGrid_SizeChanged;
                RootGrid.PreviewKeyDown -= OnMainWindowKeyDown;
            }
            if (_menuItemsLayoutHooked)
            {
                if (_menuItemsScrollViewer != null)
                {
                    _menuItemsScrollViewer.SizeChanged -= OnMenuItemsLayoutChanged;
                }
                if (_menuItemsHost != null)
                {
                    _menuItemsHost.SizeChanged -= OnMenuItemsLayoutChanged;
                }
                _menuItemsLayoutHooked = false;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            if (GlobalVideoPlayer != null)
            {
                GlobalVideoPlayer.SizeChanged -= OnGlobalVideoPlayerSizeChanged;
                GlobalVideoPlayer.Loaded -= OnGlobalVideoPlayerLoaded;
            }
            _lumenBrushRefreshTimer?.Stop();
            _lumenUiCaptureSettleTimer?.Stop();
            LumenVideoFrameService.Instance.ParametersChangedDetailed -= OnLumenParametersChanged;
            _frameServerPresenter?.Dispose();
            _frameServerPresenter = null;
            _modeSwitchCoordinator?.AdvanceGeneration();
            SetSwitchingControlsIndicatorVisible(false);
            Interlocked.Increment(ref _transitionFreezeGeneration);
            DisposeTransitionFreezeResources(detachCanvas: true);
            if (_transitionFreezeCanvas != null)
            {
                _transitionFreezeCanvas.Draw -= OnTransitionFreezeCanvasDraw;
                _transitionFreezeCanvas.RemoveFromVisualTree();
                _transitionFreezeCanvas = null;
            }
            LumenVideoFrameService.Instance.DisposeUiFrameOnUiThread();
            DisposeLumenBackgroundCanvas();
            LumenDesktopBackdropService.Instance.Deactivate();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            LumiereMediaPlayer.Pages.StreamingTwitchPage.CloseActivePipWindow();
            LumiereMediaPlayer.Pages.StreamingYouTubePage.CloseActivePipWindow();
            if (ContentFrame?.Content is LumiereMediaPlayer.Pages.StreamingYouTubePage ytPage)
            {
                ytPage.DisposeForShutdown();
            }
            else if (ContentFrame?.Content is LumiereMediaPlayer.Pages.StreamingTwitchPage twPage)
            {
                twPage.DisposeForShutdown();
            }
            AppIconHelper.ClearIconHandles(keepActive: false);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _targetOpacities.Clear();
        AppServices.Playback.Dispose();
        App.ClearWindowReferences();
    }

    private void AnimateWindowExitAndClose()
    {
        BeginDeferredShutdown();
    }

    private void BeginDeferredShutdown()
    {
        if (_isCloseFinalized)
        {
            return;
        }
        _isCloseFinalized = true;
        _saveBoundsTimer?.Stop();
        SaveWindowBounds();
        _isClosingAnimated = true;
        try
        {
            if (_subclassHwnd != IntPtr.Zero)
            {
                ShowWindow(_subclassHwnd, 0);
            }
            AppWindow?.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        LumiereDiagnosticsLogger.Log("[MainWindow] Deferred clean shutdown scheduled.");
        Services.Display.LumenVideoFrameService.Instance.BeginShutdown();
        if (DispatcherQueue != null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                CleanupBeforeClose();
                ScheduleSwiftProcessExit();
            });
        }
        else
        {
            CleanupBeforeClose();
            ScheduleSwiftProcessExit();
        }
    }

    private void ScheduleSwiftProcessExit()
    {
        if (Interlocked.Exchange(ref _exitScheduled, 1) == 0)
        {
            App.TerminateProcessCleanly();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        try
        {
            DisposeLumenBackgroundCanvas();
            LumenDesktopBackdropService.Instance.Deactivate();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            LumiereMediaPlayer.Pages.StreamingTwitchPage.CloseActivePipWindow();
            AppIconHelper.ClearIconHandles(keepActive: false);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        ScheduleSwiftProcessExit();
    }









    internal void ReparentGlobalVideoPlayer(Panel targetPanel, int insertIndex = -1)
    {
        _videoSurfaceController.Reparent(GlobalVideoPlayer, targetPanel, insertIndex);
    }

    private bool _isVideoBackClickInProgress;

    private async void OnVideoBackButtonClick(object sender, RoutedEventArgs e)
    {
        if (_isVideoBackClickInProgress) return;
        _isVideoBackClickInProgress = true;
        try
        {
            TvEpisodeQueueOverlay?.Hide();
            if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen)
            {
                return;
            }
            if (Environment.TickCount64 - _lastFullscreenTransitionTicks < FullscreenToggleCooldownMs)
            {
                return;
            }
            AppWindow appWindow = AppWindow;
            bool isFullscreen = _isStreamingFullScreen ||
                                ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) ||
                                _expectedPresenterKind == AppWindowPresenterKind.FullScreen ||
                                CurrentPresentationMode == PresentationMode.Fullscreen ||
                                IsFullscreenVideoActive ||
                                (FullscreenVideoContainer != null && FullscreenVideoContainer.Visibility == Visibility.Visible);
            if (isFullscreen)
            {
                await SetFullScreenModeAsync(isFullScreen: false);
            }
            else
            {
                NavigateBack();
            }
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[OnVideoBackButtonClick] Handled exception during transition: {ex.Message}");
        }
        finally
        {
            _isVideoBackClickInProgress = false;
        }
    }

    private void OnVideoBackButtonPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerEntered(sender, e);
        if (VideoBackAnimatedIcon != null)
        {
            AnimatedIcon.SetState(VideoBackAnimatedIcon, "PointerOver");
        }
    }

    private void OnVideoBackButtonPointerExited(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerExited(sender, e);
        if (VideoBackAnimatedIcon != null)
        {
            AnimatedIcon.SetState(VideoBackAnimatedIcon, "Normal");
        }
    }

    private void OnFullscreenBackButtonPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerEntered(sender, e);
        if (FullscreenBackAnimatedIcon != null)
        {
            AnimatedIcon.SetState(FullscreenBackAnimatedIcon, "PointerOver");
        }
        if (FullscreenBackButton != null)
        {
            bool isLumen = IsFullscreenLumenEnabled;
            FullscreenBackButton.Background = isLumen
                ? new SolidColorBrush(Colors.Transparent)
                : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            FullscreenBackButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButton.BorderThickness = new Thickness(0.0);
        }
    }

    private void OnFullscreenBackButtonPointerExited(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerExited(sender, e);
        if (FullscreenBackAnimatedIcon != null)
        {
            AnimatedIcon.SetState(FullscreenBackAnimatedIcon, "Normal");
        }
        if (FullscreenBackButton != null)
        {
            FullscreenBackButton.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButton.BorderThickness = new Thickness(0.0);
        }
    }

    private void OnFullscreenSchemeButtonPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerEntered(sender, e);
        if (FullscreenSchemeButton != null)
        {
            bool isLumen = IsFullscreenLumenEnabled;
            FullscreenSchemeButton.Background = isLumen
                ? new SolidColorBrush(Colors.Transparent)
                : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            FullscreenSchemeButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButton.BorderThickness = new Thickness(0.0);
        }
    }

    private void OnFullscreenSchemeButtonPointerExited(object sender, PointerRoutedEventArgs e)
    {
        OnControlsPointerExited(sender, e);
        if (FullscreenSchemeButton != null)
        {
            FullscreenSchemeButton.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButton.BorderThickness = new Thickness(0.0);
        }
    }

    private void OnFullscreenSchemeFlyoutOpening(object? sender, object e)
    {
        _videoControlsTimer.Stop();
        FullscreenSchemeSwitcher?.SyncSelectionVisuals();
        ApplyFullscreenSchemeFlyoutTheming();
    }

    private void OnFullscreenSchemeFlyoutOpened(object? sender, object e)
    {
        _videoControlsTimer.Stop();
        FullscreenSchemeSwitcher?.SyncSelectionVisuals();
        ApplyFullscreenSchemeFlyoutTheming();
        ThemeHelper.ProcessFullscreenPopups();
        RefreshFullscreenOverlayGlassActivity();
    }

    private void OnFullscreenSchemeFlyoutClosed(object? sender, object e)
    {
        if (IsFullscreenVideoActive)
        {
            _videoControlsTimer.Stop();
            _videoControlsTimer.Start();
        }
        RefreshFullscreenOverlayGlassActivity();
    }

    private void ApplyFullscreenSchemeFlyoutTheming()
    {
        if (FullscreenSchemeFlyout == null) return;
        ThemeHelper.ApplySystemBackdropToFlyout(FullscreenSchemeFlyout);
        ThemeHelper.UpdateFlyoutPresenterInstance(FullscreenSchemeFlyout);
        if (!FullscreenSchemeFlyout.IsOpen)
        {
            var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;
            var thickness = ThemeHelper.GetFullscreenControlsBorderThickness();
            try
            {
                var style = new Style(typeof(FlyoutPresenter));
                if (Application.Current?.Resources.TryGetValue("FullscreenFlyoutPresenterStyle", out var baseObj) == true &&
                    baseObj is Style fsBase)
                {
                    style.BasedOn = fsBase;
                }
                style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, ElementTheme.Dark));
                style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(14, 12, 14, 12)));
                style.Setters.Add(new Setter(Control.BackgroundProperty, ThemeHelper.CreateFullscreenFlyoutBackgroundBrush()));
                style.Setters.Add(new Setter(Control.BorderBrushProperty, ThemeHelper.GetFullscreenControlsBorderBrush()));
                style.Setters.Add(new Setter(Control.BorderThicknessProperty, thickness));
                double schemeFlyoutRadius = (IsFullscreenVideoActive && ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen)
                    ? ThemeHelper.FullscreenLumenMenuCornerRadius
                    : 8.0;
                style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(schemeFlyoutRadius)));
                if (ThemeHelper.ShouldUsePopupDesktopAcrylic(backdrop, isFullscreenVideo: true))
                {
                    style.Setters.Add(new Setter(FlyoutHelper.MicaAutoBackdropProperty, true));
                }
                FullscreenSchemeFlyout.FlyoutPresenterStyle = style;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private NavigationViewItem? _hoveredNavItem;
    private bool _navRailPillsHooked;
    private bool _hasActiveNavPills;

    private bool ShouldRefreshNavPills() =>
        _hasActiveNavPills || AppServices.Settings.Current.BackdropType == AppThemeBackdrop.Lumen;

    private void OnSettingsNavItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // Hover animation removed per request: do not animate icon on hover
        if (sender is NavigationViewItem item)
        {
            _hoveredNavItem = item;
            if (ShouldRefreshNavPills())
            {
                UpdateNavigationRailItemPills();
            }
        }
    }

    private void OnSettingsNavItemPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (SettingsNavAnimatedIcon != null)
        {
            AnimatedIcon.SetState(SettingsNavAnimatedIcon, "Normal");
        }
        if (ReferenceEquals(_hoveredNavItem, sender))
        {
            _hoveredNavItem = null;
            if (ShouldRefreshNavPills())
            {
                UpdateNavigationRailItemPills();
            }
        }
    }

    private void OnNavItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // Hover animation removed per user request: no spin or bounce on hover.
        // Click animations and color fills remain active in OnNavItemPointerPressed.
        if (sender is NavigationViewItem item)
        {
            _hoveredNavItem = item;
            if (ShouldRefreshNavPills())
            {
                UpdateNavigationRailItemPills();
            }
        }
    }

    private void OnNavItemPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (ReferenceEquals(_hoveredNavItem, sender))
        {
            _hoveredNavItem = null;
            if (ShouldRefreshNavPills())
            {
                UpdateNavigationRailItemPills();
            }
        }
    }

    private void OnNavItemPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            if (!(sender is NavigationViewItem navigationViewItem))
            {
                return;
            }
            string? tag = navigationViewItem.Tag?.ToString();
            if (tag != null)
            {
                if (tag == "streaming" && !RootNavigationView.IsPaneOpen && NavigationService.IsStreamingSection(ContentFrame.CurrentSourcePageType, ContentFrame.Content))
                {
                    UpdateStreamingFlyoutSelection();
                }
                else
                {
                    UpdateNavIconsState(tag);
                }
            }
            if ((navigationViewItem.MenuItems.Count <= 0 || (!navigationViewItem.IsExpanded && !IsInsideChildNavItem(e.OriginalSource as DependencyObject, navigationViewItem))) && navigationViewItem.Icon is IconElement { RenderTransform: CompositeTransform renderTransform })
            {
                AnimateIconSpinAndBounce(renderTransform, fullSpin: true);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static bool IsInsideChildNavItem(DependencyObject? source, NavigationViewItem parentItem)
    {
        try
        {
            DependencyObject dependencyObject = source;
            while (dependencyObject != null && (object)dependencyObject != parentItem)
            {
                if (dependencyObject is NavigationViewItem navigationViewItem && (object)navigationViewItem != parentItem)
                {
                    return true;
                }
                dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    private void OnFlyoutItemPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            if (!(sender is Button { Content: Grid content }))
            {
                return;
            }
            foreach (UIElement child in content.Children)
            {
                if (child is IconElement { RenderTransform: CompositeTransform renderTransform })
                {
                    AnimateIconSpinAndBounce(renderTransform, fullSpin: true);
                    break;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void AnimateIconSpinAndBounce(CompositeTransform transform, bool fullSpin)
    {
        if (transform == null)
        {
            return;
        }
        if (!Helpers.ThemeHelper.IsAnimationEnabled)
        {
            transform.Rotation = 0.0;
            transform.ScaleX = 1.0;
            transform.ScaleY = 1.0;
            return;
        }
        try
        {
            Storyboard storyboard = new Storyboard();
            DoubleAnimationUsingKeyFrames doubleAnimationUsingKeyFrames = new DoubleAnimationUsingKeyFrames();
            try
            {
                Storyboard.SetTarget(doubleAnimationUsingKeyFrames, transform);
                Storyboard.SetTargetProperty(doubleAnimationUsingKeyFrames, "Rotation");
            }
            catch
            {
                return;
            }
            double value = (fullSpin ? 360.0 : 25.0);
            double value2 = (fullSpin ? 380.0 : 32.0);
            TimeSpan timeSpan = (fullSpin ? TimeSpan.FromMilliseconds(450L) : TimeSpan.FromMilliseconds(350L));
            doubleAnimationUsingKeyFrames.KeyFrames.Add(new DiscreteDoubleKeyFrame
            {
                KeyTime = TimeSpan.Zero,
                Value = 0.0
            });
            if (fullSpin)
            {
                doubleAnimationUsingKeyFrames.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(320L),
                    Value = value2,
                    EasingFunction = new CubicEase
                    {
                        EasingMode = EasingMode.EaseOut
                    }
                });
                doubleAnimationUsingKeyFrames.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = timeSpan,
                    Value = value,
                    EasingFunction = new BackEase
                    {
                        EasingMode = EasingMode.EaseOut,
                        Amplitude = 0.3
                    }
                });
            }
            else
            {
                doubleAnimationUsingKeyFrames.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(160L),
                    Value = value2,
                    EasingFunction = new CubicEase
                    {
                        EasingMode = EasingMode.EaseOut
                    }
                });
                doubleAnimationUsingKeyFrames.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = timeSpan,
                    Value = 0.0,
                    EasingFunction = new BackEase
                    {
                        EasingMode = EasingMode.EaseOut,
                        Amplitude = 0.5
                    }
                });
            }
            DoubleAnimationUsingKeyFrames doubleAnimationUsingKeyFrames2 = new DoubleAnimationUsingKeyFrames();
            DoubleAnimationUsingKeyFrames doubleAnimationUsingKeyFrames3 = new DoubleAnimationUsingKeyFrames();
            try
            {
                Storyboard.SetTarget(doubleAnimationUsingKeyFrames2, transform);
                Storyboard.SetTargetProperty(doubleAnimationUsingKeyFrames2, "ScaleX");
                Storyboard.SetTarget(doubleAnimationUsingKeyFrames3, transform);
                Storyboard.SetTargetProperty(doubleAnimationUsingKeyFrames3, "ScaleY");
            }
            catch
            {
                return;
            }
            double value3 = (fullSpin ? 1.25 : 1.15);
            TimeSpan timeSpan2 = (fullSpin ? TimeSpan.FromMilliseconds(400L) : TimeSpan.FromMilliseconds(320L));
            doubleAnimationUsingKeyFrames2.KeyFrames.Add(new DiscreteDoubleKeyFrame
            {
                KeyTime = TimeSpan.Zero,
                Value = 1.0
            });
            doubleAnimationUsingKeyFrames2.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(140L),
                Value = value3,
                EasingFunction = new CircleEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            });
            doubleAnimationUsingKeyFrames2.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = timeSpan2,
                Value = 1.0,
                EasingFunction = new BackEase
                {
                    EasingMode = EasingMode.EaseOut,
                    Amplitude = 0.4
                }
            });
            doubleAnimationUsingKeyFrames3.KeyFrames.Add(new DiscreteDoubleKeyFrame
            {
                KeyTime = TimeSpan.Zero,
                Value = 1.0
            });
            doubleAnimationUsingKeyFrames3.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = TimeSpan.FromMilliseconds(140L),
                Value = value3,
                EasingFunction = new CircleEase
                {
                    EasingMode = EasingMode.EaseOut
                }
            });
            doubleAnimationUsingKeyFrames3.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = timeSpan2,
                Value = 1.0,
                EasingFunction = new BackEase
                {
                    EasingMode = EasingMode.EaseOut,
                    Amplitude = 0.4
                }
            });
            storyboard.Children.Add(doubleAnimationUsingKeyFrames);
            storyboard.Children.Add(doubleAnimationUsingKeyFrames2);
            storyboard.Children.Add(doubleAnimationUsingKeyFrames3);
            storyboard.Completed += (object? s, object ev) =>
            {
                transform.Rotation = 0.0;
                transform.ScaleX = 1.0;
                transform.ScaleY = 1.0;
            };
            storyboard.Begin();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }







    public string? CurrentStreamingTargetId { get; set; }

    private bool IsSourceInsideOverlay(DependencyObject? source, Point? tapPointInRoot = null)
    {
        if (tapPointInRoot.HasValue && RootGrid != null && FullscreenMetadataOverlay != null && FullscreenMetadataOverlay.Visibility == Visibility.Visible)
        {
            try
            {
                Rect bounds = FullscreenMetadataOverlay.TransformToVisual(RootGrid)
                    .TransformBounds(new Rect(0, 0, FullscreenMetadataOverlay.ActualWidth, FullscreenMetadataOverlay.ActualHeight));
                if (bounds.Contains(tapPointInRoot.Value))
                {
                    return true;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        DependencyObject? curr = source;
        while (curr != null && curr != RootGrid)
        {
            if (curr == FullscreenMetadataOverlay || curr is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase || curr is ScrollViewer || curr is TransportBar)
            {
                return true;
            }
            try
            {
                curr = VisualTreeHelper.GetParent(curr);
            }
            catch
            {
                break;
            }
        }
        return false;
    }

    private void OnMetadataOverlayPointerPressed(object sender, PointerRoutedEventArgs e)
    {
    }

    private void OnMetadataOverlayTapped(object sender, TappedRoutedEventArgs e)
    {
    }

    private void OnMetadataOverlayDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
    }


    internal void OnFullscreenStreamingDetailsButtonClick(object sender, RoutedEventArgs e)
    {
        LumiereDiagnosticsLogger.Log($"[OnFullscreenStreamingDetailsButtonClick] Clicked! Tag='{(sender as FrameworkElement)?.Tag}', CurrentStreamingTargetId='{CurrentStreamingTargetId}'");
        string? target = CurrentStreamingTargetId ?? (sender as FrameworkElement)?.Tag as string;
        _ = NavigateToStreamingDetailsAsync(target);
    }






    private void StartPaneTransitionTracking(int durationMs = 400)
    {
        if (durationMs <= 0 || !IsVideoPlaybackActive || FloatingVideoContainer == null || FloatingVideoContainer.Visibility != Visibility.Visible)
        {
            return;
        }
        DateTime startTime = DateTime.UtcNow;
        DispatcherTimer timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(25L)
        };
        timer.Tick += (object? s, object e) =>
        {
            if ((DateTime.UtcNow - startTime).TotalMilliseconds >= (double)durationMs)
            {
                timer.Stop();
            }
            SyncFloatingVideoPlayer(force: true);
        };
        timer.Start();
    }

    internal void ApplyFactoryResetChrome(AppSettings settings)
    {
        var content = App.MainWindowContent;
        if (content == null || settings == null) return;

        AppIconHelper.RemoveShellShortcuts();
        ThemeHelper.ApplyTheme(content, settings.Theme);
        ThemeHelper.ApplyAccentColor(settings.AccentColor);
        AccessibilityHelper.Apply(settings);
        ApplyBackdrop(settings.BackdropType);
        _ = ApplyLumenRefractionPreferenceAsync(LumenVideoFrameService.IsVideoFrameServerNeededForVideo, refreshUiTheming: true);
        UpdateTheme();
        UpdateTransportBarVisibility();
        AppServices.PlaybackViewModel?.Session?.ApplyAudioEffects();
        try
        {
            var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
            if (player != null)
            {
                Windows.Media.Playback.MediaPlaybackItem? item = player.Source as Windows.Media.Playback.MediaPlaybackItem
                    ?? (player.Source as Windows.Media.Playback.MediaPlaybackList)?.CurrentItem;
                AppServices.HdrPipeline?.ConfigurePipeline(player, item);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }

        SetSoundEffectsEnabled(settings.EnableSoundEffects);
    }

    internal void SetSoundEffectsEnabled(bool enabled)
    {
        ElementSoundPlayer.State = enabled
            ? ElementSoundPlayerState.On
            : ElementSoundPlayerState.Off;
    }

    public void UpdateTheme()
    {
        AppThemeBackdrop activeBackdrop = AppServices.Settings.Current.BackdropType;
        bool isCinematicAdaptive = IsCinematicAdaptiveActive();
        bool isCinematicVideo = isCinematicAdaptive && IsVideoPlaybackActive;
        _lastCinemaModeState = isCinematicAdaptive ? IsVideoPlaybackActive : null;
        ElementTheme effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
        ElementTheme elementTheme = isCinematicVideo
            ? ElementTheme.Dark
            : effectiveTheme;

        // Strict Restore-Before-Apply: tear down Lumen-only chrome before WindowBackdropManager
        // snapshots or applies the target theme so switching themes never crosses over.
        Helpers.LumenAppTextStyler.RestoreAll();
        if (RootGrid != null)
        {
            RootGrid.RequestedTheme = elementTheme;
            ApplyActiveSurfaceStylingToSubtree(RootGrid, activeBackdrop, effectiveTheme);
        }
        if (ContentFrame?.Content is FrameworkElement activePage)
        {
            activePage.RequestedTheme = elementTheme;
            ApplyActiveSurfaceStylingToSubtree(activePage, activeBackdrop, effectiveTheme);
        }
        if (MiniPlayerGrid != null)
        {
            MiniPlayerGrid.RequestedTheme = elementTheme;
        }
        if (FullscreenMetadataOverlay != null)
        {
            FullscreenMetadataOverlay.RequestedTheme = IsFullscreenVideoActive ? ElementTheme.Dark : elementTheme;
        }
        _queueFlyout = null;
        if (_queuePanel != null)
        {
            _queuePanel.RequestedTheme = elementTheme;
        }
        UpdateWindowFrameTheme(elementTheme);
        ThemeHelper.ApplyBackdropTheme(activeBackdrop, effectiveTheme);
        ApplyFullscreenSpecularOverlays(IsFullscreenVideoActive);
        TransportControls?.RefreshTheme();
        VideoHoverPreview?.RefreshBackdropTheming();
        TvEpisodeQueueOverlay?.UpdateTheming();
        Controls.SelectionRibbon.RefreshAllSelectionRibbons();
        Helpers.ComboBoxHelper.RefreshAllComboBoxes();
        UpdateRootGridBackground();
        UpdateNavigationPaneTheming();
        UpdateNavIconsState();
        UpdateStreamingFlyoutSelection();
        UpdateMiniPlayerTheming(elementTheme);
        RefreshAllLumenOverlayChrome();
        RefreshFlyoutTheming();
        if (Helpers.ThemeChromePolicy.IsWindowedLumenChromeActive)
        {
            Helpers.LumenAppTextStyler.ApplyOrRestore(RootGrid, enable: true, isFullscreenSurface: false);
            Helpers.LumenAppTextStyler.HookScrollViewerRefresh(ContentFrame?.Content as DependencyObject);
        }
    }

    private static void ApplyActiveSurfaceStylingToSubtree(DependencyObject? target, AppThemeBackdrop backdropType, ElementTheme effectiveTheme) =>
        WindowBackdropManager.ApplyActiveSurfaceStyling(target, backdropType, effectiveTheme);

    private void UpdateMiniPlayerTheming(ElementTheme theme)
    {
        if (!(MiniPlayerGrid == null))
        {
            MiniPlayerGrid.RequestedTheme = theme;
            bool flag = ThemeHelper.ResolveIsLight(theme);
            if (MiniAudioHost != null && MiniAudioHost.Visibility == Visibility.Visible)
            {
                MiniPlayerGrid.Background = new SolidColorBrush(flag ? Color.FromArgb(byte.MaxValue, 248, 248, 252) : Color.FromArgb(byte.MaxValue, 12, 12, 14));
            }
            if (MiniAudioVignette != null)
            {
                MiniAudioVignette.Fill = new SolidColorBrush(flag ? Color.FromArgb(64, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Color.FromArgb(133, 0, 0, 0));
            }
            if (MiniAudioTrackTitle != null)
            {
                MiniAudioTrackTitle.Foreground = new SolidColorBrush(flag ? Color.FromArgb(byte.MaxValue, 18, 18, 18) : Colors.White);
            }
            if (MiniAudioArtistTitle != null)
            {
                MiniAudioArtistTitle.Foreground = new SolidColorBrush(flag ? Color.FromArgb(200, 70, 70, 74) : Color.FromArgb(176, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            }
        }
    }

    private void ApplyConfiguredTheme()
    {
        UpdateTheme();
    }



    private void UpdateWindowFrameTheme(ElementTheme theme)
    {
        try
        {
            nint windowHandle = WindowHelper.GetWindowHandle(this);
            if (windowHandle != IntPtr.Zero)
            {
                if (IsFullscreenPresenterOrExpected)
                {
                    ApplyFullscreenDwmAttributesOnly(isFullscreen: true);
                    return;
                }
                bool flag = !ThemeHelper.ResolveIsLight(theme);
                uint pvAttribute = (flag ? 1u : 0u);
                DwmSetWindowAttribute(windowHandle, 20u, ref pvAttribute, 4u);
                uint pvAttribute2 = 0u;
                DwmSetWindowAttribute(windowHandle, 33u, ref pvAttribute2, 4u);
                if (AppWindow?.TitleBar != null)
                {
                    Color color = (flag ? Colors.White : Colors.Black);
                    Color transparent = Colors.Transparent;
                    Color value = (flag ? Color.FromArgb(25, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Color.FromArgb(20, 0, 0, 0));
                    Color value2 = color;
                    Color value3 = (flag ? Color.FromArgb(40, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Color.FromArgb(35, 0, 0, 0));
                    Color value4 = color;
                    Color value5 = (flag ? Color.FromArgb(byte.MaxValue, 128, 128, 128) : Color.FromArgb(byte.MaxValue, 128, 128, 128));
                    AppWindow.TitleBar.ForegroundColor = color;
                    AppWindow.TitleBar.BackgroundColor = transparent;
                    AppWindow.TitleBar.ButtonForegroundColor = color;
                    AppWindow.TitleBar.ButtonBackgroundColor = transparent;
                    AppWindow.TitleBar.ButtonHoverForegroundColor = value2;
                    AppWindow.TitleBar.ButtonHoverBackgroundColor = value;
                    AppWindow.TitleBar.ButtonPressedForegroundColor = value4;
                    AppWindow.TitleBar.ButtonPressedBackgroundColor = value3;
                    AppWindow.TitleBar.ButtonInactiveForegroundColor = value5;
                    AppWindow.TitleBar.ButtonInactiveBackgroundColor = transparent;
                    AppWindow.TitleBar.InactiveForegroundColor = value5;
                    AppWindow.TitleBar.InactiveBackgroundColor = transparent;
                }
            }
        }
        catch (Exception)
        {
        }
    }


    private void UpdateMiniPlayer()
    {
        AppWindow appWindow = AppWindow;
        if (((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.CompactOverlay) && !_wasInPipMode && !TransportControls.IsInPipMode && _expectedPresenterKind != AppWindowPresenterKind.CompactOverlay)
        {
            return;
        }
        MediaItem currentTrack = _playback.CurrentTrack;
        if (currentTrack != null)
        {
            if (MiniTrackTitle != null)
            {
                MiniTrackTitle.Text = (string.IsNullOrWhiteSpace(currentTrack.Title) ? "Unknown Media" : currentTrack.Title);
            }
            if (MiniArtistTitle != null)
            {
                TextBlock miniArtistTitle = MiniArtistTitle;
                string text;
                if (string.IsNullOrWhiteSpace(currentTrack.Artist))
                {
                    text = (currentTrack.IsVideo ? "Video" : "Unknown Artist");
                }
                else
                {
                    text = currentTrack.Artist;
                }
                miniArtistTitle.Text = text;
            }
            if (currentTrack.IsVideo)
            {
                if (MiniVideoHost != null)
                {
                    MiniVideoHost.Visibility = Visibility.Visible;
                    if (GlobalVideoPlayer != null)
                    {
                        GlobalVideoPlayer.IsHitTestVisible = false;
                        if (GlobalVideoPlayer.Parent != MiniVideoHost)
                        {
                            if (GlobalVideoPlayer.Parent is Panel panel)
                            {
                                panel.Children.Remove(GlobalVideoPlayer);
                            }
                            else if (GlobalVideoPlayer.Parent is Border border)
                            {
                                border.Child = null;
                            }
                            else if (GlobalVideoPlayer.Parent is ContentControl contentControl)
                            {
                                contentControl.Content = null;
                            }
                            if (GlobalVideoPlayer.Parent == null && !MiniVideoHost.Children.Contains(GlobalVideoPlayer))
                            {
                                MiniVideoHost.Children.Add(GlobalVideoPlayer);
                            }
                        }
                        GlobalVideoPlayer.Width = double.NaN;
                        GlobalVideoPlayer.Height = double.NaN;
                        GlobalVideoPlayer.HorizontalAlignment = HorizontalAlignment.Stretch;
                        GlobalVideoPlayer.VerticalAlignment = VerticalAlignment.Stretch;
                        GlobalVideoPlayer.Stretch = AppServices.PlaybackViewModel.VideoStretch;
                        GlobalVideoPlayer.CornerRadius = new CornerRadius(0.0);
                        GlobalVideoPlayer.Margin = new Thickness(0.0);
                        GlobalVideoPlayer.MaxWidth = double.PositiveInfinity;
                        GlobalVideoPlayer.MaxHeight = double.PositiveInfinity;
                        GlobalVideoPlayer.Visibility = Visibility.Visible;
                        GlobalVideoPlayer.IsHitTestVisible = false;
                        if (_playback?.Session?.MediaPlayer != null && GlobalVideoPlayer.MediaPlayer != _playback.Session.MediaPlayer)
                        {
                            try
                            {
                                GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                    }
                }
                if (MiniPlayerGrid != null)
                {
                    MiniPlayerGrid.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Colors.Black));
                }
                if (MiniAudioHost != null)
                {
                    MiniAudioHost.Visibility = Visibility.Collapsed;
                }
                if (MiniControlsDimmer != null)
                {
                    MiniControlsDimmer.Visibility = Visibility.Visible;
                }
                if (MiniHeaderTrackPanel != null)
                {
                    MiniHeaderTrackPanel.Visibility = Visibility.Visible;
                }
                if (MiniTransportDockGrid != null)
                {
                    MiniTransportDockGrid.VerticalAlignment = VerticalAlignment.Center;
                    MiniTransportDockGrid.Margin = new Thickness(0.0);
                }
                int backSeconds = SkipIntervalHelper.GetConfiguredBackwardSeconds();
                int forwardSeconds = SkipIntervalHelper.GetConfiguredForwardSeconds();
                if (MiniPrevOrSkipBackIcon != null)
                {
                    MiniPrevOrSkipBackIcon.Glyph = SkipIntervalHelper.GetSkipBackGlyph(backSeconds);
                }
                if (MiniSkipBackBadgeText != null)
                {
                    string? backBadge = SkipIntervalHelper.GetSkipBadgeText(backSeconds, isForward: false);
                    MiniSkipBackBadgeText.Text = backBadge ?? string.Empty;
                    MiniSkipBackBadgeText.Visibility = backBadge != null ? Visibility.Visible : Visibility.Collapsed;
                }
                if (MiniNextOrSkipForwardIcon != null)
                {
                    MiniNextOrSkipForwardIcon.Glyph = SkipIntervalHelper.GetSkipForwardGlyph(forwardSeconds);
                }
                if (MiniSkipForwardBadgeText != null)
                {
                    string? fwdBadge = SkipIntervalHelper.GetSkipBadgeText(forwardSeconds, isForward: true);
                    MiniSkipForwardBadgeText.Text = fwdBadge ?? string.Empty;
                    MiniSkipForwardBadgeText.Visibility = fwdBadge != null ? Visibility.Visible : Visibility.Collapsed;
                }
                if (MiniPrevOrSkipBackButton != null)
                {
                    MiniPrevOrSkipBackButton.IsEnabled = true;
                    ToolTipService.SetToolTip(MiniPrevOrSkipBackButton, SkipIntervalHelper.FormatMiniBackToolTip(backSeconds));
                    AutomationProperties.SetName(MiniPrevOrSkipBackButton, SkipIntervalHelper.FormatMiniBackAutomationName(backSeconds));
                }
                if (MiniNextOrSkipForwardButton != null)
                {
                    MiniNextOrSkipForwardButton.IsEnabled = true;
                    ToolTipService.SetToolTip(MiniNextOrSkipForwardButton, SkipIntervalHelper.FormatMiniForwardToolTip(forwardSeconds));
                    AutomationProperties.SetName(MiniNextOrSkipForwardButton, SkipIntervalHelper.FormatMiniForwardAutomationName(forwardSeconds));
                }
            }
            else
            {
                if (MiniVideoHost != null)
                {
                    MiniVideoHost.Visibility = Visibility.Collapsed;
                }
                bool flag = ThemeHelper.ResolveIsLight(
                    AppServices.Settings.Current.Theme switch
                    {
                        AppThemeOption.Light => ElementTheme.Light,
                        AppThemeOption.Dark => ElementTheme.Dark,
                        _ => ElementTheme.Default
                    });
                if (MiniPlayerGrid != null)
                {
                    MiniPlayerGrid.Background = new SolidColorBrush(flag ? Color.FromArgb(byte.MaxValue, 248, 248, 252) : Color.FromArgb(byte.MaxValue, 12, 12, 14));
                }
                SyncFloatingVideoPlayer();
                if (MiniAudioHost != null)
                {
                    MiniAudioHost.Visibility = Visibility.Visible;
                }
                if (MiniAudioTrackTitle != null)
                {
                    MiniAudioTrackTitle.Text = (string.IsNullOrWhiteSpace(currentTrack.Title) ? "Unknown Media" : currentTrack.Title);
                    MiniAudioTrackTitle.Foreground = new SolidColorBrush(flag ? Color.FromArgb(byte.MaxValue, 18, 18, 18) : Colors.White);
                }
                if (MiniAudioArtistTitle != null)
                {
                    MiniAudioArtistTitle.Text = (string.IsNullOrWhiteSpace(currentTrack.Artist) ? "Unknown Artist" : currentTrack.Artist);
                    MiniAudioArtistTitle.Foreground = new SolidColorBrush(flag ? Color.FromArgb(200, 70, 70, 74) : Color.FromArgb(176, byte.MaxValue, byte.MaxValue, byte.MaxValue));
                }
                if (MiniHeaderTrackPanel != null)
                {
                    MiniHeaderTrackPanel.Visibility = Visibility.Collapsed;
                }
                if (MiniAudioVignette != null)
                {
                    MiniAudioVignette.Fill = new SolidColorBrush(flag ? Color.FromArgb(64, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Color.FromArgb(133, 0, 0, 0));
                }
                ImageSource imageSource = currentTrack.Artwork ?? ImageBindHelper.SafeImageFromUrl(currentTrack.PosterUrl, 256);
                if (MiniAudioArt != null)
                {
                    MiniAudioArt.Source = imageSource;
                }
                if (MiniAudioArtBlurred != null)
                {
                    MiniAudioArtBlurred.Source = imageSource;
                }
                if (MiniAudioFallbackIcon != null)
                {
                    MiniAudioFallbackIcon.Visibility = ((!(imageSource == null)) ? Visibility.Collapsed : Visibility.Visible);
                }
                if (MiniControlsDimmer != null)
                {
                    MiniControlsDimmer.Visibility = Visibility.Collapsed;
                }
                if (MiniTransportDockGrid != null)
                {
                    MiniTransportDockGrid.VerticalAlignment = VerticalAlignment.Bottom;
                    MiniTransportDockGrid.Margin = new Thickness(0.0, 0.0, 0.0, 10.0);
                }
                if (MiniPrevOrSkipBackIcon != null)
                {
                    MiniPrevOrSkipBackIcon.Glyph = "\ue892";
                }
                if (MiniNextOrSkipForwardIcon != null)
                {
                    MiniNextOrSkipForwardIcon.Glyph = "\ue893";
                }
                if (MiniPrevOrSkipBackButton != null)
                {
                    MiniPrevOrSkipBackButton.IsEnabled = _playback.PreviousCommand.CanExecute(null);
                    ToolTipService.SetToolTip(MiniPrevOrSkipBackButton, "Previous track");
                    AutomationProperties.SetName(MiniPrevOrSkipBackButton, "Previous track");
                }
                if (MiniNextOrSkipForwardButton != null)
                {
                    MiniNextOrSkipForwardButton.IsEnabled = _playback.NextCommand.CanExecute(null);
                    ToolTipService.SetToolTip(MiniNextOrSkipForwardButton, "Next track");
                    AutomationProperties.SetName(MiniNextOrSkipForwardButton, "Next track");
                }
            }
            if (MiniPositionSlider != null && !_isMiniSliderSeeking)
            {
                double num = currentTrack.Duration.TotalSeconds;
                if (num <= 0.0 && _playback?.Session?.MediaPlayer != null)
                {
                    try
                    {
                        num = _playback.Session.MediaPlayer.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0.0;
                    }
                    catch
                    {
                        num = 0.0;
                    }
                }
                _isProgrammaticMiniSliderChange = true;
                MiniPositionSlider.Maximum = Math.Max(1.0, num);
                MiniPositionSlider.Value = Math.Clamp(_playback?.PositionSeconds ?? 0.0, 0.0, MiniPositionSlider.Maximum);
                _isProgrammaticMiniSliderChange = false;
            }
            if (MiniPositionText != null)
            {
                MiniPositionText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(_playback?.PositionSeconds ?? 0.0));
            }
            if (MiniDurationText != null)
            {
                double num2 = currentTrack.Duration.TotalSeconds;
                if (num2 <= 0.0 && _playback?.Session?.MediaPlayer != null)
                {
                    try
                    {
                        num2 = _playback.Session.MediaPlayer.PlaybackSession?.NaturalDuration.TotalSeconds ?? 0.0;
                    }
                    catch
                    {
                        num2 = 0.0;
                    }
                }
                MiniDurationText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(num2));
            }
        }
        else
        {
            if (MiniTrackTitle != null)
            {
                MiniTrackTitle.Text = "No Media Playing";
            }
            if (MiniArtistTitle != null)
            {
                MiniArtistTitle.Text = "Lumière Media Player";
            }
            if (MiniPositionSlider != null)
            {
                MiniPositionSlider.Maximum = 1.0;
                MiniPositionSlider.Value = 0.0;
            }
            if (MiniPositionText != null)
            {
                MiniPositionText.Text = "00:00";
            }
            if (MiniDurationText != null)
            {
                MiniDurationText.Text = "00:00";
            }
            if (MiniVideoHost != null)
            {
                MiniVideoHost.Visibility = Visibility.Collapsed;
                if (GlobalVideoPlayer != null && MiniVideoHost.Children.Contains(GlobalVideoPlayer))
                {
                    MiniVideoHost.Children.Remove(GlobalVideoPlayer);
                }
            }
            if (MiniAudioHost != null)
            {
                MiniAudioHost.Visibility = Visibility.Collapsed;
            }
            if (MiniAudioFallbackIcon != null)
            {
                MiniAudioFallbackIcon.Visibility = Visibility.Collapsed;
            }
            if (MiniControlsDimmer != null)
            {
                MiniControlsDimmer.Visibility = Visibility.Collapsed;
            }
        }
        UpdateMiniPlayPauseIcon();
        UpdateMiniVolumeIcon();
        ApplyPipWindowSize();
        RefreshMiniPlayerLumenChrome();
        if (MiniPlayerGrid?.Visibility == Visibility.Visible &&
            MiniAudioHost?.Visibility == Visibility.Visible &&
            AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
        {
            LumenUiBackdropService.Instance.ScheduleCapture(MiniAudioHost, 48);
        }
    }

    private void UpdateMiniPlayPauseIcon()
    {
        if (MiniPlayPauseIcon != null)
        {
            MiniPlayPauseIcon.Glyph = (_playback.IsPlaying ? "\ue769" : "\ue768");
            MiniPlayPauseIcon.Margin = (_playback.IsPlaying ? new Thickness(0.0) : new Thickness(2.0, 0.0, 0.0, 0.0));
        }
        if (MiniPlayPauseButton != null)
        {
            string value = (_playback.IsPlaying ? "Pause" : "Play");
            AutomationProperties.SetName(MiniPlayPauseButton, value);
            ToolTipService.SetToolTip(MiniPlayPauseButton, value);
        }
    }

    private void UpdateMiniVolumeIcon()
    {
        if (MiniVolumeIcon != null)
        {
            if (_playback.IsMuted || _playback.Volume <= 0.0)
            {
                MiniVolumeIcon.Glyph = "\ue74f";
                MiniVolumeIcon.Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush") ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, 77, 77));
            }
            else
            {
                MiniVolumeIcon.Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorPrimaryBrush") ?? new SolidColorBrush(Colors.White);
                if (_playback.Volume < 33.0)
                {
                    MiniVolumeIcon.Glyph = "\ue992";
                }
                else if (_playback.Volume < 66.0)
                {
                    MiniVolumeIcon.Glyph = "\ue993";
                }
                else
                {
                    MiniVolumeIcon.Glyph = "\ue767";
                }
            }
        }
        if (MiniVolumeButton != null)
        {
            string value = ((_playback.IsMuted || _playback.Volume <= 0.0) ? "Unmute" : $"Mute ({Math.Round(_playback.Volume)}%)");
            ToolTipService.SetToolTip(MiniVolumeButton, value);
            AutomationProperties.SetName(MiniVolumeButton, value);
        }
    }

    private void OnMiniPlayerPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        ShowMiniPlayerControls();
        _miniPlayerInteractionTimer?.Stop();
        _miniPlayerInteractionTimer?.Start();
    }

    private void OnMiniPlayerPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        ShowMiniPlayerControls();
        _miniPlayerInteractionTimer?.Stop();
        _miniPlayerInteractionTimer?.Start();
    }

    private void OnMiniPlayerPointerExited(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            Grid miniPlayerGrid = MiniPlayerGrid;
            if (miniPlayerGrid != null)
            {
                PointerPoint currentPoint = e.GetCurrentPoint(miniPlayerGrid);
                if (currentPoint.Position.X < 0.0 || currentPoint.Position.X > miniPlayerGrid.ActualWidth || currentPoint.Position.Y < 0.0 || currentPoint.Position.Y > miniPlayerGrid.ActualHeight)
                {
                    _miniPlayerInteractionTimer?.Stop();
                    HideMiniPlayerControls();
                }
            }
            else
            {
                _miniPlayerInteractionTimer?.Stop();
                HideMiniPlayerControls();
            }
        }
        catch
        {
            _miniPlayerInteractionTimer?.Stop();
            HideMiniPlayerControls();
        }
    }

    private void OnMiniPlayerInteractionTimerTick(object? sender, object? e)
    {
        if (_playback.IsPlaying)
        {
            HideMiniPlayerControls();
            _miniPlayerInteractionTimer?.Stop();
        }
    }

    private static bool IsInteractiveElement(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is ButtonBase || element is Slider || element is Thumb || element is RangeBase || element is TextBox || element is AutoSuggestBox)
            {
                return true;
            }
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }

    private void OnMiniPlayerPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        try
        {
            if (!e.Handled && !IsInteractiveElement(e.OriginalSource as DependencyObject) && e.GetCurrentPoint(Content).Properties.IsLeftButtonPressed && _subclassHwnd != IntPtr.Zero)
            {
                AppWindow appWindow = AppWindow;
                if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                {
                    (sender as UIElement)?.ReleasePointerCaptures();
                    SendMessage(_subclassHwnd, 161u, 2u, 0);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnMiniPlayerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!e.Handled && !IsInteractiveElement(e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
            DispatcherQueue.SafeEnqueue(() =>
            {
                TogglePipMode();
            }, "OnMiniPlayerDoubleTapped", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 5988);
        }
    }

    private void OnMiniPlayerTapped(object sender, TappedRoutedEventArgs e)
    {
        ShowMiniPlayerControls();
        _miniPlayerInteractionTimer?.Stop();
        _miniPlayerInteractionTimer?.Start();
    }

    private void ShowMiniPlayerControls()
    {
        _miniControlsVisible = true;
        if (MiniOverlayControls != null)
        {
            MiniOverlayControls.IsHitTestVisible = true;
            FadeElement(MiniOverlayControls, 1.0, 120.0);
        }
        if (MiniControlsDimmer != null)
        {
            MediaItem currentTrack = _playback.CurrentTrack;
            if ((object)currentTrack != null && currentTrack.IsVideo)
            {
                FadeElement(MiniControlsDimmer, 1.0, 120.0);
            }
        }
        RefreshMiniPlayerLumenChrome();
    }

    private void HideMiniPlayerControls()
    {
        _miniControlsVisible = false;
        if (MiniOverlayControls != null)
        {
            FadeElement(MiniOverlayControls, 0.0, 250.0);
        }
        if (MiniControlsDimmer != null)
        {
            FadeElement(MiniControlsDimmer, 0.0, 250.0);
        }
        RefreshMiniPlayerLumenChrome();
    }

    private void OnMiniPlayPauseClick(object sender, RoutedEventArgs e)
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
    }

    private void OnMiniSkipBackwardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            (sender as UIElement)?.ReleasePointerCaptures();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        MediaItem currentTrack = _playback.CurrentTrack;
        if ((object)currentTrack != null && !currentTrack.IsVideo && _playback.PreviousCommand.CanExecute(null))
        {
            _playback.PreviousCommand.Execute(null);
            return;
        }
        double num = Math.Max(0.0, _playback.PositionSeconds - SkipIntervalHelper.GetConfiguredBackwardSeconds());
        _playback.PositionSeconds = num;
        _playback.Seek(num);
        _playback.Session?.SaveCurrentResumePosition();
    }

    private void OnMiniSkipForwardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            (sender as UIElement)?.ReleasePointerCaptures();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        MediaItem currentTrack = _playback.CurrentTrack;
        if ((object)currentTrack != null && !currentTrack.IsVideo && _playback.NextCommand.CanExecute(null))
        {
            _playback.NextCommand.Execute(null);
            return;
        }
        double num = _playback.PositionSeconds + SkipIntervalHelper.GetConfiguredForwardSeconds();
        _playback.PositionSeconds = num;
        _playback.Seek(num);
        _playback.Session?.SaveCurrentResumePosition();
    }

    private void OnMiniPreviousClick(object sender, RoutedEventArgs e)
    {
        _playback.PreviousCommand.Execute(null);
    }

    private void OnMiniNextClick(object sender, RoutedEventArgs e)
    {
        _playback.NextCommand.Execute(null);
    }

    private void OnMiniVolumeClick(object sender, RoutedEventArgs e)
    {
        _playback.IsMuted = !_playback.IsMuted;
        UpdateMiniVolumeIcon();
    }

    private void OnMiniMinimizeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            (sender as UIElement)?.ReleasePointerCaptures();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (_subclassHwnd != IntPtr.Zero)
        {
            ShowWindow(_subclassHwnd, 6);
        }
    }

    private void OnMiniExitPipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            (sender as UIElement)?.ReleasePointerCaptures();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        DispatcherQueue.SafeEnqueue(() =>
        {
            TogglePipMode();
        }, "OnMiniExitPipClick", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 6099);
    }

    private void OnMiniCloseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            (sender as UIElement)?.ReleasePointerCaptures();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        AnimateWindowExitAndClose();
    }

    private void SyncMiniPlayerCaptionButtons()
    {
        try
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                if (MiniHeaderButtonsPanel != null)
                {
                    MiniHeaderButtonsPanel.Visibility = Visibility.Visible;
                }
                if (MiniExpandButton != null)
                {
                    MiniExpandButton.Visibility = Visibility.Visible;
                }
                if (MiniMinimizeButton != null)
                {
                    MiniMinimizeButton.Visibility = Visibility.Collapsed;
                }
                if (MiniCloseButton != null)
                {
                    MiniCloseButton.Visibility = Visibility.Collapsed;
                }
                double num = RootGrid?.XamlRoot?.RasterizationScale ?? 1.0;
                if (num <= 0.0)
                {
                    num = 1.0;
                }
                if (AppWindowTitleBar.IsCustomizationSupported() && AppWindow?.TitleBar != null)
                {
                    AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
                }
                if (MiniTopHeaderGrid != null)
                {
                    double val = ((AppWindow?.TitleBar != null && AppWindow.TitleBar.RightInset > 0) ? ((double)AppWindow.TitleBar.RightInset / num) : 44.0);
                    MiniTopHeaderGrid.Height = 32.0;
                    MiniTopHeaderGrid.VerticalAlignment = VerticalAlignment.Top;
                    MiniTopHeaderGrid.Margin = new Thickness(12.0, 0.0, Math.Max(val, 44.0) + 2.0, 0.0);
                }
                if (MiniHeaderButtonsPanel != null)
                {
                    MiniHeaderButtonsPanel.Height = 32.0;
                    MiniHeaderButtonsPanel.VerticalAlignment = VerticalAlignment.Top;
                }
                if (MiniExpandButton != null)
                {
                    MiniExpandButton.Height = 32.0;
                    MiniExpandButton.VerticalAlignment = VerticalAlignment.Center;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnMiniSliderPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isMiniSliderSeeking = true;
        e.Handled = true;
    }

    private void OnMiniSliderPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isMiniSliderSeeking && MiniPositionSlider != null)
        {
            _playback.PositionSeconds = MiniPositionSlider.Value;
            _playback.Seek(MiniPositionSlider.Value);
            _playback.Session?.SaveCurrentResumePosition();
            _isMiniSliderSeeking = false;
        }
        e.Handled = true;
    }

    private void OnMiniSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isProgrammaticMiniSliderChange)
        {
            return;
        }
        if (_isMiniSliderSeeking)
        {
            if (MiniPositionText != null)
            {
                MiniPositionText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(e.NewValue));
            }
            return;
        }
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            _playback.PositionSeconds = e.NewValue;
            _playback.Seek(e.NewValue);
            _playback.Session?.SaveCurrentResumePosition();
            if (MiniPositionText != null)
            {
                MiniPositionText.Text = TimeFormatting.Format(TimeSpan.FromSeconds(e.NewValue));
            }
        }
    }

    private void OnMiniSliderPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isMiniSliderSeeking && MiniPositionSlider != null)
        {
            _playback.PositionSeconds = MiniPositionSlider.Value;
            _playback.Seek(MiniPositionSlider.Value);
            _playback.Session?.SaveCurrentResumePosition();
            _isMiniSliderSeeking = false;
        }
        e.Handled = true;
    }

    private bool IsFullscreenLumenEnabled =>
        IsFullscreenVideoActive
            ? ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen && IsVideoPlaybackActive
            : AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen && IsVideoPlaybackActive;

    internal bool IsFullscreenOverlayFlyoutOpen =>
        FullscreenSchemeFlyout?.IsOpen == true || TransportBarElement?.HasOpenFlyout == true;

    private static void UpdateHostLumenLens(
        Border? host,
        bool active,
        float cornerRadius,
        float blurScale,
        float refractionScale,
        LumenVariant variant = LumenVariant.Regular,
        bool isCapsuleShape = false)
    {
        ThemeHelper.UpdateHostLumenLens(
            host,
            active,
            cornerRadius: cornerRadius,
            explicitVariant: variant,
            blurScale: blurScale,
            refractionScale: refractionScale,
            isCapsuleShape: isCapsuleShape);
    }

    private void UpdateFullscreenMetadataGlassState(bool? forceFullscreenVideo = null)
    {
        bool isFs = forceFullscreenVideo ?? IsFullscreenVideoActive;
        var fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
        bool shouldActivate = (isFs
                ? fsScheme != FullscreenControlsScheme.Transparent
                : AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
            && IsVideoPlaybackActive
            && FullscreenMetadataOverlay?.Visibility == Visibility.Visible;
        LumenVariant variant = (isFs && fsScheme == FullscreenControlsScheme.Acrylic)
            ? LumenVariant.Acrylic
            : LumenVariant.Clear;
        float refractionScale = variant == LumenVariant.Acrylic ? 0f : 1.0f;
        double metaOuterRadius = (isFs && fsScheme == FullscreenControlsScheme.Lumen) ? ThemeHelper.FullscreenLumenOverlayCornerRadius : 12.0;
        double metaBorderInset = isFs
            ? ThemeHelper.GetFullscreenControlsBorderThickness().Left
            : ThemeHelper.GetLumenBorderThickness().Left;
        float metaLensRadius = (float)LumenGeometry.ComputeConcentricRadius(metaOuterRadius, metaBorderInset);
        if (FullscreenMetadataOverlay != null)
        {
            FullscreenMetadataOverlay.CornerRadius = new CornerRadius(metaOuterRadius);
        }
        UpdateHostLumenLens(
            FullscreenMetadataRefractionHost,
            shouldActivate,
            cornerRadius: metaLensRadius,
            blurScale: 1.0f,
            refractionScale: refractionScale,
            variant: variant);
        RefreshFullscreenOverlayGlassActivity();
    }

    public void ApplyFullscreenSpecularOverlays() => ApplyFullscreenSpecularOverlays(IsFullscreenVideoActive);

    public void ApplyFullscreenSpecularOverlays(bool isFullscreenVideo)
    {
        if (!isFullscreenVideo && FullscreenVideoContainer == null && FullscreenMetadataOverlay == null)
        {
            return;
        }
        var fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
        bool glassActive = isFullscreenVideo && fsScheme == FullscreenControlsScheme.Lumen && IsVideoPlaybackActive;
        bool acrylicLensActive = isFullscreenVideo && fsScheme == FullscreenControlsScheme.Acrylic && IsVideoPlaybackActive;
        bool useButtonSurface = isFullscreenVideo && !glassActive;

        if (isFullscreenVideo)
        {
            Brush seekBg = fsScheme == FullscreenControlsScheme.Acrylic
                ? ThemeHelper.GetUnifiedAcrylicSurfaceBrush(isLight: false)
                : ThemeHelper.GetFullscreenControlsBackgroundBrush();
            Brush seekBorder = ThemeHelper.GetFullscreenControlsBorderBrush();
            Thickness seekThickness = ThemeHelper.GetFullscreenControlsBorderThickness();

            if (FullscreenSeekBackOverlay != null)
            {
                FullscreenSeekBackOverlay.Background = seekBg;
                FullscreenSeekBackOverlay.BorderBrush = seekBorder;
                FullscreenSeekBackOverlay.BorderThickness = seekThickness;
            }
            if (FullscreenSeekForwardOverlay != null)
            {
                FullscreenSeekForwardOverlay.Background = seekBg;
                FullscreenSeekForwardOverlay.BorderBrush = seekBorder;
                FullscreenSeekForwardOverlay.BorderThickness = seekThickness;
            }
            ThemeHelper.ApplyMetadataOverlayTheming(FullscreenMetadataOverlay, FullscreenMetadataRefractionHost, isFullscreenVideo: true, hostHasSystemBackdrop: false);
            if (FullscreenTopBar != null)
            {
                FullscreenTopBar.Background = glassActive
                    ? (_cachedTransparentBrush ?? (_cachedTransparentBrush = new SolidColorBrush(Colors.Transparent)))
                    : new LinearGradientBrush
                    {
                        StartPoint = new Windows.Foundation.Point(0, 0),
                        EndPoint = new Windows.Foundation.Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(0x99, 0, 0, 0), Offset = 0 },
                            new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 1 }
                        }
                    };
            }
            CornerRadius fsBtnRadius = new CornerRadius(glassActive ? 19.0 : 8.0);
            Brush fsBtnBg = useButtonSurface && !acrylicLensActive ? seekBg : new SolidColorBrush(Colors.Transparent);
            Brush fsBtnBorder = useButtonSurface ? seekBorder : new SolidColorBrush(Colors.Transparent);
            Thickness fsBtnBorderThickness = useButtonSurface ? new Thickness(1.0) : new Thickness(0.0);
            bool anyLensActive = glassActive || acrylicLensActive;
            float fsLensRadius = glassActive ? 19f : 7f;
            float fsLensRefraction = acrylicLensActive ? 0f : 1.0f;
            LumenVariant fsBtnVariant = acrylicLensActive ? LumenVariant.Acrylic : LumenVariant.Clear;

            if (FullscreenBackButtonContainer != null)
            {
                FullscreenBackButtonContainer.CornerRadius = fsBtnRadius;
                FullscreenBackButtonContainer.Background = fsBtnBg;
                FullscreenBackButtonContainer.BorderBrush = fsBtnBorder;
                FullscreenBackButtonContainer.BorderThickness = fsBtnBorderThickness;
            }
            if (FullscreenBackButton != null)
            {
                FullscreenBackButton.CornerRadius = fsBtnRadius;
                FullscreenBackButton.Background = new SolidColorBrush(Colors.Transparent);
                FullscreenBackButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
                FullscreenBackButton.BorderThickness = new Thickness(0.0);
            }
            if (FullscreenBackGlassHost != null)
            {
                FullscreenBackGlassHost.CornerRadius = new CornerRadius(fsLensRadius);
                FullscreenBackGlassHost.BorderBrush = new SolidColorBrush(Colors.Transparent);
                FullscreenBackGlassHost.BorderThickness = new Thickness(0.0);
            }
            UpdateHostLumenLens(
                FullscreenBackGlassHost,
                anyLensActive,
                cornerRadius: fsLensRadius,
                blurScale: 1.0f,
                refractionScale: fsLensRefraction,
                variant: fsBtnVariant,
                isCapsuleShape: glassActive);

            if (FullscreenSchemeButtonContainer != null)
            {
                FullscreenSchemeButtonContainer.CornerRadius = fsBtnRadius;
                FullscreenSchemeButtonContainer.Background = fsBtnBg;
                FullscreenSchemeButtonContainer.BorderBrush = fsBtnBorder;
                FullscreenSchemeButtonContainer.BorderThickness = fsBtnBorderThickness;
            }
            if (FullscreenSchemeButton != null)
            {
                FullscreenSchemeButton.CornerRadius = fsBtnRadius;
                FullscreenSchemeButton.Background = new SolidColorBrush(Colors.Transparent);
                FullscreenSchemeButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
                FullscreenSchemeButton.BorderThickness = new Thickness(0.0);
            }
            if (FullscreenSchemeGlassHost != null)
            {
                FullscreenSchemeGlassHost.CornerRadius = new CornerRadius(fsLensRadius);
                FullscreenSchemeGlassHost.BorderBrush = new SolidColorBrush(Colors.Transparent);
                FullscreenSchemeGlassHost.BorderThickness = new Thickness(0.0);
            }
            UpdateHostLumenLens(
                FullscreenSchemeGlassHost,
                anyLensActive,
                cornerRadius: fsLensRadius,
                blurScale: 1.0f,
                refractionScale: fsLensRefraction,
                variant: fsBtnVariant,
                isCapsuleShape: glassActive);
            UpdateFullscreenTopButtonsGlassLegibility(null, default, enable: glassActive);
            ApplyFullscreenSchemeFlyoutTheming();
            RefreshFullscreenSeekAndBadgeLumenChrome();
            return;
        }
        if (FullscreenSeekBackOverlay != null)
        {
            FullscreenSeekBackOverlay.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(179, 26, 26, 26));
            FullscreenSeekBackOverlay.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(51, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            FullscreenSeekBackOverlay.BorderThickness = new Thickness(1.0);
        }
        if (FullscreenSeekForwardOverlay != null)
        {
            FullscreenSeekForwardOverlay.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(179, 26, 26, 26));
            FullscreenSeekForwardOverlay.BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(51, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            FullscreenSeekForwardOverlay.BorderThickness = new Thickness(1.0);
        }
        ThemeHelper.ApplyMetadataOverlayTheming(FullscreenMetadataOverlay, FullscreenMetadataRefractionHost, isFullscreenVideo: false, hostHasSystemBackdrop: false);
        if (FullscreenTopBar != null)
        {
            FullscreenTopBar.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(0x99, 0, 0, 0), Offset = 0 },
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(0x00, 0, 0, 0), Offset = 1 }
                }
            };
        }
        if (FullscreenBackButtonContainer != null)
        {
            FullscreenBackButtonContainer.CornerRadius = new CornerRadius(8.0);
            FullscreenBackButtonContainer.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButtonContainer.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButtonContainer.BorderThickness = new Thickness(0.0);
        }
        if (FullscreenBackButton != null)
        {
            FullscreenBackButton.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenBackButton.BorderThickness = new Thickness(0.0);
            FullscreenBackButton.CornerRadius = new CornerRadius(8.0);
        }
        if (FullscreenBackGlassHost != null)
        {
            FullscreenBackGlassHost.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenBackGlassHost.BorderThickness = new Thickness(0.0);
        }
        if (FullscreenSchemeButtonContainer != null)
        {
            FullscreenSchemeButtonContainer.CornerRadius = new CornerRadius(8.0);
            FullscreenSchemeButtonContainer.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButtonContainer.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButtonContainer.BorderThickness = new Thickness(0.0);
        }
        if (FullscreenSchemeButton != null)
        {
            FullscreenSchemeButton.Background = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            FullscreenSchemeButton.BorderThickness = new Thickness(0.0);
            FullscreenSchemeButton.CornerRadius = new CornerRadius(8.0);
        }
        UpdateHostLumenLens(FullscreenBackGlassHost, active: false, cornerRadius: 8f, blurScale: 1.0f, refractionScale: 1.0f);
        UpdateHostLumenLens(FullscreenSchemeGlassHost, active: false, cornerRadius: 8f, blurScale: 1.0f, refractionScale: 1.0f);
        UpdateFullscreenTopButtonsGlassLegibility(null, default, enable: false);
        RefreshFullscreenSeekAndBadgeLumenChrome();
    }

    internal void UpdateFullscreenTopButtonsGlassLegibility(byte[]? bgra, Windows.Foundation.Rect videoRect, bool enable)
    {
        if (!enable)
        {
            LumenLegibilityHelper.ApplyAnimatedIconGlyphHalo(FullscreenBackButtonContainer, FullscreenBackAnimatedIcon, "\uE72B", 16.0, enable: false, false);
            if (FullscreenSchemeButton?.Content is FontIcon schemeIconOff)
            {
                LumenLegibilityHelper.ApplyAnimatedIconGlyphHalo(FullscreenSchemeButtonContainer, schemeIconOff, "\uE81E", 16.0, enable: false, false);
            }
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenSeekBackOverlay, enable: false, false);
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenSeekForwardOverlay, enable: false, false);
            LumenLegibilityHelper.ApplySubtreeLegibility(SwitchingControlsBadge, enable: false, false);
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenMetadataOverlay, enable: false, false);
            return;
        }

        // Static universal pure-white ink + calibrated dual-layer cinema micro-halo over live video
        LumenLegibilityHelper.ApplyAnimatedIconGlyphHalo(
            FullscreenBackButtonContainer,
            FullscreenBackAnimatedIcon,
            "\uE72B",
            16.0,
            enable: true,
            darkInkOnBright: false,
            insertIndex: 1);

        if (FullscreenSchemeButton?.Content is FontIcon schemeIcon)
        {
            LumenLegibilityHelper.ApplyAnimatedIconGlyphHalo(
                FullscreenSchemeButtonContainer,
                schemeIcon,
                "\uE81E",
                16.0,
                enable: true,
                darkInkOnBright: false,
                insertIndex: 1);
        }

        if (FullscreenSeekBackOverlay?.Visibility == Visibility.Visible)
        {
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenSeekBackOverlay, enable: true, darkInkOnBright: false, isCompact: false, overrideForeground: true);
        }
        if (FullscreenSeekForwardOverlay?.Visibility == Visibility.Visible)
        {
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenSeekForwardOverlay, enable: true, darkInkOnBright: false, isCompact: false, overrideForeground: true);
        }
        if (SwitchingControlsBadge?.Visibility == Visibility.Visible)
        {
            LumenLegibilityHelper.ApplySubtreeLegibility(SwitchingControlsBadge, enable: true, darkInkOnBright: false, isCompact: true, overrideForeground: true);
        }
        if (FullscreenMetadataOverlay?.Visibility == Visibility.Visible)
        {
            LumenLegibilityHelper.ApplySubtreeLegibility(FullscreenMetadataOverlay, enable: true, darkInkOnBright: false, isCompact: true, overrideForeground: true);
        }
    }

    private void RefreshFullscreenSeekAndBadgeLumenChrome()
    {
        try
        {
            var fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
            var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.MicaAlt;
            bool fsVideoGlass = IsFullscreenVideoActive && IsVideoPlaybackActive &&
                (fsScheme is FullscreenControlsScheme.Lumen or FullscreenControlsScheme.Acrylic);
            bool windowedVideoGlass = !IsFullscreenVideoActive && IsVideoPlaybackActive && backdrop == AppThemeBackdrop.Lumen;
            bool seekLensSupported = fsVideoGlass || windowedVideoGlass;
            bool useAcrylicVariant = IsFullscreenVideoActive && fsScheme == FullscreenControlsScheme.Acrylic;
            LumenVariant seekVariant = useAcrylicVariant
                ? LumenVariant.Acrylic
                : LumenVariant.Clear;
            double seekRefraction = useAcrylicVariant ? 0.0 : 1.0;

            var seekOverlays = new (Border? Overlay, Border? GlassHost, bool IsVisible)[]
            {
                (FullscreenSeekBackOverlay, FullscreenSeekBackGlassHost, _isSeekBackOverlayVisible),
                (FullscreenSeekForwardOverlay, FullscreenSeekForwardGlassHost, _isSeekForwardOverlayVisible)
            };

            Brush seekFallbackBg = IsFullscreenVideoActive
                ? (fsScheme == FullscreenControlsScheme.Acrylic
                    ? ThemeHelper.GetUnifiedAcrylicSurfaceBrush(isLight: false)
                    : ThemeHelper.GetFullscreenControlsBackgroundBrush())
                : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(179, 26, 26, 26));
            Brush seekBorderBrush = IsFullscreenVideoActive
                ? ThemeHelper.GetFullscreenControlsBorderBrush()
                : ThemeHelper.GetFlyoutBorderBrush(backdrop, ElementTheme.Dark);
            Thickness seekBorderThickness = IsFullscreenVideoActive
                ? ThemeHelper.GetFullscreenControlsBorderThickness()
                : (backdrop == AppThemeBackdrop.Lumen ? ThemeHelper.GetLumenBorderThickness() : new Thickness(1.0));

            bool canUseGlassSurface =
                !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                Services.Theme.SystemAccentProvider.IsTransparencyEnabled;
            foreach (var (overlay, glassHost, isVisible) in seekOverlays)
            {
                if (overlay == null) continue;
                bool active = canUseGlassSurface && seekLensSupported && isVisible && overlay.Visibility == Visibility.Visible;
                bool isFsSeekLumen = IsFullscreenVideoActive && fsScheme == FullscreenControlsScheme.Lumen;
                double seekOuterRadius = isFsSeekLumen
                    ? (overlay.ActualHeight > 2.0 ? overlay.ActualHeight * 0.5 : 44.0)
                    : 32.0;
                double seekInnerRadius = LumenGeometry.ComputeConcentricRadius(seekOuterRadius, seekBorderThickness.Left);
                overlay.CornerRadius = new CornerRadius(seekOuterRadius);
                if (overlay.Child is Grid seekGrid) seekGrid.CornerRadius = new CornerRadius(seekInnerRadius);
                overlay.Background = active ? new SolidColorBrush(Colors.Transparent) : seekFallbackBg;
                overlay.BorderBrush = seekBorderBrush;
                overlay.BorderThickness = active ? seekBorderThickness : new Thickness(1.0);
                ThemeHelper.UpdateHostLumenLens(
                    glassHost,
                    active,
                    cornerRadius: seekInnerRadius,
                    explicitVariant: seekVariant,
                    blurScale: 1.0,
                    refractionScale: seekRefraction,
                    forceDarkSmokedGlass: false,
                    readabilityLift: 0.0,
                    isCapsuleShape: isFsSeekLumen);
            }

            if (SwitchingControlsBadge != null)
            {
                bool badgeGlass = canUseGlassSurface &&
                    _isSwitchingControlsVisible &&
                    SwitchingControlsBadge.Visibility == Visibility.Visible &&
                    (fsVideoGlass || backdrop == AppThemeBackdrop.Lumen);
                bool badgeIsWindowed = badgeGlass && !IsFullscreenVideoActive;
                bool badgeForceSmoked = !badgeIsWindowed;
                double badgeLift = badgeIsWindowed ? 0.0 : 0.30;
                double badgeMinBlur = 0.0;
                ElementTheme badgeTheme = IsFullscreenVideoActive ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
                if (badgeIsWindowed)
                {
                    if (!IsVideoPlaybackActive)
                    {
                        LumenUiBackdropService.Instance.EnsureFreshCapture(LumenCaptureHost);
                    }
                    ThemeHelper.ResolveWindowedLumenPopupState(
                        SwitchingControlsBadge,
                        null,
                        out badgeTheme,
                        out badgeForceSmoked,
                        out badgeLift,
                        out badgeMinBlur);
                }
                LumenVariant badgeVariant = useAcrylicVariant
                    ? LumenVariant.Acrylic
                    : LumenVariant.Clear;
                SwitchingControlsBadge.Background = badgeGlass
                    ? (badgeIsWindowed
                        ? Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                            badgeTheme == ElementTheme.Light,
                            false)
                        : new SolidColorBrush(Colors.Transparent))
                    : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xCC, 0x12, 0x14, 0x1A));
                SwitchingControlsBadge.BorderBrush = badgeGlass
                    ? (badgeIsWindowed
                        ? ThemeHelper.GetFlyoutBorderBrush(backdrop, badgeTheme)
                        : ThemeHelper.GetFullscreenControlsBorderBrush())
                    : new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x38, byte.MaxValue, byte.MaxValue, byte.MaxValue));
                Thickness badgeBorderThickness = badgeGlass
                    ? (badgeIsWindowed ? ThemeHelper.GetLumenBorderThickness() : ThemeHelper.GetFullscreenControlsBorderThickness())
                    : new Thickness(1.0);
                bool isFsBadgeLumen = IsFullscreenVideoActive && fsScheme == FullscreenControlsScheme.Lumen;
                double badgeOuterRadius = isFsBadgeLumen ? 999.0 : 16.0;
                double badgeInnerRadius = isFsBadgeLumen ? 999.0 : LumenGeometry.ComputeConcentricRadius(16.0, badgeBorderThickness.Left);
                SwitchingControlsBadge.CornerRadius = new CornerRadius(badgeOuterRadius);
                SwitchingControlsBadge.BorderThickness = badgeBorderThickness;
                if (SwitchingControlsBadge.Child is Grid badgeGrid) badgeGrid.CornerRadius = new CornerRadius(badgeInnerRadius);
                ThemeHelper.UpdateHostLumenLens(
                    SwitchingControlsGlassHost,
                    badgeGlass,
                    cornerRadius: badgeInnerRadius,
                    explicitVariant: badgeVariant,
                    blurScale: 1.0,
                    refractionScale: useAcrylicVariant ? 0.0 : 1.0,
                    forceDarkSmokedGlass: false,
                    readabilityLift: 0.0,
                    minimumBlurRadiusDip: 0.0,
                    isCapsuleShape: isFsBadgeLumen);
            }
            if (IsFullscreenVideoActive && fsScheme == FullscreenControlsScheme.Lumen &&
                ((FullscreenSeekBackOverlay?.Visibility == Visibility.Visible) ||
                 (FullscreenSeekForwardOverlay?.Visibility == Visibility.Visible) ||
                 (SwitchingControlsBadge?.Visibility == Visibility.Visible)))
            {
                UpdateFullscreenTopButtonsGlassLegibility(null, default, enable: true);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void RefreshMiniPlayerLumenChrome()
    {
        try
        {
            if (MiniPlayerGrid == null) return;

            bool isPipVisible = MiniPlayerGrid.Visibility == Visibility.Visible && _miniControlsVisible;
            bool overVideo = IsVideoPlaybackActive && MiniVideoHost?.Visibility == Visibility.Visible;
            bool isLumen = overVideo
                ? Services.Display.LumenVideoFrameService.IsLumenEnabledForVideo
                : AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;
            bool active = isPipVisible && isLumen &&
                !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                Services.Theme.SystemAccentProvider.IsTransparencyEnabled;

            LumenVariant variant = LumenVariant.Clear;
            ElementTheme pipTheme = overVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
            bool forceSmoked = false;
            double lift = 0.0;
            double minBlur = 0.0;
            if (active && !overVideo)
            {
                LumenUiBackdropService.Instance.EnsureFreshCapture(LumenCaptureHost);
                ThemeHelper.ResolveWindowedLumenPopupState(
                    MiniPlayerGrid,
                    null,
                    out pipTheme,
                    out forceSmoked,
                    out lift,
                    out minBlur);
            }
            Brush glassBorder = ThemeHelper.GetFlyoutBorderBrush(AppThemeBackdrop.Lumen, pipTheme);
            Thickness glassBorderThickness = ThemeHelper.GetLumenBorderThickness();
            Brush activeBg = overVideo
                ? new SolidColorBrush(Colors.Transparent)
                : Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    pipTheme == ElementTheme.Light,
                    false);

            var iconButtons = new (Button? Btn, Border? Host, double Radius, Color RestoreBg)[]
            {
                (MiniExpandButton, MiniExpandGlassHost, 8.0, Colors.Transparent),
                (MiniPrevOrSkipBackButton, MiniPrevGlassHost, 18.0, Microsoft.UI.ColorHelper.FromArgb(0x38, 0, 0, 0)),
                (MiniNextOrSkipForwardButton, MiniNextGlassHost, 18.0, Microsoft.UI.ColorHelper.FromArgb(0x38, 0, 0, 0)),
                (MiniVolumeButton, MiniVolumeGlassHost, 15.0, Colors.Transparent)
            };

            foreach (var (btn, host, radius, restoreBg) in iconButtons)
            {
                if (btn == null) continue;
                btn.Background = active ? activeBg : new SolidColorBrush(restoreBg);
                btn.BorderBrush = active ? glassBorder : null;
                btn.BorderThickness = active ? glassBorderThickness : new Thickness(0.0);
                ThemeHelper.UpdateHostLumenLens(
                    host,
                    active,
                    cornerRadius: radius,
                    explicitVariant: variant,
                    forceDarkSmokedGlass: false,
                    readabilityLift: 0.0,
                    minimumBlurRadiusDip: 0.0);
            }

            if (MiniPlayPauseButton != null)
            {
                MiniPlayPauseButton.ApplyTemplate();
                var outerRing = FindVisualChild<Border>(MiniPlayPauseButton, "OuterRing");
                var innerCircle = FindVisualChild<Border>(MiniPlayPauseButton, "InnerCircle");
                if (active)
                {
                    var transparent = new SolidColorBrush(Colors.Transparent);
                    MiniPlayPauseButton.Resources["SubtleFillColorSecondaryBrush"] = transparent;
                    MiniPlayPauseButton.Resources["SubtleFillColorTertiaryBrush"] = transparent;
                    if (outerRing != null)
                    {
                        outerRing.CornerRadius = new CornerRadius(22.0);
                        outerRing.BorderBrush = glassBorder;
                        outerRing.BorderThickness = glassBorderThickness;
                    }
                    if (innerCircle != null)
                    {
                        innerCircle.Background = transparent;
                        innerCircle.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    MiniPlayPauseButton.Resources.Remove("SubtleFillColorSecondaryBrush");
                    MiniPlayPauseButton.Resources.Remove("SubtleFillColorTertiaryBrush");
                    if (outerRing != null)
                    {
                        outerRing.ClearValue(Border.CornerRadiusProperty);
                        outerRing.ClearValue(Border.BorderBrushProperty);
                        outerRing.ClearValue(Border.BorderThicknessProperty);
                    }
                    if (innerCircle != null)
                    {
                        innerCircle.Visibility = Visibility.Visible;
                        innerCircle.ClearValue(Border.BackgroundProperty);
                    }
                }

                ThemeHelper.UpdateHostLumenLens(
                    MiniPlayPauseGlassHost,
                    active,
                    cornerRadius: 22.0,
                    explicitVariant: variant,
                    forceDarkSmokedGlass: false,
                    readabilityLift: 0.0,
                    minimumBlurRadiusDip: 0.0);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ApplyVideoBackButtonLumenChrome()
    {
        if (VideoBackButton == null || VideoBackGlassHost == null) return;
        bool isVisible = VideoBackButton.Visibility == Visibility.Visible && !IsFullscreenVideoActive;
        ThemeHelper.ApplyWindowedFloatingSurfaceLumenChrome(
            VideoBackButton,
            VideoBackGlassHost,
            isVisible: isVisible,
            cornerRadius: 8.0,
            overVideo: IsVideoPlaybackActive,
            fallbackBackground: ThemeResourceHelper.GetThemeBrush("ControlFillColorDefaultBrush"),
            fallbackBorder: ThemeResourceHelper.GetThemeBrush("ControlStrokeColorDefaultBrush"));
    }

    private void RefreshAllLumenOverlayChrome()
    {
        ApplyBottomToastLumenChrome(BottomToastHost?.Visibility == Visibility.Visible);
        ApplyAppLockCardLumenChrome(AppLockOverlay?.Visibility == Visibility.Visible);
        ApplyVideoBackButtonLumenChrome();
        RefreshFullscreenSeekAndBadgeLumenChrome();
        RefreshMiniPlayerLumenChrome();
        Controls.SelectionRibbon.RefreshAllSelectionRibbons();
        (ContentFrame?.Content as Helpers.ILumenOverlayRefreshable)?.RefreshLumenOverlays();
    }

    private static bool IsStudioBackdropMatching(SystemBackdrop? current)
    {
        return (AppServices.Settings?.Current?.StudioWindowBase).GetValueOrDefault() switch
        {
            AppThemeBackdrop.Mica => current is MicaBackdrop micaBackdrop && micaBackdrop.Kind == MicaKind.Base,
            AppThemeBackdrop.MicaAlt => current is MicaBackdrop micaBackdrop2 && micaBackdrop2.Kind == MicaKind.BaseAlt,
            AppThemeBackdrop.Acrylic => current is DesktopAcrylicBackdrop,
            AppThemeBackdrop.Solid => current == null,
            _ => false,
        };
    }

    private Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl? _lumenBackgroundCanvas;
    private Microsoft.Graphics.Canvas.Effects.BorderEffect? _lumenBgBorderEffect;
    private Microsoft.Graphics.Canvas.Effects.Transform2DEffect? _lumenBgTransformEffect;
    private Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect? _lumenBgBlurEffect;
    private Microsoft.Graphics.Canvas.Effects.Transform2DEffect? _lumenBgDownscaleEffect;
    private Microsoft.Graphics.Canvas.Effects.Transform2DEffect? _lumenBgUpscaleEffect;
    private Microsoft.Graphics.Canvas.Effects.ColorMatrixEffect? _lumenBgHdrEffect;
    private bool _lumenBgSubscribed;
    private double _renderedLumenSoftness = double.NaN;
    private double _targetLumenSoftness;
    private bool _lumenSoftnessAnimHooked;
    private long _lastSoftnessAnimTickMs;

    public void RefreshLumenBackgroundMode()
    {
        if (AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
        {
            ApplyBackdrop(AppThemeBackdrop.Lumen);
            return;
        }
        SyncLumenDesktopBackdrop();
    }

    public void InvalidateLumenBackgroundSoftness()
    {
        if (AppServices.Settings?.Current?.BackdropType != AppThemeBackdrop.Lumen) return;
        double nextTarget = Math.Clamp(AppServices.Settings.Current.LumenBackgroundSoftness, 0.0, 100.0);
        if (double.IsNaN(_renderedLumenSoftness))
        {
            _renderedLumenSoftness = nextTarget;
            _targetLumenSoftness = nextTarget;
            _lumenBackgroundCanvas?.Invalidate();
            return;
        }
        _targetLumenSoftness = nextTarget;
        if (Math.Abs(_targetLumenSoftness - _renderedLumenSoftness) < 0.08)
        {
            _renderedLumenSoftness = _targetLumenSoftness;
            UnhookLumenSoftnessAnimation();
            _lumenBackgroundCanvas?.Invalidate();
            return;
        }
        if (!_lumenSoftnessAnimHooked && _lumenBackgroundCanvas != null)
        {
            _lastSoftnessAnimTickMs = Environment.TickCount64;
            CompositionTarget.Rendering += OnLumenSoftnessRenderingTick;
            _lumenSoftnessAnimHooked = true;
        }
        _lumenBackgroundCanvas?.Invalidate();
    }

    private void OnLumenSoftnessRenderingTick(object? sender, object e)
    {
        if (_lumenBackgroundCanvas == null ||
            AppServices.Settings?.Current?.BackdropType != AppThemeBackdrop.Lumen ||
            !LumenDesktopBackdropService.IsDesktopCaptureMode(AppServices.Settings.Current.LumenBackgroundMode))
        {
            UnhookLumenSoftnessAnimation();
            return;
        }

        long now = Environment.TickCount64;
        float dt = Math.Clamp((now - _lastSoftnessAnimTickMs) / 1000f, 0.004f, 0.05f);
        _lastSoftnessAnimTickMs = now;

        // Frame-rate-independent exponential smoothing: ultra-responsive drag + silky glide on clicks/jumps.
        double alpha = 1.0 - Math.Exp(-dt * 18.0);
        _renderedLumenSoftness += (_targetLumenSoftness - _renderedLumenSoftness) * alpha;
        if (Math.Abs(_targetLumenSoftness - _renderedLumenSoftness) < 0.08)
        {
            _renderedLumenSoftness = _targetLumenSoftness;
            UnhookLumenSoftnessAnimation();
        }
        _lumenBackgroundCanvas.Invalidate();
    }

    private void UnhookLumenSoftnessAnimation()
    {
        if (_lumenSoftnessAnimHooked)
        {
            CompositionTarget.Rendering -= OnLumenSoftnessRenderingTick;
            _lumenSoftnessAnimHooked = false;
        }
    }

    private void NotifyLumenDesktopBoundsChanged(bool forceReinit = false)
    {
        if (AppServices.Settings?.Current?.BackdropType != AppThemeBackdrop.Lumen) return;
        IntPtr hwnd = WindowHelper.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        double dpiScale = RootGrid?.XamlRoot?.RasterizationScale > 0 ? RootGrid.XamlRoot.RasterizationScale : 1.0;
        double w = RootGrid?.ActualWidth > 1 ? RootGrid.ActualWidth : Bounds.Width;
        double h = RootGrid?.ActualHeight > 1 ? RootGrid.ActualHeight : Bounds.Height;
        LumenDesktopBackdropService.Instance.NotifyWindowBoundsChanged(hwnd, w, h, dpiScale, forceReinit);
        _lumenBackgroundCanvas?.Invalidate();
    }

    private static bool IsCinematicAdaptiveActive() =>
        AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.CinematicAdaptive ||
        (AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen &&
         AppServices.Settings.Current.LumenBackgroundMode == LumenBackgroundMode.CinematicAdaptive);

    private bool IsLumenSystemBackdropMatching(SystemBackdrop? current)
    {
        var mode = AppServices.Settings?.Current?.LumenBackgroundMode ?? LumenBackgroundMode.Acrylic;
        return mode switch
        {
            LumenBackgroundMode.Acrylic => current is DesktopAcrylicBackdrop,
            LumenBackgroundMode.Mica => current is MicaBackdrop mica && mica.Kind == MicaKind.Base,
            LumenBackgroundMode.MicaAlt => current is MicaBackdrop mica && mica.Kind == MicaKind.BaseAlt,
            LumenBackgroundMode.Fluent => current is MicaBackdrop mica && mica.Kind == MicaKind.BaseAlt,
            LumenBackgroundMode.CinematicAdaptive => current is MicaBackdrop mica && mica.Kind == MicaKind.Base,
            LumenBackgroundMode.Solid => current == null,
            _ => LumenDesktopBackdropService.Instance.AcquireDesktopBackdrop().Bitmap != null
                ? current == null
                : current is MicaBackdrop mica && mica.Kind == MicaKind.BaseAlt
        };
    }

    private void SyncLumenDesktopBackdrop()
    {
        bool isLumenTheme = AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;
        bool isFullscreen = AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        var mode = AppServices.Settings?.Current?.LumenBackgroundMode ?? LumenBackgroundMode.Acrylic;
        bool useDesktopHost = isLumenTheme && !isFullscreen && LumenDesktopBackdropService.IsDesktopCaptureMode(mode);

        IntPtr hwnd = WindowHelper.GetWindowHandle(this);
        double dpiScale = RootGrid?.XamlRoot?.RasterizationScale > 0 ? RootGrid.XamlRoot.RasterizationScale : 1.0;
        double w = RootGrid?.ActualWidth > 1 ? RootGrid.ActualWidth : Bounds.Width;
        double h = RootGrid?.ActualHeight > 1 ? RootGrid.ActualHeight : Bounds.Height;

        if (!_lumenBgSubscribed)
        {
            LumenDesktopBackdropService.Instance.BackdropUpdated += OnLumenDesktopBackdropUpdated;
            _lumenBgSubscribed = true;
        }

        LumenDesktopBackdropService.Instance.Configure(
            hwnd,
            isLumenTheme && !isFullscreen,
            mode,
            w,
            h,
            dpiScale,
            DispatcherQueue,
            isPaused: isFullscreen);

        if (useDesktopHost && LumenBackgroundHost != null)
        {
            EnsureLumenBackgroundCanvas();
            double currentSoftness = Math.Clamp(AppServices.Settings?.Current?.LumenBackgroundSoftness ?? 0.0, 0.0, 100.0);
            if (double.IsNaN(_renderedLumenSoftness))
            {
                _renderedLumenSoftness = currentSoftness;
            }
            _targetLumenSoftness = currentSoftness;
            LumenBackgroundHost.Visibility = Visibility.Visible;
            _lumenBackgroundCanvas?.Invalidate();
        }
        else
        {
            UnhookLumenSoftnessAnimation();
            if (LumenBackgroundHost != null)
            {
                LumenBackgroundHost.Visibility = Visibility.Collapsed;
            }
            if (!isLumenTheme)
            {
                DisposeLumenBackgroundCanvas();
            }
        }
    }

    private void EnsureLumenBackgroundCanvas()
    {
        if (_lumenBackgroundCanvas != null || LumenBackgroundHost == null) return;
        var win2dDevice = LumenGraphicsDeviceProvider.GetDevice();
        bool useShared = LumenGraphicsDeviceProvider.IsSharedDevice(win2dDevice);
        _lumenBackgroundCanvas = new Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl
        {
            UseSharedDevice = useShared,
            ClearColor = Microsoft.UI.Colors.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false
        };
        if (!useShared)
        {
            _lumenBackgroundCanvas.CustomDevice = win2dDevice;
        }
        _lumenBackgroundCanvas.Draw += OnLumenBackgroundCanvasDraw;
        if (LumenDesktopBackdropService.Instance != null)
        {
            win2dDevice.DeviceLost += OnLumenBackgroundDeviceLost;
        }
        LumenBackgroundHost.Child = _lumenBackgroundCanvas;
    }

    private void OnLumenBackgroundDeviceLost(Microsoft.Graphics.Canvas.CanvasDevice sender, object args)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            try
            {
                sender.DeviceLost -= OnLumenBackgroundDeviceLost;
                if (!_isCleanedUp && AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
                {
                    DisposeLumenBackgroundCanvas();
                    SyncLumenDesktopBackdrop();
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        });
    }

    private void DisposeLumenBackgroundCanvas()
    {
        UnhookLumenSoftnessAnimation();
        _renderedLumenSoftness = double.NaN;
        if (_lumenBgSubscribed)
        {
            LumenDesktopBackdropService.Instance.BackdropUpdated -= OnLumenDesktopBackdropUpdated;
            _lumenBgSubscribed = false;
        }
        if (_lumenBgBlurEffect != null) { _lumenBgBlurEffect.Source = null; _lumenBgBlurEffect.Dispose(); _lumenBgBlurEffect = null; }
        if (_lumenBgUpscaleEffect != null) { _lumenBgUpscaleEffect.Source = null; _lumenBgUpscaleEffect.Dispose(); _lumenBgUpscaleEffect = null; }
        if (_lumenBgDownscaleEffect != null) { _lumenBgDownscaleEffect.Source = null; _lumenBgDownscaleEffect.Dispose(); _lumenBgDownscaleEffect = null; }
        if (_lumenBgHdrEffect != null) { _lumenBgHdrEffect.Source = null; _lumenBgHdrEffect.Dispose(); _lumenBgHdrEffect = null; }
        if (_lumenBgTransformEffect != null) { _lumenBgTransformEffect.Source = null; _lumenBgTransformEffect.Dispose(); _lumenBgTransformEffect = null; }
        if (_lumenBgBorderEffect != null) { _lumenBgBorderEffect.Source = null; _lumenBgBorderEffect.Dispose(); _lumenBgBorderEffect = null; }
        if (_lumenBackgroundCanvas != null)
        {
            if (_lumenBackgroundCanvas.CustomDevice != null)
            {
                try { _lumenBackgroundCanvas.CustomDevice.DeviceLost -= OnLumenBackgroundDeviceLost; }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            _lumenBackgroundCanvas.Draw -= OnLumenBackgroundCanvasDraw;
            _lumenBackgroundCanvas.RemoveFromVisualTree();
            _lumenBackgroundCanvas = null;
        }
        if (LumenBackgroundHost != null)
        {
            LumenBackgroundHost.Child = null;
            LumenBackgroundHost.Visibility = Visibility.Collapsed;
        }
    }

    private void OnLumenDesktopBackdropUpdated()
    {
        void ApplyUpdate()
        {
            try
            {
                if (AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen &&
                    LumenDesktopBackdropService.IsDesktopCaptureMode(AppServices.Settings.Current.LumenBackgroundMode) &&
                    LumenDesktopBackdropService.Instance.AcquireDesktopBackdrop().Bitmap != null &&
                    SystemBackdrop != null)
                {
                    SystemBackdrop = null;
                }
                _lumenBackgroundCanvas?.Invalidate();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        if (DispatcherQueue?.HasThreadAccess == true)
        {
            ApplyUpdate();
        }
        else
        {
            DispatcherQueue?.TryEnqueue(ApplyUpdate);
        }
    }

    private void OnLumenBackgroundCanvasDraw(
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl sender,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasDrawEventArgs args)
    {
        try
        {
            float w = (float)sender.ActualWidth;
            float h = (float)sender.ActualHeight;
            if (w <= 1f || h <= 1f) return;

            var (bmp, rectInRoot, isTiled) = LumenDesktopBackdropService.Instance.AcquireDesktopBackdrop();
            if (bmp == null || !ReferenceEquals(bmp.Device, sender.Device) || rectInRoot.Width <= 1 || rectInRoot.Height <= 1)
            {
                return;
            }

            _lumenBgBorderEffect ??= new Microsoft.Graphics.Canvas.Effects.BorderEffect();
            _lumenBgBorderEffect.ExtendX = isTiled ? Microsoft.Graphics.Canvas.CanvasEdgeBehavior.Wrap : Microsoft.Graphics.Canvas.CanvasEdgeBehavior.Clamp;
            _lumenBgBorderEffect.ExtendY = isTiled ? Microsoft.Graphics.Canvas.CanvasEdgeBehavior.Wrap : Microsoft.Graphics.Canvas.CanvasEdgeBehavior.Clamp;
            _lumenBgBorderEffect.Source = bmp;

            float scaleX = (float)(rectInRoot.Width / bmp.Size.Width);
            float scaleY = (float)(rectInRoot.Height / bmp.Size.Height);
            _lumenBgTransformEffect ??= new Microsoft.Graphics.Canvas.Effects.Transform2DEffect();
            _lumenBgTransformEffect.Source = _lumenBgBorderEffect;
            _lumenBgTransformEffect.TransformMatrix =
                System.Numerics.Matrix3x2.CreateScale(scaleX, scaleY) *
                System.Numerics.Matrix3x2.CreateTranslation((float)rectInRoot.X, (float)rectInRoot.Y);

            double softness = double.IsNaN(_renderedLumenSoftness)
                ? Math.Clamp(AppServices.Settings?.Current?.LumenBackgroundSoftness ?? 0.0, 0.0, 100.0)
                : Math.Clamp(_renderedLumenSoftness, 0.0, 100.0);
            float blurDip = (float)(softness * 0.24); // 0..24 DIP on base window canvas only; floating Lumen lenses stay 0.0 DIP Clear
            Microsoft.Graphics.Canvas.ICanvasImage drawImage = _lumenBgTransformEffect;
            // LiveDesktop HDR frames are now pre-tonemapped & sRGB-encoded into SDR inside LumenDesktopBackdropService.
            if (blurDip > 0.02f)
            {
                // Downscale base wallpaper/LiveDesktop before blur (4-16x fewer pixels; floating Lumen lenses remain 0.0 DIP Clear).
                float dsScale = blurDip >= 10.0f ? 0.25f : 0.5f;
                _lumenBgDownscaleEffect ??= new Microsoft.Graphics.Canvas.Effects.Transform2DEffect();
                _lumenBgDownscaleEffect.TransformMatrix = System.Numerics.Matrix3x2.CreateScale(dsScale, dsScale);
                _lumenBgDownscaleEffect.InterpolationMode = Microsoft.Graphics.Canvas.CanvasImageInterpolation.Linear;
                _lumenBgDownscaleEffect.Source = drawImage;

                _lumenBgBlurEffect ??= new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
                {
                    Optimization = Microsoft.Graphics.Canvas.Effects.EffectOptimization.Speed,
                    BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard
                };
                _lumenBgBlurEffect.BlurAmount = blurDip * dsScale;
                _lumenBgBlurEffect.Source = _lumenBgDownscaleEffect;

                _lumenBgUpscaleEffect ??= new Microsoft.Graphics.Canvas.Effects.Transform2DEffect();
                _lumenBgUpscaleEffect.TransformMatrix = System.Numerics.Matrix3x2.CreateScale(1f / dsScale, 1f / dsScale);
                _lumenBgUpscaleEffect.InterpolationMode = Microsoft.Graphics.Canvas.CanvasImageInterpolation.Linear;
                _lumenBgUpscaleEffect.Source = _lumenBgBlurEffect;
                drawImage = _lumenBgUpscaleEffect;
            }

            var ds = args.DrawingSession;
            ds.DrawImage(drawImage, new Rect(0, 0, w, h), new Rect(0, 0, w, h));

            // Whisper clear veil at 0% softness (preserves true Liquid Glass clarity) scaling smoothly with softness for text legibility
            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            byte veilAlpha = isLight
                ? (byte)Math.Clamp(22 + (int)Math.Round(softness * 1.15), 0, 150)
                : (byte)Math.Clamp(18 + (int)Math.Round(softness * 0.96), 0, 130);
            Windows.UI.Color veil = isLight
                ? Microsoft.UI.ColorHelper.FromArgb(veilAlpha, 248, 250, 255)
                : Microsoft.UI.ColorHelper.FromArgb(veilAlpha, 10, 12, 18);
            ds.FillRectangle(new Rect(0, 0, w, h), veil);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public void ApplyBackdrop(AppThemeBackdrop backdropType)
    {
        try
        {
            _lastBackdrop = backdropType;
            _lastLumenBackgroundMode = AppServices.Settings.Current.LumenBackgroundMode;
            SyncLumenDesktopBackdrop();
            if (!(backdropType switch
            {
                AppThemeBackdrop.Mica => SystemBackdrop is MicaBackdrop micaBackdrop && micaBackdrop.Kind == MicaKind.Base,
                AppThemeBackdrop.MicaAlt => SystemBackdrop is MicaBackdrop micaBackdrop2 && micaBackdrop2.Kind == MicaKind.BaseAlt,
                AppThemeBackdrop.Lumen => IsLumenSystemBackdropMatching(SystemBackdrop),
                AppThemeBackdrop.Acrylic => SystemBackdrop is DesktopAcrylicBackdrop,
                AppThemeBackdrop.Solid => SystemBackdrop == null,
                AppThemeBackdrop.Fluent => SystemBackdrop is MicaBackdrop micaBackdrop3 && micaBackdrop3.Kind == MicaKind.BaseAlt,
                AppThemeBackdrop.CinematicAdaptive => SystemBackdrop is MicaBackdrop micaBackdrop4 && micaBackdrop4.Kind == MicaKind.Base,
                AppThemeBackdrop.BackdropStudio => IsStudioBackdropMatching(SystemBackdrop),
                _ => false,
            }))
            {
                SystemBackdrop = ThemeHelper.CreateSystemBackdrop(backdropType);
            }
            try
            {
                IntPtr hwnd = WindowHelper.GetWindowHandle(this);
                bool isDarkMode = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
                WindowBackdropManager.ConfigureDwmGlassSurface(hwnd, backdropType, isDarkMode);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            bool isCinematicAdaptiveBackdrop = IsCinematicAdaptiveActive();
            _lastCinemaModeState = isCinematicAdaptiveBackdrop ? IsVideoPlaybackActive : null;
            ElementTheme resolvedWindowTheme = (isCinematicAdaptiveBackdrop && IsVideoPlaybackActive)
                ? ElementTheme.Dark
                : ThemeHelper.ToElementTheme(AppServices.Settings.Current.Theme);
            if (RootGrid != null && RootGrid.RequestedTheme != resolvedWindowTheme)
            {
                RootGrid.RequestedTheme = resolvedWindowTheme;
                if (ContentFrame?.Content is FrameworkElement activeBackdropPage)
                {
                    activeBackdropPage.RequestedTheme = resolvedWindowTheme;
                }
                if (MiniPlayerGrid != null)
                {
                    MiniPlayerGrid.RequestedTheme = resolvedWindowTheme;
                }
                if (_queuePanel != null)
                {
                    _queuePanel.RequestedTheme = resolvedWindowTheme;
                }
                UpdateWindowFrameTheme(resolvedWindowTheme);
                UpdateNavIconsState();
                UpdateStreamingFlyoutSelection();
                UpdateMiniPlayerTheming(resolvedWindowTheme);
            }
            UpdateRootGridBackground();
            ElementTheme effectiveBackdropTheme = ThemeHelper.GetEffectiveElementTheme();
            ThemeHelper.ApplyBackdropTheme(backdropType, effectiveBackdropTheme);
            bool isLumenBackdrop = backdropType == AppThemeBackdrop.Lumen;
            LumenUiBackdropService.Instance.SetDefaultHost(ContentFrameHost);
            // Strict Restore-Before-Apply: tear down Lumen-only chrome before applying the target theme.
            Helpers.LumenAppTextStyler.RestoreAll();
            WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType, effectiveBackdropTheme);
            if (ContentFrame?.Content is DependencyObject pageDep)
            {
                WindowBackdropManager.ApplyActiveSurfaceStyling(pageDep, backdropType, effectiveBackdropTheme);
                if (isLumenBackdrop)
                {
                    WindowBackdropManager.RegisterScrollViewerCapture(pageDep, () =>
                        LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 28));
                }
            }
            UpdateTransportBarHeightSpacing();
            TransportControls?.RefreshTheme();
            TvEpisodeQueueOverlay?.UpdateTheming();
            VideoHoverPreview?.RefreshBackdropTheming();
            RefreshFlyoutTheming();
            UpdateNavigationPaneTheming();
            if (Helpers.ThemeChromePolicy.IsWindowedLumenChromeActive)
            {
                Helpers.LumenAppTextStyler.ApplyOrRestore(RootGrid, enable: true, isFullscreenSurface: false);
                Helpers.LumenAppTextStyler.HookScrollViewerRefresh(ContentFrame?.Content as DependencyObject);
                if (!IsVideoPlaybackActive)
                {
                    try { ContentFrameHost?.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 16);
                }
            }
            else if (!isLumenBackdrop)
            {
                LumenUiBackdropService.Instance.ClearSnapshot();
            }
            RefreshAllLumenOverlayChrome();
        }
        catch (Exception)
        {
            try
            {
                SystemBackdrop = new MicaBackdrop();
                UpdateRootGridBackground();
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
    }

    public void RefreshFlyoutTheming()
    {
        try
        {
            FlyoutHelper.RefreshAllFlyouts();
            TransportBarElement?.ApplyVolumeFlyoutTheming();
            TransportBarElement?.ApplyLumenTuneFlyoutTheming();
            if (StreamingCompactFlyout != null)
            {
                ThemeHelper.ApplySystemBackdropToFlyout(StreamingCompactFlyout);
                ThemeHelper.UpdateFlyoutPresenterInstance(StreamingCompactFlyout);
            }
            if (_queueFlyout != null)
            {
                ThemeHelper.ApplySystemBackdropToFlyout(_queueFlyout);
                ThemeHelper.UpdateFlyoutPresenterInstance(_queueFlyout);
            }
            LumiereMediaPlayer.Helpers.ComboBoxHelper.RefreshAllComboBoxes();
        }
        catch (Exception)
        {
        }
    }

    private void OnLumenParametersChanged(LumenParameterChangeKind kinds)
    {
        bool isLumenTheme = AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;
        bool isVideoGlass = Services.Display.LumenVideoFrameService.IsLumenEnabledForVideo && IsVideoPlaybackActive;
        if ((!isLumenTheme && !isVideoGlass) || _isCleanedUp)
        {
            return;
        }

        bool isBelowThreshold = Services.Display.LumenVideoFrameService.Instance.ActiveBlurAmount <= 2.0;
        bool blurCrossedThreshold = (kinds & LumenParameterChangeKind.Blur) != 0 && isBelowThreshold != _lastBlurWasBelowAcrylicThreshold;
        _lastBlurWasBelowAcrylicThreshold = isBelowThreshold;

        bool affectsUiSurfaces = blurCrossedThreshold ||
            (kinds & (LumenParameterChangeKind.PassThrough | LumenParameterChangeKind.Sheen | LumenParameterChangeKind.SystemPolicy)) != 0;
        if (!affectsUiSurfaces)
        {
            return;
        }

        _pendingLumenRefreshKinds |= kinds;
        if (_lumenBrushRefreshTimer == null)
        {
            _lumenBrushRefreshTimer = DispatcherQueue.CreateTimer();
            _lumenBrushRefreshTimer.Interval = TimeSpan.FromMilliseconds(36);
            _lumenBrushRefreshTimer.IsRepeating = false;
            _lumenBrushRefreshTimer.Tick += (_, _) => ApplyLiveLumenParameterRefresh();
        }

        if (!_lumenBrushRefreshTimer.IsRunning)
        {
            _lumenBrushRefreshTimer.Start();
        }
    }

    private void ApplyLiveLumenParameterRefresh()
    {
        var kinds = _pendingLumenRefreshKinds;
        _pendingLumenRefreshKinds = LumenParameterChangeKind.None;

        bool isLumenTheme = AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;
        bool isVideoGlass = Services.Display.LumenVideoFrameService.IsLumenEnabledForVideo && IsVideoPlaybackActive;
        if (_isCleanedUp || (!isLumenTheme && !isVideoGlass))
        {
            return;
        }

        try
        {
            if (isLumenTheme)
            {
                if ((kinds & LumenParameterChangeKind.SystemPolicy) != 0)
                {
                    SyncLumenDesktopBackdrop();
                    ApplyBackdrop(AppThemeBackdrop.Lumen);
                    return;
                }
                ElementTheme effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
                _cachedOverlayBrush = null;
                ThemeHelper.ApplyBackdropTheme(AppThemeBackdrop.Lumen, effectiveTheme);
                WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, AppThemeBackdrop.Lumen, effectiveTheme);
                if (ContentFrame?.Content is DependencyObject pageDep)
                {
                    WindowBackdropManager.ApplyActiveSurfaceStyling(pageDep, AppThemeBackdrop.Lumen, effectiveTheme);
                }
                UpdateNavigationPaneTheming();
                RefreshFlyoutTheming();
                if (!IsVideoPlaybackActive)
                {
                    if ((kinds & LumenParameterChangeKind.SystemPolicy) != 0)
                    {
                        LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 16);
                    }
                    else
                    {
                        if (_lumenUiCaptureSettleTimer == null)
                        {
                            _lumenUiCaptureSettleTimer = DispatcherQueue.CreateTimer();
                            _lumenUiCaptureSettleTimer.Interval = TimeSpan.FromMilliseconds(120);
                            _lumenUiCaptureSettleTimer.IsRepeating = false;
                            _lumenUiCaptureSettleTimer.Tick += (_, _) =>
                            {
                                if (!_isCleanedUp && !IsVideoPlaybackActive &&
                                    AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
                                {
                                    LumenUiBackdropService.Instance.ScheduleCapture(ContentFrameHost, 0);
                                }
                            };
                        }
                        _lumenUiCaptureSettleTimer.Stop();
                        _lumenUiCaptureSettleTimer.Start();
                    }
                }
            }
            TransportControls?.RefreshTheme();
            if (VideoHoverPreview?.Visibility == Visibility.Visible)
            {
                VideoHoverPreview.RefreshBackdropTheming();
            }
            TvEpisodeQueueOverlay?.UpdateTheming();
            RefreshAllLumenOverlayChrome();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void RefreshMicaThemeAccentSurfaces()
    {
        var activeBackdrop = AppServices.Settings?.Current?.BackdropType;
        if (_isCleanedUp ||
            (activeBackdrop != AppThemeBackdrop.Mica &&
             activeBackdrop != AppThemeBackdrop.MicaAlt &&
             activeBackdrop != AppThemeBackdrop.Acrylic &&
             activeBackdrop != AppThemeBackdrop.Solid &&
             activeBackdrop != AppThemeBackdrop.Fluent &&
             activeBackdrop != AppThemeBackdrop.CinematicAdaptive &&
             activeBackdrop != AppThemeBackdrop.BackdropStudio))
        {
            return;
        }
        try
        {
            _cachedOverlayBrush = null;
            UpdateFluentLayerHost();
            UpdateNavigationPaneTheming();
            TransportControls?.RefreshTheme();
            if (VideoHoverPreview?.Visibility == Visibility.Visible)
            {
                VideoHoverPreview.RefreshBackdropTheming();
            }
            TvEpisodeQueueOverlay?.UpdateTheming();
            Controls.SelectionRibbon.RefreshAllSelectionRibbons();
            RefreshAllLumenOverlayChrome();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private bool? _lastCinemaModeState;

    internal void SyncCinematicAdaptiveTransition(bool fromNavigation = false)
    {
        if (!IsCinematicAdaptiveActive())
        {
            _lastCinemaModeState = null;
            return;
        }

        bool isCinemaActive = IsVideoPlaybackActive;
        if (_lastCinemaModeState != isCinemaActive)
        {
            _lastCinemaModeState = isCinemaActive;
            try
            {
                IntPtr hwnd = WindowHelper.GetWindowHandle(this);
                bool isDarkMode = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
                var activeBackdrop = AppServices.Settings.Current.BackdropType;
                WindowBackdropManager.ConfigureDwmGlassSurface(hwnd, activeBackdrop, isDarkMode);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            UpdateTheme();
            RefreshFlyoutTheming();
            return;
        }

        UpdateRootGridBackground();
        if (fromNavigation)
        {
            UpdateNavigationPaneTheming();
        }
        TransportControls?.RefreshTheme();
    }

    private static bool IsCurrentBackdropSolidWindow()
    {
        var s = AppServices.Settings?.Current;
        if (s == null) return false;
        return Helpers.ThemeChromePolicy.IsSolidWindowBackdrop(s.BackdropType, s.StudioWindowBase, s.LumenBackgroundMode);
    }

    private void UpdateRootGridBackground()
    {
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
        {
            if (RootGrid != null)
            {
                RootGrid.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 0, 0, 0));
            }
            if (ContentFrame != null)
            {
                ContentFrame.Background = null;
            }
            UpdateFluentLayerHost();
            return;
        }
        AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
        bool flag = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        var lumenBgMode = AppServices.Settings.Current.LumenBackgroundMode;
        bool isSolidWindow = Helpers.ThemeChromePolicy.IsSolidWindowBackdrop(backdropType, AppServices.Settings.Current.StudioWindowBase, lumenBgMode);
        if (isSolidWindow)
        {
            if (RootGrid != null)
            {
                RootGrid.Background = new SolidColorBrush(flag
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32));
            }
        }
        else if (RootGrid != null)
        {
            RootGrid.Background = null;
        }
        UpdateFluentLayerHost();
        if (!(ContentFrame != null))
        {
            return;
        }
        bool isLumenCinema = backdropType == AppThemeBackdrop.Lumen && lumenBgMode == LumenBackgroundMode.CinematicAdaptive;
        bool isLumenFluent = backdropType == AppThemeBackdrop.Lumen && lumenBgMode == LumenBackgroundMode.Fluent;
        switch (backdropType)
        {
            case AppThemeBackdrop.Fluent:
                // Null Frame background so FluentLayerHost provides the LayerOnMicaBaseAlt canvas sheet cleanly below the titlebar
                ContentFrame.Background = null;
                break;
            case AppThemeBackdrop.CinematicAdaptive:
                if (IsVideoPlaybackActive)
                {
                    ContentFrame.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 9, 9, 11));
                }
                else
                {
                    ContentFrame.Background = new SolidColorBrush(flag ? Microsoft.UI.ColorHelper.FromArgb(64, 250, 250, 254) : Microsoft.UI.ColorHelper.FromArgb(88, 14, 14, 18));
                }
                break;
            case AppThemeBackdrop.Lumen when isLumenCinema:
                ContentFrame.Background = IsVideoPlaybackActive
                    ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 9, 9, 11))
                    : new SolidColorBrush(flag ? Microsoft.UI.ColorHelper.FromArgb(64, 250, 250, 254) : Microsoft.UI.ColorHelper.FromArgb(88, 14, 14, 18));
                break;
            case AppThemeBackdrop.Lumen when isLumenFluent:
                ContentFrame.Background = null;
                break;
            case AppThemeBackdrop.BackdropStudio:
                // Null Frame background so FluentLayerHost handles StudioCanvas.SolidLayer cleanly below the TitleBar
                ContentFrame.Background = null;
                break;
            default:
                ContentFrame.Background = null;
                break;
        }
    }

    private void UpdateFluentLayerHost()
    {
        if (FluentLayerHost == null) return;
        try
        {
            bool isFullscreenPresenter = AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            var activeBackdrop = AppServices.Settings?.Current?.BackdropType;
            bool isLumenFluent = activeBackdrop == AppThemeBackdrop.Lumen
                && AppServices.Settings?.Current?.LumenBackgroundMode == LumenBackgroundMode.Fluent;
            bool isStudioSolidLayer = activeBackdrop == AppThemeBackdrop.BackdropStudio
                && (AppServices.Settings?.Current?.StudioCanvas ?? StudioCanvasStyle.SolidLayer) == StudioCanvasStyle.SolidLayer;
            bool shouldShow = !_isCleanedUp
                && (activeBackdrop == AppThemeBackdrop.Fluent || isLumenFluent || isStudioSolidLayer)
                && !IsFullscreenVideoActive
                && !_isStreamingFullScreen
                && !isFullscreenPresenter
                && ContentFrame?.Content is not VideoPage;

            if (!shouldShow)
            {
                FluentLayerHost.Visibility = Visibility.Collapsed;
                return;
            }

            bool hasLeftRail = RootNavigationView != null
                && RootNavigationView.IsPaneVisible
                && RootNavigationView.PaneDisplayMode != NavigationViewPaneDisplayMode.LeftMinimal
                && RootNavigationView.DisplayMode != NavigationViewDisplayMode.Minimal;

            bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            FluentLayerHost.CornerRadius = hasLeftRail ? new CornerRadius(8.0, 0.0, 0.0, 0.0) : new CornerRadius(0.0);
            FluentLayerHost.BorderThickness = hasLeftRail ? new Thickness(1.0, 1.0, 0.0, 0.0) : new Thickness(0.0, 1.0, 0.0, 0.0);
            if (isStudioSolidLayer)
            {
                var studioBase = WindowBackdropManager.ResolveStudioWindowBase();
                FluentLayerHost.Background = WindowBackdropManager.GetStudioLayerBackgroundBrush(isLight, studioBase);
                FluentLayerHost.BorderBrush = WindowBackdropManager.GetStudioLayerBorderBrush(isLight, studioBase);
            }
            else
            {
                FluentLayerHost.Background = WindowBackdropManager.GetFluentLayerBackgroundBrush(isLight);
                FluentLayerHost.BorderBrush = WindowBackdropManager.GetFluentLayerBorderBrush(isLight);
            }
            FluentLayerHost.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void UpdateAccentColor()
    {
        ThemeHelper.ApplyAccentColor(AppServices.Settings.Current.AccentColor);
    }

    private void AnimateAccentColorChange(AccentColorOption newAccent)
    {
        _lastAccentColor = newAccent;
        ThemeHelper.ApplyAccentColor(newAccent);
    }

    private void TogglePlayPause()
    {
        if (_isLocked) return;
        NotifyActivityInFullscreen();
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
    }

    private void ToggleMute()
    {
        NotifyActivityInFullscreen();
        _playback.ToggleMute();
    }

    private void AdjustVolume(double delta)
    {
        NotifyActivityInFullscreen();
        double volume = _playback.Volume;
        if (_playback.IsMuted && delta > 0.0)
        {
            _playback.Session.IsMuted = false;
        }
        double volume2 = Math.Clamp(volume + delta, 0.0, 100.0);
        _playback.SetVolume(volume2);
    }

    private void SeekRelative(double seconds)
    {
        NotifyActivityInFullscreen();
        if ((object)_playback.CurrentTrack == null)
        {
            return;
        }
        double positionSeconds = _playback.PositionSeconds;
        double totalSeconds = _playback.CurrentTrack.Duration.TotalSeconds;
        if (totalSeconds <= 0.0)
        {
            try
            {
                TimeSpan? timeSpan = _playback.Session.MediaPlayer?.PlaybackSession?.NaturalDuration;
                if (timeSpan.HasValue && timeSpan.Value.TotalSeconds > 0.0)
                {
                    totalSeconds = timeSpan.Value.TotalSeconds;
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
        double seconds2 = ((totalSeconds > 0.0) ? Math.Clamp(positionSeconds + seconds, 0.0, totalSeconds) : Math.Max(0.0, positionSeconds + seconds));
        _playback.Seek(seconds2);
        _playback.Session?.SaveCurrentResumePosition();
    }

    private const long FullscreenToggleCooldownMs = 180;

    internal void ToggleFullscreen()
    {
        if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || Environment.TickCount64 - _lastFullscreenTransitionTicks < FullscreenToggleCooldownMs)
        {
            return;
        }
        DispatcherQueue.SafeEnqueueAsync(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
        {
            if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || Environment.TickCount64 - _lastFullscreenTransitionTicks < FullscreenToggleCooldownMs || !(await _fullscreenLock.WaitAsync(0)))
            {
                return;
            }
            try
            {
                if (!_isFullscreenTransitioning && CurrentPresentationMode != PresentationMode.TransitioningToFullscreen && CurrentPresentationMode != PresentationMode.TransitioningToWindowed && Environment.TickCount64 - _lastFullscreenTransitionTicks >= FullscreenToggleCooldownMs)
                {
                    VideoHoverPreview?.ClosePreview();
                    AppWindow appWindow = AppWindow;
                    bool flag = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || CurrentPresentationMode == PresentationMode.Fullscreen;
                    if (!flag)
                    {
                        MediaItem currentTrack = _playback.CurrentTrack;
                        bool num = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
                        bool flag2 = ContentFrame?.Content is IStreamingWebViewPage;
                        if (!num && !flag2)
                        {
                            return;
                        }
                    }
                    if (flag)
                    {
                        SetStreamingFullScreenFlag(value: false);
                        await ExitFullscreenAnimatedAsync();
                    }
                    else
                    {
                        if (ContentFrame?.Content is IStreamingWebViewPage)
                        {
                            SetStreamingFullScreenFlag(value: true);
                        }
                        await EnterFullscreenAnimatedAsync();
                    }
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                _fullscreenLock.Release();
            }
        }, "ToggleFullscreen", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 6546);
    }

    public Task SetFullScreenModeAsync(bool isFullScreen)
    {
        return SetFullScreenModeInternalAsync(isFullScreen);
    }

    public void SetFullScreenMode(bool isFullScreen)
    {
        _ = SetFullScreenModeInternalAsync(isFullScreen);
    }

    private async Task SetFullScreenModeInternalAsync(bool isFullScreen)
    {
        _ = 1;
        try
        {
            if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || (isFullScreen && Environment.TickCount64 - _lastFullscreenTransitionTicks < FullscreenToggleCooldownMs))
            {
                if (!isFullScreen && _isStreamingFullScreen)
                {
                    SetStreamingFullScreenFlag(value: false);
                }
                return;
            }
            VideoHoverPreview?.ClosePreview();
            AppWindow appWindow = AppWindow;
            bool flag = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || CurrentPresentationMode == PresentationMode.Fullscreen;
            MediaItem currentTrack = _playback.CurrentTrack;
            bool flag2 = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
            bool flag3 = ContentFrame?.Content is IStreamingWebViewPage;
            if (isFullScreen)
            {
                if (!flag2 && !flag3)
                {
                    return;
                }
                if (flag3)
                {
                    SetStreamingFullScreenFlag(value: true);
                }
                if (flag)
                {
                    if (flag3)
                    {
                        ApplyStreamingFullscreenChrome(isFullScreen: true);
                    }
                }
                else
                {
                    await EnterFullscreenAnimatedAsync();
                }
            }
            else
            {
                bool wasStreamingFullScreen = _isStreamingFullScreen;
                SetStreamingFullScreenFlag(value: false);
                bool flag4 = (FullscreenVideoContainer != null && FullscreenVideoContainer.Visibility == Visibility.Visible) || (RootNavigationView != null && RootNavigationView.Visibility == Visibility.Collapsed);
                if (flag || flag4)
                {
                    await ExitFullscreenAnimatedAsync();
                }
                else if (flag3 && wasStreamingFullScreen)
                {
                    ApplyStreamingFullscreenChrome(isFullScreen: false);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private void ApplyStreamingFullscreenChrome(bool isFullScreen)
    {
        if (isFullScreen)
        {
            Title = string.Empty;
            if (AppWindow != null)
            {
                AppWindow.Title = string.Empty;
            }
            if (RootNavigationView != null)
            {
                RootNavigationView.PaneDisplayMode = NavigationViewPaneDisplayMode.LeftMinimal;
                RootNavigationView.IsPaneVisible = false;
                RootNavigationView.IsPaneOpen = false;
                RootNavigationView.IsPaneToggleButtonVisible = false;
                RootNavigationView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
                RootNavigationView.Visibility = Visibility.Visible;
                RootNavigationView.Opacity = 1.0;
                RootNavigationView.IsHitTestVisible = true;
                Visual elementVisual = ElementCompositionPreview.GetElementVisual(RootNavigationView);
                if (elementVisual != null)
                {
                    elementVisual.StopAnimation("Opacity");
                    elementVisual.Opacity = 1f;
                }
            }
            if (ContentFrame != null)
            {
                ContentFrame.Visibility = Visibility.Visible;
                ContentFrame.Opacity = 1.0;
                ContentFrame.IsHitTestVisible = true;
            }
            if (ContentFrame?.Content is IStreamingWebViewPage streamingWebViewPage)
            {
                streamingWebViewPage.SetFullscreenPresentation(isFullScreen: true);
            }
            if (AppSearchBox != null)
            {
                AppSearchBox.Visibility = Visibility.Collapsed;
            }
            if (CenteredTitleBrandPanel != null)
            {
                _targetOpacities[CenteredTitleBrandPanel] = 0.0;
                CenteredTitleBrandPanel.Visibility = Visibility.Collapsed;
                CenteredTitleBrandPanel.Opacity = 0.0;
            }
            if (PaneBrandPanel != null)
            {
                _targetOpacities[PaneBrandPanel] = 0.0;
                PaneBrandPanel.Visibility = Visibility.Collapsed;
                PaneBrandPanel.Opacity = 0.0;
            }
            if (AppTitleBar != null)
            {
                _targetOpacities[AppTitleBar] = 0.0;
                AppTitleBar.Visibility = Visibility.Collapsed;
                AppTitleBar.Opacity = 0.0;
                AppTitleBar.Height = 0.0;
                Visual elementVisual2 = ElementCompositionPreview.GetElementVisual(AppTitleBar);
                elementVisual2.Opacity = 0f;
                elementVisual2.StopAnimation("Opacity");
            }
            if (VideoBackButton != null)
            {
                VideoBackButton.Visibility = Visibility.Collapsed;
            }
            if (TransportControls != null)
            {
                TransportControls.Visibility = Visibility.Collapsed;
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
            if (FloatingVideoContainer != null)
            {
                FloatingVideoContainer.Visibility = Visibility.Collapsed;
            }
            SaveAndClearRowDefinitions();
            ApplyTitleBarDragRegion();
        }
        else
        {
            string appTitle = Services.UpdateService.GetAppDisplayTitle();
            Title = appTitle;
            if (AppWindow != null)
            {
                AppWindow.Title = appTitle;
            }
            RestoreRowDefinitions();
            MoveTransportControlsToNormalLayout();
            if (FloatingVideoContainer != null)
            {
                Grid.SetRow(FloatingVideoContainer, 0);
                Grid.SetRowSpan(FloatingVideoContainer, 1);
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
            if (FullscreenMetadataOverlay != null)
            {
                FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
            }
            if (RootNavigationView != null)
            {
                bool isMaximized = IsAppMaximized;
                bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
                double paneWidth = RootGrid?.ActualWidth > 0 ? RootGrid.ActualWidth : (AppWindow?.Size.Width ?? 1280.0);
                RootNavigationView.PaneDisplayMode = isStreaming
                    ? (paneWidth < 540.0 ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.LeftCompact)
                    : (isMaximized ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact);
                RootNavigationView.IsPaneVisible = true;
                RootNavigationView.IsPaneOpen = isStreaming
                    ? (paneWidth >= 540.0 && _isStreamingUserExpandedPane)
                    : (isMaximized ? _isNavPaneExpanded : _isUserExpandedDrawer);
                UpdateNavigationPaneTheming();
                RootNavigationView.IsPaneToggleButtonVisible = true;
                RootNavigationView.Visibility = Visibility.Visible;
                RootNavigationView.Opacity = 1.0;
                RootNavigationView.IsHitTestVisible = true;
                Visual elementVisual3 = ElementCompositionPreview.GetElementVisual(RootNavigationView);
                elementVisual3.Opacity = 1f;
                elementVisual3.StopAnimation("Opacity");
                UpdateBackButtonState();
            }
            if (ContentFrame?.Content is IStreamingWebViewPage streamingWebViewPage2)
            {
                streamingWebViewPage2.SetFullscreenPresentation(isFullScreen: false);
            }
            if (AppTitleBar != null)
            {
                _targetOpacities[AppTitleBar] = 1.0;
                AppTitleBar.Visibility = Visibility.Visible;
                AppTitleBar.Opacity = 1.0;
                AppTitleBar.IsHitTestVisible = true;
                AppTitleBar.Height = 48.0;
                Visual elementVisual4 = ElementCompositionPreview.GetElementVisual(AppTitleBar);
                elementVisual4.Opacity = 1f;
                elementVisual4.StopAnimation("Opacity");
            }
            UpdateTitleBarLayout();
            ApplyTitleBarDragRegion();
            UpdateTransportBarVisibility();
        }
    }

    private double GetActiveVideoAspectRatio()
    {
        try
        {
            switch (_playback?.SelectedAspectRatio ?? AspectRatioOption.Auto)
            {
                case AspectRatioOption.Ratio16x9:
                    return 1.7777777777777777;
                case AspectRatioOption.Ratio4x3:
                    return 1.3333333333333333;
                case AspectRatioOption.Ratio21x9:
                    return 2.3333333333333335;
                default:
                    {
                        MediaPlaybackSession mediaPlaybackSession = _playback?.Session?.MediaPlayer?.PlaybackSession;
                        if (mediaPlaybackSession != null && mediaPlaybackSession.NaturalVideoWidth != 0 && mediaPlaybackSession.NaturalVideoHeight != 0)
                        {
                            return (double)mediaPlaybackSession.NaturalVideoWidth / (double)mediaPlaybackSession.NaturalVideoHeight;
                        }
                        MediaItem mediaItem = _playback?.CurrentTrack;
                        if ((object)mediaItem != null && !string.IsNullOrWhiteSpace(mediaItem.Resolution))
                        {
                            string[] array = mediaItem.Resolution.Split('x', 'X');
                            if (array.Length == 2 && double.TryParse(array[0], out var result) && double.TryParse(array[1], out var result2) && result > 0.0 && result2 > 0.0)
                            {
                                return result / result2;
                            }
                        }
                        break;
                    }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return 1.7777777777777777;
    }

    private static Rect CalculateUniformVideoRect(double containerW, double containerH, double videoAspectRatio)
    {
        if (containerW <= 0.0 || containerH <= 0.0 || videoAspectRatio <= 0.0)
        {
            return new Rect(0f, 0f, (float)Math.Max(0.0, containerW), (float)Math.Max(0.0, containerH));
        }
        double num;
        double num2;
        double num3;
        double num4;
        if (containerW / containerH > videoAspectRatio)
        {
            num = containerH;
            num2 = containerH * videoAspectRatio;
            num3 = (containerW - num2) / 2.0;
            num4 = 0.0;
        }
        else
        {
            num2 = containerW;
            num = containerW / videoAspectRatio;
            num3 = 0.0;
            num4 = (containerH - num) / 2.0;
        }
        return new Rect((float)num3, (float)num4, (float)num2, (float)num);
    }

    private static CubicBezierEasingFunction CreateFluentDecelerateEasingFunction(Compositor compositor)
    {
        return compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
    }

    private Rect GetVisibleVideoBoundsInRoot(UIElement? playerElement)
    {
        if (RootGrid == null)
        {
            return Rect.Empty;
        }
        double actualWidth = RootGrid.ActualWidth;
        double actualHeight = RootGrid.ActualHeight;
        if (actualWidth <= 0.0 || actualHeight <= 0.0)
        {
            return Rect.Empty;
        }
        if (ActiveVideoStagePage is { } stagePage &&
            stagePage.GetVideoHostPanel() is FrameworkElement stageHost &&
            stageHost.IsLoaded &&
            stageHost.ActualWidth > 0.0 &&
            stageHost.ActualHeight > 0.0 &&
            stageHost.XamlRoot == RootGrid.XamlRoot)
        {
            try
            {
                Rect stageBounds = stageHost.TransformToVisual(RootGrid).TransformBounds(
                    new Rect(0f, 0f, (float)stageHost.ActualWidth, (float)stageHost.ActualHeight));
                if (!stageBounds.IsEmpty && stageBounds.Width > 0.0 && stageBounds.Height > 0.0)
                {
                    double activeVideoAspectRatio = GetActiveVideoAspectRatio();
                    Rect rect = CalculateUniformVideoRect(stageBounds.Width, stageBounds.Height, activeVideoAspectRatio);
                    return new Rect((float)(stageBounds.X + rect.X), (float)(stageBounds.Y + rect.Y), (float)rect.Width, (float)rect.Height);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (ContentFrame?.Content is VideoPage videoPage)
        {
            Rect playerHostBoundsInWindow = videoPage.GetPlayerHostBoundsInWindow(RootGrid);
            if (!playerHostBoundsInWindow.IsEmpty && playerHostBoundsInWindow.Width > 0.0 && playerHostBoundsInWindow.Height > 0.0)
            {
                double activeVideoAspectRatio = GetActiveVideoAspectRatio();
                Rect rect = CalculateUniformVideoRect(playerHostBoundsInWindow.Width, playerHostBoundsInWindow.Height, activeVideoAspectRatio);
                return new Rect((float)(playerHostBoundsInWindow.X + rect.X), (float)(playerHostBoundsInWindow.Y + rect.Y), (float)rect.Width, (float)rect.Height);
            }
        }
        if (playerElement is FrameworkElement { IsLoaded: not false, ActualWidth: > 0.0, ActualHeight: > 0.0 } frameworkElement && RootGrid != null && frameworkElement.XamlRoot == RootGrid.XamlRoot)
        {
            try
            {
                Rect rect2 = frameworkElement.TransformToVisual(RootGrid).TransformBounds(new Rect(0f, 0f, (float)frameworkElement.ActualWidth, (float)frameworkElement.ActualHeight));
                double activeVideoAspectRatio2 = GetActiveVideoAspectRatio();
                Rect rect3 = CalculateUniformVideoRect(rect2.Width, rect2.Height, activeVideoAspectRatio2);
                return new Rect((float)(rect2.X + rect3.X), (float)(rect2.Y + rect3.Y), (float)rect3.Width, (float)rect3.Height);
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
        return new Rect(0f, 0f, (float)actualWidth, (float)actualHeight);
    }

    private bool GetVideoPageDockBounds(VideoPage? vp, FrameworkElement? host, out double targetX, out double targetY, out double targetW, out double targetH)
    {
        targetX = 0.0;
        targetY = 0.0;
        targetW = 0.0;
        targetH = 0.0;
        bool flag = false;
        if (host != null && host.IsLoaded && RootGrid != null && host.XamlRoot == RootGrid.XamlRoot && host.ActualWidth >= 100.0 && host.ActualHeight >= 100.0)
        {
            try
            {
                Point point = host.TransformToVisual(RootGrid).TransformPoint(new Point(0f, 0f));
                if (!double.IsNaN(point.X) && !double.IsNaN(point.Y) && !double.IsInfinity(point.X) && !double.IsInfinity(point.Y) && (!(Math.Abs(point.X) < 1.0) || !(Math.Abs(point.Y) < 1.0)) && point.X >= 12.0 && point.Y >= 30.0)
                {
                    targetX = point.X;
                    targetY = point.Y;
                    targetW = host.ActualWidth;
                    targetH = host.ActualHeight;
                    flag = true;
                }
            }
            catch (Exception)
            {
            }
        }
        if (!flag)
        {
            double num = (RootGrid != null && RootGrid.ActualWidth > 0.0)
                ? RootGrid.ActualWidth
                : ((AppWindow != null && AppWindow.Size.Width > 0) ? (double)AppWindow.Size.Width : 1280.0);
            double num2 = num;
            double num3 = (RootGrid != null && RootGrid.ActualHeight > 0.0)
                ? RootGrid.ActualHeight
                : ((AppWindow != null && AppWindow.Size.Height > 0) ? (double)AppWindow.Size.Height : 720.0);
            double num4 = num3;
            bool flag2 = num2 < 960.0;
            double num5 = (flag2 ? 44.0 : 48.0);
            double num6 = (flag2 ? 16.0 : 32.0);
            double num7 = 0.0;
            if (RootNavigationView != null)
            {
                if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal)
                {
                    num7 = 0.0;
                }
                else
                {
                    num7 = ((!RootNavigationView.IsPaneOpen) ? Math.Max(48.0, RootNavigationView.CompactPaneLength) : Math.Max(48.0, RootNavigationView.OpenPaneLength));
                }
            }
            else
            {
                num7 = 48.0;
            }
            double num8 = num7 + num6 + 1.0;
            double num9 = num5 + 1.0;
            targetX = num8;
            targetY = num9;
            (double, double) tuple = VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(targetX, targetY, num8, num9);
            targetX = tuple.Item1;
            targetY = tuple.Item2;
            double num10 = ((num2 < 1000.0 || (vp != null && !vp.IsQueueVisible)) ? 0.0 : 356.0);
            targetW = Math.Max(200.0, num2 - targetX - num6 - num10);
            double num11 = ((TransportControls != null && TransportControls.Visibility == Visibility.Visible) ? 72.0 : 0.0);
            double num12 = (flag2 ? 16.0 : 24.0);
            targetH = Math.Max(150.0, num4 - targetY - num12 - num11);
        }
        return flag;
    }

    private async Task WaitForPresenterGeometrySettleAsync(
        bool expectFullscreen,
        Size? expectedSize = null,
        bool expectMaximizedOverlapped = false,
        int maxWaitMs = 220)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AppWindow? aw = AppWindow;
        Grid? root = RootGrid;

        void CheckReady()
        {
            bool presenterReady = aw == null ||
                (expectFullscreen
                    ? aw.Presenter?.Kind == AppWindowPresenterKind.FullScreen
                    : aw.Presenter?.Kind != AppWindowPresenterKind.FullScreen);
            if (!presenterReady)
            {
                return;
            }

            if (!expectFullscreen &&
                expectMaximizedOverlapped &&
                aw?.Presenter is OverlappedPresenter ov &&
                ov.State != OverlappedPresenterState.Maximized)
            {
                return;
            }

            if (root != null && (root.ActualWidth <= 100.0 || root.ActualHeight <= 100.0))
            {
                return;
            }

            if (expectedSize.HasValue && expectedSize.Value.Width > 100.0 && expectedSize.Value.Height > 100.0 && root != null)
            {
                bool rootMatches = Math.Abs(root.ActualWidth - expectedSize.Value.Width) <= 8.0 &&
                                   Math.Abs(root.ActualHeight - expectedSize.Value.Height) <= 8.0;
                if (!rootMatches)
                {
                    try { root.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    rootMatches = Math.Abs(root.ActualWidth - expectedSize.Value.Width) <= 8.0 &&
                                  Math.Abs(root.ActualHeight - expectedSize.Value.Height) <= 8.0;
                }
                if (!rootMatches)
                {
                    return;
                }
            }

            tcs.TrySetResult(true);
        }

        void OnRootSizeChanged(object _, SizeChangedEventArgs __) => CheckReady();
        void OnAppWindowChanged(AppWindow _, AppWindowChangedEventArgs args)
        {
            if (args.DidPresenterChange || args.DidSizeChange || args.DidPositionChange)
            {
                CheckReady();
            }
        }

        if (root != null) root.SizeChanged += OnRootSizeChanged;
        if (aw != null) aw.Changed += OnAppWindowChanged;
        try
        {
            CheckReady();
            if (!tcs.Task.IsCompleted)
            {
                await Task.WhenAny(tcs.Task, Task.Delay(Math.Max(16, maxWaitMs)));
            }
            try { root?.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        finally
        {
            if (root != null) root.SizeChanged -= OnRootSizeChanged;
            if (aw != null) aw.Changed -= OnAppWindowChanged;
        }
    }

    private Size? ResolveOverlappedWorkAreaViewportSize()
    {
        DisplayArea? displayArea = AppWindow != null ? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) : null;
        if (displayArea == null || displayArea.WorkArea.Width <= 0 || displayArea.WorkArea.Height <= 0)
        {
            return null;
        }

        double scale = RootGrid?.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0.0 || !double.IsFinite(scale))
        {
            scale = 1.0;
        }

        return new Size(
            Math.Max(1.0, displayArea.WorkArea.Width / scale),
            Math.Max(1.0, displayArea.WorkArea.Height / scale));
    }

    private Size ResolveFullscreenTargetViewportSize()
    {
        DisplayArea? displayArea = AppWindow != null ? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary) : null;
        var (w, h) = ViewportScalePolicy.ResolveScaledViewport(
            displayBoundsWidthPx: displayArea?.OuterBounds.Width ?? 0.0,
            displayBoundsHeightPx: displayArea?.OuterBounds.Height ?? 0.0,
            fallbackActualWidth: RootGrid?.ActualWidth ?? 0.0,
            fallbackActualHeight: RootGrid?.ActualHeight ?? 0.0,
            rasterizationScale: RootGrid?.XamlRoot?.RasterizationScale ?? 1.0);
        return new Size(w, h);
    }

    private (Rect DockRect, float CornerRadius, bool IsVideoPageTarget) ResolveWindowedDockBounds()
    {
        double rootWidth = (RootGrid != null && RootGrid.ActualWidth > 0.0) ? RootGrid.ActualWidth : 1280.0;
        double rootHeight = (RootGrid != null && RootGrid.ActualHeight > 0.0) ? RootGrid.ActualHeight : 720.0;

        if (ActiveVideoStagePage is { } stagePage &&
            stagePage.GetVideoHostPanel() is FrameworkElement stageHost)
        {
            GetVideoPageDockBounds(stagePage as VideoPage, stageHost, out double targetX, out double targetY, out double targetW, out double targetH);
            if (stagePage is VideoPage)
            {
                return (new Rect(targetX, targetY, targetW, targetH), 0f, true);
            }
            return (new Rect(targetX, targetY, targetW, targetH), 12f, true);
        }

        if (FloatingVideoContainer != null &&
            FloatingVideoContainer.Visibility == Visibility.Visible &&
            FloatingVideoContainer.Margin.Left >= 12.0 &&
            FloatingVideoContainer.Margin.Top >= 30.0 &&
            FloatingVideoContainer.ActualWidth >= 100.0 &&
            FloatingVideoContainer.ActualHeight >= 100.0)
        {
            return (
                new Rect(
                    FloatingVideoContainer.Margin.Left,
                    FloatingVideoContainer.Margin.Top,
                    FloatingVideoContainer.ActualWidth,
                    FloatingVideoContainer.ActualHeight),
                8f,
                false);
        }

        if (TransportControls?.MiniPlayerHost is FrameworkElement miniHost &&
            miniHost.IsLoaded &&
            RootGrid != null &&
            miniHost.XamlRoot == RootGrid.XamlRoot)
        {
            double barHeight = (TransportControls != null && TransportControls.ActualHeight > 0.0) ? TransportControls.ActualHeight : 64.0;
            double minExpectedY = Math.Max(100.0, rootHeight - 200.0);
            double w = miniHost.ActualWidth > 0.0 ? miniHost.ActualWidth : 80.0;
            double h = miniHost.ActualHeight > 0.0 ? miniHost.ActualHeight : 48.0;
            try
            {
                Point pt = miniHost.TransformToVisual(RootGrid).TransformPoint(new Point(0f, 0f));
                if (!double.IsNaN(pt.X) && !double.IsNaN(pt.Y) && pt.Y >= minExpectedY)
                {
                    return (new Rect(pt.X, pt.Y, w, h), 4f, false);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            double fallbackY = Math.Max(0.0, rootHeight - barHeight + Math.Max(0.0, (barHeight - h) / 2.0));
            return (new Rect(16.0, fallbackY, w, h), 4f, false);
        }

        double defaultBarHeight = (TransportControls != null && TransportControls.ActualHeight > 0.0) ? TransportControls.ActualHeight : 64.0;
        return (new Rect(16.0, Math.Max(0.0, rootHeight - defaultBarHeight + 8.0), 80.0, 48.0), 4f, false);
    }

    private async Task RunUnifiedContainerMorphAsync(
        bool enteringFullscreen,
        Rect dockRect,
        Size fullSize,
        float dockCornerRadius,
        int durationMs = 220)
    {
        if (FloatingVideoContainer == null)
        {
            return;
        }

        FloatingVideoContainer.Margin = new Thickness(0.0);
        FloatingVideoContainer.Width = fullSize.Width;
        FloatingVideoContainer.Height = fullSize.Height;
        FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
        FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
        FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
        FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
        FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
        FloatingVideoContainer.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0)));
        FloatingVideoContainer.Opacity = 1.0;
        FloatingVideoContainer.Visibility = Visibility.Visible;
        FloatingVideoContainer.Clip = null;

        Visual? visual = ElementCompositionPreview.GetElementVisual(FloatingVideoContainer);
        Compositor? compositor = visual?.Compositor;
        bool canAnimate = ThemeHelper.IsAnimationEnabled &&
                          visual != null &&
                          compositor != null &&
                          dockRect.Width > 10.0 &&
                          dockRect.Height > 10.0 &&
                          fullSize.Width > 10.0 &&
                          fullSize.Height > 10.0;

        if (!canAnimate)
        {
            if (visual != null)
            {
                VisualDiagnosticsHelper.ResetAndValidateVisualTransform(visual);
                visual.Clip = null;
            }
            return;
        }

        bool useFillStretch = _playback?.SelectedAspectRatio == AspectRatioOption.Fill ||
                              (_playback?.VideoStretch ?? Stretch.Uniform) == Stretch.Fill;

        Vector3 dockScale;
        Vector3 dockOffset;
        Vector2 dockClipOffset = Vector2.Zero;
        Vector2 dockClipSize = new Vector2((float)fullSize.Width, (float)fullSize.Height);
        Vector2 dockClipCorner = Vector2.Zero;
        bool useRoundedClip = false;

        if (useFillStretch)
        {
            float sx = (float)Math.Clamp(dockRect.Width / fullSize.Width, 0.01, 1.0);
            float sy = (float)Math.Clamp(dockRect.Height / fullSize.Height, 0.01, 1.0);
            dockScale = new Vector3(sx, sy, 1f);
            dockOffset = new Vector3((float)dockRect.X, (float)dockRect.Y, 0f);
            if (dockCornerRadius > 0.5f)
            {
                dockClipCorner = new Vector2(dockCornerRadius / sx, dockCornerRadius / sy);
                useRoundedClip = true;
            }
        }
        else
        {
            // Keep video aspect ratio strictly uniform throughout the morph so circles never squash into ovals.
            double videoAspect = GetActiveVideoAspectRatio();
            Rect fullVideoRect = CalculateUniformVideoRect(fullSize.Width, fullSize.Height, videoAspect);
            Rect dockVideoLocal = CalculateUniformVideoRect(dockRect.Width, dockRect.Height, videoAspect);

            float uniformScale = (float)Math.Clamp(
                Math.Min(dockVideoLocal.Width / Math.Max(1.0, fullVideoRect.Width),
                         dockVideoLocal.Height / Math.Max(1.0, fullVideoRect.Height)),
                0.01,
                1.0);

            dockScale = new Vector3(uniformScale, uniformScale, 1f);
            float ox = (float)(dockRect.X + dockVideoLocal.X - fullVideoRect.X * uniformScale);
            float oy = (float)(dockRect.Y + dockVideoLocal.Y - fullVideoRect.Y * uniformScale);
            dockOffset = new Vector3(ox, oy, 0f);

            float invScale = 1f / Math.Max(0.01f, uniformScale);
            float localLeft = Math.Clamp((float)((dockRect.X - ox) * invScale), 0f, (float)fullSize.Width);
            float localTop = Math.Clamp((float)((dockRect.Y - oy) * invScale), 0f, (float)fullSize.Height);
            float localW = Math.Clamp((float)(dockRect.Width * invScale), 4f, (float)fullSize.Width - localLeft);
            float localH = Math.Clamp((float)(dockRect.Height * invScale), 4f, (float)fullSize.Height - localTop);

            bool clipNeeded = dockCornerRadius > 0.5f ||
                              localLeft > 1f ||
                              localTop > 1f ||
                              localW < (float)fullSize.Width - 1.5f ||
                              localH < (float)fullSize.Height - 1.5f;
            if (clipNeeded)
            {
                dockClipOffset = new Vector2(localLeft, localTop);
                dockClipSize = new Vector2(localW, localH);
                dockClipCorner = dockCornerRadius > 0.5f ? new Vector2(dockCornerRadius * invScale) : Vector2.Zero;
                useRoundedClip = true;
            }
        }

        Vector3 startOffset = enteringFullscreen ? dockOffset : Vector3.Zero;
        Vector3 endOffset = enteringFullscreen ? Vector3.Zero : dockOffset;
        Vector3 startScale = enteringFullscreen ? dockScale : Vector3.One;
        Vector3 endScale = enteringFullscreen ? Vector3.One : dockScale;

        visual!.StopAnimation("Offset");
        visual.StopAnimation("Scale");
        visual.CenterPoint = Vector3.Zero;
        visual.Offset = startOffset;
        visual.Scale = startScale;

        CompositionRoundedRectangleGeometry? clipGeom = null;
        CompositionGeometricClip? geomClip = null;
        if (useRoundedClip)
        {
            try
            {
                clipGeom = compositor!.CreateRoundedRectangleGeometry();
                Vector2 fullVec = new Vector2((float)fullSize.Width, (float)fullSize.Height);
                clipGeom.Offset = enteringFullscreen ? dockClipOffset : Vector2.Zero;
                clipGeom.Size = enteringFullscreen ? dockClipSize : fullVec;
                clipGeom.CornerRadius = enteringFullscreen ? dockClipCorner : Vector2.Zero;
                geomClip = compositor.CreateGeometricClip(clipGeom);
                visual.Clip = geomClip;
            }
            catch
            {
                try { clipGeom?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                try { geomClip?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                clipGeom = null;
                geomClip = null;
                visual.Clip = null;
            }
        }

        // Flush XAML layout while the Composition transform + clip are already applied synchronously
        // so zero unscaled/unoffsetted (0, 0) frame is ever committed between old and new container bounds.
        try { FloatingVideoContainer.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _transitionFreezeCanvas?.Invalidate();

        CubicBezierEasingFunction easing = CreateFluentDecelerateEasingFunction(compositor!);
        TimeSpan duration = TimeSpan.FromMilliseconds(durationMs);

        Vector3KeyFrameAnimation offsetAnim = compositor!.CreateVector3KeyFrameAnimation();
        offsetAnim.InsertKeyFrame(0f, startOffset);
        offsetAnim.InsertKeyFrame(1f, endOffset, easing);
        offsetAnim.Duration = duration;

        Vector3KeyFrameAnimation scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, startScale);
        scaleAnim.InsertKeyFrame(1f, endScale, easing);
        scaleAnim.Duration = duration;

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        batch.Completed += (_, _) => tcs.TrySetResult(true);

        visual.StartAnimation("Offset", offsetAnim);
        visual.StartAnimation("Scale", scaleAnim);

        if (clipGeom != null)
        {
            Vector2 fullVec = new Vector2((float)fullSize.Width, (float)fullSize.Height);
            Vector2 startClipOff = enteringFullscreen ? dockClipOffset : Vector2.Zero;
            Vector2 endClipOff = enteringFullscreen ? Vector2.Zero : dockClipOffset;
            Vector2 startClipSz = enteringFullscreen ? dockClipSize : fullVec;
            Vector2 endClipSz = enteringFullscreen ? fullVec : dockClipSize;
            Vector2 startCorner = enteringFullscreen ? dockClipCorner : Vector2.Zero;
            Vector2 endCorner = enteringFullscreen ? Vector2.Zero : dockClipCorner;

            var clipOffAnim = compositor.CreateVector2KeyFrameAnimation();
            clipOffAnim.InsertKeyFrame(0f, startClipOff);
            clipOffAnim.InsertKeyFrame(1f, endClipOff, easing);
            clipOffAnim.Duration = duration;

            var clipSizeAnim = compositor.CreateVector2KeyFrameAnimation();
            clipSizeAnim.InsertKeyFrame(0f, startClipSz);
            clipSizeAnim.InsertKeyFrame(1f, endClipSz, easing);
            clipSizeAnim.Duration = duration;

            var clipCornerAnim = compositor.CreateVector2KeyFrameAnimation();
            clipCornerAnim.InsertKeyFrame(0f, startCorner);
            clipCornerAnim.InsertKeyFrame(1f, endCorner, easing);
            clipCornerAnim.Duration = duration;

            clipGeom.StartAnimation("Offset", clipOffAnim);
            clipGeom.StartAnimation("Size", clipSizeAnim);
            clipGeom.StartAnimation("CornerRadius", clipCornerAnim);
        }

        batch.End();
        try
        {
            await Task.WhenAny(tcs.Task, Task.Delay(durationMs + 70));
        }
        finally
        {
            try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            visual.StopAnimation("Offset");
            visual.StopAnimation("Scale");
            VisualDiagnosticsHelper.ResetAndValidateVisualTransform(visual);
            try
            {
                if (clipGeom != null)
                {
                    clipGeom.StopAnimation("Offset");
                    clipGeom.StopAnimation("Size");
                    clipGeom.StopAnimation("CornerRadius");
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            visual.Clip = null;
            try { geomClip?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { clipGeom?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private void SetTheaterScrimState(bool visible, double opacity = 1.0)
    {
        if (FullscreenTheaterScrim == null)
        {
            return;
        }

        double clamped = visible ? Math.Clamp(opacity, 0.0, 1.0) : 0.0;
        _targetOpacities[FullscreenTheaterScrim] = clamped;
        var scrimVisual = ElementCompositionPreview.GetElementVisual(FullscreenTheaterScrim);
        if (scrimVisual != null)
        {
            scrimVisual.StopAnimation("Opacity");
            scrimVisual.Opacity = (float)clamped;
        }
        FullscreenTheaterScrim.Opacity = clamped;
        FullscreenTheaterScrim.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task EnterFullscreenAnimatedAsync()
    {
        if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToFullscreen || CurrentPresentationMode == PresentationMode.Fullscreen)
        {
            return;
        }
        OverlappedPresenter overlappedPresenter = AppWindow?.Presenter as OverlappedPresenter;
        if ((object)overlappedPresenter != null && overlappedPresenter.State == OverlappedPresenterState.Minimized)
        {
            return;
        }
        _wasMaximizedBeforeFullscreen = _wasMaximized || ((object)overlappedPresenter != null && overlappedPresenter.State == OverlappedPresenterState.Maximized);
        _isFullscreenTransitioning = true;
        BeginPresentationTransition(PresentationMode.TransitioningToFullscreen);
        SetTransitionHitTestShield(shieldActive: true);
        _expectedPresenterKind = AppWindowPresenterKind.FullScreen;
        Interlocked.Increment(ref _transitionFreezeGeneration);
        DisposeTransitionFreezeResources(detachCanvas: true);
        AppServices.HdrPipeline.BeginFullscreenTransition();
        LumenVideoFrameService.Instance.BeginFullscreenTransition();
        LumenUiBackdropService.Instance.BeginFullscreenTransition();
        try
        {
            MediaItem currentTrack = _playback.CurrentTrack;
            bool isVideoActive = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
            bool isStreamingPage = _isStreamingFullScreen || ContentFrame?.Content is IStreamingWebViewPage;

            if (!isVideoActive && isStreamingPage)
            {
                SetStreamingFullScreenFlag(value: true);
                ApplyStreamingFullscreenChrome(isFullScreen: true);
                ApplyPresentationUiVisuals(isFullscreen: true);
                SetDwmTransitionsDisabled(true);
                AppWindow appWindowStream = AppWindow;
                if ((object)appWindowStream == null || appWindowStream.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                {
                    SafeSetPresenter(AppWindowPresenterKind.FullScreen);
                }
                try { SystemBackdrop = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                ApplyFullscreenWindowChromeState(isFullscreen: true, forceRefresh: true);
                RefreshFullscreenStateCaches();
                await WaitForPresenterGeometrySettleAsync(expectFullscreen: true, expectedSize: ResolveFullscreenTargetViewportSize(), maxWaitMs: 180);
                return;
            }

            bool targetFrameServer = false;
            bool willReloadVideoSource = false;
            Task<(IMediaPlaybackSource? Source, int RequestVersion)>? prestartedPrepTask = null;
            Task<FreezeSnapshotData>? prestartedFreezeTask = null;
            long deferredHandoffGen = ModeSwitchCoordinator.AdvanceGeneration();

            AppWindow appWindow = AppWindow;
            bool isFromPip = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode;

            // Measure exact docked video coordinates BEFORE modifying VideoPage layout or presenter state.
            var (startDockRect, dockCornerRadius, _) = ResolveWindowedDockBounds();

            if (isVideoActive && _playback?.Session is PlaybackSession enterSession)
            {
                targetFrameServer = LumenVideoFrameService.IsVideoFrameServerNeededForPresentation(isFullscreenPresentation: true);
                willReloadVideoSource = enterSession.MediaPlayer != null &&
                    enterSession.MediaPlayer.IsVideoFrameServerEnabled != targetFrameServer;
                bool isActivelyPlaying = enterSession.MediaPlayer?.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing;
                if (willReloadVideoSource && currentTrack != null && !isActivelyPlaying)
                {
                    // When paused, pre-open replacement MediaSource + warm MF reader in parallel while zoom runs;
                    // actively playing streams switch IsVideoFrameServerEnabled inline with zero pause or keyframe seek.
                    prestartedPrepTask = enterSession.PrepareModeSwitchSourceAsync(currentTrack);
                    if (LumenVideoFrameService.Instance.HasReadyUiFrame == false &&
                        !string.IsNullOrEmpty(currentTrack.SourcePath) &&
                        File.Exists(currentTrack.SourcePath))
                    {
                        double prePos = _playback?.Session?.PositionSeconds ?? 0.0;
                        prestartedFreezeTask = PrewarmAndExtractFreezeSnapshotAsync(currentTrack.SourcePath, prePos);
                    }
                }
            }

            if (isFromPip)
            {
                _wasInPipMode = true;
                _wasFullscreenBeforePip = false;
                TransportControls.IsInPipMode = false;
                _miniPlayerInteractionTimer?.Stop();
                UpdateLayoutForPip(isPip: false);
                if (MiniPlayerGrid != null)
                {
                    MiniPlayerGrid.Visibility = Visibility.Collapsed;
                    MiniPlayerGrid.IsHitTestVisible = false;
                }
                if (MiniVideoHost != null)
                {
                    MiniVideoHost.Visibility = Visibility.Collapsed;
                }
                if (isVideoActive && FloatingVideoContainer != null && GlobalVideoPlayer != null && GlobalVideoPlayer.Parent != FloatingVideoContainer)
                {
                    ReparentGlobalVideoPlayer(FloatingVideoContainer);
                }
            }

            // Reparent LIVE GlobalVideoPlayer cleanly into FloatingVideoContainer at startDockRect with 0ms click delay.
            if (isVideoActive && FloatingVideoContainer != null && GlobalVideoPlayer != null)
            {
                VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
                if (GlobalVideoPlayer.Parent != FloatingVideoContainer)
                {
                    ReparentGlobalVideoPlayer(FloatingVideoContainer);
                }
                GlobalVideoPlayer.Width = double.NaN;
                GlobalVideoPlayer.Height = double.NaN;
                GlobalVideoPlayer.HorizontalAlignment = HorizontalAlignment.Stretch;
                GlobalVideoPlayer.VerticalAlignment = VerticalAlignment.Stretch;
                GlobalVideoPlayer.Stretch = AppServices.PlaybackViewModel.VideoStretch;
                GlobalVideoPlayer.CornerRadius = new CornerRadius(0.0);
                GlobalVideoPlayer.Margin = new Thickness(0.0);
                Canvas.SetZIndex(FloatingVideoContainer, 595);
                Grid.SetRow(FloatingVideoContainer, 0);
                Grid.SetRowSpan(FloatingVideoContainer, 2);
                if (!isFromPip && startDockRect.Width > 10.0 && startDockRect.Height > 10.0)
                {
                    FloatingVideoContainer.Margin = new Thickness(startDockRect.X, startDockRect.Y, 0.0, 0.0);
                    FloatingVideoContainer.Width = startDockRect.Width;
                    FloatingVideoContainer.Height = startDockRect.Height;
                    FloatingVideoContainer.MaxWidth = startDockRect.Width;
                    FloatingVideoContainer.MaxHeight = startDockRect.Height;
                    FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Left;
                    FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Top;
                    FloatingVideoContainer.CornerRadius = new CornerRadius(dockCornerRadius);
                }
                else
                {
                    FloatingVideoContainer.Margin = new Thickness(0.0);
                    FloatingVideoContainer.Width = double.NaN;
                    FloatingVideoContainer.Height = double.NaN;
                    FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                    FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                    FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                    FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
                    FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
                }
                FloatingVideoContainer.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0)));
                FloatingVideoContainer.Opacity = 1.0;
                FloatingVideoContainer.Visibility = Visibility.Visible;
                FloatingVideoContainer.Clip = null;
                SyncFrameServerVideoSurface();
            }

            void StartEnterTheaterAndChromeFade(int scrimMs, int chromeMs)
            {
                if (FullscreenTheaterScrim != null)
                {
                    if (ThemeHelper.IsAnimationEnabled && scrimMs > 0)
                    {
                        SetTheaterScrimState(visible: true, opacity: 0.0);
                        FullscreenTheaterScrim.Opacity = 1.0;
                        FadeElement(FullscreenTheaterScrim, 1.0, scrimMs, collapseOnHide: false);
                    }
                    else
                    {
                        SetTheaterScrimState(visible: true, opacity: 1.0);
                    }
                }

                int effectiveChromeMs = ThemeHelper.IsAnimationEnabled ? Math.Max(0, chromeMs) : 0;
                if (TransportControls != null)
                {
                    FadeElement(TransportControls, 0.0, effectiveChromeMs, collapseOnHide: false);
                }
                if (ContentFrame?.Content is VideoPage videoPageFade)
                {
                    videoPageFade.FadeQueue(0.0, effectiveChromeMs);
                }
                FadeElement(RootNavigationView, 0.0, effectiveChromeMs, collapseOnHide: false);
                if (RootNavigationView != null)
                {
                    RootNavigationView.IsHitTestVisible = false;
                }
                FadeElement(AppTitleBar, 0.0, effectiveChromeMs);
                FadeElement(VideoBackButton, 0.0, effectiveChromeMs);
                if (AppTitleBar != null) AppTitleBar.IsHitTestVisible = false;
                if (VideoBackButton != null) VideoBackButton.IsHitTestVisible = false;
            }

            if (isVideoActive && _wasMaximizedBeforeFullscreen && !isFromPip && FloatingVideoContainer != null && GlobalVideoPlayer != null)
            {
                // Window already fills work area: simultaneously dim surrounding chrome behind FullscreenTheaterScrim AND expand live video in one smooth 145ms motion.
                Size workViewport = new Size(
                    Math.Max(1.0, (RootGrid != null && RootGrid.ActualWidth > 10.0) ? RootGrid.ActualWidth : startDockRect.Width),
                    Math.Max(1.0, (RootGrid != null && RootGrid.ActualHeight > 10.0) ? RootGrid.ActualHeight : startDockRect.Height));

                StartEnterTheaterAndChromeFade(scrimMs: 110, chromeMs: 90);

                await RunUnifiedContainerMorphAsync(
                    enteringFullscreen: true,
                    startDockRect,
                    workViewport,
                    dockCornerRadius,
                    durationMs: 145);

                // Keep FloatingVideoContainer covering the viewport behind opaque black while expanding to full display outer bounds.
                FloatingVideoContainer.Margin = new Thickness(0.0);
                FloatingVideoContainer.Width = double.NaN;
                FloatingVideoContainer.Height = double.NaN;
                FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
                FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
                try { FloatingVideoContainer.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

                SetTheaterScrimState(visible: true, opacity: 1.0);
                if (RootGrid != null)
                {
                    RootGrid.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0)));
                }
                SetDwmTransitionsDisabled(true);
                SaveAndClearRowDefinitions();
                AppWindow appWindowMax = AppWindow;
                if ((object)appWindowMax == null || appWindowMax.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                {
                    SafeSetPresenter(AppWindowPresenterKind.FullScreen);
                }
                try { SystemBackdrop = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                ApplyFullscreenWindowChromeState(isFullscreen: true, forceRefresh: true);
                RefreshFullscreenStateCaches();

                Size fullViewport = ResolveFullscreenTargetViewportSize();
                await WaitForPresenterGeometrySettleAsync(expectFullscreen: true, expectedSize: fullViewport, maxWaitMs: 110);
                Canvas.SetZIndex(FloatingVideoContainer, 30);
            }
            else
            {
                // Non-maximized floating window or PiP: switch presenter behind opaque scrim, settle display bounds, then expand live video.
                int scrimFadeDelayMs = ThemeHelper.IsAnimationEnabled ? 60 : 0;
                StartEnterTheaterAndChromeFade(scrimMs: 60, chromeMs: scrimFadeDelayMs);

                if (scrimFadeDelayMs > 0)
                {
                    await Task.Delay(scrimFadeDelayMs + 2);
                }

                SetTheaterScrimState(visible: true, opacity: 1.0);
                if (RootGrid != null)
                {
                    RootGrid.Background = _cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0)));
                }

                SetDwmTransitionsDisabled(true);
                SaveAndClearRowDefinitions();
                AppWindow appWindow2 = AppWindow;
                if ((object)appWindow2 == null || appWindow2.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                {
                    SafeSetPresenter(AppWindowPresenterKind.FullScreen);
                }
                try { SystemBackdrop = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                ApplyFullscreenWindowChromeState(isFullscreen: true, forceRefresh: true);
                RefreshFullscreenStateCaches();

                Size fullViewport = ResolveFullscreenTargetViewportSize();
                await WaitForPresenterGeometrySettleAsync(expectFullscreen: true, expectedSize: fullViewport, maxWaitMs: 120);
                fullViewport = ResolveFullscreenTargetViewportSize();

                if (isVideoActive && FloatingVideoContainer != null && GlobalVideoPlayer != null)
                {
                    if (!isFromPip)
                    {
                        await RunUnifiedContainerMorphAsync(
                            enteringFullscreen: true,
                            startDockRect,
                            fullViewport,
                            dockCornerRadius,
                            durationMs: 145);
                    }
                    else
                    {
                        FloatingVideoContainer.Margin = new Thickness(0.0);
                        FloatingVideoContainer.Width = double.NaN;
                        FloatingVideoContainer.Height = double.NaN;
                        FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                        FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
                    }
                    Canvas.SetZIndex(FloatingVideoContainer, 30);
                }
                else if (FloatingVideoContainer != null)
                {
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
            }

            if (isVideoActive)
            {
                SetTheaterScrimState(visible: false);

                if (ContentFrame?.Content is VideoPage videoPageDone)
                {
                    videoPageDone.SetFullscreenPresentation(isFullscreen: true);
                }
                if (isVideoActive)
                {
                    EnsureFullscreenVideoContainerLoaded();
                }
                if (FullscreenVideoContainer != null)
                {
                    Canvas.SetZIndex(FullscreenVideoContainer, 50);
                    FullscreenVideoContainer.Visibility = Visibility.Visible;
                    FullscreenVideoContainer.RequestedTheme = ElementTheme.Dark;
                    FullscreenVideoContainer.Background = _cachedTransparentBrush ?? (_cachedTransparentBrush = new SolidColorBrush(Colors.Transparent));
                }
                if (FullscreenMetadataOverlay != null)
                {
                    Canvas.SetZIndex(FullscreenMetadataOverlay, 650);
                }

                UpdateFullscreenPlayerLayout();
                SyncFrameServerVideoSurface();
                MoveTransportControlsToFullscreenOverlay();
                ApplyFullscreenWindowChromeState(isFullscreen: true);
                ApplyPresentationUiVisuals(isFullscreen: true);

                // Single clean entrance for HUD without duplicate overwriting FadeElement calls.
                AnimateFullscreenControlsOverlay(FullscreenControlsOverlay, show: true, durationMs: 115);
                FadeElement(TransportControls, 1.0, 115.0);
                RevealFullscreenControlsAfterMorph();
            }
            else
            {
                SetTheaterScrimState(visible: false);
                SetStreamingFullScreenFlag(value: true);
                ApplyStreamingFullscreenChrome(isFullScreen: true);
                ApplyPresentationUiVisuals(isFullscreen: true);
            }

            // Transition motion is now done; clear transitioning flag and commit deferred FrameServer swap while video stays live.
            _isFullscreenTransitioning = false;
            CompletePresentationTransition(PresentationMode.Fullscreen);
            _lastFullscreenTransitionTicks = Environment.TickCount64;

            if (isVideoActive && willReloadVideoSource && _playback?.Session is PlaybackSession fsSession && currentTrack != null)
            {
                _ = ExecuteBridgedModeSwitchAsync(
                    fsSession,
                    currentTrack,
                    targetFrameServer,
                    prestartedPrepTask,
                    prestartedFreezeTask,
                    showPrepSlowBadge: false,
                    requireFullscreen: true,
                    preallocatedGen: deferredHandoffGen);
            }
            else
            {
                prestartedPrepTask = null;
            }
        }
        catch (Exception)
        {
            DisposeTransitionFreezeResources(detachCanvas: true);
        }
        finally
        {
            SetDwmTransitionsDisabled(false);
            SetTheaterScrimState(visible: false);
            bool completedNormally = !_isFullscreenTransitioning;
            _isFullscreenTransitioning = false;
            if (!completedNormally)
            {
                CompletePresentationTransition(PresentationMode.Fullscreen);
                _lastFullscreenTransitionTicks = Environment.TickCount64;
            }
            if (FloatingVideoContainer != null)
            {
                Canvas.SetZIndex(FloatingVideoContainer, 30);
                FloatingVideoContainer.Opacity = 1.0;
                Visual elementVisual3 = ElementCompositionPreview.GetElementVisual(FloatingVideoContainer);
                if (elementVisual3 != null)
                {
                    VisualDiagnosticsHelper.ResetAndValidateVisualTransform(elementVisual3);
                    elementVisual3.Opacity = 1f;
                }
            }
            AppServices.HdrPipeline.CompleteFullscreenTransition(isFullscreen: true);
            LumenVideoFrameService.Instance.CompleteFullscreenTransition(isFullscreen: true);
            LumenUiBackdropService.Instance.CompleteFullscreenTransition();
            TryRunHdrPipelineOnFullscreenPlayer();
            if (!completedNormally)
            {
                bool expectedFsFrameServer = LumenVideoFrameService.IsVideoFrameServerNeededForVideo;
                if (_playback?.Session?.MediaPlayer?.IsVideoFrameServerEnabled != expectedFsFrameServer)
                {
                    _ = ApplyLumenRefractionPreferenceAsync(expectedFsFrameServer, refreshUiTheming: false);
                }
                else
                {
                    SyncFrameServerVideoSurface();
                }
            }
            SetTransitionHitTestShield(shieldActive: false);
            ThemeHelper.StartFullscreenPopupWatcherIfPopupsOpen();
            RefreshFullscreenOverlayGlassActivity();
        }
    }

    private async Task ExitFullscreenAnimatedAsync()
    {
        if (_isFullscreenTransitioning || CurrentPresentationMode == PresentationMode.TransitioningToWindowed || CurrentPresentationMode == PresentationMode.Windowed)
        {
            return;
        }
        OverlappedPresenter obj = AppWindow?.Presenter as OverlappedPresenter;
        if (((object)obj != null && obj.State == OverlappedPresenterState.Minimized) || (_subclassHwnd != IntPtr.Zero && IsIconic(_subclassHwnd)))
        {
            return;
        }
        _isFullscreenTransitioning = true;
        BeginPresentationTransition(PresentationMode.TransitioningToWindowed);
        SetTransitionHitTestShield(shieldActive: true);
        _expectedPresenterKind = AppWindowPresenterKind.Overlapped;
        AppServices.HdrPipeline.BeginFullscreenTransition();
        LumenVideoFrameService.Instance.BeginFullscreenTransition();
        LumenUiBackdropService.Instance.BeginFullscreenTransition();
        TransportControls?.SetFullscreenPresentation(isFullscreen: false);
        try
        {
            _videoControlsTimer.Stop();
            HideMetadataOverlayGlobal();
            MediaItem currentTrack = _playback.CurrentTrack;
            bool isVideoActive = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
            bool isStreamingExit = !isVideoActive &&
                (_isStreamingFullScreen || ContentFrame?.Content is IStreamingWebViewPage);
            bool wasPlayingBeforeTransition = isVideoActive &&
                (_playback.IsPlaying || _playback.Session?.MediaPlayer?.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing);
            long initialFrameVersion = LumenVideoFrameService.Instance.FrameVersion;
            double exitResumePos = _playback?.Session?.PositionSeconds ?? 0.0;
            long freezeGen = 0;
            Task? refractionSwitchTask = null;
            Task<FreezeSnapshotData>? prestartedExitFreezeTask = null;
            bool targetFrameServer = false;
            bool willReloadVideoSource = false;

            if (isVideoActive)
            {
                targetFrameServer = LumenVideoFrameService.IsVideoFrameServerNeededForPresentation(isFullscreenPresentation: false);
                willReloadVideoSource = _playback?.Session?.MediaPlayer != null &&
                    _playback.Session.MediaPlayer.IsVideoFrameServerEnabled != targetFrameServer;
                // Only overlap cold MediaSource reload early when switching MPO -> FrameServer while paused;
                // active FrameServer <-> MPO transitions switch IsVideoFrameServerEnabled inline at dock with zero pause or skip.
                if (willReloadVideoSource && targetFrameServer && !wasPlayingBeforeTransition)
                {
                    refractionSwitchTask = ApplyLumenRefractionPreferenceAsync(targetFrameServer, refreshUiTheming: false);
                }
            }

            bool controlsWereVisible = ThemeHelper.IsAnimationEnabled &&
                                       (FullscreenControlsOverlay?.Visibility == Visibility.Visible ||
                                        (TransportControls?.Visibility == Visibility.Visible && TransportControls.Opacity > 0.01));
            if (FullscreenControlsOverlay != null)
            {
                AnimateFullscreenControlsOverlay(FullscreenControlsOverlay, show: false, durationMs: 50, collapseOnHide: true);
            }
            if (TransportControls != null &&
                TransportControls.Visibility == Visibility.Visible &&
                !isStreamingExit &&
                !_isStreamingFullScreen)
            {
                FadeElement(TransportControls, 0.0, 50.0, collapseOnHide: false);
            }
            if (FullscreenMetadataOverlay != null)
            {
                FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
            }
            if (isStreamingExit || _isStreamingFullScreen)
            {
                SetStreamingFullScreenFlag(value: false);
                ApplyStreamingFullscreenChrome(isFullScreen: false);
            }

            if (isVideoActive && FloatingVideoContainer != null && !willReloadVideoSource && !LumenVideoFrameService.Instance.HasReadyUiFrame)
            {
                if (currentTrack != null && !string.IsNullOrEmpty(currentTrack.SourcePath) && File.Exists(currentTrack.SourcePath))
                {
                    // Decode fallback freeze snapshot in parallel with shrink morph when FrameServer is off.
                    prestartedExitFreezeTask = PrewarmAndExtractFreezeSnapshotAsync(currentTrack.SourcePath, exitResumePos);
                }
            }
            else if (isVideoActive && FloatingVideoContainer != null && refractionSwitchTask != null)
            {
                freezeGen = await CaptureAndAttachTransitionFreezeAsync(currentTrack, FloatingVideoContainer, mfExtractTimeoutMs: 280);
                try { FloatingVideoContainer.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _transitionFreezeCanvas?.Invalidate();
            }

            int prePresenterDelayMs = controlsWereVisible
                ? 48
                : (_transitionFreezeBitmap != null ? 16 : 0);
            if (prePresenterDelayMs > 0)
            {
                await Task.Delay(prePresenterDelayMs);
            }

            if (FloatingVideoContainer != null && isVideoActive)
            {
                Canvas.SetZIndex(FloatingVideoContainer, 595);
            }
            SetTheaterScrimState(visible: true, opacity: 1.0);

            SetDwmTransitionsDisabled(true);
            bool shouldMaximize = _wasMaximizedBeforeFullscreen || _wasMaximizedBeforePip;
            AppWindow appWindow = AppWindow;
            if ((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.Overlapped)
            {
                PrepareExtendedTitleBarForWindowedExit(isPipTarget: false);
                if (shouldMaximize)
                {
                    BeginMaximizedExitOverlappedLock();
                }
                try
                {
                    SafeSetPresenter(AppWindowPresenterKind.Overlapped);
                }
                finally
                {
                    EndMaximizedExitOverlappedLock();
                }
            }
            if (AppWindow?.Presenter is OverlappedPresenter overlappedPresenter)
            {
                overlappedPresenter.IsResizable = true;
                overlappedPresenter.IsMaximizable = true;
                overlappedPresenter.IsMinimizable = true;
                if ((_subclassHwnd == IntPtr.Zero || !IsIconic(_subclassHwnd)) && overlappedPresenter.State != OverlappedPresenterState.Minimized)
                {
                    if (shouldMaximize)
                    {
                        overlappedPresenter.Maximize();
                        _wasMaximizedBeforePip = false;
                    }
                    else
                    {
                        overlappedPresenter.Restore();
                        if (_prePipWindowSize.HasValue || _wasInPipMode)
                        {
                            RestorePrePipWindowBounds();
                        }
                    }
                    _wasFullscreenBeforePip = false;
                }
            }

            RefreshFullscreenStateCaches();
            ApplyFullscreenWindowChromeState(isFullscreen: false, forceRefresh: true, isPipTarget: false);

            // Restore windowed chrome, backdrop, and VideoPage layout underneath the black curtain BEFORE measuring shrink destination.
            if (FullscreenVideoContainer != null)
            {
                FullscreenVideoContainer.Visibility = Visibility.Collapsed;
            }
            if (FullscreenControlsOverlay != null)
            {
                FullscreenControlsOverlay.Visibility = Visibility.Collapsed;
            }

            RestoreRowDefinitions();
            MoveTransportControlsToNormalLayout();
            AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
            ApplyBackdrop(backdropType);
            UpdateRootGridBackground();
            ApplyPresentationUiVisuals(isFullscreen: false);
            ThemeHelper.StopFullscreenPopupWatcher();
            ThemeHelper.InvalidateSubMenuGeometryCache();

            if (ContentFrame?.Content is VideoPage videoPagePrep && !videoPagePrep.IsNavigatedFrom)
            {
                videoPagePrep.SetFullscreenPresentation(isFullscreen: false, deferQueueReveal: true);
            }

            Size? expectedExitSize = shouldMaximize ? ResolveOverlappedWorkAreaViewportSize() : null;
            await WaitForPresenterGeometrySettleAsync(
                expectFullscreen: false,
                expectedSize: expectedExitSize,
                expectMaximizedOverlapped: shouldMaximize,
                maxWaitMs: 120);

            if (shouldMaximize)
            {
                RestoreSavedNormalPlacementIfClobbered();
            }

            // Synchronize responsive NavigationView pane width BEFORE resolving settled dock bounds
            // so VideoPlayerHost never shifts after the shrink morph docks.
            ScheduleNavPaneResponsiveness(RootGrid?.ActualWidth ?? 0.0, immediate: true);
            try { RootGrid?.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

            // Explicitly reference TransportControls.MiniPlayerHost in exit path and resolve exact settled dock bounds.
            var (targetDockRect, dockCornerRadius, targetIsVideoPage) = ResolveWindowedDockBounds();
            if (!targetIsVideoPage && TransportControls?.MiniPlayerHost is FrameworkElement miniHost && miniHost.IsLoaded)
            {
                // Dock coordinates already resolved accurately via settled MiniPlayerHost layout.
                _ = miniHost;
            }

            if (FloatingVideoContainer != null)
            {
                Canvas.SetZIndex(FloatingVideoContainer, 595);
            }

            void PrepareElementForSyncedReveal(UIElement? el)
            {
                if (el == null) return;
                el.Visibility = Visibility.Visible;
                el.IsHitTestVisible = true;
                if (ThemeHelper.IsAnimationEnabled)
                {
                    var vis = ElementCompositionPreview.GetElementVisual(el);
                    if (vis != null)
                    {
                        vis.StopAnimation("Opacity");
                        vis.Opacity = 0f;
                    }
                }
            }

            if (RootNavigationView != null)
            {
                PrepareElementForSyncedReveal(RootNavigationView);
                UpdateNavigationViewLayoutDeferred();
            }
            if (AppTitleBar != null)
            {
                AppTitleBar.Height = 48.0;
                PrepareElementForSyncedReveal(AppTitleBar);
            }
            UpdateTitleBarLayout();
            UpdateTransportBarVisibility();
            if (TransportControls != null && TransportControls.Visibility == Visibility.Visible)
            {
                PrepareElementForSyncedReveal(TransportControls);
            }

            if (FullscreenTheaterScrim != null)
            {
                FadeElement(FullscreenTheaterScrim, 0.0, 115.0, collapseOnHide: true);
            }
            if (ContentFrame?.Content is VideoPage videoPageReveal && !videoPageReveal.IsNavigatedFrom)
            {
                videoPageReveal.FadeQueue(1.0, 115);
            }
            if (RootNavigationView != null)
            {
                FadeElement(RootNavigationView, 1.0, 115.0);
            }
            if (AppTitleBar != null)
            {
                FadeElement(AppTitleBar, 1.0, 115.0);
            }
            if (TransportControls != null && TransportControls.Visibility == Visibility.Visible)
            {
                FadeElement(TransportControls, 1.0, 115.0);
            }

            if (isVideoActive)
            {
                double fullW = (RootGrid != null && RootGrid.ActualWidth > 0.0) ? RootGrid.ActualWidth : 1280.0;
                double fullH = (RootGrid != null && RootGrid.ActualHeight > 0.0) ? RootGrid.ActualHeight : 720.0;
                await RunUnifiedContainerMorphAsync(
                    enteringFullscreen: false,
                    targetDockRect,
                    new Size(fullW, fullH),
                    dockCornerRadius,
                    durationMs: 145);
            }

            if (FloatingVideoContainer != null)
            {
                Canvas.SetZIndex(FloatingVideoContainer, targetIsVideoPage ? 30 : 595);
            }

            if (isVideoActive &&
                ActiveVideoStagePage is { } stageDock &&
                stageDock.GetVideoHostPanel() is Panel hostPanel)
            {
                if (freezeGen == 0)
                {
                    if (prestartedExitFreezeTask != null)
                    {
                        freezeGen = await CaptureAndAttachTransitionFreezeAsync(
                            currentTrack,
                            FloatingVideoContainer,
                            mfExtractTimeoutMs: prestartedExitFreezeTask.IsCompleted ? 50 : 120,
                            prestartedSnapshotTask: prestartedExitFreezeTask);
                    }
                    else if ((willReloadVideoSource && !targetFrameServer) || LumenVideoFrameService.Instance.HasReadyUiFrame)
                    {
                        freezeGen = await CaptureAndAttachTransitionFreezeAsync(
                            currentTrack,
                            hostPanel,
                            mfExtractTimeoutMs: 280);
                    }
                }

                try
                {
                    bool reparentedToHost = GlobalVideoPlayer.Parent != hostPanel;
                    if (reparentedToHost)
                    {
                        if (GlobalVideoPlayer.Parent is Panel p) p.Children.Remove(GlobalVideoPlayer);
                        else if (GlobalVideoPlayer.Parent is Border b) b.Child = null;
                        else if (GlobalVideoPlayer.Parent is ContentControl cc) cc.Content = null;
                        if (GlobalVideoPlayer.Parent == null && !hostPanel.Children.Contains(GlobalVideoPlayer))
                        {
                            hostPanel.Children.Insert(0, GlobalVideoPlayer);
                        }
                    }
                    if (freezeGen != 0)
                    {
                        AttachTransitionFreezeToHost(hostPanel);
                    }
                    if (FloatingVideoContainer != null)
                    {
                        VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
                        FloatingVideoContainer.Visibility = Visibility.Collapsed;
                        FloatingVideoContainer.Width = double.NaN;
                        FloatingVideoContainer.Height = double.NaN;
                        FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                        FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                        FloatingVideoContainer.Margin = new Thickness(0.0);
                        FloatingVideoContainer.Clip = null;
                        Canvas.SetZIndex(FloatingVideoContainer, 10);
                    }
                    GlobalVideoPlayer.Width = double.NaN;
                    GlobalVideoPlayer.Height = double.NaN;
                    GlobalVideoPlayer.HorizontalAlignment = HorizontalAlignment.Stretch;
                    GlobalVideoPlayer.VerticalAlignment = VerticalAlignment.Stretch;
                    GlobalVideoPlayer.Stretch = AppServices.PlaybackViewModel.VideoStretch;
                    GlobalVideoPlayer.CornerRadius = new CornerRadius(0.0);
                    GlobalVideoPlayer.Margin = new Thickness(0.0);
                    GlobalVideoPlayer.Visibility = Visibility.Visible;
                    GlobalVideoPlayer.IsHitTestVisible = true;
                    if (reparentedToHost && !willReloadVideoSource && !targetFrameServer)
                    {
                        ScheduleMpoSurfaceRebindIfNeeded(reparented: true, crossedMiniStageBoundary: false);
                    }
                }
                catch (Exception reparentEx)
                {
                    LumiereDiagnosticsLogger.Log($"[ExitFullscreenAnimatedAsync] Reparent error: {reparentEx.Message}");
                }
            }
            else if (FloatingVideoContainer != null)
            {
                if (isVideoActive)
                {
                    if (freezeGen == 0 && ((willReloadVideoSource && !targetFrameServer) || LumenVideoFrameService.Instance.HasReadyUiFrame))
                    {
                        freezeGen = await CaptureAndAttachTransitionFreezeAsync(
                            currentTrack,
                            FloatingVideoContainer,
                            mfExtractTimeoutMs: 280);
                    }
                    Grid.SetRow(FloatingVideoContainer, 0);
                    Grid.SetRowSpan(FloatingVideoContainer, 2);
                    FloatingVideoContainer.Margin = new Thickness(targetDockRect.X, targetDockRect.Y, 0.0, 0.0);
                    FloatingVideoContainer.Width = targetDockRect.Width > 10.0 ? targetDockRect.Width : 80.0;
                    FloatingVideoContainer.Height = targetDockRect.Height > 10.0 ? targetDockRect.Height : 48.0;
                    FloatingVideoContainer.MaxWidth = FloatingVideoContainer.Width;
                    FloatingVideoContainer.MaxHeight = FloatingVideoContainer.Height;
                    FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Left;
                    FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Top;
                    FloatingVideoContainer.CornerRadius = new CornerRadius(dockCornerRadius);
                    FloatingVideoContainer.Clip = null;
                    VisualDiagnosticsHelper.ApplyRoundedCornerClip(
                        FloatingVideoContainer,
                        dockCornerRadius,
                        ref _floatingMiniPlayerClip,
                        (float)FloatingVideoContainer.Width,
                        (float)FloatingVideoContainer.Height);
                    Canvas.SetZIndex(FloatingVideoContainer, 595);
                    FloatingVideoContainer.Visibility = Visibility.Visible;
                    SyncFloatingVideoPlayer(force: true);
                }
                else
                {
                    VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
            }

            if (isVideoActive && willReloadVideoSource && refractionSwitchTask == null && _playback?.Session is PlaybackSession exitInlineSession)
            {
                if (exitInlineSession.TryToggleFrameServerInline(targetFrameServer))
                {
                    if (!targetFrameServer)
                    {
                        RebindMpoVideoSurface(exitInlineSession.MediaPlayer);
                    }
                    willReloadVideoSource = false;
                }
                else
                {
                    refractionSwitchTask = ApplyLumenRefractionPreferenceAsync(targetFrameServer, refreshUiTheming: false);
                }
            }

            if (isVideoActive)
            {
                SyncFrameServerVideoSurface();
            }

            UpdateRootGridBackground();

            // Shrink morph and dock are finished; release interaction lock immediately while background handoff finishes behind the video freeze overlay.
            EndMaximizedExitOverlappedLock();
            SetDwmTransitionsDisabled(false);
            SetTheaterScrimState(visible: false);
            _isFullscreenTransitioning = false;
            CompletePresentationTransition(PresentationMode.Windowed, false);
            TransportControls?.RefreshResponsiveLayout();
            _lastFullscreenTransitionTicks = Environment.TickCount64;
            SetCursorVisibility(visible: true);
            AppServices.HdrPipeline.CompleteFullscreenTransition(isFullscreen: false);
            LumenVideoFrameService.Instance.CompleteFullscreenTransition(isFullscreen: false);
            LumenUiBackdropService.Instance.SetSuppressUiCapture(ContentFrame?.Content is VideoPage && isVideoActive);
            LumenUiBackdropService.Instance.CompleteFullscreenTransition();
            AppServices.HdrPipeline.SetFullscreenState(isFullscreen: false);
            TryRunHdrPipelineOnFullscreenPlayer();
            if (isVideoActive && ActiveVideoStagePage == null)
            {
                SyncFloatingVideoPlayer(force: true);
            }
            RefreshFullscreenOverlayGlassActivity();
            SetTransitionHitTestShield(shieldActive: false);

            if (isVideoActive && (freezeGen != 0 || refractionSwitchTask != null))
            {
                _ = WaitForPlaybackSurfaceReadyAndDismissFreezeAsync(
                    freezeGen,
                    refractionSwitchTask,
                    targetFrameServer,
                    wasPlayingBeforeTransition,
                    willReloadVideoSource,
                    initialFrameVersion,
                    seekPositionSeconds: exitResumePos);
            }
        }
        catch (Exception)
        {
            DisposeTransitionFreezeResources(detachCanvas: true);
        }
        finally
        {
            bool completedNormally = !_isFullscreenTransitioning;
            EndMaximizedExitOverlappedLock();
            SetDwmTransitionsDisabled(false);
            SetTheaterScrimState(visible: false);
            _isFullscreenTransitioning = false;
            ModeSwitchCoordinator.AdvanceGeneration();
            SetSwitchingControlsIndicatorVisible(false);
            _wasMaximizedBeforeFullscreen = false;
            _wasInPipMode = false;
            _expectedPresenterKind = AppWindowPresenterKind.Overlapped;
            if (!completedNormally)
            {
                CompletePresentationTransition(PresentationMode.Windowed, false);
                TransportControls?.RefreshResponsiveLayout();
                _lastFullscreenTransitionTicks = Environment.TickCount64;
                SetCursorVisibility(visible: true);
                AppServices.HdrPipeline.CompleteFullscreenTransition(isFullscreen: false);
                LumenVideoFrameService.Instance.CompleteFullscreenTransition(isFullscreen: false);
                LumenUiBackdropService.Instance.SetSuppressUiCapture(ContentFrame?.Content is VideoPage && IsVideoPlaybackActive);
                LumenUiBackdropService.Instance.CompleteFullscreenTransition();
                AppServices.HdrPipeline.SetFullscreenState(isFullscreen: false);
                RefreshFullscreenOverlayGlassActivity();
                bool expectedWinFrameServer = LumenVideoFrameService.IsVideoFrameServerNeededForVideo;
                if (_playback?.Session?.MediaPlayer?.IsVideoFrameServerEnabled != expectedWinFrameServer)
                {
                    _ = ApplyLumenRefractionPreferenceAsync(expectedWinFrameServer);
                }
                else
                {
                    SyncFrameServerVideoSurface();
                }
            }
            SetTransitionHitTestShield(shieldActive: false);
        }
    }

    public void SetChromeVisibility(bool visible)
    {
        if (RootNavigationView != null)
        {
            RootNavigationView.Visibility = ((!visible) ? Visibility.Collapsed : Visibility.Visible);
        }
        if (AppTitleBar != null)
        {
            AppTitleBar.Visibility = ((!visible) ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject? parent, string? name = null) where T : DependencyObject
    {
        if (parent == null)
        {
            return null;
        }
        try
        {
            int childrenCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childrenCount; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T result && (name == null || (child is FrameworkElement frameworkElement && frameworkElement.Name == name)))
                {
                    return result;
                }
                T val = FindVisualChild<T>(child, name);
                if (val != null)
                {
                    return val;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }

    private void ApplyContentGridEdgeStyling()
    {
        try
        {
            if ((object)_contentGrid == null)
            {
                _contentGrid = FindVisualChild<Grid>((DependencyObject?)(((object)_rootSplitView) ?? ((object)RootNavigationView)), "ContentGrid");
            }
            if (_contentGrid != null)
            {
                _contentGrid.CornerRadius = new CornerRadius(0.0);
            }
            if (_rootSplitView != null)
            {
                _rootSplitView.CornerRadius = new CornerRadius(0.0);
            }
        }
        catch (Exception)
        {
        }
    }

    private PathGeometry? _streamTwitchOutlineGeom;
    private PathGeometry? _streamTwitchFilledGeom;
    private PathGeometry? _flyoutTwitchOutlineGeom;
    private PathGeometry? _flyoutTwitchFilledGeom;
    private PathGeometry? _streamNetflixOutlineGeom;
    private PathGeometry? _streamNetflixFilledGeom;
    private PathGeometry? _flyoutNetflixOutlineGeom;
    private PathGeometry? _flyoutNetflixFilledGeom;
    private PathGeometry? _streamPrimeOutlineGeom;
    private PathGeometry? _streamPrimeFilledGeom;
    private PathGeometry? _flyoutPrimeOutlineGeom;
    private PathGeometry? _flyoutPrimeFilledGeom;

    private void ApplyTwitchNavIcons(bool isStreamTwitch, Brush twitchBrandBrush, bool includeStreamNavIcon)
    {
        if (includeStreamNavIcon)
        {
            StreamingWebViewHelper.UpdateTwitchControllerIcon(
                StreamTwitchNavIcon,
                isStreamTwitch,
                twitchBrandBrush,
                ref _streamTwitchOutlineGeom,
                ref _streamTwitchFilledGeom);
        }

        StreamingWebViewHelper.UpdateTwitchControllerIcon(
            FlyoutTwitchNavIcon,
            isStreamTwitch,
            twitchBrandBrush,
            ref _flyoutTwitchOutlineGeom,
            ref _flyoutTwitchFilledGeom);
    }

    private void ApplyNetflixNavIcons(bool isStreamNetflix, Brush netflixBrandBrush, bool includeStreamNavIcon)
    {
        if (includeStreamNavIcon)
        {
            StreamingWebViewHelper.UpdateNetflixIcon(
                StreamNetflixNavIcon,
                isStreamNetflix,
                netflixBrandBrush,
                ref _streamNetflixOutlineGeom,
                ref _streamNetflixFilledGeom);
        }

        StreamingWebViewHelper.UpdateNetflixIcon(
            FlyoutNetflixNavIcon,
            isStreamNetflix,
            netflixBrandBrush,
            ref _flyoutNetflixOutlineGeom,
            ref _flyoutNetflixFilledGeom);
    }

    private void ApplyPrimeVideoNavIcons(bool isStreamPrimeVideo, Brush primeBrandBrush, bool includeStreamNavIcon)
    {
        if (includeStreamNavIcon)
        {
            StreamingWebViewHelper.UpdatePrimeVideoIcon(
                StreamPrimeVideoNavIcon,
                isStreamPrimeVideo,
                primeBrandBrush,
                ref _streamPrimeOutlineGeom,
                ref _streamPrimeFilledGeom);
        }

        StreamingWebViewHelper.UpdatePrimeVideoIcon(
            FlyoutPrimeVideoNavIcon,
            isStreamPrimeVideo,
            primeBrandBrush,
            ref _flyoutPrimeOutlineGeom,
            ref _flyoutPrimeFilledGeom);
    }

    public void UpdateNavIconsState(string? activeTag = null)
    {
        if (!string.IsNullOrEmpty(activeTag))
        {
            _currentActiveNavTag = activeTag;
        }
        try
        {
            Brush accentBrush = GetNavAccentBrush();
            Brush neutralBrush = GetNavNeutralBrush();
            Brush youTubeBrandBrush = GetYouTubeBrandBrush();
            Brush twitchBrandBrush = GetTwitchBrandBrush();
            Brush netflixBrandBrush = GetNetflixBrandBrush();
            Brush primeVideoBrandBrush = GetPrimeVideoBrandBrush();
            string text = _currentActiveNavTag?.ToLowerInvariant() ?? "home";
            bool isHome = text == "home";
            bool isMusic = text == "music";
            bool isVideos = text == "videos";
            bool isPlaylists = text == "playlists";
            bool isNowPlaying = text == "nowplaying";
            bool isStreaming = text.StartsWith("stream");
            bool isLumex = text == "lumex";
            bool isStreamMusic = text == "streammusic" || (text == "streaming" && (ContentFrame?.Content is StreamingMusicPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingMusicPage)));
            bool isStreamMovies = text == "streammovies" || (text == "streaming" && (ContentFrame?.Content is StreamingMoviesPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingMoviesPage)));
            bool isStreamTvShows = text == "streamtvshows" || (text == "streaming" && (ContentFrame?.Content is StreamingTvShowsPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingTvShowsPage)));
            bool isStreamYouTube = text == "streamyoutube" || (text == "streaming" && (ContentFrame?.Content is StreamingYouTubePage || ContentFrame?.CurrentSourcePageType == typeof(StreamingYouTubePage)));
            bool isStreamTwitch = text == "streamtwitch" || (text == "streaming" && (ContentFrame?.Content is StreamingTwitchPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingTwitchPage)));
            bool isStreamNetflix = text == "streamnetflix" || (text == "streaming" && (ContentFrame?.Content is StreamingNetflixPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingNetflixPage)));
            bool isStreamPrimeVideo = text == "streamprimevideo" || (text == "streaming" && (ContentFrame?.Content is StreamingPrimeVideoPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingPrimeVideoPage)));
            bool isStreamSports = text == "streamsports" || (text == "streaming" && (ContentFrame?.Content is StreamingSportsPage || ContentFrame?.CurrentSourcePageType == typeof(StreamingSportsPage)));
            bool isSettings = text == "settings";
            if (SearchAnimatedIcon != null)
            {
                SearchAnimatedIcon.Foreground = neutralBrush;
            }
            if (HomeNavIcon != null)
            {
                HomeNavIcon.Glyph = isHome ? "\uEA8A" : "\uE80F";
                HomeNavIcon.Foreground = isHome ? accentBrush : neutralBrush;
            }
            if (MusicNavIcon != null)
            {
                MusicNavIcon.Glyph = isMusic ? "\uEC4F" : "\uE8D6";
                MusicNavIcon.Foreground = isMusic ? accentBrush : neutralBrush;
            }
            if (VideoNavIcon != null)
            {
                VideoNavIcon.Glyph = "\uE8B2";
                VideoNavIcon.Foreground = isVideos ? accentBrush : neutralBrush;
            }
            if (PlaylistsNavIcon != null)
            {
                PlaylistsNavIcon.Glyph = "\uE93C";
                PlaylistsNavIcon.Foreground = isPlaylists ? accentBrush : neutralBrush;
            }
            if (NowPlayingNavIcon != null)
            {
                NowPlayingNavIcon.Glyph = "\uF5B0";
                NowPlayingNavIcon.Foreground = isNowPlaying ? accentBrush : neutralBrush;
            }
            if (StreamingNavIcon != null)
            {
                StreamingNavIcon.Glyph = "\uE93E";
                StreamingNavIcon.Foreground = isStreaming ? accentBrush : neutralBrush;
            }
            if (StreamMusicNavIcon != null)
            {
                StreamMusicNavIcon.Glyph = isStreamMusic ? "\uEC4F" : "\uE8D6";
                StreamMusicNavIcon.Foreground = isStreamMusic ? accentBrush : neutralBrush;
            }
            if (StreamMoviesNavIcon != null)
            {
                StreamMoviesNavIcon.Glyph = "\uE8B2";
                StreamMoviesNavIcon.Foreground = isStreamMovies ? accentBrush : neutralBrush;
            }
            if (StreamTvShowsNavIcon != null)
            {
                StreamTvShowsNavIcon.Glyph = isStreamTvShows ? "\uEC77" : "\uE7F4";
                StreamTvShowsNavIcon.Foreground = isStreamTvShows ? accentBrush : neutralBrush;
            }
            if (StreamYouTubeNavIcon != null)
            {
                StreamYouTubeNavIcon.Glyph = isStreamYouTube ? "\uEA0C" : "\uE714";
                StreamYouTubeNavIcon.Foreground = youTubeBrandBrush;
            }
            ApplyTwitchNavIcons(isStreamTwitch, twitchBrandBrush, includeStreamNavIcon: true);
            ApplyNetflixNavIcons(isStreamNetflix, netflixBrandBrush, includeStreamNavIcon: true);
            ApplyPrimeVideoNavIcons(isStreamPrimeVideo, primeVideoBrandBrush, includeStreamNavIcon: true);
            if (StreamSportsNavIcon != null)
            {
                StreamSportsNavIcon.Glyph = "\uF131";
                StreamSportsNavIcon.Foreground = isStreamSports ? accentBrush : neutralBrush;
            }
            if (SettingsNavAnimatedIcon != null)
            {
                SettingsNavAnimatedIcon.Foreground = isSettings ? accentBrush : neutralBrush;
            }
            if (LumexNavIcon != null)
            {
                LumexNavIcon.Glyph = "\uE968";
                LumexNavIcon.Foreground = isLumex ? accentBrush : neutralBrush;
            }
            // Keep label Foreground unified across standard items and custom-templated items
            // (StreamingNavItem / NavLumexItem) so no item ever flips polarity against the manual theme.
            foreach (var navItem in EnumerateAllNavigationViewItems())
            {
                bool isActiveItem = ReferenceEquals(navItem, RootNavigationView?.SelectedItem) || navItem.IsSelected;
                Brush targetFg = isActiveItem ? accentBrush : neutralBrush;
                if (!ReferenceEquals(navItem.Foreground, targetFg))
                {
                    navItem.Foreground = targetFg;
                }
            }
            if (FlyoutMusicNavIcon != null)
            {
                FlyoutMusicNavIcon.Glyph = isStreamMusic ? "\uEC4F" : "\uE8D6";
                FlyoutMusicNavIcon.Foreground = isStreamMusic ? accentBrush : neutralBrush;
            }
            if (FlyoutMusicText != null)
            {
                FlyoutMusicText.Foreground = isStreamMusic ? accentBrush : neutralBrush;
            }
            if (FlyoutMoviesNavIcon != null)
            {
                FlyoutMoviesNavIcon.Glyph = "\uE8B2";
                FlyoutMoviesNavIcon.Foreground = isStreamMovies ? accentBrush : neutralBrush;
            }
            if (FlyoutMoviesText != null)
            {
                FlyoutMoviesText.Foreground = isStreamMovies ? accentBrush : neutralBrush;
            }
            if (FlyoutTvShowsNavIcon != null)
            {
                FlyoutTvShowsNavIcon.Glyph = isStreamTvShows ? "\uEC77" : "\uE7F4";
                FlyoutTvShowsNavIcon.Foreground = isStreamTvShows ? accentBrush : neutralBrush;
            }
            if (FlyoutTvShowsText != null)
            {
                FlyoutTvShowsText.Foreground = isStreamTvShows ? accentBrush : neutralBrush;
            }
            if (FlyoutYouTubeNavIcon != null)
            {
                FlyoutYouTubeNavIcon.Glyph = isStreamYouTube ? "\uEA0C" : "\uE714";
                FlyoutYouTubeNavIcon.Foreground = youTubeBrandBrush;
            }
            if (FlyoutYouTubeText != null)
            {
                FlyoutYouTubeText.Foreground = isStreamYouTube ? accentBrush : neutralBrush;
            }
            if (FlyoutTwitchText != null)
            {
                FlyoutTwitchText.Foreground = isStreamTwitch ? accentBrush : neutralBrush;
            }
            if (FlyoutNetflixText != null)
            {
                FlyoutNetflixText.Foreground = isStreamNetflix ? accentBrush : neutralBrush;
            }
            if (FlyoutPrimeVideoText != null)
            {
                FlyoutPrimeVideoText.Foreground = isStreamPrimeVideo ? accentBrush : neutralBrush;
            }
            if (FlyoutSportsNavIcon != null)
            {
                FlyoutSportsNavIcon.Glyph = "\uF131";
                FlyoutSportsNavIcon.Foreground = isStreamSports ? accentBrush : neutralBrush;
            }
            if (FlyoutSportsText != null)
            {
                FlyoutSportsText.Foreground = isStreamSports ? accentBrush : neutralBrush;
            }
            UpdateStreamingFlyoutSelection();
            UpdateNavigationRailItemPills();
        }
        catch (Exception)
        {
        }
    }

    private Brush GetNavAccentBrush()
    {
        try
        {
            if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var value) && value is Brush result)
            {
                return result;
            }
            return new SolidColorBrush(ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default);
        }
        catch
        {
            return new SolidColorBrush(Colors.DodgerBlue);
        }
    }

    private Brush GetNavNeutralBrush()
    {
        try
        {
            if (ThemeResourceHelper.TryGetThemeBrush("TextFillColorPrimaryBrush", out Brush brush))
            {
                return brush;
            }
            return new SolidColorBrush((ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark) ? Colors.White : Colors.Black);
        }
        catch
        {
            return new SolidColorBrush((ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark) ? Colors.White : Colors.Black);
        }
    }

    private Brush GetYouTubeBrandBrush()
    {
        try
        {
            if (Application.Current.Resources.TryGetValue("YouTubeBrandBrush", out var value) && value is Brush result)
            {
                return result;
            }
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, 0, 0));
        }
        catch
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, 0, 0));
        }
    }

    private Brush GetTwitchBrandBrush()
    {
        try
        {
            if (Application.Current.Resources.TryGetValue("TwitchBrandBrush", out var value) && value is Brush result)
            {
                return result;
            }
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 145, 70, byte.MaxValue));
        }
        catch
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 145, 70, byte.MaxValue));
        }
    }

    private Brush GetNetflixBrandBrush()
    {
        try
        {
            if (Application.Current.Resources.TryGetValue("NetflixBrandBrush", out var value) && value is Brush result)
            {
                return result;
            }
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 229, 9, 20));
        }
        catch
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 229, 9, 20));
        }
    }

    private Brush GetPrimeVideoBrandBrush()
    {
        try
        {
            if (Application.Current.Resources.TryGetValue("PrimeVideoBrandBrush", out var value) && value is Brush result)
            {
                return result;
            }
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 0, 168, 225));
        }
        catch
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 0, 168, 225));
        }
    }

    private void OnRootNavigationViewLoaded(object sender, RoutedEventArgs e)
    {
        UpdateNavIconsState(_currentActiveNavTag);
        _rootSplitView = FindVisualChild<SplitView>(RootNavigationView);
        if (_rootSplitView != null)
        {
            _paneRoot = FindVisualChild<Grid>(_rootSplitView, "PaneRoot");
            _contentGrid = FindVisualChild<Grid>(_rootSplitView, "ContentGrid");
            _lightDismissLayer = FindVisualChild<Rectangle>(_rootSplitView, "LightDismissLayer");
            if (_paneRoot != null && !_capturedOrigPaneClip)
            {
                _origPaneRootClip = _paneRoot.Clip;
                _capturedOrigPaneClip = true;
            }
        }
        else
        {
            _contentGrid = FindVisualChild<Grid>(RootNavigationView, "ContentGrid");
        }
        EnsureMenuItemsHostResolved();
        ApplyContentGridEdgeStyling();
        HookNavigationRailPillTracking();
        UpdateNavigationPaneTheming();
        ApplyNavPaneResponsiveness(RootGrid?.ActualWidth > 0 ? RootGrid.ActualWidth : (AppWindow?.Size.Width ?? 1280.0));
        if (TitleBarBrandIcon != null)
        {
            AppIconHelper.RegisterBrandIcon(TitleBarBrandIcon);
        }
        if (CenteredBrandIcon != null)
        {
            AppIconHelper.RegisterBrandIcon(CenteredBrandIcon);
        }
    }

    private static readonly SolidColorBrush s_transparentNavBrush = new(Colors.Transparent);
    private static readonly SolidColorBrush s_scrimDarkBrush = new(Microsoft.UI.ColorHelper.FromArgb(32, 0, 0, 0));
    private static readonly SolidColorBrush s_scrimLightBrush = new(Microsoft.UI.ColorHelper.FromArgb(22, 0, 0, 0));
    private static readonly SolidColorBrush s_scrimGlassDarkBrush = new(Microsoft.UI.ColorHelper.FromArgb(96, 0, 0, 0));
    private static readonly SolidColorBrush s_scrimGlassLightBrush = new(Microsoft.UI.ColorHelper.FromArgb(44, 0, 0, 0));

    private Brush? _cachedOverlayBrush;
    private AppThemeBackdrop _cachedOverlayBackdrop;
    private ElementTheme _cachedOverlayTheme;
    private bool _cachedOverlayIsLight;
    private AccentColorOption _cachedOverlayAccent;
    private bool _cachedOverlayIsVideo;
    private StudioNavRailStyle _cachedOverlayStudioNav;
    private AppThemeBackdrop _cachedOverlayStudioBase;
    private long _cachedOverlayLgKey;

    private Brush? _cachedOverlayBorderBrush;
    private AppThemeBackdrop _cachedBorderBackdrop;
    private ElementTheme _cachedBorderTheme;
    private StudioNavRailStyle _cachedBorderStudioNav;

    private WeakReference<FrameworkElement>? _lastClearedPageRef;
    private double _lastClearedBottom = double.NaN;
    private double _lastClearedLeft = double.NaN;

    private sealed record BoxedThickness(Thickness Value);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, BoxedThickness> _originalPageScrollBottomMargins = new();

    private bool IsWindowedOptionARailActive()
    {
        if (RootNavigationView == null ||
            AppServices.Settings.Current.BackdropType != AppThemeBackdrop.Lumen ||
            IsFullscreenVideoActive ||
            _isStreamingFullScreen ||
            ContentFrame?.Content is VideoPage)
        {
            return false;
        }
        AppWindow? appWindow = AppWindow;
        bool isAppFullScreen = (object)appWindow != null &&
            (appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen ||
             appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay);
        if (isAppFullScreen)
        {
            return false;
        }
        // Option A applies to the windowed desktop Navigation Rail; Maximized/Fullscreen uses Option B.
        return !IsAppMaximized &&
               !RootNavigationView.IsPaneOpen &&
               RootNavigationView.IsPaneVisible &&
               RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact;
    }

    private double GetEffectiveTransportBarBottomClearance()
    {
        if (_isStreamingFullScreen || IsFullscreenVideoActive)
        {
            return 0.0;
        }
        if (TransportControls == null || TransportControls.Visibility != Visibility.Visible)
        {
            return 0.0;
        }
        return TransportControls.ActualHeight > 10 ? TransportControls.ActualHeight : 120.0;
    }

    public void UpdateTransportBarHeightSpacing()
    {
        try
        {
            double barHeight = GetEffectiveTransportBarBottomClearance();

            var activeBackdrop = AppServices.Settings.Current.BackdropType;
            bool isStudioFrostedBar = activeBackdrop == AppThemeBackdrop.BackdropStudio
                && AppServices.Settings.Current.StudioTransportBar == StudioTransportBarStyle.FrostedAcrylic;
            bool isTextHeavyPage =
                ContentFrame?.Content is SettingsPage or LumexSettingsPage or PlaylistsPage;
            bool overlapContentBehindBar =
                activeBackdrop == AppThemeBackdrop.Lumen &&
                ActiveVideoStagePage == null &&
                !(ContentFrame?.Content is VideoPage) &&
                !isTextHeavyPage &&
                barHeight > 0.0;
            // BackdropStudio FrostedAcrylic intentionally keeps RowSpan=1 (no card/poster bleed onto the scrubber).
            _ = isStudioFrostedBar;

            // Keep RootNavigationView docked inside Row 0 whenever content does not overlap behind the bar.
            // Flipping Grid.RowSpan(RootNavigationView) 1 <-> 2 mid-PaneOpening when TransportControls is visible
            // resizes NavigationView/SplitView vertically and triggers WinUI to auto-collapse the overlay pane.
            int navRowSpan = overlapContentBehindBar ? 2 : 1;
            if (RootNavigationView != null && Grid.GetRowSpan(RootNavigationView) != navRowSpan)
            {
                Grid.SetRowSpan(RootNavigationView, navRowSpan);
            }

            Thickness contentMargin = (navRowSpan == 1 || overlapContentBehindBar)
                ? new Thickness(0)
                : new Thickness(0, 0, 0, barHeight);
            if (ContentFrameHost != null && ContentFrameHost.Margin != contentMargin)
            {
                ContentFrameHost.Margin = contentMargin;
            }

            double leftRailClearance = IsWindowedOptionARailActive()
                ? (RootNavigationView?.CompactPaneLength ?? 48.0)
                : 0.0;

            UpdateActivePageBottomScrollClearance(
                ContentFrame?.Content as FrameworkElement,
                overlapContentBehindBar ? barHeight : 0.0,
                leftRailClearance);

            Thickness settingsMargin = (navRowSpan == 2 && overlapContentBehindBar) ? new Thickness(0, 0, 0, barHeight) : new Thickness(0);
            if (SettingsNavItem != null && SettingsNavItem.Margin != settingsMargin)
            {
                SettingsNavItem.Margin = settingsMargin;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UpdateActivePageBottomScrollClearance(FrameworkElement? pageRoot, double extraBottomClearance, double extraLeftClearance = 0.0)
    {
        if (pageRoot == null) return;
        if (_lastClearedPageRef != null &&
            _lastClearedPageRef.TryGetTarget(out var lastPage) &&
            ReferenceEquals(lastPage, pageRoot) &&
            _lastClearedBottom == extraBottomClearance &&
            _lastClearedLeft == extraLeftClearance)
        {
            return;
        }
        try
        {
            WalkAndApply(pageRoot);
            _lastClearedPageRef = new WeakReference<FrameworkElement>(pageRoot);
            _lastClearedBottom = extraBottomClearance;
            _lastClearedLeft = extraLeftClearance;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        void WalkAndApply(DependencyObject node)
        {
            if (node is ListViewBase listBase)
            {
                var orig = _originalPageScrollBottomMargins.GetValue(listBase, _ => new BoxedThickness(listBase.Padding)).Value;
                double targetBottom = extraBottomClearance > 0.0
                    ? Math.Max(orig.Bottom, extraBottomClearance + 12.0)
                    : orig.Bottom;
                var nextPadding = new Thickness(orig.Left + extraLeftClearance, orig.Top, orig.Right, targetBottom);
                if (listBase.Padding != nextPadding)
                {
                    listBase.Padding = nextPadding;
                }
                return;
            }

            if (node is ScrollViewer sv &&
                sv.VerticalScrollMode != ScrollMode.Disabled &&
                sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
                sv.Content is FrameworkElement innerContent)
            {
                var orig = _originalPageScrollBottomMargins.GetValue(innerContent, fe => new BoxedThickness(fe.Margin)).Value;
                double targetBottom = extraBottomClearance > 0.0
                    ? orig.Bottom + extraBottomClearance
                    : orig.Bottom;
                var nextMargin = new Thickness(orig.Left + extraLeftClearance, orig.Top, orig.Right, targetBottom);
                if (innerContent.Margin != nextMargin)
                {
                    innerContent.Margin = nextMargin;
                }
                return;
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child != null)
                {
                    WalkAndApply(child);
                }
            }
        }
    }

    private Brush GetNavigationPaneOverlayBrush(AppThemeBackdrop backdrop, ElementTheme theme, bool isLight)
    {
        bool isVideo = IsVideoPlaybackActive;
        var settings = AppServices.Settings?.Current;
        AccentColorOption accent = (settings?.AccentColor).GetValueOrDefault();
        StudioNavRailStyle studioNav = (settings?.StudioNavRail).GetValueOrDefault();
        AppThemeBackdrop studioBase = backdrop == AppThemeBackdrop.BackdropStudio
            ? WindowBackdropManager.ResolveStudioWindowBase()
            : backdrop;
        long lgKey = backdrop == AppThemeBackdrop.Lumen
            ? (((long)Math.Round(LumenVideoFrameService.Instance.PassThroughFactor * 100.0)) << 16)
              ^ (long)Math.Round(LumenVideoFrameService.Instance.ActiveBlurAmount * 10.0)
            : 0L;

        if (_cachedOverlayBrush != null &&
            _cachedOverlayBackdrop == backdrop &&
            _cachedOverlayTheme == theme &&
            _cachedOverlayIsLight == isLight &&
            _cachedOverlayAccent == accent &&
            _cachedOverlayIsVideo == isVideo &&
            _cachedOverlayStudioNav == studioNav &&
            _cachedOverlayStudioBase == studioBase &&
            _cachedOverlayLgKey == lgKey)
        {
            return _cachedOverlayBrush;
        }

        _cachedOverlayBackdrop = backdrop;
        _cachedOverlayTheme = theme;
        _cachedOverlayIsLight = isLight;
        _cachedOverlayAccent = accent;
        _cachedOverlayIsVideo = isVideo;
        _cachedOverlayStudioNav = studioNav;
        _cachedOverlayStudioBase = studioBase;
        _cachedOverlayLgKey = lgKey;

        Brush brush = CreateNavigationPaneOverlayBrush(backdrop, theme, isLight, isVideo, accent);
        _cachedOverlayBrush = brush;
        return brush;
    }

    private Brush GetNavigationPaneBorderBrush(AppThemeBackdrop backdrop, ElementTheme theme)
    {
        StudioNavRailStyle studioNav = (AppServices.Settings?.Current?.StudioNavRail).GetValueOrDefault();
        if (_cachedOverlayBorderBrush != null &&
            _cachedBorderBackdrop == backdrop &&
            _cachedBorderTheme == theme &&
            _cachedBorderStudioNav == studioNav)
        {
            return _cachedOverlayBorderBrush;
        }

        _cachedBorderBackdrop = backdrop;
        _cachedBorderTheme = theme;
        _cachedBorderStudioNav = studioNav;
        _cachedOverlayBorderBrush = (backdrop == AppThemeBackdrop.BackdropStudio && studioNav == StudioNavRailStyle.Solid)
            ? ThemeHelper.GetFlyoutBorderBrush(AppThemeBackdrop.Solid, theme)
            : ThemeHelper.GetFlyoutBorderBrush(backdrop, theme);
        return _cachedOverlayBorderBrush;
    }

    private static Brush CreateOverlayAcrylicBrush(Color tintColor, Color fallbackColor, double tintOpacity, double luminosityOpacity)
    {
        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(244, fallbackColor.R, fallbackColor.G, fallbackColor.B));
        }

        return new AcrylicBrush
        {
            AlwaysUseFallback = false,
            TintColor = tintColor,
            TintOpacity = tintOpacity,
            TintLuminosityOpacity = luminosityOpacity,
            FallbackColor = fallbackColor
        };
    }

    private Brush CreateNavigationPaneOverlayBrush(AppThemeBackdrop backdrop, ElementTheme theme, bool isLight, bool isVideo, AccentColorOption accentOption)
    {
        switch (backdrop)
        {
            case AppThemeBackdrop.Acrylic:
                return CreateOverlayAcrylicBrush(
                    tintColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(255, 247, 247, 252) : Microsoft.UI.ColorHelper.FromArgb(255, 22, 22, 28),
                    fallbackColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(245, 244, 244, 250) : Microsoft.UI.ColorHelper.FromArgb(242, 22, 22, 28),
                    tintOpacity: isLight ? 0.50 : 0.34,
                    luminosityOpacity: isLight ? 0.70 : 0.72);

            case AppThemeBackdrop.Lumen:
                return ThemeHelper.CreateLumenAcrylicBrush(isLight);

            case AppThemeBackdrop.Fluent:
                // Neutral Fluent 2 In-App Acrylic surface matching transient menus without accent bleed
                return CreateOverlayAcrylicBrush(
                    tintColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(255, 252, 252, 254) : Microsoft.UI.ColorHelper.FromArgb(255, 34, 34, 40),
                    fallbackColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(246, 246, 246, 249) : Microsoft.UI.ColorHelper.FromArgb(242, 32, 32, 38),
                    tintOpacity: isLight ? 0.72 : 0.64,
                    luminosityOpacity: isLight ? 0.85 : 0.74);

            case AppThemeBackdrop.CinematicAdaptive:
                if (isVideo)
                {
                    return CreateOverlayAcrylicBrush(
                        tintColor: Microsoft.UI.ColorHelper.FromArgb(255, 11, 12, 16),
                        fallbackColor: Microsoft.UI.ColorHelper.FromArgb(255, 9, 9, 11),
                        tintOpacity: 0.88,
                        luminosityOpacity: 0.92);
                }
                return CreateOverlayAcrylicBrush(
                    tintColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(255, 250, 249, 252) : Microsoft.UI.ColorHelper.FromArgb(255, 22, 22, 28),
                    fallbackColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(244, 246, 246, 250) : Microsoft.UI.ColorHelper.FromArgb(240, 20, 20, 26),
                    tintOpacity: isLight ? 0.56 : 0.40,
                    luminosityOpacity: isLight ? 0.76 : 0.74);

            case AppThemeBackdrop.BackdropStudio:
                {
                    StudioNavRailStyle navStyle = AppServices.Settings.Current.StudioNavRail;
                    AppThemeBackdrop studioBase = WindowBackdropManager.ResolveStudioWindowBase();
                    if (navStyle == StudioNavRailStyle.Solid)
                    {
                        return new SolidColorBrush(isLight
                            ? Microsoft.UI.ColorHelper.FromArgb(255, 250, 250, 252)
                            : Microsoft.UI.ColorHelper.FromArgb(255, 42, 42, 48));
                    }
                    if (navStyle == StudioNavRailStyle.Transparent)
                    {
                        return CreateNavigationPaneOverlayBrush(studioBase, theme, isLight, isVideo, accentOption);
                    }
                    // MicaAltTint: delegate directly to smoked neutral MicaAlt overlay recipe
                    return CreateNavigationPaneOverlayBrush(AppThemeBackdrop.MicaAlt, theme, isLight, isVideo, accentOption);
                }

            case AppThemeBackdrop.MicaAlt:
                {
                    // Pure neutral smoked-obsidian Acrylic matching Windows Search / transient flyouts (zero accent wash)
                    Color micaAltDark = Microsoft.UI.ColorHelper.FromArgb(255, 20, 20, 24);
                    Color micaAltLight = Microsoft.UI.ColorHelper.FromArgb(255, 244, 244, 249);
                    return CreateOverlayAcrylicBrush(
                        tintColor: isLight ? micaAltLight : micaAltDark,
                        fallbackColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(244, 244, 244, 248) : Microsoft.UI.ColorHelper.FromArgb(242, 20, 20, 24),
                        tintOpacity: isLight ? 0.56 : 0.36,
                        luminosityOpacity: isLight ? 0.74 : 0.74);
                }

            case AppThemeBackdrop.Mica:
                {
                    // Neutral smoked-charcoal Acrylic aligned with transient shell/app flyouts (zero accent wash)
                    Color micaDark = Microsoft.UI.ColorHelper.FromArgb(255, 24, 24, 30);
                    Color micaLight = Microsoft.UI.ColorHelper.FromArgb(255, 250, 249, 252);
                    return CreateOverlayAcrylicBrush(
                        tintColor: isLight ? micaLight : micaDark,
                        fallbackColor: isLight ? Microsoft.UI.ColorHelper.FromArgb(244, 248, 248, 252) : Microsoft.UI.ColorHelper.FromArgb(242, 24, 24, 30),
                        tintOpacity: isLight ? 0.54 : 0.38,
                        luminosityOpacity: isLight ? 0.76 : 0.76);
                }

            default:
                return new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(255, 250, 250, 252) : Microsoft.UI.ColorHelper.FromArgb(255, 42, 42, 48));
        }
    }

    public void UpdateNavigationPaneTheming(bool? isPaneOpen = null)
    {
        if (RootNavigationView == null)
        {
            return;
        }
        try
        {
            AppThemeBackdrop backdrop = AppServices.Settings.Current.BackdropType;
            ElementTheme theme = ThemeHelper.GetEffectiveElementTheme();
            bool isLight = ThemeHelper.ResolveIsLight(theme);
            bool paneIsOpen = isPaneOpen ?? RootNavigationView.IsPaneOpen;
            bool isCompactOrMinimal = !paneIsOpen || RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact || RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal || RootNavigationView.DisplayMode != NavigationViewDisplayMode.Expanded;
            Brush overlayPaneBrush = GetNavigationPaneOverlayBrush(backdrop, theme, isLight);
            bool canWriteNavResources = !WindowBackdropManager.IsImmutableDictionary(RootNavigationView.Resources);

            Brush defaultPaneBrush = (backdrop == AppThemeBackdrop.Mica || backdrop == AppThemeBackdrop.MicaAlt)
                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
                : (backdrop == AppThemeBackdrop.Lumen
                    ? overlayPaneBrush
                    : (backdrop == AppThemeBackdrop.Fluent || backdrop == AppThemeBackdrop.Acrylic
                        ? s_transparentNavBrush
                        : (backdrop == AppThemeBackdrop.CinematicAdaptive
                            ? (IsVideoPlaybackActive
                                ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(245, 12, 12, 16))
                                : s_transparentNavBrush)
                            : ((backdrop == AppThemeBackdrop.BackdropStudio && AppServices.Settings.Current.StudioNavRail == StudioNavRailStyle.MicaAltTint)
                                ? (WindowBackdropManager.ResolveStudioWindowBase() == AppThemeBackdrop.MicaAlt
                                    ? s_transparentNavBrush
                                    : overlayPaneBrush)
                                : ((backdrop == AppThemeBackdrop.Solid || (backdrop == AppThemeBackdrop.BackdropStudio && AppServices.Settings.Current.StudioNavRail == StudioNavRailStyle.Solid))
                                    ? overlayPaneBrush
                                    : s_transparentNavBrush)))));

            Brush effectiveDefaultPaneBrush = (isCompactOrMinimal && (backdrop == AppThemeBackdrop.Solid || (backdrop == AppThemeBackdrop.CinematicAdaptive && !IsVideoPlaybackActive)))
                ? s_transparentNavBrush
                : defaultPaneBrush;
            if (RootNavigationView.Resources.TryGetValue("NavigationViewDefaultPaneBackground", out var defObj)
                && defObj is SolidColorBrush defBrush
                && !ReferenceEquals(defBrush, s_transparentNavBrush)
                && effectiveDefaultPaneBrush is SolidColorBrush newDefBrush)
            {
                if (defBrush.Color != newDefBrush.Color)
                {
                    defBrush.Color = newDefBrush.Color;
                }
            }
            else if (canWriteNavResources)
            {
                RootNavigationView.Resources["NavigationViewDefaultPaneBackground"] = effectiveDefaultPaneBrush;
            }

            Brush value = isCompactOrMinimal ? overlayPaneBrush : defaultPaneBrush;
            if (RootNavigationView.Resources.TryGetValue("NavigationViewExpandedPaneBackground", out var expObj)
                && expObj is SolidColorBrush expBrush
                && !ReferenceEquals(expBrush, s_transparentNavBrush)
                && value is SolidColorBrush newExpBrush)
            {
                if (expBrush.Color != newExpBrush.Color)
                {
                    expBrush.Color = newExpBrush.Color;
                }
            }
            else if (canWriteNavResources)
            {
                RootNavigationView.Resources["NavigationViewExpandedPaneBackground"] = value;
            }

            bool isLumenNav = backdrop == AppThemeBackdrop.Lumen;
            bool isOverlayOpen = paneIsOpen && isCompactOrMinimal;
            bool isPaneVisible = RootNavigationView.IsPaneVisible;
            bool hasStudioDivider = backdrop == AppThemeBackdrop.BackdropStudio
                && (AppServices.Settings?.Current?.StudioNavRail != StudioNavRailStyle.Transparent
                    || AppServices.Settings?.Current?.StudioCanvas == StudioCanvasStyle.SolidLayer);
            bool hasContentDivider = backdrop == AppThemeBackdrop.Solid || backdrop == AppThemeBackdrop.Lumen || backdrop == AppThemeBackdrop.CinematicAdaptive || hasStudioDivider;
            Brush flyoutBorderBrush = GetNavigationPaneBorderBrush(backdrop, theme);

            bool optionARail = IsWindowedOptionARailActive();

            // In WinUI 3, the vertical divider between the side pane/rail and the content page belongs on ContentGrid's left edge.
            // ContentGrid physically translates when the SplitView animates open or closed, so the border fluidly follows the pane.
            Thickness contentGridBorderThickness = (!optionARail && isPaneVisible && RootNavigationView.PaneDisplayMode != NavigationViewPaneDisplayMode.LeftMinimal && hasContentDivider)
                ? new Thickness(1.0, 0.0, 0.0, 0.0)
                : new Thickness(0.0);
            Brush contentGridBorderBrush = hasContentDivider ? flyoutBorderBrush : s_transparentNavBrush;

            if (canWriteNavResources)
            {
                Color nativeIndicatorColor = ThemeHelper.GetAccentPalette(
                    (AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default;
                RootNavigationView.Resources["NavigationViewContentGridCornerRadius"] = new CornerRadius(0.0);
                RootNavigationView.Resources["NavigationViewMinimalContentGridCornerRadius"] = new CornerRadius(0.0);
                RootNavigationView.Resources["TopNavigationViewContentGridCornerRadius"] = new CornerRadius(0.0);
                RootNavigationView.Resources["NavigationViewContentGridBorderThickness"] = contentGridBorderThickness;
                RootNavigationView.Resources["NavigationViewMinimalContentGridBorderThickness"] = new Thickness(0.0);
                RootNavigationView.Resources["TopNavigationViewContentGridBorderThickness"] = new Thickness(0.0);
                RootNavigationView.Resources["NavigationViewContentGridBorderBrush"] = contentGridBorderBrush;
                RootNavigationView.Resources["NavigationViewContentBackground"] = s_transparentNavBrush;
                ApplyNavigationIndicatorResources(isLumenNav, nativeIndicatorColor);
            }

            if (_lastNavPillWasLumen.HasValue && _lastNavPillWasLumen.Value != isLumenNav && RootNavigationView.IsLoaded)
            {
                ElementTheme prevReqTheme = RootNavigationView.RequestedTheme;
                RootNavigationView.RequestedTheme = prevReqTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                RootNavigationView.RequestedTheme = prevReqTheme;
            }
            _lastNavPillWasLumen = isLumenNav;

            if ((object)_rootSplitView == null)
            {
                _rootSplitView = FindVisualChild<SplitView>(RootNavigationView);
            }
            if ((object)_contentGrid == null)
            {
                _contentGrid = FindVisualChild<Grid>((DependencyObject?)(((object)_rootSplitView) ?? ((object)RootNavigationView)), "ContentGrid");
            }
            if (_rootSplitView != null)
            {
                if (_rootSplitView.CornerRadius != default)
                {
                    _rootSplitView.CornerRadius = new CornerRadius(0.0);
                }
                if (_rootSplitView.BorderThickness != default)
                {
                    _rootSplitView.BorderThickness = new Thickness(0.0);
                }
                if (!ReferenceEquals(_rootSplitView.BorderBrush, s_transparentNavBrush))
                {
                    _rootSplitView.BorderBrush = s_transparentNavBrush;
                }
                _rootSplitView.Clip = null;
                if ((object)_paneRoot == null)
                {
                    _paneRoot = FindVisualChild<Grid>(_rootSplitView, "PaneRoot");
                }
                if (_paneRoot != null && !_capturedOrigPaneClip)
                {
                    _origPaneRootClip = _paneRoot.Clip;
                    _capturedOrigPaneClip = true;
                }
                if (_lightDismissLayer == null)
                {
                    _lightDismissLayer = FindVisualChild<Rectangle>(_rootSplitView, "LightDismissLayer");
                }
                UpdateSplitViewOptionAPlacement(optionARail);
                Panel? panePanel = _rootSplitView.Pane as Panel;
                int splitColCount = (_paneRoot != null && VisualTreeHelper.GetParent(_paneRoot) is Grid splitGrid)
                    ? Math.Max(2, splitGrid.ColumnDefinitions.Count)
                    : 2;
                bool enablePaneGlassLens = backdrop == AppThemeBackdrop.Lumen && (isOverlayOpen || optionARail);
                UpdateNavigationPaneLumenLens(enablePaneGlassLens, optionARail && !isOverlayOpen ? 12.0 : 0.0, isOverlayOpen);
                ApplyOverlayChrome(isOverlayOpen, isLight, isLumenNav);
                if (isOverlayOpen)
                {
                    Canvas.SetZIndex(RootNavigationView, 600);
                    if (_paneRoot != null)
                    {
                        // Reset ColumnSpan from OpenInlineLeft's 1 back to 2 so SplitView overlay mode
                        // can expand freely across the content column instead of being clipped at CompactPaneLength.
                        if (Grid.GetColumn(_paneRoot) != 0)
                        {
                            Grid.SetColumn(_paneRoot, 0);
                        }
                        if (Grid.GetColumnSpan(_paneRoot) != splitColCount)
                        {
                            Grid.SetColumnSpan(_paneRoot, splitColCount);
                        }
                        _paneRoot.MaxWidth = double.PositiveInfinity;
                        if (!ReferenceEquals(_paneRoot.Clip, _origPaneRootClip))
                        {
                            _paneRoot.Clip = _origPaneRootClip;
                        }
                        if (_paneRoot.CornerRadius != default)
                        {
                            _paneRoot.CornerRadius = new CornerRadius(0.0);
                        }
                        Brush effectiveOverlayPaneBg = (enablePaneGlassLens &&
                            !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                            Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
                            LumenUiBackdropService.Instance.HasUiSnapshot)
                            ? s_transparentNavBrush
                            : overlayPaneBrush;
                        if (!ReferenceEquals(_paneRoot.Background, effectiveOverlayPaneBg))
                        {
                            _paneRoot.Background = effectiveOverlayPaneBg;
                        }
                        var overlayBorder = new Thickness(0.0, 0.0, 1.0, 0.0);
                        if (_paneRoot.BorderThickness != overlayBorder)
                        {
                            _paneRoot.BorderThickness = overlayBorder;
                        }
                        if (!ReferenceEquals(_paneRoot.BorderBrush, flyoutBorderBrush))
                        {
                            _paneRoot.BorderBrush = flyoutBorderBrush;
                        }
                    }
                    if (panePanel != null)
                    {
                        panePanel.MaxWidth = double.PositiveInfinity;
                        panePanel.Clip = null;
                        panePanel.Background = null;
                    }
                    if (!ReferenceEquals(_rootSplitView.PaneBackground, s_transparentNavBrush))
                    {
                        _rootSplitView.PaneBackground = s_transparentNavBrush;
                    }
                }
                else if (isCompactOrMinimal)
                {
                    Canvas.SetZIndex(RootNavigationView, 25);
                    if (_paneRoot != null)
                    {
                        _paneRoot.VerticalAlignment = VerticalAlignment.Stretch;
                        if (Grid.GetColumn(_paneRoot) != 0)
                        {
                            Grid.SetColumn(_paneRoot, 0);
                        }
                        if (Grid.GetColumnSpan(_paneRoot) != splitColCount)
                        {
                            Grid.SetColumnSpan(_paneRoot, splitColCount);
                        }
                    }
                    if (panePanel != null)
                    {
                        panePanel.VerticalAlignment = VerticalAlignment.Stretch;
                    }
                    // In LeftCompact or LeftMinimal, when the drawer is closed, restrict PaneRoot and panePanel
                    // strictly to the compact rail width so it never steals mouse or trackpad events on the page.
                    double compactWidth = RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal
                        ? 0.0
                        : RootNavigationView.CompactPaneLength;
                    if (_paneRoot != null)
                    {
                        _paneRoot.MaxWidth = compactWidth;
                        // Clear PaneClipRectangle while closed: SplitView sets TranslateX = -208 on a MaxWidth=48 PaneRoot,
                        // which shifts the clip rect offscreen (-208..-160) and hides all rail icons on windowed startup.
                        if (_paneRoot.Clip != null)
                        {
                            _paneRoot.Clip = null;
                        }
                        CornerRadius closedCorner = optionARail ? new CornerRadius(0.0, 12.0, 12.0, 0.0) : new CornerRadius(0.0);
                        if (_paneRoot.CornerRadius != closedCorner)
                        {
                            _paneRoot.CornerRadius = closedCorner;
                        }
                        bool railLensCovers = enablePaneGlassLens &&
                            !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                            Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
                            LumenUiBackdropService.Instance.HasUiSnapshot;
                        Brush? closedBg = (backdrop == AppThemeBackdrop.Lumen && compactWidth > 0.0)
                            ? (railLensCovers ? s_transparentNavBrush : overlayPaneBrush)
                            : null;
                        if (!ReferenceEquals(_paneRoot.Background, closedBg))
                        {
                            _paneRoot.Background = closedBg;
                        }
                        Thickness closedBorder = optionARail
                            ? new Thickness(0.0, 0.0, 1.0, 0.0)
                            : new Thickness(0.0);
                        if (_paneRoot.BorderThickness != closedBorder)
                        {
                            _paneRoot.BorderThickness = closedBorder;
                        }
                        Brush closedBorderBrush = optionARail ? flyoutBorderBrush : s_transparentNavBrush;
                        if (!ReferenceEquals(_paneRoot.BorderBrush, closedBorderBrush))
                        {
                            _paneRoot.BorderBrush = closedBorderBrush;
                        }
                    }
                    if (panePanel != null)
                    {
                        panePanel.MaxWidth = compactWidth;
                        panePanel.Clip = null;
                        panePanel.Background = null;
                    }
                    _rootSplitView.PaneBackground = null;
                }
                else
                {
                    Canvas.SetZIndex(RootNavigationView, 25);
                    if (_paneRoot != null)
                    {
                        _paneRoot.VerticalAlignment = VerticalAlignment.Stretch;
                        if (Grid.GetColumn(_paneRoot) != 0)
                        {
                            Grid.SetColumn(_paneRoot, 0);
                        }
                        if (Grid.GetColumnSpan(_paneRoot) != 1)
                        {
                            Grid.SetColumnSpan(_paneRoot, 1);
                        }
                        _paneRoot.MaxWidth = double.PositiveInfinity;
                        if (!ReferenceEquals(_paneRoot.Clip, _origPaneRootClip))
                        {
                            _paneRoot.Clip = _origPaneRootClip;
                        }
                        if (_paneRoot.CornerRadius != default)
                        {
                            _paneRoot.CornerRadius = new CornerRadius(0.0);
                        }
                        if (!ReferenceEquals(_paneRoot.Background, defaultPaneBrush))
                        {
                            _paneRoot.Background = defaultPaneBrush;
                        }
                        if (_paneRoot.BorderThickness != default)
                        {
                            _paneRoot.BorderThickness = new Thickness(0.0);
                        }
                        if (!ReferenceEquals(_paneRoot.BorderBrush, s_transparentNavBrush))
                        {
                            _paneRoot.BorderBrush = s_transparentNavBrush;
                        }
                    }
                    if (panePanel != null)
                    {
                        panePanel.VerticalAlignment = VerticalAlignment.Stretch;
                        panePanel.MaxWidth = double.PositiveInfinity;
                        panePanel.Clip = null;
                        panePanel.Background = null;
                    }
                    if (!ReferenceEquals(_rootSplitView.PaneBackground, s_transparentNavBrush))
                    {
                        _rootSplitView.PaneBackground = s_transparentNavBrush;
                    }
                }
            }

            if ((object)_contentGrid == null)
            {
                _contentGrid = FindVisualChild<Grid>((DependencyObject?)(((object)_rootSplitView) ?? ((object)RootNavigationView)), "ContentGrid");
            }
            if (_contentGrid != null)
            {
                if (_contentGrid.CornerRadius != default)
                {
                    _contentGrid.CornerRadius = new CornerRadius(0.0);
                }
                if (_contentGrid.BorderThickness != contentGridBorderThickness)
                {
                    _contentGrid.BorderThickness = contentGridBorderThickness;
                }
                if (!ReferenceEquals(_contentGrid.BorderBrush, contentGridBorderBrush))
                {
                    _contentGrid.BorderBrush = contentGridBorderBrush;
                }
            }

            Canvas.SetZIndex(RootNavigationView, isOverlayOpen ? 600 : 25);

            ApplyContentGridEdgeStyling();
            UpdateFluentLayerHost();
            UpdateTransportBarHeightSpacing();
            SyncStreamingMenuItemsForPaneState(paneIsOpen);
            EnsureStreamingNavItemHitSurface();
            UpdateCollapsedRailSearchVisibility(paneIsOpen);
            UpdateNavigationRailItemPills();
            SyncNavigationSelectionIndicators();
            EnsureMenuItemsHostResolved();
            UpdateCollapsedRailIconAlignment(paneIsOpen);
        }
        catch (Exception)
        {
        }
    }

    private static readonly IList<object> s_emptyNavChildItems = Array.Empty<object>();
    private FlyoutBase? _cachedStreamingChildrenFlyout;
    private bool _hookedStreamingChildrenFlyout;

    private IList<object> GetEffectiveNavChildItems(NavigationViewItem item) =>
        item.MenuItems.Count > 0 ? item.MenuItems : s_emptyNavChildItems;

    private void OnBuiltInStreamingChildrenFlyoutOpening(object? sender, object? e)
    {
        if (RootNavigationView == null || !RootNavigationView.IsPaneOpen)
        {
            if (sender is FlyoutBase flyout)
            {
                flyout.Hide();
            }
        }
    }

    /// <summary>
    /// Suppresses WinUI's built-in ChildrenFlyout on NVIRootGrid in collapsed mode while keeping
    /// StreamingNavItem.MenuItems permanently intact so WinUI never tears down NavigationViewItemMenuItemsHost.
    /// </summary>
    private void SyncStreamingMenuItemsForPaneState(bool paneIsOpen)
    {
        if (StreamingNavItem == null)
        {
            return;
        }

        Grid? nviRoot = FindVisualChild<Grid>(StreamingNavItem, "NVIRootGrid");
        if (nviRoot != null)
        {
            FlyoutBase? currentAttached = FlyoutBase.GetAttachedFlyout(nviRoot);
            if (_cachedStreamingChildrenFlyout == null && currentAttached != null)
            {
                _cachedStreamingChildrenFlyout = currentAttached;
            }
            if (_cachedStreamingChildrenFlyout != null && !_hookedStreamingChildrenFlyout)
            {
                _cachedStreamingChildrenFlyout.Opening += OnBuiltInStreamingChildrenFlyoutOpening;
                _hookedStreamingChildrenFlyout = true;
            }

            if (paneIsOpen)
            {
                if (_cachedStreamingChildrenFlyout != null &&
                    !ReferenceEquals(currentAttached, _cachedStreamingChildrenFlyout))
                {
                    FlyoutBase.SetAttachedFlyout(nviRoot, _cachedStreamingChildrenFlyout);
                }
            }
            else if (currentAttached != null)
            {
                FlyoutBase.SetAttachedFlyout(nviRoot, null);
            }
        }

        if (paneIsOpen)
        {
            EnsureSelectedNavItemMatchesCurrentPage();
            if (!string.IsNullOrEmpty(_currentActiveNavTag))
            {
                UpdateNavIconsState(_currentActiveNavTag);
            }
        }
        else
        {
            if (StreamingNavItem.IsExpanded)
            {
                StreamingNavItem.IsExpanded = false;
            }
            SyncStreamingMenuItemsHostVisibility(expanded: false);
            EnsureSelectedNavItemMatchesCurrentPage();
        }
    }

    public FrameworkElement? LumenCaptureHost =>
        (MiniPlayerGrid?.Visibility == Visibility.Visible && MiniAudioHost?.Visibility == Visibility.Visible)
            ? MiniAudioHost
            : (ContentFrame?.Content is FrameworkElement page &&
               page.FindName("PageGlassUnderlayHost") is FrameworkElement underlay &&
               underlay.IsLoaded && underlay.ActualWidth > 4 && underlay.ActualHeight > 4)
                ? underlay
                : ((FrameworkElement?)ContentFrameHost ?? RootNavigationView);

    private Border? _navPaneGlassHost;

    private void ApplyOverlayChrome(bool isOverlayOpen, bool isLight, bool isLumenNav)
    {
        if (_paneRoot != null)
        {
            if (isOverlayOpen)
            {
                _navPaneShadow ??= new ThemeShadow();
                if (!ReferenceEquals(_paneRoot.Shadow, _navPaneShadow))
                {
                    _paneRoot.Shadow = _navPaneShadow;
                }
                var targetTranslation = new Vector3(0f, 0f, 32f);
                if (_paneRoot.Translation != targetTranslation)
                {
                    _paneRoot.Translation = targetTranslation;
                }
            }
            else if (_paneRoot.Translation != Vector3.Zero)
            {
                _paneRoot.Translation = Vector3.Zero;
            }
        }

        if (_lightDismissLayer != null)
        {
            Brush targetScrim = isOverlayOpen
                ? (isLumenNav
                    ? (isLight ? s_scrimGlassLightBrush : s_scrimGlassDarkBrush)
                    : (isLight ? s_scrimLightBrush : s_scrimDarkBrush))
                : s_transparentNavBrush;
            if (!ReferenceEquals(_lightDismissLayer.Fill, targetScrim))
            {
                _lightDismissLayer.Fill = targetScrim;
            }
        }
    }

    private void EnsureMenuItemsHostResolved()
    {
        if (_menuItemsHost != null && _menuItemsScrollViewer != null)
        {
            return;
        }
        if (RootNavigationView == null)
        {
            return;
        }
        DependencyObject searchRoot = (DependencyObject?)_paneRoot ?? RootNavigationView;
        _menuItemsScrollViewer ??= FindVisualChild<ScrollViewer>(searchRoot, "MenuItemsScrollViewer");
        if (_menuItemsScrollViewer != null && _menuItemsHost == null)
        {
            _menuItemsHost = FindVisualChild<FrameworkElement>(_menuItemsScrollViewer, "MenuItemsHost");
        }
        if (_menuItemsScrollViewer != null && _menuItemsHost != null && !_menuItemsLayoutHooked)
        {
            _menuItemsScrollViewer.SizeChanged += OnMenuItemsLayoutChanged;
            _menuItemsHost.SizeChanged += OnMenuItemsLayoutChanged;
            _menuItemsLayoutHooked = true;
        }
    }

    private void OnMenuItemsLayoutChanged(object sender, SizeChangedEventArgs e)
    {
        if (RootNavigationView == null)
        {
            return;
        }
        UpdateCollapsedRailIconAlignment(RootNavigationView.IsPaneOpen);
    }

    private void UpdateCollapsedRailIconAlignment(bool isPaneOpen)
    {
        if (RootNavigationView == null)
        {
            return;
        }
        if (_menuItemsHost == null)
        {
            EnsureMenuItemsHostResolved();
            if (_menuItemsHost == null)
            {
                return;
            }
        }
        double contentHeight = _menuItemsHost.ActualHeight > 0.0
            ? _menuItemsHost.ActualHeight
            : _menuItemsHost.DesiredSize.Height;
        bool isCompactOrLeftPaneMode =
            RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||
            RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left;
        bool isMinimalDisplayMode =
            RootNavigationView.DisplayMode == NavigationViewDisplayMode.Minimal;
        bool shouldCenter = NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen,
            RootNavigationView.IsPaneVisible,
            isCompactOrLeftPaneMode,
            isMinimalDisplayMode,
            _menuItemsScrollViewer?.ViewportHeight ?? 0.0,
            contentHeight);

        VerticalAlignment target = shouldCenter ? VerticalAlignment.Center : VerticalAlignment.Top;
        if (_menuItemsHost.VerticalAlignment != target)
        {
            _menuItemsHost.VerticalAlignment = target;
        }

        // Streaming hides AutoSuggestArea when collapsed; keep a subtle top buffer so a shifted TogglePaneButton never crowds MenuItemsHost.
        bool needsBackClearance = !isPaneOpen &&
            !shouldCenter &&
            RootNavigationView.IsBackButtonVisible == NavigationViewBackButtonVisible.Visible &&
            NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
        Thickness targetMargin = needsBackClearance ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        if (_menuItemsHost.Margin != targetMargin)
        {
            _menuItemsHost.Margin = targetMargin;
        }
    }

    private FrameworkElement? _splitViewContentRoot;
    private int _origContentRootColumn = 1;
    private int _origContentRootColumnSpan = 1;
    private bool _savedContentRootPlacement;

    private void EnsureSplitViewContentRoot()
    {
        if (_splitViewContentRoot != null || _paneRoot == null || _contentGrid == null)
        {
            return;
        }
        try
        {
            DependencyObject? splitRoot = VisualTreeHelper.GetParent(_paneRoot);
            if (splitRoot == null) return;

            DependencyObject? cur = _contentGrid;
            while (cur != null)
            {
                var parent = VisualTreeHelper.GetParent(cur);
                if (ReferenceEquals(parent, splitRoot))
                {
                    if (cur is FrameworkElement slot)
                    {
                        _splitViewContentRoot = slot;
                        _origContentRootColumn = Grid.GetColumn(slot);
                        _origContentRootColumnSpan = Math.Max(1, Grid.GetColumnSpan(slot));
                        _savedContentRootPlacement = true;
                    }
                    break;
                }
                cur = parent;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UpdateSplitViewOptionAPlacement(bool optionARail)
    {
        try
        {
            EnsureSplitViewContentRoot();
            if (!_savedContentRootPlacement || _splitViewContentRoot == null)
            {
                return;
            }

            if (optionARail)
            {
                int colCount = (_paneRoot != null && VisualTreeHelper.GetParent(_paneRoot) is Grid g && g.ColumnDefinitions.Count > 1)
                    ? g.ColumnDefinitions.Count
                    : 2;
                if (Grid.GetColumn(_splitViewContentRoot) != 0)
                {
                    Grid.SetColumn(_splitViewContentRoot, 0);
                }
                if (Grid.GetColumnSpan(_splitViewContentRoot) != colCount)
                {
                    Grid.SetColumnSpan(_splitViewContentRoot, colCount);
                }
                _splitViewContentRoot.Clip = null;
            }
            else
            {
                if (Grid.GetColumn(_splitViewContentRoot) != _origContentRootColumn)
                {
                    Grid.SetColumn(_splitViewContentRoot, _origContentRootColumn);
                }
                if (Grid.GetColumnSpan(_splitViewContentRoot) != _origContentRootColumnSpan)
                {
                    Grid.SetColumnSpan(_splitViewContentRoot, _origContentRootColumnSpan);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyNavPaneLensAppearance(
        Controls.LumenRefractionLens lens,
        double cornerRadius,
        CornerRadius? customRadius,
        Helpers.LensBevelEdges bevelEdges,
        bool isOverlayOpen,
        bool isLight)
    {
        lens.LensCornerRadius = cornerRadius;
        lens.CustomCornerRadius = customRadius;
        lens.BevelEdges = bevelEdges;
        // Pure-zero Clear Lumen: always native-resolution zero blur, zero wash, and zero tint
        // for both docked rail and expanded overlay navigation drawer.
        _ = isOverlayOpen;
        _ = isLight;
        lens.BlurScale = 1.0;
        lens.RefractionScale = 1.0;
        lens.ForceDarkSmokedGlass = false;
        lens.ReadabilityLift = 0.0;
        lens.MinimumBlurRadiusDip = 0.0;
        lens.SemanticTintColor = Colors.Transparent;
    }

    private void UpdateNavigationPaneLumenLens(bool enable, double cornerRadius = 0.0, bool isOverlayOpen = false)
    {
        try
        {
            if (enable && _paneRoot != null)
            {
                bool isOptionARail = cornerRadius > 0.0;
                bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
                CornerRadius? customRadius = isOptionARail
                    ? new CornerRadius(0.0, cornerRadius, cornerRadius, 0.0)
                    : null;
                Helpers.LensBevelEdges bevelEdges = isOptionARail
                    ? Helpers.LensBevelEdges.OptionARail
                    : Helpers.LensBevelEdges.All;

                if (_navPaneGlassHost == null)
                {
                    var lens = new Controls.LumenRefractionLens();
                    ApplyNavPaneLensAppearance(lens, cornerRadius, customRadius, bevelEdges, isOverlayOpen, isLight);
                    _navPaneGlassHost = new Border
                    {
                        IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        CornerRadius = customRadius ?? new CornerRadius(0.0),
                        Child = lens
                    };
                    Grid.SetRowSpan(_navPaneGlassHost, 16);
                    Grid.SetColumnSpan(_navPaneGlassHost, 16);
                    Canvas.SetZIndex(_navPaneGlassHost, -1);
                }
                else
                {
                    _navPaneGlassHost.CornerRadius = customRadius ?? new CornerRadius(0.0);
                    if (_navPaneGlassHost.Child is Controls.LumenRefractionLens existing)
                    {
                        ApplyNavPaneLensAppearance(existing, cornerRadius, customRadius, bevelEdges, isOverlayOpen, isLight);
                    }
                }

                if (!_paneRoot.Children.Contains(_navPaneGlassHost))
                {
                    _paneRoot.Children.Insert(0, _navPaneGlassHost);
                }

                _navPaneGlassHost.Visibility = Visibility.Visible;
                if (!IsVideoPlaybackActive)
                {
                    var captureTarget = LumenCaptureHost ?? ContentFrameHost;
                    LumenUiBackdropService.Instance.SetDefaultHost(ContentFrameHost);
                    LumenUiBackdropService.Instance.EnsureFreshCapture(captureTarget);
                    DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (_navPaneGlassHost?.Child is Controls.LumenRefractionLens deferredLens && !IsVideoPlaybackActive)
                        {
                            deferredLens.InvalidateOriginCache();
                            LumenUiBackdropService.Instance.EnsureFreshCapture(LumenCaptureHost ?? ContentFrameHost, maxAgeMs: 0);
                            deferredLens.Invalidate();
                        }
                    });
                }
                if (_navPaneGlassHost.Child is Controls.LumenRefractionLens activeLens)
                {
                    activeLens.InvalidateOriginCache();
                    activeLens.SetActive(true);
                }
            }
            else if (_navPaneGlassHost != null)
            {
                if (_navPaneGlassHost.Child is Controls.LumenRefractionLens existingLens)
                {
                    existingLens.SetActive(false);
                }
                _navPaneGlassHost.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void HookNavigationRailPillTracking()
    {
        if (_navRailPillsHooked || RootNavigationView == null) return;
        _navRailPillsHooked = true;
        try
        {
            foreach (var item in EnumerateAllNavigationViewItems())
            {
                item.PointerExited -= OnNavItemPointerExited;
                item.PointerExited += OnNavItemPointerExited;
                item.Loaded -= OnNavItemLoadedForPills;
                item.Loaded += OnNavItemLoadedForPills;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnNavItemLoadedForPills(object sender, RoutedEventArgs e)
    {
        UpdateNavigationRailItemPills();
    }

    private IEnumerable<NavigationViewItem> EnumerateAllNavigationViewItems()
    {
        if (RootNavigationView == null) yield break;

        var queue = new Queue<object>();
        foreach (var item in RootNavigationView.MenuItems) queue.Enqueue(item);
        foreach (var item in RootNavigationView.FooterMenuItems) queue.Enqueue(item);

        while (queue.Count > 0)
        {
            if (queue.Dequeue() is NavigationViewItem nvi)
            {
                yield return nvi;
                foreach (var child in GetEffectiveNavChildItems(nvi))
                {
                    queue.Enqueue(child);
                }
            }
        }
    }

    private bool? _lastNavPillWasLumen;

    private static readonly string[] s_lumenNavItemBgKeys =
    [
        "NavigationViewItemBackgroundPointerOver",
        "NavigationViewItemBackgroundPressed",
        "NavigationViewItemBackgroundSelected",
        "NavigationViewItemBackgroundSelectedPointerOver",
        "NavigationViewItemBackgroundSelectedPressed"
    ];

    private void ApplyNavigationIndicatorResources(bool isLumenNav, Color nativeIndicatorColor)
    {
        var resources = RootNavigationView?.Resources;
        if (resources == null || WindowBackdropManager.IsImmutableDictionary(resources))
        {
            return;
        }

        if (isLumenNav)
        {
            resources["NavigationViewSelectionIndicatorForeground"] = new SolidColorBrush(Colors.Transparent);
            resources["NavigationViewItemSelectionIndicatorWidth"] = 0.0;
            resources["NavigationViewItemSelectionIndicatorHeight"] = 0.0;
            foreach (string key in s_lumenNavItemBgKeys)
            {
                resources[key] = new SolidColorBrush(Colors.Transparent);
            }
        }
        else
        {
            if (resources.TryGetValue("NavigationViewSelectionIndicatorForeground", out var existing) && existing is SolidColorBrush scb)
            {
                scb.Color = nativeIndicatorColor;
            }
            else
            {
                resources["NavigationViewSelectionIndicatorForeground"] = new SolidColorBrush(nativeIndicatorColor);
            }
            resources.Remove("NavigationViewItemSelectionIndicatorWidth");
            resources.Remove("NavigationViewItemSelectionIndicatorHeight");
            foreach (string key in s_lumenNavItemBgKeys)
            {
                resources.Remove(key);
            }
        }
    }

    private void UpdateNavigationRailItemPills()
    {
        if (RootNavigationView == null) return;
        try
        {
            var backdrop = AppServices.Settings.Current.BackdropType;
            bool isUiActive = !IsFullscreenVideoActive && !_isStreamingFullScreen;
            bool isLumen = backdrop == AppThemeBackdrop.Lumen && isUiActive;
            if (!isLumen && !_hasActiveNavPills)
            {
                UpdateAppSearchBoxGlassPill(false);
                // Ensure nav items keep rounded 8px Fluent 2 corners even before Lumen runs.
                var roundedCorner = new CornerRadius(8.0);
                foreach (var item in EnumerateAllNavigationViewItems())
                {
                    if (item.CornerRadius != roundedCorner)
                    {
                        item.CornerRadius = roundedCorner;
                    }
                }
                return;
            }

            bool isOverlayOpen = RootNavigationView.IsPaneOpen && RootNavigationView.DisplayMode != NavigationViewDisplayMode.Expanded;
            bool optionBMode = isLumen && !IsWindowedOptionARailActive() && !isOverlayOpen;
            ElementTheme theme = ThemeHelper.GetEffectiveElementTheme();
            Brush rimBrush = GetNavigationPaneBorderBrush(AppThemeBackdrop.Lumen, theme);
            bool anyActive = false;

            object? selectedContainer = RootNavigationView.SelectedItem;
            foreach (var item in EnumerateAllNavigationViewItems())
            {
                bool isSelected = selectedContainer != null
                    ? ReferenceEquals(item, selectedContainer)
                    : item.IsSelected;
                bool isHovered = ReferenceEquals(item, _hoveredNavItem);
                bool enablePill = isLumen && (isSelected || isHovered);
                if (enablePill)
                {
                    anyActive = true;
                }

                // Strictly localize NavItemGlassPill to Lumen; Mica and all other Fluent themes
                // render a single native WinUI NavigationViewItem pill and native animated indicator.
                UpdateSingleNavItemPill(item, enablePill, isSelected, isLumen, optionBMode, rimBrush);
            }

            _hasActiveNavPills = anyActive;
            UpdateAppSearchBoxGlassPill(isLumen);
            SyncNavigationSelectionIndicators();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private bool _searchBoxGlassApplied;
    private static readonly SolidColorBrush s_transparentSearchBrush = new(Colors.Transparent);
    private static readonly string[] s_searchTransparentResKeys =
    [
        "TextControlBackground",
        "TextControlBackgroundPointerOver",
        "TextControlBackgroundFocused",
        "TextControlBorderBrush",
        "TextControlBorderBrushPointerOver",
        "TextControlBorderBrushFocused"
    ];

    private void UpdateAppSearchBoxGlassPill(bool isLumen)
    {
        if (AppSearchBox == null) return;
        if (!isLumen && !_searchBoxGlassApplied) return;

        try
        {
            TextBox? tb = FindVisualChild<TextBox>(AppSearchBox, "TextBox") ?? FindVisualChild<TextBox>(AppSearchBox);
            if (tb == null) return;
            Grid? tbGrid = VisualTreeHelper.GetParent(FindVisualChild<Border>(tb, "BorderElement") ?? (DependencyObject)tb) as Grid;
            if (tbGrid == null && FindVisualChild<Border>(tb, "BorderElement")?.Parent is Grid borderParent)
            {
                tbGrid = borderParent;
            }
            if (tbGrid == null) return;

            Border? pillHost = null;
            foreach (var child in tbGrid.Children)
            {
                if (child is Border b && b.Tag as string == "SearchBoxGlassPill")
                {
                    pillHost = b;
                    break;
                }
            }

            if (isLumen)
            {
                tb.CornerRadius = new CornerRadius(16.0);
                tb.Background = s_transparentSearchBrush;
                tb.BorderThickness = new Thickness(0.0);
                foreach (string key in s_searchTransparentResKeys)
                {
                    tb.Resources[key] = s_transparentSearchBrush;
                }

                if (pillHost == null)
                {
                    pillHost = new Border
                    {
                        Tag = "SearchBoxGlassPill",
                        CornerRadius = new CornerRadius(16.0),
                        IsHitTestVisible = false
                    };
                    Grid.SetRowSpan(pillHost, 4);
                    Grid.SetColumnSpan(pillHost, 4);
                    Canvas.SetZIndex(pillHost, -1);
                    tbGrid.Children.Insert(0, pillHost);
                }

                if (pillHost.Child is not Controls.LumenRefractionLens searchLens)
                {
                    searchLens = new Controls.LumenRefractionLens
                    {
                        AutoActivateFullscreen = true,
                        IsCapsuleShape = true,
                        LensCornerRadius = 16.0,
                        OpticalLiftStrength = 0.40,
                        BlurScale = 1.0,
                        RefractionScale = 1.0,
                        Variant = Helpers.LumenVariant.Clear
                    };
                    pillHost.Child = searchLens;
                }
                else
                {
                    searchLens.IsCapsuleShape = true;
                    searchLens.LensCornerRadius = 16.0;
                    searchLens.OpticalLiftStrength = 0.40;
                    searchLens.Variant = Helpers.LumenVariant.Clear;
                }

                pillHost.Visibility = Visibility.Visible;
                searchLens.SetActive(true);
                _searchBoxGlassApplied = true;
            }
            else
            {
                if (pillHost != null)
                {
                    if (pillHost.Child is Controls.LumenRefractionLens existingLens)
                    {
                        existingLens.SetActive(false);
                    }
                    pillHost.Visibility = Visibility.Collapsed;
                }

                tb.ClearValue(Control.CornerRadiusProperty);
                tb.ClearValue(Control.BackgroundProperty);
                tb.ClearValue(Control.BorderThicknessProperty);
                foreach (string key in s_searchTransparentResKeys)
                {
                    tb.Resources.Remove(key);
                }
                _searchBoxGlassApplied = false;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private LinearGradientBrush? _cachedNavPillWashSelected;
    private LinearGradientBrush? _cachedNavPillWashHover;
    private Color _cachedNavPillTopSel;
    private Color _cachedNavPillBotSel;
    private Color _cachedNavPillTopHov;
    private Color _cachedNavPillBotHov;

    private LinearGradientBrush GetCachedNavPillWashBrush(bool isSelected, Color topColor, Color botColor)
    {
        ref LinearGradientBrush? cached = ref (isSelected ? ref _cachedNavPillWashSelected : ref _cachedNavPillWashHover);
        ref Color cTop = ref (isSelected ? ref _cachedNavPillTopSel : ref _cachedNavPillTopHov);
        ref Color cBot = ref (isSelected ? ref _cachedNavPillBotSel : ref _cachedNavPillBotHov);
        if (cached != null && cTop == topColor && cBot == botColor)
        {
            return cached;
        }

        cTop = topColor;
        cBot = botColor;
        cached = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = topColor, Offset = 0.0 },
                new GradientStop { Color = botColor, Offset = 1.0 }
            }
        };
        return cached;
    }

    private void UpdateSingleNavItemPill(NavigationViewItem item, bool enable, bool isSelected, bool isLumenTheme, bool optionBMode, Brush rimBrush)
    {
        try
        {
            item.ApplyTemplate();
            Grid? nviRoot = FindVisualChild<Grid>(item, "NVIRootGrid");
            var presenter = FindVisualChild<Microsoft.UI.Xaml.Controls.Primitives.NavigationViewItemPresenter>(item, "NavigationViewItemPresenter");
            presenter?.ApplyTemplate();
            Grid? layoutRoot = (presenter != null ? FindVisualChild<Grid>(presenter, "LayoutRoot") : null)
                ?? FindVisualChild<Grid>(item, "LayoutRoot");

            if (nviRoot != null && !ReferenceEquals(nviRoot, layoutRoot))
            {
                for (int i = nviRoot.Children.Count - 1; i >= 0; i--)
                {
                    if (nviRoot.Children[i] is Border orphan && orphan.Tag as string == "NavItemGlassPill")
                    {
                        if (orphan.Child is Controls.LumenRefractionLens orphanLens)
                        {
                            orphanLens.SetActive(false);
                        }
                        orphan.Child = null;
                        nviRoot.Children.RemoveAt(i);
                    }
                }
            }

            var unifiedRadius = new CornerRadius(8.0);
            if (item.CornerRadius != unifiedRadius)
            {
                item.CornerRadius = unifiedRadius;
            }

            if (layoutRoot == null) return;

            Border? pillHost = null;
            foreach (var child in layoutRoot.Children)
            {
                if (child is Border b && b.Tag as string == "NavItemGlassPill")
                {
                    pillHost = b;
                    break;
                }
            }

            if (enable)
            {
                if (pillHost == null)
                {
                    pillHost = new Border
                    {
                        Tag = "NavItemGlassPill",
                        CornerRadius = unifiedRadius,
                        BorderThickness = new Thickness(0.0),
                        Margin = new Thickness(0.0),
                        IsHitTestVisible = false
                    };
                    Grid.SetRowSpan(pillHost, 8);
                    Grid.SetColumnSpan(pillHost, 8);
                    Canvas.SetZIndex(pillHost, -1);
                    layoutRoot.Children.Insert(0, pillHost);
                }

                pillHost.CornerRadius = unifiedRadius;
                if (pillHost.Margin != default)
                {
                    pillHost.Margin = new Thickness(0.0);
                }
                if (!ReferenceEquals(pillHost.BorderBrush, rimBrush))
                {
                    pillHost.BorderBrush = rimBrush;
                }
                Thickness nextThickness = new Thickness(optionBMode ? 0.0 : 1.0);
                if (pillHost.BorderThickness != nextThickness)
                {
                    pillHost.BorderThickness = nextThickness;
                }
                pillHost.Visibility = Visibility.Visible;

                if (optionBMode)
                {
                    pillHost.Background = null;
                    if (pillHost.Child is not Controls.LumenRefractionLens activeLens)
                    {
                        activeLens = new Controls.LumenRefractionLens
                        {
                            AutoActivateFullscreen = true,
                            LensCornerRadius = 7.0,
                            BlurScale = 1.0,
                            RefractionScale = 1.0
                        };
                        pillHost.Child = activeLens;
                    }
                    else
                    {
                        activeLens.LensCornerRadius = 7.0;
                        activeLens.BlurScale = 1.0;
                        activeLens.RefractionScale = 1.0;
                    }
                    activeLens.SetActive(true);
                }
                else
                {
                    // Option A / windowed overlay sits directly inside the shared _navPaneGlassHost lens; avoid stacking
                    // a second Lumen displacement canvas over icons and instead use a crisp frosted pill wash.
                    if (pillHost.Child is Controls.LumenRefractionLens nestedLens)
                    {
                        nestedLens.SetActive(false);
                        pillHost.Child = null;
                    }
                    bool isLightUi = !ThemeHelper.IsFullscreenPresentationActive &&
                        ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
                    var wash = NavPillAppearancePolicy.ComputeWash(
                        isSelected,
                        isLightUi,
                        Services.Display.LumenVideoFrameService.Instance.PassThroughFactor,
                        Services.Display.LumenVideoFrameService.Instance.SheenFactor);
                    Color topColor = Microsoft.UI.ColorHelper.FromArgb(wash.TopA, wash.TopR, wash.TopG, wash.TopB);
                    Color botColor = Microsoft.UI.ColorHelper.FromArgb(wash.BottomA, wash.BottomR, wash.BottomG, wash.BottomB);
                    pillHost.Background = GetCachedNavPillWashBrush(isSelected, topColor, botColor);
                }
            }
            else if (pillHost != null)
            {
                if (pillHost.Child is Controls.LumenRefractionLens existingLens)
                {
                    existingLens.SetActive(false);
                }
                pillHost.Child = null;
                pillHost.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private bool IsNavigationPaneOverlayMode() =>
        RootNavigationView != null &&
        (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||
         RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal ||
         RootNavigationView.DisplayMode != NavigationViewDisplayMode.Expanded);

    private void OnNavigationPaneOpened(NavigationView sender, object args)
    {
        if (_isStreamingFullScreen)
        {
            RootNavigationView.IsPaneOpen = false;
            if (AppSearchBox != null)
            {
                AppSearchBox.Visibility = Visibility.Collapsed;
            }
            return;
        }
        Canvas.SetZIndex(RootNavigationView, IsNavigationPaneOverlayMode() ? 600 : 25);
        if (!_isUpdatingNavPaneResponsiveness)
        {
            if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||
                RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal)
            {
                _isUserExpandedDrawer = true;
            }
            if (IsStreamingSection)
            {
                if (!_isNavigating)
                {
                    _isStreamingUserExpandedPane = true;
                }
            }
            else
            {
                _isNavPaneExpanded = true;
            }
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Visible;
        }
        UpdateTitleBarLayout(true);
        UpdateBackButtonState();
        UpdateNavigationPaneTheming(true);
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
        {
            LumenUiBackdropService.Instance.NotifyLayoutTransition(220);
        }
        if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left &&
            IsVideoPlaybackActive && FloatingVideoContainer != null && FloatingVideoContainer.Visibility == Visibility.Visible)
        {
            SyncFloatingVideoPlayer(force: true);
            StartPaneTransitionTracking(250);
        }
    }

    private void OnNavigationPaneClosed(NavigationView sender, object args)
    {
        Canvas.SetZIndex(RootNavigationView, 25);
        if (!_isUpdatingNavPaneResponsiveness)
        {
            _isUserExpandedDrawer = false;
            if (IsStreamingSection)
            {
                _isStreamingUserExpandedPane = false;
            }
            else
            {
                _isNavPaneExpanded = false;
            }
        }
        if (!_streamingFlyoutOpenedAfterClosing)
        {
            StreamingCompactFlyout?.Hide();
        }
        _streamingFlyoutOpenedAfterClosing = false;
        SyncStreamingMenuItemsForPaneState(false);
        if (StreamingNavItem != null)
        {
            StreamingNavItem.IsExpanded = false;
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Collapsed;
        }
        UpdateTitleBarLayout(false);
        UpdateBackButtonState();
        UpdateNavigationPaneTheming(false);
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
        {
            LumenUiBackdropService.Instance.NotifyLayoutTransition(220);
        }
        if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left &&
            IsVideoPlaybackActive && FloatingVideoContainer != null && FloatingVideoContainer.Visibility == Visibility.Visible)
        {
            SyncFloatingVideoPlayer(force: true);
            StartPaneTransitionTracking(250);
        }
    }

    private void OnNavigationPaneOpening(NavigationView sender, object args)
    {
        if (_isStreamingFullScreen)
        {
            RootNavigationView.IsPaneOpen = false;
            if (AppSearchBox != null)
            {
                AppSearchBox.Visibility = Visibility.Collapsed;
            }
            return;
        }
        Canvas.SetZIndex(RootNavigationView, IsNavigationPaneOverlayMode() ? 600 : 25);
        if (!_isUpdatingNavPaneResponsiveness)
        {
            if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||
                RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal)
            {
                _isUserExpandedDrawer = true;
            }
            if (IsStreamingSection)
            {
                if (!_isNavigating)
                {
                    _isStreamingUserExpandedPane = true;
                }
            }
            else
            {
                _isNavPaneExpanded = true;
            }
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Visible;
        }
        UpdateTitleBarLayout(true);
        UpdateBackButtonState();
        UpdateNavigationPaneTheming(true);
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
        {
            LumenUiBackdropService.Instance.NotifyLayoutTransition(380);
        }
        if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left &&
            IsVideoPlaybackActive && FloatingVideoContainer != null && FloatingVideoContainer.Visibility == Visibility.Visible)
        {
            SyncFloatingVideoPlayer(force: true);
        }
    }

    private void OnNavigationPaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args)
    {
        // Only elevate RootNavigationView above TransportControls (590) for true overlay drawers;
        // inline Left/Expanded panes share RowSpan=2 in Lumen mode and must stay at 25 while collapsing.
        Canvas.SetZIndex(RootNavigationView, IsNavigationPaneOverlayMode() ? 600 : 25);
        if (!_isUpdatingNavPaneResponsiveness)
        {
            _isUserExpandedDrawer = false;
            if (IsStreamingSection)
            {
                _isStreamingUserExpandedPane = false;
            }
            else
            {
                _isNavPaneExpanded = false;
            }
        }
        _streamingFlyoutOpenedAfterClosing = false;
        StreamingCompactFlyout?.Hide();
        SyncStreamingMenuItemsForPaneState(false);
        if (StreamingNavItem != null)
        {
            StreamingNavItem.IsExpanded = false;
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Collapsed;
        }
        UpdateTitleBarLayout(false);

        // Defer UpdateNavigationPaneTheming(false) until OnNavigationPaneClosed so the drawer maintains its elevated backdrop while animating closed.
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
        {
            LumenUiBackdropService.Instance.NotifyLayoutTransition(380);
        }
        if (RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left &&
            IsVideoPlaybackActive && FloatingVideoContainer != null && FloatingVideoContainer.Visibility == Visibility.Visible)
        {
            SyncFloatingVideoPlayer(force: true);
        }
    }

    private void OnNavigationDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        if (_isStreamingFullScreen)
        {
            if (RootNavigationView != null)
            {
                RootNavigationView.IsPaneToggleButtonVisible = false;
                RootNavigationView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
                RootNavigationView.IsPaneVisible = false;
                RootNavigationView.IsPaneOpen = false;
                if (AppSearchBox != null)
                {
                    AppSearchBox.Visibility = Visibility.Collapsed;
                }
            }
        }
        else
        {
            if (_isUpdatingNavPaneResponsiveness)
            {
                return;
            }
            UpdateTitleBarLayout();
            UpdateNavigationPaneTheming();
            EnsureSelectedNavItemMatchesCurrentPage();
            if (LumenUiBackdropService.Instance.IsThemeActive)
            {
                LumenUiBackdropService.Instance.NotifyEnvironmentChanged(recapture: !IsVideoPlaybackActive);
            }
            SyncFloatingVideoPlayer();
        }
    }

    private void ForceRefreshNavigationViewLayout()
    {
        if (RootNavigationView == null)
        {
            return;
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            try
            {
                if (RootNavigationView != null)
                {
                    RootNavigationView.IsTitleBarAutoPaddingEnabled = false;
                    if (_isStreamingFullScreen)
                    {
                        RootNavigationView.IsPaneOpen = false;
                        RootNavigationView.IsPaneVisible = false;
                        RootNavigationView.IsPaneToggleButtonVisible = false;
                        RootNavigationView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
                        if (AppSearchBox != null)
                        {
                            AppSearchBox.Visibility = Visibility.Collapsed;
                        }
                    }
                    else
                    {
                        bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);
                        double paneWidth = RootGrid?.ActualWidth > 0 ? RootGrid.ActualWidth : (AppWindow?.Size.Width ?? 1280.0);
                        NavigationViewPaneDisplayMode desiredMode = isStreaming
                            ? (paneWidth < 540.0 ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.LeftCompact)
                            : (IsAppMaximized ? NavigationViewPaneDisplayMode.Left : NavigationViewPaneDisplayMode.LeftCompact);
                        RootNavigationView.PaneDisplayMode = desiredMode;
                        if (isStreaming)
                        {
                            RootNavigationView.IsPaneOpen = paneWidth >= 540.0 && _isStreamingUserExpandedPane;
                            if (!RootNavigationView.IsPaneOpen && AppSearchBox != null)
                            {
                                AppSearchBox.Visibility = Visibility.Collapsed;
                            }
                        }
                        else if (!IsAppMaximized && !_isUserExpandedDrawer)
                        {
                            RootNavigationView.IsPaneOpen = false;
                            if (AppSearchBox != null)
                            {
                                AppSearchBox.Visibility = Visibility.Collapsed;
                            }
                        }
                        else if (IsAppMaximized)
                        {
                            RootNavigationView.IsPaneOpen = _isNavPaneExpanded;
                            if (!RootNavigationView.IsPaneOpen && AppSearchBox != null)
                            {
                                AppSearchBox.Visibility = Visibility.Collapsed;
                            }
                        }
                        if (ContentFrame?.Content is IStreamingWebViewPage)
                        {
                            RootNavigationView.IsPaneOpen = false;
                            if (AppSearchBox != null)
                            {
                                AppSearchBox.Visibility = Visibility.Collapsed;
                            }
                        }
                        UpdateNavigationPaneTheming();
                        UpdateBackButtonState();
                        if (LumenUiBackdropService.Instance.IsThemeActive)
                        {
                            LumenUiBackdropService.Instance.NotifyEnvironmentChanged(recapture: !IsVideoPlaybackActive);
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
        });
    }

    private void UpdateTitleBarLayout(bool? isPaneOpen = null)
    {
        if (RootNavigationView == null)
        {
            return;
        }
        UpdateTitleBarInsets(isPaneOpen);
        bool num;
        if (!_isStreamingFullScreen)
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen || !(ContentFrame?.Content is IStreamingWebViewPage))
            {
                bool? flag = isPaneOpen;
                if (!flag.HasValue)
                {
                    if (!IsStreamingSection)
                    {
                        if (_isNavPaneExpanded)
                        {
                            num = RootNavigationView.IsPaneOpen;
                            goto IL_01df;
                        }
                    }
                    else if (_isStreamingUserExpandedPane)
                    {
                        num = RootNavigationView.IsPaneOpen;
                        goto IL_01df;
                    }
                    goto IL_01e4;
                }
                num = flag == true;
                goto IL_01df;
            }
        }
        if (AppTitleBar != null)
        {
            _targetOpacities[AppTitleBar] = 0.0;
            AppTitleBar.Visibility = Visibility.Collapsed;
            AppTitleBar.Opacity = 0.0;
            AppTitleBar.Height = 0.0;
        }
        if (CenteredTitleBrandPanel != null)
        {
            _targetOpacities[CenteredTitleBrandPanel] = 0.0;
            CenteredTitleBrandPanel.Visibility = Visibility.Collapsed;
            CenteredTitleBrandPanel.Opacity = 0.0;
        }
        if (PaneBrandPanel != null)
        {
            _targetOpacities[PaneBrandPanel] = 0.0;
            PaneBrandPanel.Visibility = Visibility.Collapsed;
            PaneBrandPanel.Opacity = 0.0;
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Collapsed;
        }
        return;
    IL_01df:
        if (num)
        {
            // Hide CenteredTitleBrandPanel whenever PaneBrandPanel is visible (both inline and windowed overlay)
            // so the title logo and app name never appear twice side-by-side in the title bar.
            if (CenteredTitleBrandPanel != null)
            {
                _targetOpacities[CenteredTitleBrandPanel] = 0.0;
                CenteredTitleBrandPanel.Visibility = Visibility.Collapsed;
                CenteredTitleBrandPanel.Opacity = 0.0;
            }
            if (PaneBrandPanel != null)
            {
                _targetOpacities[PaneBrandPanel] = 1.0;
                PaneBrandPanel.Visibility = Visibility.Visible;
                PaneBrandPanel.Opacity = 1.0;
            }
            if (AppSearchBox != null)
            {
                AppSearchBox.Visibility = Visibility.Visible;
            }
            UpdateCollapsedRailSearchVisibility(true);
            return;
        }
        goto IL_01e4;
    IL_01e4:
        Grid rootGrid = RootGrid;
        double num2 = (((object)rootGrid != null && rootGrid.ActualWidth > 0.0) ? RootGrid.ActualWidth : 1000.0);
        if (CenteredTitleBrandPanel != null)
        {
            if (num2 < 420.0)
            {
                _targetOpacities[CenteredTitleBrandPanel] = 0.0;
                CenteredTitleBrandPanel.Visibility = Visibility.Collapsed;
                CenteredTitleBrandPanel.Opacity = 0.0;
            }
            else
            {
                _targetOpacities[CenteredTitleBrandPanel] = 1.0;
                CenteredTitleBrandPanel.Visibility = Visibility.Visible;
                CenteredTitleBrandPanel.Opacity = 1.0;
                if (CenteredBrandText != null)
                {
                    CenteredBrandText.Visibility = ((num2 < 560.0) ? Visibility.Collapsed : Visibility.Visible);
                }
            }
        }
        if (PaneBrandPanel != null)
        {
            _targetOpacities[PaneBrandPanel] = 0.0;
            PaneBrandPanel.Visibility = Visibility.Collapsed;
            PaneBrandPanel.Opacity = 0.0;
        }
        if (AppSearchBox != null)
        {
            AppSearchBox.Visibility = Visibility.Collapsed;
        }
        UpdateCollapsedRailSearchVisibility(false);
    }

    private void ApplyTitleBarDragRegion()
    {
        try
        {
            if (IsFullscreenPresenterOrExpected || AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                return;
            }
            if (DragRegion != null)
            {
                SetTitleBar(DragRegion);
            }
            else if (AppTitleBar != null)
            {
                SetTitleBar(AppTitleBar);
            }
        }
        catch (Exception)
        {
        }
    }

    private void UpdateTitleBarInsets(bool? isPaneOpen = null)
    {
        try
        {
            if (IsFullscreenPresenterOrExpected || AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                return;
            }
            if (!AppWindowTitleBar.IsCustomizationSupported() || !(AppWindow != null) || !(AppWindow.TitleBar != null) || !(AppTitleBar != null))
            {
                return;
            }
            double num = RootGrid?.XamlRoot?.RasterizationScale ?? 1.0;
            if (num <= 0.0)
            {
                num = 1.0;
            }
            double val = (double)AppWindow.TitleBar.RightInset / num;
            if (AppTitleBarRightPaddingColumn != null)
            {
                AppWindow appWindow = AppWindow;
                bool num2 = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
                AppWindow appWindow2 = AppWindow;
                bool flag = (object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay;
                if (num2 | flag)
                {
                    AppTitleBarRightPaddingColumn.Width = new GridLength(0.0);
                    if (flag)
                    {
                        SyncMiniPlayerCaptionButtons();
                    }
                }
                else
                {
                    AppTitleBarRightPaddingColumn.Width = new GridLength(Math.Max(val, 140.0));
                }
            }
            double val2 = (double)(AppWindow?.TitleBar?.LeftInset).GetValueOrDefault() / num;
            if (!(AppTitleBarLeftPaddingColumn != null))
            {
                return;
            }
            bool? flag2 = isPaneOpen;
            bool num3;
            if (!flag2.HasValue)
            {
                if (!IsStreamingSection)
                {
                    if (_isNavPaneExpanded)
                    {
                        NavigationView rootNavigationView = RootNavigationView;
                        if ((object)rootNavigationView != null)
                        {
                            num3 = rootNavigationView.IsPaneOpen;
                            goto IL_0229;
                        }
                    }
                }
                else if (_isStreamingUserExpandedPane)
                {
                    NavigationView rootNavigationView2 = RootNavigationView;
                    if ((object)rootNavigationView2 != null)
                    {
                        num3 = rootNavigationView2.IsPaneOpen;
                        goto IL_0229;
                    }
                }
                goto IL_0256;
            }
            num3 = flag2 == true;
            goto IL_0229;
        IL_0256:
            AppTitleBarLeftPaddingColumn.Width = new GridLength(Math.Max(val2, RootNavigationView?.CompactPaneLength ?? 48.0));
            return;
        IL_0229:
            if (num3 && RootNavigationView != null && RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left)
            {
                AppTitleBarLeftPaddingColumn.Width = new GridLength(RootNavigationView.OpenPaneLength);
                return;
            }
            goto IL_0256;
        }
        catch (Exception)
        {
        }
    }

    private void OnTransportControlsPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int mouseWheelDelta = e.GetCurrentPoint(TransportControls).Properties.MouseWheelDelta;
        if (mouseWheelDelta != 0)
        {
            AdjustVolume((mouseWheelDelta > 0) ? 5 : (-5));
            e.Handled = true;
        }
    }

    private async void OnFullscreenRequested(object? sender, EventArgs e)
    {
        try
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
            {
                MediaItem currentTrack = _playback.CurrentTrack;
                if ((object)currentTrack != null && currentTrack.IsVideo)
                {
                    _playback.IsVideoPlayerActive = true;
                    if (ActiveVideoStagePage == null && ContentFrame.CurrentSourcePageType != typeof(VideoPage))
                    {
                        RootNavigationView.SelectedItem = FindNavItem("videos");
                        NavigateTo(typeof(VideoPage));
                        await Task.Delay(100);
                    }
                }
            }
            ToggleFullscreen();
        }
        catch (Exception)
        {
        }
    }

    public bool HideMetadataOverlayGlobal()
    {
        bool result = false;
        if (FullscreenMetadataOverlay != null && FullscreenMetadataOverlay.Visibility == Visibility.Visible)
        {
            FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
            result = true;
        }
        if (ContentFrame?.Content is VideoPage videoPage)
        {
            if (videoPage.IsMetadataOverlayVisible)
            {
                videoPage.HideMetadataOverlay();
                result = true;
            }
        }
        else if (ContentFrame?.Content is NowPlayingPage nowPlayingPage && nowPlayingPage.IsMetadataOverlayVisible)
        {
            nowPlayingPage.HideMetadataOverlay();
            result = true;
        }
        if (result)
        {
            LumiereDiagnosticsLogger.Log("[HideMetadataOverlayGlobal] Fullscreen or video metadata overlay was hidden.");
        }
        return result;
    }

    private void ToggleMetadataOverlayGlobal()
    {
        if (ContentFrame?.Content is VideoPage)
        {
            MediaItem currentTrack = AppServices.PlaybackViewModel.CurrentTrack;
            if ((object)currentTrack != null && currentTrack.IsVideo && ContentFrame?.Content is VideoPage videoPage)
            {
                EnsureFullscreenMetadataOverlayLoaded();
                if (!(FullscreenMetadataOverlay != null))
                {
                    return;
                }
                if (FullscreenMetadataOverlay.Visibility == Visibility.Collapsed)
                {
                    ApplyFullscreenSpecularOverlays(IsFullscreenVideoActive);
                    FullscreenMetadataOverlay.MaxHeight = Math.Max(100.0, (RootGrid?.ActualHeight ?? 600.0) - 160.0);
                    FadeElement(FullscreenMetadataOverlay, 1.0, 110.0, collapseOnHide: false);
                    MediaItem currentTrack2 = AppServices.PlaybackViewModel.CurrentTrack;
                    if (currentTrack2 != null)
                    {
                        _ = videoPage.FetchInternetMetadataAsync(currentTrack2);
                    }
                }
                else
                {
                    FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
                }
                return;
            }
        }
        if (ContentFrame?.Content is NowPlayingPage nowPlayingPage)
        {
            _ = nowPlayingPage.ToggleMetadataOverlay();
        }
    }

    private void OnRootGridKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isLocked) return;
        if (Content?.XamlRoot == null)
        {
            return;
        }
        object focusedElement = FocusManager.GetFocusedElement(Content.XamlRoot);
        if (focusedElement is TextBox || focusedElement is AutoSuggestBox || focusedElement is PasswordBox || focusedElement is RichEditBox || focusedElement is ComboBox || e.OriginalSource is TextBox || e.OriginalSource is RichEditBox || e.OriginalSource is PasswordBox || focusedElement is MenuFlyoutItem || focusedElement is ToggleMenuFlyoutItem || focusedElement is RadioMenuFlyoutItem || e.OriginalSource is MenuFlyoutItem || e.OriginalSource is ToggleMenuFlyoutItem || e.OriginalSource is RadioMenuFlyoutItem)
        {
            return;
        }
        bool isCtrlDown = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        bool isShiftDown = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        bool isAltDown = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

        AppWindow currentWindow = AppWindow;
        var presenterKind = (object)currentWindow != null ? currentWindow.Presenter?.Kind : null;
        bool isFullScreen = presenterKind == AppWindowPresenterKind.FullScreen;
        bool isCompactOverlay = presenterKind == AppWindowPresenterKind.CompactOverlay;
        bool isStreamingFullScreenWebView = _isStreamingFullScreen || (isFullScreen && ContentFrame?.Content is IStreamingWebViewPage);
        MediaItem currentTrack = _playback.CurrentTrack;

        var action = GlobalShortcutRouter.Resolve(
            e.Key,
            new GlobalShortcutRouter.ShortcutContext(
                IsCtrlDown: isCtrlDown,
                IsShiftDown: isShiftDown,
                IsAltDown: isAltDown,
                IsFullscreen: isFullScreen,
                IsCompactOverlay: isCompactOverlay,
                IsStreamingFullScreenWebView: isStreamingFullScreenWebView,
                IsInteractiveSpaceFocused: IsInteractiveSpaceFocusElement(focusedElement, e.OriginalSource),
                IsArrowNavigationFocused: IsArrowNavigationFocusElement(focusedElement, e.OriginalSource, e.Key),
                HasCurrentTrack: currentTrack != null,
                IsVideoTrack: currentTrack != null && currentTrack.IsVideo,
                IsEpisodeQueueOpen: TvEpisodeQueueOverlay != null && TvEpisodeQueueOverlay.IsOpen));

        switch (action)
        {
            case GlobalShortcutRouter.ShortcutAction.None:
                return;
            case GlobalShortcutRouter.ShortcutAction.ExitStreamingFullscreen:
                SetFullScreenMode(isFullScreen: false);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.NavigateBack:
                NavigateBack();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.NavigateForward:
                NavigateForward();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.TogglePip:
                TogglePipMode();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.SeekBackwardConfigured:
                SeekRelative(-AppServices.Settings.Current.SkipBackwardInterval);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.SeekForwardConfigured:
                SeekRelative(SkipIntervalHelper.GetConfiguredForwardSeconds());
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.SeekForwardTenSeconds:
                SeekRelative(10.0);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.IncrementalSeekBackward:
                TriggerIncrementalSeek(isForward: false);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.IncrementalSeekForward:
                TriggerIncrementalSeek(isForward: true);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.RestartTrack:
                NotifyActivityInFullscreen();
                _playback.Seek(0.0);
                _playback.Session?.SaveCurrentResumePosition();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.ToggleMetadataOverlay:
                ToggleMetadataOverlayGlobal();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.TriggerEqualizer:
                TransportControls?.TriggerEqualiser();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.TriggerCastToDevice:
                TransportControls?.TriggerCastToDevice();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.OpenSettings:
                NavigateToSettingsPage();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.TogglePlayPause:
                TogglePlayPause();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.ToggleMute:
                ToggleMute();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.VolumeUp:
                AdjustVolume(5.0);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.VolumeDown:
                AdjustVolume(-5.0);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.PreviousTrack:
                NotifyActivityInFullscreen();
                _playback.PreviousCommand.Execute(null);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.NextTrack:
                NotifyActivityInFullscreen();
                _playback.NextCommand.Execute(null);
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.ToggleFullscreen:
                ToggleFullscreen();
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.ToggleEpisodeQueue:
                if (TvEpisodeQueueOverlay != null && TvEpisodeQueueOverlay.IsOpen)
                {
                    TvEpisodeQueueOverlay.Hide();
                }
                else
                {
                    EnsureTvEpisodeQueueOverlay()?.Show();
                }
                e.Handled = true;
                return;
            case GlobalShortcutRouter.ShortcutAction.HandleEscape:
                HandleEscapeShortcut(e);
                return;
        }
    }

    private void HandleEscapeShortcut(KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Escape:
                {
                    if (HideMetadataOverlayGlobal())
                    {
                        e.Handled = true;
                        break;
                    }
                    if (TvEpisodeQueueOverlay != null && TvEpisodeQueueOverlay.IsOpen)
                    {
                        TvEpisodeQueueOverlay.Hide();
                        e.Handled = true;
                        break;
                    }
                    if (VideoHoverPreview != null && VideoHoverPreview.Visibility == Visibility.Visible)
                    {
                        VideoHoverPreview.DismissPreview();
                        e.Handled = true;
                        break;
                    }
                    AppWindow appWindow3 = AppWindow;
                    if ((object)appWindow3 != null && appWindow3.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
                    {
                        TogglePipMode();
                        e.Handled = true;
                        break;
                    }
                    AppWindow appWindow4 = AppWindow;
                    if ((object)appWindow4 != null && appWindow4.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
                    {
                        ToggleFullscreen();
                        e.Handled = true;
                        break;
                    }
                    if (ContentFrame?.Content is HomePage homePage && homePage.TryClearSelection())
                    {
                        e.Handled = true;
                        break;
                    }
                    if (ContentFrame?.Content is PlaylistsPage playlistsPage && playlistsPage.TryCloseDetail())
                    {
                        e.Handled = true;
                        break;
                    }
                    if (ContentFrame?.Content is VideoPage)
                    {
                        NavigateBack();
                        e.Handled = true;
                        break;
                    }
                    if (ContentFrame is Frame contentFrame && contentFrame.CanGoBack &&
                        (!NavigationService.IsStreamingSection(contentFrame.CurrentSourcePageType, contentFrame.Content) || CanGoBackHierarchically))
                    {
                        try
                        {
                            contentFrame.GoBack();
                        }
                        catch (Exception ex)
                        {
                            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                        }
                        e.Handled = true;
                    }
                    break;
                }
        }
    }

    private static bool IsInteractiveSpaceFocusElement(object? focusedElement, object? originalSource) =>
        focusedElement is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
            or ToggleSwitch
            or NavigationViewItem
            or Expander
            or Microsoft.UI.Xaml.Controls.Primitives.SelectorItem
            or ListViewBase
            or Slider
            or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar
        || originalSource is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
            or ToggleSwitch
            or NavigationViewItem
            or Expander;

    private static bool IsArrowNavigationFocusElement(object? focusedElement, object? originalSource, VirtualKey key)
    {
        if (focusedElement is Slider or Microsoft.UI.Xaml.Controls.Primitives.SelectorItem or ListViewBase or NavigationViewItem or RadioButton or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar ||
            originalSource is Slider or RadioButton or Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
        {
            return true;
        }
        if (key is VirtualKey.Left or VirtualKey.Right &&
            (focusedElement is ToggleSwitch || originalSource is ToggleSwitch))
        {
            return true;
        }
        return false;
    }

    private static ScrollViewer? FindScrollableAncestor(DependencyObject? origin)
    {
        DependencyObject? current = origin;
        while (current != null)
        {
            if (current is ScrollViewer sv &&
                (sv.ScrollableHeight > 0.5 || sv.ScrollableWidth > 0.5))
            {
                return sv;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void OnRootGridPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        MediaCard.NotifyScrollActivity();
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive)
        {
            FrameworkElement? scrollTarget = (FrameworkElement?)FindScrollableAncestor(e.OriginalSource as DependencyObject) ?? ContentFrameHost;
            LumenUiBackdropService.Instance.NotifyInteractionMoving(scrollTarget);
        }
        if (e.Handled)
        {
            return;
        }
        PointerPointProperties props = e.GetCurrentPoint(RootGrid).Properties;
        if (props.IsHorizontalMouseWheel)
        {
            HandleHorizontalWheelSwipe(e);
            return;
        }
        AppWindow appWindow = AppWindow;
        bool num = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay;
        bool flag = ContentFrame.Content is NowPlayingPage || (ContentFrame.Content is VideoPage && AppServices.PlaybackViewModel.IsVideoPlayerActive);
        if (num | flag)
        {
            int mouseWheelDelta = props.MouseWheelDelta;
            if (mouseWheelDelta != 0)
            {
                AdjustVolume((mouseWheelDelta > 0) ? 5 : (-5));
                e.Handled = true;
            }
        }
    }

    private void OnFullscreenMediaOpened(MediaPlayer sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                MediaPlaybackItem item = null;
                if (sender.Source is MediaPlaybackItem mediaPlaybackItem)
                {
                    item = mediaPlaybackItem;
                }
                else if (sender.Source is MediaPlaybackList mediaPlaybackList)
                {
                    item = mediaPlaybackList.CurrentItem;
                }
                AppServices.HdrPipeline.ConfigurePipeline(sender, item);
                SyncFrameServerVideoSurface();
                ApplyFullscreenSpecularOverlays();
                Bindings?.Update();
            }
            catch (Exception)
            {
            }
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                UpdateMiniPlayer();
                ApplyPipWindowSize();
            }
        });
    }

    private void TriggerIncrementalSeek(bool isForward)
    {
        try
        {
            NotifyActivityInFullscreen();
            DateTime utcNow = DateTime.UtcNow;
            if (_lastEdgeSeekForward == isForward && (utcNow - _lastEdgeSeekTime).TotalMilliseconds < 1500.0)
            {
                _edgeSeekStreak++;
            }
            else
            {
                _edgeSeekStreak = 1;
            }
            _lastEdgeSeekForward = isForward;
            _lastEdgeSeekTime = utcNow;
            double num;
            if (!isForward)
            {
                num = SkipIntervalHelper.GetConfiguredBackwardSeconds();
            }
            else
            {
                num = SkipIntervalHelper.GetConfiguredForwardSeconds();
            }
            double num2 = num;
            double seconds = num2 * (double)_edgeSeekStreak;
            double seconds2 = (isForward ? num2 : (0.0 - num2));
            SeekRelative(seconds2);
            ShowFullscreenEdgeSeekFeedback(isForward, seconds, _edgeSeekStreak);
        }
        catch (Exception)
        {
        }
    }

    private bool TryHandleFullscreenEdgeTap(Point position)
    {
        try
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow == null || appWindow.Presenter?.Kind != AppWindowPresenterKind.FullScreen || FullscreenVideoContainer == null || FullscreenVideoContainer.Visibility != Visibility.Visible)
            {
                return false;
            }
            double num = FullscreenVideoContainer.ActualWidth;
            if (num <= 0.0)
            {
                num = AppWindow?.Size.Width ?? 0;
            }
            if (num <= 0.0)
            {
                return false;
            }
            double num2 = 0.22;
            bool flag = position.X < num * num2;
            bool flag2 = position.X > num * (1.0 - num2);
            if (!flag && !flag2)
            {
                return false;
            }
            _videoTapClickCount = 0;
            _videoTapVersion++;
            TriggerIncrementalSeek(flag2);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ShowFullscreenEdgeSeekFeedback(bool isForward, double seconds, int streak)
    {
        try
        {
            if (FullscreenSeekBackOverlay == null || FullscreenSeekForwardOverlay == null || FullscreenSeekBackText == null || FullscreenSeekForwardText == null || FullscreenSeekBackSubtext == null || FullscreenSeekForwardSubtext == null)
            {
                return;
            }
            int value = (int)Math.Round(seconds);
            if (isForward)
            {
                FullscreenSeekForwardText.Text = $"+{value}s";
                FullscreenSeekForwardSubtext.Text = "Seek Forward";
                FadeSeekOverlay(FullscreenSeekForwardOverlay, 1.0, 150.0);
                FadeSeekOverlay(FullscreenSeekBackOverlay, 0.0, 100.0);
            }
            else
            {
                FullscreenSeekBackText.Text = $"-{value}s";
                FullscreenSeekBackSubtext.Text = "Seek Backward";
                FadeSeekOverlay(FullscreenSeekBackOverlay, 1.0, 150.0);
                FadeSeekOverlay(FullscreenSeekForwardOverlay, 0.0, 100.0);
            }
            if (_edgeSeekFeedbackTimer == null)
            {
                _edgeSeekFeedbackTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(900L)
                };
                _edgeSeekFeedbackTimer.Tick += (object? s, object e) =>
                {
                    _edgeSeekFeedbackTimer.Stop();
                    FadeSeekOverlay(FullscreenSeekBackOverlay, 0.0, 300.0);
                    FadeSeekOverlay(FullscreenSeekForwardOverlay, 0.0, 300.0);
                };
            }
            _edgeSeekFeedbackTimer.Stop();
            _edgeSeekFeedbackTimer.Start();
        }
        catch (Exception)
        {
        }
    }

    private void FadeSeekOverlay(UIElement? element, double targetOpacity, double durationMs = 200.0)
    {
        try
        {
            if (element == null)
            {
                return;
            }
            bool reveal = targetOpacity > 0.01;
            if (ReferenceEquals(element, FullscreenSeekBackOverlay))
            {
                _isSeekBackOverlayVisible = reveal;
            }
            else if (ReferenceEquals(element, FullscreenSeekForwardOverlay))
            {
                _isSeekForwardOverlayVisible = reveal;
            }
            Visual elementVisual = ElementCompositionPreview.GetElementVisual(element);
            Compositor compositor = elementVisual.Compositor;
            if (targetOpacity > 0.0)
            {
                element.Visibility = Visibility.Visible;
            }
            element.IsHitTestVisible = false;
            RefreshFullscreenSeekAndBadgeLumenChrome();
            ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
            scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(durationMs);
            CubicBezierEasingFunction easingFunction = ((targetOpacity > 0.01) ? compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)) : compositor.CreateCubicBezierEasingFunction(new Vector2(1f, 0f), new Vector2(1f, 1f)));
            scalarKeyFrameAnimation.InsertKeyFrame(1f, (float)targetOpacity, easingFunction);
            elementVisual.StartAnimation("Opacity", scalarKeyFrameAnimation);
            if (targetOpacity > 0.0)
            {
                Size renderSize = element.RenderSize;
                if (renderSize.Width > 0.0 && renderSize.Height > 0.0)
                {
                    elementVisual.CenterPoint = new Vector3((float)(renderSize.Width / 2.0), (float)(renderSize.Height / 2.0), 0f);
                }
                elementVisual.Scale = new Vector3(0.92f, 0.92f, 1f);
                Vector3KeyFrameAnimation vector3KeyFrameAnimation = compositor.CreateVector3KeyFrameAnimation();
                vector3KeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(durationMs);
                CubicBezierEasingFunction easingFunction2 = compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f));
                vector3KeyFrameAnimation.InsertKeyFrame(1f, new Vector3(1f, 1f, 1f), easingFunction2);
                elementVisual.StartAnimation("Scale", vector3KeyFrameAnimation);
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnVideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (!_isFullscreenTransitioning && CurrentPresentationMode == PresentationMode.Fullscreen && Environment.TickCount64 - _lastFullscreenTransitionTicks >= 500 && (!(FullscreenVideoContainer != null) || !TryHandleFullscreenEdgeTap(e.GetPosition(FullscreenVideoContainer))))
        {
            _videoTapClickCount = 0;
            _videoTapVersion++;
            ToggleFullscreen();
        }
    }

    private async void OnVideoTapped(object sender, TappedRoutedEventArgs e)
    {
        try
        {
            Point rootPt = new Point(0, 0);
            try
            {
                rootPt = e.GetPosition(RootGrid);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (FullscreenStreamingDetailsButton != null && FullscreenStreamingDetailsButton.IsLoaded && RootGrid != null && FullscreenStreamingDetailsButton.XamlRoot == RootGrid.XamlRoot && FullscreenStreamingDetailsButton.Visibility == Visibility.Visible && FullscreenMetadataOverlay?.Visibility == Visibility.Visible)
            {
                try
                {
                    GeneralTransform btnTransform = FullscreenStreamingDetailsButton.TransformToVisual(RootGrid);
                    Point btnPt = btnTransform.TransformPoint(new Point(0, 0));
                    Rect btnBounds = new Rect(btnPt.X, btnPt.Y, FullscreenStreamingDetailsButton.ActualWidth, FullscreenStreamingDetailsButton.ActualHeight);
                    if (btnBounds.Contains(rootPt))
                    {
                        LumiereDiagnosticsLogger.Log($"[OnVideoTapped] Click at {rootPt} fell directly on FullscreenStreamingDetailsButton bounds {btnBounds}! Triggering streaming navigation.");
                        e.Handled = true;
                        OnFullscreenStreamingDetailsButtonClick(FullscreenStreamingDetailsButton, new RoutedEventArgs());
                        return;
                    }
                }
                catch (Exception ex)
                {
                    LumiereDiagnosticsLogger.Log($"[OnVideoTapped] Error checking button bounds: {ex.Message}");
                }
            }

            if (CloseFullscreenMetadataButton != null && CloseFullscreenMetadataButton.IsLoaded && RootGrid != null && CloseFullscreenMetadataButton.XamlRoot == RootGrid.XamlRoot && CloseFullscreenMetadataButton.Visibility == Visibility.Visible && FullscreenMetadataOverlay?.Visibility == Visibility.Visible)
            {
                try
                {
                    GeneralTransform closeTransform = CloseFullscreenMetadataButton.TransformToVisual(RootGrid);
                    Point closePt = closeTransform.TransformPoint(new Point(0, 0));
                    Rect closeBounds = new Rect(closePt.X, closePt.Y, CloseFullscreenMetadataButton.ActualWidth, CloseFullscreenMetadataButton.ActualHeight);
                    if (closeBounds.Contains(rootPt))
                    {
                        LumiereDiagnosticsLogger.Log($"[OnVideoTapped] Click at {rootPt} fell on CloseFullscreenMetadataButton bounds {closeBounds}. Closing metadata overlay.");
                        e.Handled = true;
                        HideMetadataOverlayGlobal();
                        return;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (IsSourceInsideOverlay(e.OriginalSource as DependencyObject, rootPt))
            {
                LumiereDiagnosticsLogger.Log("[OnVideoTapped] Click inside overlay ignored by video handler.");
                return;
            }
            e.Handled = true;
            if (HideMetadataOverlayGlobal())
            {
                LumiereDiagnosticsLogger.Log("[OnVideoTapped] Click outside overlay: dismissed metadata overlay.");
                _videoTapClickCount = 0;
                return;
            }
            if (_isFullscreenTransitioning || Environment.TickCount64 - _lastFullscreenTransitionTicks < 500)
            {
                return;
            }
            NotifyActivityInFullscreen();
            _videoTapClickCount++;
            if (_videoTapClickCount == 1)
            {
                int tapVersion = ++_videoTapVersion;
                await Task.Delay(GetDoubleTapDelayMs());
                if (tapVersion == _videoTapVersion)
                {
                    _videoTapClickCount = 0;
                    TogglePlayPause();
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnVideoPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint currentPoint = e.GetCurrentPoint(FullscreenVideoContainer);
        AdjustVolume((currentPoint.Properties.MouseWheelDelta > 0) ? 5 : (-5));
        e.Handled = true;
    }

    private void OnAdvancedColorInfoChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateUiLuminance();
        });
    }

    public void UpdateUiLuminance()
    {
        // Windows DWM scales SDR XAML chrome automatically using SdrWhiteLevelInNits in HDR desktop mode.
        // Lowering control Opacity washes out chrome and causes underlying video bleed-through.
        if (TransportControls != null && TransportControls.Opacity != 1.0)
        {
            TransportControls.Opacity = 1.0;
        }
        if (AppTitleBar != null && AppTitleBar.Opacity != 1.0)
        {
            AppTitleBar.Opacity = 1.0;
        }
    }




    private void SaveWindowBounds()
    {
        WindowBoundsPersistenceService.SaveWindowBounds(
            AppWindow,
            AppServices.Settings.Current,
            _isRestoringBounds,
            _isClosingAnimated,
            _prePipWindowSize,
            _prePipWindowPosition,
            _wasMaximizedBeforePip,
            _subclassHwnd != IntPtr.Zero && IsIconic(_subclassHwnd),
            _subclassHwnd != IntPtr.Zero && IsZoomed(_subclassHwnd),
            static () => AppServices.Settings.SaveImmediate());
    }

    private async void OnGlobalVideoTapped(object sender, TappedRoutedEventArgs e)
    {
        try
        {
            Point rootPt = new Point(0, 0);
            try
            {
                rootPt = e.GetPosition(RootGrid);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (FullscreenStreamingDetailsButton != null && FullscreenStreamingDetailsButton.IsLoaded && RootGrid != null && FullscreenStreamingDetailsButton.XamlRoot == RootGrid.XamlRoot && FullscreenStreamingDetailsButton.Visibility == Visibility.Visible && FullscreenMetadataOverlay?.Visibility == Visibility.Visible)
            {
                try
                {
                    GeneralTransform btnTransform = FullscreenStreamingDetailsButton.TransformToVisual(RootGrid);
                    Point btnPt = btnTransform.TransformPoint(new Point(0, 0));
                    Rect btnBounds = new Rect(btnPt.X, btnPt.Y, FullscreenStreamingDetailsButton.ActualWidth, FullscreenStreamingDetailsButton.ActualHeight);
                    if (btnBounds.Contains(rootPt))
                    {
                        LumiereDiagnosticsLogger.Log($"[OnGlobalVideoTapped] Click at {rootPt} fell directly on FullscreenStreamingDetailsButton bounds {btnBounds}! Triggering streaming navigation.");
                        e.Handled = true;
                        OnFullscreenStreamingDetailsButtonClick(FullscreenStreamingDetailsButton, new RoutedEventArgs());
                        return;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (IsSourceInsideOverlay(e.OriginalSource as DependencyObject, rootPt))
            {
                LumiereDiagnosticsLogger.Log("[OnGlobalVideoTapped] Click inside overlay ignored by global video handler.");
                return;
            }
            e.Handled = true;
            if (HideMetadataOverlayGlobal())
            {
                _videoTapClickCount = 0;
                return;
            }
            AppWindow appWindow = AppWindow;
            bool flag = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
            bool flag2 = ActiveVideoStagePage != null;
            AppWindow appWindow2 = AppWindow;
            if (((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode)
            {
                DispatcherQueue.SafeEnqueue(() =>
                {
                    TogglePipMode();
                    MediaItem currentTrack = _playback.CurrentTrack;
                    if ((object)currentTrack != null && currentTrack.IsVideo && ActiveVideoStagePage == null)
                    {
                        NavigateForTrack(currentTrack);
                    }
                }, "OnGlobalVideoTapped", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 9450);
                return;
            }
            if (!flag && !flag2)
            {
                MediaItem track = _playback.CurrentTrack;
                if ((object)track != null && track.IsVideo)
                {
                    DispatcherQueue.SafeEnqueue(() =>
                    {
                        NavigateForTrack(track);
                    }, "OnGlobalVideoTapped", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 9468);
                    return;
                }
            }
            NotifyActivityInFullscreen();
            _videoTapClickCount++;
            if (_videoTapClickCount == 1)
            {
                int tapVersion = ++_videoTapVersion;
                await Task.Delay(GetDoubleTapDelayMs());
                if (tapVersion == _videoTapVersion)
                {
                    _videoTapClickCount = 0;
                    TogglePlayPause();
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnGlobalVideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_isFullscreenTransitioning || Environment.TickCount64 - _lastFullscreenTransitionTicks < 500)
        {
            return;
        }
        AppWindow appWindow = AppWindow;
        bool flag = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        bool flag2 = ActiveVideoStagePage != null;
        AppWindow appWindow2 = AppWindow;
        if (((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode)
        {
            DispatcherQueue.SafeEnqueue(() =>
            {
                TogglePipMode();
            }, "OnGlobalVideoDoubleTapped", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 9499);
            return;
        }
        if (!flag && !flag2)
        {
            MediaItem track = _playback.CurrentTrack;
            if ((object)track != null && track.IsVideo)
            {
                DispatcherQueue.SafeEnqueue(() =>
                {
                    NavigateForTrack(track);
                }, "OnGlobalVideoDoubleTapped", "V:\\Projects\\Lumiere\\MainWindow.xaml.cs", 9507);
                return;
            }
        }
        if (!(FullscreenVideoContainer != null) || !TryHandleFullscreenEdgeTap(e.GetPosition(FullscreenVideoContainer)))
        {
            _videoTapClickCount = 0;
            _videoTapVersion++;
            ToggleFullscreen();
        }
    }

    private void OnGlobalVideoPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        PointerPoint currentPoint = e.GetCurrentPoint(GlobalVideoPlayer);
        AdjustVolume((currentPoint.Properties.MouseWheelDelta > 0) ? 5 : (-5));
        e.Handled = true;
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        OverlappedPresenter obj = AppWindow?.Presenter as OverlappedPresenter;
        if (((object)obj != null && obj.State == OverlappedPresenterState.Minimized) || (_subclassHwnd != IntPtr.Zero && IsIconic(_subclassHwnd)) || e.NewSize.Width <= 0.0 || e.NewSize.Height <= 0.0)
        {
            return;
        }
        AppWindow appWindow = AppWindow;
        if (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode || _expectedPresenterKind == AppWindowPresenterKind.CompactOverlay)
        {
            return;
        }
        VideoHoverPreview?.ClosePreview();
        if (FullscreenMetadataOverlay != null)
        {
            FullscreenMetadataOverlay.MaxHeight = Math.Max(100.0, e.NewSize.Height - 160.0);
        }
        AppWindow appWindow2 = AppWindow;
        int num;
        if ((object)appWindow2 == null)
        {
            num = 0;
        }
        else
        {
            num = ((appWindow2.Presenter?.Kind == AppWindowPresenterKind.FullScreen) ? 1 : 0);
            if (num != 0)
            {
                UpdateFullscreenPlayerLayout();
                goto IL_015f;
            }
        }
        if (!_isFullscreenTransitioning)
        {
            SyncFloatingVideoPlayer();
        }
        goto IL_015f;
    IL_015f:
        MediaItem currentTrack = _playback.CurrentTrack;
        bool flag = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
        if (num == 0 && !_isFullscreenTransitioning && !flag)
        {
            if (_resizePerformanceTimer == null)
            {
                _resizePerformanceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(150L)
                };
                _resizePerformanceTimer.Tick += (object? s, object args) =>
                {
                    _resizePerformanceTimer.Stop();
                    if (!IsCurrentBackdropSolidWindow())
                    {
                        AppWindow appWindow3 = AppWindow;
                        if ((object)appWindow3 == null || appWindow3.Presenter?.Kind != AppWindowPresenterKind.FullScreen)
                        {
                            RootGrid.Background = null;
                        }
                    }
                    else
                    {
                        UpdateRootGridBackground();
                    }
                };
            }
            if (IsCurrentBackdropSolidWindow())
            {
                if (RootGrid != null && RootGrid.Background == null)
                {
                    UpdateRootGridBackground();
                }
            }
            _resizePerformanceTimer?.Stop();
            _resizePerformanceTimer?.Start();
        }
        UpdateTitleBarInsets();
        UpdateTitleBarBrandResponsiveness(e.NewSize.Width);
        double num2 = Math.Abs(e.NewSize.Width - e.PreviousSize.Width);
        ScheduleNavPaneResponsiveness(e.NewSize.Width, num2 > 150.0);
        if (num == 0 && AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen)
        {
            NotifyLumenDesktopBoundsChanged();
        }
        if (LumenUiBackdropService.Instance.IsThemeActive && !IsVideoPlaybackActive && num == 0)
        {
            LumenUiBackdropService.Instance.NotifyInteractionMoving(ContentFrameHost);
        }
    }

    private void UpdateTitleBarBrandResponsiveness(double width)
    {
        if (CenteredTitleBrandPanel == null || CenteredTitleBrandPanel.Visibility != Visibility.Visible)
        {
            return;
        }
        AppWindow appWindow = AppWindow;
        if (((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode || _expectedPresenterKind == AppWindowPresenterKind.CompactOverlay)
        {
            return;
        }
        if (width < 420.0)
        {
            _targetOpacities[CenteredTitleBrandPanel] = 0.0;
            CenteredTitleBrandPanel.Visibility = Visibility.Collapsed;
            CenteredTitleBrandPanel.Opacity = 0.0;
            return;
        }
        _targetOpacities[CenteredTitleBrandPanel] = 1.0;
        CenteredTitleBrandPanel.Visibility = Visibility.Visible;
        CenteredTitleBrandPanel.Opacity = 1.0;
        if (CenteredBrandText != null)
        {
            CenteredBrandText.Visibility = ((width < 560.0) ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    private void ScheduleNavPaneResponsiveness(double width, bool immediate = false)
    {
        _pendingNavPaneWidth = width;
        if (immediate)
        {
            _navPaneResponsivenessTimer?.Stop();
            ApplyNavPaneResponsiveness(_pendingNavPaneWidth);
            return;
        }
        if (_navPaneResponsivenessTimer == null)
        {
            _navPaneResponsivenessTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(60L)
            };
            _navPaneResponsivenessTimer.Tick += (object? s, object args) =>
            {
                _navPaneResponsivenessTimer.Stop();
                ApplyNavPaneResponsiveness(_pendingNavPaneWidth);
            };
        }
        _navPaneResponsivenessTimer.Stop();
        _navPaneResponsivenessTimer.Start();
    }

    private void ApplyNavPaneResponsiveness(double width)
    {
        if (RootNavigationView == null || width <= 0.0)
        {
            return;
        }
        AppWindow appWindow = AppWindow;
        bool num = (object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        AppWindow appWindow2 = AppWindow;
        bool flag = ((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode || _expectedPresenterKind == AppWindowPresenterKind.CompactOverlay;
        if (num | flag)
        {
            return;
        }
        _isUpdatingNavPaneResponsiveness = true;
        try
        {
            bool isMaximized = IsAppMaximized;
            NavigationViewPaneDisplayMode navigationViewPaneDisplayMode;
            if (IsStreamingSection)
            {
                navigationViewPaneDisplayMode = (width < 540.0)
                    ? NavigationViewPaneDisplayMode.LeftMinimal
                    : NavigationViewPaneDisplayMode.LeftCompact;
            }
            else if (isMaximized)
            {
                navigationViewPaneDisplayMode = NavigationViewPaneDisplayMode.Left;
            }
            else
            {
                navigationViewPaneDisplayMode = (width < 540.0)
                    ? NavigationViewPaneDisplayMode.LeftMinimal
                    : NavigationViewPaneDisplayMode.LeftCompact;
            }

            NavigationViewPaneDisplayMode previousDisplayMode = RootNavigationView.PaneDisplayMode;
            if (previousDisplayMode != navigationViewPaneDisplayMode)
            {
                RootNavigationView.PaneDisplayMode = navigationViewPaneDisplayMode;
            }
            switch (navigationViewPaneDisplayMode)
            {
                case NavigationViewPaneDisplayMode.LeftMinimal:
                    if (RootNavigationView.IsPaneOpen)
                    {
                        RootNavigationView.IsPaneOpen = false;
                    }
                    _isUserExpandedDrawer = false;
                    _isStreamingUserExpandedPane = false;
                    break;
                case NavigationViewPaneDisplayMode.LeftCompact:
                    bool shouldBeOpen = IsStreamingSection ? _isStreamingUserExpandedPane : _isUserExpandedDrawer;
                    if (!shouldBeOpen && RootNavigationView.IsPaneOpen)
                    {
                        RootNavigationView.IsPaneOpen = false;
                    }
                    else if (shouldBeOpen && !RootNavigationView.IsPaneOpen)
                    {
                        RootNavigationView.IsPaneOpen = true;
                    }
                    break;
                default: // Left (Maximized / Completely in Full on non-streaming)
                    if (previousDisplayMode != NavigationViewPaneDisplayMode.Left)
                    {
                        _isNavPaneExpanded = true;
                    }
                    if (RootNavigationView.IsPaneOpen != _isNavPaneExpanded)
                    {
                        RootNavigationView.IsPaneOpen = _isNavPaneExpanded;
                    }
                    _isUserExpandedDrawer = false;
                    break;
            }
            UpdateTitleBarLayout();
            UpdateNavigationPaneTheming();
            EnsureSelectedNavItemMatchesCurrentPage();
            if (LumenUiBackdropService.Instance.IsThemeActive)
            {
                LumenUiBackdropService.Instance.NotifyEnvironmentChanged(recapture: !IsVideoPlaybackActive);
            }
            SyncFloatingVideoPlayer();
        }
        catch (Exception)
        {
        }
        finally
        {
            _isUpdatingNavPaneResponsiveness = false;
        }
    }

    private void OnFullscreenVideoContainerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (FullscreenMetadataOverlay != null)
        {
            FullscreenMetadataOverlay.MaxHeight = Math.Max(100.0, e.NewSize.Height - 160.0);
        }
        UpdateFullscreenPlayerLayout();
    }

    private void OnMainWindowKeyDown(object sender, KeyRoutedEventArgs e)
    {
        OnRootGridKeyDown(sender, e);
    }

    private void SyncFloatingVideoPlayer(bool force = false)
    {
        if (FloatingVideoContainer == null || GlobalVideoPlayer == null || _isFullscreenTransitioning || _isPipTransitioning || _isSyncingFloatingPlayer)
        {
            return;
        }
        _isSyncingFloatingPlayer = true;
        try
        {
            AppWindow appWindow = AppWindow;
            bool flag = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay) || _wasInPipMode || _expectedPresenterKind == AppWindowPresenterKind.CompactOverlay;
            AppWindow appWindow2 = AppWindow;
            MediaItem currentTrack;
            if (((object)appWindow2 != null && appWindow2.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen)
            {
                VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
                FloatingVideoContainer.Clip = null;
                Grid.SetRow(FloatingVideoContainer, 0);
                Grid.SetRowSpan(FloatingVideoContainer, 2);
                _floatingSyncRetryCount = 0;
                TransportControls?.SetMiniVideoPlayer(null);
                currentTrack = _playback.CurrentTrack;
                if ((object)currentTrack == null || !currentTrack.IsVideo || !_playback.IsVideoPlayerActive || _isStreamingFullScreen)
                {
                    if (FloatingVideoContainer.Visibility != Visibility.Collapsed)
                    {
                        FloatingVideoContainer.Visibility = Visibility.Collapsed;
                    }
                    return;
                }
                if (GlobalVideoPlayer.Parent != FloatingVideoContainer)
                {
                    ReparentGlobalVideoPlayer(FloatingVideoContainer);
                }
                double fsHostW = FullscreenVideoContainer?.ActualWidth > 1 ? FullscreenVideoContainer.ActualWidth : (RootGrid?.ActualWidth ?? 0.0);
                double fsHostH = FullscreenVideoContainer?.ActualHeight > 1 ? FullscreenVideoContainer.ActualHeight : (RootGrid?.ActualHeight ?? 0.0);
                var fsPlacement = Helpers.VideoAspectLayoutHelper.ComputeStagePlacement(
                    fsHostW,
                    fsHostH,
                    _playback?.SelectedAspectRatio ?? AspectRatioOption.Auto,
                    _playback?.VideoStretch ?? Stretch.Uniform);
                GlobalVideoPlayer.Width = fsPlacement.Width;
                GlobalVideoPlayer.Height = fsPlacement.Height;
                GlobalVideoPlayer.HorizontalAlignment = double.IsNaN(fsPlacement.Width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
                GlobalVideoPlayer.VerticalAlignment = double.IsNaN(fsPlacement.Height) ? VerticalAlignment.Stretch : VerticalAlignment.Center;
                GlobalVideoPlayer.Stretch = fsPlacement.Stretch;
                GlobalVideoPlayer.Visibility = Visibility.Visible;
                GlobalVideoPlayer.IsHitTestVisible = true;
                if (GlobalVideoPlayer.MediaPlayer == null && _playback?.Session?.MediaPlayer != null)
                {
                    try
                    {
                        GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                LumenVideoFrameService.Instance.IsMiniPlayerDocked = false;
                LumenVideoFrameService.Instance.MiniPlayerCornerRadius = 0f;
                FloatingVideoContainer.CornerRadius = new CornerRadius(0.0);
                FloatingVideoContainer.Margin = new Thickness(0.0);
                FloatingVideoContainer.Width = double.NaN;
                FloatingVideoContainer.Height = double.NaN;
                FloatingVideoContainer.MaxWidth = double.PositiveInfinity;
                FloatingVideoContainer.MaxHeight = double.PositiveInfinity;
                FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
                FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Stretch;
                if (FloatingVideoContainer.Visibility != Visibility.Visible)
                {
                    FloatingVideoContainer.Visibility = Visibility.Visible;
                }
                return;
            }
            if (flag)
            {
                LumenVideoFrameService.Instance.IsMiniPlayerDocked = false;
                LumenVideoFrameService.Instance.MiniPlayerCornerRadius = 0f;
                VisualDiagnosticsHelper.ClearVisualClip(FloatingVideoContainer, ref _floatingMiniPlayerClip);
                FloatingVideoContainer.Clip = null;
                FloatingVideoContainer.IsHitTestVisible = false;
                _floatingSyncRetryCount = 0;
                TransportControls?.SetMiniVideoPlayer(null);
                if (FloatingVideoContainer.Visibility != Visibility.Collapsed)
                {
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
                return;
            }
            currentTrack = _playback.CurrentTrack;
            if ((object)currentTrack == null || !currentTrack.IsVideo || !_playback.IsVideoPlayerActive)
            {
                ResetFloatingVideoContainerToCollapsed();
                _floatingSyncRetryCount = 0;
                TransportControls?.SetMiniVideoPlayer(null);
                return;
            }
            if (ActiveVideoStagePage is { } stagePage)
            {
                _floatingSyncRetryCount = 0;
                TransportControls?.SetMiniVideoPlayer(null);
                if (GlobalVideoPlayer.MediaPlayer != _playback?.Session?.MediaPlayer && _playback?.Session?.MediaPlayer != null)
                {
                    try
                    {
                        GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer);
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                if (stagePage.GetVideoHostPanel() is Panel panel2)
                {
                    try
                    {
                        if (stagePage is VideoPage videoPage)
                        {
                            VisualDiagnosticsHelper.ValidateVideoHostIntegrity(videoPage, panel2, FloatingVideoContainer, RootNavigationView);
                        }
                        else
                        {
                            VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(panel2, panel2.Name);
                        }
                        DockGlobalVideoPlayerToPageHost(panel2);
                        ResetFloatingVideoContainerToCollapsed();
                        return;
                    }
                    catch (Exception)
                    {
                        return;
                    }
                }
                if (FloatingVideoContainer.Visibility != Visibility.Collapsed)
                {
                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                }
                return;
            }
            GlobalVideoPlayer.IsHitTestVisible = false;
            bool reparentedToFloating = GlobalVideoPlayer.Parent != FloatingVideoContainer;
            if (reparentedToFloating)
            {
                // Ensure FloatingVideoContainer never sits at stale (0,0) or old morph bounds before attaching GlobalVideoPlayer.
                ResetFloatingVideoContainerToCollapsed();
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
            GlobalVideoPlayer.Visibility = Visibility.Visible;
            GlobalVideoPlayer.IsHitTestVisible = true;
            FloatingVideoContainer.Clip = null;
            FrameworkElement frameworkElement = TransportControls?.MiniPlayerHost;
            if (frameworkElement != null)
            {
                TransportBar transportControls = TransportControls;
                if ((object)transportControls != null && transportControls.Visibility == Visibility.Visible)
                {
                    if (frameworkElement.IsLoaded && frameworkElement.XamlRoot != null && RootGrid?.XamlRoot != null && frameworkElement.XamlRoot == RootGrid.XamlRoot && frameworkElement.ActualWidth > 0.0 && frameworkElement.ActualHeight > 0.0)
                    {
                        if (_playback?.Session?.MediaPlayer != null)
                        {
                            try
                            {
                                TransportControls?.SetMiniVideoPlayer(_playback.Session.MediaPlayer);
                                // Flush MiniAlbumArt's 16:9 width adjustment before TransformToVisual measures dock coordinates.
                                TransportControls?.UpdateLayout();
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                        try
                        {
                            _floatingSyncRetryCount = 0;
                            Visual floatingVisual = ElementCompositionPreview.GetElementVisual(FloatingVideoContainer);
                            // Do NOT zero Visual.Offset here: WinUI 3 stores Margin alignment in Visual.Offset,
                            // so zeroing it when Margin matches the prior value teleports the mini-player to (0, 0).
                            VisualDiagnosticsHelper.ResetAndValidateVisualTransform(floatingVisual, resetOffset: false);
                            Grid.SetRow(FloatingVideoContainer, 0);
                            Grid.SetRowSpan(FloatingVideoContainer, 2);
                            Canvas.SetZIndex(FloatingVideoContainer, 595);
                            Point point = frameworkElement.TransformToVisual(RootGrid).TransformPoint(new Point(0f, 0f));
                            double targetWidth = (!double.IsNaN(frameworkElement.Width) && frameworkElement.Width > 0.0)
                                ? frameworkElement.Width
                                : frameworkElement.ActualWidth;
                            double targetHeight = (!double.IsNaN(frameworkElement.Height) && frameworkElement.Height > 0.0)
                                ? frameworkElement.Height
                                : frameworkElement.ActualHeight;
                            double actualWidth = targetWidth > 0.0 ? targetWidth : frameworkElement.ActualWidth;
                            double actualHeight = targetHeight > 0.0 ? targetHeight : frameworkElement.ActualHeight;
                            bool awaitingHostResize = Math.Abs(frameworkElement.ActualWidth - actualWidth) > 0.5 ||
                                                      Math.Abs(frameworkElement.ActualHeight - actualHeight) > 0.5;

                            // MiniPlayerHost is situated in the bottom TransportBar.
                            // If TransformToVisual returns (0, 0), top-of-window, or invalid values due to layout transitions,
                            // clamp to a deterministic bottom dock position and schedule a low-priority re-sync.
                            double rootHeight = (RootGrid != null && RootGrid.ActualHeight > 0.0) ? RootGrid.ActualHeight : 720.0;
                            double minExpectedY = Math.Max(100.0, rootHeight - 200.0);
                            bool isAnomalous = double.IsNaN(point.X) || double.IsNaN(point.Y) ||
                                               double.IsInfinity(point.X) || double.IsInfinity(point.Y) ||
                                               point.X < 8.0 || point.Y < minExpectedY || (Math.Abs(point.X) < 1.0 && Math.Abs(point.Y) < 1.0);

                            if (isAnomalous)
                            {
                                // Keep the mini-video hidden until the bottom TransportBar layout resolves so it
                                // never flashes near (0,0) over the Home nav item during VideoPage -> HomePage transitions.
                                if (FloatingVideoContainer.Visibility != Visibility.Collapsed)
                                {
                                    FloatingVideoContainer.Visibility = Visibility.Collapsed;
                                }
                                _ = DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                                {
                                    SyncFloatingVideoPlayer(force: true);
                                });
                                return;
                            }

                            if (awaitingHostResize)
                            {
                                _ = DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                                {
                                    SyncFloatingVideoPlayer(force: true);
                                });
                            }

                            bool crossedMiniBoundary = reparentedToFloating ||
                                                       FloatingVideoContainer.Visibility != Visibility.Visible ||
                                                       double.IsNaN(FloatingVideoContainer.Width) ||
                                                       Math.Abs(FloatingVideoContainer.Width - actualWidth) > 2.0;

                            Thickness desiredMargin = new(point.X, point.Y, 0.0, 0.0);
                            bool marginUnchanged = FloatingVideoContainer.Margin == desiredMargin;
                            FloatingVideoContainer.Width = actualWidth;
                            FloatingVideoContainer.Height = actualHeight;
                            FloatingVideoContainer.MaxWidth = actualWidth;
                            FloatingVideoContainer.MaxHeight = actualHeight;
                            FloatingVideoContainer.Margin = desiredMargin;
                            FloatingVideoContainer.HorizontalAlignment = HorizontalAlignment.Left;
                            FloatingVideoContainer.VerticalAlignment = VerticalAlignment.Top;
                            if (marginUnchanged)
                            {
                                FloatingVideoContainer.InvalidateArrange();
                            }
                            if (crossedMiniBoundary)
                            {
                                LumiereDiagnosticsLogger.Log($"[MiniPlayer.Dock] x={point.X:F1} y={point.Y:F1} w={actualWidth:F1} h={actualHeight:F1} rootH={rootHeight:F1} visOff=({floatingVisual.Offset.X:F1},{floatingVisual.Offset.Y:F1})");
                            }
                            bool wasMiniDocked = LumenVideoFrameService.Instance.IsMiniPlayerDocked;
                            bool isMiniLumen = !ThemeHelper.IsFullscreenPresentationActive &&
                                               AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen &&
                                               !LumenVideoFrameService.IsHighContrastActive;
                            float miniCornerRadius = isMiniLumen
                                ? (float)LumenGeometry.ComputeConcentricRadius(14.0, 6.0)
                                : 4f;
                            bool radiusChanged = MathF.Abs(LumenVideoFrameService.Instance.MiniPlayerCornerRadius - miniCornerRadius) > 0.1f;
                            LumenVideoFrameService.Instance.IsMiniPlayerDocked = true;
                            LumenVideoFrameService.Instance.MiniPlayerCornerRadius = miniCornerRadius;
                            LumenVideoFrameService.Instance.MiniPlayerIsLightTheme = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
                            FloatingVideoContainer.CornerRadius = new CornerRadius(miniCornerRadius);
                            // Keep host background transparent under rounded SwapChain corners so black triangles never peek behind the capsule.
                            FloatingVideoContainer.Background = isMiniLumen
                                ? (_cachedTransparentBrush ??= new SolidColorBrush(Colors.Transparent))
                                : (_cachedBlackBrush ?? (_cachedBlackBrush = new SolidColorBrush(Color.FromArgb(byte.MaxValue, 0, 0, 0))));
                            FloatingVideoContainer.IsHitTestVisible = true;
                            VisualDiagnosticsHelper.ApplyRoundedCornerClip(
                                FloatingVideoContainer,
                                miniCornerRadius,
                                ref _floatingMiniPlayerClip,
                                (float)actualWidth,
                                (float)actualHeight);
                            if ((!wasMiniDocked || radiusChanged) && isMiniLumen)
                            {
                                LumenUiBackdropService.Instance.EnsureFreshCapture(LumenCaptureHost);
                                _frameServerPresenter?.SignalFrameServerRedraw(force: true);
                            }
                            GlobalVideoPlayer.Width = double.NaN;
                            GlobalVideoPlayer.Height = double.NaN;
                            GlobalVideoPlayer.HorizontalAlignment = HorizontalAlignment.Stretch;
                            GlobalVideoPlayer.VerticalAlignment = VerticalAlignment.Stretch;
                            GlobalVideoPlayer.Stretch = Stretch.UniformToFill;
                            if (FloatingVideoContainer.Visibility != Visibility.Visible)
                            {
                                FloatingVideoContainer.Visibility = Visibility.Visible;
                            }
                            try { FloatingVideoContainer.UpdateLayout(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                            if (LumenVideoFrameService.IsVideoFrameServerNeededForVideo)
                            {
                                SyncFrameServerVideoSurfaceFast();
                                RenderFrameServerSwapChain();
                            }
                            else if (crossedMiniBoundary)
                            {
                                ScheduleMpoSurfaceRebindIfNeeded(reparentedToFloating, crossedMiniStageBoundary: true);
                            }
                            return;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    else if (_floatingSyncRetryCount < 8)
                    {
                        _floatingSyncRetryCount++;
                        _ = DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            SyncFloatingVideoPlayer(force: true);
                        });
                    }
                }
            }
            TransportControls?.SetMiniVideoPlayer(null);
            ResetFloatingVideoContainerToCollapsed();
        }
        catch (Exception)
        {
        }
        finally
        {
            _isSyncingFloatingPlayer = false;
        }
    }
}
