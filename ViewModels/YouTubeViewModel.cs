using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.ViewModels;

/// <summary>
/// Pure MVVM ViewModel for YouTube Native / Web dual-mode integration.
/// Zero XAML types, zero AppServices locator calls, implements IDisposable.
/// </summary>
public sealed partial class YouTubeViewModel : ObservableObject, IDisposable
{
    public static readonly IReadOnlyList<YouTubeRegionOption> AvailableRegions = new YouTubeRegionOption[]
    {
        new("auto", "Auto (System)"),
        new("US", "United States"),
        new("IN", "India"),
        new("GB", "United Kingdom"),
        new("CA", "Canada"),
        new("AU", "Australia"),
        new("DE", "Germany"),
        new("FR", "France"),
        new("JP", "Japan"),
        new("KR", "South Korea"),
        new("BR", "Brazil")
    };

    public static readonly IReadOnlyList<double> AvailablePlaybackRates = new double[]
    {
        0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0
    };

    public static readonly IReadOnlyList<YouTubeRegionOption> AvailableCaptionLanguages = new YouTubeRegionOption[]
    {
        new("auto", "Auto (Video default)"),
        new("en", "English"),
        new("es", "Spanish"),
        new("fr", "French"),
        new("de", "German"),
        new("hi", "Hindi"),
        new("ja", "Japanese"),
        new("ko", "Korean"),
        new("pt", "Portuguese"),
        new("ar", "Arabic"),
        new("zh-Hans", "Chinese (Simplified)")
    };

    public const int MaxPagedItems = 200;
    private static readonly TimeSpan HomeSnapshotMaxAge = TimeSpan.FromHours(6);

    private readonly IYouTubeAuthService _authService;
    private readonly IYouTubeService _youtubeService;
    private readonly IYouTubeLiveChatService _liveChatService;
    private readonly IYouTubeLocalStore _localStore;
    private readonly ISettingsService _settingsService;
    private readonly IUiDispatcherQueue _dispatcher;

    private readonly Stack<(YouTubeNativeViewKind View, YouTubeRoute? Route)> _historyStack = new();
    private readonly Dictionary<string, string> _shortRatings = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _shortRatingsOrder = new();
    private IDisposable? _memoryTrimToken;
    private const int MaxShortRatings = 200;
    private CancellationTokenSource? _loadCts;
    private string? _homeNextPageToken;
    private string? _searchNextPageToken;
    private string? _channelNextPageToken;
    private string? _commentsNextPageToken;
    private int _shortIndex;
    private int _channelRequestGen;
    private bool _hasStartedOnce;
    private bool _isDisposed;
    private bool _initialized;

    public ObservableCollection<YouTubeCategoryItem> Categories { get; } = [];
    public ObservableCollection<YouTubeVideoItem> HomeVideos { get; } = [];
    public ObservableCollection<YouTubeWatchHistoryEntry> ContinueWatching { get; } = [];
    public ObservableCollection<YouTubeVideoItem> HomeSubscriptionShelf { get; } = [];
    public ObservableCollection<YouTubeVideoItem> ShortsFeed { get; } = [];
    public ObservableCollection<YouTubeChannelItem> SubscriptionChannels { get; } = [];
    public ObservableCollection<YouTubeVideoItem> SubscriptionVideos { get; } = [];
    public ObservableCollection<YouTubeSearchResultItem> SearchResults { get; } = [];
    public ObservableCollection<YouTubeSearchSuggestion> SearchSuggestions { get; } = [];
    public ObservableCollection<YouTubeVideoItem> ChannelVideos { get; } = [];
    public ObservableCollection<YouTubePlaylistItem> ChannelPlaylists { get; } = [];
    public ObservableCollection<YouTubePlaylistItem> MyPlaylists { get; } = [];
    public ObservableCollection<YouTubeVideoItem> PlaylistVideos { get; } = [];
    public ObservableCollection<YouTubeWatchHistoryEntry> LocalHistory { get; } = [];
    public ObservableCollection<YouTubeVideoItem> LocalWatchLater { get; } = [];
    public ObservableCollection<YouTubeVideoItem> UpNextVideos { get; } = [];
    public ObservableCollection<YouTubeChapterItem> WatchChapters { get; } = [];
    public ObservableCollection<YouTubeCommentItem> Comments { get; } = [];
    public ObservableCollection<YouTubeLiveChatMessage> LiveChatMessages { get; } = [];

    private YouTubeViewMode _currentMode = YouTubeViewMode.Native;
    private YouTubeNativeViewKind _activeView = YouTubeNativeViewKind.Home;
    private YouTubeChannelTab _activeChannelTab = YouTubeChannelTab.Videos;
    private bool _isLoading;
    private bool _isInitializingAuth = true;
    private bool _hasError;
    private string _errorMessage = string.Empty;
    private string _handoffNotice = string.Empty;
    private bool _hasHandoffNotice;
    private string _selectedCategoryId = "0";
    private string _searchQuery = string.Empty;
    private YouTubeSearchFilter _searchFilter = new();
    private bool _commentsNewestFirst;
    private bool _isTheaterMode;
    private bool _isGuideExpanded;
    private bool _compactCards;
    private bool _autoplayNext = true;
    private double _defaultPlaybackRate = 1.0;
    private bool _alwaysShowCaptions;
    private string _preferredCaptionLang = "auto";
    private bool _commentsLoading;
    private bool _hasMoreHome;
    private bool _hasMoreSearch;
    private bool _hasMoreChannel;
    private bool _hasMoreComments;
    private string _liveChatStatus = string.Empty;
    private bool _isHomePersonalized;
    private string _homeFeedSubtitle = string.Empty;
    private string _homeGridHeading = "Trending now";
    private string _shortsSourceLabel = string.Empty;

    private YouTubeVideoItem? _currentWatchVideo;
    private YouTubeVideoItem? _currentShortVideo;
    private YouTubeChannelItem? _currentChannel;
    private YouTubePlaylistItem? _currentPlaylist;
    private string _currentWatchRating = "none";
    private string _currentShortRating = "none";
    private string _currentWatchSubscriptionId = string.Empty;
    private bool _isCurrentWatchSubscribed;
    private bool _isCurrentWatchSavedLocally;
    private int _currentWatchStartSeconds;
    private int _activeChapterIndex = -1;

    private bool _isSignedIn;
    private bool _hasWriteScope;
    private bool _hasUserApiKey;
    private bool _hasOAuthClient;
    private string _accountDisplayName = "Sign in";
    private string _accountAvatarUrl = string.Empty;
    private string _authStatusText = string.Empty;
    private string _dataTierBadgeText = "Proxy";
    private string _quotaSummaryText = "API: 0/10,000 · Search: 0/100";
    private double _defaultQuotaRatio;
    private double _searchQuotaRatio;

    public YouTubeViewMode CurrentMode { get => _currentMode; set => SetProperty(ref _currentMode, value); }
    public YouTubeNativeViewKind ActiveView { get => _activeView; set => SetProperty(ref _activeView, value); }
    public YouTubeChannelTab ActiveChannelTab { get => _activeChannelTab; set => SetProperty(ref _activeChannelTab, value); }
    public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
    public bool IsInitializingAuth { get => _isInitializingAuth; set => SetProperty(ref _isInitializingAuth, value); }
    public bool HasError { get => _hasError; set => SetProperty(ref _hasError, value); }
    public string ErrorMessage { get => _errorMessage; set => SetProperty(ref _errorMessage, value); }
    public string HandoffNotice { get => _handoffNotice; set => SetProperty(ref _handoffNotice, value); }
    public bool HasHandoffNotice { get => _hasHandoffNotice; set => SetProperty(ref _hasHandoffNotice, value); }
    public string SelectedCategoryId { get => _selectedCategoryId; set => SetProperty(ref _selectedCategoryId, value); }
    public string SearchQuery { get => _searchQuery; set => SetProperty(ref _searchQuery, value); }
    public YouTubeSearchFilter SearchFilter { get => _searchFilter; set => SetProperty(ref _searchFilter, value); }
    public bool CommentsNewestFirst { get => _commentsNewestFirst; set => SetProperty(ref _commentsNewestFirst, value); }
    public bool IsTheaterMode { get => _isTheaterMode; set => SetProperty(ref _isTheaterMode, value); }
    public bool IsGuideExpanded { get => _isGuideExpanded; set => SetProperty(ref _isGuideExpanded, value); }
    public bool CompactCards { get => _compactCards; set => SetProperty(ref _compactCards, value); }
    public bool AutoplayNext { get => _autoplayNext; set => SetProperty(ref _autoplayNext, value); }
    public double DefaultPlaybackRate { get => _defaultPlaybackRate; set => SetProperty(ref _defaultPlaybackRate, value); }
    public bool AlwaysShowCaptions { get => _alwaysShowCaptions; set => SetProperty(ref _alwaysShowCaptions, value); }
    public string PreferredCaptionLang { get => _preferredCaptionLang; set => SetProperty(ref _preferredCaptionLang, value); }
    public bool CommentsLoading { get => _commentsLoading; set => SetProperty(ref _commentsLoading, value); }
    public bool HasMoreHome { get => _hasMoreHome; set => SetProperty(ref _hasMoreHome, value); }
    public bool HasMoreSearch { get => _hasMoreSearch; set => SetProperty(ref _hasMoreSearch, value); }
    public bool HasMoreChannel { get => _hasMoreChannel; set => SetProperty(ref _hasMoreChannel, value); }
    public bool HasMoreComments { get => _hasMoreComments; set => SetProperty(ref _hasMoreComments, value); }
    public string LiveChatStatus { get => _liveChatStatus; set => SetProperty(ref _liveChatStatus, value); }
    public bool IsHomePersonalized { get => _isHomePersonalized; set => SetProperty(ref _isHomePersonalized, value); }
    public string HomeFeedSubtitle { get => _homeFeedSubtitle; set => SetProperty(ref _homeFeedSubtitle, value); }
    public string HomeGridHeading { get => _homeGridHeading; set => SetProperty(ref _homeGridHeading, value); }
    public string ShortsSourceLabel { get => _shortsSourceLabel; set => SetProperty(ref _shortsSourceLabel, value); }

