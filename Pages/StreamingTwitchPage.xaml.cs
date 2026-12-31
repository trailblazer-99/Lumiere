using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Theme;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace LumiereMediaPlayer.Pages;

public sealed partial class StreamingTwitchPage : Page, IStreamingWebViewPage
{
    private static readonly Color TwitchBrandColor = Color.FromArgb(255, 145, 70, 255); // #9146FF
    private static readonly Color TwitchGlassTintColor = Color.FromArgb(179, 145, 70, 255); // #B39146FF (optical Lumen tint)
    private static readonly Color TwitchLightTextColor = Color.FromArgb(255, 119, 44, 232); // #772CE8
    private static readonly Color TwitchDarkTextColor = Color.FromArgb(255, 191, 148, 255); // #BF94FF
    private static readonly SolidColorBrush WatchTitleDarkBrush = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush WatchTitleLightBrush = new(Color.FromArgb(235, 24, 16, 36));
    private static readonly SolidColorBrush TintedSectionBgBrush = new(Color.FromArgb(204, 76, 29, 149));
    private static readonly SolidColorBrush TintedSectionBorderBrush = new(Color.FromArgb(102, 191, 148, 255));

    private static readonly SolidColorBrush TwitchAccentStaticBrush = new(TwitchBrandColor);
    private static readonly SolidColorBrush WhiteStaticBrush = new(Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush TransparentStaticBrush = new(Color.FromArgb(0, 0, 0, 0));
    private readonly TwitchViewModel _viewModel;
    private readonly LumenPageSceneHost _sceneHost;
    private readonly UISettings _uiSettings = new();
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private WeakReference<Control>? _focusBeforeSettings;
    private WeakReference<Control>? _focusBeforeFullscreen;
    private WeakReference<Control>? _focusBeforePip;
    private readonly SolidColorBrush _lumenHeaderBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenTrackBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenCardBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenCardHoverBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenChipBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenRailBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenChatBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenWatchSheetBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _lumenBorderBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _inactivePillTextMutable = new(Color.FromArgb(228, 255, 255, 255));
    private readonly SolidColorBrush _inactiveChipBgMutable = new(Color.FromArgb(36, 255, 255, 255));
    private readonly SolidColorBrush _inactiveChipFgMutable = new(Color.FromArgb(220, 255, 255, 255));
    private StreamingWebViewHost? _webHost;
    private Microsoft.UI.Windowing.AppWindow? _appWindow;
    private static TwitchPipWindow? s_activePipWindow;
    private TwitchPipWindow? _pipWindow;
    private bool _isPipActive;

    public static void CloseActivePipWindow()
    {
        TwitchPipWindow? pip = s_activePipWindow;
        s_activePipWindow = null;
        if (pip != null)
        {
            try { pip.CloseWithoutRestore(); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    public void DisposeForShutdown()
    {
        _sceneHost.Detach();
        DetachRepeaters();
        CleanupTransientResources();
    }

    private DispatcherTimer? _autoRefreshTimer;
    private DispatcherTimer? _uptimeTimer;
    private SolidColorBrush _twitchAccentBrush = TwitchAccentStaticBrush;
    private SolidColorBrush _whiteBrush = WhiteStaticBrush;
    private SolidColorBrush _transparentBrush = TransparentStaticBrush;
    private SolidColorBrush _inactivePillTextBrush = new(Color.FromArgb(220, 255, 255, 255));
    private SolidColorBrush _inactiveChipBgBrush = new(Color.FromArgb(28, 255, 255, 255));
    private SolidColorBrush _inactiveChipFgBrush = new(Color.FromArgb(210, 255, 255, 255));
    private string _lastFlyoutAvatarUrl = string.Empty;
    private string _lastWatchAvatarUrl = string.Empty;
    private bool _isDisposed;
    private bool _transientCleaned;
    private bool _isSwitchingMode;
    private bool _isPoppingOutPip;
    private bool _settingsSuspendInFlight;
    private bool _uiSyncQueued;
    private bool _dirtyFullSync;
    private bool _dirtyWatchMeta;
    private bool _dirtyChat;
    private bool _dirtyMetrics;
    private bool _dirtyFilterBadge;
    private bool _dirtyAccountFlyout;
    private bool _dirtyGridStatus;
    private bool _dirtyInfoBar;
    private bool _dirtyAccountHome;
    private bool _dirtySignInPrompt;
    private bool _dirtyWatchChips;
    private bool _dirtyEmotePicker;
    private bool _dirtyReplyBar;
    private IDisposable? _memoryTrimToken;
    private bool _isFullscreen;
    private bool _isSettingsOpen;
    private bool _isSyncingFlyoutControls;
    private readonly Stopwatch _launchSw = new();
    private bool _isColdPageLaunch = true;
    private bool _launchHomeLogged;
    private string _launchKind = "COLD";
    private long _ctorInitCompMs;
    private long _ctorEndMs;
    private long _navToMs;
    private long _loadedMs;
    private long _activateStartMs;
    private long _vmInitEndMs;
    private long _firstSyncMs;
    private string _lastSceneModeKey = string.Empty;
    private string _currentWebTargetUrl = TwitchUrlHelper.TwitchHomeUrl;
    private EventHandler? _settingsChangedHandler;
    private (AppThemeBackdrop Backdrop, LumenBackgroundMode LumenMode, bool HighContrast, AppThemeOption Theme, bool IsDark)? _lastThemeSnapshot;
    private Storyboard? _modePillStoryboard;
    private Storyboard? _subNavPillStoryboard;
    private bool _eventsHooked;

    private bool IsNarrowLayout
    {
        get
        {
            double w = XamlRoot?.Size.Width ?? ActualWidth;
            return w > 0 && w < 860;
        }
    }

    public TwitchViewModel ViewModel => _viewModel;

    public bool CanGoBack => !_isSettingsOpen && (_viewModel.IsWebMode
        ? (_webHost?.CanGoBack ?? false)
        : _viewModel.CanNativeGoBack);

    public void GoBack()
    {
        if (_isSettingsOpen)
        {
            CloseSettingsPage();
            return;
        }

        if (_viewModel.IsWebMode)
        {
            _webHost?.GoBack();
            return;
        }

        _ = GoBackNativeAsync();
    }

    public StreamingTwitchPage()
    {
        _launchSw.Restart();
        _viewModel = AppServices.TwitchViewModel;
        InitializeComponent();
        _ctorInitCompMs = _launchSw.ElapsedMilliseconds;
        NavigationCacheMode = NavigationCacheMode.Enabled;
        _sceneHost = new LumenPageSceneHost(this, PageGlassUnderlayHost, GetActiveSceneTarget);

        LanguageFilterCombo.ItemsSource = TwitchViewModel.AvailableLanguages;
        SettingsLanguageCombo.ItemsSource = TwitchViewModel.AvailableLanguages;
        EmbedPlayer.SetCornerRadius(new CornerRadius(13));
        HookEvents();
        ApplyTwitchBrandAccent();
        SyncUiFromViewModel();
        _ctorEndMs = _launchSw.ElapsedMilliseconds;
    }

    private FrameworkElement? GetActiveSceneTarget() =>
        _isSettingsOpen
            ? TwitchSettingsScrollViewer
            : (_viewModel.IsNativeMode && _viewModel.ShowNativeContent && _viewModel.IsGridView
                ? NativeGridScrollViewer
                : null);

    private bool HasActiveSceneScrollViewer() =>
        _isSettingsOpen || (_viewModel.IsNativeMode && _viewModel.ShowNativeContent && _viewModel.IsGridView);

    private void SyncLumenSceneHost(bool clearStaleSnapshot = false)
    {
        if (!LumenUiBackdropService.Instance.IsThemeActive)
        {
            return;
        }

        if (clearStaleSnapshot)
        {
            LumenUiBackdropService.Instance.ClearSnapshot();
        }

        if (HasActiveSceneScrollViewer())
        {
            _sceneHost.Attach();
            _sceneHost.MarkDirty();
        }
        else
        {
            _sceneHost.Detach();
            LumenUiBackdropService.Instance.ScheduleCapture(PageGlassUnderlayHost, 24, "twitchViewSwitch");
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (_isColdPageLaunch)
        {
            _launchKind = "COLD";
            _isColdPageLaunch = false;
        }
        else
        {
            _launchKind = "WARM";
            _ctorInitCompMs = 0;
            _ctorEndMs = 0;
            _loadedMs = 0;
            _activateStartMs = 0;
            _vmInitEndMs = 0;
            _firstSyncMs = 0;
            _launchSw.Restart();
        }
        _launchHomeLogged = false;
        _navToMs = _launchSw.ElapsedMilliseconds;

        _isDisposed = false;
        _transientCleaned = false;
        _lastSceneModeKey = string.Empty;
        if (LumenUiBackdropService.Instance.IsThemeActive)
        {
            LumenUiBackdropService.Instance.ClearSnapshot();
        }
        HookEvents();
        AttachRepeaters();
        ApplyTwitchBrandAccentIfChanged();

        if (e.Parameter is string initialUrl && !string.IsNullOrWhiteSpace(initialUrl))
        {
            TwitchRoute parsed = TwitchUrlHelper.ParseUrl(initialUrl);
            _currentWebTargetUrl = TwitchUrlHelper.ToWebUrl(parsed);
            if (_viewModel.IsWebMode)
            {
                _ = ActivateWebDeepLinkAsync(_currentWebTargetUrl);
            }
            else
            {
                _ = InitializeNativeAndRouteAsync(parsed);
            }
            return;
        }

        _ = ActivateCurrentModeAsync();
    }

    private async Task ActivateWebDeepLinkAsync(string url)
    {
        try
        {
            await _viewModel.InitializeAsync();
            if (_isDisposed) return;
            SyncUiFromViewModel();
            SyncAutoRefreshTimer();
            await EnsureWebModeActiveAsync(url);
            LogTwitchLaunchProfile("WebDeepLink");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _sceneHost.Detach();
        DetachRepeaters();
        CleanupTransientResources();
        _viewModel.ReleaseTransientUiState();
        TwitchDecodedImageConverter.SharedTwitch.TrimTo(64);
        TwitchChatPanel.TrimSharedCachesOnLeave();
    }

    private void AttachHostWindow()
    {
        if (App.MainWindowInstance == null) return;
        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance);
        EmbedPlayer.SetHostWindowHandle(hwnd);
        MultiStreamPanel.SetHostWindowHandle(hwnd);

        if (_appWindow == null)
        {
            var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            _appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id);
            if (_appWindow != null)
            {
                _appWindow.Changed += OnHostAppWindowChanged;
            }
        }
    }

    private void OnHostAppWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange || _isDisposed) return;
        if (sender.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op)
        {
            if (op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
            {
                _ = EmbedPlayer.PauseAndOccludeAsync();
                _ = MultiStreamPanel.PauseAndOccludeAllAsync();
                _ = _webHost?.SuspendLowMemoryAsync();
                if (HybridWebDrawer.IsOpen) _ = HybridWebDrawer.SuspendForOverlayAsync();
            }
            else if (!_isSettingsOpen)
            {
                if (_viewModel.IsWebMode)
                {
                    _webHost?.ResumeNormalMemory();
                }
                else if (_viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2)
                {
                    _ = MultiStreamPanel.ResumeFromOccludeAllAsync();
                }
                else if (_viewModel.IsWatchView && !_isPipActive)
                {
                    _ = EmbedPlayer.ResumeFromOccludeAsync(occluded: false);
                }
            }
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        _loadedMs = _launchSw.ElapsedMilliseconds;
        _isDisposed = false;
        _transientCleaned = false;
        AttachHostWindow();
        HookEvents();
        AttachRepeaters();
        SyncLumenSceneHost(clearStaleSnapshot: true);
        SyncAutoRefreshTimer();
        StartUptimeTimer();
        _memoryTrimToken ??= MemoryTrimHelper.RegisterTrimAction("StreamingTwitchPage", tier =>
        {
            if (tier >= MemoryTrimTier.Deep && !_isDisposed)
            {
                DispatcherQueue?.TryEnqueue(async () =>
                {
                    if (_isDisposed) return;
                    try { await EmbedPlayer.PauseAndOccludeAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    if (_isDisposed) return;
                    try { await MultiStreamPanel.PauseAndOccludeAllAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    if (_isDisposed) return;
                    if (_webHost != null)
                    {
                        try { await _webHost.SuspendLowMemoryAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    }
                    if (!HybridWebDrawer.IsOpen) HybridWebDrawer.DisposeDrawer();
                    else _ = HybridWebDrawer.SuspendForOverlayAsync();
                });
            }
        });
        if (s_activePipWindow != null && _pipWindow == null)
        {
            _pipWindow = s_activePipWindow;
            _pipWindow.Restored += OnPipWindowRestored;
            _isPipActive = true;
            UpdateWatchMetaAndChat();
        }
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _sceneHost.Detach();
        DetachRepeaters();
        CleanupTransientResources();
    }

    private void AttachRepeaters()
    {
        try
        {
            if (!ReferenceEquals(CategoriesRepeater.ItemsSource, _viewModel.TopCategories))
                CategoriesRepeater.ItemsSource = _viewModel.TopCategories;
            if (!ReferenceEquals(OfflineFollowedRepeater.ItemsSource, _viewModel.OfflineFollowedChannels))
                OfflineFollowedRepeater.ItemsSource = _viewModel.OfflineFollowedChannels;
            if (!ReferenceEquals(FollowedRailRepeater.ItemsSource, _viewModel.FollowedLiveStreams))
                FollowedRailRepeater.ItemsSource = _viewModel.FollowedLiveStreams;
            if (!ReferenceEquals(HomeFollowedLiveRepeater.ItemsSource, _viewModel.FollowedLiveStreams))
                HomeFollowedLiveRepeater.ItemsSource = _viewModel.FollowedLiveStreams;
            if (!ReferenceEquals(HomeRecentWatchesRepeater.ItemsSource, _viewModel.RecentWatches))
                HomeRecentWatchesRepeater.ItemsSource = _viewModel.RecentWatches;
            if (!ReferenceEquals(HomeFavoriteCategoriesRepeater.ItemsSource, _viewModel.HomeFavoriteCategoryStreams))
                HomeFavoriteCategoriesRepeater.ItemsSource = _viewModel.HomeFavoriteCategoryStreams;
            if (!ReferenceEquals(BookmarksRepeater.ItemsSource, _viewModel.VodBookmarks))
                BookmarksRepeater.ItemsSource = _viewModel.VodBookmarks;
            if (!ReferenceEquals(SearchChannelsRepeater.ItemsSource, _viewModel.SearchChannels))
                SearchChannelsRepeater.ItemsSource = _viewModel.SearchChannels;
            if (!ReferenceEquals(SearchCategoriesRepeater.ItemsSource, _viewModel.SearchCategories))
                SearchCategoriesRepeater.ItemsSource = _viewModel.SearchCategories;
            if (!ReferenceEquals(ChannelVideosRepeater.ItemsSource, _viewModel.ChannelVideos))
                ChannelVideosRepeater.ItemsSource = _viewModel.ChannelVideos;
            if (!ReferenceEquals(ChannelClipsRepeater.ItemsSource, _viewModel.ChannelClips))
                ChannelClipsRepeater.ItemsSource = _viewModel.ChannelClips;
            if (!ReferenceEquals(WatchTagsRepeater.ItemsSource, _viewModel.WatchTags))
                WatchTagsRepeater.ItemsSource = _viewModel.WatchTags;

            SyncChatPanelBindings();
            TwitchSearchBox.ItemsSource = _viewModel.SearchSuggestions;
            BindActiveGridSource();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void SyncChatPanelBindings()
    {
        bool useNative = _viewModel.IsNativeMode;
        bool useWeb = _viewModel.IsWebMode && _viewModel.IsDockChatOpenInWebMode;
        NativeChatPanel.BindMessages(useNative ? _viewModel.ChatMessages : null);
        NativeChatPanel.BindRoomContext(useNative ? _viewModel.ChatRoomModeBadges : null, useNative ? _viewModel.ActiveChatterLogins : null);
        WebDockedChatPanel.BindMessages(useWeb ? _viewModel.ChatMessages : null);
        WebDockedChatPanel.BindRoomContext(useWeb ? _viewModel.ChatRoomModeBadges : null, useWeb ? _viewModel.ActiveChatterLogins : null);
    }

    private void DetachRepeaters()
    {
        try
        {
            StreamsRepeater.ItemsSource = null;
            CategoriesRepeater.ItemsSource = null;
            OfflineFollowedRepeater.ItemsSource = null;
            FollowedRailRepeater.ItemsSource = null;
            HomeFollowedLiveRepeater.ItemsSource = null;
            HomeRecentWatchesRepeater.ItemsSource = null;
            HomeFavoriteCategoriesRepeater.ItemsSource = null;
            BookmarksRepeater.ItemsSource = null;
            SearchChannelsRepeater.ItemsSource = null;
            SearchCategoriesRepeater.ItemsSource = null;
            ChannelVideosRepeater.ItemsSource = null;
            ChannelClipsRepeater.ItemsSource = null;
            WatchTagsRepeater.ItemsSource = null;
            TwitchSearchBox.ItemsSource = null;
            NativeChatPanel.BindMessages(null);
            WebDockedChatPanel.BindMessages(null);
            NativeChatPanel.BindRoomContext(null, null);
            WebDockedChatPanel.BindRoomContext(null, null);
            NativeChatPanel.ClearTransientState();
            WebDockedChatPanel.ClearTransientState();
            WatchAvatar.ProfilePicture = null;
            FlyoutAvatar.ProfilePicture = null;
            AccountBtnAvatar.ProfilePicture = null;
            _lastWatchAvatarUrl = string.Empty;
            _lastFlyoutAvatarUrl = string.Empty;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnPageActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyTwitchBrandAccent();
        bool isDark = IsEffectiveDarkTheme();
        _viewModel.SetThemePolarity(isDark);
        EmbedPlayer.UpdateTheme(isDark);
        MultiStreamPanel.UpdateTheme(isDark);
        HybridWebDrawer.UpdateTheme(isDark);
        if (_viewModel.IsNativeMode)
        {
            NativeChatPanel.UpdateChatAppearance(isDark, _viewModel.ChatShowTimestamps, _viewModel.ChatShowBadges, _viewModel.ChatFontSize, _viewModel.CurrentUser?.Login);
        }
        else if (_viewModel.IsDockChatOpenInWebMode)
        {
            WebDockedChatPanel.UpdateChatAppearance(isDark, _viewModel.ChatShowTimestamps, _viewModel.ChatShowBadges, _viewModel.ChatFontSize, _viewModel.CurrentUser?.Login);
        }
        _webHost?.UpdateTheme(isDark);
    }

    public void SetFullscreenPresentation(bool isFullScreen)
    {
        if (isFullScreen && !_isFullscreen && XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
        {
            _focusBeforeFullscreen = new WeakReference<Control>(focused);
        }
        bool wasFullscreen = _isFullscreen;
        _isFullscreen = isFullScreen;
        PageContent.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 48, 0, 0);
        WebRoot.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 12, 0, 0);
        TwitchHeaderBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        NativeCenterControls.Visibility = isFullScreen || !_viewModel.IsNativeMode ? Visibility.Collapsed : Visibility.Visible;
        SetSearchBoxOpen(!isFullScreen && !_isSettingsOpen && _viewModel.IsNativeMode && _viewModel.IsSearchView);
        TwitchSettingsScrollViewer.Visibility = !isFullScreen && _isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;
        TwitchInfoBar.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        WatchMetaScroll.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        bool hideChat = isFullScreen || _viewModel.IsTheaterMode;
        NativeChatHost.Visibility = hideChat ? Visibility.Collapsed : Visibility.Visible;
        if (hideChat || IsNarrowLayout)
        {
            NativeChatColumn.Width = new GridLength(0);
            NativeChatRow.Height = !hideChat && IsNarrowLayout ? new GridLength(300) : new GridLength(0);
        }
        else
        {
            NativeChatColumn.Width = new GridLength(356);
            NativeChatRow.Height = new GridLength(0);
        }
        WebDockedChatHost.Visibility = isFullScreen || !_viewModel.IsDockChatOpenInWebMode ? Visibility.Collapsed : Visibility.Visible;
        WebChatColumn.Width = isFullScreen || !_viewModel.IsDockChatOpenInWebMode ? new GridLength(0) : new GridLength(356);
        UpdateWatchGridMargins(hideChat);
        UpdateFollowedRailLayout();
        UpdateWatchPlayerAspectHeight();
        if (!isFullScreen && wasFullscreen)
        {
            RestoreWeakFocus(ref _focusBeforeFullscreen);
        }
    }

    private void UpdateWatchGridMargins(bool hideChat)
    {
        if (_isFullscreen)
        {
            NativePlayerColumnGrid.Margin = new Thickness(0);
            NativePlayerColumnGrid.RowSpacing = 0;
            NativePlayerHost.BorderThickness = new Thickness(0);
            NativePlayerHost.CornerRadius = new CornerRadius(0);
            EmbedPlayer.SetCornerRadius(new CornerRadius(0));
            PipActivePlaceholder.CornerRadius = new CornerRadius(0);
            return;
        }

        bool narrow = IsNarrowLayout;
        double rightMargin = hideChat || narrow ? 12 : 0;
        double bottomMargin = !hideChat && narrow ? 0 : 12;
        NativePlayerColumnGrid.Margin = new Thickness(12, 12, rightMargin, bottomMargin);
        NativePlayerColumnGrid.RowSpacing = 12;
        NativePlayerHost.BorderThickness = new Thickness(1);
        NativePlayerHost.CornerRadius = new CornerRadius(14);
        EmbedPlayer.SetCornerRadius(new CornerRadius(13));
        PipActivePlaceholder.CornerRadius = new CornerRadius(13);
    }

    private void HookEvents()
    {
        if (_eventsHooked) return;
        _eventsHooked = true;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.ModeSwitchRequested += OnModeSwitchRequested;
        _viewModel.EmbedRouteRequested += OnEmbedRouteRequested;
        _viewModel.ChatMessageUpdated += OnChatMessageUpdated;
        _viewModel.ChannelVideos.CollectionChanged += OnWatchMediaCollectionChanged;
        _viewModel.ChannelClips.CollectionChanged += OnWatchMediaCollectionChanged;
        _viewModel.FollowedLiveStreams.CollectionChanged += OnFollowedLiveStreamsChanged;
        SizeChanged += OnPageSizeChanged;
        EmbedPlayer.FullscreenChanged += OnEmbedFullscreenChanged;
        EmbedPlayer.EmbedFallbackChanged += OnEmbedFallbackChanged;
        EmbedPlayer.StreamOfflineChanged += OnEmbedStreamOfflineChanged;
        EmbedPlayer.QualitiesChanged += OnEmbedQualitiesChanged;
        HybridWebDrawer.PromoteToFullWebRequested += OnHybridDrawerPromoteToFullWeb;
        MultiStreamPanel.FocusChannelRequested += OnMultiStreamFocusRequested;
        MultiStreamPanel.RemoveSlotRequested += OnMultiStreamRemoveRequested;
        MultiStreamPanel.ReturnToSingleRequested += OnMultiStreamReturnSingleRequested;

        HookChatPanelEvents(NativeChatPanel);
        HookChatPanelEvents(WebDockedChatPanel);

        _settingsChangedHandler = (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            ApplyTwitchBrandAccentIfChanged();
        });
        if (AppServices.Settings != null)
        {
            AppServices.Settings.SettingsChanged += _settingsChangedHandler;
        }
        _accessibilitySettings.HighContrastChanged += OnHighContrastChanged;
        LumenUiBackdropService.Instance.EnvironmentChanged += OnLumenEnvironmentChanged;
    }

    private void OnHighContrastChanged(AccessibilitySettings sender, object args) =>
        DispatcherQueue?.TryEnqueue(() => { if (!_isDisposed) ApplyTwitchBrandAccent(); });

    private void OnLumenEnvironmentChanged() =>
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            ApplyTwitchBrandAccentIfChanged();
            SyncLumenSceneHost();
        });

    private void UnhookEvents()
    {
        if (!_eventsHooked) return;
        _eventsHooked = false;

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.ModeSwitchRequested -= OnModeSwitchRequested;
        _viewModel.EmbedRouteRequested -= OnEmbedRouteRequested;
        _viewModel.ChatMessageUpdated -= OnChatMessageUpdated;
        _viewModel.ChannelVideos.CollectionChanged -= OnWatchMediaCollectionChanged;
        _viewModel.ChannelClips.CollectionChanged -= OnWatchMediaCollectionChanged;
        _viewModel.FollowedLiveStreams.CollectionChanged -= OnFollowedLiveStreamsChanged;
        SizeChanged -= OnPageSizeChanged;
        EmbedPlayer.FullscreenChanged -= OnEmbedFullscreenChanged;
        EmbedPlayer.EmbedFallbackChanged -= OnEmbedFallbackChanged;
        EmbedPlayer.StreamOfflineChanged -= OnEmbedStreamOfflineChanged;
        EmbedPlayer.QualitiesChanged -= OnEmbedQualitiesChanged;
        HybridWebDrawer.PromoteToFullWebRequested -= OnHybridDrawerPromoteToFullWeb;
        MultiStreamPanel.FocusChannelRequested -= OnMultiStreamFocusRequested;
        MultiStreamPanel.RemoveSlotRequested -= OnMultiStreamRemoveRequested;
        MultiStreamPanel.ReturnToSingleRequested -= OnMultiStreamReturnSingleRequested;

        UnhookChatPanelEvents(NativeChatPanel);
        UnhookChatPanelEvents(WebDockedChatPanel);

        if (_settingsChangedHandler != null && AppServices.Settings != null)
        {
            AppServices.Settings.SettingsChanged -= _settingsChangedHandler;
        }
        _accessibilitySettings.HighContrastChanged -= OnHighContrastChanged;
        LumenUiBackdropService.Instance.EnvironmentChanged -= OnLumenEnvironmentChanged;
    }

    private void HookChatPanelEvents(TwitchChatPanel panel)
    {
        panel.SendMessageRequested += OnChatSendRequested;
        panel.ShowTimestampsChanged += OnChatShowTimestampsChanged;
        panel.ShowBadgesChanged += OnChatShowBadgesChanged;
        panel.PauseOnHoverChanged += OnChatPauseOnHoverChanged;
        panel.ShowDeletedMessagesChanged += OnChatShowDeletedChanged;
        panel.FontSizePreferenceChanged += OnChatFontSizeChanged;
        panel.ReconnectRequested += OnChatReconnectRequested;
        panel.ClearMessagesRequested += OnChatClearRequested;
        panel.OpenWebModeRequested += OnChatOpenWebRequested;
        panel.OpenChannelRequested += OnChatOpenChannelRequested;
        panel.ReplyTargetRequested += OnChatReplyTargetRequested;
        panel.EmotePickerOpeningRequested += OnChatEmotePickerOpeningRequested;
        panel.EmoteUsed += OnChatEmoteUsed;
    }

    private void UnhookChatPanelEvents(TwitchChatPanel panel)
    {
        panel.SendMessageRequested -= OnChatSendRequested;
        panel.ShowTimestampsChanged -= OnChatShowTimestampsChanged;
        panel.ShowBadgesChanged -= OnChatShowBadgesChanged;
        panel.PauseOnHoverChanged -= OnChatPauseOnHoverChanged;
        panel.ShowDeletedMessagesChanged -= OnChatShowDeletedChanged;
        panel.FontSizePreferenceChanged -= OnChatFontSizeChanged;
        panel.ReconnectRequested -= OnChatReconnectRequested;
        panel.ClearMessagesRequested -= OnChatClearRequested;
        panel.OpenWebModeRequested -= OnChatOpenWebRequested;
        panel.OpenChannelRequested -= OnChatOpenChannelRequested;
        panel.ReplyTargetRequested -= OnChatReplyTargetRequested;
        panel.EmotePickerOpeningRequested -= OnChatEmotePickerOpeningRequested;
        panel.EmoteUsed -= OnChatEmoteUsed;
    }

    private void ApplyTwitchBrandAccentIfChanged()
    {
        bool isDark = IsEffectiveDarkTheme();
        AppSettings? settings = AppServices.Settings?.Current;
        bool isHighContrast = LumenVideoFrameService.IsHighContrastActive || settings?.HighContrastMode == true;
        var key = settings == null
            ? (AppThemeBackdrop.Mica, LumenBackgroundMode.Acrylic, isHighContrast, AppThemeOption.Default, isDark)
            : (settings.BackdropType, settings.LumenBackgroundMode, isHighContrast, settings.Theme, isDark);
        if (_lastThemeSnapshot == key) return;
        ApplyTwitchBrandAccent();
    }

    private void ApplyTwitchBrandAccent()
    {
        bool isDark = IsEffectiveDarkTheme();
        AppSettings? settings = AppServices.Settings?.Current;
        bool isHighContrast = LumenVideoFrameService.IsHighContrastActive || settings?.HighContrastMode == true;
        var basePalette = FresnelPaletteGenerator.FromBase(TwitchBrandColor);
        ThemeHelper.AccentPalette accentPalette = basePalette;

        // Scope Twitch #9146FF strictly to PageRoot.Resources (NEVER Application.Current.Resources).
        AccentPaletteHelper.InjectAccentResources(PageRoot.Resources, accentPalette);

        Color textColor = isDark ? TwitchDarkTextColor : TwitchLightTextColor;
        Color softBg = isDark ? Color.FromArgb(46, 145, 70, 255) : Color.FromArgb(26, 145, 70, 255);
        Color softBorder = isDark ? Color.FromArgb(77, 145, 70, 255) : Color.FromArgb(51, 145, 70, 255);
        if (isHighContrast)
        {
            AccentPaletteHelper.SetOrCreateBrush(PageRoot.Resources, "AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 255, 255, 255));
            HeroIconWell.ClearValue(Border.BackgroundProperty);
            HeroIconWell.ClearValue(Border.BorderBrushProperty);
            ActivationCodeBorder.ClearValue(Border.BackgroundProperty);
            ActivationCodeBorder.ClearValue(Border.BorderBrushProperty);
        }
        else
        {
            AccentPaletteHelper.SetOrCreateBrush(PageRoot.Resources, "AccentTextFillColorPrimaryBrush", textColor);
            AccentPaletteHelper.SetOrCreateBrush(PageRoot.Resources, "TwitchSoftBadgeFillBrush", softBg);
            AccentPaletteHelper.SetOrCreateBrush(PageRoot.Resources, "TwitchBorderTintBrush", softBorder);

            HeroIconWell.Background = PageRoot.Resources["TwitchSoftBadgeFillBrush"] as Brush;
            HeroIconWell.BorderBrush = PageRoot.Resources["TwitchBorderTintBrush"] as Brush;
            ActivationCodeBorder.Background = PageRoot.Resources["TwitchSoftBadgeFillBrush"] as Brush;
            ActivationCodeBorder.BorderBrush = PageRoot.Resources["TwitchBorderTintBrush"] as Brush;
        }

        ApplyAdaptiveSurfaceBrushes(isDark);

        _twitchAccentBrush = isHighContrast
            ? (ResolveAppBrush("SystemColorHighlightColorBrush", TwitchBrandColor) as SolidColorBrush ?? TwitchAccentStaticBrush)
            : TwitchAccentStaticBrush;
        _whiteBrush = isHighContrast
            ? (ResolveAppBrush("SystemColorHighlightTextColorBrush", Microsoft.UI.Colors.White) as SolidColorBrush ?? WhiteStaticBrush)
            : WhiteStaticBrush;
        _transparentBrush = TransparentStaticBrush;
        _inactivePillTextMutable.Color = isDark ? Color.FromArgb(228, 255, 255, 255) : Color.FromArgb(228, 20, 20, 24);
        _inactivePillTextBrush = isHighContrast
            ? (ResolveAppBrush("SystemColorWindowTextColorBrush", Microsoft.UI.Colors.White) as SolidColorBrush ?? WhiteStaticBrush)
            : _inactivePillTextMutable;
        _inactiveChipBgMutable.Color = isDark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0);
        _inactiveChipBgBrush = PageRoot.Resources.TryGetValue("TwitchChipSurfaceBrush", out object? chipRes) && chipRes is SolidColorBrush chipScb
            ? chipScb
            : _inactiveChipBgMutable;
        _inactiveChipFgMutable.Color = isDark ? Color.FromArgb(220, 255, 255, 255) : Color.FromArgb(220, 20, 20, 24);
        _inactiveChipFgBrush = isHighContrast
            ? (ResolveAppBrush("SystemColorButtonTextColorBrush", Microsoft.UI.Colors.White) as SolidColorBrush ?? WhiteStaticBrush)
            : _inactiveChipFgMutable;

        UpdateModeToggleVisuals();
        UpdateSubNavVisuals();
        UpdateWatchFilterChipVisuals();

        _viewModel.SetThemePolarity(isDark);
        ApplyChatAppearance();
    }

    private void ApplyAdaptiveSurfaceBrushes(bool isDark)
    {
        AppSettings? settings = AppServices.Settings?.Current;
        bool isHighContrast = LumenVideoFrameService.IsHighContrastActive || settings?.HighContrastMode == true;
        _lastThemeSnapshot = settings == null
            ? (AppThemeBackdrop.Mica, LumenBackgroundMode.Acrylic, isHighContrast, AppThemeOption.Default, isDark)
            : (settings.BackdropType, settings.LumenBackgroundMode, isHighContrast, settings.Theme, isDark);
        bool isLumen = !isHighContrast && settings?.BackdropType == AppThemeBackdrop.Lumen;
        bool isLumenSolid = isLumen && settings?.LumenBackgroundMode == LumenBackgroundMode.Solid;

        Brush headerBg;
        Brush trackBg;
        Brush cardBg;
        Brush cardHoverBg;
        Brush chipBg;
        Brush railBg;
        Brush chatBg;
        Brush watchSheetBg;
        Brush surfaceBorder;

        if (isHighContrast)
        {
            headerBg = ResolveAppBrush("SystemControlBackgroundChromeMediumBrush", Color.FromArgb(255, 0, 0, 0));
            trackBg = ResolveAppBrush("SystemControlBackgroundBaseLowBrush", Color.FromArgb(255, 0, 0, 0));
            cardBg = headerBg;
            cardHoverBg = trackBg;
            chipBg = trackBg;
            railBg = headerBg;
            chatBg = headerBg;
            watchSheetBg = headerBg;
            surfaceBorder = ResolveAppBrush("SystemControlForegroundBaseHighBrush", Color.FromArgb(255, 255, 255, 255));
        }
        else if (isLumen)
        {
            if (isLumenSolid)
            {
                _lumenHeaderBrush.Color = isDark ? Color.FromArgb(64, 20, 20, 24) : Color.FromArgb(52, 255, 255, 255);
                _lumenTrackBrush.Color = isDark ? Color.FromArgb(88, 34, 34, 42) : Color.FromArgb(124, 255, 255, 255);
                _lumenCardBrush.Color = isDark ? Color.FromArgb(112, 30, 30, 38) : Color.FromArgb(148, 255, 255, 255);
                _lumenCardHoverBrush.Color = isDark ? Color.FromArgb(136, 40, 40, 50) : Color.FromArgb(182, 255, 255, 255);
                _lumenChipBrush.Color = isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);
                _lumenRailBrush.Color = isDark ? Color.FromArgb(72, 22, 22, 28) : Color.FromArgb(80, 255, 255, 255);
                _lumenChatBrush.Color = isDark ? Color.FromArgb(220, 28, 16, 48) : Color.FromArgb(216, 238, 228, 255);
                _lumenWatchSheetBrush.Color = isDark ? Color.FromArgb(216, 34, 16, 62) : Color.FromArgb(212, 228, 212, 255);
            }
            else if (isDark)
            {
                _lumenHeaderBrush.Color = Color.FromArgb(18, 16, 16, 20);
                _lumenTrackBrush.Color = Color.FromArgb(26, 255, 255, 255);
                _lumenCardBrush.Color = Color.FromArgb(28, 255, 255, 255);
                _lumenCardHoverBrush.Color = Color.FromArgb(46, 255, 255, 255);
                _lumenChipBrush.Color = Color.FromArgb(44, 255, 255, 255);
                _lumenRailBrush.Color = Color.FromArgb(18, 255, 255, 255);
                _lumenChatBrush.Color = Color.FromArgb(204, 30, 18, 51);
                _lumenWatchSheetBrush.Color = Color.FromArgb(196, 35, 16, 66);
            }
            else
            {
                _lumenHeaderBrush.Color = Color.FromArgb(18, 255, 255, 255);
                _lumenTrackBrush.Color = Color.FromArgb(46, 255, 255, 255);
                _lumenCardBrush.Color = Color.FromArgb(76, 255, 255, 255);
                _lumenCardHoverBrush.Color = Color.FromArgb(112, 255, 255, 255);
                _lumenChipBrush.Color = Color.FromArgb(26, 76, 29, 149);
                _lumenRailBrush.Color = Color.FromArgb(36, 255, 255, 255);
                _lumenChatBrush.Color = Color.FromArgb(200, 240, 231, 255);
                _lumenWatchSheetBrush.Color = Color.FromArgb(208, 228, 212, 255);
            }
            _lumenBorderBrush.Color = isDark ? Color.FromArgb(72, 191, 148, 255) : Color.FromArgb(68, 145, 70, 255);

            headerBg = _lumenHeaderBrush;
            trackBg = _lumenTrackBrush;
            cardBg = _lumenCardBrush;
            cardHoverBg = _lumenCardHoverBrush;
            chipBg = _lumenChipBrush;
            railBg = _lumenRailBrush;
            chatBg = _lumenChatBrush;
            watchSheetBg = _lumenWatchSheetBrush;
            surfaceBorder = _lumenBorderBrush;
        }
        else
        {
            // Non-Lumen (Mica, MicaAlt, Acrylic, Solid, BackdropStudio): reuse cached mutable brushes for subtle purple sheet washes.
            cardBg = ResolveAppBrush("CardBackgroundFillColorDefaultBrush", isDark ? Color.FromArgb(212, 46, 46, 53) : Color.FromArgb(255, 255, 255, 255));
            cardHoverBg = ResolveAppBrush("CardBackgroundFillColorSecondaryBrush", isDark ? Color.FromArgb(196, 38, 38, 44) : Color.FromArgb(236, 245, 246, 250));
            trackBg = ResolveAppBrush("ControlFillColorDefaultBrush", isDark ? Color.FromArgb(220, 56, 56, 64) : Color.FromArgb(255, 248, 249, 252));
            chipBg = ResolveAppBrush("ControlFillColorSecondaryBrush", isDark ? Color.FromArgb(232, 66, 66, 75) : Color.FromArgb(255, 239, 241, 246));
            surfaceBorder = ResolveAppBrush("CardStrokeColorDefaultBrush", isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            headerBg = TransparentStaticBrush;
            railBg = cardBg;
            _lumenChatBrush.Color = isDark ? Color.FromArgb(218, 32, 20, 54) : Color.FromArgb(232, 240, 233, 255);
            _lumenWatchSheetBrush.Color = isDark ? Color.FromArgb(216, 35, 18, 62) : Color.FromArgb(228, 232, 220, 255);
            chatBg = _lumenChatBrush;
            watchSheetBg = _lumenWatchSheetBrush;
        }

        PageRoot.Resources["TwitchHeaderSurfaceBrush"] = headerBg;
        PageRoot.Resources["TwitchTrackSurfaceBrush"] = trackBg;
        PageRoot.Resources["TwitchCardSurfaceBrush"] = cardBg;
        PageRoot.Resources["TwitchCardHoverBrush"] = cardHoverBg;
        PageRoot.Resources["TwitchChipSurfaceBrush"] = chipBg;
        PageRoot.Resources["TwitchRailSurfaceBrush"] = railBg;
        PageRoot.Resources["TwitchChatSurfaceBrush"] = chatBg;
        PageRoot.Resources["TwitchWatchSheetBrush"] = watchSheetBg;
        PageRoot.Resources["TwitchSurfaceBorderBrush"] = surfaceBorder;

        TwitchHeaderBar.Background = headerBg;
        TwitchHeaderBar.BorderBrush = surfaceBorder;
        QuickSettingsBtn.BorderBrush = _isSettingsOpen ? _twitchAccentBrush : surfaceBorder;
        FollowedLiveRail.Background = railBg;
        FollowedLiveRail.BorderBrush = surfaceBorder;
        WatchMetaSheet.Background = watchSheetBg;
        WatchMetaSheet.BorderBrush = surfaceBorder;
        WatchTitleText.Foreground = isHighContrast
            ? ResolveAppBrush("SystemControlForegroundBaseHighBrush", Color.FromArgb(255, 255, 255, 255))
            : (isDark ? WatchTitleDarkBrush : WatchTitleLightBrush);
        ApplyTwitchTintedSectionsTheme(isHighContrast);
        NativeChatPanel.ApplySurfaceBrushes(chatBg, surfaceBorder);
        WebDockedChatPanel.ApplySurfaceBrushes(chatBg, surfaceBorder);
        MultiStreamPanel.ApplySurfaceBrushes(isHighContrast ? headerBg : watchSheetBg, surfaceBorder);
    }

    private void ApplyTwitchTintedSectionsTheme(bool isHighContrast)
    {
        // Option A: remove forced RequestedTheme="Dark" locks; let ThemeDictionaries drive Light/Dark/HighContrast cleanly.
        Brush hcBg = ResolveAppBrush("SystemControlBackgroundChromeMediumBrush", Color.FromArgb(255, 0, 0, 0));
        Brush hcBorder = ResolveAppBrush("SystemControlForegroundBaseHighBrush", Color.FromArgb(255, 255, 255, 255));

        foreach (Border section in new[] { TwitchTintedSectionFilters, FlyoutModeBadgeBorder, TwitchTintedSectionMetrics, TwitchTintedSectionAccount })
        {
            section.RequestedTheme = ElementTheme.Default;
            if (isHighContrast)
            {
                section.Background = hcBg;
                section.BorderBrush = hcBorder;
            }
            else
            {
                section.ClearValue(Border.BackgroundProperty);
                section.ClearValue(Border.BorderBrushProperty);
            }
        }
        TwitchTintedSectionFiltersFooter.RequestedTheme = ElementTheme.Default;

        NativeChatPanel.ApplyTintedSectionHighContrast(isHighContrast, hcBg, hcBorder);
        WebDockedChatPanel.ApplyTintedSectionHighContrast(isHighContrast, hcBg, hcBorder);
    }

    private Brush ResolveAppBrush(string key, Color fallback)
    {
        ElementTheme effective = ThemeHelper.GetEffectiveElementTheme();
        string dictKey = LumenVideoFrameService.IsHighContrastActive
            ? "HighContrast"
            : (effective == ElementTheme.Light ? "Light" : "Default");
        if (PageRoot?.Resources?.ThemeDictionaries != null &&
            PageRoot.Resources.ThemeDictionaries.TryGetValue(dictKey, out object? localDictObj) &&
            localDictObj is ResourceDictionary localDict &&
            localDict.TryGetValue(key, out object? localVal) &&
            localVal is Brush localBrush)
        {
            return localBrush;
        }
        if (Application.Current?.Resources?.ThemeDictionaries != null &&
            Application.Current.Resources.ThemeDictionaries.TryGetValue(dictKey, out object? appDictObj) &&
            appDictObj is ResourceDictionary appDict &&
            appDict.TryGetValue(key, out object? appVal) &&
            appVal is Brush appBrush)
        {
            return appBrush;
        }
        if (Application.Current?.Resources != null &&
            Application.Current.Resources.TryGetValue(key, out object? val) &&
            val is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(fallback);
    }

    private static bool IsEffectiveDarkTheme() => !ThemeHelper.ResolveIsLight(ThemeHelper.GetEffectiveElementTheme());

    private async Task ActivateCurrentModeAsync()
    {
        try
        {
            _activateStartMs = _launchSw.ElapsedMilliseconds;
            await _viewModel.InitializeAsync();
            if (_isDisposed) return;
            _vmInitEndMs = _launchSw.ElapsedMilliseconds;

            if (_viewModel.IsWebMode)
            {
                await EnsureWebModeActiveAsync(_currentWebTargetUrl);
                LogTwitchLaunchProfile("WebActivated");
            }
            else
            {
                DisposeWebView();
                SyncUiFromViewModel();
                _firstSyncMs = _launchSw.ElapsedMilliseconds;
                SyncAutoRefreshTimer();
                if (_viewModel.IsWatchView && _viewModel.CurrentRoute != null && !_isPipActive &&
                    _viewModel.MultiStreamMode == TwitchMultiStreamMode.Single)
                {
                    await EmbedPlayer.LoadRouteAsync(_viewModel.CurrentRoute, IsEffectiveDarkTheme());
                    LogTwitchLaunchProfile("WatchEmbedNav");
                }
                else
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (!_isDisposed)
                        {
                            LogTwitchLaunchProfile("HomeFirstPaint");
                        }
                    });
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void LogTwitchLaunchProfile(string stage)
    {
        if (_launchHomeLogged) return;
        _launchHomeLogged = true;
        long totalMs = _launchSw.ElapsedMilliseconds;
        LumiereDiagnosticsLogger.Log(
            $"[TwitchLaunchProfile][{_launchKind}] Stage={stage} | TotalToHome={totalMs}ms | Mode={_viewModel.CurrentMode} | SignedIn={_viewModel.IsSignedIn} | View={_viewModel.ActiveNativeView} | Live={_viewModel.LiveStreams.Count} | FollowedLive={_viewModel.FollowedLiveStreams.Count} | Recent={_viewModel.RecentWatches.Count} | FavCats={_viewModel.HomeFavoriteCategoryStreams.Count} | Ctor.InitComp={_ctorInitCompMs}ms | Ctor.End={_ctorEndMs}ms | NavTo={_navToMs}ms | Loaded={_loadedMs}ms | Activate.Start={_activateStartMs}ms | VmInit.End={_vmInitEndMs}ms | FirstSync.End={_firstSyncMs}ms");
    }

    private async Task InitializeNativeAndRouteAsync(TwitchRoute route)
    {
        try
        {
            DisposeWebView();
            await _viewModel.InitializeAsync();
            if (_isDisposed) return;
            await _viewModel.NavigateToRouteAsync(route, pushToStack: false);
            SyncUiFromViewModel();
            SyncAutoRefreshTimer();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnModeSwitchRequested(object? sender, TwitchViewMode targetMode) => _ = ExecuteModeSwitchAsync(targetMode);

    private async Task ExecuteModeSwitchAsync(TwitchViewMode targetMode, TwitchRoute? explicitRoute = null)
    {
        if (_isDisposed || _isSwitchingMode) return;
        _isSwitchingMode = true;
        try
        {
            // Dispose contextual drawer on every mode switch so two WebView2s never coexist.
            HybridWebDrawer.DisposeDrawer();

            if (targetMode == TwitchViewMode.Web)
            {
                TwitchRoute? route = explicitRoute ?? _viewModel.CurrentRoute;
                if (explicitRoute == null && route?.Kind == TwitchRouteKind.Video)
                {
                    double? sec = await EmbedPlayer.TryGetCurrentTimeSecondsAsync();
                    if (_isDisposed) return;
                    if (sec is > 0) route = route with { TimestampSeconds = (int)Math.Floor(sec.Value) };
                }

                string webUrl = TwitchUrlHelper.ToWebUrl(route);
                _currentWebTargetUrl = webUrl;

                // Single-active-WebView2 invariant: close PiP & dispose Native embed player(s) before starting Web.
                CloseActivePipWindow();
                _pipWindow = null;
                _isPipActive = false;
                DisposeActiveNativePlayers();
                if (!_viewModel.IsDockChatOpenInWebMode || route?.Kind != TwitchRouteKind.Channel)
                {
                    await _viewModel.DisconnectChatAsync();
                }
                if (_isDisposed) return;

                _viewModel.CommitMode(TwitchViewMode.Web);
                SyncChatPanelBindings();
                SyncUiFromViewModel();
                SyncAutoRefreshTimer();
                await EnsureWebModeActiveAsync(webUrl);
            }
            else
            {
                // ToS-clean URL-only handoff (zero DOM inspection).
                TwitchRoute parsed = TwitchUrlHelper.ParseUrl(_currentWebTargetUrl);
                DisposeWebView();

                _viewModel.CommitMode(TwitchViewMode.Native);
                SyncChatPanelBindings();
                SyncUiFromViewModel();
                SyncAutoRefreshTimer();
                await _viewModel.NavigateToRouteAsync(parsed, pushToStack: false);
                if (!_isDisposed) App.MainWindowInstance?.UpdateBackButtonState();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        finally
        {
            _isSwitchingMode = false;
        }
    }

    private void OnEmbedRouteRequested(object? sender, TwitchRoute route)
    {
        if (_isDisposed || !_viewModel.IsNativeMode) return;
        if (_isPipActive || _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single) return;
        _ = EmbedPlayer.LoadRouteAsync(route, IsEffectiveDarkTheme());
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            SyncAutoRefreshTimer();
            App.MainWindowInstance?.UpdateBackButtonState();
        });
    }

    private void OnEmbedFallbackChanged(object? sender, bool isLocalFallback)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!_isDisposed) _viewModel.SetEmbedSourceSummary(isLocalFallback);
        });
    }

    private async Task GoBackNativeAsync()
    {
        try
        {
            bool popped = await _viewModel.PopNativeBackStackAsync();
            if (!popped) return;
            if (!_viewModel.IsWatchView) DisposeActiveNativePlayers();
            SyncUiFromViewModel();
            SyncAutoRefreshTimer();
            App.MainWindowInstance?.UpdateBackButtonState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isDisposed) return;
        switch (e.PropertyName)
        {
            case nameof(TwitchViewModel.ActiveFilterCount):
            case nameof(TwitchViewModel.HasActiveFilters):
            case nameof(TwitchViewModel.SelectedLanguageCode):
            case nameof(TwitchViewModel.SearchLiveOnly):
                _dirtyFilterBadge = true;
                break;

            case nameof(TwitchViewModel.CompactCards):
                _dirtyFilterBadge = true;
                _dirtyFullSync = true;
                break;

            case nameof(TwitchViewModel.SelectedVodType):
            case nameof(TwitchViewModel.SelectedClipRange):
                _dirtyWatchChips = true;
                break;

            case nameof(TwitchViewModel.HeaderStatusSummary):
                _dirtyAccountHome = true;
                break;

            case nameof(TwitchViewModel.ChatConnectionState):
                _dirtyChat = true;
                _dirtyMetrics = true;
                if (_viewModel.ChatConnectionState == TwitchChatConnectionState.Connected && _viewModel.IsSignedIn)
                {
                    _ = _viewModel.LoadEmotePickerAsync();
                }
                break;

            case nameof(TwitchViewModel.ChatStatusText):
            case nameof(TwitchViewModel.ChatNoticeText):
            case nameof(TwitchViewModel.ShowNativeChatComposer):
                _dirtyChat = true;
                _dirtyMetrics = true;
                break;

            case nameof(TwitchViewModel.ReplyTargetMessage):
                _dirtyReplyBar = true;
                break;

            case nameof(TwitchViewModel.IsEmotePickerLoading):
            case nameof(TwitchViewModel.EmotePickerRequiresReauth):
                _dirtyEmotePicker = true;
                break;

            case nameof(TwitchViewModel.CacheSummaryText):
            case nameof(TwitchViewModel.LastRefreshedText):
            case nameof(TwitchViewModel.EmbedSourceSummary):
                _dirtyMetrics = true;
                break;

            case nameof(TwitchViewModel.WatchUptimeText):
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (_isDisposed || !_viewModel.IsWatchView) return;
                    WatchUptimeText.Text = _viewModel.WatchUptimeText;
                    bool hasUptime = !string.IsNullOrWhiteSpace(_viewModel.WatchUptimeText);
                    WatchUptimeText.Visibility = hasUptime ? Visibility.Visible : Visibility.Collapsed;
                    WatchUptimeSeparator.Visibility = hasUptime ? Visibility.Visible : Visibility.Collapsed;
                });
                return;

            case nameof(TwitchViewModel.WatchTitle):
            case nameof(TwitchViewModel.WatchBroadcasterName):
            case nameof(TwitchViewModel.WatchBroadcasterAvatarUrl):
            case nameof(TwitchViewModel.WatchCategoryName):
            case nameof(TwitchViewModel.WatchViewerCountText):
            case nameof(TwitchViewModel.WatchDescription):
            case nameof(TwitchViewModel.WatchIsLive):
            case nameof(TwitchViewModel.IsTheaterMode):
            case nameof(TwitchViewModel.WatchFollowRelationshipText):
            case nameof(TwitchViewModel.WatchSubscriptionBadgeText):
            case nameof(TwitchViewModel.WatchIsModerator):
            case nameof(TwitchViewModel.WatchBroadcasterType):
            case nameof(TwitchViewModel.HasMoreVods):
            case nameof(TwitchViewModel.WatchIsPinned):
            case nameof(TwitchViewModel.WatchIsNotificationMuted):
            case nameof(TwitchViewModel.WatchBroadcasterLogin):
            case nameof(TwitchViewModel.WatchBroadcasterId):
                _dirtyWatchMeta = true;
                break;

            case nameof(TwitchViewModel.AccountFirstHome):
            case nameof(TwitchViewModel.AccountHomeSummaryText):
            case nameof(TwitchViewModel.FavoriteCategoriesHeaderText):
            case nameof(TwitchViewModel.AccountScopesRequireReauth):
            case nameof(TwitchViewModel.SuggestedLanguageHint):
                _dirtyAccountHome = true;
                break;

            case nameof(TwitchViewModel.IsInitializingAuth):
            case nameof(TwitchViewModel.ShowSignInPrompt):
                _dirtySignInPrompt = true;
                break;

            case nameof(TwitchViewModel.IsLoading):
            case nameof(TwitchViewModel.HasError):
            case nameof(TwitchViewModel.ErrorMessage):
            case nameof(TwitchViewModel.CanLoadMore):
            case nameof(TwitchViewModel.ShowOfflineFollowed):
                _dirtyGridStatus = true;
                break;

            case nameof(TwitchViewModel.IsFollowedRailExpanded):
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (_isDisposed) return;
                    UpdateFollowedRailLayout();
                    UpdateWatchPlayerAspectHeight();
                });
                return;

            case nameof(TwitchViewModel.MultiStreamMode):
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!_isDisposed) _ = SyncMultiStreamUiAsync();
                });
                return;

            case nameof(TwitchViewModel.HandoffNotice):
            case nameof(TwitchViewModel.HasHandoffNotice):
                _dirtyInfoBar = true;
                break;

            case nameof(TwitchViewModel.AccountDisplayName):
            case nameof(TwitchViewModel.AccountAvatarUrl):
            case nameof(TwitchViewModel.DeviceUserCode):
            case nameof(TwitchViewModel.AuthStatusText):
            case nameof(TwitchViewModel.CurrentUser):
                _dirtyAccountFlyout = true;
                break;

            case nameof(TwitchViewModel.CurrentRoute):
            case nameof(TwitchViewModel.ActiveNativeView):
                _dirtyFullSync = true;
                break;

            default:
                _dirtyFullSync = true;
                break;
        }

