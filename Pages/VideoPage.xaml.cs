using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using System.Linq;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels.Lumex;

namespace LumiereMediaPlayer.Pages;

public sealed partial class VideoPage : Page, IGlassyOverlayRefreshable, IVideoStagePage
{
    public VideoViewModel ViewModel { get; } = AppServices.VideoViewModel;
    public LumexTelemetryOverlayViewModel LumexTelemetry { get; } = AppServices.LumexTelemetryViewModel;
    private readonly ITmdbService _tmdbService = AppServices.TmdbService;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly PropertyChangedEventHandler _playbackPropertyChangedHandler;
    private readonly PropertyChangedEventHandler _lumexTelemetryChangedHandler;
    private readonly RoutedEventHandler _closeFullscreenHandler;
    private DispatcherTimer? _lumexHudHideTimer;
    private bool _isLumexHudPointerOver;
    private bool _eventHandlersDetached = true;
    private bool _isNavigatedFrom;
    private bool _isMetadataModalTracked;
    public bool IsNavigatedFrom => _isNavigatedFrom;
    public bool IsHostingVideoOnScreen => !_isNavigatedFrom;
    public Panel? GetVideoHostPanel() => VideoPlayerHost;
    private int _videoTapClickCount = 0;
    private int _videoTapVersion = 0;
    private System.Threading.CancellationTokenSource? _videoTapCts;
    private long _lastVideoTapTicks = 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private static int GetDoubleTapDelayMs()
    {
        try
        {
            uint time = GetDoubleClickTime();
            if (time > 0) return (int)Math.Clamp(time, 250, 750);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return 300;
    }

    private void CancelPendingVideoTap()
    {
        _videoTapClickCount = 0;
        _videoTapVersion++;
        if (_videoTapCts != null)
        {
            try { _videoTapCts.Cancel(); _videoTapCts.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _videoTapCts = null;
        }
    }
    private RoutedEventHandler? _streamingClickHandler;
    private RoutedEventHandler? _fullscreenStreamingClickHandler;

    public VideoPage()
    {
        InitializeComponent();
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
        _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
        _playbackPropertyChangedHandler = OnPlaybackPropertyChanged;
        _lumexTelemetryChangedHandler = OnLumexTelemetryPropertyChanged;
        _closeFullscreenHandler = (_, _) => HideMetadataOverlay();

        AttachEventHandlers();

        this.Loaded += OnLoaded;
        this.Unloaded += OnUnloaded;
        this.SizeChanged += OnPageSizeChanged;

        if (CloseMetadataButton != null)
        {
            CloseMetadataButton.Click += (_, _) => HideMetadataOverlay();
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isFullscreen) return;
        UpdateLayoutForWidth(e.NewSize.Width);
    }

    private bool _isFullscreen;
    public bool IsFullscreen => _isFullscreen;

    public void SetFullscreenPresentation(bool isFullscreen, bool deferQueueReveal = false)
    {
        _isFullscreen = isFullscreen;
        ViewModel.IsFullscreen = isFullscreen;
        UpdateLumexPlayerPresentation();

        if (isFullscreen)
        {
            if (QueueColumn != null) QueueColumn.Width = new GridLength(0);
            if (PlayerSidebarGrid != null) PlayerSidebarGrid.ColumnSpacing = 0;
            if (VideoListBorder != null) VideoListBorder.Visibility = Visibility.Collapsed;
            if (ShowQueueButton != null) ShowQueueButton.Visibility = Visibility.Collapsed;
            RefreshQueueToggleGlassyChrome();

            if (PageContent != null)
            {
                PageContent.Margin = new Thickness(0);
                PageContent.RowSpacing = 0;
            }
            if (VideoPlayerContainer != null)
            {
                VideoPlayerContainer.BorderThickness = new Thickness(0);
                VideoPlayerContainer.CornerRadius = new CornerRadius(0);
            }
            if (VideoPlayerHost != null)
            {
                VideoPlayerHost.CornerRadius = new CornerRadius(0);
            }
        }
        else
        {
            if (PlayerColumn != null) PlayerColumn.Width = new GridLength(1, GridUnitType.Star);
            if (QueueColumn != null) QueueColumn.Width = new GridLength(_isQueueVisible ? 340 : 0);
            if (PlayerSidebarGrid != null) PlayerSidebarGrid.ColumnSpacing = _isQueueVisible ? 16 : 0;
            if (VideoListBorder != null)
            {
                VideoListBorder.Visibility = _isQueueVisible ? Visibility.Visible : Visibility.Collapsed;
                if (deferQueueReveal && _isQueueVisible)
                {
                    var qVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(VideoListBorder);
                    if (qVisual != null)
                    {
                        qVisual.StopAnimation("Opacity");
                        qVisual.Opacity = 0f;
                    }
                    VideoListBorder.Opacity = 0.0;
                }
            }
            if (ShowQueueButton != null) ShowQueueButton.Visibility = _isQueueVisible ? Visibility.Collapsed : Visibility.Visible;
            RefreshQueueToggleGlassyChrome();

            if (PageContent != null)
            {
                bool isNarrow = ActualWidth > 0 ? ActualWidth < 960 : false;
                string marginKey = isNarrow ? "PageContentMarginNarrow" : "PageContentMargin";
                var normalMargin = Application.Current.Resources.TryGetValue(marginKey, out var m) && m is Thickness th
                    ? th
                    : (isNarrow ? new Thickness(16, 44, 16, 16) : new Thickness(32, 48, 32, 24));
                PageContent.Margin = normalMargin;
                PageContent.RowSpacing = 16;
            }
            if (VideoPlayerContainer != null)
            {
                VideoPlayerContainer.BorderThickness = new Thickness(1);
                VideoPlayerContainer.CornerRadius = new CornerRadius(0);
            }
            if (VideoPlayerHost != null)
            {
                VideoPlayerHost.CornerRadius = new CornerRadius(0);
            }
        }
    }

    public void EnsurePlayerDocked()
    {
        if (_isNavigatedFrom) return;
        var mainWin = App.MainWindowInstance;
        if (mainWin == null || mainWin.GlobalVideoPlayer == null || VideoPlayerHost == null) return;

        // Invariant: Cannot dock player into host if the page or host is not attached to the visual tree
        if (!this.IsLoaded || this.XamlRoot == null || !VideoPlayerHost.IsLoaded)
        {
            return;
        }

        // Invariant: If app is currently in Fullscreen, transitioning, or in PiP,
        // GlobalVideoPlayer belongs in FloatingVideoContainer / MiniVideoHost, NOT VideoPlayerHost!
        if (_isFullscreen ||
            (mainWin.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (mainWin.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay) ||
            (mainWin.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (mainWin.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay) ||
            (mainWin.CurrentPresentationMode == Models.PresentationMode.Pip) ||
            mainWin.IsFullscreenTransitioning)
        {
            return;
        }

        try
        {
            VisualDiagnosticsHelper.ValidateVideoHostIntegrity(
                this,
                VideoPlayerHost,
                mainWin.FloatingVideoContainer,
                mainWin.RootNavigationView);
            mainWin.DockGlobalVideoPlayerToPageHost(VideoPlayerHost);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoPage] EnsurePlayerDocked handled exception: {ex.Message}");
        }
    }

    public Windows.Foundation.Rect GetPlayerHostBoundsInWindow(UIElement rootGrid)
    {
        if (VideoPlayerHost == null || rootGrid == null)
        {
            return Windows.Foundation.Rect.Empty;
        }

        if (!VideoPlayerHost.IsLoaded || !(rootGrid is FrameworkElement rootFe && rootFe.IsLoaded) ||
            VideoPlayerHost.XamlRoot == null || rootGrid.XamlRoot == null ||
            VideoPlayerHost.XamlRoot != rootGrid.XamlRoot)
        {
            return Windows.Foundation.Rect.Empty;
        }

        try
        {
            if (VideoPlayerHost.IsLoaded && rootGrid != null && VideoPlayerHost.XamlRoot == rootGrid.XamlRoot && VideoPlayerHost.ActualWidth > 0 && VideoPlayerHost.ActualHeight > 0)
            {
                var transform = VideoPlayerHost.TransformToVisual(rootGrid);
                return transform.TransformBounds(new Windows.Foundation.Rect(0, 0, (float)VideoPlayerHost.ActualWidth, (float)VideoPlayerHost.ActualHeight));
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return Windows.Foundation.Rect.Empty;
    }

    public void FadeQueue(double targetOpacity, int durationMs = 120)
    {
        if (VideoListBorder == null) return;
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(VideoListBorder);
            if (visual == null)
            {
                VideoListBorder.Opacity = targetOpacity;
                return;
            }

            var compositor = visual.Compositor;
            if (compositor == null || !ThemeHelper.IsAnimationEnabled || durationMs <= 0)
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = (float)targetOpacity;
                VideoListBorder.Opacity = targetOpacity;
                return;
            }

            visual.StopAnimation("Opacity");
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(1.0f, (float)targetOpacity, compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.16f, 1.0f),
                new System.Numerics.Vector2(0.3f, 1.0f)));
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);

            var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
            batch.Completed += (_, _) =>
            {
                try { batch.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (VideoListBorder != null)
                    {
                        VideoListBorder.Opacity = targetOpacity;
                        visual.Opacity = (float)targetOpacity;
                    }
                });
            };

            visual.StartAnimation("Opacity", anim);
            batch.End();
        }
        catch
        {
            VideoListBorder.Opacity = targetOpacity;
        }
    }

    private bool? _isNarrowHeader;
    private bool _isQueueManuallyToggled;
    private bool _isQueueVisible = true;
    public bool IsQueueVisible => _isQueueVisible;

    public void ToggleQueue()
    {
        _isQueueManuallyToggled = true;
        SetQueueVisibility(!_isQueueVisible);
    }

    private void SetQueueVisibility(bool visible)
    {
        _isQueueVisible = visible;
        if (VideoListBorder == null || QueueColumn == null || PlayerSidebarGrid == null) return;

        if (visible)
        {
            QueueColumn.Width = new GridLength(340);
            PlayerSidebarGrid.ColumnSpacing = 16;
            VideoListBorder.Visibility = Visibility.Visible;
            if (ShowQueueButton != null) ShowQueueButton.Visibility = Visibility.Collapsed;
            if (LumexPlayerHudBar != null) LumexPlayerHudBar.Margin = new Thickness(16, 16, 16, 0);
        }
        else
        {
            QueueColumn.Width = new GridLength(0);
            PlayerSidebarGrid.ColumnSpacing = 0;
            VideoListBorder.Visibility = Visibility.Collapsed;
            if (ShowQueueButton != null) ShowQueueButton.Visibility = Visibility.Visible;
            if (LumexPlayerHudBar != null) LumexPlayerHudBar.Margin = new Thickness(16, 16, 112, 0);
        }
        RefreshQueueToggleGlassyChrome();
    }

    private void OnToggleQueueClick(object sender, RoutedEventArgs e)
    {
        ToggleQueue();
    }

    private void UpdateLayoutForWidth(double width)
    {
        if (_isFullscreen) return;

        if (width <= 0)
        {
            width = this.ActualWidth;
            if (width <= 0 && PageContent != null) width = PageContent.ActualWidth;
            if (width <= 0 && App.MainWindowInstance?.ContentFrame != null) width = App.MainWindowInstance.ContentFrame.ActualWidth;
            if (width <= 0 && App.MainWindowInstance != null) width = App.MainWindowInstance.Bounds.Width;
            if (width <= 0) return;
        }

        bool shouldBeNarrowHeader = width < 1520;
        if (_isNarrowHeader != shouldBeNarrowHeader)
        {
            _isNarrowHeader = shouldBeNarrowHeader;
            VisualStateManager.GoToState(this, shouldBeNarrowHeader ? "NarrowHeader" : "WideHeader", true);
            ApplyHeaderLayout(shouldBeNarrowHeader);
        }

        if (PageContent != null)
        {
            string marginKey = width < 960 ? "PageContentMarginNarrow" : "PageContentMargin";
            if (Application.Current?.Resources?.TryGetValue(marginKey, out object? marginObj) == true &&
                marginObj is Thickness targetMargin &&
                PageContent.Margin != targetMargin)
            {
                PageContent.Margin = targetMargin;
            }
        }

        // When window is narrow or snapped (< 1000px):
        // Auto-collapse selector queue so video takes center stage
        if (!_isQueueManuallyToggled)
        {
            bool shouldCollapseQueue = width < 1000;
            SetQueueVisibility(!shouldCollapseQueue);
        }
    }

    private void ApplyHeaderLayout(bool isNarrow)
    {
        if (HeaderCol0 == null || HeaderCol1 == null || TitlePanel == null || ControlsPanel == null)
        {
            return;
        }

        if (isNarrow)
        {
            HeaderCol0.Width = new GridLength(1, GridUnitType.Star);
            HeaderCol1.Width = new GridLength(0);
            Grid.SetColumnSpan(TitlePanel, 2);
            Grid.SetRow(ControlsPanel, 1);
            Grid.SetColumn(ControlsPanel, 0);
            Grid.SetColumnSpan(ControlsPanel, 2);
            ControlsPanel.Margin = new Thickness(0, 12, 0, 0);
            ControlsPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
            ControlsPanel.VerticalAlignment = VerticalAlignment.Top;
        }
        else
        {
            HeaderCol0.Width = GridLength.Auto;
            HeaderCol1.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumnSpan(TitlePanel, 1);
            Grid.SetRow(ControlsPanel, 0);
            Grid.SetColumn(ControlsPanel, 1);
            Grid.SetColumnSpan(ControlsPanel, 1);
            ControlsPanel.Margin = new Thickness(0);
            ControlsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            ControlsPanel.VerticalAlignment = VerticalAlignment.Center;
        }
    }

    private void AttachEventHandlers()
    {
        if (!_eventHandlersDetached) return;
        _eventHandlersDetached = false;

        this.SizeChanged -= OnPageSizeChanged;
        this.SizeChanged += OnPageSizeChanged;

        this.KeyDown -= OnPageKeyDown;
        this.KeyDown += OnPageKeyDown;

        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;

        AppServices.PlaybackViewModel.PropertyChanged -= _playbackPropertyChangedHandler;
        AppServices.PlaybackViewModel.PropertyChanged += _playbackPropertyChangedHandler;

        LumexTelemetry.PropertyChanged -= _lumexTelemetryChangedHandler;
        LumexTelemetry.PropertyChanged += _lumexTelemetryChangedHandler;

        AppServices.DisplayManager.AdvancedColorInfoChanged -= OnAdvancedColorInfoChanged;
        AppServices.DisplayManager.AdvancedColorInfoChanged += OnAdvancedColorInfoChanged;

        AppServices.Settings.SettingsChanged -= OnSettingsChanged;
        AppServices.Settings.SettingsChanged += OnSettingsChanged;
        UpdateCardOrientationLayout();

        if (App.MainWindowInstance?.CloseFullscreenMetadataButton != null)
        {
            App.MainWindowInstance.CloseFullscreenMetadataButton.Click -= _closeFullscreenHandler;
            App.MainWindowInstance.CloseFullscreenMetadataButton.Click += _closeFullscreenHandler;
        }

        if (LibraryScrollViewer != null)
        {
            LibraryScrollViewer.ViewChanging -= OnLibraryScrollViewerViewChanging;
            LibraryScrollViewer.ViewChanging += OnLibraryScrollViewerViewChanging;
            LibraryScrollViewer.ViewChanged -= OnLibraryScrollViewerViewChanged;
            LibraryScrollViewer.ViewChanged += OnLibraryScrollViewerViewChanged;
            LibraryScrollViewer.PointerWheelChanged -= OnLibraryScrollViewerPointerWheelChanged;
            LibraryScrollViewer.PointerWheelChanged += OnLibraryScrollViewerPointerWheelChanged;
        }

        if (VideoPlayerContainer != null)
        {
            VideoPlayerContainer.PointerPressed -= OnVideoPointerPressed;
            VideoPlayerContainer.PointerPressed += OnVideoPointerPressed;
            VideoPlayerContainer.DoubleTapped -= OnVideoDoubleTapped;
            VideoPlayerContainer.DoubleTapped += OnVideoDoubleTapped;
            VideoPlayerContainer.Tapped -= OnVideoTapped;
            VideoPlayerContainer.Tapped += OnVideoTapped;
            VideoPlayerContainer.PointerMoved -= OnVideoContainerPointerMovedForHud;
            VideoPlayerContainer.PointerMoved += OnVideoContainerPointerMovedForHud;
            VideoPlayerContainer.PointerWheelChanged -= OnVideoPointerWheelChanged;
            VideoPlayerContainer.PointerWheelChanged += OnVideoPointerWheelChanged;
        }

        if (VideoPlayerHost != null)
        {
            VideoPlayerHost.Loaded -= OnVideoPlayerHostLoaded;
            VideoPlayerHost.Loaded += OnVideoPlayerHostLoaded;
            VideoPlayerHost.SizeChanged -= OnVideoPlayerHostSizeChanged;
            VideoPlayerHost.SizeChanged += OnVideoPlayerHostSizeChanged;
            VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;
            VideoPlayerHost.LayoutUpdated += OnVideoPlayerHostLayoutUpdated;
        }
    }

    private void DetachEventHandlers()
    {
        if (_eventHandlersDetached) return;
        _eventHandlersDetached = true;
        CancelPendingVideoTap();
        _lumexHudHideTimer?.Stop();
        if (VideoPlayerContainer != null)
        {
            VideoPlayerContainer.PointerPressed -= OnVideoPointerPressed;
            VideoPlayerContainer.DoubleTapped -= OnVideoDoubleTapped;
            VideoPlayerContainer.Tapped -= OnVideoTapped;
            VideoPlayerContainer.PointerMoved -= OnVideoContainerPointerMovedForHud;
            VideoPlayerContainer.PointerWheelChanged -= OnVideoPointerWheelChanged;
        }

        if (VideoPlayerHost != null)
        {
            VideoPlayerHost.Loaded -= OnVideoPlayerHostLoaded;
            VideoPlayerHost.SizeChanged -= OnVideoPlayerHostSizeChanged;
            VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;
        }
        _lastHostPosition = (-1, -1);
        _lastHostSize = (-1, -1);

        if (LibraryScrollViewer != null)
        {
            LibraryScrollViewer.ViewChanging -= OnLibraryScrollViewerViewChanging;
            LibraryScrollViewer.ViewChanged -= OnLibraryScrollViewerViewChanged;
            LibraryScrollViewer.PointerWheelChanged -= OnLibraryScrollViewerPointerWheelChanged;
        }

        this.KeyDown -= OnPageKeyDown;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        AppServices.PlaybackViewModel.PropertyChanged -= _playbackPropertyChangedHandler;
        LumexTelemetry.PropertyChanged -= _lumexTelemetryChangedHandler;
        AppServices.DisplayManager.AdvancedColorInfoChanged -= OnAdvancedColorInfoChanged;
        AppServices.Settings.SettingsChanged -= OnSettingsChanged;

        if (App.MainWindowInstance?.CloseFullscreenMetadataButton != null)
        {
            App.MainWindowInstance.CloseFullscreenMetadataButton.Click -= _closeFullscreenHandler;
        }

        if (_streamingClickHandler != null && StreamingDetailsButton != null)
        {
            StreamingDetailsButton.Click -= _streamingClickHandler;
            _streamingClickHandler = null;
        }

        if (App.MainWindowInstance?.FullscreenStreamingDetailsButton != null && _fullscreenStreamingClickHandler != null)
        {
            App.MainWindowInstance.FullscreenStreamingDetailsButton.Click -= _fullscreenStreamingClickHandler;
            _fullscreenStreamingClickHandler = null;
        }

        this.SizeChanged -= OnPageSizeChanged;

        if (InternetMetadataPoster != null) InternetMetadataPoster.Source = null;
        SetMetadataModalTracked(false);
        ThemeHelper.UpdateHostLiquidGlassLens(VideoMetadataGlassHost, false);
        ThemeHelper.UpdateHostLiquidGlassLens(QueueToggleGlassHost, false);
        App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            UpdateCardOrientationLayout();
            RefreshGlassyOverlays();
        });
    }

    public void RefreshGlassyOverlays()
    {
        VideoSelectionRibbon?.RefreshBackdropTheming();
        RefreshQueueToggleGlassyChrome();
        if (MetadataOverlay != null && VideoMetadataGlassHost != null)
        {
            if (MetadataOverlay.Visibility == Visibility.Visible)
            {
                ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, VideoMetadataGlassHost, isFullscreenVideo: false);
            }
            else
            {
                ThemeHelper.UpdateHostLiquidGlassLens(VideoMetadataGlassHost, false);
            }
        }
    }

    private void RefreshQueueToggleGlassyChrome()
    {
        if (ShowQueueButton == null || QueueToggleGlassHost == null) return;

        bool isVisible = !_isFullscreen && this.IsLoaded && ShowQueueButton.Visibility == Visibility.Visible;
        bool overVideo = App.MainWindowInstance?.IsVideoPlaybackActive == true;
        ThemeHelper.ApplyWindowedFloatingSurfaceGlassyChrome(
            ShowQueueButton,
            QueueToggleGlassHost,
            isVisible: isVisible,
            cornerRadius: 8.0,
            overVideo: overVideo,
            fallbackBackground: ThemeResourceHelper.GetThemeBrush("ControlFillColorDefaultBrush"),
            fallbackBorder: ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"));
    }

    private void SetMetadataModalTracked(bool tracked)
    {
        if (_isMetadataModalTracked == tracked) return;
        _isMetadataModalTracked = tracked;
        if (tracked)
        {
            Services.Display.LiquidGlassUiBackdropService.Instance.IncrementInPageModalOpen();
        }
        else
        {
            Services.Display.LiquidGlassUiBackdropService.Instance.DecrementInPageModalOpen();
        }
    }

    private void OnVideoItemElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Button btn && btn.Content is Controls.MediaCard card)
        {
            card.ApplyOrientation(AppServices.Settings.Current.CardOrientation);
        }
    }

    private void UpdateCardOrientationLayout()
    {
        var orientation = AppServices.Settings.Current.CardOrientation;
        bool isHorizontal = orientation == CardOrientation.Horizontal;
        double minWidth = isHorizontal ? 280.0 : 150.0;
        double minHeight = isHorizontal ? 225.0 : 290.0;

        if (VideoGridLayout != null)
        {
            VideoGridLayout.MinItemWidth = minWidth;
            VideoGridLayout.MinItemHeight = minHeight;
            VideoGridLayout.MinColumnSpacing = isHorizontal ? 16 : 12;
        }

        RefreshVisibleVideoCardOrientations(VideoItemsRepeater, orientation);
    }

    private static void RefreshVisibleVideoCardOrientations(ItemsRepeater? repeater, CardOrientation orientation)
    {
        if (repeater == null || repeater.ItemsSourceView == null) return;
        for (int i = 0; i < repeater.ItemsSourceView.Count; i++)
        {
            var element = repeater.TryGetElement(i);
            if (element is Button btn && btn.Content is Controls.MediaCard card)
            {
                card.ApplyOrientation(orientation);
            }
        }
    }

    private void OnLibraryScrollViewerViewChanging(object? sender, Microsoft.UI.Xaml.Controls.ScrollViewerViewChangingEventArgs e)
    {
        Controls.MediaCard.NotifyScrollActivity();
    }

    private void OnLibraryScrollViewerViewChanged(object? sender, Microsoft.UI.Xaml.Controls.ScrollViewerViewChangedEventArgs e)
    {
        Controls.MediaCard.NotifyScrollActivity();
    }

    private void OnLibraryScrollViewerPointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        Controls.MediaCard.NotifyScrollActivity();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        try
        {
            try { AppServices.HdrPipeline.SetVideoPageActive(true); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            AttachEventHandlers();
            if (ViewModel.FilteredVideos.Any(v => v.IsSelected))
            {
                foreach (var v in ViewModel.FilteredVideos)
                {
                    v.IsSelected = false;
                }
                VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
                UpdateQueueSelectAllState();
            }
            EnsurePlayerDocked();
            UpdateLayoutForWidth(this.ActualWidth);
            SyncMediaPlayer(true);
            UpdateLumexPlayerPresentation();
            UpdateUiLuminance();
            UpdateEmptyState();
            PageContent.Opacity = 1.0;
            ComboBoxHelper.ApplyBackdropToVisualTree(this);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load VideoPage: {ex.Message}");
            PageContent.Opacity = 1.0;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        try { AppServices.HdrPipeline.SetVideoPageActive(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        this.SizeChanged -= OnPageSizeChanged;
        DetachEventHandlers();
    }

    private void UpdateEmptyState()
    {
        if (VideoEmptyState == null) return;
        bool isOverlay = ViewModel.OverlayVisibility == Visibility.Visible;
        bool hasNoVideos = ViewModel.FilteredVideos.Count == 0;
        VideoEmptyState.Visibility = (isOverlay && hasNoVideos) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        if (e.PropertyName is nameof(VideoViewModel.CurrentVideo)
            or nameof(VideoViewModel.HasSource))
        {
            bool clearSelection = ViewModel.CurrentVideo != null;
            bool force = e.PropertyName == nameof(VideoViewModel.CurrentVideo);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (clearSelection)
                {
                    VideoSelectionRibbon?.ClearSelection();
                    UpdateQueueSelectAllState();
                }
                SyncMediaPlayer(force);
            });
        }
        else if (e.PropertyName is nameof(VideoViewModel.FilteredVideos)
                 or nameof(VideoViewModel.OverlayVisibility))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateEmptyState();
                UpdateQueueSelectAllState();
            });
        }
        else if (e.PropertyName is nameof(VideoViewModel.PlayerVisibility))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateEmptyState();
                SyncMediaPlayer(true);
            });
        }
    }

    private void OnPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        if (e.PropertyName == nameof(PlaybackViewModel.IsVideoPlayerActive))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (AppServices.PlaybackViewModel.IsVideoPlayerActive)
                {
                    App.MainWindowInstance?.VideoHoverPreviewControl?.ClosePreview();
                    VideoSelectionRibbon?.ClearSelection();
                    UpdateQueueSelectAllState();
                }
                SyncMediaPlayer(true);
            });
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.SelectedAspectRatio)
                 || e.PropertyName == nameof(PlaybackViewModel.VideoStretch))
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty));
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
        {
            DispatcherQueue.SafeEnqueueAsync(async () =>
            {
                try
                {
                    SyncMediaPlayer(true);
                    if (AppServices.PlaybackViewModel.CurrentTrack == null)
                    {
                        HideMetadataOverlay();
                        return;
                    }
                    if (ViewModel.CurrentVideo != null)
                    {
                        bool isFsVisible = App.MainWindowInstance?.FullscreenMetadataOverlay?.Visibility == Visibility.Visible;
                        bool isNormalVisible = MetadataOverlay != null && MetadataOverlay.Visibility == Visibility.Visible;
                        if (isFsVisible || isNormalVisible)
                        {
                            await FetchInternetMetadataAsync(ViewModel.CurrentVideo);
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[VideoPage] CurrentTrack sync error: {ex.Message}");
                }
            });
        }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigatedFrom = false;
        try
        {
            try { AppServices.HdrPipeline.SetVideoPageActive(true); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            AttachEventHandlers();
            if (e.Parameter is string searchParam && !string.IsNullOrWhiteSpace(searchParam))
            {
                ApplyAiSearchQuery(searchParam);
            }
            else
            {
                ViewModel.IsAiSearchActive = AppServices.Settings.Current.AiSemanticSearchEnabled;
            }
            EnsurePlayerDocked();
            UpdateUiLuminance();
            DispatcherQueue.TryEnqueue(() => SyncMediaPlayer(true));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoPage.OnNavigatedTo] Handled: {ex.Message}");
        }
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _isNavigatedFrom = true;
        VideoPlayerHostLayoutChanged = null;
        try
        {
            try { AppServices.HdrPipeline.SetVideoPageActive(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            VideoSelectionRibbon?.ClearSelection();
            App.MainWindowInstance?.VideoHoverPreviewControl?.ClosePreview();
            var mainWin = App.MainWindowInstance;
            if (VideoPlayerHost != null && mainWin?.GlobalVideoPlayer != null && VideoPlayerHost.Children.Contains(mainWin.GlobalVideoPlayer))
            {
                VideoPlayerHost.Children.Remove(mainWin.GlobalVideoPlayer);
            }
            if (mainWin?.GlobalVideoPlayer != null && mainWin.FloatingVideoContainer != null && mainWin.GlobalVideoPlayer.Parent != mainWin.FloatingVideoContainer)
            {
                mainWin.ResetFloatingVideoContainerToCollapsed();

                if (mainWin.GlobalVideoPlayer.Parent is Microsoft.UI.Xaml.Controls.Panel p)
                {
                    p.Children.Remove(mainWin.GlobalVideoPlayer);
                }
                else if (mainWin.GlobalVideoPlayer.Parent is Microsoft.UI.Xaml.Controls.Border b)
                {
                    b.Child = null;
                }
                else if (mainWin.GlobalVideoPlayer.Parent is Microsoft.UI.Xaml.Controls.ContentControl cc)
                {
                    cc.Content = null;
                }

                if (mainWin.GlobalVideoPlayer.Parent == null && !mainWin.FloatingVideoContainer.Children.Contains(mainWin.GlobalVideoPlayer))
                {
                    mainWin.FloatingVideoContainer.Children.Add(mainWin.GlobalVideoPlayer);
                }

                mainWin.SyncFrameServerVideoSurfaceFast();
            }
            DetachEventHandlers();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoPage.OnNavigatedFrom] Handled: {ex.Message}");
        }
    }

    public event EventHandler? VideoPlayerHostLayoutChanged;

    public void SyncMediaPlayer(bool forceRefresh = false)
    {
        if (_isNavigatedFrom) return;
        if (!this.IsLoaded || this.XamlRoot == null) return;
        if (_isFullscreen ||
            (App.MainWindowInstance?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (App.MainWindowInstance?.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (App.MainWindowInstance?.IsFullscreenTransitioning ?? false))
        {
            return;
        }
        EnsurePlayerDocked();
        VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
    }



    private async void OnClearAllVideosClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await AppServices.Dialogs.ShowConfirmationAsync(
                "Clear all videos?",
                "This will remove all videos from your library. Your media files on disk will not be affected.",
                "Clear All",
                "Cancel",
                this.XamlRoot))
            {
                await ViewModel.ClearAllVideosCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnClearAllVideosClick: {ex.Message}");
        }
    }

    private long _metadataRequestVersion;
    private System.Threading.CancellationTokenSource? _metadataCts;

    internal async System.Threading.Tasks.Task FetchInternetMetadataAsync(Models.MediaItem video)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Title)) return;

        long reqVer = System.Threading.Interlocked.Increment(ref _metadataRequestVersion);
        try { _metadataCts?.Cancel(); _metadataCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        var metadataCts = new System.Threading.CancellationTokenSource();
        _metadataCts = metadataCts;

        var mainWin = App.MainWindowInstance;

        InternetMetadataProgress.Visibility = Visibility.Visible;
        InternetMetadataProgress.IsActive = true;
        InternetMetadataPanel.Visibility = Visibility.Collapsed;
        InternetMetadataContent.Visibility = Visibility.Collapsed;
        InternetMetadataProvidersPanel.Visibility = Visibility.Collapsed;

        if (mainWin != null)
        {
            mainWin.FullscreenInternetMetadataProgress.Visibility = Visibility.Visible;
            mainWin.FullscreenInternetMetadataProgress.IsActive = true;
            mainWin.FullscreenInternetMetadataPanel.Visibility = Visibility.Collapsed;
            mainWin.FullscreenInternetMetadataContent.Visibility = Visibility.Collapsed;
            mainWin.FullscreenInternetMetadataProvidersPanel.Visibility = Visibility.Collapsed;
            mainWin.FullscreenMetadataDivider.Visibility = Visibility.Collapsed;
        }

        try
        {
            var (bestMatch, isTvShow, cleanTitle) = await Helpers.VideoMetadataHelper.ResolveInternetMetadataMatchAsync(
                video,
                _tmdbService,
                metadataCts.Token);

            if (string.IsNullOrWhiteSpace(cleanTitle) ||
                metadataCts.IsCancellationRequested ||
                reqVer != System.Threading.Volatile.Read(ref _metadataRequestVersion))
            {
                return;
            }

            if (bestMatch != null)
            {
                InternetMetadataTitle.Text = bestMatch.DisplayTitle;
                InternetMetadataOverview.Text = bestMatch.Overview;
                InternetMetadataPanel.Visibility = Visibility.Visible;
                InternetMetadataContent.Visibility = Visibility.Visible;
                InternetMetadataProgress.IsActive = false;
                InternetMetadataProgress.Visibility = Visibility.Collapsed;

                if (mainWin != null)
                {
                    mainWin.FullscreenInternetMetadataTitle.Text = bestMatch.DisplayTitle;
                    mainWin.FullscreenInternetMetadataOverview.Text = bestMatch.Overview;
                    mainWin.FullscreenInternetMetadataPanel.Visibility = Visibility.Visible;
                    mainWin.FullscreenInternetMetadataContent.Visibility = Visibility.Visible;
                    mainWin.FullscreenMetadataDivider.Visibility = Visibility.Visible;
                    mainWin.FullscreenInternetMetadataProgress.IsActive = false;
                    mainWin.FullscreenInternetMetadataProgress.Visibility = Visibility.Collapsed;
                }

                if (!string.IsNullOrEmpty(bestMatch.PosterPath))
                {
                    var posterSource = Helpers.ImageBindHelper.SafeImageFromUrl($"https://image.tmdb.org/t/p/w185{bestMatch.PosterPath}", 185);
                    InternetMetadataPoster.Source = posterSource;
                    InternetMetadataPoster.Visibility = posterSource != null ? Visibility.Visible : Visibility.Collapsed;
                    if (InternetMetadataPosterBorder != null) InternetMetadataPosterBorder.Visibility = posterSource != null ? Visibility.Visible : Visibility.Collapsed;
                    if (mainWin != null)
                    {
                        mainWin.FullscreenInternetMetadataPoster.Source = posterSource;
                        mainWin.FullscreenInternetMetadataPoster.Visibility = posterSource != null ? Visibility.Visible : Visibility.Collapsed;
                        if (mainWin.FullscreenInternetMetadataPosterBorder != null) mainWin.FullscreenInternetMetadataPosterBorder.Visibility = posterSource != null ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
                else
                {
                    InternetMetadataPoster.Visibility = Visibility.Collapsed;
                    if (InternetMetadataPosterBorder != null) InternetMetadataPosterBorder.Visibility = Visibility.Collapsed;
                    if (mainWin != null)
                    {
                        mainWin.FullscreenInternetMetadataPoster.Visibility = Visibility.Collapsed;
                        if (mainWin.FullscreenInternetMetadataPosterBorder != null) mainWin.FullscreenInternetMetadataPosterBorder.Visibility = Visibility.Collapsed;
                    }
                }
            }
            else
            {
                string displayTitle = !string.IsNullOrWhiteSpace(cleanTitle) ? cleanTitle : video.Title;
                InternetMetadataTitle.Text = displayTitle;
                InternetMetadataOverview.Text = "Search streaming providers and details.";
                InternetMetadataPanel.Visibility = Visibility.Visible;
                InternetMetadataContent.Visibility = Visibility.Visible;
                InternetMetadataProgress.IsActive = false;
                InternetMetadataProgress.Visibility = Visibility.Collapsed;

                if (mainWin != null)
                {
                    mainWin.FullscreenInternetMetadataTitle.Text = displayTitle;
                    mainWin.FullscreenInternetMetadataOverview.Text = "Search streaming providers and details.";
                    mainWin.FullscreenInternetMetadataPanel.Visibility = Visibility.Visible;
                    mainWin.FullscreenInternetMetadataContent.Visibility = Visibility.Visible;
                    mainWin.FullscreenMetadataDivider.Visibility = Visibility.Visible;
                    mainWin.FullscreenInternetMetadataProgress.IsActive = false;
                    mainWin.FullscreenInternetMetadataProgress.Visibility = Visibility.Collapsed;
                }
            }

            string? targetTmdbId = null;
            if (bestMatch != null)
            {
                targetTmdbId = isTvShow ? $"tmdb_tv-{bestMatch.Id}" : $"tmdb_movie-{bestMatch.Id}";
            }
            else if (!string.IsNullOrWhiteSpace(cleanTitle))
            {
                targetTmdbId = $"search:{(isTvShow ? "tv" : "movie")}:{cleanTitle}";
            }

            CurrentStreamingTargetId = targetTmdbId;
            StreamingDetailsButton.Tag = targetTmdbId;
            if (mainWin != null)
            {
                mainWin.EnsureFullscreenMetadataOverlayLoaded();
                mainWin.CurrentStreamingTargetId = targetTmdbId;
                if (mainWin.FullscreenStreamingDetailsButton != null)
                {
                    mainWin.FullscreenStreamingDetailsButton.Tag = targetTmdbId;
                    mainWin.FullscreenStreamingDetailsButton.Click -= mainWin.OnFullscreenStreamingDetailsButtonClick;
                    mainWin.FullscreenStreamingDetailsButton.Click += mainWin.OnFullscreenStreamingDetailsButtonClick;
                }
            }

            StreamingDetailsButton.Visibility = Visibility.Visible;
            InternetMetadataProvidersPanel.Visibility = Visibility.Visible;

            if (mainWin != null && mainWin.FullscreenStreamingDetailsButton != null)
            {
                mainWin.FullscreenStreamingDetailsButton.Visibility = Visibility.Visible;
                mainWin.FullscreenInternetMetadataProvidersPanel.Visibility = Visibility.Visible;
                mainWin.FullscreenMetadataDivider.Visibility = Visibility.Visible;
            }

        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error fetching metadata: {ex.Message}");
            try
            {
                var (cleanTitle, _, _) = Helpers.VideoMetadataHelper.CleanTitleAndExtractYear(video.Title, video.SourcePath);
                string target = !string.IsNullOrWhiteSpace(cleanTitle) ? cleanTitle : video.Title;
                CurrentStreamingTargetId = target;
                StreamingDetailsButton.Tag = target;
                if (mainWin != null)
                {
                    mainWin.EnsureFullscreenMetadataOverlayLoaded();
                    mainWin.CurrentStreamingTargetId = target;
                    if (mainWin.FullscreenStreamingDetailsButton != null)
                    {
                        mainWin.FullscreenStreamingDetailsButton.Tag = target;
                        mainWin.FullscreenStreamingDetailsButton.Click -= mainWin.OnFullscreenStreamingDetailsButtonClick;
                        mainWin.FullscreenStreamingDetailsButton.Click += mainWin.OnFullscreenStreamingDetailsButtonClick;
                    }
                }

                InternetMetadataTitle.Text = target;
                InternetMetadataOverview.Text = "Search streaming providers and details.";
                InternetMetadataPanel.Visibility = Visibility.Visible;
                InternetMetadataContent.Visibility = Visibility.Visible;
                StreamingDetailsButton.Visibility = Visibility.Visible;
                InternetMetadataProvidersPanel.Visibility = Visibility.Visible;

                if (mainWin != null && mainWin.FullscreenInternetMetadataTitle != null)
                {
                    mainWin.FullscreenInternetMetadataTitle.Text = target;
                    mainWin.FullscreenInternetMetadataOverview.Text = "Search streaming providers and details.";
                    mainWin.FullscreenInternetMetadataPanel.Visibility = Visibility.Visible;
                    mainWin.FullscreenInternetMetadataContent.Visibility = Visibility.Visible;
                    mainWin.FullscreenMetadataDivider.Visibility = Visibility.Visible;
                    if (mainWin.FullscreenStreamingDetailsButton != null)
                    {
                        mainWin.FullscreenStreamingDetailsButton.Visibility = Visibility.Visible;
                    }
                    mainWin.FullscreenInternetMetadataProvidersPanel.Visibility = Visibility.Visible;
                }
            }
            catch (Exception innerEx) { ExceptionTelemetry.LogSwallowed(innerEx); }
        }
        finally
        {
            if (reqVer == System.Threading.Volatile.Read(ref _metadataRequestVersion))
            {
                InternetMetadataProgress.IsActive = false;
                InternetMetadataProgress.Visibility = Visibility.Collapsed;
                if (mainWin?.FullscreenInternetMetadataProgress != null)
                {
                    mainWin.FullscreenInternetMetadataProgress.IsActive = false;
                    mainWin.FullscreenInternetMetadataProgress.Visibility = Visibility.Collapsed;
                }
            }
        }
    }

    public bool IsMetadataOverlayVisible => (MetadataOverlay != null && MetadataOverlay.Visibility == Visibility.Visible) ||
                                           (App.MainWindowInstance?.FullscreenMetadataOverlay != null && App.MainWindowInstance.FullscreenMetadataOverlay.Visibility == Visibility.Visible);

    public void ToggleMetadataOverlay()
    {
        if (MetadataOverlay.Visibility == Visibility.Collapsed)
        {
            if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
            {
                SetMetadataModalTracked(true);
            }
            MetadataOverlay.Visibility = Visibility.Visible;
            ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, VideoMetadataGlassHost, isFullscreenVideo: false);
            var current = ViewModel.CurrentVideo ?? AppServices.PlaybackViewModel.CurrentTrack;
            if (current != null)
            {
                _ = FetchInternetMetadataAsync(current);
            }
        }
        else
        {
            MetadataOverlay.Visibility = Visibility.Collapsed;
            ThemeHelper.UpdateHostLiquidGlassLens(VideoMetadataGlassHost, false);
            SetMetadataModalTracked(false);
        }
    }

    public void HideMetadataOverlay()
    {
        LumiereDiagnosticsLogger.Log("[VideoPage.HideMetadataOverlay] Called.");
        MetadataOverlay.Visibility = Visibility.Collapsed;
        ThemeHelper.UpdateHostLiquidGlassLens(VideoMetadataGlassHost, false);
        SetMetadataModalTracked(false);
        if (App.MainWindowInstance?.FullscreenMetadataOverlay != null)
        {
            App.MainWindowInstance.FullscreenMetadataOverlay.Visibility = Visibility.Collapsed;
        }
    }

    public string? CurrentStreamingTargetId { get; set; }

    private bool IsSourceInsideMetadataOverlay(DependencyObject? source, Point? tapPointInPage = null)
    {
        if (tapPointInPage.HasValue && MetadataOverlay != null && MetadataOverlay.IsLoaded && this.IsLoaded && MetadataOverlay.XamlRoot == this.XamlRoot && MetadataOverlay.Visibility == Visibility.Visible)
        {
            try
            {
                GeneralTransform transform = MetadataOverlay.TransformToVisual(this);
                Point origin = transform.TransformPoint(new Point(0, 0));
                Rect bounds = new Rect(origin.X, origin.Y, MetadataOverlay.ActualWidth, MetadataOverlay.ActualHeight);
                if (bounds.Contains(tapPointInPage.Value))
                {
                    return true;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        DependencyObject? curr = source;
        while (curr != null && curr != this)
        {
            if (curr == MetadataOverlay || curr is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase || curr is ScrollViewer)
            {
                return true;
            }
            try
            {
                curr = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(curr);
            }
            catch
            {
                break;
            }
        }
        return false;
    }

    private void OnMetadataOverlayPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
    }

    private void OnMetadataOverlayTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
    }

    private void OnMetadataOverlayDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
    }

    private void OnStreamingDetailsButtonClick(object sender, RoutedEventArgs e)
    {
        LumiereDiagnosticsLogger.Log($"[VideoPage.OnStreamingDetailsButtonClick] Clicked! Tag='{(sender as FrameworkElement)?.Tag}', CurrentStreamingTargetId='{CurrentStreamingTargetId}'");
        string? target = CurrentStreamingTargetId ?? (sender as FrameworkElement)?.Tag as string ?? App.MainWindowInstance?.CurrentStreamingTargetId;
        if (App.MainWindowInstance != null)
        {
            _ = App.MainWindowInstance.NavigateToStreamingDetailsAsync(target);
        }
    }

    public async System.Threading.Tasks.Task<Microsoft.UI.Xaml.Media.ImageSource?> CaptureCurrentFrameAsync()
    {
        // This hooks into the background trigger for screenshot capturing
        return await System.Threading.Tasks.Task.FromResult<Microsoft.UI.Xaml.Media.ImageSource?>(null);
    }

    private void OnVideoDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (ViewModel.HasSource)
        {
            e.Handled = true;
            CancelPendingVideoTap();
            _lastVideoTapTicks = 0;
            App.MainWindowInstance?.ToggleFullscreen();
        }
    }

    private void OnVideoPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_videoTapCts != null)
        {
            long elapsed = Environment.TickCount64 - _lastVideoTapTicks;
            if (elapsed > 0 && elapsed < GetDoubleTapDelayMs())
            {
                CancelPendingVideoTap();
            }
        }
    }

    private async void OnVideoTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        try
        {
            try
            {
                Point tapPt = new Point(0, 0);
                try
                {
                    tapPt = e.GetPosition(this);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                if (IsSourceInsideMetadataOverlay(e.OriginalSource as DependencyObject, tapPt))
                {
                    LumiereDiagnosticsLogger.Log("[VideoPage.OnVideoTapped] Click inside metadata overlay ignored.");
                    return;
                }
                if (ViewModel.HasSource && AppServices.PlaybackViewModel.Session.MediaPlayer != null)
                {
                    if (IsMetadataOverlayVisible || App.MainWindowInstance?.HideMetadataOverlayGlobal() == true)
                    {
                        HideMetadataOverlay();
                        e.Handled = true;
                        CancelPendingVideoTap();
                        _videoTapClickCount = 0;
                        return;
                    }
                    e.Handled = true;

                    long now = Environment.TickCount64;
                    int delayMs = GetDoubleTapDelayMs();
                    long elapsed = now - _lastVideoTapTicks;
                    _lastVideoTapTicks = now;

                    _videoTapClickCount++;

                    if (_videoTapClickCount > 1 || (elapsed > 0 && elapsed < delayMs && _videoTapCts != null))
                    {
                        CancelPendingVideoTap();
                        return;
                    }

                    CancelPendingVideoTap();
                    _videoTapClickCount = 1;
                    int tapVersion = ++_videoTapVersion;
                    var cts = new System.Threading.CancellationTokenSource();
                    _videoTapCts = cts;

                    try
                    {
                        await System.Threading.Tasks.Task.Delay(delayMs);
                        if (cts.IsCancellationRequested || tapVersion != _videoTapVersion) return;
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    finally
                    {
                        if (ReferenceEquals(_videoTapCts, cts))
                        {
                            _videoTapCts = null;
                        }
                        try { cts.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }

                    if (tapVersion != _videoTapVersion || cts.IsCancellationRequested) return;

                    _videoTapClickCount = 0;
                    if (AppServices.PlaybackViewModel.IsPlaying)
                    {
                        AppServices.PlaybackViewModel.Pause();
                    }
                    else
                    {
                        AppServices.PlaybackViewModel.TogglePlayPauseCommand.Execute(null);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnVideoTapped: {ex.Message}");
        }
    }

    private void OnVideoPointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (ViewModel.HasSource)
        {
            var pointerPoint = e.GetCurrentPoint((UIElement)sender);
            int delta = pointerPoint.Properties.MouseWheelDelta;
            double currentVol = AppServices.PlaybackViewModel.Volume;
            double newVol = currentVol + (delta > 0 ? 5 : -5);
            AppServices.PlaybackViewModel.Volume = Math.Clamp(newVol, 0, 100);
            e.Handled = true;
        }
    }

    private void OnAdvancedColorInfoChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => UpdateUiLuminance());
    }

    private void UpdateUiLuminance()
    {
        if (App.MainWindowInstance?.FullscreenMetadataOverlay != null)
        {
            App.MainWindowInstance.FullscreenMetadataOverlay.Opacity = 1.0;
        }
        if (MetadataOverlay != null)
        {
            MetadataOverlay.Opacity = 1.0;
        }
    }

    private (double X, double Y) _lastHostPosition = (-1, -1);
    private (double Width, double Height) _lastHostSize = (-1, -1);
    private int _layoutSettledPasses;

    private void OnVideoPlayerHostLayoutUpdated(object? sender, object e)
    {
        if (_isNavigatedFrom) return;
        if (VideoPlayerHost == null || !VideoPlayerHost.IsLoaded) return;
        if (_isFullscreen) return;

        double w = VideoPlayerHost.ActualWidth;
        double h = VideoPlayerHost.ActualHeight;
        if (w <= 0 || h <= 0) return;

        bool sizeChanged = Math.Abs(w - _lastHostSize.Width) > 0.5 || Math.Abs(h - _lastHostSize.Height) > 0.5;
        bool positionChanged = false;

        var visualRoot = this.XamlRoot?.Content as UIElement ?? App.MainWindowInstance?.Content as UIElement;
        if (visualRoot != null && VideoPlayerHost.IsLoaded && visualRoot.XamlRoot != null && VideoPlayerHost.XamlRoot == visualRoot.XamlRoot)
        {
            try
            {
                var transform = VideoPlayerHost.TransformToVisual(visualRoot);
                var pt = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
                if (Math.Abs(pt.X - _lastHostPosition.X) > 0.5 || Math.Abs(pt.Y - _lastHostPosition.Y) > 0.5)
                {
                    _lastHostPosition = (pt.X, pt.Y);
                    positionChanged = true;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        if (sizeChanged || positionChanged)
        {
            _layoutSettledPasses = 0;
            _lastHostSize = (w, h);
            VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (++_layoutSettledPasses >= 3)
        {
            // Detach global LayoutUpdated once host geometry stabilizes; SizeChanged/Loaded re-arms if resized
            VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;
        }
    }

    private void OnVideoPlayerHostLoaded(object sender, RoutedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(VideoPlayerContainer, "VideoPlayerContainer");
        VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(VideoPlayerHost, "VideoPlayerHost");
        if (_isFullscreen ||
            (App.MainWindowInstance?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (App.MainWindowInstance?.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (App.MainWindowInstance?.IsFullscreenTransitioning ?? false))
        {
            return;
        }
        EnsurePlayerDocked();
        if (VideoPlayerHost != null)
        {
            _layoutSettledPasses = 0;
            VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;
            VideoPlayerHost.LayoutUpdated += OnVideoPlayerHostLayoutUpdated;
        }
        VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnVideoPlayerHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        // Prevent the properties flyout from bleeding off the bottom of the window
        if (MetadataOverlay != null)
        {
            MetadataOverlay.MaxHeight = Math.Max(100, e.NewSize.Height - 88); // 64 Top Margin + 24 Bottom Margin
        }
        if (_isFullscreen) return;
        if (VideoPlayerHost != null)
        {
            _layoutSettledPasses = 0;
            VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;
            VideoPlayerHost.LayoutUpdated += OnVideoPlayerHostLayoutUpdated;
        }
        VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool _isUpdatingQueueSelectAll;

    private void OnCheckBoxTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnCheckBoxDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnVideoTrackCheckBoxClicked(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb)
        {
            var item = cb.DataContext as MediaItem ?? (cb.Parent as FrameworkElement)?.DataContext as MediaItem;
            if (item != null)
            {
                item.IsSelected = cb.IsChecked == true;
            }
        }
        VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
        UpdateQueueSelectAllState();
    }

    private void OnVideoItemTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is Grid grid && grid.DataContext is MediaItem video)
        {
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool isShift = (shiftState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool hasSelection = VideoSelectionRibbon != null && VideoSelectionRibbon.SelectedItems.Count > 0;

            if (isCtrl || isShift || hasSelection)
            {
                video.IsSelected = !video.IsSelected;
                VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
                UpdateQueueSelectAllState();
                e.Handled = true;
                return;
            }

            ViewModel.PlayVideoCommand.Execute(video);
            e.Handled = true;
        }
    }

    private void OnCardSelectionChanged(object? sender, EventArgs e)
    {
        VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
        UpdateQueueSelectAllState();
    }

    private void OnQueueSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingQueueSelectAll) return;
        bool targetState = QueueSelectAllCheckBox?.IsChecked == true;
        foreach (var v in ViewModel.FilteredVideos)
        {
            v.IsSelected = targetState;
        }
        if (targetState)
        {
            VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
        }
        else
        {
            VideoSelectionRibbon?.ClearSelection();
        }
    }

    private void OnQueueSelectAllChecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingQueueSelectAll) return;
        foreach (var v in ViewModel.FilteredVideos)
        {
            v.IsSelected = true;
        }
        VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
    }

    private void OnQueueSelectAllUnchecked(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingQueueSelectAll) return;
        foreach (var v in ViewModel.FilteredVideos)
        {
            v.IsSelected = false;
        }
        VideoSelectionRibbon?.ClearSelection();
    }

    private void UpdateQueueSelectAllState()
    {
        if (QueueSelectAllCheckBox == null) return;
        _isUpdatingQueueSelectAll = true;
        try
        {
            if (ViewModel.FilteredVideos.Count == 0)
            {
                QueueSelectAllCheckBox.IsChecked = false;
                return;
            }
            int selectedCount = ViewModel.FilteredVideos.Count(v => v.IsSelected);
            if (selectedCount == 0)
            {
                QueueSelectAllCheckBox.IsChecked = false;
            }
            else if (selectedCount == ViewModel.FilteredVideos.Count)
            {
                QueueSelectAllCheckBox.IsChecked = true;
            }
            else
            {
                QueueSelectAllCheckBox.IsChecked = null;
            }
        }
        finally
        {
            _isUpdatingQueueSelectAll = false;
        }
    }

    private void OnVideoPlayRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.FilteredVideos.Where(v => v.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.SetQueue(selected, 0);
            VideoSelectionRibbon?.ClearSelection();
            UpdateQueueSelectAllState();
        }
    }

    private void OnVideoPlayNextRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.FilteredVideos.Where(v => v.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.PlayNextRange(selected);
            VideoSelectionRibbon?.ClearSelection();
            UpdateQueueSelectAllState();
        }
    }

    private void OnVideoAddToQueueRequested(object? sender, EventArgs e)
    {
        var selected = ViewModel.FilteredVideos.Where(v => v.IsSelected).ToList();
        if (selected.Count > 0)
        {
            AppServices.PlaybackViewModel.EnqueueRange(selected);
            VideoSelectionRibbon?.ClearSelection();
            UpdateQueueSelectAllState();
        }
    }

    private void OnVideoSelectAllRequested(object? sender, EventArgs e)
    {
        foreach (var v in ViewModel.FilteredVideos)
        {
            v.IsSelected = true;
        }
        VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
        UpdateQueueSelectAllState();
    }

    private void OnVideoClearRequested(object? sender, EventArgs e)
    {
        foreach (var v in ViewModel.FilteredVideos)
        {
            v.IsSelected = false;
        }
        VideoSelectionRibbon?.ClearSelection();
        UpdateQueueSelectAllState();
    }

    private async void OnVideoRemoveRequested(object? sender, EventArgs e)
    {
        try
        {
            var selected = ViewModel.FilteredVideos.Where(v => v.IsSelected).ToList();
            if (selected.Count > 0)
            {
                string label = selected.Count == 1 ? $"\"{selected[0].Title}\"" : $"{selected.Count} selected videos";
                bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Remove videos from library?",
                    $"Remove {label} from your library? Files on disk will not be deleted.");
                if (!confirmed) return;

                await MediaLibraryService.RemoveTracksAsync(selected);
                VideoSelectionRibbon?.ClearSelection();
                UpdateQueueSelectAllState();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnVideoRemoveRequested] error: {ex.Message}");
        }
    }

    private async void OnPageKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        try
        {
            if (Helpers.MediaFlyoutHelper.IsTextInputFocused(this.XamlRoot, e.OriginalSource))
            {
                return;
            }
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            if (isCtrl && e.Key == Windows.System.VirtualKey.A)
            {
                e.Handled = true;
                foreach (var v in ViewModel.FilteredVideos)
                {
                    v.IsSelected = true;
                }
                VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
                UpdateQueueSelectAllState();
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                bool anySelected = ViewModel.FilteredVideos.Any(v => v.IsSelected) || (VideoSelectionRibbon?.SelectedItems.Count ?? 0) > 0;
                if (anySelected)
                {
                    e.Handled = true;
                    foreach (var v in ViewModel.FilteredVideos)
                    {
                        v.IsSelected = false;
                    }
                    VideoSelectionRibbon?.ClearSelection();
                    UpdateQueueSelectAllState();
                }
                return;
            }
            if (e.Key == Windows.System.VirtualKey.Delete)
            {
                var selected = ViewModel.FilteredVideos.Where(v => v.IsSelected).ToList();
                if (selected.Count > 0)
                {
                    e.Handled = true;
                    string label = selected.Count == 1 ? $"\"{selected[0].Title}\"" : $"{selected.Count} selected videos";
                    bool confirmed = await Helpers.MediaFlyoutHelper.ConfirmDestructiveAsync(
                        this.XamlRoot,
                        "Remove videos from library?",
                        $"Remove {label} from your library? Files on disk will not be deleted.");
                    if (!confirmed) return;

                    await MediaLibraryService.RemoveTracksAsync(selected);
                    VideoSelectionRibbon?.ClearSelection();
                    UpdateQueueSelectAllState();
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OnPageKeyDown] error: {ex.Message}");
        }
    }

    private void OnVideoRowRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is MediaItem video)
        {
            var flyout = Helpers.MediaFlyoutHelper.CreateMediaFlyout(video, element, () =>
            {
                VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
                UpdateQueueSelectAllState();
            });
            flyout.ShowAt(element, e.GetPosition(element));
            e.Handled = true;
        }
    }

    public void NotifySelectionChanged()
    {
        VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
        UpdateQueueSelectAllState();
    }

    private void OnVideoCardButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is MediaItem video)
        {
            var ctrlState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control);
            var shiftState = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift);
            bool isCtrl = (ctrlState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool isShift = (shiftState & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
            bool hasSelection = VideoSelectionRibbon != null && VideoSelectionRibbon.SelectedItems.Count > 0;

            if (isCtrl || isShift || hasSelection)
            {
                video.IsSelected = !video.IsSelected;
                VideoSelectionRibbon?.UpdateSelection(ViewModel.FilteredVideos);
                UpdateQueueSelectAllState();
                return;
            }

            ViewModel.PlayVideoCommand.Execute(video);
        }
    }

    private void OnLumexTelemetryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isNavigatedFrom) return;
        if (e.PropertyName == nameof(LumexTelemetryOverlayViewModel.IsStreamingRemote))
        {
            DispatcherQueue?.TryEnqueue(UpdateLumexPlayerPresentation);
        }
        else if (e.PropertyName == nameof(LumexTelemetryOverlayViewModel.IsWarningBannerVisible))
        {
            DispatcherQueue?.TryEnqueue(SyncLumexWarningToastVisibility);
        }
    }

    private void SyncLumexWarningToastVisibility()
    {
        if (LumexWarningToast == null) return;
        bool visible = LumexTelemetry.IsStreamingRemote && LumexTelemetry.IsWarningBannerVisible;
        LumexWarningToast.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDismissLumexWarningClick(object sender, RoutedEventArgs e)
    {
        LumexTelemetry.DismissWarning();
        if (LumexWarningToast != null)
        {
            LumexWarningToast.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSwitchToAutoLumexWarningClick(object sender, RoutedEventArgs e)
    {
        if (LumexTelemetry.SwitchToVariableFallbackCommand.CanExecute(null))
        {
            LumexTelemetry.SwitchToVariableFallbackCommand.Execute(null);
        }
    }

    private void UpdateLumexPlayerPresentation()
    {
        bool isLumex = LumexTelemetry.IsStreamingRemote;
        bool showHud = isLumex && !_isFullscreen;
        SyncLumexWarningToastVisibility();

        if (LumexPlayerHudBar != null)
        {
            LumexPlayerHudBar.Visibility = showHud ? Visibility.Visible : Visibility.Collapsed;
            if (showHud)
            {
                ShowLumexHudBar();
            }
            else
            {
                _lumexHudHideTimer?.Stop();
            }
        }

        if (LocalUpNextListView != null)
        {
            LocalUpNextListView.Visibility = isLumex ? Visibility.Collapsed : Visibility.Visible;
        }
        if (LumexPoolQueueListView != null)
        {
            LumexPoolQueueListView.Visibility = isLumex ? Visibility.Visible : Visibility.Collapsed;
        }
        if (LumexPoolBadge != null)
        {
            LumexPoolBadge.Visibility = isLumex ? Visibility.Visible : Visibility.Collapsed;
        }
        if (QueueSelectAllCheckBox != null)
        {
            QueueSelectAllCheckBox.Visibility = isLumex ? Visibility.Collapsed : Visibility.Visible;
        }
        if (QueueRefreshButton != null)
        {
            QueueRefreshButton.Visibility = isLumex ? Visibility.Collapsed : Visibility.Visible;
        }

        if (isLumex && LumexTelemetry.PooledQueueItems.Count == 0)
        {
            LumexTelemetry.RefreshPooledQueue();
        }
    }

    private void ShowLumexHudBar()
    {
        if (LumexPlayerHudBar == null || !LumexTelemetry.IsStreamingRemote || _isFullscreen) return;

        LumexPlayerHudBar.Opacity = 1.0;
        if (_lumexHudHideTimer == null)
        {
            _lumexHudHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _lumexHudHideTimer.Tick += (_, _) =>
            {
                _lumexHudHideTimer.Stop();
                if (!_isLumexHudPointerOver && LumexPlayerHudBar != null)
                {
                    LumexPlayerHudBar.Opacity = 0.0;
                }
            };
        }

        _lumexHudHideTimer.Stop();
        if (!_isLumexHudPointerOver)
        {
            _lumexHudHideTimer.Start();
        }
    }

    private void OnVideoContainerPointerMovedForHud(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        ShowLumexHudBar();
    }

    private void OnLumexHudPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _isLumexHudPointerOver = true;
        ShowLumexHudBar();
    }

    private void OnLumexHudPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _isLumexHudPointerOver = false;
        if (LumexTelemetry.IsStreamingRemote && !_isFullscreen)
        {
            _lumexHudHideTimer?.Stop();
            _lumexHudHideTimer?.Start();
        }
    }

    private void OnLumexHudTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnBackToLumexClick(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.NavigateTo(typeof(LumexPage));
    }

    private async void OnLumexQueueItemTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        try
        {
            e.Handled = true;
            if (sender is FrameworkElement fe)
            {
                await PlayLumexQueueItemAsync(fe.DataContext);
            }
        }
        catch (Exception ex)
        {
            LumexTelemetry.StatusNotice = ex.Message;
            LumexTelemetry.HasStatusNotice = true;
        }
    }

    private async void OnLumexQueuePlayButtonClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement fe)
            {
                await PlayLumexQueueItemAsync(fe.DataContext);
            }
        }
        catch (Exception ex)
        {
            LumexTelemetry.StatusNotice = ex.Message;
            LumexTelemetry.HasStatusNotice = true;
        }
    }

    private void OnVideoSearchBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not AutoSuggestBox box || !string.IsNullOrWhiteSpace(box.Text))
        {
            if (sender is AutoSuggestBox nonEmptyBox) nonEmptyBox.ItemsSource = null;
            return;
        }
        var recent = Services.Search.SearchHistoryService.GetRecentQueries();
        box.ItemsSource = recent.Count > 0 ? recent : null;
        if (recent.Count > 0) box.IsSuggestionListOpen = true;
    }

    private void OnVideoSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (string.IsNullOrWhiteSpace(sender.Text))
        {
            var recent = Services.Search.SearchHistoryService.GetRecentQueries();
            sender.ItemsSource = recent.Count > 0 ? recent : null;
        }
        else
        {
            sender.ItemsSource = null;
        }
    }

    public void ApplyAiSearchQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        ViewModel.IsAiSearchActive = true;
        ViewModel.SearchQuery = query;
        _ = ViewModel.RunSearchAsync(query, useAi: true, debounce: false);
    }

    private void OnVideoSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string query = args.ChosenSuggestion as string ?? args.QueryText ?? sender.Text;
        if (!string.IsNullOrWhiteSpace(query))
        {
            Services.Search.SearchHistoryService.RecordQuery(query);
            ViewModel.SearchQuery = query;
            if (ViewModel.IsAiSearchActive)
            {
                _ = ViewModel.RunSearchAsync(query, useAi: true, debounce: false);
            }
        }
        sender.ItemsSource = null;
    }

    private async System.Threading.Tasks.Task PlayLumexQueueItemAsync(object? dataContext)
    {
        if (dataContext is not LumexQueueItemModel item || item.IsCurrent) return;

        await AppServices.LumexPlayback.PlayPooledEntryAsync(item.Entry, LumexTelemetry.SelectedPreference, preferRemote: true);
    }
}

