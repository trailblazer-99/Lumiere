using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace LumiereMediaPlayer.Pages;

public sealed partial class StreamingYouTubePage : Page, IStreamingWebViewPage
{
    private static readonly Regex s_timestampRegex = new(@"(?<!\d)(?:(\d{1,2}):)?(\d{1,2}):(\d{2})(?!\d)", RegexOptions.Compiled);
    private static readonly SolidColorBrush WhiteFgBrush = new(Colors.White);
    private static YouTubePipWindow? s_activePipWindow;

    public static void CloseActivePipWindow()
    {
        YouTubePipWindow? pip = s_activePipWindow;
        s_activePipWindow = null;
        if (pip != null)
        {
            pip.CloseWithoutRestore();
        }
    }

    public void DisposeForShutdown()
    {
        DetachRepeaters();
        CleanupTransientResources();
    }

    private readonly YouTubeViewModel _viewModel;
    private readonly Controls.YouTubeCommentsPanel _commentsPanel;
    private readonly Controls.YouTubeSecondaryViewsPanel _secondaryViewsPanel;
    private readonly Controls.YouTubeShortsPanel _shortsPanel;
    private readonly Controls.YouTubeLiveChatPanel _liveChatPanel;
    private YouTubePipWindow? _pipWindow;
    private StreamingWebViewHost? _webHost;
    private Controls.LumenPageSceneHost? _sceneHost;
    private IDisposable? _memoryTrimToken;
    private AppWindow? _appWindow;
    private bool _isDisposed;
    private bool _eventsHooked;
    private bool _descriptionExpanded;
    private string _lastDescriptionText = string.Empty;
    private bool _isSyncingSettings;
    private string _targetWebUrl = YouTubeUrlHelper.YouTubeHomeUrl;
    private string? _pendingPromotedWebUrl;
    private YouTubeRoute? _pendingInitialRoute;
    private (string VideoId, string? PlaylistId, int StartSeconds, bool CcForce, string CcLang, double Rate)? _loadedWatchKey;
    private int _watchLoadGeneration;
    private bool _isPlayerFullScreen;
    private bool _appliedTheaterMode;
    private bool _isUpdatingPlayerHeight;
    private bool _isPlayerHeightUpdateQueued;
    private double _lastAppliedPlayerWidth = -1;
    private double _lastWatchDurationSeconds;
    private bool _captionsToggleOn;
    private bool _lastScrolledOccluded;
    private Storyboard? _modePillStoryboard;
    private Storyboard? _subNavPillStoryboard;
    private static readonly Windows.UI.ViewManagement.UISettings s_uiSettings = new();
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibilitySettings = new();
    private bool _suppressInfoBarClosed;
    private bool _wasInfoBarOpenBeforeFullscreen;
    private WeakReference<Control>? _focusBeforeSettings;
    private WeakReference<Control>? _focusBeforeFullscreen;
    private WeakReference<Control>? _focusBeforePip;
    private MenuFlyout? _sharedCardContextMenu;
    private YouTubeVideoItem? _contextMenuVideo;
    private DispatcherTimer? _volumeThrottleTimer;
    private double? _pendingVolumeValue;
    private sealed record PlaybackSpeedOption(double Rate, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly IReadOnlyList<PlaybackSpeedOption> s_speedOptions = YouTubeViewModel.AvailablePlaybackRates
        .Select(r => new PlaybackSpeedOption(r, r == 1.0 ? "1×" : $"{r:0.##}×"))
        .ToArray();

    private DispatcherTimer? _chipScrollHideTimer;
    private double _lastChipScrollOffset;
    private bool _isSyncingWatchControls;
    private DispatcherTimer? _sleepTimer;
    private DateTimeOffset? _sleepEndsAtUtc;
    private bool _sleepAtEndOfVideo;

    public YouTubeViewModel ViewModel => _viewModel;

    public bool CanGoBack => _viewModel.CurrentMode == YouTubeViewMode.Web
        ? (_webHost?.CanGoBack ?? false)
        : _viewModel.CanGoBackInternal;

    public void GoBack()
    {
        if (_isPlayerFullScreen)
        {
            SetFullscreenPresentation(false);
            App.MainWindowInstance?.SetFullScreenMode(false);
        }

        if (_viewModel.CurrentMode == YouTubeViewMode.Web)
        {
            _webHost?.GoBack();
            return;
        }

        if (_viewModel.CanGoBackInternal)
        {
            _viewModel.NavigateBackInternal();
            SyncActiveViewUi();
        }
    }

    public StreamingYouTubePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Enabled;
        _viewModel = AppServices.YouTubeViewModel;
        _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, GetActiveSceneTarget);

        SettingsRegionCombo.ItemsSource = YouTubeViewModel.AvailableRegions;
        SettingsCaptionLangCombo.ItemsSource = YouTubeViewModel.AvailableCaptionLanguages;
        SettingsSpeedCombo.ItemsSource = s_speedOptions;
        SyncWatchControlStripUi();