    public YouTubeVideoItem? CurrentWatchVideo { get => _currentWatchVideo; set => SetProperty(ref _currentWatchVideo, value); }
    public YouTubeVideoItem? CurrentShortVideo { get => _currentShortVideo; set => SetProperty(ref _currentShortVideo, value); }
    public YouTubeChannelItem? CurrentChannel { get => _currentChannel; set => SetProperty(ref _currentChannel, value); }
    public YouTubePlaylistItem? CurrentPlaylist { get => _currentPlaylist; set => SetProperty(ref _currentPlaylist, value); }
    public string CurrentWatchRating { get => _currentWatchRating; set => SetProperty(ref _currentWatchRating, value); }
    public string CurrentShortRating { get => _currentShortRating; set => SetProperty(ref _currentShortRating, value); }
    public string CurrentWatchSubscriptionId { get => _currentWatchSubscriptionId; set => SetProperty(ref _currentWatchSubscriptionId, value); }
    public bool IsCurrentWatchSubscribed { get => _isCurrentWatchSubscribed; set => SetProperty(ref _isCurrentWatchSubscribed, value); }
    public bool IsCurrentWatchSavedLocally { get => _isCurrentWatchSavedLocally; set => SetProperty(ref _isCurrentWatchSavedLocally, value); }
    public int CurrentWatchStartSeconds { get => _currentWatchStartSeconds; set => SetProperty(ref _currentWatchStartSeconds, value); }
    public int ActiveChapterIndex { get => _activeChapterIndex; set => SetProperty(ref _activeChapterIndex, value); }

    public bool IsSignedIn { get => _isSignedIn; set => SetProperty(ref _isSignedIn, value); }
    public bool HasWriteScope { get => _hasWriteScope; set => SetProperty(ref _hasWriteScope, value); }
    public bool HasUserApiKey { get => _hasUserApiKey; set => SetProperty(ref _hasUserApiKey, value); }
    public bool HasOAuthClient { get => _hasOAuthClient; set => SetProperty(ref _hasOAuthClient, value); }
    public string AccountDisplayName { get => _accountDisplayName; set => SetProperty(ref _accountDisplayName, value); }
    public string AccountAvatarUrl { get => _accountAvatarUrl; set => SetProperty(ref _accountAvatarUrl, value); }
    public string AuthStatusText { get => _authStatusText; set => SetProperty(ref _authStatusText, value); }
    public string DataTierBadgeText { get => _dataTierBadgeText; set => SetProperty(ref _dataTierBadgeText, value); }
    public string QuotaSummaryText { get => _quotaSummaryText; set => SetProperty(ref _quotaSummaryText, value); }
    public double DefaultQuotaRatio { get => _defaultQuotaRatio; set => SetProperty(ref _defaultQuotaRatio, value); }
    public double SearchQuotaRatio { get => _searchQuotaRatio; set => SetProperty(ref _searchQuotaRatio, value); }

    public int CurrentShortPosition => ShortsFeed.Count > 0 ? _shortIndex + 1 : 0;
    public int ShortsCount => ShortsFeed.Count;
    public int HiddenVideosCount => _localStore.GetHiddenVideoIds().Count;
    public bool CanGoBackInternal => _historyStack.Count > 0;
    public string EffectiveRegionCode => string.IsNullOrWhiteSpace(_settingsService.Current?.YouTubeRegionCode) ? "auto" : _settingsService.Current.YouTubeRegionCode;
    public int SubsFeedChannelCap => Math.Clamp(_settingsService.Current?.YouTubeSubsFeedChannelCap ?? 15, 5, 50);
    public bool EnableWriteScopePreference => _settingsService.Current?.YouTubeEnableWriteScope ?? false;
    public bool CanUseFullApi => _youtubeService.CurrentDataTier != YouTubeDataTier.ProxySignedOut;
    public string CurrentWebUrl => BuildCurrentWebUrl();

    public YouTubeViewModel(
        IYouTubeAuthService authService,
        IYouTubeService youtubeService,
        IYouTubeLiveChatService liveChatService,
        IYouTubeLocalStore localStore,
        ISettingsService settingsService,
        IUiDispatcherQueue dispatcher)
    {
        _authService = authService;
        _youtubeService = youtubeService;
        _liveChatService = liveChatService;
        _localStore = localStore;
        _settingsService = settingsService;
        _dispatcher = dispatcher;

        CurrentMode = settingsService.Current?.YouTubePreferredMode ?? YouTubeViewMode.Native;
        IsGuideExpanded = settingsService.Current?.YouTubeGuideExpanded ?? false;
        CompactCards = settingsService.Current?.YouTubeCompactCards ?? false;
        AutoplayNext = settingsService.Current?.YouTubeAutoplayNext ?? true;
        IsTheaterMode = settingsService.Current?.YouTubeTheaterDefault ?? false;
        DefaultPlaybackRate = Math.Clamp(settingsService.Current?.YouTubeDefaultPlaybackRate ?? 1.0, 0.25, 2.0);
        AlwaysShowCaptions = settingsService.Current?.YouTubeAlwaysShowCaptions ?? false;
        PreferredCaptionLang = string.IsNullOrWhiteSpace(settingsService.Current?.YouTubePreferredCaptionLang)
            ? "auto"
            : settingsService.Current.YouTubePreferredCaptionLang;

        _authService.AuthStateChanged += OnAuthStateChanged;
        _liveChatService.MessagesReceived += OnLiveChatMessagesReceived;
        _liveChatService.StatusChanged += OnLiveChatStatusChanged;
        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("YouTubeViewModel", tier =>
        {
            if (tier >= MemoryTrimTier.Normal)
            {
                Dispatch(() => ReleaseTransientUiState(clearSearch: tier >= MemoryTrimTier.Deep));
            }
        });
    }

    public void ReleaseTransientUiState(bool clearSearch = true)
    {
        if (ActiveView != YouTubeNativeViewKind.Watch)
        {
            LiveChatMessages.Clear();
            Comments.Clear();
            WatchChapters.Clear();
            UpNextVideos.Clear();
            _commentsNextPageToken = null;
            HasMoreComments = false;
        }
        if (ActiveView != YouTubeNativeViewKind.Shorts)
        {
            ShortsFeed.Clear();
        }
        if (ActiveView != YouTubeNativeViewKind.Channel)
        {
            ChannelVideos.Clear();
            ChannelPlaylists.Clear();
            _channelNextPageToken = null;
            HasMoreChannel = false;
        }
        if (ActiveView != YouTubeNativeViewKind.Playlist)
        {
            PlaylistVideos.Clear();
        }
        if (clearSearch && ActiveView != YouTubeNativeViewKind.Search)
        {
            SearchResults.Clear();
            _searchNextPageToken = null;
            HasMoreSearch = false;
        }
        if (_localStore is YouTubeLocalStore concreteStore)
        {
            concreteStore.FlushPendingWrites();
        }
    }

    public async Task InitializeAsync(YouTubeRoute? initialRoute = null)
    {
        bool isCold = !_hasStartedOnce;
        _hasStartedOnce = true;
        var sw = Stopwatch.StartNew();

        if (!_initialized)
        {
            _initialized = true;
            RefreshLocalCollections();
            RefreshQuotaTelemetry();

            // Optimistic Home snapshot hydration (< 50 ms first paint)
            YouTubeHomeSnapshot? snapshot = _localStore.GetHomeSnapshot(EffectiveRegionCode, HomeSnapshotMaxAge);
            if (snapshot != null && snapshot.HomeVideos.Count > 0)
            {
                HydrateVideosWithLocalState(snapshot.HomeVideos);
                Dispatch(() =>
                {
                    ReplaceCollection(HomeVideos, snapshot.HomeVideos);
                    ReplaceCollection(SubscriptionChannels, snapshot.SubscribedChannels);
                    ReplaceCollection(SubscriptionVideos, snapshot.SubscriptionVideos);
                });
                LumiereDiagnosticsLogger.Log($"[YouTubeLaunchProfile][{(isCold ? "COLD" : "WARM")}] SnapshotPaint={sw.ElapsedMilliseconds}ms videos={snapshot.HomeVideos.Count}");
            }

            await _authService.InitializeAsync().ConfigureAwait(false);
            long authMs = sw.ElapsedMilliseconds;
            SyncAccountState();
            Dispatch(() => IsInitializingAuth = false);
            LumiereDiagnosticsLogger.Log($"[YouTubeLaunchProfile][{(isCold ? "COLD" : "WARM")}] AuthInit={authMs}ms tier={_youtubeService.CurrentDataTier}");
        }

        if (initialRoute != null && initialRoute.Kind != YouTubeRouteKind.Home)
        {
            await NavigateToRouteAsync(initialRoute, pushHistory: false).ConfigureAwait(false);
        }
        else
        {
            await LoadHomeAsync(forceRefresh: false).ConfigureAwait(false);
        }

        LumiereDiagnosticsLogger.Log($"[YouTubeLaunchProfile][{(isCold ? "COLD" : "WARM")}] ReadyTotal={sw.ElapsedMilliseconds}ms");
    }

    public void SetMode(YouTubeViewMode mode)
    {
        if (CurrentMode == mode) return;
        CurrentMode = mode;
        if (_settingsService.Current != null)
        {
            _settingsService.Current.YouTubePreferredMode = mode;
            _settingsService.Save();
        }
        if (mode == YouTubeViewMode.Web)
        {
            _ = _liveChatService.StopAsync();
        }
    }

    public void ToggleGuideExpanded()
    {
        IsGuideExpanded = !IsGuideExpanded;
        if (_settingsService.Current != null)
        {
            _settingsService.Current.YouTubeGuideExpanded = IsGuideExpanded;
            _settingsService.Save();
        }
    }

    public void NavigateBackInternal()
    {
        if (_historyStack.Count == 0) return;
        var prev = _historyStack.Pop();
        ActiveView = prev.View;
        if (prev.View != YouTubeNativeViewKind.Watch)
        {
            _ = _liveChatService.StopAsync();
        }
        if (prev.View == YouTubeNativeViewKind.Watch && prev.Route?.VideoId != null)
        {
            _ = OpenVideoAsync(prev.Route.VideoId, prev.Route.PlaylistId, prev.Route.StartSeconds, pushHistory: false);
        }
        else if (prev.View == YouTubeNativeViewKind.Channel && (!string.IsNullOrWhiteSpace(prev.Route?.ChannelId) || !string.IsNullOrWhiteSpace(prev.Route?.Handle)))
        {
            _ = OpenChannelAsync(prev.Route!.ChannelId, prev.Route.Handle, pushHistory: false);
        }
        else if (prev.View == YouTubeNativeViewKind.Playlist && !string.IsNullOrWhiteSpace(prev.Route?.PlaylistId))
        {
            _ = OpenPlaylistAsync(prev.Route!.PlaylistId!, pushHistory: false);
        }
        else if (prev.View == YouTubeNativeViewKind.Search && !string.IsNullOrWhiteSpace(prev.Route?.SearchQuery))
        {
            _ = RunSearchAsync(prev.Route!.SearchQuery!, pushHistory: false);
        }
        else if (prev.View == YouTubeNativeViewKind.Subscriptions)
        {
            _ = OpenSubscriptionsAsync(pushHistory: false);
        }
        else if (prev.View == YouTubeNativeViewKind.You)
        {
            _ = OpenLibraryAsync(pushHistory: false);
        }
        OnPropertyChanged(nameof(CanGoBackInternal));
    }