        if (_uiSyncQueued) return;
        _uiSyncQueued = true;
        DispatcherQueue?.TryEnqueue(FlushDirtyUiSync);
    }

    private void FlushDirtyUiSync()
    {
        _uiSyncQueued = false;
        if (_isDisposed) return;

        bool full = _dirtyFullSync;
        bool watchMeta = _dirtyWatchMeta;
        bool chat = _dirtyChat;
        bool metrics = _dirtyMetrics;
        bool filterBadge = _dirtyFilterBadge;
        bool accountFlyout = _dirtyAccountFlyout;
        bool gridStatus = _dirtyGridStatus;
        bool infoBar = _dirtyInfoBar;
        bool accountHome = _dirtyAccountHome;
        bool signIn = _dirtySignInPrompt;
        bool watchChips = _dirtyWatchChips;
        bool emotes = _dirtyEmotePicker;
        bool reply = _dirtyReplyBar;

        _dirtyFullSync = _dirtyWatchMeta = _dirtyChat = _dirtyMetrics = _dirtyFilterBadge =
            _dirtyAccountFlyout = _dirtyGridStatus = _dirtyInfoBar = _dirtyAccountHome =
            _dirtySignInPrompt = _dirtyWatchChips = _dirtyEmotePicker = _dirtyReplyBar = false;

        if (full)
        {
            if (!_isSettingsOpen)
            {
                SyncUiFromViewModel();
            }
            UpdateDensityLayout();
            return;
        }

        if (filterBadge) UpdateFilterBadge();
        if (watchChips && !_isSettingsOpen) UpdateWatchFilterChipVisuals();
        if (chat && !_isSettingsOpen) UpdateChatPanels();
        if (metrics) UpdateMetricsFlyoutText();
        if (reply && !_isSettingsOpen)
        {
            if (_viewModel.IsNativeMode) NativeChatPanel.UpdateReplyBar(_viewModel.ReplyTargetMessage);
            else if (_viewModel.IsDockChatOpenInWebMode) WebDockedChatPanel.UpdateReplyBar(_viewModel.ReplyTargetMessage);
        }
        if (emotes && !_isSettingsOpen)
        {
            if (_viewModel.IsNativeMode) NativeChatPanel.UpdateEmotePicker(_viewModel.EmotePickerItems, _viewModel.IsEmotePickerLoading, _viewModel.EmotePickerRequiresReauth);
            else if (_viewModel.IsDockChatOpenInWebMode) WebDockedChatPanel.UpdateEmotePicker(_viewModel.EmotePickerItems, _viewModel.IsEmotePickerLoading, _viewModel.EmotePickerRequiresReauth);
        }
        if (watchMeta && !_isSettingsOpen) UpdateWatchMetaAndChat();
        if (accountHome)
        {
            UpdateAccountHomeVisibility();
            if (_isSettingsOpen) SyncTwitchSettingsAccountSection();
        }
        if (signIn)
        {
            SignInHeroPanel.Visibility = _viewModel.IsNativeMode && !_isSettingsOpen && _viewModel.ShowSignInPrompt
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        if (gridStatus && !_isSettingsOpen) UpdateGridStatusChrome();
        if (infoBar) UpdateInfoBarState();
        if (accountFlyout) UpdateAccountFlyoutState();
    }

    private void SetSearchBoxOpen(bool open)
    {
        Visibility next = open ? Visibility.Visible : Visibility.Collapsed;
        bool changed = TwitchSearchHost.Visibility != next || FiltersButton.Visibility != next;
        TwitchSearchHost.Visibility = next;
        FiltersButton.Visibility = next;
        if (changed)
        {
            NativeCenterControls.InvalidateMeasure();
            NativeCenterControls.InvalidateArrange();
        }
    }

    private void UpdateFilterBadge()
    {
        ActiveFiltersBadge.Visibility = _viewModel.HasActiveFilters ? Visibility.Visible : Visibility.Collapsed;
        ActiveFiltersCountText.Text = _viewModel.ActiveFilterCount.ToString();
    }

    private void UpdateInfoBarState()
    {
        TwitchInfoBar.Message = _viewModel.HandoffNotice;
        TwitchInfoBar.IsOpen = _viewModel.HasHandoffNotice;
        InfoBarWebActionBtn.Visibility = _viewModel.HasHandoffNotice && _viewModel.IsNativeMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAccountFlyoutState()
    {
        AccountBtnText.Text = _viewModel.AccountDisplayName;
        bool signedIn = _viewModel.IsSignedIn;
        AccountBtnIcon.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        AccountBtnAvatar.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        AccountBtnAvatar.DisplayName = _viewModel.AccountDisplayName;
        FlyoutModeBadge.Text = _viewModel.IsNativeMode ? "Native" : "Web";
        FlyoutSignedOutPanel.Visibility = !signedIn && !_viewModel.IsAwaitingActivation ? Visibility.Visible : Visibility.Collapsed;
        FlyoutActivationPanel.Visibility = _viewModel.IsAwaitingActivation ? Visibility.Visible : Visibility.Collapsed;
        FlyoutSignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        FlyoutClientIdPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        ActivationCodeText.Text = _viewModel.DeviceUserCode;
        HeroCodeText.Text = _viewModel.DeviceUserCode;
        HeroStatusText.Text = _viewModel.AuthStatusText;
        FlyoutAuthStatusText.Text = _viewModel.AuthStatusText;
        HeroActivationPanel.Visibility = _viewModel.IsAwaitingActivation ? Visibility.Visible : Visibility.Collapsed;
        HeroSignInBtn.IsEnabled = !_viewModel.IsAwaitingActivation;
        UpdateMetricsFlyoutText();

        if (_viewModel.CurrentUser != null)
        {
            FlyoutDisplayName.Text = _viewModel.CurrentUser.DisplayName;
            FlyoutLoginText.Text = "@" + _viewModel.CurrentUser.Login;
            FlyoutAvatar.DisplayName = _viewModel.CurrentUser.DisplayName;
            string nextUrl = _viewModel.CurrentUser.ProfileImageUrl ?? string.Empty;
            if (!string.Equals(_lastFlyoutAvatarUrl, nextUrl, StringComparison.Ordinal))
            {
                _lastFlyoutAvatarUrl = nextUrl;
                var bmp = TwitchDecodedImageConverter.SharedTwitch.GetOrCreate(nextUrl, 72, 72);
                FlyoutAvatar.ProfilePicture = bmp;
                AccountBtnAvatar.ProfilePicture = bmp;
            }
        }
        else if (!string.IsNullOrEmpty(_lastFlyoutAvatarUrl))
        {
            _lastFlyoutAvatarUrl = string.Empty;
            FlyoutAvatar.ProfilePicture = null;
            AccountBtnAvatar.ProfilePicture = null;
        }

        SyncTwitchSettingsAccountSection();
    }

    private void UpdateGridStatusChrome()
    {
        ShowOfflineToggle.Visibility = _viewModel.IsNativeMode && _viewModel.IsFollowingView ? Visibility.Visible : Visibility.Collapsed;
        ShowOfflineToggle.IsChecked = _viewModel.ShowOfflineFollowed;
        NativeLoadingRing.IsActive = _viewModel.IsLoading;
        NativeErrorText.Text = _viewModel.ErrorMessage;
        NativeErrorText.Visibility = _viewModel.HasError ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreBtn.Visibility = _viewModel.CanLoadMore ? Visibility.Visible : Visibility.Collapsed;
        if (_viewModel.IsNativeMode && _viewModel.IsGridView)
        {
            BindActiveGridSource();
        }
    }

    private void UpdateChatPanels()
    {
        if (_viewModel.IsNativeMode)
        {
            NativeChatPanel.UpdateState(_viewModel.ChatStatusText, _viewModel.ChatNoticeText, _viewModel.ShowNativeChatComposer, _viewModel.ChatConnectionState);
        }
        else
        {
            WebDockedChatPanel.UpdateState(_viewModel.ChatStatusText, _viewModel.ChatNoticeText, _viewModel.ShowNativeChatComposer, _viewModel.ChatConnectionState);
        }
    }

    private void SyncUiFromViewModel()
    {
        bool isNative = _viewModel.IsNativeMode;
        NativeRoot.Visibility = !_isSettingsOpen && isNative ? Visibility.Visible : Visibility.Collapsed;
        WebRoot.Visibility = !_isSettingsOpen && !isNative ? Visibility.Visible : Visibility.Collapsed;
        TwitchSettingsScrollViewer.Visibility = !_isFullscreen && _isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;
        NativeCenterControls.Visibility = isNative && !_isFullscreen ? Visibility.Visible : Visibility.Collapsed;
        SetSearchBoxOpen(isNative && !_isFullscreen && !_isSettingsOpen && _viewModel.IsSearchView);
        RefreshNativeBtn.Visibility = isNative && !_isSettingsOpen ? Visibility.Visible : Visibility.Collapsed;
        DockChatBtn.Visibility = !_isSettingsOpen && _viewModel.CanShowChatDockButton ? Visibility.Visible : Visibility.Collapsed;
        ShowOfflineToggle.Visibility = isNative && !_isSettingsOpen && _viewModel.IsFollowingView ? Visibility.Visible : Visibility.Collapsed;
        ShowOfflineToggle.IsChecked = _viewModel.ShowOfflineFollowed;
        QuickSettingsBtn.BorderBrush = _isSettingsOpen
            ? _twitchAccentBrush
            : (PageRoot.Resources.TryGetValue("TwitchSurfaceBorderBrush", out object? borderRes) && borderRes is Brush borderBrush
                ? borderBrush
                : _transparentBrush);

        UpdateModeToggleVisuals();
        UpdateSubNavVisuals();
        UpdateWatchFilterChipVisuals();
        UpdateDensityLayout();
        UpdateFilterBadge();
        UpdateAccountFlyoutState();
        UpdateInfoBarState();
        UpdateFollowedRailLayout();

        string nextSceneKey = $"{_isSettingsOpen}|{isNative}|{_viewModel.ShowNativeContent}|{_viewModel.IsGridView}|{_viewModel.ActiveNativeView}";
        if (!string.Equals(_lastSceneModeKey, nextSceneKey, StringComparison.Ordinal))
        {
            _lastSceneModeKey = nextSceneKey;
            SyncLumenSceneHost(clearStaleSnapshot: false);
        }

        string storedClientId = AppServices.Settings?.Current?.TwitchUserClientId ?? string.Empty;
        SyncClientIdBoxes(storedClientId, skipFocused: true);

        if (isNative)
        {
            SignInHeroPanel.Visibility = _viewModel.ShowSignInPrompt ? Visibility.Visible : Visibility.Collapsed;
            NativeGridScrollViewer.Visibility = _viewModel.ShowNativeContent && _viewModel.IsGridView ? Visibility.Visible : Visibility.Collapsed;
            NativeWatchPanel.Visibility = _viewModel.IsWatchView ? Visibility.Visible : Visibility.Collapsed;

            NativeLoadingRing.IsActive = _viewModel.IsLoading;
            NativeErrorText.Text = _viewModel.ErrorMessage;
            NativeErrorText.Visibility = _viewModel.HasError ? Visibility.Visible : Visibility.Collapsed;
            LoadMoreBtn.Visibility = _viewModel.CanLoadMore ? Visibility.Visible : Visibility.Collapsed;

            BindActiveGridSource();
            UpdateWatchMetaAndChat();
        }
        else
        {
            bool showWebChat = !_isFullscreen && _viewModel.IsDockChatOpenInWebMode && _viewModel.CurrentRoute?.Kind == TwitchRouteKind.Channel;
            WebDockedChatHost.Visibility = showWebChat ? Visibility.Visible : Visibility.Collapsed;
            WebChatColumn.Width = showWebChat ? new GridLength(356) : new GridLength(0);
            WebDockedChatPanel.UpdateState(_viewModel.ChatStatusText, _viewModel.ChatNoticeText, _viewModel.ShowNativeChatComposer, _viewModel.ChatConnectionState);
        }
    }

    private void UpdateMetricsFlyoutText()
    {
        MetricChatStateText.Text = _viewModel.ChatStatusText;
        MetricEmbedSourceText.Text = _viewModel.EmbedSourceSummary;
        MetricCacheText.Text = _viewModel.CacheSummaryText;
        MetricLastSyncText.Text = _viewModel.LastRefreshedText;
    }

    private void UpdateDensityLayout()
    {
        bool compact = _viewModel.CompactCards;
        StreamsGridLayout.MinItemWidth = compact ? 228 : 280;
        StreamsGridLayout.MinItemHeight = compact ? 224 : 252;
        StreamsGridLayout.MinColumnSpacing = compact ? 12 : 16;
        StreamsGridLayout.MinRowSpacing = compact ? 12 : 16;
        SkeletonGridLayout.ItemWidth = compact ? 240 : 296;
        SkeletonGridLayout.ItemHeight = compact ? 224 : 252;
    }

    private void BindActiveGridSource()
    {
        StreamsRepeater.Visibility = Visibility.Collapsed;
        CategoriesRepeater.Visibility = Visibility.Collapsed;
        SearchResultsPanel.Visibility = Visibility.Collapsed;
        OfflineFollowedSection.Visibility = Visibility.Collapsed;
        BookmarksSection.Visibility = Visibility.Collapsed;
        AccountHomeSectionsPanel.Visibility = Visibility.Collapsed;
        SkeletonLoadingPanel.Visibility = Visibility.Collapsed;
        EmptyGridCard.Visibility = Visibility.Collapsed;

        switch (_viewModel.ActiveNativeView)
        {
            case TwitchNativeViewKind.Live:
                bool accountHome = _viewModel.IsSignedIn && _viewModel.AccountFirstHome;
                SectionHeadingText.Text = accountHome ? "Discover Live" : "Live Channels";
                if (_viewModel.IsLoading && _viewModel.LiveStreams.Count == 0)
                {
                    SkeletonLoadingPanel.Visibility = Visibility.Visible;
                    return;
                }
                UpdateAccountHomeVisibility();
                if (!ReferenceEquals(StreamsRepeater.ItemsSource, _viewModel.LiveStreams))
                    StreamsRepeater.ItemsSource = _viewModel.LiveStreams;
                StreamsRepeater.Visibility = Visibility.Visible;
                if (!_viewModel.IsLoading && _viewModel.LiveStreams.Count == 0)
                {
                    EmptyGridText.Text = "No live channels matched your filters.";
                    EmptyGridCard.Visibility = Visibility.Visible;
                }
                break;

            case TwitchNativeViewKind.Following:
                SectionHeadingText.Text = "Followed Channels";
                if (_viewModel.IsLoading && _viewModel.FollowedLiveStreams.Count == 0)
                {
                    SkeletonLoadingPanel.Visibility = Visibility.Visible;
                    return;
                }
                if (!ReferenceEquals(StreamsRepeater.ItemsSource, _viewModel.FollowedLiveStreams))
                    StreamsRepeater.ItemsSource = _viewModel.FollowedLiveStreams;
                StreamsRepeater.Visibility = Visibility.Visible;
                OfflineFollowedSection.Visibility = _viewModel.ShowOfflineFollowed && _viewModel.OfflineFollowedChannels.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                BookmarksSection.Visibility = _viewModel.VodBookmarks.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                if (!_viewModel.IsLoading && _viewModel.FollowedLiveStreams.Count == 0 && !_viewModel.ShowOfflineFollowed && _viewModel.VodBookmarks.Count == 0)
                {
                    EmptyGridText.Text = "None of your followed channels are live right now.";
                    EmptyGridCard.Visibility = Visibility.Visible;
                }
                break;

            case TwitchNativeViewKind.Category:
                SectionHeadingText.Text = string.IsNullOrWhiteSpace(_viewModel.ActiveCategoryName) ? "Category" : _viewModel.ActiveCategoryName;
                if (_viewModel.IsLoading && _viewModel.CategoryStreams.Count == 0)
                {
                    SkeletonLoadingPanel.Visibility = Visibility.Visible;
                    return;
                }
                if (!ReferenceEquals(StreamsRepeater.ItemsSource, _viewModel.CategoryStreams))
                    StreamsRepeater.ItemsSource = _viewModel.CategoryStreams;
                StreamsRepeater.Visibility = Visibility.Visible;
                if (!_viewModel.IsLoading && _viewModel.CategoryStreams.Count == 0)
                {
                    EmptyGridText.Text = "No live streams in this category right now.";
                    EmptyGridCard.Visibility = Visibility.Visible;
                }
                break;

            case TwitchNativeViewKind.Browse:
                SectionHeadingText.Text = "Browse Categories";
                if (_viewModel.IsLoading && _viewModel.TopCategories.Count == 0)
                {
                    SkeletonLoadingPanel.Visibility = Visibility.Visible;
                    return;
                }
                CategoriesRepeater.Visibility = Visibility.Visible;
                if (!_viewModel.IsLoading && _viewModel.TopCategories.Count == 0)
                {
                    EmptyGridText.Text = "No categories returned.";
                    EmptyGridCard.Visibility = Visibility.Visible;
                }
                break;

            case TwitchNativeViewKind.Search:
                SectionHeadingText.Text = string.IsNullOrWhiteSpace(_viewModel.SearchQuery)
                    ? "Search Twitch"
                    : $"Results for \"{_viewModel.SearchQuery}\"";
                SearchResultsPanel.Visibility = Visibility.Visible;
                break;
        }

        if (LumenUiBackdropService.Instance.IsThemeActive && HasActiveSceneScrollViewer())
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_isDisposed && HasActiveSceneScrollViewer())
                {
                    _sceneHost.MarkDirty();
                }
            });
        }
    }

    private void UpdateWatchMetaAndChat()
    {
        if (!_viewModel.IsWatchView) return;

        WatchTitleText.Text = string.IsNullOrWhiteSpace(_viewModel.WatchTitle) ? _viewModel.WatchBroadcasterName : _viewModel.WatchTitle;
        WatchBroadcasterText.Text = _viewModel.WatchBroadcasterName;
        WatchLiveBadge.Visibility = _viewModel.IsWatchChannelView && _viewModel.WatchIsLive ? Visibility.Visible : Visibility.Collapsed;
        WatchCategoryChipBtn.Content = string.IsNullOrWhiteSpace(_viewModel.WatchCategoryName) ? "Twitch" : _viewModel.WatchCategoryName;
        WatchCategoryChipBtn.Visibility = string.IsNullOrWhiteSpace(_viewModel.WatchCategoryName) ? Visibility.Collapsed : Visibility.Visible;
        WatchViewersText.Text = _viewModel.WatchViewerCountText;
        WatchViewersSeparator.Visibility = !string.IsNullOrWhiteSpace(_viewModel.WatchViewerCountText) ? Visibility.Visible : Visibility.Collapsed;
        WatchUptimeText.Text = _viewModel.WatchUptimeText;
        bool hasUptime = !string.IsNullOrWhiteSpace(_viewModel.WatchUptimeText);
        WatchUptimeText.Visibility = hasUptime ? Visibility.Visible : Visibility.Collapsed;
        WatchUptimeSeparator.Visibility = hasUptime ? Visibility.Visible : Visibility.Collapsed;
        WatchAboutText.Text = string.IsNullOrWhiteSpace(_viewModel.WatchDescription) ? "No channel bio available." : _viewModel.WatchDescription;

        WatchAvatar.DisplayName = _viewModel.WatchBroadcasterName;
        string watchAvatarUrl = _viewModel.WatchBroadcasterAvatarUrl ?? string.Empty;
        if (!string.Equals(_lastWatchAvatarUrl, watchAvatarUrl, StringComparison.Ordinal))
        {
            _lastWatchAvatarUrl = watchAvatarUrl;
            WatchAvatar.ProfilePicture = TwitchDecodedImageConverter.SharedTwitch.GetOrCreate(watchAvatarUrl, 96, 96);
        }

        ChannelPivot.Visibility = _viewModel.IsWatchChannelView ? Visibility.Visible : Visibility.Collapsed;
        BookmarkVodBtn.Visibility = _viewModel.IsWatchVideoView ? Visibility.Visible : Visibility.Collapsed;
        MultiStreamBtn.Visibility = _viewModel.IsWatchChannelView ? Visibility.Visible : Visibility.Collapsed;
        WatchPinBtn.Visibility = _viewModel.IsWatchChannelView ? Visibility.Visible : Visibility.Collapsed;
        WatchPinIcon.Foreground = _viewModel.WatchIsPinned
            ? _twitchAccentBrush
            : ResolveAppBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 255, 255, 255));
        string pinLabel = _viewModel.WatchIsPinned ? "Unpin streamer" : "Pin streamer to top";
        ToolTipService.SetToolTip(WatchPinBtn, pinLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(WatchPinBtn, pinLabel);
        WatchMuteAlertsMenuItem.Text = _viewModel.WatchIsNotificationMuted ? "Unmute go-live alerts" : "Mute go-live alerts";

        bool hasFollowText = _viewModel.IsWatchChannelView && !string.IsNullOrWhiteSpace(_viewModel.WatchFollowRelationshipText);
        WatchFollowPill.Visibility = hasFollowText ? Visibility.Visible : Visibility.Collapsed;
        WatchFollowPillText.Text = _viewModel.WatchFollowRelationshipText;

        bool hasSubText = _viewModel.IsWatchChannelView && !string.IsNullOrWhiteSpace(_viewModel.WatchSubscriptionBadgeText);
        WatchSubPill.Visibility = hasSubText ? Visibility.Visible : Visibility.Collapsed;

        bool hasBroadcasterType = _viewModel.IsWatchChannelView && !string.IsNullOrWhiteSpace(_viewModel.WatchBroadcasterType);
        WatchPartnerPill.Visibility = hasBroadcasterType ? Visibility.Visible : Visibility.Collapsed;
        WatchPartnerPillText.Text = _viewModel.WatchBroadcasterType.ToUpperInvariant();
        LoadMoreVodsBtn.Visibility = _viewModel.HasMoreVods ? Visibility.Visible : Visibility.Collapsed;
        WatchSubPillText.Text = _viewModel.WatchSubscriptionBadgeText;

        WatchModPill.Visibility = _viewModel.IsWatchChannelView && _viewModel.WatchIsModerator ? Visibility.Visible : Visibility.Collapsed;
        bool isSplit = _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2;
        EmbedPlayer.Visibility = !_isPipActive && !isSplit ? Visibility.Visible : Visibility.Collapsed;
        MultiStreamPanel.Visibility = !_isPipActive && isSplit ? Visibility.Visible : Visibility.Collapsed;
        PipActivePlaceholder.Visibility = _isPipActive ? Visibility.Visible : Visibility.Collapsed;
        UpdateWatchEmptyStates();

        bool hideChat = _isFullscreen || _viewModel.IsTheaterMode;
        NativeChatHost.Visibility = hideChat ? Visibility.Collapsed : Visibility.Visible;
        if (hideChat || IsNarrowLayout)
        {
            NativeChatColumn.Width = new GridLength(0);
            NativeChatRow.Height = !hideChat && IsNarrowLayout ? new GridLength(300) : new GridLength(0);
        }
        else
        {
            NativeChatColumn.Width = new GridLength(356);
            NativeChatRow.Height = new GridLength(0);
        }

        NativeChatPanel.UpdateState(_viewModel.ChatStatusText, _viewModel.ChatNoticeText, _viewModel.ShowNativeChatComposer, _viewModel.ChatConnectionState);
        UpdateWatchGridMargins(hideChat);
        UpdateWatchPlayerAspectHeight();
    }

    private void UpdateWatchPlayerAspectHeight()
    {
        bool isSplit = _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2;
        if (_isFullscreen || !_viewModel.IsWatchView || isSplit || ActualWidth < 640 || ActualHeight < 480)
        {
            NativePlayerRow.MaxHeight = double.PositiveInfinity;
            NativePlayerRow.Height = new GridLength(1, GridUnitType.Star);
            WatchMetaRow.Height = new GridLength(1, GridUnitType.Auto);
            WatchMetaScroll.MaxHeight = _isFullscreen ? 0 : 320;
            return;
        }

        double railW = FollowedLiveRail.Visibility == Visibility.Visible ? FollowedRailColumn.Width.Value : 0.0;
        double chatW = NativeChatHost.Visibility == Visibility.Visible ? NativeChatColumn.Width.Value : 0.0;
        double playerMarginX = NativePlayerColumnGrid.Margin.Left + NativePlayerColumnGrid.Margin.Right;
        double playerColW = Math.Max(400.0, ActualWidth - railW - chatW - playerMarginX);
        double headerH = TwitchHeaderBar.ActualHeight > 0 ? TwitchHeaderBar.ActualHeight : 48.0;
        double infoH = TwitchInfoBar.IsOpen ? TwitchInfoBar.ActualHeight + 12.0 : 0.0;
        double availableH = Math.Max(300.0, ActualHeight - 48.0 - headerH - infoH - 36.0);
        double ideal16x9H = playerColW * 9.0 / 16.0;
        double desiredMetaH = _viewModel.IsWatchChannelView ? 336.0 : 140.0;
        double maxPlayerH = Math.Max(300.0, availableH - 120.0);
        double targetPlayerH = Math.Clamp(Math.Min(ideal16x9H, availableH - desiredMetaH), 300.0, maxPlayerH);

        NativePlayerRow.MaxHeight = targetPlayerH;
        NativePlayerRow.Height = new GridLength(targetPlayerH);
        WatchMetaRow.Height = new GridLength(1, GridUnitType.Star);
        WatchMetaScroll.MaxHeight = double.PositiveInfinity;
    }

    private void UpdateWatchEmptyStates()
    {
        VodEmptyText.Visibility = _viewModel.ChannelVideos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipEmptyText.Visibility = _viewModel.ChannelClips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnWatchMediaCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isDisposed) UpdateWatchEmptyStates();
        });
    }

    private void OnChannelPivotSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateWatchFilterChipVisuals();
    }

    private void OnEmbedStreamOfflineChanged(object? sender, bool isOffline)
    {
        if (!_isDisposed && isOffline && _viewModel.IsWatchChannelView)
        {
            _viewModel.WatchIsLive = false;
            _viewModel.WatchViewerCountText = "Offline";
            _viewModel.WatchUptimeText = string.Empty;
        }
    }

    private void UpdateModeToggleVisuals()
    {
        bool isNative = _viewModel.IsNativeMode;
        NativeModeBtn.Background = _transparentBrush;
        NativeModeBtn.Foreground = isNative ? _whiteBrush : _inactivePillTextBrush;
        WebModeBtn.Background = _transparentBrush;
        WebModeBtn.Foreground = !isNative ? _whiteBrush : _inactivePillTextBrush;
        AnimatePillThumb(ModePillTrack, ModePillThumb, ModePillThumbTransform, isNative ? NativeModeBtn : WebModeBtn, animate: true);
    }

    private void UpdateSubNavVisuals()
    {
        Button activeBtn = _viewModel.IsFollowingView
            ? NavFollowingBtn
            : (_viewModel.IsBrowseView || _viewModel.IsCategoryView)
                ? NavBrowseBtn
                : _viewModel.IsSearchView
                    ? NavSearchBtn
                    : NavLiveBtn;

        StylePill(NavLiveBtn, ReferenceEquals(activeBtn, NavLiveBtn));
        StylePill(NavFollowingBtn, ReferenceEquals(activeBtn, NavFollowingBtn));
        StylePill(NavBrowseBtn, ReferenceEquals(activeBtn, NavBrowseBtn));
        StylePill(NavSearchBtn, ReferenceEquals(activeBtn, NavSearchBtn));
        AnimatePillThumb(SubNavPillTrack, SubNavPillThumb, SubNavPillThumbTransform, activeBtn, animate: true);

        void StylePill(Button btn, bool active)
        {
            btn.Background = _transparentBrush;
            btn.Foreground = active ? _whiteBrush : _inactivePillTextBrush;
        }
    }

    private void OnModePillTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        AnimatePillThumb(ModePillTrack, ModePillThumb, ModePillThumbTransform, _viewModel.IsNativeMode ? NativeModeBtn : WebModeBtn, animate: false);
    }

    private void OnSubNavPillTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Button activeBtn = _viewModel.IsFollowingView
            ? NavFollowingBtn
            : (_viewModel.IsBrowseView || _viewModel.IsCategoryView)
                ? NavBrowseBtn
                : _viewModel.IsSearchView
                    ? NavSearchBtn
                    : NavLiveBtn;
        AnimatePillThumb(SubNavPillTrack, SubNavPillThumb, SubNavPillThumbTransform, activeBtn, animate: false);
    }

    private void AnimatePillThumb(FrameworkElement track, Border thumb, TranslateTransform transform, Button target, bool animate)
    {
        if (target.ActualWidth <= 0 || track.ActualWidth <= 0)
        {
            return;
        }

        Point origin;
        try
        {
            origin = target.TransformToVisual(track).TransformPoint(new Point(0, 0));
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return;
        }

        double currentX = transform.X;
        double targetX = origin.X;
        double targetWidth = target.ActualWidth;
        bool reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !_uiSettings.AnimationsEnabled;
        bool isModeTrack = ReferenceEquals(track, ModePillTrack);

        Storyboard? activeSb = isModeTrack ? _modePillStoryboard : _subNavPillStoryboard;
        if (activeSb != null)
        {
            activeSb.Stop();
            if (isModeTrack) _modePillStoryboard = null;
            else _subNavPillStoryboard = null;
        }

        transform.X = currentX;
        thumb.Width = targetWidth;
        if (!animate || reduceMotion)
        {
            transform.X = targetX;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(180));
        var sb = new Storyboard();

        // Compositor-only X animation (zero EnableDependentAnimation layout thrash per frame).
        var xAnim = new DoubleAnimation { From = currentX, To = targetX, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(xAnim, transform);
        Storyboard.SetTargetProperty(xAnim, "X");

        sb.Children.Add(xAnim);
        sb.Completed += (_, _) =>
        {
            if (isModeTrack && ReferenceEquals(_modePillStoryboard, sb)) _modePillStoryboard = null;
            else if (!isModeTrack && ReferenceEquals(_subNavPillStoryboard, sb)) _subNavPillStoryboard = null;
        };
        if (isModeTrack) _modePillStoryboard = sb;
        else _subNavPillStoryboard = sb;
        sb.Begin();
    }

    private void UpdateAccountHomeVisibility()
    {
        bool show = _viewModel.IsNativeMode && _viewModel.IsLiveView && _viewModel.IsSignedIn && _viewModel.AccountFirstHome;
        AccountHomeSectionsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        AccountHomeSummaryTextBlock.Text = string.IsNullOrWhiteSpace(_viewModel.AccountHomeSummaryText)
            ? $"Welcome back, {_viewModel.AccountDisplayName}"
            : _viewModel.AccountHomeSummaryText;
        HomeReauthHintBtn.Visibility = _viewModel.AccountScopesRequireReauth ? Visibility.Visible : Visibility.Collapsed;
        HomeFollowedLiveSection.Visibility = _viewModel.FollowedLiveStreams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeRecentWatchesSection.Visibility = _viewModel.RecentWatches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeFavoriteCategoriesHeader.Text = _viewModel.FavoriteCategoriesHeaderText;
        HomeFavoriteCategoriesSection.Visibility = _viewModel.HomeFavoriteCategoryStreams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFollowedLiveStreamsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isDisposed)
            {
                UpdateFollowedRailLayout();
                UpdateAccountHomeVisibility();
            }
        });
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isDisposed)
        {
            UpdateFollowedRailLayout();
            UpdateWatchGridMargins(_isFullscreen || _viewModel.IsTheaterMode);
            UpdateWatchPlayerAspectHeight();
        }
    }

    private void UpdateFollowedRailLayout()
    {
        bool hasLiveFollowed = _viewModel.FollowedLiveStreams.Count > 0;
        bool showRail = _viewModel.IsNativeMode && _viewModel.IsSignedIn && hasLiveFollowed && !_isFullscreen && ActualWidth >= 860;
        if (!showRail)
        {
            FollowedLiveRail.Visibility = Visibility.Collapsed;
            FollowedRailColumn.Width = new GridLength(0);
            return;
        }

        bool expanded = _viewModel.IsFollowedRailExpanded;
        FollowedLiveRail.Visibility = Visibility.Visible;
        FollowedLiveRail.VerticalAlignment = expanded ? VerticalAlignment.Top : VerticalAlignment.Center;
        FollowedRailColumn.Width = new GridLength(expanded ? 236 : 66);
        FollowedRailHeaderPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        FollowedRailCountText.Text = _viewModel.FollowedLiveStreams.Count.ToString();
        FollowedRailDivider.Margin = expanded ? new Thickness(10, 0, 10, 0) : new Thickness(8, 0, 8, 0);
        Grid.SetColumn(FollowedRailToggleBtn, expanded ? 1 : 0);
        Grid.SetColumnSpan(FollowedRailToggleBtn, expanded ? 1 : 2);
        FollowedRailToggleBtn.HorizontalAlignment = expanded ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        FollowedRailChevron.Glyph = expanded ? "\uE76B" : "\uE76C";
    }

    private void UpdateWatchFilterChipVisuals()
    {
        StyleChip(VodArchiveChip, _viewModel.SelectedVodType == "archive");
        StyleChip(VodHighlightChip, _viewModel.SelectedVodType == "highlight");
        StyleChip(VodUploadChip, _viewModel.SelectedVodType == "upload");
        StyleChip(Clip24hChip, _viewModel.SelectedClipRange == TwitchClipTimeRange.Last24Hours);
        StyleChip(Clip7dChip, _viewModel.SelectedClipRange == TwitchClipTimeRange.Last7Days);
        StyleChip(Clip30dChip, _viewModel.SelectedClipRange == TwitchClipTimeRange.Last30Days);
        StyleChip(ClipAllChip, _viewModel.SelectedClipRange == TwitchClipTimeRange.All);

        void StyleChip(Button btn, bool active)
        {
            btn.Background = active ? _twitchAccentBrush : _inactiveChipBgBrush;
            btn.Foreground = active ? _whiteBrush : _inactiveChipFgBrush;
        }
    }

    private void StartUptimeTimer()
    {
        _uptimeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _uptimeTimer.Tick -= OnUptimeTick;
        _uptimeTimer.Tick += OnUptimeTick;
        if (!_uptimeTimer.IsEnabled)
        {
            _uptimeTimer.Start();
        }
    }

    private void OnUptimeTick(object? sender, object e)
    {
        if (!_isDisposed && _viewModel.IsNativeMode)
        {
            _viewModel.RefreshVisibleUptimes();
        }
    }

    private void SyncAutoRefreshTimer()
    {
        bool shouldRun = !_isDisposed &&
                         _viewModel.IsNativeMode &&
                         _viewModel.IsSignedIn &&
                         _viewModel.AutoRefreshSeconds > 0 &&
                         (_viewModel.IsLiveView || _viewModel.IsFollowingView);

        if (!shouldRun)
        {
            _autoRefreshTimer?.Stop();
            return;
        }

        _autoRefreshTimer ??= new DispatcherTimer();
        _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        _autoRefreshTimer.Tick += OnAutoRefreshTick;
        _autoRefreshTimer.Interval = TimeSpan.FromSeconds(_viewModel.AutoRefreshSeconds);
        if (!_autoRefreshTimer.IsEnabled)
        {
            _autoRefreshTimer.Start();
        }
    }

    private async void OnAutoRefreshTick(object? sender, object e)
    {
        try
        {
            if (!_isDisposed && _viewModel.IsNativeMode && (_viewModel.IsLiveView || _viewModel.IsFollowingView))
            {
                await _viewModel.RefreshAsync();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    // ── WebView2 Lifecycle (Single-Active Engine via Shared StreamingWebViewHost) ─

    private Task EnsureWebModeActiveAsync(string targetUrl)
    {
        if (_isDisposed) return Task.CompletedTask;
        _currentWebTargetUrl = string.IsNullOrWhiteSpace(targetUrl) ? TwitchUrlHelper.TwitchHomeUrl : targetUrl;
        WebLoadingRing.IsActive = true;
        if (_webHost != null)
        {
            _webHost.MarkActiveAndNavigateIfReady(_currentWebTargetUrl);
            return Task.CompletedTask;
        }

        _webHost = new StreamingWebViewHost(
            WebViewContainer,
            LoadingOverlay,
            ErrorOverlay,
            DispatcherQueue,
            () => _currentWebTargetUrl,
            SetFullscreenPresentation,
            "TwitchWeb",
            onSourceChanged: HandleWebViewSourceChanged,
            onLoadingChanged: isLoading =>
            {
                if (!_isDisposed)
                {
                    WebLoadingRing.IsActive = isLoading && WebRoot.Visibility == Visibility.Visible;
                }
            });
        return _webHost.InitializeAsync();
    }

    private void HandleWebViewSourceChanged(string url)
    {
        if (_isDisposed || !_viewModel.IsWebMode) return;
        _currentWebTargetUrl = string.IsNullOrWhiteSpace(url) ? TwitchUrlHelper.TwitchHomeUrl : url;
        TwitchRoute route = TwitchUrlHelper.ParseUrl(_currentWebTargetUrl);
        _viewModel.CurrentRoute = route;
        SyncChatPanelBindings();
        if (_viewModel.IsDockChatOpenInWebMode && route.Kind == TwitchRouteKind.Channel && !string.IsNullOrWhiteSpace(route.ChannelLogin))
        {
            _ = _viewModel.ConnectChatForWebChannelAsync(route.ChannelLogin);
        }
        else if (_viewModel.IsDockChatOpenInWebMode && route.Kind != TwitchRouteKind.Channel)
        {
            _ = _viewModel.DisconnectChatAsync();
        }
        WebLoadingRing.IsActive = LoadingOverlay.Visibility == Visibility.Visible && WebRoot.Visibility == Visibility.Visible;
        UpdateMetricsFlyoutText();
    }

    private void DisposeWebView()
    {
        WebLoadingRing.IsActive = false;
        _webHost?.Dispose();
        _webHost = null;
    }

    private void CleanupTransientResources()
    {
        if (_transientCleaned) return;
        _transientCleaned = true;
        _isDisposed = true;
        _uiSyncQueued = false;
        _modePillStoryboard?.Stop();
        _subNavPillStoryboard?.Stop();
        _modePillStoryboard = null;
        _subNavPillStoryboard = null;
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        if (_appWindow != null)
        {
            _appWindow.Changed -= OnHostAppWindowChanged;
            _appWindow = null;
        }
        if (_autoRefreshTimer != null)
        {
            _autoRefreshTimer.Stop();
            _autoRefreshTimer.Tick -= OnAutoRefreshTick;
        }
        if (_uptimeTimer != null)
        {
            _uptimeTimer.Stop();
            _uptimeTimer.Tick -= OnUptimeTick;
        }

        if (_isFullscreen)
        {
            SetFullscreenPresentation(false);
        }
        PageContent.Margin = new Thickness(0, 48, 0, 0);
        WebRoot.Margin = new Thickness(0, 12, 0, 0);
        if (StreamingWebViewHelper.ShouldExitFullscreenOnDispose())
        {
            App.MainWindowInstance?.SetFullScreenMode(false);
        }

        UnhookEvents();
        HybridWebDrawer.DisposeDrawer();
        DisposeWebView();
        MultiStreamPanel.DisposeAll();
        if (_pipWindow != null)
        {
            // Keep Twitch PiP alive across non-streaming tab switches; MainWindow closes it on streaming switch or shutdown.
            _pipWindow.Restored -= OnPipWindowRestored;
            _pipWindow = null;
        }
        EmbedPlayer.DisposePlayer();
        _ = _viewModel.DisconnectChatAsync();
    }

    private MenuFlyout CreateStyledMenu()
    {
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = Application.Current.Resources.TryGetValue("CinematicMenuFlyoutPresenterStyle", out object? s) && s is Style st ? st : null
        };
        FlyoutHelper.SetLumenTintColor(menu, TwitchGlassTintColor);
        FlyoutHelper.SetFollowBackdrop(menu, true);
        menu.Opened += OnOverlayFlyoutOpened;
        menu.Closed += OnOverlayFlyoutClosed;
        return menu;
    }

    private static void CopyToClipboard(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
    }

    private static async Task LaunchBrowserAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    private void SaveClientIdFromInput(string raw)
    {
        string trimmed = raw?.Trim() ?? string.Empty;
        if (AppServices.Settings?.Current != null &&
            !string.Equals(AppServices.Settings.Current.TwitchUserClientId, trimmed, StringComparison.Ordinal))
        {
            AppServices.Settings.Current.TwitchUserClientId = trimmed;
            AppServices.Settings.Save();
        }
        SyncClientIdBoxes(trimmed, skipFocused: false);
    }

    private void SyncClientIdBoxes(string value, bool skipFocused)
    {
        object? focused = skipFocused && XamlRoot != null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        if (!ReferenceEquals(focused, FlyoutClientIdBox) && !string.Equals(FlyoutClientIdBox.Text, value, StringComparison.Ordinal))
            FlyoutClientIdBox.Text = value;
        if (!ReferenceEquals(focused, HeroClientIdBox) && !string.Equals(HeroClientIdBox.Text, value, StringComparison.Ordinal))
            HeroClientIdBox.Text = value;
        if (!ReferenceEquals(focused, SettingsClientIdBox) && !string.Equals(SettingsClientIdBox.Text, value, StringComparison.Ordinal))
            SettingsClientIdBox.Text = value;
    }

    // ── Context Menus (Right-click, Touch hold, Shift+F10 / Menu key) ──────────

    private void OnCardContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not Button btn) return;
        Point? pt = args.TryGetPosition(btn, out Point p) ? p : null;
        switch (btn.Tag)
        {
            case TwitchStreamItem item:
                ShowStreamCardMenu(btn, item, pt);
                args.Handled = true;
                break;
            case TwitchCategoryItem cat:
                ShowCategoryCardMenu(btn, cat, pt);
                args.Handled = true;
                break;
            case TwitchOfflineFollowedItem ch:
                ShowOfflineFollowedMenu(btn, ch, pt);
                args.Handled = true;
                break;
            case TwitchVodBookmark bm:
                ShowBookmarkCardMenu(btn, bm, pt);
                args.Handled = true;
                break;
            case TwitchChannelItem sch:
                ShowSearchChannelMenu(btn, sch, pt);
                args.Handled = true;
                break;
            case TwitchVideoItem vod:
                ShowVideoCardMenu(btn, vod, pt);
                args.Handled = true;
                break;
            case TwitchClipItem clip:
                ShowClipCardMenu(btn, clip, pt);
                args.Handled = true;
                break;
            case TwitchRecentWatchEntry entry:
                ShowRecentWatchMenu(btn, entry, pt);
                args.Handled = true;
                break;
        }
    }

    private static void ShowMenuAt(MenuFlyout menu, FrameworkElement target, Point? pt)
    {
        if (pt.HasValue) menu.ShowAt(target, pt.Value);
        else menu.ShowAt(target);
    }

    private void ShowStreamCardMenu(Button btn, TwitchStreamItem item, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = $"https://www.twitch.tv/{Uri.EscapeDataString(item.UserLogin)}";

        var watchItem = new MenuFlyoutItem { Text = "Watch in Native", Icon = new FontIcon { Glyph = "\uE768" } };
        watchItem.Click += async (_, _) =>
        {
            try
            {
                await _viewModel.OpenChannelAsync(item.UserLogin, item.UserName, item.Title, item.GameName, item.ViewerCount, item.UserId, true, item.BroadcasterAvatarUrl, item.StartedAt, item.Tags);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(watchItem);

        var webItem = new MenuFlyoutItem { Text = "Open in Web mode", Icon = new FontIcon { Glyph = "\uE774" } };
        webItem.Click += async (_, _) =>
        {
            try
            {
                _currentWebTargetUrl = webUrl;
                _viewModel.CurrentRoute = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: item.UserLogin);
                await ExecuteModeSwitchAsync(TwitchViewMode.Web);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(webItem);

        if (!string.IsNullOrWhiteSpace(item.GameName))
        {
            var catItem = new MenuFlyoutItem { Text = $"Browse {item.GameName}", Icon = new FontIcon { Glyph = "\uE8A9" } };
            catItem.Click += async (_, _) =>
            {
                try
                {
                    DisposeActiveNativePlayers();
                    await _viewModel.OpenCategoryByNameAsync(item.GameName);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            };
            menu.Items.Add(catItem);
        }

        bool isPinned = _viewModel.IsPinned(item.UserLogin);
        var pinItem = new MenuFlyoutItem
        {
            Text = isPinned ? "Unpin streamer" : "Pin streamer to top",
            Icon = new FontIcon { Glyph = "\uE718" }
        };
        pinItem.Click += (_, _) => _viewModel.TogglePinStreamer(item.UserLogin);
        menu.Items.Add(pinItem);

        var splitItem = new MenuFlyoutItem
        {
            Text = "Add to Multi-Stream",
            Icon = new FontIcon { Glyph = "\uE737" }
        };
        splitItem.Click += async (_, _) =>
        {
            try
            {
                _viewModel.AddToMultiStream(item);
                // Dispose single player before activating Multi-Stream so we never churn a hidden EmbedPlayer.
                if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
            {
                _focusBeforePip = new WeakReference<Control>(focused);
            }
            EmbedPlayer.DisposePlayer();
                if (!_viewModel.IsWatchChannelView)
                {
                    await _viewModel.OpenChannelAsync(item.UserLogin, item.UserName, item.Title, item.GameName, item.ViewerCount, item.UserId, true, item.BroadcasterAvatarUrl, item.StartedAt, item.Tags);
                }
                await SyncMultiStreamUiAsync();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(splitItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var browserItem = new MenuFlyoutItem { Text = "Open in default browser", Icon = new FontIcon { Glyph = "\uE8A7" } };
        browserItem.Click += async (_, _) =>
        {
            try { await LaunchBrowserAsync(webUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(browserItem);

        var copyItem = new MenuFlyoutItem { Text = "Copy channel link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    private void ShowCategoryCardMenu(Button btn, TwitchCategoryItem cat, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = TwitchUrlHelper.ToWebUrl(new TwitchRoute(TwitchRouteKind.Category, CategoryDisplayName: cat.Name));

        var viewItem = new MenuFlyoutItem { Text = "View live streams", Icon = new FontIcon { Glyph = "\uE768" } };
        viewItem.Click += async (_, _) =>
        {
            try { await _viewModel.OpenCategoryAsync(cat); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(viewItem);

        var webItem = new MenuFlyoutItem { Text = "Open in Web mode", Icon = new FontIcon { Glyph = "\uE774" } };
        webItem.Click += async (_, _) =>
        {
            try
            {
                _currentWebTargetUrl = webUrl;
                _viewModel.CurrentRoute = new TwitchRoute(TwitchRouteKind.Category, CategoryDisplayName: cat.Name, CategorySlugOrId: cat.Id);
                await ExecuteModeSwitchAsync(TwitchViewMode.Web);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(webItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var copyItem = new MenuFlyoutItem { Text = "Copy category link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    private void ShowOfflineFollowedMenu(Button btn, TwitchOfflineFollowedItem ch, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = $"https://www.twitch.tv/{Uri.EscapeDataString(ch.BroadcasterLogin)}";

        var openItem = new MenuFlyoutItem { Text = "View VODs & clips", Icon = new FontIcon { Glyph = "\uE768" } };
        openItem.Click += async (_, _) =>
        {
            try { await _viewModel.OpenChannelAsync(ch.BroadcasterLogin, ch.BroadcasterName, null, null, 0, ch.BroadcasterId, false, ch.AvatarUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(openItem);

        var webItem = new MenuFlyoutItem { Text = "Open in Web mode", Icon = new FontIcon { Glyph = "\uE774" } };
        webItem.Click += async (_, _) =>
        {
            try
            {
                _currentWebTargetUrl = webUrl;
                _viewModel.CurrentRoute = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: ch.BroadcasterLogin);
                await ExecuteModeSwitchAsync(TwitchViewMode.Web);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(webItem);

        var pinItem = new MenuFlyoutItem
        {
            Text = _viewModel.IsPinned(ch.BroadcasterLogin) ? "Unpin streamer" : "Pin streamer to top",
            Icon = new FontIcon { Glyph = "\uE718" }
        };
        pinItem.Click += (_, _) => _viewModel.TogglePinStreamer(ch.BroadcasterLogin);
        menu.Items.Add(pinItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var browserItem = new MenuFlyoutItem { Text = "Open in default browser", Icon = new FontIcon { Glyph = "\uE8A7" } };
        browserItem.Click += async (_, _) =>
        {
            try { await LaunchBrowserAsync(webUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(browserItem);

        var copyItem = new MenuFlyoutItem { Text = "Copy channel link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    private void OnFollowedRailToggleClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleFollowedRailExpanded();
        UpdateFollowedRailLayout();
        UpdateWatchPlayerAspectHeight();
    }

    private async void OnBookmarkCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchVodBookmark bm })
            {
                await _viewModel.OpenBookmarkAsync(bm);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ShowBookmarkCardMenu(Button btn, TwitchVodBookmark bm, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        var removeItem = new MenuFlyoutItem { Text = "Remove bookmark", Icon = new FontIcon { Glyph = "\uE74D" } };
        removeItem.Click += (_, _) => _viewModel.RemoveVodBookmark(bm.VideoId);
        menu.Items.Add(removeItem);
        ShowMenuAt(menu, btn, pt);
    }

    private async void OnBookmarkCurrentVodClick(object sender, RoutedEventArgs e)
    {
        try
        {
            TwitchRoute? route = _viewModel.CurrentRoute;
            if (route?.Kind != TwitchRouteKind.Video || string.IsNullOrWhiteSpace(route.VideoId)) return;
            double? sec = await EmbedPlayer.TryGetCurrentTimeSecondsAsync();
            int timestamp = sec is > 0 ? (int)Math.Floor(sec.Value) : (route.TimestampSeconds ?? 0);
            _viewModel.SaveVodBookmark(route.VideoId, _viewModel.WatchBroadcasterLogin, _viewModel.WatchTitle, string.Empty, timestamp);
            _viewModel.SetHandoffNotice($"Saved VOD bookmark at {TwitchUrlHelper.FormatDuration(TwitchUrlHelper.FormatTwitchTimestamp(timestamp))}.");
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnPopoutPipClick(object sender, RoutedEventArgs e)
    {
        if (_isDisposed || _isPoppingOutPip) return;
        _isPoppingOutPip = true;
        try
        {
            TwitchRoute? route = _viewModel.CurrentRoute;
            if (route == null || !_viewModel.IsWatchView) return;

            if (route.Kind == TwitchRouteKind.Video)
            {
                double? sec = await EmbedPlayer.TryGetCurrentTimeSecondsAsync();
                if (_isDisposed) return;
                if (sec is > 0)
                {
                    route = route with { TimestampSeconds = (int)Math.Floor(sec.Value) };
                }
            }

            if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
            {
                _focusBeforePip = new WeakReference<Control>(focused);
            }
            EmbedPlayer.DisposePlayer();
            MultiStreamPanel.DisposeAll();
            _isPipActive = true;
            UpdateWatchMetaAndChat();

            if (_pipWindow != null)
            {
                _pipWindow.Restored -= OnPipWindowRestored;
                _pipWindow.CloseWithoutRestore();
            }

            _pipWindow = new TwitchPipWindow();
            s_activePipWindow = _pipWindow;
            _pipWindow.Restored += OnPipWindowRestored;
            _pipWindow.Activate();
            await _pipWindow.LoadRouteAsync(route, _viewModel.WatchBroadcasterName, IsEffectiveDarkTheme());
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        finally
        {
            _isPoppingOutPip = false;
        }
    }

    private async void OnRestoreFromPipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_pipWindow != null)
            {
                await _pipWindow.RestoreAndCloseAsync();
            }
            else
            {
                _isPipActive = false;
                UpdateWatchMetaAndChat();
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void OnPipWindowRestored(object? sender, TwitchRoute? route)
    {
        DispatcherQueue?.TryEnqueue(async () =>
        {
            try
            {
                if (_pipWindow != null)
                {
                    _pipWindow.Restored -= OnPipWindowRestored;
                    if (ReferenceEquals(s_activePipWindow, _pipWindow)) s_activePipWindow = null;
                    _pipWindow = null;
                }
                else if (ReferenceEquals(s_activePipWindow, sender))
                {
                    s_activePipWindow = null;
                }
                _isPipActive = false;
                RestoreWeakFocus(ref _focusBeforePip);
                if (_isDisposed) return;
                UpdateWatchMetaAndChat();
                if (route != null && _viewModel.IsWatchView && _viewModel.IsNativeMode &&
                    _viewModel.MultiStreamMode == TwitchMultiStreamMode.Single)
                {
                    await EmbedPlayer.LoadRouteAsync(route, IsEffectiveDarkTheme());
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        });
    }

    private async void OnToggleMultiStreamClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.MultiStreamMode == TwitchMultiStreamMode.Single)
            {
                if (!string.IsNullOrWhiteSpace(_viewModel.WatchBroadcasterLogin))
                {
                    var currentItem = _viewModel.FollowedLiveStreams.FirstOrDefault(s =>
                        string.Equals(s.UserLogin, _viewModel.WatchBroadcasterLogin, StringComparison.OrdinalIgnoreCase))
                        ?? _viewModel.LiveStreams.FirstOrDefault(s =>
                            string.Equals(s.UserLogin, _viewModel.WatchBroadcasterLogin, StringComparison.OrdinalIgnoreCase))
                        ?? new TwitchStreamItem
                        {
                            UserId = _viewModel.WatchBroadcasterId,
                            UserLogin = _viewModel.WatchBroadcasterLogin,
                            UserName = _viewModel.WatchBroadcasterName,
                            GameName = _viewModel.WatchCategoryName
                        };
                    _viewModel.AddToMultiStream(currentItem);
                }

                TwitchStreamItem? second = _viewModel.FollowedLiveStreams
                    .Concat(_viewModel.LiveStreams)
                    .FirstOrDefault(s => !string.Equals(s.UserLogin, _viewModel.WatchBroadcasterLogin, StringComparison.OrdinalIgnoreCase));
                if (second != null)
                {
                    _viewModel.AddToMultiStream(second);
                }
            }
            else
            {
                _viewModel.SetMultiStreamMode(TwitchMultiStreamMode.Single);
            }
            await SyncMultiStreamUiAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async Task SyncMultiStreamUiAsync()
    {
        bool isSplit = _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2;
        if (isSplit)
        {
            if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
            {
                _focusBeforePip = new WeakReference<Control>(focused);
            }
            EmbedPlayer.DisposePlayer();
            EmbedPlayer.Visibility = Visibility.Collapsed;
            MultiStreamPanel.Visibility = Visibility.Visible;
            await MultiStreamPanel.SyncSlotsAsync(_viewModel.MultiStreamSlots, _viewModel.MultiStreamMode, IsEffectiveDarkTheme());
        }
        else
        {
            MultiStreamPanel.DisposeAll();
            MultiStreamPanel.Visibility = Visibility.Collapsed;
            if (!_isPipActive && _viewModel.IsWatchView && _viewModel.CurrentRoute != null)
            {
                EmbedPlayer.Visibility = Visibility.Visible;
                await EmbedPlayer.LoadRouteAsync(_viewModel.CurrentRoute, IsEffectiveDarkTheme());
            }
        }
    }

    private async void OnMultiStreamFocusRequested(object? sender, TwitchStreamItem stream)
    {
        try
        {
            await _viewModel.HydrateFocusedChannelAsync(stream);
            if (!_isDisposed)
            {
                UpdateWatchMetaAndChat();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnMultiStreamRemoveRequested(object? sender, string login)
    {
        try
        {
            _viewModel.RemoveFromMultiStream(login);
            await SyncMultiStreamUiAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnMultiStreamReturnSingleRequested(object? sender, EventArgs e)
    {
        try
        {
            _viewModel.SetMultiStreamMode(TwitchMultiStreamMode.Single);
            await SyncMultiStreamUiAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void ShowSearchChannelMenu(Button btn, TwitchChannelItem ch, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = $"https://www.twitch.tv/{Uri.EscapeDataString(ch.BroadcasterLogin)}";

        var openItem = new MenuFlyoutItem { Text = "Open channel", Icon = new FontIcon { Glyph = "\uE768" } };
        openItem.Click += async (_, _) =>
        {
            try { await _viewModel.OpenChannelAsync(ch.BroadcasterLogin, ch.DisplayName, ch.Title, ch.GameName, 0, ch.Id, ch.IsLive, ch.ResolvedAvatarUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(openItem);

        var copyItem = new MenuFlyoutItem { Text = "Copy channel link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    private void ShowVideoCardMenu(Button btn, TwitchVideoItem vod, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = TwitchUrlHelper.ToWebUrl(new TwitchRoute(TwitchRouteKind.Video, VideoId: vod.Id));

        var playItem = new MenuFlyoutItem { Text = "Play in Native", Icon = new FontIcon { Glyph = "\uE768" } };
        playItem.Click += async (_, _) =>
        {
            try { await _viewModel.OpenVideoAsync(vod); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(playItem);

        var webItem = new MenuFlyoutItem { Text = "Open in Web mode", Icon = new FontIcon { Glyph = "\uE774" } };
        webItem.Click += async (_, _) =>
        {
            try
            {
                TwitchRoute vodRoute = new(TwitchRouteKind.Video, VideoId: vod.Id, ChannelLogin: vod.UserLogin);
                _currentWebTargetUrl = webUrl;
                _viewModel.CurrentRoute = vodRoute;
                await ExecuteModeSwitchAsync(TwitchViewMode.Web, explicitRoute: vodRoute);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(webItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var browserItem = new MenuFlyoutItem { Text = "Open in default browser", Icon = new FontIcon { Glyph = "\uE8A7" } };
        browserItem.Click += async (_, _) =>
        {
            try { await LaunchBrowserAsync(webUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(browserItem);

        var copyItem = new MenuFlyoutItem { Text = "Copy VOD link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    private void ShowClipCardMenu(Button btn, TwitchClipItem clip, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        string webUrl = !string.IsNullOrWhiteSpace(clip.Url) ? clip.Url : TwitchUrlHelper.ToWebUrl(new TwitchRoute(TwitchRouteKind.Clip, ClipSlug: clip.Id));

        var playItem = new MenuFlyoutItem { Text = "Play clip", Icon = new FontIcon { Glyph = "\uE768" } };
        playItem.Click += async (_, _) =>
        {
            try { await _viewModel.OpenClipAsync(clip); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(playItem);

        var webItem = new MenuFlyoutItem { Text = "Open in Web mode", Icon = new FontIcon { Glyph = "\uE774" } };
        webItem.Click += async (_, _) =>
        {
            try
            {
                _currentWebTargetUrl = webUrl;
                _viewModel.CurrentRoute = new TwitchRoute(TwitchRouteKind.Clip, ClipSlug: clip.Id);
                await ExecuteModeSwitchAsync(TwitchViewMode.Web);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(webItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var browserItem = new MenuFlyoutItem { Text = "Open in default browser", Icon = new FontIcon { Glyph = "\uE8A7" } };
        browserItem.Click += async (_, _) =>
        {
            try { await LaunchBrowserAsync(webUrl); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        };
        menu.Items.Add(browserItem);

        var copyItem = new MenuFlyoutItem { Text = "Copy clip link", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copyItem.Click += (_, _) => CopyToClipboard(webUrl);
        menu.Items.Add(copyItem);

        ShowMenuAt(menu, btn, pt);
    }

    // ── WebView2 Layout Helper ─────────────────────────────────────────────────

    private void OnWebViewContainerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _webHost?.InvalidateWebViewLayout();
    }

    private void OnEmbedFullscreenChanged(object? sender, bool isFull)
    {
        if (_isDisposed) return;
        SetFullscreenPresentation(isFull);
        App.MainWindowInstance?.SetFullScreenMode(isFull);
    }

    // ── Flyouts, Filters, Search & Card Event Handlers ─────────────────────────

    private void OnAccountFlyoutOpening(object sender, object e)
    {
        FlyoutHelper.SetLumenTintColor(AccountFlyout, TwitchGlassTintColor);
        RefreshLumenForFlyout();
        _viewModel.NotifyMetricsChanged();
        UpdateMetricsFlyoutText();
    }

    private void RefreshLumenForFlyout()
    {
        if (!LumenUiBackdropService.Instance.IsThemeActive) return;
        if (HasActiveSceneScrollViewer())
        {
            _sceneHost.MarkDirty();
        }
        else
        {
            LumenUiBackdropService.Instance.ScheduleCapture(PageGlassUnderlayHost, 24, "twitchFlyout");
        }
    }

    private void DisposeActiveNativePlayers()
    {
        EmbedPlayer.DisposePlayer();
        MultiStreamPanel.DisposeAll();
        if (_viewModel.MultiStreamMode != TwitchMultiStreamMode.Single || _viewModel.MultiStreamSlots.Count > 0)
        {
            _viewModel.SetMultiStreamMode(TwitchMultiStreamMode.Single);
        }
    }

    private void PauseAndOccludeActiveMediaForSettings()
    {
        if (HybridWebDrawer.IsOpen)
        {
            _ = HybridWebDrawer.SuspendForOverlayAsync();
        }
        if (_viewModel.IsNativeMode)
        {
            bool isSplit = _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2;
            if (isSplit)
            {
                _ = MultiStreamPanel.PauseAndOccludeAllAsync();
            }
            else if (_viewModel.IsWatchView)
            {
                _ = EmbedPlayer.PauseAndOccludeAsync();
            }
        }
        else
        {
            _ = SuspendWebViewForSettingsAsync();
        }
    }

    private void ResumeMediaFromSettings()
    {
        if (_viewModel.IsNativeMode)
        {
            bool isSplit = _viewModel.MultiStreamMode != TwitchMultiStreamMode.Single && _viewModel.MultiStreamSlots.Count >= 2;
            if (isSplit)
            {
                _ = MultiStreamPanel.ResumeFromOccludeAllAsync();
            }
            else if (_viewModel.IsWatchView && !_isPipActive)
            {
                _ = EmbedPlayer.ResumeFromOccludeAsync(occluded: false);
            }
        }
        else
        {
            ResumeWebViewFromSettings();
        }
    }

    private async Task SuspendWebViewForSettingsAsync()
    {
        if (_isDisposed || !_isSettingsOpen || _webHost == null || _settingsSuspendInFlight) return;
        _settingsSuspendInFlight = true;
        try
        {
            await _webHost.SuspendLowMemoryAsync();
            // If Settings closed while suspend was in flight, resume immediately.
            if (!_isDisposed && !_isSettingsOpen)
            {
                _webHost?.ResumeNormalMemory();
            }
        }
        finally
        {
            _settingsSuspendInFlight = false;
        }
    }

    private void ResumeWebViewFromSettings()
    {
        if (_isDisposed) return;
        _webHost?.ResumeNormalMemory();
    }

    private void OnTwitchSettingsBtnClick(object sender, RoutedEventArgs e)
    {
        if (_isSettingsOpen)
        {
            CloseSettingsPage();
            return;
        }

        if (XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focused)
        {
            _focusBeforeSettings = new WeakReference<Control>(focused);
        }
        _isSettingsOpen = true;
        SyncTwitchSettingsPage();
        SyncUiFromViewModel();
        PauseAndOccludeActiveMediaForSettings();
        App.MainWindowInstance?.UpdateBackButtonState();
    }

    private void OnTwitchSettingsBackClick(object sender, RoutedEventArgs e) => CloseSettingsPage();

    private void CloseSettingsPage(bool resumeMedia = true)
    {
        if (!_isSettingsOpen) return;
        _isSettingsOpen = false;
        SyncUiFromViewModel();
        if (resumeMedia)
        {
            ResumeMediaFromSettings();
        }
        App.MainWindowInstance?.UpdateBackButtonState();
        RestoreWeakFocus(ref _focusBeforeSettings);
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
        if (sender is not Panel panel) return;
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

    private void SyncTwitchSettingsPage()
    {
        _isSyncingFlyoutControls = true;
        try
        {
            AppSettings? settings = AppServices.Settings?.Current;
            SettingsDefaultModeCombo.SelectedIndex = settings?.TwitchPreferredMode == TwitchViewMode.Web ? 1 : 0;
            SettingsDockWebChatToggle.IsOn = _viewModel.IsDockChatOpenInWebMode;
            SettingsAutoRefreshCombo.SelectedIndex = _viewModel.AutoRefreshSeconds switch
            {
                60 => 1,
                120 => 2,
                _ => 0
            };
            SettingsDensityCombo.SelectedIndex = _viewModel.CompactCards ? 1 : 0;
            SettingsLanguageCombo.SelectedValue = _viewModel.SelectedLanguageCode;
            SettingsSearchLiveOnlyToggle.IsOn = _viewModel.SearchLiveOnly;
            SettingsAccountFirstHomeToggle.IsOn = _viewModel.AccountFirstHome;
            SettingsFollowedRailToggle.IsOn = _viewModel.IsFollowedRailExpanded;
            SettingsGoLiveToggle.IsOn = settings?.TwitchGoLiveNotificationsEnabled == true;
            SettingsNotifyPinnedOnlyToggle.IsOn = _viewModel.NotifyPinnedOnly;
            SettingsChatFontCombo.SelectedIndex = _viewModel.ChatFontSize switch
            {
                <= 12.2 => 0,
                >= 14.5 => 2,
                _ => 1
            };
            SettingsTimestampsToggle.IsOn = _viewModel.ChatShowTimestamps;
            SettingsBadgesToggle.IsOn = _viewModel.ChatShowBadges;
            SettingsPauseHoverToggle.IsOn = _viewModel.ChatPauseOnHover;
            SettingsShowDeletedToggle.IsOn = _viewModel.ChatShowDeletedMessages;
            SettingsHideBlockedToggle.IsOn = _viewModel.HideBlockedUsersInChat;
            SettingsClientIdBox.Text = settings?.TwitchUserClientId ?? string.Empty;
            SyncTwitchSettingsAccountSection();
            UpdateSettingsLocalDataSummary();
        }
        finally
        {
            _isSyncingFlyoutControls = false;
        }
    }

    private void SyncTwitchSettingsAccountSection()
    {
        bool signedIn = _viewModel.IsSignedIn;
        SettingsSignInBtn.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        SettingsSignInBtn.IsEnabled = !_viewModel.IsAwaitingActivation;
        SettingsSignOutBtn.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        SettingsClientIdRow.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        SettingsScopesBanner.Visibility = signedIn && _viewModel.AccountScopesRequireReauth ? Visibility.Visible : Visibility.Collapsed;

        if (signedIn && _viewModel.CurrentUser != null)
        {
            SettingsAccountTitle.Text = _viewModel.CurrentUser.DisplayName;
            SettingsAccountSubtitle.Text = $"@{_viewModel.CurrentUser.Login} · {_viewModel.HeaderStatusSummary}";
            SettingsAccountAvatar.DisplayName = _viewModel.CurrentUser.DisplayName;
            SettingsAccountAvatar.ProfilePicture = AccountBtnAvatar.ProfilePicture;
        }
        else if (_viewModel.IsAwaitingActivation)
        {
            SettingsAccountTitle.Text = $"Code: {_viewModel.DeviceUserCode}";
            SettingsAccountSubtitle.Text = string.IsNullOrWhiteSpace(_viewModel.AuthStatusText)
                ? "Enter this code at twitch.tv/activate to complete sign-in."
                : _viewModel.AuthStatusText;
            SettingsAccountAvatar.DisplayName = "Twitch";
            SettingsAccountAvatar.ProfilePicture = null;
        }
        else
        {
            SettingsAccountTitle.Text = "Not signed in";
            SettingsAccountSubtitle.Text = string.IsNullOrWhiteSpace(_viewModel.AuthStatusText)
                ? "Official Device Code OAuth · no client secret stored"
                : _viewModel.AuthStatusText;
            SettingsAccountAvatar.DisplayName = "Twitch";
            SettingsAccountAvatar.ProfilePicture = null;
        }
    }

    private void UpdateSettingsLocalDataSummary()
    {
        int pins = AppServices.TwitchLocalStore?.GetPinnedLogins().Count ?? 0;
        int bookmarks = AppServices.TwitchLocalStore?.GetBookmarks().Count ?? 0;
        SettingsLocalDataSummary.Text = $"{pins} pinned streamers · {bookmarks} VOD bookmarks";
    }

    private void OnFiltersFlyoutOpening(object sender, object e)
    {
        FlyoutHelper.SetLumenTintColor(FiltersFlyout, TwitchGlassTintColor);
        RefreshLumenForFlyout();
        _isSyncingFlyoutControls = true;
        try
        {
            LanguageFilterCombo.SelectedValue = _viewModel.SelectedLanguageCode;
            SearchLiveOnlyToggle.IsOn = _viewModel.SearchLiveOnly;
            DensityFilterCombo.SelectedIndex = _viewModel.CompactCards ? 1 : 0;
            bool hasHint = !string.IsNullOrWhiteSpace(_viewModel.SuggestedLanguageHint);
            FiltersLanguageHintText.Text = _viewModel.SuggestedLanguageHint;
            FiltersLanguageHintText.Visibility = hasHint ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _isSyncingFlyoutControls = false;
        }
    }

    private async void OnLanguageFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (_isSyncingFlyoutControls) return;
            string code = (LanguageFilterCombo.SelectedValue as string) ?? string.Empty;
            _viewModel.SetLanguageFilter(code);
            await _viewModel.RefreshAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnSearchLiveOnlyToggled(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isSyncingFlyoutControls) return;
            _viewModel.SetSearchLiveOnly(SearchLiveOnlyToggle.IsOn);
            if (_viewModel.IsSearchView && !string.IsNullOrWhiteSpace(_viewModel.SearchQuery))
            {
                await _viewModel.SearchAsync(_viewModel.SearchQuery);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnDensityFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetCompactCards(DensityFilterCombo.SelectedIndex == 1);
        UpdateDensityLayout();
    }

    private async void OnResetFiltersClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.ResetFiltersAsync();
            FiltersFlyout.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnSettingsAutoRefreshChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        int seconds = SettingsAutoRefreshCombo.SelectedIndex switch { 1 => 60, 2 => 120, _ => 0 };
        _viewModel.SetAutoRefreshSeconds(seconds);
        SyncAutoRefreshTimer();
    }

    private void OnSettingsDensityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetCompactCards(SettingsDensityCombo.SelectedIndex == 1);
        UpdateDensityLayout();
    }

    private void OnSettingsChatFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        double size = SettingsChatFontCombo.SelectedIndex switch { 0 => 12.0, 2 => 15.0, _ => 13.0 };
        _viewModel.SetChatFontSize(size);
        ApplyChatAppearance();
    }

    private void OnSettingsTimestampsToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetChatShowTimestamps(SettingsTimestampsToggle.IsOn);
        ApplyChatAppearance();
    }

    private void OnSettingsBadgesToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetChatShowBadges(SettingsBadgesToggle.IsOn);
        ApplyChatAppearance();
    }

    private void OnSettingsDockWebChatToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        if (_viewModel.IsDockChatOpenInWebMode != SettingsDockWebChatToggle.IsOn)
        {
            _viewModel.ToggleDockChatInWebMode();
            SyncUiFromViewModel();
        }
    }

    private void OnSettingsClientIdLostFocus(object sender, RoutedEventArgs e)
    {
        SaveClientIdFromInput(SettingsClientIdBox.Text);
    }

    private void OnSettingsDefaultModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingFlyoutControls || AppServices.Settings?.Current == null) return;
        AppServices.Settings.Current.TwitchPreferredMode = SettingsDefaultModeCombo.SelectedIndex == 1
            ? TwitchViewMode.Web
            : TwitchViewMode.Native;
        AppServices.Settings.Save();
    }

    private async void OnSettingsLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (_isSyncingFlyoutControls) return;
            string code = (SettingsLanguageCombo.SelectedValue as string) ?? string.Empty;
            _viewModel.SetLanguageFilter(code);
            await _viewModel.RefreshAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnSettingsSearchLiveOnlyToggled(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isSyncingFlyoutControls) return;
            _viewModel.SetSearchLiveOnly(SettingsSearchLiveOnlyToggle.IsOn);
            if (_viewModel.IsSearchView && !string.IsNullOrWhiteSpace(_viewModel.SearchQuery))
            {
                await _viewModel.SearchAsync(_viewModel.SearchQuery);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnSettingsFollowedRailToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        if (_viewModel.IsFollowedRailExpanded != SettingsFollowedRailToggle.IsOn)
        {
            _viewModel.ToggleFollowedRailExpanded();
        }
        UpdateFollowedRailLayout();
    }

    private void OnSettingsGoLiveToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        bool enabled = SettingsGoLiveToggle.IsOn;
        if (AppServices.Settings?.Current != null)
        {
            AppServices.Settings.Current.TwitchGoLiveNotificationsEnabled = enabled;
            AppServices.Settings.Save();
        }
        try
        {
            if (enabled) AppServices.TwitchNotifications.Start();
            else AppServices.TwitchNotifications.Stop();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnSettingsPauseHoverToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetChatPauseOnHover(SettingsPauseHoverToggle.IsOn);
        ApplyChatAppearance();
    }

    private void OnSettingsShowDeletedToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetChatShowDeletedMessages(SettingsShowDeletedToggle.IsOn);
        ApplyChatAppearance();
    }

    private void OnSettingsAccountFirstHomeToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetAccountFirstHome(SettingsAccountFirstHomeToggle.IsOn);
        if (_viewModel.IsLiveView) BindActiveGridSource();
    }

    private void OnSettingsNotifyPinnedOnlyToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetNotifyPinnedOnly(SettingsNotifyPinnedOnlyToggle.IsOn);
    }

    private void OnSettingsHideBlockedToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFlyoutControls) return;
        _viewModel.SetHideBlockedUsersInChat(SettingsHideBlockedToggle.IsOn);
    }

    private void OnWatchPinClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_viewModel.WatchBroadcasterLogin))
        {
            _viewModel.TogglePinStreamer(_viewModel.WatchBroadcasterLogin);
        }
    }

    private void OnWatchToggleMuteAlertsClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_viewModel.WatchBroadcasterLogin))
        {
            _viewModel.ToggleMuteNotificationsForChannel(_viewModel.WatchBroadcasterLogin);
        }
    }

    private async void OnRecentWatchClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchRecentWatchEntry entry })
            {
                if (entry.IsChannel)
                {
                    await _viewModel.OpenChannelAsync(entry.ChannelLogin, entry.DisplayName, entry.Title, entry.CategoryName, 0, null, true, entry.ThumbnailUrl);
                }
                else
                {
                    await _viewModel.NavigateToRouteAsync(new TwitchRoute(TwitchRouteKind.Video, ChannelLogin: entry.ChannelLogin, VideoId: entry.TargetId));
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void ShowRecentWatchMenu(Button btn, TwitchRecentWatchEntry entry, Point? pt)
    {
        MenuFlyout menu = CreateStyledMenu();
        var removeItem = new MenuFlyoutItem { Text = "Remove from Continue Watching", Icon = new FontIcon { Glyph = "\uE74D" } };
        removeItem.Click += (_, _) => _viewModel.RemoveRecentWatch(entry.TargetId);
        menu.Items.Add(removeItem);
        ShowMenuAt(menu, btn, pt);
    }

    private async void OnReauthUpgradeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.SignOutAsync();
            await _viewModel.StartSignInAsync();
            if (_viewModel.IsAwaitingActivation)
            {
                AccountFlyout.ShowAt(AccountBtn);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnChatEmoteUsed(object? sender, string emoteName) => _viewModel.RecordEmoteUsage(emoteName);

    private async void OnOpenHevcStoreClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Launcher.LaunchUriAsync(new Uri("ms-windows-store://pdp/?productid=9nmzlz57r3t7"));
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void ApplyChatAppearance()
    {
        bool isDark = IsEffectiveDarkTheme();
        if (_viewModel.IsNativeMode)
        {
            NativeChatPanel.UpdateChatAppearance(isDark, _viewModel.ChatShowTimestamps, _viewModel.ChatShowBadges, _viewModel.ChatFontSize, _viewModel.CurrentUser?.Login, _viewModel.ChatPauseOnHover, _viewModel.ChatShowDeletedMessages);
        }
        else if (_viewModel.IsDockChatOpenInWebMode)
        {
            WebDockedChatPanel.UpdateChatAppearance(isDark, _viewModel.ChatShowTimestamps, _viewModel.ChatShowBadges, _viewModel.ChatFontSize, _viewModel.CurrentUser?.Login, _viewModel.ChatPauseOnHover, _viewModel.ChatShowDeletedMessages);
        }
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearApiCache();
        TwitchDecodedImageConverter.SharedTwitch.ClearCache();
        Controls.TwitchChatPanel.ClearSharedCaches();
        UpdateMetricsFlyoutText();
        UpdateSettingsLocalDataSummary();
    }

    private void OnClearRecentSearchesClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearRecentSearches();
    }

    private void OnRemoveRecentSearchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string query })
        {
            _viewModel.RemoveRecentSearch(query);
        }
    }

    private async void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        try
        {
            if (e.Key == VirtualKey.Escape && HybridWebDrawer.IsOpen)
            {
                e.Handled = true;
                await HybridWebDrawer.CloseAndSuspendAsync();
                return;
            }
            bool isCtrl = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0;
            bool isShift = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0;
            bool isAlt = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu) & CoreVirtualKeyStates.Down) != 0;

            if (isCtrl && e.Key == VirtualKey.F && _viewModel.IsNativeMode)
            {
                e.Handled = true;
                CloseSettingsPage(resumeMedia: false);
                SetSearchBoxOpen(true);
                if (!_viewModel.IsSearchView)
                {
                    DisposeActiveNativePlayers();
                    await _viewModel.SelectNavSectionAsync(TwitchNativeViewKind.Search);
                }
                SyncUiFromViewModel();
                NativeCenterControls.UpdateLayout();
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (!_isDisposed && TwitchSearchHost.Visibility == Visibility.Visible)
                    {
                        TwitchSearchBox.Focus(FocusState.Programmatic);
                    }
                });
                App.MainWindowInstance?.UpdateBackButtonState();
                return;
            }

            if (isCtrl && isShift && e.Key == VirtualKey.M)
            {
                e.Handled = true;
                if (_isSettingsOpen)
                {
                    CloseSettingsPage();
                }
                _viewModel.RequestModeSwitch(_viewModel.IsNativeMode ? TwitchViewMode.Web : TwitchViewMode.Native);
                return;
            }

            if (isAlt && e.Key == VirtualKey.Left)
            {
                if (_isSettingsOpen)
                {
                    e.Handled = true;
                    CloseSettingsPage();
                    return;
                }
                if (CanGoBack)
                {
                    e.Handled = true;
                    GoBack();
                    return;
                }
            }

            object? focused = XamlRoot != null ? FocusManager.GetFocusedElement(XamlRoot) : null;
            if (focused is TextBox or AutoSuggestBox or PasswordBox or RichEditBox or ComboBox or Slider)
            {
                if (e.Key == VirtualKey.Escape && focused is DependencyObject focusedDep && IsInsideElement(focusedDep, TwitchSearchBox) && TwitchSearchBox.IsSuggestionListOpen)
                {
                    e.Handled = true;
                    TwitchSearchBox.IsSuggestionListOpen = false;
                }
                return;
            }

            if (e.Key == VirtualKey.Escape)
            {
                if (_isFullscreen)
                {
                    e.Handled = true;
                    SetFullscreenPresentation(false);
                    App.MainWindowInstance?.SetFullScreenMode(false);
                    return;
                }
                if (_isSettingsOpen)
                {
                    e.Handled = true;
                    CloseSettingsPage();
                    return;
                }
            }

            if (isCtrl || isAlt || isShift || !_viewModel.IsNativeMode)
            {
                return;
            }
            if (XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count > 0)
            {
                return;
            }

            switch (e.Key)
            {
                case VirtualKey.Space or VirtualKey.K when _viewModel.IsWatchView:
                    e.Handled = true;
                    await EmbedPlayer.TogglePlayPauseAsync();
                    break;
                case VirtualKey.M when _viewModel.IsWatchView:
                    e.Handled = true;
                    await EmbedPlayer.ToggleMuteAsync();
                    break;
                case VirtualKey.F when _viewModel.IsWatchView:
                    e.Handled = true;
                    bool nextFull = !_isFullscreen;
                    SetFullscreenPresentation(nextFull);
                    App.MainWindowInstance?.SetFullScreenMode(nextFull);
                    break;
                case VirtualKey.T when _viewModel.IsWatchChannelView:
                    e.Handled = true;
                    _viewModel.ToggleTheaterMode();
                    SyncUiFromViewModel();
                    break;
                case VirtualKey.R when _viewModel.IsGridView:
                    e.Handled = true;
                    await _viewModel.RefreshAsync();
                    break;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private static bool IsInsideElement(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? cur = node;
        while (cur != null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnSearchBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            _viewModel.UpdateSearchInput(sender.Text);
        }
    }

    private async void OnSearchBoxSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        try
        {
            if (args.SelectedItem is not TwitchSearchSuggestion suggestion) return;
            if (suggestion.IsChannel && !string.IsNullOrWhiteSpace(suggestion.ChannelLogin))
            {
                await _viewModel.OpenChannelAsync(suggestion.ChannelLogin, suggestion.Title, null, null, 0, suggestion.Id, suggestion.IsLive, suggestion.ImageUrl);
            }
            else if (suggestion.IsCategory && suggestion.CategoryItem != null)
            {
                DisposeActiveNativePlayers();
                await _viewModel.OpenCategoryAsync(suggestion.CategoryItem);
            }
            else
            {
                DisposeActiveNativePlayers();
                await _viewModel.SearchAsync(suggestion.Title);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try
        {
            if (args.ChosenSuggestion is TwitchSearchSuggestion) return;
            DisposeActiveNativePlayers();
            await _viewModel.SearchAsync(args.QueryText ?? sender.Text);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnNativeModeClick(object sender, RoutedEventArgs e)
    {
        if (_isSettingsOpen)
        {
            CloseSettingsPage(resumeMedia: _viewModel.IsNativeMode);
        }
        _viewModel.RequestModeSwitch(TwitchViewMode.Native);
    }

    private void OnWebModeClick(object sender, RoutedEventArgs e)
    {
        if (_isSettingsOpen)
        {
            CloseSettingsPage(resumeMedia: _viewModel.IsWebMode);
        }
        _viewModel.RequestModeSwitch(TwitchViewMode.Web);
    }

    private async void OnNavLiveClick(object sender, RoutedEventArgs e)
    {
        try { CloseSettingsPage(resumeMedia: false); DisposeActiveNativePlayers(); await _viewModel.SelectNavSectionAsync(TwitchNativeViewKind.Live); SyncUiFromViewModel(); SyncAutoRefreshTimer(); App.MainWindowInstance?.UpdateBackButtonState(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnNavFollowingClick(object sender, RoutedEventArgs e)
    {
        try { CloseSettingsPage(resumeMedia: false); DisposeActiveNativePlayers(); await _viewModel.SelectNavSectionAsync(TwitchNativeViewKind.Following); SyncUiFromViewModel(); SyncAutoRefreshTimer(); App.MainWindowInstance?.UpdateBackButtonState(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnNavBrowseClick(object sender, RoutedEventArgs e)
    {
        try { CloseSettingsPage(resumeMedia: false); DisposeActiveNativePlayers(); await _viewModel.SelectNavSectionAsync(TwitchNativeViewKind.Browse); SyncUiFromViewModel(); SyncAutoRefreshTimer(); App.MainWindowInstance?.UpdateBackButtonState(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnNavSearchTabClick(object sender, RoutedEventArgs e)
    {
        try
        {
            CloseSettingsPage(resumeMedia: false);
            DisposeActiveNativePlayers();
            SetSearchBoxOpen(true);
            await _viewModel.SelectNavSectionAsync(TwitchNativeViewKind.Search);
            SyncUiFromViewModel();
            SyncAutoRefreshTimer();
            NativeCenterControls.UpdateLayout();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_isDisposed && TwitchSearchHost.Visibility == Visibility.Visible)
                {
                    TwitchSearchBox.Focus(FocusState.Programmatic);
                }
            });
            App.MainWindowInstance?.UpdateBackButtonState();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnShowOfflineToggleClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SetShowOfflineFollowed(ShowOfflineToggle.IsChecked == true);
        SyncUiFromViewModel();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.RefreshAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnLoadMoreClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.LoadMoreAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnStreamCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchStreamItem item })
            {
                await _viewModel.OpenChannelAsync(item.UserLogin, item.UserName, item.Title, item.GameName, item.ViewerCount, item.UserId, true, item.BroadcasterAvatarUrl, item.StartedAt, item.Tags);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnCategoryChipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string gameName } && !string.IsNullOrWhiteSpace(gameName))
            {
                DisposeActiveNativePlayers();
                await _viewModel.OpenCategoryByNameAsync(gameName);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnWatchCategoryChipClick(object sender, RoutedEventArgs e)
    {
        try
        {
            DisposeActiveNativePlayers();
            await _viewModel.OpenCategoryByNameAsync(_viewModel.WatchCategoryName);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnOfflineFollowedClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchOfflineFollowedItem ch })
            {
                await _viewModel.OpenChannelAsync(ch.BroadcasterLogin, ch.BroadcasterName, null, null, 0, ch.BroadcasterId, false, ch.AvatarUrl);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnCategoryCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchCategoryItem cat })
            {
                await _viewModel.OpenCategoryAsync(cat);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnSearchChannelClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchChannelItem chan })
            {
                await _viewModel.OpenChannelAsync(chan.BroadcasterLogin, chan.DisplayName, chan.Title, chan.GameName, 0, chan.Id, chan.IsLive, chan.ResolvedAvatarUrl);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnVideoCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchVideoItem video })
            {
                await _viewModel.OpenVideoAsync(video);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnClipCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: TwitchClipItem clip })
            {
                await _viewModel.OpenClipAsync(clip);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnVodTypeFilterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string type })
            {
                await _viewModel.SwitchVodTypeAsync(type);
                UpdateWatchFilterChipVisuals();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnVodSortFilterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string sort })
            {
                await _viewModel.SwitchVodSortAsync(sort);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnVodPeriodFilterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string period })
            {
                await _viewModel.SwitchVodPeriodAsync(period);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnLoadMoreVodsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.LoadMoreVodsAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnClipRangeFilterClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { Tag: string raw } && int.TryParse(raw, out int val))
            {
                await _viewModel.SwitchClipRangeAsync((TwitchClipTimeRange)val);
                UpdateWatchFilterChipVisuals();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnDockChatClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.IsWebMode)
            {
                _viewModel.ToggleDockChatInWebMode();
                if (_viewModel.IsDockChatOpenInWebMode && _viewModel.CurrentRoute?.Kind == TwitchRouteKind.Channel && !string.IsNullOrWhiteSpace(_viewModel.CurrentRoute.ChannelLogin))
                    await _viewModel.ConnectChatForWebChannelAsync(_viewModel.CurrentRoute.ChannelLogin);
                else
                    await _viewModel.DisconnectChatAsync();
            }
            else
            {
                _viewModel.ToggleTheaterMode();
            }
            SyncChatPanelBindings();
            SyncUiFromViewModel();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnTheaterToggleClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleTheaterMode();
        SyncUiFromViewModel();
    }

    private void OnCopyCurrentRouteLinkClick(object sender, RoutedEventArgs e) =>
        CopyToClipboard(TwitchUrlHelper.ToWebUrl(_viewModel.CurrentRoute));

    private async void OnOpenCurrentRouteBrowserClick(object sender, RoutedEventArgs e)
    {
        try { await LaunchBrowserAsync(TwitchUrlHelper.ToWebUrl(_viewModel.CurrentRoute)); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnOpenTwitchBrowserClick(object sender, RoutedEventArgs e)
    {
        try { await LaunchBrowserAsync(TwitchUrlHelper.TwitchHomeUrl); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private async void OnReloadEmbedPlayerClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_viewModel.CurrentRoute != null)
            {
                await EmbedPlayer.ReloadFromHostedAsync();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private readonly List<(RadioMenuFlyoutItem Item, RoutedEventHandler Handler)> _qualityMenuHandlers = [];

    private void OnEmbedQualitiesChanged(object? sender, (string ActiveQuality, (string Name, string Group)[] Qualities) args)
    {
        if (_isDisposed || WatchQualitySubMenu == null) return;
        foreach (var (oldItem, oldHandler) in _qualityMenuHandlers)
        {
            oldItem.Click -= oldHandler;
        }
        _qualityMenuHandlers.Clear();
        WatchQualitySubMenu.Items.Clear();
        foreach (var (name, group) in args.Qualities)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = name,
                Tag = group,
                GroupName = "TwitchEmbedQuality",
                IsChecked = string.Equals(group, args.ActiveQuality, StringComparison.OrdinalIgnoreCase)
            };
            RoutedEventHandler handler = async (s, _) =>
            {
                try
                {
                    if (s is MenuFlyoutItem { Tag: string q })
                    {
                        await EmbedPlayer.SetQualityAsync(q);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            };
            item.Click += handler;
            _qualityMenuHandlers.Add((item, handler));
            WatchQualitySubMenu.Items.Add(item);
        }
    }

    private async void OnShowPlaybackStatsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string? raw = await EmbedPlayer.GetPlaybackStatsJsonAsync();
            if (string.IsNullOrWhiteSpace(raw))
            {
                _viewModel.SetHandoffNotice("Playback stats are available while a live stream or VOD is playing.");
                return;
            }
            if (XamlRoot == null)
            {
                _viewModel.SetHandoffNotice(raw);
                return;
            }

            var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (System.Text.Json.JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        var label = new TextBlock
                        {
                            Text = prop.Name,
                            FontSize = 12,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            Opacity = 0.72
                        };
                        var val = new TextBlock
                        {
                            Text = prop.Value.ToString(),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap
                        };
                        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
                        Grid.SetRow(label, row);
                        Grid.SetColumn(label, 0);
                        Grid.SetRow(val, row);
                        Grid.SetColumn(val, 1);
                        grid.Children.Add(label);
                        grid.Children.Add(val);
                        row++;
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var fallback = new TextBlock { Text = raw, FontSize = 12, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumnSpan(fallback, 2);
                grid.Children.Add(fallback);
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Twitch Playback Stats",
                Content = new ScrollViewer { MaxHeight = 360, Content = grid },
                CloseButtonText = "Close",
                RequestedTheme = ActualTheme
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private async void OnTwitchQuickWebActionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string tag = (sender as FrameworkElement)?.Tag as string ?? string.Empty;
            string login = _viewModel.WatchBroadcasterLogin;
            (string url, string title) = tag switch
            {
                "drops" => ("https://www.twitch.tv/drops/inventory", "Drops & Inventory"),
                "subs" when !string.IsNullOrWhiteSpace(login) => ($"https://www.twitch.tv/subs/{Uri.EscapeDataString(login)}", $"Subscribe — {login}"),
                "points" when !string.IsNullOrWhiteSpace(login) => ($"https://www.twitch.tv/{Uri.EscapeDataString(login)}", $"Channel Points & Predictions — {login}"),
                "vodchat" when _viewModel.CurrentRoute?.Kind == TwitchRouteKind.Video && !string.IsNullOrWhiteSpace(_viewModel.CurrentRoute.VideoId)
                    => ($"https://www.twitch.tv/videos/{Uri.EscapeDataString(_viewModel.CurrentRoute.VideoId)}", "VOD Chat Replay"),
                _ when !string.IsNullOrWhiteSpace(login) => ($"https://www.twitch.tv/{Uri.EscapeDataString(login)}", $"Twitch — {login}"),
                _ => (TwitchUrlHelper.TwitchHomeUrl, "Twitch Web")
            };
            await HybridWebDrawer.OpenAsync(url, title, IsEffectiveDarkTheme());
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnOverlayFlyoutOpened(object? sender, object e) =>
        Controls.CompositionWebViewHost.NotifyOverlayStateChanged();

    private void OnOverlayFlyoutClosed(object? sender, object e) =>
        Controls.CompositionWebViewHost.NotifyOverlayStateChanged();

    private void OnHybridDrawerPromoteToFullWeb(object? sender, string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _currentWebTargetUrl = url;
        }
        _viewModel.RequestModeSwitch(TwitchViewMode.Web);
    }

    private async void OnChatSendRequested(object? sender, string message)
    {
        try { await _viewModel.SendChatMessageAsync(message); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnChatMessageUpdated(object? sender, TwitchChatMessage msg)
    {
        if (_isDisposed) return;
        if (_viewModel.IsNativeMode) NativeChatPanel.RefreshMessage(msg);
        else if (_viewModel.IsDockChatOpenInWebMode) WebDockedChatPanel.RefreshMessage(msg);
    }

    private void OnChatShowTimestampsChanged(object? sender, bool value) { _viewModel.SetChatShowTimestamps(value); ApplyChatAppearance(); }
    private void OnChatShowBadgesChanged(object? sender, bool value) { _viewModel.SetChatShowBadges(value); ApplyChatAppearance(); }
    private void OnChatPauseOnHoverChanged(object? sender, bool value) { _viewModel.SetChatPauseOnHover(value); ApplyChatAppearance(); }
    private void OnChatShowDeletedChanged(object? sender, bool value) { _viewModel.SetChatShowDeletedMessages(value); ApplyChatAppearance(); }
    private void OnChatFontSizeChanged(object? sender, double value) { _viewModel.SetChatFontSize(value); ApplyChatAppearance(); }
    private void OnChatReplyTargetRequested(object? sender, TwitchChatMessage? msg) => _viewModel.SetReplyTarget(msg);
    private async void OnChatEmotePickerOpeningRequested(object? sender, EventArgs e)
    {
        try
        {
            await _viewModel.LoadEmotePickerAsync();
            if (!_isDisposed)
            {
                if (_viewModel.IsNativeMode)
                {
                    NativeChatPanel.UpdateEmotePicker(_viewModel.EmotePickerItems, _viewModel.IsEmotePickerLoading, _viewModel.EmotePickerRequiresReauth);
                }
                else if (_viewModel.IsDockChatOpenInWebMode)
                {
                    WebDockedChatPanel.UpdateEmotePicker(_viewModel.EmotePickerItems, _viewModel.IsEmotePickerLoading, _viewModel.EmotePickerRequiresReauth);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }
    private async void OnChatReconnectRequested(object? sender, EventArgs e)
    {
        try { await _viewModel.ReconnectChatAsync(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
    private void OnChatClearRequested(object? sender, EventArgs e) => _viewModel.ClearChatMessages();
    private void OnChatOpenWebRequested(object? sender, EventArgs e) => _viewModel.RequestModeSwitch(TwitchViewMode.Web);
    private async void OnChatOpenChannelRequested(object? sender, string login)
    {
        try { await _viewModel.OpenChannelAsync(login); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnClientIdBoxLostFocus(object sender, RoutedEventArgs e) => SaveClientIdFromInput(FlyoutClientIdBox.Text);
    private void OnHeroClientIdBoxLostFocus(object sender, RoutedEventArgs e) => SaveClientIdFromInput(HeroClientIdBox.Text);

    private async void OnSignInClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_isSettingsOpen && !string.IsNullOrWhiteSpace(SettingsClientIdBox.Text)) SaveClientIdFromInput(SettingsClientIdBox.Text);
            else if (!string.IsNullOrWhiteSpace(FlyoutClientIdBox.Text)) SaveClientIdFromInput(FlyoutClientIdBox.Text);
            else if (!string.IsNullOrWhiteSpace(HeroClientIdBox.Text)) SaveClientIdFromInput(HeroClientIdBox.Text);
            await _viewModel.StartSignInAsync();
            if (_isSettingsOpen && _viewModel.IsAwaitingActivation)
            {
                AccountFlyout.ShowAt(AccountBtn);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnCancelSignInClick(object sender, RoutedEventArgs e) => _viewModel.CancelSignIn();

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        try { await _viewModel.SignOutAsync(); AccountFlyout.Hide(); SyncAutoRefreshTimer(); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnCopyActivationCodeClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.DeviceUserCode)) return;
        CopyToClipboard(_viewModel.DeviceUserCode);
        _viewModel.AuthStatusText = $"Copied {_viewModel.DeviceUserCode} — paste it at twitch.tv/activate.";
    }

    private async void OnOpenActivateSiteClick(object sender, RoutedEventArgs e)
    {
        try { await LaunchBrowserAsync(_viewModel.DeviceVerificationUri); }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args) => _viewModel.ClearHandoffNotice();

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        WebLoadingRing.IsActive = true;
        if (_webHost != null) _webHost.Retry();
        else _ = EnsureWebModeActiveAsync(_currentWebTargetUrl);
    }
}