        ApplyFlyoutLumenTint();
        _commentsPanel = new Controls.YouTubeCommentsPanel();
        _secondaryViewsPanel = new Controls.YouTubeSecondaryViewsPanel();
        _shortsPanel = new Controls.YouTubeShortsPanel();
        _liveChatPanel = new Controls.YouTubeLiveChatPanel();
        CommentsSlotHost.Content = _commentsPanel;
        SecondaryViewHost.Content = _secondaryViewsPanel;
        _secondaryViewsPanel.ShortsSlot.Content = _shortsPanel;
        LiveChatSlotHost.Content = _liveChatPanel;
        WatchEmbedPlayer.SetCornerRadius(new CornerRadius(13));
        AttachRepeaters();
        SyncGuideRailUi();
        HookEvents();
    }

    private void AttachRepeaters()
    {
        if (!ReferenceEquals(HomeVideosRepeater.ItemsSource, _viewModel.HomeVideos))
            HomeVideosRepeater.ItemsSource = _viewModel.HomeVideos;
        if (!ReferenceEquals(ContinueWatchingRepeater.ItemsSource, _viewModel.ContinueWatching))
            ContinueWatchingRepeater.ItemsSource = _viewModel.ContinueWatching;
        if (!ReferenceEquals(HomeSubsShelfRepeater.ItemsSource, _viewModel.HomeSubscriptionShelf))
            HomeSubsShelfRepeater.ItemsSource = _viewModel.HomeSubscriptionShelf;
        if (!ReferenceEquals(SearchResultsRepeater.ItemsSource, _viewModel.SearchResults))
            SearchResultsRepeater.ItemsSource = _viewModel.SearchResults;
        if (!ReferenceEquals(YouTubeSearchBox.ItemsSource, _viewModel.SearchSuggestions))
            YouTubeSearchBox.ItemsSource = _viewModel.SearchSuggestions;
        if (!ReferenceEquals(UpNextRepeater.ItemsSource, _viewModel.UpNextVideos))
            UpNextRepeater.ItemsSource = _viewModel.UpNextVideos;
        if (!ReferenceEquals(ChaptersRepeater.ItemsSource, _viewModel.WatchChapters))
            ChaptersRepeater.ItemsSource = _viewModel.WatchChapters;
        _commentsPanel.Attach(_viewModel);
        _secondaryViewsPanel.Attach(_viewModel);
        _shortsPanel.Attach(_viewModel);
        _liveChatPanel.Attach(_viewModel);
    }

    private void DetachRepeaters()
    {
        HomeVideosRepeater.ItemsSource = null;
        ContinueWatchingRepeater.ItemsSource = null;
        HomeSubsShelfRepeater.ItemsSource = null;
        SearchResultsRepeater.ItemsSource = null;
        YouTubeSearchBox.ItemsSource = null;
        UpNextRepeater.ItemsSource = null;
        ChaptersRepeater.ItemsSource = null;
        _liveChatPanel.Detach();
        _commentsPanel.Detach();
        _secondaryViewsPanel.Detach();
        _shortsPanel.Detach();
        ClearDynamicButtonPanel(CategoryChipsPanel, OnCategoryChipClick);
        ClearDynamicButtonPanel(GuideSubsList, OnGuideChannelClick);
        ClearDynamicButtonPanel(GuideFlyoutSubsList, OnGuideChannelClick);
        WatchDescriptionRich.Blocks.Clear();
        WatchChannelAvatar.Source = null;
        AccountAvatarImg.Source = null;
        SettingsAccountAvatar.ProfilePicture = null;
        WatchCaptionsFlyout.Items.Clear();
        WatchSavePlaylistFlyout.Items.Clear();
    }

    private static void ClearDynamicButtonPanel(Panel panel, RoutedEventHandler clickHandler)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is ButtonBase btn)
            {
                btn.Click -= clickHandler;
                ClearElementImages(btn);
            }
        }
        panel.Children.Clear();
    }

    private static void ClearElementImages(DependencyObject root)
    {
        if (root is Image img)
        {
            img.Source = null;
            return;
        }
        if (root is ContentControl cc && cc.Content is DependencyObject contentDep)
        {
            ClearElementImages(contentDep);
        }
        else if (root is Border b && b.Child is DependencyObject borderDep)
        {
            ClearElementImages(borderDep);
        }
        else if (root is Panel p)
        {
            foreach (UIElement c in p.Children) ClearElementImages(c);
        }
    }

    private void ApplyFlyoutLumenTint()
    {
        Windows.UI.Color tint = Windows.UI.Color.FromArgb(179, 255, 0, 0); // #B3FF0000
        FlyoutHelper.SetLumenTintColor(SearchFiltersFlyout, tint);
        FlyoutHelper.SetLumenTintColor(AccountFlyout, tint);
        FlyoutHelper.SetLumenTintColor(GuideFlyout, tint);
        FlyoutHelper.SetLumenTintColor(WatchSpeedFlyout, tint);
        FlyoutHelper.SetLumenTintColor(WatchSleepFlyout, tint);
        FlyoutHelper.SetLumenTintColor(WatchCaptionsFlyout, tint);
        FlyoutHelper.SetLumenTintColor(WatchSavePlaylistFlyout, tint);
        FlyoutHelper.SetLumenTintColor(WatchQuickWebFlyout, tint);
    }

    private Brush ResolveScopedYouTubeBrush(string key, Windows.UI.Color fallback)
    {
        string dictKey = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive
            ? "HighContrast"
            : (ActualTheme == ElementTheme.Light ? "Light" : "Default");
        if (Resources.MergedDictionaries.Count > 0 &&
            Resources.MergedDictionaries[0].ThemeDictionaries.TryGetValue(dictKey, out object? dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue(key, out object? val) &&
            val is Brush b)
        {
            return b;
        }
        return Resources.TryGetValue(key, out object? fallbackObj) && fallbackObj is Brush fb
            ? fb
            : new SolidColorBrush(fallback);
    }

    private Brush GetThemePrimaryForegroundBrush()
    {
        if (LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive)
        {
            return ResolveScopedYouTubeBrush("YouTubeOverlayBadgeForegroundBrush", Colors.White);
        }
        ElementTheme effective = ActualTheme == ElementTheme.Default
            ? ThemeHelper.GetEffectiveElementTheme()
            : ActualTheme;
        bool isDark = effective != ElementTheme.Light;
        string dictKey = isDark ? "Default" : "Light";
        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(dictKey, out object? dictObj) &&
            dictObj is ResourceDictionary dict &&
            dict.TryGetValue("TextFillColorPrimaryBrush", out object? val) &&
            val is Brush b)
        {
            return b;
        }
        return isDark ? WhiteFgBrush : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 24, 24, 27));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isDisposed = false;
        // Keep WatchView collapsed during cached page navigation so repeaters never measure mid-transition.
        if (WatchView.Visibility != Visibility.Collapsed)
        {
            WatchView.Visibility = Visibility.Collapsed;
        }
        string raw = YouTubeUrlHelper.SanitizeYouTubeUrl(e.Parameter as string);
        _targetWebUrl = raw;
        _pendingInitialRoute = YouTubeUrlHelper.ParseUrl(raw);
        AttachHostWindow();
    }

    private async void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            AttachHostWindow();
            HookEvents();
            SyncSettingsControls();
            _memoryTrimToken ??= MemoryTrimHelper.RegisterTrimAction("StreamingYouTubePage", tier =>
            {
                if (tier >= MemoryTrimTier.Deep && !_isDisposed)
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (_isDisposed) return;
                        _ = WatchEmbedPlayer.PauseAndOccludeAsync();
                        _shortsPanel.PauseAndOcclude();
                        _ = _webHost?.SuspendLowMemoryAsync();
                        if (!HybridWebDrawer.IsOpen) HybridWebDrawer.DisposeDrawer();
                        else _ = HybridWebDrawer.SuspendForOverlayAsync();
                    });
                }
            });
            ApplyHomeGridDensity();

            YouTubeRoute? route = _pendingInitialRoute;
            _pendingInitialRoute = null;

            await _viewModel.InitializeAsync(route);
            if (_isDisposed) return;

            AttachRepeaters();
            SyncAccountUi();
            SyncCategoryChips();
            SyncHomeShelvesUi();
            SyncGuideRailUi();
            SyncModeUi(animate: false);
            SyncLumenSceneHost();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    private void AttachHostWindow()
    {
        if (App.MainWindowInstance == null) return;
        IntPtr hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        WatchEmbedPlayer.SetHostWindowHandle(hwnd);
        _shortsPanel.SetHostWindowHandle(hwnd);

        if (_appWindow == null)
        {
            WindowId id = Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = AppWindow.GetFromWindowId(id);
            if (_appWindow != null)
            {
                _appWindow.Changed += OnAppWindowChanged;
            }
        }
    }

    // Strict YouTube ToS: pause & suspend WebView2 immediately when minimized; restore target level on un-minimize.
    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange && sender.Presenter is OverlappedPresenter op)
        {
            if (op.State == OverlappedPresenterState.Minimized)
            {
                _ = WatchEmbedPlayer.PauseAndOccludeAsync();
                _ = _shortsPanel.PauseAndOccludeAsync();
                _ = _webHost?.SuspendLowMemoryAsync();
                if (HybridWebDrawer.IsOpen) _ = HybridWebDrawer.SuspendForOverlayAsync();
            }
            else if (!_isDisposed)
            {
                if (_viewModel.CurrentMode == YouTubeViewMode.Web)
                {
                    _webHost?.ResumeNormalMemory();
                }
                else if (_viewModel.ActiveView == YouTubeNativeViewKind.Watch)
                {
                    _ = WatchEmbedPlayer.ResumeFromOccludeAsync(IsPlayerScrolledOffTop());
                }
                else if (_viewModel.ActiveView == YouTubeNativeViewKind.Shorts)
                {
                    _ = _shortsPanel.ResumeFromOccludeAsync(false);
                }
            }
        }
    }

    private void HookEvents()
    {
        if (_eventsHooked) return;
        _eventsHooked = true;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Categories.CollectionChanged += OnCategoriesCollectionChanged;
        _viewModel.SubscriptionChannels.CollectionChanged += OnSubscriptionsCollectionChanged;
        _viewModel.ContinueWatching.CollectionChanged += OnHomeShelvesCollectionChanged;
        _viewModel.HomeSubscriptionShelf.CollectionChanged += OnHomeShelvesCollectionChanged;
        _shortsPanel.OpenInWebRequested += OnEmbedOpenInWebRequested;
        WatchEmbedPlayer.PlaybackTimeUpdated += OnWatchDurationTrackingTick;
        HybridWebDrawer.PromoteToFullWebRequested += OnHybridDrawerPromoteToFullWeb;
        ChaptersRepeater.ElementPrepared += OnChapterElementPrepared;
        _accessibilitySettings.HighContrastChanged += OnHighContrastOrEnvironmentChanged;
        Services.Display.LumenUiBackdropService.Instance.EnvironmentChanged += OnLumenEnvironmentChanged;
    }

    private void UnhookEvents()
    {
        if (!_eventsHooked) return;
        _eventsHooked = false;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Categories.CollectionChanged -= OnCategoriesCollectionChanged;
        _viewModel.SubscriptionChannels.CollectionChanged -= OnSubscriptionsCollectionChanged;
        _viewModel.ContinueWatching.CollectionChanged -= OnHomeShelvesCollectionChanged;
        _viewModel.HomeSubscriptionShelf.CollectionChanged -= OnHomeShelvesCollectionChanged;
        _shortsPanel.OpenInWebRequested -= OnEmbedOpenInWebRequested;
        WatchEmbedPlayer.PlaybackTimeUpdated -= OnWatchDurationTrackingTick;
        HybridWebDrawer.PromoteToFullWebRequested -= OnHybridDrawerPromoteToFullWeb;
        ChaptersRepeater.ElementPrepared -= OnChapterElementPrepared;
        _accessibilitySettings.HighContrastChanged -= OnHighContrastOrEnvironmentChanged;
        Services.Display.LumenUiBackdropService.Instance.EnvironmentChanged -= OnLumenEnvironmentChanged;
    }

    private void OnHighContrastOrEnvironmentChanged(Windows.UI.ViewManagement.AccessibilitySettings sender, object args) =>
        DispatcherQueue?.TryEnqueue(() => { if (!_isDisposed) OnPageActualThemeChanged(this, EventArgs.Empty); });

    private void OnLumenEnvironmentChanged() =>
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            SyncLumenSceneHost();
            OnPageActualThemeChanged(this, EventArgs.Empty);
        });

    private void OnSubscriptionsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        DispatcherQueue?.TryEnqueue(() => { if (!_isDisposed) SyncGuideRailUi(); });

    private void OnCategoriesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        DispatcherQueue?.TryEnqueue(() => { if (!_isDisposed) SyncCategoryChips(); });

    private void OnHomeShelvesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) =>
        DispatcherQueue?.TryEnqueue(() => { if (!_isDisposed) SyncHomeShelvesUi(); });

    private void SyncHomeShelvesUi()
    {
        bool isAll = string.Equals(_viewModel.SelectedCategoryId, "0", StringComparison.Ordinal);
        ContinueWatchingSection.Visibility = isAll && _viewModel.ContinueWatching.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeSubsShelfSection.Visibility = isAll && _viewModel.HomeSubscriptionShelf.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeGridHeadingText.Text = _viewModel.HomeGridHeading;
        HomeFeedSubtitleText.Text = _viewModel.HomeFeedSubtitle;
        HomePersonalizationBadge.Visibility = !string.IsNullOrWhiteSpace(_viewModel.HomeFeedSubtitle) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            switch (e.PropertyName)
            {
                case nameof(YouTubeViewModel.CurrentMode):
                    SyncModeUi(animate: true);
                    break;
                case nameof(YouTubeViewModel.ActiveView):
                    SyncActiveViewUi();
                    App.MainWindowInstance?.UpdateBackButtonState();
                    break;
                case nameof(YouTubeViewModel.IsLoading):
                    NativeProgressBar.Visibility = _viewModel.IsLoading ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(YouTubeViewModel.HasError):
                case nameof(YouTubeViewModel.ErrorMessage):
                    UpdateErrorCard();
                    break;
                case nameof(YouTubeViewModel.HasHandoffNotice):
                case nameof(YouTubeViewModel.HandoffNotice):
                    UpdateErrorCard();
                    break;
                case nameof(YouTubeViewModel.CurrentWatchVideo):
                    SyncWatchMetadataUi();
                    _ = EnsureWatchPlayerLoadedAsync();
                    break;
                case nameof(YouTubeViewModel.IsCurrentWatchSubscribed):
                case nameof(YouTubeViewModel.IsCurrentWatchSavedLocally):
                case nameof(YouTubeViewModel.CurrentWatchRating):
                    SyncWatchMetadataUi();
                    break;
                case nameof(YouTubeViewModel.CompactCards):
                    ApplyHomeGridDensity();
                    break;
                case nameof(YouTubeViewModel.IsTheaterMode):
                    ApplyWatchLayout();
                    break;
                case nameof(YouTubeViewModel.HomeGridHeading):
                case nameof(YouTubeViewModel.HomeFeedSubtitle):
                case nameof(YouTubeViewModel.IsHomePersonalized):
                case nameof(YouTubeViewModel.SelectedCategoryId):
                    SyncHomeShelvesUi();
                    break;
                case nameof(YouTubeViewModel.IsInitializingAuth):
                case nameof(YouTubeViewModel.IsSignedIn):
                case nameof(YouTubeViewModel.HasWriteScope):
                case nameof(YouTubeViewModel.AccountDisplayName):
                case nameof(YouTubeViewModel.AccountAvatarUrl):
                case nameof(YouTubeViewModel.DataTierBadgeText):
                case nameof(YouTubeViewModel.QuotaSummaryText):
                    SyncAccountUi();
                    if (_viewModel.ActiveView == YouTubeNativeViewKind.Search)
                    {
                        SearchQuotaHintText.Text = $"{_viewModel.QuotaSummaryText} — type-ahead uses local history only.";
                    }
                    break;
                case nameof(YouTubeViewModel.SearchQuery):
                    if (_viewModel.ActiveView == YouTubeNativeViewKind.Search)
                    {
                        SearchHeadingText.Text = string.IsNullOrWhiteSpace(_viewModel.SearchQuery)
                            ? "Search YouTube"
                            : $"Results for \"{_viewModel.SearchQuery}\"";
                    }
                    break;
                case nameof(YouTubeViewModel.DefaultQuotaRatio):
                case nameof(YouTubeViewModel.SearchQuotaRatio):
                    SyncQuotaUi();
                    break;
                case nameof(YouTubeViewModel.AuthStatusText):
                    SyncQuotaUi();
                    SyncAccountStatusText();
                    break;
                case nameof(YouTubeViewModel.HasMoreHome):
                    LoadMoreHomeBtn.Visibility = _viewModel.HasMoreHome ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(YouTubeViewModel.HasMoreSearch):
                    LoadMoreSearchBtn.Visibility = _viewModel.HasMoreSearch ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case nameof(YouTubeViewModel.HasMoreChannel):
                    _secondaryViewsPanel.SyncChannelPaging();
                    break;
                case nameof(YouTubeViewModel.ActiveChapterIndex):
                    HighlightActiveChapters();
                    break;
                case nameof(YouTubeViewModel.IsGuideExpanded):
                    SyncGuideRailUi();
                    break;
                case nameof(YouTubeViewModel.ActiveChannelTab):
                case nameof(YouTubeViewModel.CurrentChannel):
                case nameof(YouTubeViewModel.CurrentPlaylist):
                    _secondaryViewsPanel.SyncActiveView();
                    break;
                case nameof(YouTubeViewModel.CommentsLoading):
                case nameof(YouTubeViewModel.HasMoreComments):
                case nameof(YouTubeViewModel.CommentsNewestFirst):
                    _commentsPanel.SyncState();
                    break;
                case nameof(YouTubeViewModel.CurrentShortVideo):
                    _shortsPanel.SyncCurrentShort();
                    break;
                case nameof(YouTubeViewModel.LiveChatStatus):
                    _liveChatPanel.SyncState();
                    break;
            }
        });
    }

    private void UpdateModePillThumb(bool animate)
    {
        bool isNative = _viewModel.CurrentMode == YouTubeViewMode.Native;
        ModeNativeBtn.IsChecked = isNative;
        ModeWebBtn.IsChecked = !isNative;
        AnimateThumb(ref _modePillStoryboard, ModePillThumbTransform, ModePillThumb, isNative ? ModeNativeBtn : ModeWebBtn, ModePillTrack, animate);
        Brush normalFg = GetThemePrimaryForegroundBrush();
        Brush activeFg = ResolveScopedYouTubeBrush("YouTubeBrandForegroundBrush", Colors.White);
        ModeNativeBtn.Foreground = isNative ? activeFg : normalFg;
        ModeWebBtn.Foreground = !isNative ? activeFg : normalFg;
    }

    private void SyncModeUi(bool animate)
    {
        bool isNative = _viewModel.CurrentMode == YouTubeViewMode.Native;
        NativeRoot.Visibility = isNative ? Visibility.Visible : Visibility.Collapsed;
        HeaderCenterGrid.Visibility = isNative ? Visibility.Visible : Visibility.Collapsed;
        WebRoot.Visibility = isNative ? Visibility.Collapsed : Visibility.Visible;

        if (!isNative)
        {
            System.Threading.Interlocked.Increment(ref _watchLoadGeneration);
            _loadedWatchKey = null;
            WatchEmbedPlayer.SetOccluded(true);
            WatchEmbedPlayer.DisposePlayer();
            _shortsPanel.SetOccluded(true);
            _shortsPanel.ReleasePlayer();
            CloseActivePipWindow();
            _pipWindow = null;
            HybridWebDrawer.DisposeDrawer();
            if (!string.IsNullOrWhiteSpace(_pendingPromotedWebUrl))
            {
                _targetWebUrl = _pendingPromotedWebUrl;
                _pendingPromotedWebUrl = null;
            }
            else
            {
                _targetWebUrl = _viewModel.CurrentWebUrl;
            }
            EnsureWebModeLoaded();
        }
        else
        {
            _webHost?.Dispose();
            _webHost = null;
            SyncActiveViewUi();
        }

        UpdateModePillThumb(animate);
        SyncLumenSceneHost();
    }

    private FrameworkElement? GetActiveSceneTarget()
    {
        if (_viewModel.CurrentMode != YouTubeViewMode.Native)
        {
            return null;
        }
        return _viewModel.ActiveView switch
        {
            YouTubeNativeViewKind.Home => HomeVideosRepeater,
            YouTubeNativeViewKind.Search => SearchResultsRepeater,
            YouTubeNativeViewKind.Settings => SettingsView,
            _ => null
        };
    }

    private void SyncLumenSceneHost()
    {
        if (_sceneHost == null || !Services.Display.LumenUiBackdropService.Instance.IsThemeActive)
        {
            _sceneHost?.Detach();
            return;
        }
        if (GetActiveSceneTarget() != null)
        {
            _sceneHost.Attach();
            _sceneHost.MarkDirty();
        }
        else
        {
            _sceneHost.Detach();
        }
    }

    private void EnsureWebModeLoaded()
    {
        if (_webHost != null)
        {
            _webHost.MarkActiveAndNavigateIfReady(_targetWebUrl);
            return;
        }

        _webHost = new StreamingWebViewHost(
            WebViewContainer,
            WebLoadingOverlay,
            WebErrorOverlay,
            DispatcherQueue,
            () => _targetWebUrl,
            SetFullscreenPresentation,
            "YouTubeWeb");
        _ = _webHost.InitializeAsync();
    }

    private void SyncActiveViewUi()
    {
        YouTubeNativeViewKind view = _viewModel.ActiveView;
        HomeView.Visibility = view == YouTubeNativeViewKind.Home ? Visibility.Visible : Visibility.Collapsed;
        SearchView.Visibility = view == YouTubeNativeViewKind.Search ? Visibility.Visible : Visibility.Collapsed;
        WatchView.Visibility = view == YouTubeNativeViewKind.Watch ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == YouTubeNativeViewKind.Settings ? Visibility.Visible : Visibility.Collapsed;
        SecondaryViewHost.Visibility = view is YouTubeNativeViewKind.Shorts or YouTubeNativeViewKind.Subscriptions or YouTubeNativeViewKind.You or YouTubeNativeViewKind.Channel or YouTubeNativeViewKind.Playlist
            ? Visibility.Visible
            : Visibility.Collapsed;
        SyncLumenSceneHost();

        bool isSearch = view == YouTubeNativeViewKind.Search;
        SetSearchBoxOpen(isSearch);
        if (isSearch)
        {
            SearchHeadingText.Text = string.IsNullOrWhiteSpace(_viewModel.SearchQuery)
                ? "Search YouTube"
                : $"Results for \"{_viewModel.SearchQuery}\"";
            SearchQuotaHintText.Text = $"{_viewModel.QuotaSummaryText} — type-ahead uses local history only.";
        }

        bool isSettings = view == YouTubeNativeViewKind.Settings;
        if (view != YouTubeNativeViewKind.Watch)
        {
            System.Threading.Interlocked.Increment(ref _watchLoadGeneration);
            if (isSettings && _loadedWatchKey.HasValue)
            {
                _ = WatchEmbedPlayer.PauseAndOccludeAsync();
            }
            else
            {
                _loadedWatchKey = null;
                WatchEmbedPlayer.SetOccluded(true);
                WatchEmbedPlayer.DisposePlayer();
            }
            _ = _viewModel.StopLiveChatAsync();
        }
        else
        {
            SyncWatchMetadataUi();
            ApplyWatchLayout();
            _ = WatchEmbedPlayer.ResumeFromOccludeAsync(IsPlayerScrolledOffTop());
            _ = EnsureWatchPlayerLoadedAsync();
        }

        if (view != YouTubeNativeViewKind.Shorts)
        {
            if (isSettings)
            {
                _shortsPanel.PauseAndOcclude();
            }
            else
            {
                _shortsPanel.SetOccluded(true);
                _shortsPanel.ReleasePlayer();
            }
        }
        else
        {
            _shortsPanel.AdjustHeight(ActualHeight - 108);
            _shortsPanel.ResumeFromOcclude(false);
            _shortsPanel.SyncCurrentShort();
        }

        UpdateSubNavPillThumb(animate: true);
        _secondaryViewsPanel.SyncActiveView();
        _commentsPanel.SyncState();
        UpdateErrorCard();
    }

    private void UpdateNavTextBrushes(RadioButton active)
    {
        Brush normal = GetThemePrimaryForegroundBrush();
        Brush activeFg = ResolveScopedYouTubeBrush("YouTubeBrandForegroundBrush", Colors.White);
        foreach (RadioButton btn in new[] { NavHomeBtn, NavShortsBtn, NavSubsBtn, NavYouBtn, NavSearchBtn })
        {
            bool isActive = ReferenceEquals(btn, active);
            btn.IsChecked = isActive;
            btn.Foreground = isActive ? activeFg : normal;
        }
    }

    private void SyncCategoryChips()
    {
        ClearDynamicButtonPanel(CategoryChipsPanel, OnCategoryChipClick);
        foreach (YouTubeCategoryItem cat in _viewModel.Categories)
        {
            bool selected = string.Equals(cat.Id, _viewModel.SelectedCategoryId, StringComparison.Ordinal);
            var btn = new ToggleButton
            {
                Content = cat.Title,
                Tag = cat.Id,
                IsChecked = selected,
                Style = (Style)Resources["YouTubeChipButtonStyle"]
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, selected ? $"{cat.Title}, selected" : cat.Title);
            btn.Click += OnCategoryChipClick;
            CategoryChipsPanel.Children.Add(btn);
        }
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_isDisposed) UpdateCategoryScrollIndicator();
        });
    }

    private void OnCategoryChipsViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        double current = CategoryChipsScroll.HorizontalOffset;
        bool scrolled = Math.Abs(current - _lastChipScrollOffset) > 0.5;
        _lastChipScrollOffset = current;
        UpdateCategoryScrollIndicator(reveal: scrolled || e.IsIntermediate);
    }

    private void OnCategoryChipsSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCategoryScrollIndicator(reveal: false);

    private void OnCategoryChipsPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (CategoryChipsScroll.ScrollableWidth <= 1) return;
        int delta = e.GetCurrentPoint(CategoryChipsScroll).Properties.MouseWheelDelta;
        if (delta == 0) return;
        double target = Math.Clamp(CategoryChipsScroll.HorizontalOffset - delta, 0, CategoryChipsScroll.ScrollableWidth);
        bool reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !s_uiSettings.AnimationsEnabled;
        CategoryChipsScroll.ChangeView(target, null, null, disableAnimation: reduceMotion);
        UpdateCategoryScrollIndicator(reveal: true);
        e.Handled = true;
    }

    private void UpdateCategoryScrollIndicator() => UpdateCategoryScrollIndicator(reveal: false);

    private void UpdateCategoryScrollIndicator(bool reveal)
    {
        double extent = CategoryChipsScroll.ExtentWidth;
        double viewport = CategoryChipsScroll.ViewportWidth;
        double scrollable = CategoryChipsScroll.ScrollableWidth;
        double trackWidth = CategoryScrollIndicatorTrack.ActualWidth > 0 ? CategoryScrollIndicatorTrack.ActualWidth : viewport;

        if (extent <= 0 || viewport <= 0 || scrollable <= 1 || trackWidth <= 0)
        {
            CategoryScrollIndicatorTrack.Opacity = 0;
            CategoryScrollIndicatorTrack.Visibility = Visibility.Collapsed;
            _chipScrollHideTimer?.Stop();
            return;
        }

        // Keep the 3px lane reserved (Opacity=0 at rest) so the video grid never shifts vertically.
        CategoryScrollIndicatorTrack.Visibility = Visibility.Visible;
        double thumbWidth = Math.Clamp(trackWidth * (viewport / extent), 28.0, trackWidth);
        double maxOffset = Math.Max(0.0, trackWidth - thumbWidth);
        double progress = Math.Clamp(CategoryChipsScroll.HorizontalOffset / scrollable, 0.0, 1.0);
        CategoryScrollIndicatorThumb.Width = thumbWidth;
        CategoryScrollIndicatorTransform.X = maxOffset * progress;

        if (reveal)
        {
            CategoryScrollIndicatorTrack.Opacity = 1.0;
            if (_chipScrollHideTimer == null)
            {
                _chipScrollHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                _chipScrollHideTimer.Tick += OnChipScrollHideTimerTick;
            }
            _chipScrollHideTimer.Stop();
            _chipScrollHideTimer.Start();
        }
    }

    private void OnChipScrollHideTimerTick(object? sender, object e)
    {
        _chipScrollHideTimer?.Stop();
        CategoryScrollIndicatorTrack.Opacity = 0;
    }

    private void SyncWatchMetadataUi()
    {
        YouTubeVideoItem? v = _viewModel.CurrentWatchVideo;
        if (v == null)
        {
            WatchTitleText.Text = string.Empty;
            WatchChannelName.Text = string.Empty;
            WatchMetaStats.Text = string.Empty;
            WatchDescriptionText.Text = string.Empty;
            WatchDescriptionRich.Blocks.Clear();
            _lastDescriptionText = string.Empty;
            WatchChannelAvatar.Source = null;
            WatchPipBtn.IsEnabled = false;
            return;
        }

        WatchTitleText.Text = v.Title;
        WatchChannelName.Text = v.ChannelTitle;
        WatchMetaStats.Text = v.MetaLine;
        WatchPipBtn.IsEnabled = v.IsEmbeddable;
        string desc = string.IsNullOrWhiteSpace(v.Description) ? "No description." : v.Description;
        if (!string.Equals(_lastDescriptionText, desc, StringComparison.Ordinal))
        {
            _lastDescriptionText = desc;
            WatchDescriptionText.Text = desc;
            bool isLongDesc = desc.Length > 180 || CountNewlines(desc) >= 3;
            ToggleDescriptionBtn.Visibility = isLongDesc ? Visibility.Visible : Visibility.Collapsed;
            if (!isLongDesc)
            {
                _descriptionExpanded = false;
            }
            ApplyDescriptionExpansionUi(desc);
        }
        WatchLikeCountText.Text = v.LikeCount > 0 ? YouTubeUrlHelper.FormatCompactCount(v.LikeCount) : "Like";
        WatchSaveText.Text = _viewModel.IsCurrentWatchSavedLocally ? "Saved" : "Save";
        WatchSubscribeBtn.Content = _viewModel.IsCurrentWatchSubscribed ? "Subscribed" : "Subscribe";
        SideChaptersBtn.Visibility = _viewModel.WatchChapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SideLiveChatBtn.Visibility = !string.IsNullOrWhiteSpace(v.ActiveLiveChatId) ? Visibility.Visible : Visibility.Collapsed;

        // Reflect active Like / Dislike state visually.
        Brush accentBg = (Brush)Resources["YouTubeBrandBrush"];
        Brush neutralBg = (Brush)Resources["YouTubeTrackSurfaceBrush"];
        Brush normalFg = GetThemePrimaryForegroundBrush();
        bool liked = string.Equals(_viewModel.CurrentWatchRating, "like", StringComparison.OrdinalIgnoreCase);
        bool disliked = string.Equals(_viewModel.CurrentWatchRating, "dislike", StringComparison.OrdinalIgnoreCase);
        WatchLikeBtn.Background = liked ? accentBg : neutralBg;
        WatchLikeBtn.Foreground = liked ? WhiteFgBrush : normalFg;
        WatchDislikeBtn.Background = disliked ? accentBg : neutralBg;
        WatchDislikeBtn.Foreground = disliked ? WhiteFgBrush : normalFg;

        WatchChannelAvatar.Source = TwitchDecodedImageConverter.SharedYouTube.GetOrCreate(v.ChannelAvatarUrl, 76, 0);
        SyncWatchControlStripUi();
    }

    private static int CountNewlines(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' && ++count >= 3) break;
        }
        return count;
    }

    private async Task EnsureWatchPlayerLoadedAsync()
    {
        YouTubeVideoItem? v = _viewModel.CurrentWatchVideo;
        if (_isDisposed || v == null || _viewModel.ActiveView != YouTubeNativeViewKind.Watch || _viewModel.CurrentMode != YouTubeViewMode.Native)
        {
            return;
        }

        if (!v.IsEmbeddable)
        {
            _loadedWatchKey = null;
            WatchEmbedPlayer.ShowEmbedBlockedFallback("The video owner has disabled playback inside embedded players. Use Web View to watch.");
            return;
        }

        if (_pipWindow != null && !string.Equals(_pipWindow.VideoId, v.Id, StringComparison.Ordinal))
        {
            YouTubePipWindow oldPip = _pipWindow;
            _pipWindow = null;
            if (ReferenceEquals(s_activePipWindow, oldPip)) s_activePipWindow = null;
            oldPip.CloseWithoutRestore();
        }

        if (_pipWindow != null)
        {
            WatchEmbedPlayer.Visibility = Visibility.Collapsed;
            WatchPipPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        WatchPipPlaceholder.Visibility = Visibility.Collapsed;
        WatchEmbedPlayer.Visibility = Visibility.Visible;

        (string VideoId, string? PlaylistId, int StartSeconds, bool CcForce, string CcLang, double Rate) key =
            (v.Id, v.PlaylistId, _viewModel.CurrentWatchStartSeconds, _viewModel.AlwaysShowCaptions, _viewModel.PreferredCaptionLang, _viewModel.DefaultPlaybackRate);
        if (_loadedWatchKey == key) return;
        int gen = System.Threading.Interlocked.Increment(ref _watchLoadGeneration);
        var prevKey = _loadedWatchKey;
        _loadedWatchKey = key;
        _lastWatchDurationSeconds = v.DurationSeconds;
        _captionsToggleOn = key.CcForce;
        _descriptionExpanded = false;
        ApplyDescriptionExpansionUi(string.IsNullOrWhiteSpace(v.Description) ? "No description." : v.Description);

        // Seamless in-player switch via loadVideoById when player is already initialized & preferences match.
        if (WatchEmbedPlayer.IsPlayerReady &&
            prevKey.HasValue &&
            prevKey.Value.VideoId != key.VideoId &&
            prevKey.Value.PlaylistId == key.PlaylistId &&
            prevKey.Value.CcForce == key.CcForce &&
            prevKey.Value.CcLang == key.CcLang &&
            Math.Abs(prevKey.Value.Rate - key.Rate) < 0.01 &&
            await WatchEmbedPlayer.TryLoadVideoInPlaceAsync(v.Id, key.StartSeconds, v.PlaylistId))
        {
            return;
        }

        if (_isDisposed || gen != System.Threading.Volatile.Read(ref _watchLoadGeneration) ||
            _viewModel.ActiveView != YouTubeNativeViewKind.Watch || _viewModel.CurrentMode != YouTubeViewMode.Native)
        {
            return;
        }

        WatchEmbedPlayer.ResetForReuse();
        bool isDark = StreamingWebViewHelper.IsDarkTheme();
        await WatchEmbedPlayer.LoadVideoAsync(
            v.Id,
            v.PlaylistId,
            key.StartSeconds,
            loop: false,
            isDark: isDark,
            ccForce: key.CcForce,
            ccLang: key.CcLang,
            playbackRate: key.Rate);
    }

    private void ApplyHomeGridDensity()
    {
        if (HomeGridLayout == null) return;
        bool compact = _viewModel.CompactCards;
        HomeGridLayout.MinItemWidth = compact ? 220 : 270;
        HomeGridLayout.MinItemHeight = compact ? 226 : 258;
    }

    private void UpdateSubNavPillThumb(bool animate)
    {
        RadioButton activeTab = _viewModel.ActiveView switch
        {
            YouTubeNativeViewKind.Shorts => NavShortsBtn,
            YouTubeNativeViewKind.Subscriptions => NavSubsBtn,
            YouTubeNativeViewKind.You => NavYouBtn,
            YouTubeNativeViewKind.Search => NavSearchBtn,
            _ => NavHomeBtn
        };
        AnimateThumb(ref _subNavPillStoryboard, SubNavPillThumbTransform, SubNavPillThumb, activeTab, SubNavPillTrack, animate);
        UpdateNavTextBrushes(activeTab);
    }

    private void ApplyWatchLayout()
    {
        bool theater = _viewModel.IsTheaterMode;
        bool layoutChanged = _appliedTheaterMode != theater;
        if (layoutChanged)
        {
            _appliedTheaterMode = theater;
            Grid targetHost = theater ? WatchTheaterTopHost : WatchStandardPlayerHost;
            Grid otherHost = theater ? WatchStandardPlayerHost : WatchTheaterTopHost;

            if (!ReferenceEquals(WatchPlayerBand.Parent, targetHost))
            {
                otherHost.Children.Remove(WatchPlayerBand);
                targetHost.Children.Add(WatchPlayerBand);
            }

            WatchTheaterTopHost.Visibility = theater ? Visibility.Visible : Visibility.Collapsed;
            WatchStandardPlayerHost.Visibility = theater ? Visibility.Collapsed : Visibility.Visible;
            _lastAppliedPlayerWidth = -1;
        }
        // Clear local values whenever NarrowState applies or theater flips so VisualState setters stay effective.
        if (theater || layoutChanged || (XamlRoot?.Size.Width ?? ActualWidth) < 860)
        {
            WatchSideColumn.ClearValue(ColumnDefinition.WidthProperty);
            WatchSidePanel.ClearValue(MarginProperty);
        }

        WatchTheaterBtn.Content = theater ? "Default" : "Theater";
        if (layoutChanged)
        {
            // Defer sizing past the active layout/SizeChanged pass to avoid WinUI E_LAYOUT_CYCLE (0x800F1000).
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_isDisposed && _viewModel.ActiveView == YouTubeNativeViewKind.Watch)
                {
                    UpdateWatchPlayerHeight(force: true);
                }
            });
        }
    }

    private void SyncQuotaUi()
    {
        FlyoutQuotaText.Text = _viewModel.QuotaSummaryText;
        FlyoutDefaultQuotaBar.Value = _viewModel.DefaultQuotaRatio;
        FlyoutSearchQuotaBar.Value = _viewModel.SearchQuotaRatio;
        SettingsQuotaSummaryText.Text = $"{_viewModel.QuotaSummaryText} · resets midnight PT";
        SettingsDefaultQuotaBar.Value = _viewModel.DefaultQuotaRatio;
        SettingsSearchQuotaBar.Value = _viewModel.SearchQuotaRatio;
    }

    private void SyncAccountStatusText()
    {
        SettingsAuthStatusText.Text = string.IsNullOrWhiteSpace(_viewModel.AuthStatusText)
            ? (_viewModel.IsSignedIn
                ? $"{_viewModel.DataTierBadgeText} · Official OAuth 2.0 Loopback + PKCE"
                : $"Active tier: {_viewModel.DataTierBadgeText} · Official OAuth 2.0 Loopback + PKCE")
            : _viewModel.AuthStatusText;
    }

    private void SyncAccountUi()
    {
        if (_viewModel.IsInitializingAuth)
        {
            AccountChipText.Text = "Loading...";
            return;
        }

        AccountChipText.Text = _viewModel.AccountDisplayName;
        FlyoutAccountTitle.Text = _viewModel.IsSignedIn ? _viewModel.AccountDisplayName : "YouTube Account";
        FlyoutTierBadge.Text = _viewModel.DataTierBadgeText;
        SyncQuotaUi();
        SettingsAccountTitle.Text = _viewModel.IsSignedIn ? _viewModel.AccountDisplayName : "Not signed in";
        SettingsOAuthBadge.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
        SyncAccountStatusText();
        SyncLocalDataSummary();

        FlyoutSignInBtn.Content = _viewModel.IsSignedIn ? "Sign out" : "Sign in with Google";
        FlyoutSwitchAccountBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
        SettingsSignInBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Collapsed : Visibility.Visible;
        SettingsSwitchAccountBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;
        SettingsSignOutBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;

        var bmp = TwitchDecodedImageConverter.SharedYouTube.GetOrCreate(_viewModel.AccountAvatarUrl, 40, 0);
        if (bmp != null)
        {
            AccountAvatarImg.Source = bmp;
            AccountAvatarImg.Visibility = Visibility.Visible;
            AccountFallbackIcon.Visibility = Visibility.Collapsed;
            SettingsAccountAvatar.ProfilePicture = bmp;
            SettingsAccountAvatar.DisplayName = _viewModel.AccountDisplayName;
        }
        else
        {
            AccountAvatarImg.Visibility = Visibility.Collapsed;
            AccountFallbackIcon.Visibility = Visibility.Visible;
            SettingsAccountAvatar.ProfilePicture = null;
            SettingsAccountAvatar.DisplayName = _viewModel.IsSignedIn ? _viewModel.AccountDisplayName : string.Empty;
        }
    }

    private void SyncSettingsControls()
    {
        var settings = AppServices.Settings?.Current;
        if (settings == null) return;
        _isSyncingSettings = true;
        try
        {
            SettingsDefaultModeCombo.SelectedIndex = settings.YouTubePreferredMode == YouTubeViewMode.Web ? 1 : 0;
            SettingsRegionCombo.SelectedItem = YouTubeViewModel.AvailableRegions.FirstOrDefault(r =>
                string.Equals(r.Code, settings.YouTubeRegionCode, StringComparison.OrdinalIgnoreCase)) ?? YouTubeViewModel.AvailableRegions[0];
            SettingsDensityCombo.SelectedIndex = settings.YouTubeCompactCards ? 1 : 0;
            SettingsSubsCapBox.Value = settings.YouTubeSubsFeedChannelCap;
            SettingsAutoplayToggle.IsOn = settings.YouTubeAutoplayNext;
            SettingsTheaterToggle.IsOn = settings.YouTubeTheaterDefault;
            SettingsSpeedCombo.SelectedItem = s_speedOptions.FirstOrDefault(o => Math.Abs(o.Rate - settings.YouTubeDefaultPlaybackRate) < 0.01)
                ?? s_speedOptions.First(o => o.Rate == 1.0);
            SettingsAlwaysCaptionsToggle.IsOn = settings.YouTubeAlwaysShowCaptions;
            SettingsCaptionLangCombo.SelectedItem = YouTubeViewModel.AvailableCaptionLanguages.FirstOrDefault(l =>
                string.Equals(l.Code, settings.YouTubePreferredCaptionLang, StringComparison.OrdinalIgnoreCase))
                ?? YouTubeViewModel.AvailableCaptionLanguages[0];
            SettingsWriteScopeToggle.IsOn = settings.YouTubeEnableWriteScope;
            SettingsClientIdBox.Text = settings.YouTubeUserClientId ?? string.Empty;
            SyncLocalDataSummary();
        }
        finally
        {
            _isSyncingSettings = false;
        }
    }

    private void ShowSettingsStatus(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        SettingsStatusInfoBar.Severity = severity;
        SettingsStatusInfoBar.Message = message;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            SettingsStatusInfoBar,
            severity is InfoBarSeverity.Error or InfoBarSeverity.Warning
                ? Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive
                : Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        SettingsStatusInfoBar.IsOpen = true;
    }

    private void UpdateErrorCard()
    {
        bool isWatchError = _viewModel.HasError && _viewModel.ActiveView == YouTubeNativeViewKind.Watch;
        if (_isPlayerFullScreen)
        {
            _wasInfoBarOpenBeforeFullscreen = isWatchError || _viewModel.HasHandoffNotice;
        }
        else if (isWatchError)
        {
            YouTubeInfoBar.Severity = InfoBarSeverity.Error;
            YouTubeInfoBar.Message = _viewModel.ErrorMessage;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
                YouTubeInfoBar,
                Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
            YouTubeInfoBar.IsOpen = true;
        }
        else if (_viewModel.HasHandoffNotice)
        {
            YouTubeInfoBar.Severity = InfoBarSeverity.Informational;
            YouTubeInfoBar.Message = _viewModel.HandoffNotice;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
                YouTubeInfoBar,
                Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            YouTubeInfoBar.IsOpen = true;
        }
        else if (YouTubeInfoBar.IsOpen || YouTubeInfoBar.Severity == InfoBarSeverity.Error)
        {
            YouTubeInfoBar.IsOpen = false;
            YouTubeInfoBar.Severity = InfoBarSeverity.Informational;
        }

        bool show = _viewModel.HasError && _viewModel.ActiveView is not YouTubeNativeViewKind.Settings and not YouTubeNativeViewKind.Watch;
        NativeErrorCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NativeErrorText.Text = _viewModel.ErrorMessage;
    }

    private void OnOverlayFlyoutOpened(object? sender, object e)
    {
        Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
    }

    private void OnOverlayFlyoutClosed(object? sender, object e)
    {
        Controls.CompositionWebViewHost.NotifyOverlayStateChanged();
    }

    private void OnWatchScrollViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_viewModel.ActiveView != YouTubeNativeViewKind.Watch) return;
        bool occluded = IsPlayerScrolledOffTop();
        if (occluded != _lastScrolledOccluded)
        {
            _lastScrolledOccluded = occluded;
            WatchEmbedPlayer.SetOccluded(occluded);
        }
    }

    private bool IsPlayerScrolledOffTop() =>
        _pipWindow != null ||
        (WatchEmbedPlayer.ActualHeight > 0 &&
         WatchView.VerticalOffset > (WatchEmbedPlayer.ActualHeight - 16));

    public void SetFullscreenPresentation(bool isFullScreen)
    {
        _isPlayerFullScreen = isFullScreen;
        bool nativeWatchFullscreen = isFullScreen &&
            _viewModel.CurrentMode == YouTubeViewMode.Native &&
            _viewModel.ActiveView == YouTubeNativeViewKind.Watch;

        PageContent.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 48, 0, 0);
        YouTubeHeaderBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        if (isFullScreen)
        {
            if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
            {
                _focusBeforeFullscreen = new WeakReference<Control>(focused);
            }
            _wasInfoBarOpenBeforeFullscreen = YouTubeInfoBar.IsOpen;
            _suppressInfoBarClosed = true;
            YouTubeInfoBar.IsOpen = false;
            YouTubeInfoBar.Visibility = Visibility.Collapsed;
            _suppressInfoBarClosed = false;
        }
        else
        {
            YouTubeInfoBar.Visibility = Visibility.Visible;
            if (_wasInfoBarOpenBeforeFullscreen)
            {
                _wasInfoBarOpenBeforeFullscreen = false;
                UpdateErrorCard();
            }
            RestoreWeakFocus(ref _focusBeforeFullscreen);
        }
        WatchControlsStrip.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        WebRoot.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 12, 0, 0);

        if (nativeWatchFullscreen)
        {
            _isPlayerHeightUpdateQueued = false;
            NativeProgressBar.Visibility = Visibility.Collapsed;
            WatchView.Visibility = Visibility.Collapsed;
            NativeFullscreenPlayerHost.Visibility = Visibility.Visible;
            if (!ReferenceEquals(NativePlayerHost.Parent, NativeFullscreenPlayerHost))
            {
                if (NativePlayerHost.Parent is Panel prevParent)
                {
                    prevParent.Children.Remove(NativePlayerHost);
                }
                NativeFullscreenPlayerHost.Children.Add(NativePlayerHost);
            }
            NativePlayerHost.BorderThickness = new Thickness(0);
            NativePlayerHost.CornerRadius = new CornerRadius(0);
            NativePlayerHost.MinHeight = 0;
            NativePlayerHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            NativePlayerHost.VerticalAlignment = VerticalAlignment.Stretch;
            WatchEmbedPlayer.Height = double.NaN;
            WatchEmbedPlayer.HorizontalAlignment = HorizontalAlignment.Stretch;
            WatchEmbedPlayer.VerticalAlignment = VerticalAlignment.Stretch;
            WatchEmbedPlayer.SetCornerRadius(new CornerRadius(0));
            WatchEmbedPlayer.SetOccluded(false);
        }
        else
        {
            if (!ReferenceEquals(NativePlayerHost.Parent, WatchPlayerHostSlot))
            {
                if (NativePlayerHost.Parent is Panel prevParent)
                {
                    prevParent.Children.Remove(NativePlayerHost);
                }
                WatchPlayerHostSlot.Children.Add(NativePlayerHost);
            }
            NativeFullscreenPlayerHost.Visibility = Visibility.Collapsed;
            NativePlayerHost.BorderThickness = new Thickness(1);
            NativePlayerHost.CornerRadius = isFullScreen ? new CornerRadius(0) : new CornerRadius(14);
            NativePlayerHost.MinHeight = 320;
            WatchEmbedPlayer.SetCornerRadius(isFullScreen ? new CornerRadius(0) : new CornerRadius(13));
            if (!_isDisposed && _viewModel.CurrentMode == YouTubeViewMode.Native)
            {
                WatchView.Visibility = _viewModel.ActiveView == YouTubeNativeViewKind.Watch ? Visibility.Visible : Visibility.Collapsed;
                if (_viewModel.ActiveView == YouTubeNativeViewKind.Watch)
                {
                    QueueWatchPlayerHeightUpdate(force: true);
                }
            }
        }
    }

    private static void AnimateThumb(ref Storyboard? activeStoryboard, TranslateTransform transform, Border thumb, FrameworkElement target, FrameworkElement track, bool animate)
    {
        if (target.ActualWidth < 1 || track.ActualWidth < 1) return;
        Windows.Foundation.Point pt;
        try
        {
            pt = target.TransformToVisual(track).TransformPoint(new Windows.Foundation.Point(0, 0));
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return;
        }

        double currentX = transform.X;
        activeStoryboard?.Stop();
        transform.X = currentX;
        thumb.Width = target.ActualWidth;
        bool reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !s_uiSettings.AnimationsEnabled;
        if (!animate || reduceMotion)
        {
            transform.X = pt.X;
            activeStoryboard = null;
            return;
        }

        var anim = new DoubleAnimation
        {
            From = currentX,
            To = pt.X,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var sb = new Storyboard();
        Storyboard.SetTarget(anim, transform);
        Storyboard.SetTargetProperty(anim, "X");
        sb.Children.Add(anim);
        activeStoryboard = sb;
        sb.Begin();
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isDisposed || !IsLoaded) return;
        if (_viewModel.ActiveView == YouTubeNativeViewKind.Shorts && e.NewSize.Height > 0)
        {
            double chromeH = PageContent.Margin.Top + YouTubeHeaderBar.ActualHeight + (YouTubeInfoBar.IsOpen ? YouTubeInfoBar.ActualHeight + 12.0 : 0.0);
            _shortsPanel.AdjustHeight(Math.Max(220.0, e.NewSize.Height - chromeH));
        }
        else if (_viewModel.ActiveView == YouTubeNativeViewKind.Watch)
        {
            QueueWatchPlayerHeightUpdate(force: false);
        }
    }

    private void OnSubNavPillTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateSubNavPillThumb(animate: false);
    private void OnModePillTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateModePillThumb(animate: false);
    private void OnNativePlayerHostSizeChanged(object sender, SizeChangedEventArgs e) => QueueWatchPlayerHeightUpdate(force: false);

    private void QueueWatchPlayerHeightUpdate(bool force)
    {
        if (_isDisposed || !IsLoaded || _isPlayerFullScreen || _viewModel.ActiveView != YouTubeNativeViewKind.Watch || _isPlayerHeightUpdateQueued)
        {
            return;
        }

        _isPlayerHeightUpdateQueued = true;
        // Defer past active layout/SizeChanged passes so navigation teardown or scrollbar changes cannot trigger LayoutCycleException.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _isPlayerHeightUpdateQueued = false;
            UpdateWatchPlayerHeight(force: force);
        });
    }

    private void UpdateWatchPlayerHeight(double? widthOverride = null, bool force = false)
    {
        if (_isUpdatingPlayerHeight || _isDisposed || !IsLoaded || _isPlayerFullScreen ||
            _viewModel.ActiveView != YouTubeNativeViewKind.Watch ||
            WatchView.Visibility != Visibility.Visible)
        {
            return;
        }

        double w = widthOverride ?? (NativePlayerHost.ActualWidth > 100
            ? NativePlayerHost.ActualWidth
            : (_viewModel.IsTheaterMode ? WatchContentStack.ActualWidth - 32 : WatchContentStack.ActualWidth - 420));
        if (w <= 100) return;

        // Ignore small scrollbar-width jitter (< 20 DIPs) to prevent ScrollViewer height/width oscillation.
        if (!force && _lastAppliedPlayerWidth > 0 && Math.Abs(w - _lastAppliedPlayerWidth) < 20.0)
        {
            return;
        }

        double maxCap = _viewModel.IsTheaterMode ? 760 : 620;
        double viewportCap = ActualHeight > 400
            ? Math.Max(340, ActualHeight - (_viewModel.IsTheaterMode ? 190 : 230))
            : maxCap;
        double targetH = Math.Clamp(w * 9.0 / 16.0, 320, Math.Min(maxCap, viewportCap));
        targetH = Math.Round(targetH / 2.0) * 2.0;

        _lastAppliedPlayerWidth = w;
        if (double.IsNaN(WatchEmbedPlayer.Height) || Math.Abs(WatchEmbedPlayer.Height - targetH) > 2.0)
        {
            _isUpdatingPlayerHeight = true;
            try
            {
                WatchEmbedPlayer.Height = targetH;
            }
            finally
            {
                _isUpdatingPlayerHeight = false;
            }
        }
    }

    private async void OnBrandHomeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.LoadHomeAsync(false, "0"); if (!_isDisposed) SyncCategoryChips(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnNavHomeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.LoadHomeAsync(false); if (!_isDisposed) SyncCategoryChips(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnNavShortsClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.OpenShortsAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnNavSubscriptionsClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.OpenSubscriptionsAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnNavYouClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.OpenLibraryAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private void SetSearchBoxOpen(bool open)
    {
        Visibility next = open ? Visibility.Visible : Visibility.Collapsed;
        bool changed = YouTubeSearchHost.Visibility != next || SearchFiltersBtn.Visibility != next;
        YouTubeSearchHost.Visibility = next;
        SearchFiltersBtn.Visibility = next;
        if (changed)
        {
            NativeCenterControls.InvalidateMeasure();
            NativeCenterControls.InvalidateArrange();
        }
    }

    private void OnNavSearchTabClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ActiveView = YouTubeNativeViewKind.Search;
        SetSearchBoxOpen(true);
        SyncActiveViewUi();
        NativeCenterControls.UpdateLayout();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!_isDisposed && YouTubeSearchHost.Visibility == Visibility.Visible)
            {
                YouTubeSearchBox.Focus(FocusState.Programmatic);
            }
        });
    }

    private void OnModeNativeClick(object sender, RoutedEventArgs e) => _viewModel.SetMode(YouTubeViewMode.Native);
    private void OnModeWebClick(object sender, RoutedEventArgs e) => _viewModel.SetMode(YouTubeViewMode.Web);
    private void OnEmbedOpenInWebRequested(object? sender, EventArgs e) => _viewModel.SetMode(YouTubeViewMode.Web);
    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
        {
            _focusBeforeSettings = new WeakReference<Control>(focused);
        }
        AccountFlyout.Hide();
        _viewModel.OpenSettings();
        SyncSettingsControls();
    }
    private void OnSettingsBackClick(object sender, RoutedEventArgs e)
    {
        GoBack();
        RestoreWeakFocus(ref _focusBeforeSettings);
    }
    private void OnInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (_suppressInfoBarClosed) return;
        if (sender.Severity == InfoBarSeverity.Error)
        {
            _viewModel.HasError = false;
            _viewModel.ErrorMessage = string.Empty;
            sender.Severity = InfoBarSeverity.Informational;
        }
        _viewModel.HasHandoffNotice = false;
    }

    private void RestoreWeakFocus(ref WeakReference<Control>? weakRef)
    {
        if (weakRef != null && weakRef.TryGetTarget(out Control? target))
        {
            weakRef = null;
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { if (!_isDisposed && target.IsLoaded) target.Focus(FocusState.Programmatic); }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            });
        }
    }

    private void OnPillTrackKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is Panel panel)
        {
            HandleHorizontalFocusNav(panel, e);
        }
    }

    private void OnChipStripKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is Panel panel)
        {
            HandleHorizontalFocusNav(panel, e);
        }
    }

    private static void HandleHorizontalFocusNav(Panel panel, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End)) return;
        var items = panel.Children.OfType<Control>().Where(c => c.Visibility == Visibility.Visible && c.IsEnabled).ToList();
        if (items.Count == 0) return;
        int current = items.FindIndex(c => c.FocusState != FocusState.Unfocused);
        if (current < 0) current = 0;
        int next = e.Key switch
        {
            VirtualKey.Left => (current - 1 + items.Count) % items.Count,
            VirtualKey.Right => (current + 1) % items.Count,
            VirtualKey.Home => 0,
            VirtualKey.End => items.Count - 1,
            _ => current
        };
        if (next != current || e.Key is VirtualKey.Home or VirtualKey.End)
        {
            items[next].Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }
    private void OnWebViewContainerSizeChanged(object sender, SizeChangedEventArgs e) => _webHost?.InvalidateWebViewLayout();
    private void OnWebRetryClick(object sender, RoutedEventArgs e) => _webHost?.Retry();

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshActiveViewAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async Task RefreshActiveViewAsync()
    {
        switch (_viewModel.ActiveView)
        {
            case YouTubeNativeViewKind.Search when !string.IsNullOrWhiteSpace(_viewModel.SearchQuery):
                await _viewModel.RunSearchAsync(_viewModel.SearchQuery, pushHistory: false);
                break;
            case YouTubeNativeViewKind.Subscriptions:
                await _viewModel.OpenSubscriptionsAsync();
                break;
            case YouTubeNativeViewKind.You:
                await _viewModel.OpenLibraryAsync();
                break;
            case YouTubeNativeViewKind.Shorts:
                await _viewModel.OpenShortsAsync();
                break;
            case YouTubeNativeViewKind.Channel when _viewModel.CurrentChannel != null:
                await _viewModel.OpenChannelAsync(_viewModel.CurrentChannel.Id);
                break;
            case YouTubeNativeViewKind.Playlist when _viewModel.CurrentPlaylist != null:
                await _viewModel.OpenPlaylistAsync(_viewModel.CurrentPlaylist.Id);
                break;
            case YouTubeNativeViewKind.Watch when _viewModel.CurrentWatchVideo != null:
                await _viewModel.OpenVideoAsync(_viewModel.CurrentWatchVideo.Id, playlistId: _viewModel.CurrentWatchVideo.PlaylistId, startSeconds: _viewModel.CurrentWatchStartSeconds);
                break;
            default:
                await _viewModel.LoadHomeAsync(forceRefresh: true);
                break;
        }
    }

    private async void OnCategoryChipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is ToggleButton b && b.Tag is string catId)
            {
                await _viewModel.LoadHomeAsync(false, catId);
                if (!_isDisposed) SyncCategoryChips();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnVideoCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button b)
            {
                string? videoId = b.Tag as string ?? (b.Tag as YouTubeVideoItem)?.Id;
                if (!string.IsNullOrWhiteSpace(videoId))
                {
                    await _viewModel.OpenVideoAsync(videoId);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnContinueWatchingCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button b && b.Tag is YouTubeWatchHistoryEntry entry && !string.IsNullOrWhiteSpace(entry.VideoId))
            {
                await _viewModel.OpenVideoAsync(entry.VideoId, startSeconds: entry.ResumeSeconds);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSearchResultClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button b && b.Tag is YouTubeSearchResultItem item)
            {
                if (item.Video != null) await _viewModel.OpenVideoAsync(item.Video.Id);
                else if (item.Channel != null) await _viewModel.OpenChannelAsync(item.Channel.Id);
                else if (item.Playlist != null) await _viewModel.OpenPlaylistAsync(item.Playlist.Id);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnHomeVideoCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not Button { Tag: YouTubeVideoItem video } btn) return;
        args.Handled = true;
        _contextMenuVideo = video;
        MenuFlyout menu = EnsureSharedCardContextMenu();
        if (args.TryGetPosition(btn, out Windows.Foundation.Point pt))
        {
            menu.ShowAt(btn, pt);
        }
        else
        {
            menu.ShowAt(btn);
        }
    }

    private MenuFlyout EnsureSharedCardContextMenu()
    {
        if (_sharedCardContextMenu != null) return _sharedCardContextMenu;
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = Resources.TryGetValue("CinematicMenuFlyoutPresenterStyle", out object? stObj) && stObj is Style st ? st : null
        };
        FlyoutHelper.SetLumenTintColor(menu, Windows.UI.Color.FromArgb(179, 255, 0, 0));
        FlyoutHelper.SetFollowBackdrop(menu, true);
        var wl = new MenuFlyoutItem { Text = "Save to Watch Later" };
        wl.Click += (_, _) => { if (_contextMenuVideo != null) _viewModel.ToggleLocalWatchLater(_contextMenuVideo); };
        var ch = new MenuFlyoutItem { Text = "Go to Channel" };
        ch.Click += async (_, _) =>
        {
            try { if (_contextMenuVideo != null && !string.IsNullOrWhiteSpace(_contextMenuVideo.ChannelId)) await _viewModel.OpenChannelAsync(_contextMenuVideo.ChannelId); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        };
        var openExt = new MenuFlyoutItem { Text = "Open on YouTube" };
        openExt.Click += (_, _) =>
        {
            if (_contextMenuVideo != null &&
                Uri.TryCreate(_contextMenuVideo.WatchUrl, UriKind.Absolute, out Uri? uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                _ = Launcher.LaunchUriAsync(uri);
            }
        };
        var hide = new MenuFlyoutItem { Text = "Not interested (hide locally)" };
        hide.Click += (_, _) => { if (_contextMenuVideo != null) _viewModel.HideVideo(_contextMenuVideo); };
        menu.Items.Add(wl);
        menu.Items.Add(ch);
        menu.Items.Add(openExt);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(hide);
        _sharedCardContextMenu = menu;
        return menu;
    }

    private void OnCardWatchLaterClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem m && m.Tag is YouTubeVideoItem v) _viewModel.ToggleLocalWatchLater(v);
    }

    private async void OnCardChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is MenuFlyoutItem m && m.Tag is string cid && !string.IsNullOrWhiteSpace(cid))
            {
                await _viewModel.OpenChannelAsync(cid);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnCardHideClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem m && m.Tag is YouTubeVideoItem v) _viewModel.HideVideo(v);
    }

    private void OnCardOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem m && m.Tag is string url &&
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            _viewModel.UpdateSearchSuggestions(sender.Text);
        }
    }

    private async void OnSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        try
        {
            if (args.SelectedItem is YouTubeSearchSuggestion s)
            {
                if (s.IsChannel && !string.IsNullOrWhiteSpace(s.ChannelId))
                {
                    sender.IsSuggestionListOpen = false;
                    await _viewModel.OpenChannelAsync(s.ChannelId);
                }
                else
                {
                    sender.Text = s.Query;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try
        {
            if (args.ChosenSuggestion is YouTubeSearchSuggestion s)
            {
                if (s.IsChannel && !string.IsNullOrWhiteSpace(s.ChannelId))
                {
                    await _viewModel.OpenChannelAsync(s.ChannelId);
                    return;
                }
                if (!string.IsNullOrWhiteSpace(s.Query))
                {
                    sender.Text = s.Query;
                    await _viewModel.RunSearchAsync(s.Query);
                    return;
                }
            }

            string q = !string.IsNullOrWhiteSpace(args.QueryText) ? args.QueryText : sender.Text;
            await _viewModel.RunSearchAsync(q);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnSearchBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && YouTubeSearchBox.IsSuggestionListOpen)
        {
            YouTubeSearchBox.IsSuggestionListOpen = false;
            e.Handled = true;
        }
    }

    private void OnSearchFilterChanged(object sender, SelectionChangedEventArgs e) => UpdateSearchFilter();
    private void OnSearchFilterToggled(object sender, RoutedEventArgs e) => UpdateSearchFilter();

    private void SyncLocalDataSummary()
    {
        int hidden = _viewModel.HiddenVideosCount;
        SettingsLocalDataSummary.Text = $"{_viewModel.LocalHistory.Count} history · {_viewModel.LocalWatchLater.Count} Watch Later · {hidden} hidden";
        SettingsUnhideBtn.IsEnabled = hidden > 0;
    }

    private async void OnSettingsUnhideClick(object sender, RoutedEventArgs e)
    {
        try
        {
            int cleared = _viewModel.ClearHiddenVideos();
            SyncLocalDataSummary();
            if (cleared > 0)
            {
                ShowSettingsStatus($"Restored {cleared} hidden {(cleared == 1 ? "video" : "videos")} — refreshing Home feed.");
                await _viewModel.LoadHomeAsync(forceRefresh: true);
            }
            else
            {
                ShowSettingsStatus("No hidden videos to restore.", InfoBarSeverity.Informational);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void UpdateSearchFilter()
    {
        if (FilterTypeCombo == null || FilterOrderCombo == null || FilterDurationCombo == null || FilterDateCombo == null ||
            FilterLiveToggle == null || FilterHdToggle == null || FilterCaptionsToggle == null) return;
        _viewModel.SearchFilter = new YouTubeSearchFilter(
            (YouTubeSearchType)Math.Max(0, FilterTypeCombo.SelectedIndex),
            (YouTubeSearchOrder)Math.Max(0, FilterOrderCombo.SelectedIndex),
            (YouTubeSearchDuration)Math.Max(0, FilterDurationCombo.SelectedIndex),
            (YouTubeSearchUploadDate)Math.Max(0, FilterDateCombo.SelectedIndex),
            FilterLiveToggle.IsOn,
            FilterHdToggle.IsOn,
            FilterCaptionsToggle.IsOn);
    }

    private async void OnLoadMoreHomeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.LoadMoreHomeAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnLoadMoreSearchClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.LoadMoreSearchAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnWatchChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.CurrentWatchVideo != null)
            {
                await _viewModel.OpenChannelAsync(_viewModel.CurrentWatchVideo.ChannelId);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnWatchSubscribeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.ToggleSubscribeCurrentWatchAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private void SyncGuideRailUi()
    {
        bool hasSubs = _viewModel.SubscriptionChannels.Count > 0;
        GuideSubsScroll.Visibility = hasSubs ? Visibility.Visible : Visibility.Collapsed;
        GuidePillDivider.Visibility = hasSubs ? Visibility.Visible : Visibility.Collapsed;
        GuideEmptyLabel.Visibility = hasSubs ? Visibility.Collapsed : Visibility.Visible;
        GuideToggleInner.Spacing = hasSubs ? 0 : 6;
        GuideToggleBtn.Padding = hasSubs ? new Thickness(5, 0, 5, 0) : new Thickness(7, 0, 7, 0);
        GuideSubsDivider.Visibility = hasSubs ? Visibility.Visible : Visibility.Collapsed;
        GuideSubsHeader.Visibility = hasSubs ? Visibility.Visible : Visibility.Collapsed;
        GuideLikedBtn.Visibility = _viewModel.IsSignedIn ? Visibility.Visible : Visibility.Collapsed;

        ClearDynamicButtonPanel(GuideSubsList, OnGuideChannelClick);
        ClearDynamicButtonPanel(GuideFlyoutSubsList, OnGuideChannelClick);
        foreach (YouTubeChannelItem ch in _viewModel.SubscriptionChannels.Take(16))
        {
            var guideAvatar = TwitchDecodedImageConverter.SharedYouTube.GetOrCreate(ch.AvatarUrl, 40, 0);

            // Compact circular avatar chip inside the top header Guide pill (matches AccountChipBtn 20px avatar with 32px hit target)
            if (GuideSubsList.Children.Count < 8)
            {
                var chipAvatar = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Background = (Brush)Resources["YouTubeSoftBadgeFillBrush"]
                };
                if (guideAvatar != null)
                {
                    chipAvatar.Child = new Image { Source = guideAvatar, Stretch = Stretch.UniformToFill };
                }
                var chipBtn = new Button
                {
                    Content = chipAvatar,
                    Tag = ch.Id,
                    Style = (Style)Resources["YouTubeRailButtonStyle"],
                    Width = 32,
                    Height = 32,
                    MinWidth = 32,
                    MinHeight = 32,
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    CornerRadius = new CornerRadius(6)
                };
                ToolTipService.SetToolTip(chipBtn, ch.Title);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chipBtn, string.IsNullOrWhiteSpace(ch.Title) ? "Subscribed channel" : ch.Title);
                chipBtn.Click += OnGuideChannelClick;
                GuideSubsList.Children.Add(chipBtn);
            }

            // Full vertical row inside the Guide flyout
            var rowAvatar = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = (Brush)Resources["YouTubeSoftBadgeFillBrush"]
            };
            if (guideAvatar != null)
            {
                rowAvatar.Child = new Image { Source = guideAvatar, Stretch = Stretch.UniformToFill };
            }
            var rowInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            rowInner.Children.Add(rowAvatar);
            rowInner.Children.Add(new TextBlock
            {
                Text = ch.Title,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var rowBtn = new Button
            {
                Content = rowInner,
                Tag = ch.Id,
                Style = (Style)Resources["YouTubeRailButtonStyle"],
                Height = 36,
                Padding = new Thickness(6, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(10)
            };
            ToolTipService.SetToolTip(rowBtn, ch.Title);
            rowBtn.Click += OnGuideChannelClick;
            GuideFlyoutSubsList.Children.Add(rowBtn);
        }
    }

    private async void OnGuideLibraryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            GuideFlyout.Hide();
            await _viewModel.OpenLibraryAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnGuideLikedVideosClick(object sender, RoutedEventArgs e)
    {
        try
        {
            GuideFlyout.Hide();
            await _viewModel.OpenPlaylistAsync("LL");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnGuideChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button b && b.Tag is string cid && !string.IsNullOrWhiteSpace(cid))
            {
                GuideFlyout.Hide();
                await _viewModel.OpenChannelAsync(cid);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnWatchLikeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.ToggleLikeAsync("like"); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnWatchDislikeClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.ToggleLikeAsync("dislike"); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private void OnWatchSaveLocalClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentWatchVideo != null) _viewModel.ToggleLocalWatchLater(_viewModel.CurrentWatchVideo);
    }
    private void OnWatchTheaterClick(object sender, RoutedEventArgs e) => _viewModel.IsTheaterMode = !_viewModel.IsTheaterMode;
    private async void OnWatchPipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            YouTubeVideoItem? v = _viewModel.CurrentWatchVideo;
            if (v == null || !v.IsEmbeddable) return;
            if (_isPlayerFullScreen)
            {
                SetFullscreenPresentation(false);
                App.MainWindowInstance?.SetFullScreenMode(false);
            }
            int gen = System.Threading.Volatile.Read(ref _watchLoadGeneration);
            double? cur = await WatchEmbedPlayer.TryGetCurrentTimeSecondsAsync();
            if (_isDisposed || gen != System.Threading.Volatile.Read(ref _watchLoadGeneration) ||
                _viewModel.ActiveView != YouTubeNativeViewKind.Watch || _viewModel.CurrentMode != YouTubeViewMode.Native ||
                !string.Equals(_viewModel.CurrentWatchVideo?.Id, v.Id, StringComparison.Ordinal))
            {
                return;
            }
            int start = cur.HasValue ? (int)Math.Floor(cur.Value) : _viewModel.CurrentWatchStartSeconds;

            // Release main WebView2 while PiP runs so only one YouTube player instance is active.
            if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
            {
                _focusBeforePip = new WeakReference<Control>(focused);
            }
            _loadedWatchKey = null;
            WatchEmbedPlayer.SetOccluded(true);
            WatchEmbedPlayer.DisposePlayer();
            WatchEmbedPlayer.Visibility = Visibility.Collapsed;
            WatchPipPlaceholder.Visibility = Visibility.Visible;

            CloseActivePipWindow();
            _pipWindow = null;

            var pip = new YouTubePipWindow(
                v.Id,
                v.Title,
                start,
                StreamingWebViewHelper.IsDarkTheme(),
                ccForce: _viewModel.AlwaysShowCaptions,
                ccLang: _viewModel.PreferredCaptionLang,
                playbackRate: WatchEmbedPlayer.CurrentPlaybackRate > 0 ? WatchEmbedPlayer.CurrentPlaybackRate : _viewModel.DefaultPlaybackRate,
                playlistId: v.PlaylistId);
            _pipWindow = pip;
            s_activePipWindow = pip;
            pip.PipClosed += async (_, resumeSec) =>
            {
                try
                {
                    if (ReferenceEquals(s_activePipWindow, pip)) s_activePipWindow = null;
                    if (!ReferenceEquals(_pipWindow, pip)) return;
                    double restoreRate = pip.LastPlaybackRate > 0 ? pip.LastPlaybackRate : _viewModel.DefaultPlaybackRate;
                    _pipWindow = null;
                    if (_isDisposed) return;
                    WatchPipPlaceholder.Visibility = Visibility.Collapsed;
                    WatchEmbedPlayer.Visibility = Visibility.Visible;
                    RestoreWeakFocus(ref _focusBeforePip);
                    if (_viewModel.CurrentMode == YouTubeViewMode.Native &&
                        _viewModel.ActiveView == YouTubeNativeViewKind.Watch &&
                        _viewModel.CurrentWatchVideo?.Id == v.Id)
                    {
                        _loadedWatchKey = (v.Id, v.PlaylistId, resumeSec, _viewModel.AlwaysShowCaptions, _viewModel.PreferredCaptionLang, restoreRate);
                        WatchEmbedPlayer.ResetForReuse();
                        WatchEmbedPlayer.SetOccluded(IsPlayerScrolledOffTop());
                        await WatchEmbedPlayer.LoadVideoAsync(
                            v.Id,
                            v.PlaylistId,
                            resumeSec,
                            loop: false,
                            isDark: StreamingWebViewHelper.IsDarkTheme(),
                            ccForce: _viewModel.AlwaysShowCaptions,
                            ccLang: _viewModel.PreferredCaptionLang,
                            playbackRate: restoreRate);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            };
            pip.Activate();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnReturnFromPipClick(object sender, RoutedEventArgs e)
    {
        if (_pipWindow != null)
        {
            try { _pipWindow.Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }
    private void OnWatchOpenExternalClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.CurrentWatchVideo != null &&
            Uri.TryCreate(_viewModel.CurrentWatchVideo.WatchUrl, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _ = Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnToggleDescriptionClick(object sender, RoutedEventArgs e)
    {
        _descriptionExpanded = !_descriptionExpanded;
        string desc = WatchDescriptionText.Text ?? string.Empty;
        ApplyDescriptionExpansionUi(desc);
    }

    private void ApplyDescriptionExpansionUi(string desc)
    {
        if (!_descriptionExpanded)
        {
            WatchDescriptionText.MaxLines = 4;
            WatchDescriptionText.Visibility = Visibility.Visible;
            WatchDescriptionRich.Visibility = Visibility.Collapsed;
            ToggleDescriptionBtn.Content = "Show more";
            return;
        }

        WatchDescriptionText.Visibility = Visibility.Collapsed;
        WatchDescriptionRich.Visibility = Visibility.Visible;
        WatchDescriptionRich.Blocks.Clear();
        var para = new Paragraph();
        int lastIdx = 0;
        foreach (Match m in s_timestampRegex.Matches(desc))
        {
            if (m.Index > lastIdx)
            {
                para.Inlines.Add(new Run { Text = desc.Substring(lastIdx, m.Index - lastIdx) });
            }
            int hours = m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out int h) ? h : 0;
            int mins = int.TryParse(m.Groups[2].Value, out int mn) ? mn : 0;
            int secs = int.TryParse(m.Groups[3].Value, out int sc) ? sc : 0;
            int totalSec = hours * 3600 + mins * 60 + secs;
            var link = new Hyperlink { Foreground = (Brush)Resources["YouTubeBrandBrush"] };
            link.Inlines.Add(new Run { Text = m.Value });
            link.Click += async (_, _) =>
            {
                try { await WatchEmbedPlayer.SeekToAsync(totalSec); }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            };
            para.Inlines.Add(link);
            lastIdx = m.Index + m.Length;
        }
        if (lastIdx < desc.Length)
        {
            para.Inlines.Add(new Run { Text = desc.Substring(lastIdx) });
        }
        WatchDescriptionRich.Blocks.Add(para);
        ToggleDescriptionBtn.Content = "Show less";
    }

    private void SyncSideTabChecks(ToggleButton active)
    {
        SideUpNextBtn.IsChecked = ReferenceEquals(active, SideUpNextBtn);
        SideChaptersBtn.IsChecked = ReferenceEquals(active, SideChaptersBtn);
        SideLiveChatBtn.IsChecked = ReferenceEquals(active, SideLiveChatBtn);
    }

    private void OnSideUpNextClick(object sender, RoutedEventArgs e)
    {
        SyncSideTabChecks(SideUpNextBtn);
        SideUpNextScroll.Visibility = Visibility.Visible;
        SideChaptersScroll.Visibility = Visibility.Collapsed;
        LiveChatSlotHost.Visibility = Visibility.Collapsed;
        _ = _viewModel.StopLiveChatAsync();
    }

    private void OnSideChaptersClick(object sender, RoutedEventArgs e)
    {
        SyncSideTabChecks(SideChaptersBtn);
        SideUpNextScroll.Visibility = Visibility.Collapsed;
        SideChaptersScroll.Visibility = Visibility.Visible;
        LiveChatSlotHost.Visibility = Visibility.Collapsed;
        HighlightActiveChapters();
        _ = _viewModel.StopLiveChatAsync();
    }

    private void OnChapterElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is Button btn)
        {
            ApplyChapterButtonHighlight(btn, args.Index == _viewModel.ActiveChapterIndex);
        }
    }

    private void HighlightActiveChapters()
    {
        int active = _viewModel.ActiveChapterIndex;
        for (int i = 0; i < _viewModel.WatchChapters.Count; i++)
        {
            if (ChaptersRepeater.TryGetElement(i) is Button btn)
            {
                ApplyChapterButtonHighlight(btn, i == active);
            }
        }
    }

    private void ApplyChapterButtonHighlight(Button btn, bool isActive)
    {
        btn.Background = (Brush)Resources[isActive ? "YouTubeSoftBadgeFillBrush" : "YouTubeCardSurfaceBrush"];
        btn.BorderBrush = (Brush)Resources[isActive ? "YouTubeBrandBrush" : "YouTubeSurfaceBorderBrush"];
    }

    private async void OnSideLiveChatClick(object sender, RoutedEventArgs e)
    {
        try
        {
            SyncSideTabChecks(SideLiveChatBtn);
            SideUpNextScroll.Visibility = Visibility.Collapsed;
            SideChaptersScroll.Visibility = Visibility.Collapsed;
            LiveChatSlotHost.Visibility = Visibility.Visible;
            await _viewModel.StartLiveChatIfAvailableAsync();
            if (!_isDisposed) _liveChatPanel.SyncState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnChapterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button b && b.Tag is int sec)
            {
                await WatchEmbedPlayer.SeekToAsync(sec);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnEmbedFullscreenChanged(object? sender, bool isFull)
    {
        SetFullscreenPresentation(isFull);
        App.MainWindowInstance?.SetFullScreenMode(isFull);
    }

    private void OnEmbedPlaybackTimeUpdated(object? sender, (double CurrentSeconds, double DurationSeconds) t) =>
        _viewModel.UpdateWatchPlaybackTime(t.CurrentSeconds, t.DurationSeconds);

    private async void OnEmbedPlaybackStateChanged(object? sender, string state)
    {
        try
        {
            if (_isDisposed) return;
            if (string.Equals(state, "ended", StringComparison.OrdinalIgnoreCase))
            {
                if (_sleepAtEndOfVideo)
                {
                    CancelSleepTimer();
                    return;
                }
                await _viewModel.AutoAdvanceUpNextAsync();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void SyncWatchControlStripUi()
    {
        _isSyncingWatchControls = true;
        try
        {
            double vol = WatchEmbedPlayer.CurrentVolume;
            bool muted = WatchEmbedPlayer.CurrentMuted || vol <= 0.1;
            WatchVolumeSlider.Value = WatchEmbedPlayer.CurrentMuted ? 0 : vol;
            WatchMuteIcon.Glyph = muted ? "\uE74F" : (vol < 45 ? "\uE993" : "\uE767");

            double rate = WatchEmbedPlayer.CurrentPlaybackRate > 0 ? WatchEmbedPlayer.CurrentPlaybackRate : _viewModel.DefaultPlaybackRate;
            SyncSpeedSelectionUi(rate);

            WatchQualityText.Text = YouTubeUrlHelper.FormatQualityLabel(WatchEmbedPlayer.CurrentQuality);
        }
        finally
        {
            _isSyncingWatchControls = false;
        }
    }

    private void SyncSpeedSelectionUi(double rate)
    {
        WatchSpeedLabel.Text = Math.Abs(rate - 1.0) < 0.01 ? "1×" : $"{rate:0.##}×";
        foreach (MenuFlyoutItemBase item in WatchSpeedFlyout.Items)
        {
            if (item is RadioMenuFlyoutItem radio &&
                radio.Tag is string s &&
                double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double itemRate))
            {
                radio.IsChecked = Math.Abs(itemRate - rate) < 0.01;
            }
        }
    }

    private void OnEmbedQualityChanged(object? sender, (string Quality, string[] AvailableLevels) e)
    {
        string label = YouTubeUrlHelper.FormatQualityLabel(e.Quality);
        WatchQualityText.Text = label;
        string available = e.AvailableLevels.Length > 0
            ? string.Join(", ", e.AvailableLevels.Select(YouTubeUrlHelper.FormatQualityLabel).Distinct())
            : "Adaptive";
        ToolTipService.SetToolTip(
            WatchQualityPill,
            $"Active: {label}\nAvailable: {available}\nAdaptive bitrate is controlled by YouTube — use the player gear menu to override.");
    }

    private void OnEmbedPlaybackRateChanged(object? sender, double rate)
    {
        _isSyncingWatchControls = true;
        try
        {
            SyncSpeedSelectionUi(rate);
        }
        finally
        {
            _isSyncingWatchControls = false;
        }
    }

    private void OnEmbedVolumeChanged(object? sender, (double Volume, bool IsMuted) e)
    {
        _isSyncingWatchControls = true;
        try
        {
            WatchVolumeSlider.Value = e.IsMuted ? 0 : e.Volume;
            WatchMuteIcon.Glyph = (e.IsMuted || e.Volume <= 0.1) ? "\uE74F" : (e.Volume < 45 ? "\uE993" : "\uE767");
        }
        finally
        {
            _isSyncingWatchControls = false;
        }
    }

    private async void OnWatchMuteClick(object sender, RoutedEventArgs e)
    {
        try { await WatchEmbedPlayer.ToggleMuteAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnWatchVolumeSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isSyncingWatchControls || !IsLoaded) return;
        WatchMuteIcon.Glyph = e.NewValue <= 0.1 ? "\uE74F" : (e.NewValue < 45 ? "\uE993" : "\uE767");
        _pendingVolumeValue = e.NewValue;
        if (_volumeThrottleTimer == null)
        {
            _volumeThrottleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _volumeThrottleTimer.Tick += OnVolumeThrottleTick;
        }
        if (!_volumeThrottleTimer.IsEnabled)
        {
            _volumeThrottleTimer.Start();
        }
    }

    private async void OnVolumeThrottleTick(object? sender, object e)
    {
        _volumeThrottleTimer?.Stop();
        if (!_pendingVolumeValue.HasValue || _isDisposed) return;
        double target = _pendingVolumeValue.Value;
        _pendingVolumeValue = null;
        try { await WatchEmbedPlayer.SetVolumeAsync(target); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSpeedMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioMenuFlyoutItem item &&
            item.Tag is string raw &&
            double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double rate))
        {
            SyncSpeedSelectionUi(rate);
            try { await WatchEmbedPlayer.SetPlaybackRateAsync(rate); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private void OnSleepTimerOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem item || item.Tag is not string tag) return;
        if (tag == "off")
        {
            CancelSleepTimer();
            return;
        }

        if (tag == "end")
        {
            _sleepTimer?.Stop();
            _sleepEndsAtUtc = null;
            _sleepAtEndOfVideo = true;
            UpdateSleepLabel();
            return;
        }

        if (int.TryParse(tag, out int minutes) && minutes > 0)
        {
            _sleepAtEndOfVideo = false;
            _sleepEndsAtUtc = DateTimeOffset.UtcNow.AddMinutes(minutes);
            if (_sleepTimer == null)
            {
                _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                _sleepTimer.Tick += OnSleepTimerTick;
            }
            _sleepTimer.Stop();
            _sleepTimer.Start();
            UpdateSleepLabel();
        }
    }

    private async void OnSleepTimerTick(object? sender, object e)
    {
        try
        {
            if (!_sleepEndsAtUtc.HasValue)
            {
                CancelSleepTimer();
                return;
            }

            if (DateTimeOffset.UtcNow >= _sleepEndsAtUtc.Value)
            {
                CancelSleepTimer();
                await WatchEmbedPlayer.PauseAsync();
                return;
            }

            UpdateSleepLabel();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void UpdateSleepLabel()
    {
        if (_sleepAtEndOfVideo)
        {
            WatchSleepLabel.Text = "End";
            WatchSleepBtn.Background = (Brush)Resources["YouTubeBrandBrush"];
            WatchSleepBtn.Foreground = WhiteFgBrush;
            return;
        }

        if (_sleepEndsAtUtc.HasValue)
        {
            int minsLeft = Math.Max(1, (int)Math.Ceiling((_sleepEndsAtUtc.Value - DateTimeOffset.UtcNow).TotalMinutes));
            WatchSleepLabel.Text = $"{minsLeft}m";
            WatchSleepBtn.Background = (Brush)Resources["YouTubeBrandBrush"];
            WatchSleepBtn.Foreground = WhiteFgBrush;
            return;
        }

        WatchSleepLabel.Text = "Sleep";
        WatchSleepBtn.Background = (Brush)Resources["YouTubeTrackSurfaceBrush"];
        WatchSleepBtn.Foreground = GetThemePrimaryForegroundBrush();
    }

    private void CancelSleepTimer()
    {
        _sleepTimer?.Stop();
        _sleepEndsAtUtc = null;
        _sleepAtEndOfVideo = false;
        UpdateSleepLabel();
    }

    private async void OnImportOAuthJsonClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            if (App.MainWindowInstance != null)
            {
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
            }
            StorageFile? file = await picker.PickSingleFileAsync();
            if (file == null) return;
            string json = await FileIO.ReadTextAsync(file);
            if (_viewModel.TryImportOAuthClientSecretsJson(json))
            {
                SyncSettingsControls();
                LumiereDiagnosticsLogger.Log("[YouTubeOAuth] Imported Google OAuth Desktop credentials JSON.");
                ShowSettingsStatus("Google OAuth Desktop credentials imported and saved to Credential Vault.");
            }
            else
            {
                string msg = json.Contains("\"web\"", StringComparison.OrdinalIgnoreCase) && !json.Contains("\"installed\"", StringComparison.OrdinalIgnoreCase)
                    ? "That JSON is a 'Web application' OAuth client. Create a 'Desktop app' OAuth client JSON in Google Cloud Console and import it instead."
                    : "Invalid Google Cloud Desktop OAuth JSON file (expected 'installed' object with client_id and client_secret).";
                LumiereDiagnosticsLogger.Log($"[YouTubeOAuth] Import rejected: {msg}");
                ShowSettingsStatus(msg, InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            LumiereDiagnosticsLogger.Log($"[YouTubeOAuth] Import failed: {ex.GetType().Name}: {ex.Message}");
            ShowSettingsStatus($"Failed to import JSON: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        try
        {
            AccountFlyout.Hide();
            if (_viewModel.IsSignedIn)
            {
                await _viewModel.SignOutSoftAsync();
            }
            else
            {
                bool ok = await _viewModel.SignInAsync(SettingsWriteScopeToggle.IsOn || _viewModel.EnableWriteScopePreference);
                if (!_isDisposed && ok && _viewModel.ActiveView == YouTubeNativeViewKind.Settings)
                {
                    ShowSettingsStatus($"Signed in via Google OAuth as {_viewModel.AccountDisplayName}.");
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSwitchGoogleAccountClick(object sender, RoutedEventArgs e)
    {
        try
        {
            AccountFlyout.Hide();
            bool ok = await _viewModel.SwitchGoogleAccountAsync(SettingsWriteScopeToggle.IsOn || _viewModel.EnableWriteScopePreference);
            if (_isDisposed) return;
            if (ok)
            {
                ShowSettingsStatus($"Signed in via Google OAuth as {_viewModel.AccountDisplayName}.");
            }
            else if (!string.IsNullOrWhiteSpace(_viewModel.AuthStatusText))
            {
                ShowSettingsStatus(_viewModel.AuthStatusText, InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnDisconnectWipeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (XamlRoot == null) return;
            var dlg = new ContentDialog
            {
                Title = "Disconnect & wipe YouTube data?",
                Content = "This signs you out and permanently removes your local YouTube watch history, Watch Later list, hidden videos, pinned channels, and saved API credentials.",
                PrimaryButtonText = "Disconnect & wipe",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            await _viewModel.DisconnectAndWipeAllDataAsync();
            if (_isDisposed) return;
            SyncSettingsControls();
            ShowSettingsStatus("Disconnected and deleted all local YouTube data.");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSettingsSignOutClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.SignOutSoftAsync();
            if (_isDisposed) return;
            SyncSettingsControls();
            ShowSettingsStatus("Signed out. Local Watch History, Watch Later, and API key were kept.");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnSettingsClearCacheClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearMemoryCache();
        TwitchDecodedImageConverter.SharedYouTube.ClearCache();
        ShowSettingsStatus("Cleared YouTube API and image cache.");
    }

    private async void OnSettingsClearHistoryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (XamlRoot == null) return;
            var dlg = new ContentDialog
            {
                Title = "Clear local YouTube history?",
                Content = "All local watch progress and resume timestamps will be deleted.",
                PrimaryButtonText = "Clear history",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            _viewModel.ClearLocalHistory();
            SyncLocalDataSummary();
            ShowSettingsStatus("Cleared local watch history.");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnSaveApiKeyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            bool hadText = !string.IsNullOrWhiteSpace(SettingsApiKeyBox.Password);
            _viewModel.SaveApiKey(SettingsApiKeyBox.Password);
            SettingsApiKeyBox.Password = string.Empty;
            ShowSettingsStatus(hadText ? "API key saved — refreshing Home feed." : "Removed custom API key — reverting to built-in proxy.");
            await _viewModel.LoadHomeAsync(forceRefresh: true);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnSaveOAuthCredsClick(object sender, RoutedEventArgs e)
    {
        bool hadSecret = !string.IsNullOrWhiteSpace(SettingsClientSecretBox.Password);
        _viewModel.SaveManualOAuthCredentials(SettingsClientIdBox.Text, SettingsClientSecretBox.Password);
        SettingsClientSecretBox.Password = string.Empty;
        ShowSettingsStatus(!hadSecret
            ? "Updated Client ID (existing Client Secret preserved in Credential Vault)."
            : "Google OAuth Desktop credentials saved to Credential Vault.");
    }

    private void OnSettingsDefaultModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded || SettingsDefaultModeCombo == null) return;
        YouTubeViewMode next = SettingsDefaultModeCombo.SelectedIndex == 1 ? YouTubeViewMode.Web : YouTubeViewMode.Native;
        if (AppServices.Settings?.Current != null)
        {
            AppServices.Settings.Current.YouTubePreferredMode = next;
            AppServices.Settings.Save();
        }
        ShowSettingsStatus($"Default mode set to {next} — applies next time you open YouTube.");
    }

    private void OnSettingsRegionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded) return;
        SaveCurrentPreferences();
    }

    private void OnSettingsDensityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded) return;
        SaveCurrentPreferences();
    }

    private void OnSettingsInstantToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded) return;
        SaveCurrentPreferences();
    }

    private void OnSettingsPlayerPrefChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded) return;
        SaveCurrentPreferences();
    }

    private void OnSettingsPlayerPrefToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingSettings || !IsLoaded) return;
        SaveCurrentPreferences();
    }

    private void OnSaveAllSettingsClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentPreferences();
        if (!string.IsNullOrWhiteSpace(SettingsApiKeyBox.Password))
        {
            _viewModel.SaveApiKey(SettingsApiKeyBox.Password);
        }
        if (!string.IsNullOrWhiteSpace(SettingsClientSecretBox.Password))
        {
            _viewModel.SaveManualOAuthCredentials(SettingsClientIdBox.Text, SettingsClientSecretBox.Password);
        }
        else if (!string.IsNullOrWhiteSpace(SettingsClientIdBox.Text) &&
                 !string.Equals(SettingsClientIdBox.Text.Trim(), AppServices.Settings?.Current?.YouTubeUserClientId ?? string.Empty, StringComparison.Ordinal))
        {
            _viewModel.SaveManualOAuthCredentials(SettingsClientIdBox.Text, string.Empty);
        }
        ShowSettingsStatus("YouTube settings saved.");
    }

    private void OnSettingsSubsCapChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingSettings || !IsLoaded || !double.IsFinite(args.NewValue)) return;
        SaveCurrentPreferences();
    }

    private void SaveCurrentPreferences()
    {
        if (SettingsRegionCombo == null || SettingsDensityCombo == null || SettingsAutoplayToggle == null ||
            SettingsTheaterToggle == null || SettingsSubsCapBox == null || SettingsWriteScopeToggle == null)
        {
            return;
        }

        string region = (SettingsRegionCombo.SelectedItem as YouTubeRegionOption)?.Code ?? "auto";
        bool compact = SettingsDensityCombo.SelectedIndex == 1;
        double rawCap = double.IsFinite(SettingsSubsCapBox.Value) ? SettingsSubsCapBox.Value : 15;
        _viewModel.SaveSettingsPreferences(
            region,
            compact,
            SettingsAutoplayToggle.IsOn,
            SettingsTheaterToggle.IsOn,
            (int)Math.Clamp(rawCap, 5, 50),
            SettingsWriteScopeToggle.IsOn);

        double defaultRate = (SettingsSpeedCombo.SelectedItem as PlaybackSpeedOption)?.Rate ?? 1.0;
        string captionLang = (SettingsCaptionLangCombo.SelectedItem as YouTubeRegionOption)?.Code ?? "auto";
        _viewModel.SavePlayerPreferences(
            defaultRate,
            SettingsAlwaysCaptionsToggle.IsOn,
            captionLang);
    }

    private void OnPageActualThemeChanged(FrameworkElement sender, object args)
    {
        bool isDark = StreamingWebViewHelper.IsDarkTheme();
        WatchEmbedPlayer.UpdateTheme(isDark);
        _shortsPanel.UpdateTheme(isDark);
        _commentsPanel.UpdateTheme(isDark);
        _secondaryViewsPanel.UpdateTheme(isDark);
        HybridWebDrawer.UpdateTheme(isDark);
        _webHost?.UpdateTheme(isDark);
        _pipWindow?.UpdateTheme(isDark);
        UpdateModePillThumb(animate: false);
        UpdateSubNavPillThumb(animate: false);
        SyncCategoryChips();
        HighlightActiveChapters();
        if (_viewModel.ActiveView == YouTubeNativeViewKind.Watch) SyncWatchMetadataUi();
        UpdateSleepLabel();
        _sceneHost?.MarkDirty();
    }

    private static bool IsModifierDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private async void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        try
        {
            if (XamlRoot == null || e.Handled) return;
            if (e.Key == VirtualKey.Escape && HybridWebDrawer.IsOpen)
            {
                e.Handled = true;
                await HybridWebDrawer.CloseAndSuspendAsync();
                return;
            }
            if (e.Key == VirtualKey.Escape && _isPlayerFullScreen)
            {
                e.Handled = true;
                SetFullscreenPresentation(false);
                App.MainWindowInstance?.SetFullScreenMode(false);
                return;
            }
            if (e.Key == VirtualKey.F5 && !IsModifierDown(VirtualKey.Control) && !IsModifierDown(VirtualKey.Menu))
            {
                e.Handled = true;
                await RefreshActiveViewAsync();
                return;
            }
            if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or AutoSuggestBox or ComboBox or NumberBox or RichEditBox or Slider) return;
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count > 0) return;
            if (_viewModel.CurrentMode != YouTubeViewMode.Native) return;
            if (IsModifierDown(VirtualKey.Control) || IsModifierDown(VirtualKey.Menu) ||
                IsModifierDown(VirtualKey.LeftWindows) || IsModifierDown(VirtualKey.RightWindows)) return;

            switch (e.Key)
            {
                case VirtualKey.F5:
                    e.Handled = true;
                    await RefreshActiveViewAsync();
                    break;
                case (VirtualKey)191: // '/' focuses Search
                    e.Handled = true;
                    OnNavSearchTabClick(this, e);
                    break;
                case VirtualKey.Space or VirtualKey.K when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await WatchEmbedPlayer.TogglePlayPauseAsync();
                    break;
                case VirtualKey.Left when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await SeekRelativeAsync(-5);
                    break;
                case VirtualKey.Right when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await SeekRelativeAsync(5);
                    break;
                case VirtualKey.J when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await SeekRelativeAsync(-10);
                    break;
                case VirtualKey.L when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await SeekRelativeAsync(10);
                    break;
                case VirtualKey.M when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    await WatchEmbedPlayer.ToggleMuteAsync();
                    break;
                case VirtualKey.T when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    _viewModel.IsTheaterMode = !_viewModel.IsTheaterMode;
                    break;
                case VirtualKey.F when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    bool nextFs = !_isPlayerFullScreen;
                    SetFullscreenPresentation(nextFs);
                    App.MainWindowInstance?.SetFullScreenMode(nextFs);
                    break;
                case VirtualKey.I when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    OnWatchPipClick(this, e);
                    break;
                case VirtualKey.C when _viewModel.ActiveView == YouTubeNativeViewKind.Watch:
                    e.Handled = true;
                    _captionsToggleOn = !_captionsToggleOn;
                    await WatchEmbedPlayer.SetCaptionsAsync(_captionsToggleOn, _viewModel.PreferredCaptionLang == "auto" ? null : _viewModel.PreferredCaptionLang);
                    break;
                case (VirtualKey)188 when _viewModel.ActiveView == YouTubeNativeViewKind.Watch: // ',' or Shift+'<'
                    e.Handled = true;
                    if (IsShiftDown())
                        await WatchEmbedPlayer.SetPlaybackRateAsync(Math.Max(0.25, WatchEmbedPlayer.CurrentPlaybackRate - 0.25));
                    else
                        await SeekRelativeAsync(-5);
                    break;
                case (VirtualKey)190 when _viewModel.ActiveView == YouTubeNativeViewKind.Watch: // '.' or Shift+'>'
                    e.Handled = true;
                    if (IsShiftDown())
                        await WatchEmbedPlayer.SetPlaybackRateAsync(Math.Min(2.0, WatchEmbedPlayer.CurrentPlaybackRate + 0.25));
                    else
                        await SeekRelativeAsync(5);
                    break;
                case VirtualKey.N when _viewModel.ActiveView == YouTubeNativeViewKind.Watch && IsShiftDown():
                    e.Handled = true;
                    if (!string.IsNullOrWhiteSpace(_viewModel.CurrentWatchVideo?.PlaylistId))
                        await WatchEmbedPlayer.NextVideoAsync();
                    else
                        await _viewModel.AutoAdvanceUpNextAsync();
                    break;
                case VirtualKey.P when _viewModel.ActiveView == YouTubeNativeViewKind.Watch && IsShiftDown():
                    e.Handled = true;
                    await WatchEmbedPlayer.PreviousVideoAsync();
                    break;
                case >= VirtualKey.Number0 and <= VirtualKey.Number9 when _viewModel.ActiveView == YouTubeNativeViewKind.Watch && _lastWatchDurationSeconds > 1:
                    e.Handled = true;
                    int digit = (int)e.Key - (int)VirtualKey.Number0;
                    await WatchEmbedPlayer.SeekToAsync((int)Math.Floor(_lastWatchDurationSeconds * (digit / 10.0)));
                    break;
                case VirtualKey.Up or VirtualKey.K when _viewModel.ActiveView == YouTubeNativeViewKind.Shorts:
                    e.Handled = true;
                    _viewModel.MoveShort(-1);
                    break;
                case VirtualKey.Down or VirtualKey.J when _viewModel.ActiveView == YouTubeNativeViewKind.Shorts:
                    e.Handled = true;
                    _viewModel.MoveShort(1);
                    break;
                case VirtualKey.Escape when _viewModel.ActiveView == YouTubeNativeViewKind.Settings:
                    e.Handled = true;
                    GoBack();
                    RestoreWeakFocus(ref _focusBeforeSettings);
                    break;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async Task SeekRelativeAsync(int deltaSeconds)
    {
        double? cur = await WatchEmbedPlayer.TryGetCurrentTimeSecondsAsync();
        int target = Math.Max(0, (int)Math.Round((cur ?? _viewModel.CurrentWatchStartSeconds) + deltaSeconds));
        await WatchEmbedPlayer.SeekToAsync(target);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        DetachRepeaters();
        CleanupTransientResources();
        _viewModel.ReleaseTransientUiState();
        TwitchDecodedImageConverter.SharedYouTube.TrimTo(64);
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        WatchView.Visibility = Visibility.Collapsed;
        DetachRepeaters();
        CleanupTransientResources();
    }

    private void CleanupTransientResources()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        System.Threading.Interlocked.Increment(ref _watchLoadGeneration);
        _isPlayerHeightUpdateQueued = false;
        _lastScrolledOccluded = false;
        _modePillStoryboard?.Stop();
        _subNavPillStoryboard?.Stop();
        if (_volumeThrottleTimer != null)
        {
            _volumeThrottleTimer.Stop();
            _volumeThrottleTimer.Tick -= OnVolumeThrottleTick;
            _volumeThrottleTimer = null;
        }
        _pendingVolumeValue = null;
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        _sceneHost?.Detach();
        if (_chipScrollHideTimer != null)
        {
            _chipScrollHideTimer.Stop();
            _chipScrollHideTimer.Tick -= OnChipScrollHideTimerTick;
            _chipScrollHideTimer = null;
        }
        if (_sleepTimer != null)
        {
            _sleepTimer.Stop();
            _sleepTimer.Tick -= OnSleepTimerTick;
            _sleepTimer = null;
        }
        _sleepEndsAtUtc = null;
        _sleepAtEndOfVideo = false;
        CategoryScrollIndicatorTrack.Opacity = 0;
        _loadedWatchKey = null;
        UnhookEvents();
        if (_appWindow != null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
            _appWindow = null;
        }
        if (_isPlayerFullScreen)
        {
            SetFullscreenPresentation(false);
            App.MainWindowInstance?.SetFullScreenMode(false);
        }
        WatchEmbedPlayer.DisposePlayer();
        _shortsPanel.DisposePlayer();
        HybridWebDrawer.DisposeDrawer();
        // Keep YouTube PiP alive only across non-streaming tabs; MainWindow.Navigation closes it when entering another WebView2 streaming tab, and MainWindow.CleanupBeforeClose closes it on exit.
        _pipWindow = null;
        _webHost?.Dispose();
        _webHost = null;
        _ = _viewModel.StopLiveChatAsync();
    }

    private void OnWatchDurationTrackingTick(object? sender, (double CurrentSeconds, double DurationSeconds) args)
    {
        if (args.DurationSeconds > 0) _lastWatchDurationSeconds = args.DurationSeconds;
    }

    private static bool IsShiftDown() =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnCaptionsFlyoutOpening(object sender, object e)
    {
        WatchCaptionsFlyout.Items.Clear();
        var offItem = new RadioMenuFlyoutItem
        {
            Text = "Off",
            GroupName = "YtCaptions",
            IsChecked = !_captionsToggleOn && string.IsNullOrEmpty(WatchEmbedPlayer.ActiveCaptionLang)
        };
        offItem.Click += async (_, _) =>
        {
            try
            {
                _captionsToggleOn = false;
                await WatchEmbedPlayer.SetCaptionsAsync(false);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        };
        WatchCaptionsFlyout.Items.Add(offItem);

        foreach (var (langCode, displayName) in WatchEmbedPlayer.CaptionTracks)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = displayName,
                Tag = langCode,
                GroupName = "YtCaptions",
                IsChecked = string.Equals(langCode, WatchEmbedPlayer.ActiveCaptionLang, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += async (s, _) =>
            {
                try
                {
                    if (s is MenuFlyoutItem { Tag: string code })
                    {
                        _captionsToggleOn = true;
                        await WatchEmbedPlayer.SetCaptionsAsync(true, code);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            };
            WatchCaptionsFlyout.Items.Add(item);
        }
    }

    private void OnSavePlaylistFlyoutOpening(object sender, object e)
    {
        WatchSavePlaylistFlyout.Items.Clear();
        if (_viewModel.CurrentWatchVideo != null)
        {
            var wlItem = new MenuFlyoutItem
            {
                Text = _viewModel.IsCurrentWatchSavedLocally ? "Remove from local Watch Later" : "Save to local Watch Later"
            };
            wlItem.Click += (_, _) =>
            {
                if (_viewModel.CurrentWatchVideo != null) _viewModel.ToggleLocalWatchLater(_viewModel.CurrentWatchVideo);
            };
            WatchSavePlaylistFlyout.Items.Add(wlItem);
        }

        if (_viewModel.MyPlaylists.Count > 0)
        {
            WatchSavePlaylistFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var pl in _viewModel.MyPlaylists)
            {
                var item = new MenuFlyoutItem { Text = pl.Title, Tag = pl.Id };
                item.Click += async (s, _) =>
                {
                    try
                    {
                        if (s is MenuFlyoutItem { Tag: string pid })
                        {
                            bool ok = await _viewModel.AddCurrentVideoToPlaylistAsync(pid);
                            _viewModel.HandoffNotice = ok ? $"Saved to {pl.Title}." : "Sign in with Write scope to save to YouTube playlists.";
                            _viewModel.HasHandoffNotice = true;
                            UpdateErrorCard();
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                };
                WatchSavePlaylistFlyout.Items.Add(item);
            }
        }
    }

    private async void OnYouTubeQuickWebActionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string tag = (sender as FrameworkElement)?.Tag as string ?? string.Empty;
            var v = _viewModel.CurrentWatchVideo;
            (string url, string title) = tag switch
            {
                "community" when !string.IsNullOrWhiteSpace(v?.ChannelId)
                    => ($"https://www.youtube.com/channel/{Uri.EscapeDataString(v.ChannelId)}/posts", "Community Posts"),
                "channel" when !string.IsNullOrWhiteSpace(v?.ChannelId)
                    => ($"https://www.youtube.com/channel/{Uri.EscapeDataString(v.ChannelId)}", v.ChannelTitle),
                _ when v != null
                    => (YouTubeUrlHelper.BuildWatchWebUrl(v.Id, _viewModel.CurrentWatchStartSeconds, v.PlaylistId), v.Title),
                _ => (YouTubeUrlHelper.YouTubeHomeUrl, "YouTube Web")
            };
            // Prevent dual YouTube audio streams behind the contextual Web drawer.
            if (_viewModel.ActiveView == YouTubeNativeViewKind.Watch)
            {
                await WatchEmbedPlayer.PauseAsync();
            }
            await HybridWebDrawer.OpenAsync(url, title, StreamingWebViewHelper.IsDarkTheme());
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnHybridDrawerPromoteToFullWeb(object? sender, string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _pendingPromotedWebUrl = url;
            _targetWebUrl = url;
        }
        _viewModel.SetMode(YouTubeViewMode.Web);
    }
}