    public async Task NavigateToRouteAsync(YouTubeRoute route, bool pushHistory = true)
    {
        if (route == null) return;
        if (route.Kind == YouTubeRouteKind.ExternalWeb)
        {
            Dispatch(() =>
            {
                HandoffNotice = route.UnsupportedReason ?? "This YouTube section is available in Web mode only.";
                HasHandoffNotice = true;
            });
            SetMode(YouTubeViewMode.Web);
            return;
        }

        switch (route.Kind)
        {
            case YouTubeRouteKind.Home:
                ActiveView = YouTubeNativeViewKind.Home;
                await LoadHomeAsync(forceRefresh: false).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Watch when !string.IsNullOrWhiteSpace(route.VideoId):
                await OpenVideoAsync(route.VideoId, route.PlaylistId, route.StartSeconds, pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Short:
                await OpenShortsAsync(route.VideoId, pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Search:
                SearchQuery = route.SearchQuery ?? string.Empty;
                await RunSearchAsync(SearchQuery, pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Channel:
            case YouTubeRouteKind.Handle:
                await OpenChannelAsync(route.ChannelId, route.Handle, pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Playlist when !string.IsNullOrWhiteSpace(route.PlaylistId):
                await OpenPlaylistAsync(route.PlaylistId, pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Subscriptions:
                await OpenSubscriptionsAsync(pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Library:
                await OpenLibraryAsync(pushHistory).ConfigureAwait(false);
                break;
            case YouTubeRouteKind.Settings:
                OpenSettings();
                break;
        }
    }

    public void OpenSettings()
    {
        PushHistory(ActiveView, BuildActiveRoute());
        _ = _liveChatService.StopAsync();
        ActiveView = YouTubeNativeViewKind.Settings;
        RefreshQuotaTelemetry();
        SyncAccountState();
    }

    public async Task LoadHomeAsync(bool forceRefresh, string? categoryId = null)
    {
        string targetCat = categoryId ?? SelectedCategoryId;
        if (forceRefresh) _youtubeService.ClearMemoryCache();

        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.Home;
            SelectedCategoryId = targetCat;
            IsLoading = true;
            HasError = false;
            ErrorMessage = string.Empty;
        });

        CancellationToken ct = ResetLoadCts();
        try
        {
            Task<IReadOnlyList<YouTubeCategoryItem>> catsTask = Categories.Count == 0 || forceRefresh
                ? _youtubeService.GetVideoCategoriesAsync(EffectiveRegionCode, ct)
                : Task.FromResult<IReadOnlyList<YouTubeCategoryItem>>(Categories.ToList());
            Task<YouTubePagedResult<YouTubeVideoItem>> videosTask = _youtubeService.GetPopularVideosAsync(EffectiveRegionCode, targetCat, pageToken: null, maxResults: 30, ct);

            await Task.WhenAll(catsTask, videosTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            IReadOnlyList<YouTubeCategoryItem> cats = await catsTask.ConfigureAwait(false);
            YouTubePagedResult<YouTubeVideoItem> page = await videosTask.ConfigureAwait(false);
            var filtered = FilterHidden(page.Items);
            HydrateVideosWithLocalState(filtered);
            var ranked = RankHomeVideos(filtered, targetCat, out bool personalized);
            _homeNextPageToken = page.NextPageToken;

            Dispatch(() =>
            {
                if (Categories.Count == 0 || forceRefresh) ReplaceCollection(Categories, cats);
                if (ranked.Count > 0 || targetCat != "0" || HomeVideos.Count == 0)
                {
                    ReplaceCollection(HomeVideos, ranked);
                }
                IsHomePersonalized = personalized;
                UpdateHomeFeedLabels(targetCat, personalized);
                RefreshHomeShelves();
                HasMoreHome = !string.IsNullOrWhiteSpace(_homeNextPageToken);
                IsLoading = false;
                if (ranked.Count == 0)
                {
                    if (HomeVideos.Count > 0 && targetCat == "0")
                    {
                        HandoffNotice = "Could not refresh YouTube feed — showing cached videos. Check your API key or connection.";
                        HasHandoffNotice = true;
                    }
                    else
                    {
                        HasError = true;
                        ErrorMessage = "No videos loaded. Check your connection, API key, or switch to Web view.";
                    }
                }
            });

            if (targetCat == "0" && ranked.Count > 0)
            {
                _localStore.SaveHomeSnapshot(new YouTubeHomeSnapshot
                {
                    RegionCode = EffectiveRegionCode,
                    SavedAtUtc = DateTimeOffset.UtcNow,
                    HomeVideos = ranked,
                    SubscribedChannels = SubscriptionChannels.ToList(),
                    SubscriptionVideos = SubscriptionVideos.ToList()
                });
            }

            if (_authService.IsSignedIn && (SubscriptionChannels.Count == 0 || forceRefresh))
            {
                _ = LoadSubscriptionsInBackgroundAsync();
            }

            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    public async Task LoadMoreHomeAsync()
    {
        if (string.IsNullOrWhiteSpace(_homeNextPageToken) || IsLoading || HomeVideos.Count >= MaxPagedItems) return;
        CancellationToken ct = ResetLoadCts();
        try
        {
            YouTubePagedResult<YouTubeVideoItem> page = await _youtubeService.GetPopularVideosAsync(EffectiveRegionCode, SelectedCategoryId, _homeNextPageToken, 24, ct).ConfigureAwait(false);
            var filtered = FilterHidden(page.Items);
            HydrateVideosWithLocalState(filtered);
            _homeNextPageToken = page.NextPageToken;
            Dispatch(() =>
            {
                foreach (YouTubeVideoItem v in filtered)
                {
                    if (HomeVideos.Count >= MaxPagedItems) break;
                    HomeVideos.Add(v);
                }
                HasMoreHome = !string.IsNullOrWhiteSpace(_homeNextPageToken) && HomeVideos.Count < MaxPagedItems;
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public void UpdateSearchSuggestions(string query)
    {
        string trimmed = (query ?? string.Empty).Trim();
        var list = new List<YouTubeSearchSuggestion>();

        // Zero search.list quota burn: type-ahead uses ONLY local recent searches + cached subscribed channels.
        foreach (string recent in _localStore.GetRecentSearches())
        {
            if (string.IsNullOrEmpty(trimmed) || recent.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                list.Add(new YouTubeSearchSuggestion { Label = recent, Subtitle = "Recent search", Query = recent });
                if (list.Count >= 5) break;
            }
        }

        if (!string.IsNullOrEmpty(trimmed))
        {
            foreach (YouTubeChannelItem ch in SubscriptionChannels)
            {
                if (ch.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    ch.Handle.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(new YouTubeSearchSuggestion
                    {
                        Label = ch.Title,
                        Subtitle = "Subscribed channel",
                        Query = ch.Title,
                        ChannelId = ch.Id,
                        AvatarUrl = ch.AvatarUrl
                    });
                    if (list.Count >= 10) break;
                }
            }
        }

        Dispatch(() => ReplaceCollection(SearchSuggestions, list));
    }

    public async Task RunSearchAsync(string query, bool pushHistory = true)
    {
        string trimmed = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        if (pushHistory && ActiveView != YouTubeNativeViewKind.Search) PushHistory(ActiveView, BuildActiveRoute());
        _localStore.AddRecentSearch(trimmed);

        Dispatch(() =>
        {
            SearchQuery = trimmed;
            ActiveView = YouTubeNativeViewKind.Search;
            IsLoading = true;
            HasError = false;
            ErrorMessage = string.Empty;
        });

        CancellationToken ct = ResetLoadCts();
        try
        {
            YouTubePagedResult<YouTubeSearchResultItem> page = await _youtubeService.SearchAsync(trimmed, SearchFilter, EffectiveRegionCode, pageToken: null, maxResults: 20, ct).ConfigureAwait(false);
            LumiereDiagnosticsLogger.Log($"[YouTubeSearch] query='{trimmed}' tier={_youtubeService.CurrentDataTier} results={page.Items.Count}");
            foreach (YouTubeSearchResultItem r in page.Items)
            {
                if (r.Video != null) HydrateVideosWithLocalState(new[] { r.Video });
            }
            _searchNextPageToken = page.NextPageToken;
            Dispatch(() =>
            {
                ReplaceCollection(SearchResults, page.Items);
                HasMoreSearch = !string.IsNullOrWhiteSpace(_searchNextPageToken);
                IsLoading = false;
                if (page.Items.Count == 0)
                {
                    HasError = true;
                    ErrorMessage = "No matching results found.";
                }
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
            RefreshQuotaTelemetry();
        }
    }

    public async Task LoadMoreSearchAsync()
    {
        if (string.IsNullOrWhiteSpace(_searchNextPageToken) || string.IsNullOrWhiteSpace(SearchQuery) || IsLoading || SearchResults.Count >= MaxPagedItems) return;
        CancellationToken ct = ResetLoadCts();
        try
        {
            YouTubePagedResult<YouTubeSearchResultItem> page = await _youtubeService.SearchAsync(SearchQuery, SearchFilter, EffectiveRegionCode, _searchNextPageToken, 20, ct).ConfigureAwait(false);
            foreach (YouTubeSearchResultItem r in page.Items)
            {
                if (r.Video != null) HydrateVideosWithLocalState(new[] { r.Video });
            }
            _searchNextPageToken = page.NextPageToken;
            Dispatch(() =>
            {
                foreach (YouTubeSearchResultItem item in page.Items)
                {
                    if (SearchResults.Count >= MaxPagedItems) break;
                    SearchResults.Add(item);
                }
                HasMoreSearch = !string.IsNullOrWhiteSpace(_searchNextPageToken) && SearchResults.Count < MaxPagedItems;
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    public async Task OpenVideoAsync(string videoId, string? playlistId = null, int startSeconds = 0, bool pushHistory = true)
    {
        if (!YouTubeUrlHelper.IsValidVideoId(videoId)) return;
        if (pushHistory && (ActiveView != YouTubeNativeViewKind.Watch || CurrentWatchVideo?.Id != videoId))
        {
            PushHistory(ActiveView, BuildActiveRoute());
        }

        await _liveChatService.StopAsync().ConfigureAwait(false);
        int effectiveStart = startSeconds > 0 ? startSeconds : _localStore.GetResumeSeconds(videoId);

        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.Watch;
            CurrentWatchStartSeconds = effectiveStart;
            ActiveChapterIndex = -1;
            IsLoading = true;
            HasError = false;
            ErrorMessage = string.Empty;
            LiveChatMessages.Clear();
            LiveChatStatus = string.Empty;
            Comments.Clear();
            WatchChapters.Clear();
        });

        CancellationToken ct = ResetLoadCts();
        try
        {
            YouTubeVideoItem? video = await _youtubeService.GetVideoDetailsAsync(videoId, ct).ConfigureAwait(false);
            if (video == null)
            {
                // Still allow official IFrame playback even when metadata is unavailable.
                video = new YouTubeVideoItem { Id = videoId, Title = "YouTube Video", IsEmbeddable = true };
            }

            List<YouTubeChapterItem> chapters = YouTubeUrlHelper.ParseChapters(video.Description, video.DurationSeconds);
            bool savedLocal = _localStore.IsInLocalWatchLater(video.Id);
            YouTubeChannelItem? existingSub = SubscriptionChannels.FirstOrDefault(c => string.Equals(c.Id, video.ChannelId, StringComparison.Ordinal));

            Dispatch(() =>
            {
                CurrentWatchVideo = video;
                IsCurrentWatchSavedLocally = savedLocal;
                IsCurrentWatchSubscribed = existingSub != null;
                CurrentWatchSubscriptionId = existingSub?.SubscriptionId ?? string.Empty;
                ReplaceCollection(WatchChapters, chapters);
                IsLoading = false;
            });

            _localStore.RecordWatchProgress(video, effectiveStart);
            RefreshLocalCollections();

            // Load Up Next, rating, and comments in parallel without stalling playback start.
            _ = LoadWatchSideDataAsync(video, playlistId, ct);
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    private async Task LoadWatchSideDataAsync(YouTubeVideoItem video, string? playlistId, CancellationToken ct)
    {
        try
        {
            // 1. Up Next: Playlist queue -> same channel uploads -> same-category trending (zero search.list!)
            Task<IReadOnlyList<YouTubeVideoItem>> upNextTask = !string.IsNullOrWhiteSpace(playlistId)
                ? GetPlaylistUpNextAsync(playlistId, video.Id, ct)
                : GetFallbackUpNextAsync(video, ct);

            Task<string?> ratingTask = _authService.IsSignedIn
                ? _youtubeService.GetMyVideoRatingAsync(video.Id, ct)
                : Task.FromResult<string?>(null);

            await Task.WhenAll(upNextTask, ratingTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested || CurrentWatchVideo?.Id != video.Id) return;

            IReadOnlyList<YouTubeVideoItem> upNext = await upNextTask.ConfigureAwait(false);
            string? rating = await ratingTask.ConfigureAwait(false);

            Dispatch(() =>
            {
                ReplaceCollection(UpNextVideos, upNext);
                CurrentWatchRating = rating ?? "none";
            });

            if (CanUseFullApi)
            {
                await LoadCommentsAsync(video.Id, CommentsNewestFirst, reset: true, ct).ConfigureAwait(false);
            }
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task<IReadOnlyList<YouTubeVideoItem>> GetPlaylistUpNextAsync(string playlistId, string currentVideoId, CancellationToken ct)
    {
        YouTubePagedResult<YouTubeVideoItem> pl = await _youtubeService.GetPlaylistVideosAsync(playlistId, pageToken: null, maxResults: 30, ct).ConfigureAwait(false);
        return pl.Items.Where(v => !string.Equals(v.Id, currentVideoId, StringComparison.Ordinal)).ToList();
    }

    private async Task<IReadOnlyList<YouTubeVideoItem>> GetFallbackUpNextAsync(YouTubeVideoItem video, CancellationToken ct)
    {
        if (CanUseFullApi && !string.IsNullOrWhiteSpace(video.ChannelId))
        {
            YouTubePagedResult<YouTubeVideoItem> uploads = await _youtubeService.GetChannelVideosAsync(video.ChannelId, YouTubeChannelTab.Videos, pageToken: null, maxResults: 15, ct).ConfigureAwait(false);
            var filtered = uploads.Items.Where(v => !string.Equals(v.Id, video.Id, StringComparison.Ordinal)).ToList();
            if (filtered.Count >= 4) return filtered;
        }

        YouTubePagedResult<YouTubeVideoItem> popular = await _youtubeService.GetPopularVideosAsync(EffectiveRegionCode, video.CategoryId, pageToken: null, maxResults: 16, ct).ConfigureAwait(false);
        return popular.Items.Where(v => !string.Equals(v.Id, video.Id, StringComparison.Ordinal)).ToList();
    }

    public async Task LoadCommentsAsync(string videoId, bool newestFirst, bool reset, CancellationToken ct = default)
    {
        if (!CanUseFullApi || !YouTubeUrlHelper.IsValidVideoId(videoId)) return;
        Dispatch(() =>
        {
            CommentsNewestFirst = newestFirst;
            CommentsLoading = true;
        });
        try
        {
            string? token = reset ? null : _commentsNextPageToken;
            YouTubePagedResult<YouTubeCommentItem> page = await _youtubeService.GetCommentThreadsAsync(videoId, newestFirst, token, 20, ct).ConfigureAwait(false);
            _commentsNextPageToken = page.NextPageToken;
            Dispatch(() =>
            {
                if (reset)
                {
                    ReplaceCollection(Comments, page.Items);
                }
                else
                {
                    foreach (YouTubeCommentItem c in page.Items)
                    {
                        if (Comments.Count >= MaxPagedItems) break;
                        Comments.Add(c);
                    }
                }
                HasMoreComments = !string.IsNullOrWhiteSpace(_commentsNextPageToken) && Comments.Count < MaxPagedItems;
                CommentsLoading = false;
            });
            RefreshQuotaTelemetry();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() => CommentsLoading = false);
        }
    }

    public async Task LoadCommentRepliesAsync(YouTubeCommentItem comment)
    {
        if (comment == null || string.IsNullOrWhiteSpace(comment.Id)) return;
        IReadOnlyList<YouTubeCommentItem> replies = await _youtubeService.GetCommentRepliesAsync(comment.Id, 20).ConfigureAwait(false);
        Dispatch(() =>
        {
            comment.Replies = replies.ToList();
            comment.IsExpanded = true;
        });
        RefreshQuotaTelemetry();
    }

    public async Task<bool> PostCommentAsync(string text)
    {
        if (CurrentWatchVideo == null || string.IsNullOrWhiteSpace(text)) return false;
        YouTubeCommentItem? created = await _youtubeService.PostCommentAsync(CurrentWatchVideo.Id, text).ConfigureAwait(false);
        if (created != null)
        {
            Dispatch(() => Comments.Insert(0, created));
            RefreshQuotaTelemetry();
            return true;
        }
        return false;
    }

    public async Task StartLiveChatIfAvailableAsync()
    {
        string? chatId = CurrentWatchVideo?.ActiveLiveChatId;
        if (!string.IsNullOrWhiteSpace(chatId))
        {
            await _liveChatService.StartAsync(chatId).ConfigureAwait(false);
        }
    }

    public Task StopLiveChatAsync() => _liveChatService.StopAsync();

    public Task<bool> SendLiveChatMessageAsync(string text)
    {
        string? chatId = CurrentWatchVideo?.ActiveLiveChatId;
        return string.IsNullOrWhiteSpace(chatId)
            ? Task.FromResult(false)
            : _liveChatService.SendMessageAsync(chatId, text);
    }

    public void UpdateWatchPlaybackTime(double currentSeconds, double durationSeconds)
    {
        YouTubeVideoItem? v = CurrentWatchVideo;
        if (v == null || v.IsLive) return;
        int sec = (int)Math.Floor(currentSeconds);
        if (sec > 0 && sec % 5 == 0)
        {
            _localStore.RecordWatchProgress(v, sec);
        }

        if (WatchChapters.Count > 0)
        {
            int idx = -1;
            for (int i = 0; i < WatchChapters.Count; i++)
            {
                if (WatchChapters[i].StartSeconds <= sec) idx = i;
                else break;
            }
            if (idx != ActiveChapterIndex)
            {
                Dispatch(() => ActiveChapterIndex = idx);
            }
        }
    }

    public async Task OpenShortsAsync(string? startVideoId = null, bool pushHistory = true)
    {
        if (pushHistory && ActiveView != YouTubeNativeViewKind.Shorts) PushHistory(ActiveView, BuildActiveRoute());
        await _liveChatService.StopAsync().ConfigureAwait(false);
        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.Shorts;
            IsLoading = true;
            HasError = false;
        });

        CancellationToken ct = ResetLoadCts();
        try
        {
            var shorts = new List<YouTubeVideoItem>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            bool usedUush = false;
            bool usedTrendingFallback = false;

            if (!string.IsNullOrWhiteSpace(startVideoId) && YouTubeUrlHelper.IsValidVideoId(startVideoId))
            {
                YouTubeVideoItem? single = await _youtubeService.GetVideoDetailsAsync(startVideoId, ct).ConfigureAwait(false);
                if (single != null && seenIds.Add(single.Id)) shorts.Add(single);
            }

            // 1. Primary source: official per-channel UUSH Shorts playlists from subscribed channels (1 quota unit/channel, 0 search quota).
            if (_authService.IsSignedIn)
            {
                IReadOnlyList<YouTubeChannelItem> subChannels = SubscriptionChannels.ToList();
                if (subChannels.Count == 0)
                {
                    YouTubePagedResult<YouTubeChannelItem> subs = await _youtubeService.GetMySubscriptionsAsync(pageToken: null, maxResults: 50, ct).ConfigureAwait(false);
                    subChannels = subs.Items;
                    if (subChannels.Count > 0)
                    {
                        Dispatch(() => ReplaceCollection(SubscriptionChannels, subChannels));
                    }
                }

                if (subChannels.Count > 0)
                {
                    var recentChannelOrder = LocalHistory
                        .Where(h => !string.IsNullOrWhiteSpace(h.ChannelId))
                        .GroupBy(h => h.ChannelId, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => g.Max(e => e.WatchedAtUtc), StringComparer.Ordinal);

                    List<YouTubeChannelItem> selectedChannels = subChannels
                        .Where(c => !string.IsNullOrWhiteSpace(c.Id) && c.Id.StartsWith("UC", StringComparison.Ordinal))
                        .OrderByDescending(c => recentChannelOrder.TryGetValue(c.Id, out DateTimeOffset ts) ? ts : DateTimeOffset.MinValue)
                        .Take(10)
                        .ToList();

                    using var gate = new SemaphoreSlim(4, 4);
                    Task<IReadOnlyList<YouTubeVideoItem>>[] tasks = selectedChannels.Select(async ch =>
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            YouTubePagedResult<YouTubeVideoItem> res = await _youtubeService.GetChannelVideosAsync(
                                ch.Id, YouTubeChannelTab.Shorts, pageToken: null, maxResults: 6, ct).ConfigureAwait(false);
                            return (IReadOnlyList<YouTubeVideoItem>)FilterHidden(res.Items).Where(v => v.IsShort).ToList();
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                            return Array.Empty<YouTubeVideoItem>();
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }).ToArray();

                    IReadOnlyList<YouTubeVideoItem>[] perChannel = await Task.WhenAll(tasks).ConfigureAwait(false);
                    // Round-robin interleave so consecutive swipes mix creators instead of stacking one channel.
                    int maxLen = perChannel.Length > 0 ? perChannel.Max(list => list.Count) : 0;
                    for (int idx = 0; idx < maxLen; idx++)
                    {
                        foreach (IReadOnlyList<YouTubeVideoItem> list in perChannel)
                        {
                            if (idx >= list.Count) continue;
                            YouTubeVideoItem v = list[idx];
                            if (seenIds.Add(v.Id))
                            {
                                shorts.Add(v);
                                usedUush = true;
                            }
                        }
                    }
                }
            }

            // 2. Fill from already-loaded short videos in Subscriptions / Home without extra API calls.
            if (shorts.Count < 8)
            {
                IEnumerable<YouTubeVideoItem> cachedShorts = FilterHidden(SubscriptionVideos.Concat(HomeVideos).Where(v => v.IsShort).ToList());
                foreach (YouTubeVideoItem v in cachedShorts)
                {
                    if (seenIds.Add(v.Id)) shorts.Add(v);
                }
            }

            // 3. Last resort (signed out or empty UUSH): strictly <= 61s non-live videos from mostPopular (never <= 90s trailers).
            if (shorts.Count < 4)
            {
                YouTubePagedResult<YouTubeVideoItem> pop = await _youtubeService.GetPopularVideosAsync(EffectiveRegionCode, categoryId: null, pageToken: null, maxResults: 50, ct).ConfigureAwait(false);
                foreach (YouTubeVideoItem v in FilterHidden(pop.Items).Where(i => i.IsShort))
                {
                    if (seenIds.Add(v.Id))
                    {
                        shorts.Add(v);
                        usedTrendingFallback = true;
                    }
                }
            }

            HydrateVideosWithLocalState(shorts);
            string sourceLabel = usedUush && usedTrendingFallback
                ? "Subscriptions Shorts + trending clips"
                : usedUush
                    ? "From your subscriptions · Real Shorts (UUSH)"
                    : "Short trending clips · Sign in for UUSH Shorts";

            _shortIndex = 0;
            Dispatch(() =>
            {
                ShortsSourceLabel = sourceLabel;
                ReplaceCollection(ShortsFeed, shorts);
                CurrentShortVideo = shorts.Count > 0 ? shorts[0] : null;
                CurrentShortRating = CurrentShortVideo != null && _shortRatings.TryGetValue(CurrentShortVideo.Id, out string? savedRating)
                    ? savedRating
                    : "none";
                IsLoading = false;
                if (shorts.Count == 0)
                {
                    HasError = true;
                    ErrorMessage = "No real Shorts (≤60s) found. Sign in to pull UUSH Shorts from subscriptions or switch to Web view.";
                }
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    public void MoveShort(int delta)
    {
        if (ShortsFeed.Count == 0) return;
        int next = Math.Clamp(_shortIndex + delta, 0, ShortsFeed.Count - 1);
        if (next == _shortIndex) return;
        _shortIndex = next;
        YouTubeVideoItem nextShort = ShortsFeed[_shortIndex];
        CurrentShortRating = _shortRatings.TryGetValue(nextShort.Id, out string? saved) ? saved : "none";
        CurrentShortVideo = nextShort;
        OnPropertyChanged(nameof(CurrentShortPosition));
    }

    public async Task OpenSubscriptionsAsync(bool pushHistory = true)
    {
        if (pushHistory && ActiveView != YouTubeNativeViewKind.Subscriptions) PushHistory(ActiveView, BuildActiveRoute());
        await _liveChatService.StopAsync().ConfigureAwait(false);
        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.Subscriptions;
            IsLoading = true;
            HasError = false;
            ErrorMessage = string.Empty;
        });

        if (!_authService.IsSignedIn)
        {
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = "Sign in with Google OAuth inside YouTube Settings to view your Subscriptions feed.";
            });
            return;
        }

        await LoadSubscriptionsInBackgroundAsync().ConfigureAwait(false);
        Dispatch(() => IsLoading = false);
    }

    private async Task LoadSubscriptionsInBackgroundAsync()
    {
        try
        {
            var allSubs = new List<YouTubeChannelItem>();
            string? pageToken = null;
            for (int page = 0; page < 4; page++)
            {
                YouTubePagedResult<YouTubeChannelItem> subs = await _youtubeService.GetMySubscriptionsAsync(pageToken: pageToken, maxResults: 50).ConfigureAwait(false);
                if (subs.Items.Count > 0) allSubs.AddRange(subs.Items);
                pageToken = subs.NextPageToken;
                if (string.IsNullOrWhiteSpace(pageToken) || subs.Items.Count == 0 || allSubs.Count >= 200) break;
            }

            var pinned = new HashSet<string>(_localStore.GetPinnedChannelIds(), StringComparer.Ordinal);
            allSubs = allSubs
                .OrderByDescending(c => pinned.Contains(c.Id))
                .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();

            IReadOnlyList<YouTubeVideoItem> feed = await _youtubeService.GetSubscriptionsFeedAsync(allSubs, SubsFeedChannelCap).ConfigureAwait(false);
            HydrateVideosWithLocalState(feed);

            Dispatch(() =>
            {
                ReplaceCollection(SubscriptionChannels, allSubs);
                ReplaceCollection(SubscriptionVideos, feed);
                if (HomeVideos.Count > 0)
                {
                    var reRanked = RankHomeVideos(HomeVideos.ToList(), SelectedCategoryId, out bool personalized);
                    ReplaceCollection(HomeVideos, reRanked);
                    IsHomePersonalized = personalized;
                    UpdateHomeFeedLabels(SelectedCategoryId, personalized);
                }
                RefreshHomeShelves();
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public async Task<bool> RemoveItemFromCurrentPlaylistAsync(YouTubeVideoItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.PlaylistItemId) ||
            !_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            return false;
        }
        bool ok = await _youtubeService.RemovePlaylistItemAsync(item.PlaylistItemId).ConfigureAwait(false);
        if (ok)
        {
            Dispatch(() =>
            {
                PlaylistVideos.Remove(item);
                if (CurrentPlaylist != null && CurrentPlaylist.ItemCount > 0) CurrentPlaylist.ItemCount--;
            });
            RefreshQuotaTelemetry();
        }
        return ok;
    }

    public async Task OpenLibraryAsync(bool pushHistory = true)
    {
        if (pushHistory && ActiveView != YouTubeNativeViewKind.You) PushHistory(ActiveView, BuildActiveRoute());
        await _liveChatService.StopAsync().ConfigureAwait(false);
        RefreshLocalCollections();
        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.You;
            IsLoading = _authService.IsSignedIn;
            HasError = false;
        });

        if (_authService.IsSignedIn)
        {
            try
            {
                var allPlaylists = new List<YouTubePlaylistItem>();
                string? plToken = null;
                for (int page = 0; page < 4; page++)
                {
                    YouTubePagedResult<YouTubePlaylistItem> pls = await _youtubeService.GetMyPlaylistsAsync(pageToken: plToken, maxResults: 50).ConfigureAwait(false);
                    if (pls.Items.Count > 0) allPlaylists.AddRange(pls.Items);
                    plToken = pls.NextPageToken;
                    if (string.IsNullOrWhiteSpace(plToken) || pls.Items.Count == 0 || allPlaylists.Count >= 100) break;
                }
                Dispatch(() =>
                {
                    ReplaceCollection(MyPlaylists, allPlaylists);
                    IsLoading = false;
                });
                RefreshQuotaTelemetry();
            }
            catch (OperationCanceledException)
            {
                Dispatch(() => IsLoading = false);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                Dispatch(() => IsLoading = false);
            }
        }
    }

    public async Task OpenChannelAsync(string? channelId, string? handle = null, bool pushHistory = true)
    {
        int gen = Interlocked.Increment(ref _channelRequestGen);
        if (pushHistory && ActiveView != YouTubeNativeViewKind.Channel) PushHistory(ActiveView, BuildActiveRoute());
        await _liveChatService.StopAsync().ConfigureAwait(false);
        if (gen != Volatile.Read(ref _channelRequestGen)) return;

        _channelNextPageToken = null;
        Dispatch(() =>
        {
            if (gen != Volatile.Read(ref _channelRequestGen)) return;
            ActiveView = YouTubeNativeViewKind.Channel;
            ActiveChannelTab = YouTubeChannelTab.Videos;
            CurrentChannel = null;
            ChannelVideos.Clear();
            ChannelPlaylists.Clear();
            HasMoreChannel = false;
            IsLoading = true;
            HasError = false;
            ErrorMessage = string.Empty;
        });

        if (!CanUseFullApi)
        {
            Dispatch(() =>
            {
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                IsLoading = false;
                HasError = true;
                ErrorMessage = "Add a YouTube Data API v3 key or sign in inside YouTube Settings to browse native channel pages.";
            });
            return;
        }

        try
        {
            YouTubeChannelItem? ch = await _youtubeService.GetChannelAsync(channelId, handle).ConfigureAwait(false);
            if (gen != Volatile.Read(ref _channelRequestGen)) return;

            if (ch == null)
            {
                Dispatch(() =>
                {
                    if (gen != Volatile.Read(ref _channelRequestGen)) return;
                    IsLoading = false;
                    HasError = true;
                    ErrorMessage = "Channel could not be loaded.";
                });
                return;
            }

            YouTubeChannelItem? subMatch = SubscriptionChannels.FirstOrDefault(s => string.Equals(s.Id, ch.Id, StringComparison.Ordinal));
            if (subMatch != null)
            {
                ch.IsSubscribed = true;
                ch.SubscriptionId = subMatch.SubscriptionId;
            }

            Dispatch(() =>
            {
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                CurrentChannel = ch;
            });
            // Pass ch.Id explicitly instead of reading CurrentChannel after an async UI Dispatch.
            await LoadChannelTabCoreAsync(ch.Id, YouTubeChannelTab.Videos, gen).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (gen != Volatile.Read(ref _channelRequestGen)) return;
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    public Task LoadChannelTabAsync(YouTubeChannelTab tab)
    {
        string? channelId = CurrentChannel?.Id;
        if (string.IsNullOrWhiteSpace(channelId)) return Task.CompletedTask;
        int gen = Interlocked.Increment(ref _channelRequestGen);
        return LoadChannelTabCoreAsync(channelId, tab, gen);
    }

    private async Task LoadChannelTabCoreAsync(string channelId, YouTubeChannelTab tab, int gen)
    {
        _channelNextPageToken = null;
        Dispatch(() =>
        {
            if (gen != Volatile.Read(ref _channelRequestGen)) return;
            ActiveChannelTab = tab;
            HasMoreChannel = false;
            if (tab == YouTubeChannelTab.Playlists) ChannelPlaylists.Clear();
            else if (tab != YouTubeChannelTab.About) ChannelVideos.Clear();
            IsLoading = tab != YouTubeChannelTab.About;
        });
        try
        {
            if (tab == YouTubeChannelTab.Playlists)
            {
                YouTubePagedResult<YouTubePlaylistItem> pls = await _youtubeService.GetChannelPlaylistsAsync(channelId, pageToken: null, maxResults: 24).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                Dispatch(() =>
                {
                    if (gen != Volatile.Read(ref _channelRequestGen)) return;
                    ReplaceCollection(ChannelPlaylists, pls.Items);
                    IsLoading = false;
                });
            }
            else if (tab == YouTubeChannelTab.About)
            {
                Dispatch(() =>
                {
                    if (gen != Volatile.Read(ref _channelRequestGen)) return;
                    IsLoading = false;
                });
            }
            else
            {
                YouTubePagedResult<YouTubeVideoItem> vids = await _youtubeService.GetChannelVideosAsync(channelId, tab, pageToken: null, maxResults: 24).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                _channelNextPageToken = vids.NextPageToken;
                HydrateVideosWithLocalState(vids.Items);
                Dispatch(() =>
                {
                    if (gen != Volatile.Read(ref _channelRequestGen)) return;
                    ReplaceCollection(ChannelVideos, vids.Items);
                    HasMoreChannel = !string.IsNullOrWhiteSpace(_channelNextPageToken);
                    IsLoading = false;
                });
            }
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (gen != Volatile.Read(ref _channelRequestGen)) return;
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                IsLoading = false;
            });
        }
    }

    public async Task LoadMoreChannelVideosAsync()
    {
        string? channelId = CurrentChannel?.Id;
        string? token = _channelNextPageToken;
        if (string.IsNullOrWhiteSpace(channelId) || string.IsNullOrWhiteSpace(token) || IsLoading || ChannelVideos.Count >= MaxPagedItems) return;
        int gen = Volatile.Read(ref _channelRequestGen);
        try
        {
            YouTubePagedResult<YouTubeVideoItem> vids = await _youtubeService.GetChannelVideosAsync(channelId, ActiveChannelTab, token, 24).ConfigureAwait(false);
            if (gen != Volatile.Read(ref _channelRequestGen)) return;
            _channelNextPageToken = vids.NextPageToken;
            HydrateVideosWithLocalState(vids.Items);
            Dispatch(() =>
            {
                if (gen != Volatile.Read(ref _channelRequestGen)) return;
                foreach (YouTubeVideoItem v in vids.Items)
                {
                    if (ChannelVideos.Count >= MaxPagedItems) break;
                    ChannelVideos.Add(v);
                }
                HasMoreChannel = !string.IsNullOrWhiteSpace(_channelNextPageToken) && ChannelVideos.Count < MaxPagedItems;
            });
            RefreshQuotaTelemetry();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public async Task OpenPlaylistAsync(string playlistId, bool pushHistory = true)
    {
        if (string.IsNullOrWhiteSpace(playlistId)) return;
        if (pushHistory && ActiveView != YouTubeNativeViewKind.Playlist) PushHistory(ActiveView, BuildActiveRoute());
        await _liveChatService.StopAsync().ConfigureAwait(false);
        Dispatch(() =>
        {
            ActiveView = YouTubeNativeViewKind.Playlist;
            IsLoading = true;
            HasError = false;
        });

        try
        {
            Task<YouTubePlaylistItem?> metaTask = playlistId == "LL"
                ? Task.FromResult<YouTubePlaylistItem?>(new YouTubePlaylistItem { Id = "LL", Title = "Liked Videos" })
                : _youtubeService.GetPlaylistMetadataAsync(playlistId);
            Task<YouTubePagedResult<YouTubeVideoItem>> videosTask = _youtubeService.GetPlaylistVideosAsync(playlistId, pageToken: null, maxResults: 50);
            await Task.WhenAll(metaTask, videosTask).ConfigureAwait(false);

            YouTubePlaylistItem? meta = await metaTask.ConfigureAwait(false);
            YouTubePagedResult<YouTubeVideoItem> page = await videosTask.ConfigureAwait(false);
            HydrateVideosWithLocalState(page.Items);
            Dispatch(() =>
            {
                CurrentPlaylist = meta ?? new YouTubePlaylistItem { Id = playlistId, Title = "Playlist" };
                if (CurrentPlaylist.ItemCount == 0) CurrentPlaylist.ItemCount = page.Items.Count;
                ReplaceCollection(PlaylistVideos, page.Items);
                IsLoading = false;
            });
            RefreshQuotaTelemetry();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            Dispatch(() =>
            {
                IsLoading = false;
                HasError = true;
                ErrorMessage = ex.Message;
            });
        }
    }

    public async Task ToggleLikeAsync(string targetRating)
    {
        if (CurrentWatchVideo == null) return;
        if (!_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            Dispatch(() => AuthStatusText = "Enable Write Scope & sign in inside YouTube Settings to rate videos.");
            return;
        }
        string prev = CurrentWatchRating;
        string next = string.Equals(prev, targetRating, StringComparison.OrdinalIgnoreCase) ? "none" : targetRating;
        bool ok = await _youtubeService.RateVideoAsync(CurrentWatchVideo.Id, next).ConfigureAwait(false);
        if (ok)
        {
            Dispatch(() =>
            {
                if (CurrentWatchVideo != null)
                {
                    if (prev == "like" && next != "like" && CurrentWatchVideo.LikeCount > 0) CurrentWatchVideo.LikeCount--;
                    else if (prev != "like" && next == "like") CurrentWatchVideo.LikeCount++;
                    OnPropertyChanged(nameof(CurrentWatchVideo));
                }
                CurrentWatchRating = next;
            });
            RefreshQuotaTelemetry();
        }
    }

    public async Task RateShortAsync(string targetRating)
    {
        if (CurrentShortVideo == null) return;
        if (!_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            Dispatch(() => AuthStatusText = "Enable Write Scope & sign in inside YouTube Settings to rate Shorts.");
            return;
        }
        string prev = CurrentShortRating;
        string next = string.Equals(prev, targetRating, StringComparison.OrdinalIgnoreCase) ? "none" : targetRating;
        bool ok = await _youtubeService.RateVideoAsync(CurrentShortVideo.Id, next).ConfigureAwait(false);
        if (ok)
        {
            Dispatch(() =>
            {
                if (CurrentShortVideo != null)
                {
                    if (_shortRatings.ContainsKey(CurrentShortVideo.Id))
                    {
                        _shortRatingsOrder.Remove(CurrentShortVideo.Id);
                    }
                    else if (_shortRatings.Count >= MaxShortRatings && _shortRatingsOrder.Last != null)
                    {
                        _shortRatings.Remove(_shortRatingsOrder.Last.Value);
                        _shortRatingsOrder.RemoveLast();
                    }
                    _shortRatings[CurrentShortVideo.Id] = next;
                    _shortRatingsOrder.AddFirst(CurrentShortVideo.Id);
                    if (prev == "like" && next != "like" && CurrentShortVideo.LikeCount > 0) CurrentShortVideo.LikeCount--;
                    else if (prev != "like" && next == "like") CurrentShortVideo.LikeCount++;
                    OnPropertyChanged(nameof(CurrentShortVideo));
                }
                CurrentShortRating = next;
            });
            RefreshQuotaTelemetry();
        }
    }

    public async Task ToggleSubscribeCurrentWatchAsync()
    {
        if (CurrentWatchVideo == null || string.IsNullOrWhiteSpace(CurrentWatchVideo.ChannelId)) return;
        await ToggleSubscribeAsync(CurrentWatchVideo.ChannelId, IsCurrentWatchSubscribed, CurrentWatchSubscriptionId).ConfigureAwait(false);
    }

    public async Task ToggleSubscribeCurrentChannelAsync()
    {
        if (CurrentChannel == null) return;
        await ToggleSubscribeAsync(CurrentChannel.Id, CurrentChannel.IsSubscribed, CurrentChannel.SubscriptionId).ConfigureAwait(false);
    }

    private async Task ToggleSubscribeAsync(string channelId, bool currentlySubscribed, string subscriptionId)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            Dispatch(() => AuthStatusText = "Enable Write Scope & sign in inside YouTube Settings to subscribe.");
            return;
        }

        if (currentlySubscribed && !string.IsNullOrWhiteSpace(subscriptionId))
        {
            if (await _youtubeService.UnsubscribeAsync(subscriptionId).ConfigureAwait(false))
            {
                Dispatch(() =>
                {
                    if (CurrentWatchVideo?.ChannelId == channelId)
                    {
                        IsCurrentWatchSubscribed = false;
                        CurrentWatchSubscriptionId = string.Empty;
                    }
                    if (CurrentChannel?.Id == channelId)
                    {
                        CurrentChannel.IsSubscribed = false;
                        CurrentChannel.SubscriptionId = string.Empty;
                    }
                    YouTubeChannelItem? existingSub = SubscriptionChannels.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.Ordinal));
                    if (existingSub != null)
                    {
                        SubscriptionChannels.Remove(existingSub);
                    }
                });
                RefreshQuotaTelemetry();
            }
        }
        else
        {
            string? newSubId = await _youtubeService.SubscribeToChannelAsync(channelId).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(newSubId))
            {
                Dispatch(() =>
                {
                    if (CurrentWatchVideo?.ChannelId == channelId)
                    {
                        IsCurrentWatchSubscribed = true;
                        CurrentWatchSubscriptionId = newSubId;
                    }
                    if (CurrentChannel?.Id == channelId)
                    {
                        CurrentChannel.IsSubscribed = true;
                        CurrentChannel.SubscriptionId = newSubId;
                    }
                    if (!SubscriptionChannels.Any(c => string.Equals(c.Id, channelId, StringComparison.Ordinal)))
                    {
                        SubscriptionChannels.Add(new YouTubeChannelItem
                        {
                            Id = channelId,
                            SubscriptionId = newSubId,
                            IsSubscribed = true,
                            Title = CurrentChannel?.Id == channelId ? CurrentChannel.Title : (CurrentWatchVideo?.ChannelTitle ?? string.Empty),
                            AvatarUrl = CurrentChannel?.Id == channelId ? CurrentChannel.AvatarUrl : (CurrentWatchVideo?.ChannelAvatarUrl ?? string.Empty),
                            UploadsPlaylistId = YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UU")
                        });
                    }
                });
                RefreshQuotaTelemetry();
            }
        }
    }

    public async Task<bool> AddCurrentVideoToPlaylistAsync(string playlistId)
    {
        if (CurrentWatchVideo == null || string.IsNullOrWhiteSpace(playlistId) ||
            !_authService.IsSignedIn || !_authService.HasWriteScope)
        {
            return false;
        }
        bool ok = await _youtubeService.AddVideoToPlaylistAsync(playlistId, CurrentWatchVideo.Id).ConfigureAwait(false);
        if (ok) RefreshQuotaTelemetry();
        return ok;
    }

    public bool TogglePinChannel(string? channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return false;
        bool pinned = _localStore.ToggleChannelPin(channelId);
        return pinned;
    }

    public bool IsChannelPinned(string? channelId) => _localStore.IsChannelPinned(channelId);

    public void ToggleLocalWatchLater(YouTubeVideoItem video)
    {
        if (video == null) return;
        bool added = _localStore.ToggleLocalWatchLater(video);
        RefreshLocalCollections();
        if (CurrentWatchVideo?.Id == video.Id) IsCurrentWatchSavedLocally = added;
    }

    public void HideVideo(YouTubeVideoItem video)
    {
        if (video == null) return;
        _localStore.HideVideo(video.Id);
        Dispatch(() =>
        {
            HomeVideos.Remove(video);
            HomeSubscriptionShelf.Remove(video);
            OnPropertyChanged(nameof(HiddenVideosCount));
        });
    }

    public int ClearHiddenVideos()
    {
        int count = _localStore.GetHiddenVideoIds().Count;
        if (count == 0) return 0;
        _localStore.ClearHiddenVideos();
        Dispatch(() => OnPropertyChanged(nameof(HiddenVideosCount)));
        return count;
    }

    public void ClearMemoryCache() => _youtubeService.ClearMemoryCache();

    public void ClearLocalHistory()
    {
        _localStore.ClearHistory();
        RefreshLocalCollections();
    }

    public Task<bool> SignInAsync(bool requestWriteScope) => _authService.SignInWithLoopbackPkceAsync(requestWriteScope);

    public async Task<bool> SwitchGoogleAccountAsync(bool requestWriteScope)
    {
        await _liveChatService.StopAsync().ConfigureAwait(false);
        bool ok = await _authService.SignInWithLoopbackPkceAsync(requestWriteScope).ConfigureAwait(false);
        if (ok)
        {
            _youtubeService.ClearMemoryCache();
            SyncAccountState();
            string name = _authService.CurrentUser?.DisplayName ?? "Google account";
            Dispatch(() => AuthStatusText = $"Signed in via Google OAuth as {name}.");
            _ = LoadSubscriptionsInBackgroundAsync();
        }
        else
        {
            SyncAccountState();
        }
        return ok;
    }

    public async Task SignOutSoftAsync()
    {
        await _liveChatService.StopAsync().ConfigureAwait(false);
        await _authService.RevokeAndSignOutAsync().ConfigureAwait(false);
        _youtubeService.ClearMemoryCache();
        Dispatch(() =>
        {
            SubscriptionChannels.Clear();
            SubscriptionVideos.Clear();
            MyPlaylists.Clear();
            CurrentWatchRating = "none";
            CurrentShortRating = "none";
            IsCurrentWatchSubscribed = false;
            CurrentWatchSubscriptionId = string.Empty;
            AuthStatusText = "Signed out. Local Watch History, Watch Later, and API key were kept.";
        });
        RefreshQuotaTelemetry();
        SyncAccountState();
    }

    public Task AutoAdvanceUpNextAsync()
    {
        if (!AutoplayNext || UpNextVideos.Count == 0 || ActiveView != YouTubeNativeViewKind.Watch)
        {
            return Task.CompletedTask;
        }
        return OpenVideoAsync(UpNextVideos[0].Id, CurrentWatchVideo?.PlaylistId);
    }

    public async Task DisconnectAndWipeAllDataAsync()
    {
        await _liveChatService.StopAsync().ConfigureAwait(false);
        await _authService.RevokeAndSignOutAsync().ConfigureAwait(false);
        _youtubeService.ClearMemoryCache();
        _localStore.WipeAllData();
        _youtubeService.QuotaTracker.ResetForSignOutOrWipe();
        Dispatch(() =>
        {
            SubscriptionChannels.Clear();
            SubscriptionVideos.Clear();
            MyPlaylists.Clear();
            LocalHistory.Clear();
            LocalWatchLater.Clear();
            OnPropertyChanged(nameof(HiddenVideosCount));
            AuthStatusText = "Signed out and deleted all locally cached YouTube data.";
        });
        RefreshQuotaTelemetry();
        SyncAccountState();
    }

    public void SaveSettingsPreferences(string regionCode, bool compactCards, bool autoplayNext, bool theaterDefault, int subsCap, bool enableWriteScope)
    {
        if (_settingsService.Current != null)
        {
            _settingsService.Current.YouTubeRegionCode = string.IsNullOrWhiteSpace(regionCode) ? "auto" : regionCode.Trim();
            _settingsService.Current.YouTubeCompactCards = compactCards;
            _settingsService.Current.YouTubeAutoplayNext = autoplayNext;
            _settingsService.Current.YouTubeTheaterDefault = theaterDefault;
            _settingsService.Current.YouTubeSubsFeedChannelCap = Math.Clamp(subsCap, 5, 50);
            _settingsService.Current.YouTubeEnableWriteScope = enableWriteScope;
            _settingsService.Save();
        }
        CompactCards = compactCards;
        AutoplayNext = autoplayNext;
        IsTheaterMode = theaterDefault;
        SyncAccountState();
    }

    public void SavePlayerPreferences(double playbackRate, bool alwaysShowCaptions, string preferredCaptionLang)
    {
        double clampedRate = Math.Clamp(playbackRate, 0.25, 2.0);
        string lang = string.IsNullOrWhiteSpace(preferredCaptionLang) ? "auto" : preferredCaptionLang.Trim();
        if (_settingsService.Current != null)
        {
            _settingsService.Current.YouTubeDefaultPlaybackRate = clampedRate;
            _settingsService.Current.YouTubeAlwaysShowCaptions = alwaysShowCaptions;
            _settingsService.Current.YouTubePreferredCaptionLang = lang;
            _settingsService.Save();
        }
        DefaultPlaybackRate = clampedRate;
        AlwaysShowCaptions = alwaysShowCaptions;
        PreferredCaptionLang = lang;
    }

    public bool TryImportOAuthClientSecretsJson(string json)
    {
        YouTubeOAuthClientConfig? cfg = _authService.ParseClientSecretsJson(json);
        if (cfg == null)
        {
            Dispatch(() => AuthStatusText = "Invalid Google Cloud Desktop OAuth JSON file (expected 'installed' object).");
            return false;
        }
        _authService.SaveOAuthCredentials(cfg.ClientId, cfg.ClientSecret);
        SyncAccountState();
        Dispatch(() => AuthStatusText = "Google OAuth Desktop credentials imported securely.");
        return true;
    }

    public void SaveApiKey(string apiKey)
    {
        _authService.SaveUserApiKey(apiKey);
        _youtubeService.ClearMemoryCache();
        _localStore.ClearHomeSnapshot();
        SyncAccountState();
        Dispatch(() => AuthStatusText = string.IsNullOrWhiteSpace(apiKey) ? "Removed custom API key." : "Custom YouTube Data API v3 key saved.");
    }

    public void SaveManualOAuthCredentials(string clientId, string clientSecret)
    {
        _authService.SaveOAuthCredentials(clientId, clientSecret);
        SyncAccountState();
        Dispatch(() => AuthStatusText = "Google OAuth Desktop credentials saved.");
    }

    public void RefreshQuotaTelemetry()
    {
        YouTubeQuotaSnapshot q = _youtubeService.QuotaTracker.GetSnapshot();
        Dispatch(() =>
        {
            QuotaSummaryText = q.SummaryText;
            DefaultQuotaRatio = q.DefaultUsageRatio;
            SearchQuotaRatio = q.SearchUsageRatio;
            DataTierBadgeText = _youtubeService.CurrentDataTier switch
            {
                YouTubeDataTier.OAuthWriteEnabled => "Signed in via Google OAuth · Full",
                YouTubeDataTier.OAuthReadOnly => "Signed in via Google OAuth · Read-only",
                YouTubeDataTier.UserApiKey => "API Key",
                _ => "Proxy (Limited)"
            };
        });
    }

    public void SyncAccountState()
    {
        YouTubeUserProfile? user = _authService.CurrentUser;
        Dispatch(() =>
        {
            IsSignedIn = _authService.IsSignedIn;
            HasWriteScope = _authService.HasWriteScope;
            HasUserApiKey = _authService.HasUserApiKey;
            HasOAuthClient = _authService.HasOAuthClientConfigured;
            AccountDisplayName = _authService.IsSignedIn && !string.IsNullOrWhiteSpace(user?.DisplayName) ? user.DisplayName : "Sign in";
            AccountAvatarUrl = _authService.IsSignedIn ? (user?.AvatarUrl ?? string.Empty) : string.Empty;
            if (!string.IsNullOrWhiteSpace(_authService.LastError)) AuthStatusText = _authService.LastError;
            OnPropertyChanged(nameof(CanUseFullApi));
        });
        RefreshQuotaTelemetry();
    }

    public void RefreshLocalCollections()
    {
        Dispatch(() =>
        {
            ReplaceCollection(LocalHistory, _localStore.GetHistory());
            ReplaceCollection(LocalWatchLater, _localStore.GetLocalWatchLater());
            RefreshHomeShelves();
        });
    }

    private void RefreshHomeShelves()
    {
        var continueItems = LocalHistory
            .Where(h => !h.IsShort && h.ResumeProgress >= 0.03 && h.ResumeProgress < 0.94 && !string.IsNullOrWhiteSpace(h.VideoId))
            .OrderByDescending(h => h.WatchedAtUtc)
            .Take(10)
            .ToList();
        ReplaceCollection(ContinueWatching, continueItems);

        var subItems = FilterHidden(SubscriptionVideos)
            .Where(v => !v.IsShort)
            .Take(12)
            .ToList();
        ReplaceCollection(HomeSubscriptionShelf, subItems);
    }

    private void UpdateHomeFeedLabels(string categoryId, bool personalized)
    {
        if (categoryId == "0")
        {
            HomeGridHeading = personalized ? "Recommended for you" : "Trending now";
            HomeFeedSubtitle = personalized
                ? "Ranked on-device from your history, Watch Later & subscriptions"
                : string.Empty;
        }
        else
        {
            string catName = Categories.FirstOrDefault(c => string.Equals(c.Id, categoryId, StringComparison.Ordinal))?.Title ?? "Category";
            HomeGridHeading = catName;
            HomeFeedSubtitle = personalized ? "Boosted from your history & subscriptions" : string.Empty;
        }
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "this", "that", "with", "from", "your", "have", "what", "when", "where", "which", "about",
        "into", "just", "like", "more", "some", "than", "them", "then", "they", "will", "would",
        "official", "video", "full", "live", "part", "episode", "best", "new"
    };

    private List<YouTubeVideoItem> RankHomeVideos(IReadOnlyList<YouTubeVideoItem> items, string categoryId, out bool personalized)
    {
        var history = LocalHistory.ToList();
        var watchLater = LocalWatchLater.ToList();
        var subChannelIds = SubscriptionChannels
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .Select(c => c.Id)
            .ToHashSet(StringComparer.Ordinal);

        personalized = history.Count > 0 || watchLater.Count > 0 || subChannelIds.Count > 0;
        if (!personalized || items.Count <= 1)
        {
            return items.ToList();
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var channelAffinity = new Dictionary<string, double>(StringComparer.Ordinal);
        var keywordAffinity = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var completedIds = new HashSet<string>(StringComparer.Ordinal);
        var inProgressIds = new HashSet<string>(StringComparer.Ordinal);
        var watchLaterIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (YouTubeWatchHistoryEntry h in history.Take(40))
        {
            if (h.ResumeProgress >= 0.90) completedIds.Add(h.VideoId);
            else if (h.ResumeProgress >= 0.03) inProgressIds.Add(h.VideoId);

            if (!string.IsNullOrWhiteSpace(h.ChannelId))
            {
                double add = (now - h.WatchedAtUtc).TotalHours <= 48 ? 18 : 10;
                channelAffinity[h.ChannelId] = Math.Min(45, channelAffinity.GetValueOrDefault(h.ChannelId) + add);
            }
            AccumulateTitleKeywords(h.Title, keywordAffinity);
        }

        foreach (YouTubeVideoItem w in watchLater.Take(30))
        {
            watchLaterIds.Add(w.Id);
            if (!string.IsNullOrWhiteSpace(w.ChannelId))
            {
                channelAffinity[w.ChannelId] = Math.Min(45, channelAffinity.GetValueOrDefault(w.ChannelId) + 16);
            }
            AccumulateTitleKeywords(w.Title, keywordAffinity);
        }

        double count = items.Count;
        double categoryScale = categoryId == "0" ? 1.0 : 0.65;

        return items
            .Select((item, idx) =>
            {
                double score = 0.5 * (count - idx) / count;
                if (!string.IsNullOrWhiteSpace(item.ChannelId))
                {
                    if (subChannelIds.Contains(item.ChannelId)) score += 32 * categoryScale;
                    if (channelAffinity.TryGetValue(item.ChannelId, out double chScore)) score += chScore * categoryScale;
                }
                if (watchLaterIds.Contains(item.Id)) score += 12;
                if (inProgressIds.Contains(item.Id)) score += 15;
                if (completedIds.Contains(item.Id)) score -= 35;

                double kwBoost = 0;
                if (keywordAffinity.Count > 0 && !string.IsNullOrWhiteSpace(item.Title))
                {
                    foreach (string word in ExtractTitleKeywords(item.Title))
                    {
                        if (keywordAffinity.ContainsKey(word))
                        {
                            kwBoost += 4;
                            if (kwBoost >= 16) break;
                        }
                    }
                }
                score += kwBoost * categoryScale;
                return (Item: item, Score: score, Index: idx);
            })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Index)
            .Select(x => x.Item)
            .ToList();
    }

    private static void AccumulateTitleKeywords(string? title, Dictionary<string, int> counts)
    {
        foreach (string word in ExtractTitleKeywords(title))
        {
            counts[word] = counts.GetValueOrDefault(word) + 1;
        }
    }

    private static IEnumerable<string> ExtractTitleKeywords(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = -1;
        for (int i = 0; i <= title.Length; i++)
        {
            bool isWord = i < title.Length && char.IsLetterOrDigit(title[i]);
            if (isWord && start < 0) start = i;
            else if (!isWord && start >= 0)
            {
                int len = i - start;
                if (len >= 4)
                {
                    string token = title.Substring(start, len);
                    if (!StopWords.Contains(token) && seen.Add(token))
                    {
                        yield return token;
                    }
                }
                start = -1;
            }
        }
    }

    private void OnAuthStateChanged(object? sender, YouTubeAuthState state)
    {
        SyncAccountState();
        if (state == YouTubeAuthState.SignedIn)
        {
            _ = LoadSubscriptionsInBackgroundAsync();
        }
        else if (state == YouTubeAuthState.SignedOut)
        {
            _shortRatings.Clear();
            _youtubeService.ClearMemoryCache();
            Dispatch(() =>
            {
                SubscriptionChannels.Clear();
                SubscriptionVideos.Clear();
                HomeSubscriptionShelf.Clear();
                MyPlaylists.Clear();
                CurrentWatchSubscriptionId = string.Empty;
                IsCurrentWatchSubscribed = false;
                CurrentWatchRating = "none";
                CurrentShortRating = "none";
                IsHomePersonalized = false;
                UpdateHomeFeedLabels(SelectedCategoryId, personalized: false);
            });
        }
    }

    private void OnLiveChatMessagesReceived(object? sender, IReadOnlyList<YouTubeLiveChatMessage> messages)
    {
        Dispatch(() =>
        {
            foreach (YouTubeLiveChatMessage m in messages)
            {
                LiveChatMessages.Add(m);
            }
            while (LiveChatMessages.Count > 250)
            {
                LiveChatMessages.RemoveAt(0);
            }
        });
    }

    private void OnLiveChatStatusChanged(object? sender, string status) =>
        Dispatch(() => LiveChatStatus = status);

    private List<YouTubeVideoItem> FilterHidden(IReadOnlyList<YouTubeVideoItem> items)
    {
        var hidden = new HashSet<string>(_localStore.GetHiddenVideoIds(), StringComparer.Ordinal);
        return hidden.Count == 0 ? items.ToList() : items.Where(v => !hidden.Contains(v.Id)).ToList();
    }

    private void HydrateVideosWithLocalState(IEnumerable<YouTubeVideoItem> items)
    {
        foreach (YouTubeVideoItem v in items)
        {
            int resume = _localStore.GetResumeSeconds(v.Id);
            v.ResumeSeconds = resume;
            v.ResumeProgress = (v.DurationSeconds > 0 && resume > 0) ? Math.Clamp((double)resume / v.DurationSeconds, 0.0, 1.0) : 0.0;
        }
    }

    private string BuildCurrentWebUrl() => ActiveView switch
    {
        YouTubeNativeViewKind.Watch when CurrentWatchVideo != null => YouTubeUrlHelper.BuildWatchWebUrl(CurrentWatchVideo.Id, CurrentWatchStartSeconds, CurrentWatchVideo.PlaylistId),
        YouTubeNativeViewKind.Shorts when CurrentShortVideo != null => $"https://www.youtube.com/shorts/{CurrentShortVideo.Id}",
        YouTubeNativeViewKind.Search when !string.IsNullOrWhiteSpace(SearchQuery) => $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(SearchQuery)}",
        YouTubeNativeViewKind.Channel when CurrentChannel != null => CurrentChannel.ChannelUrl,
        YouTubeNativeViewKind.Playlist when CurrentPlaylist != null => CurrentPlaylist.PlaylistUrl,
        YouTubeNativeViewKind.Subscriptions => "https://www.youtube.com/feed/subscriptions",
        YouTubeNativeViewKind.You => "https://www.youtube.com/feed/you",
        _ => YouTubeUrlHelper.YouTubeHomeUrl
    };

    private YouTubeRoute BuildActiveRoute() => ActiveView switch
    {
        YouTubeNativeViewKind.Watch when CurrentWatchVideo != null => new YouTubeRoute(YouTubeRouteKind.Watch, VideoId: CurrentWatchVideo.Id, PlaylistId: CurrentWatchVideo.PlaylistId, StartSeconds: CurrentWatchStartSeconds),
        YouTubeNativeViewKind.Shorts => new YouTubeRoute(YouTubeRouteKind.Short, VideoId: CurrentShortVideo?.Id),
        YouTubeNativeViewKind.Search => new YouTubeRoute(YouTubeRouteKind.Search, SearchQuery: SearchQuery),
        YouTubeNativeViewKind.Channel => new YouTubeRoute(YouTubeRouteKind.Channel, ChannelId: CurrentChannel?.Id),
        YouTubeNativeViewKind.Playlist => new YouTubeRoute(YouTubeRouteKind.Playlist, PlaylistId: CurrentPlaylist?.Id),
        YouTubeNativeViewKind.Subscriptions => new YouTubeRoute(YouTubeRouteKind.Subscriptions),
        YouTubeNativeViewKind.You => new YouTubeRoute(YouTubeRouteKind.Library),
        _ => new YouTubeRoute(YouTubeRouteKind.Home)
    };

    private void PushHistory(YouTubeNativeViewKind view, YouTubeRoute route)
    {
        _historyStack.Push((view, route));
        if (_historyStack.Count > 30)
        {
            var items = _historyStack.ToArray().Take(30).Reverse().ToList();
            _historyStack.Clear();
            foreach (var it in items) _historyStack.Push(it);
        }
        OnPropertyChanged(nameof(CanGoBackInternal));
    }

    private CancellationToken ResetLoadCts()
    {
        CancellationTokenSource? old = _loadCts;
        var next = new CancellationTokenSource();
        _loadCts = next;
        old?.Cancel();
        old?.Dispose();
        return next.Token;
    }

    private void Dispatch(Action action)
    {
        if (_isDisposed) return;
        if (_dispatcher.HasThreadAccess) action();
        else _dispatcher.TryEnqueue(action);
    }

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IEnumerable<T> source) where T : class =>
        target.UpdateInPlace(source is IReadOnlyList<T> list ? list : source.ToList());

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        _authService.AuthStateChanged -= OnAuthStateChanged;
        _liveChatService.MessagesReceived -= OnLiveChatMessagesReceived;
        _liveChatService.StatusChanged -= OnLiveChatStatusChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
    }
}
