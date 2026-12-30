using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.ViewModels;

public sealed partial class TwitchViewModel : ObservableObject, IDisposable
{
    public const int MaxChatMessages = 300;
    public const int MaxRecentSearches = 10;
    public const int MaxActiveChatters = 150;
    public static readonly TimeSpan HomeSnapshotMaxAge = TimeSpan.FromHours(6);

    public static TwitchLanguageOption[] AvailableLanguages { get; } =
    [
        new("", "All languages"),
        new("en", "English"),
        new("ja", "Japanese"),
        new("ko", "Korean"),
        new("es", "Spanish"),
        new("fr", "French"),
        new("de", "German"),
        new("pt", "Portuguese"),
        new("hi", "Hindi"),
        new("ru", "Russian"),
        new("zh", "Chinese"),
        new("it", "Italian")
    ];

    private sealed class EmptyLocalStore : ITwitchLocalStore
    {
        public IReadOnlyCollection<string> GetPinnedLogins() => [];
        public bool IsPinned(string? channelLogin) => false;
        public bool TogglePin(string channelLogin) => false;
        public IReadOnlyList<TwitchVodBookmark> GetBookmarks() => [];
        public void SaveBookmark(TwitchVodBookmark bookmark) { }
        public void RemoveBookmark(string videoId) { }
        public IReadOnlyList<TwitchRecentWatchEntry> GetRecentWatches() => [];
        public void RecordRecentWatch(TwitchRecentWatchEntry entry) { }
        public void RemoveRecentWatch(string targetId) { }
        public IReadOnlyCollection<string> GetMutedNotificationLogins() => [];
        public bool IsNotificationMuted(string? channelLogin) => false;
        public bool ToggleNotificationMute(string channelLogin) => false;
        public bool TryGetChannelTheaterPreference(string? channelLogin, out bool isTheater) { isTheater = false; return false; }
        public void SetChannelTheaterPreference(string channelLogin, bool isTheater) { }
        public IReadOnlyDictionary<string, int> GetEmoteUsageCounts() => new Dictionary<string, int>();
        public void RecordEmoteUsage(string emoteName) { }
        public TwitchHomeSnapshot? GetHomeSnapshot() => null;
        public void SaveHomeSnapshot(TwitchHomeSnapshot snapshot) { }
        public void ClearHomeSnapshot() { }
    }

    private readonly ITwitchAuthService _authService;
    private readonly ITwitchService _twitchService;
    private readonly ITwitchChatService _chatService;
    private readonly ISettingsService _settingsService;
    private readonly ITwitchLocalStore _localStore;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly Stack<TwitchRoute> _nativeBackStack = new();
    private readonly DebounceScheduler _searchDebounce;
    private readonly EventHandler<TwitchAuthState> _authStateChangedHandler;
    private readonly EventHandler<TwitchChatMessage> _chatMessageReceivedHandler;
    private readonly EventHandler<TwitchChatModerationEvent> _chatModerationHandler;
    private readonly EventHandler<TwitchChatConnectionState> _chatStateChangedHandler;
    private readonly EventHandler<string> _chatNoticeReceivedHandler;
    private readonly EventHandler<string> _rateLimitNoticeHandler;
    private readonly EventHandler _settingsChangedHandler;

    private readonly Lock _accountMetaLock = new();
    private readonly Dictionary<string, DateTimeOffset> _followedAtByBroadcasterId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _moderatedBroadcasterIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _blockedUserIds = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _suggestionCts;
    private CancellationTokenSource? _signInCts;
    private string? _nextLiveCursor;
    private string? _nextCategoryCursor;
    private string _pendingSuggestionQuery = string.Empty;
    private int _vodRequestGen;
    private int _clipRequestGen;
    private int _channelHydrateGen;
    private bool _isDisposed;
    private bool _isDarkTheme = true;

    public event EventHandler<TwitchViewMode>? ModeSwitchRequested;
    public event EventHandler<TwitchRoute>? EmbedRouteRequested;
    public event EventHandler<TwitchChatMessage>? ChatMessageUpdated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNativeMode))]
    [NotifyPropertyChangedFor(nameof(IsWebMode))]
    [NotifyPropertyChangedFor(nameof(CanShowChatDockButton))]
    public partial TwitchViewMode CurrentMode { get; set; }

    public bool IsNativeMode => CurrentMode == TwitchViewMode.Native;
    public bool IsWebMode => CurrentMode == TwitchViewMode.Web;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWatchView))]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    [NotifyPropertyChangedFor(nameof(IsLiveView))]
    [NotifyPropertyChangedFor(nameof(IsFollowingView))]
    [NotifyPropertyChangedFor(nameof(IsBrowseView))]
    [NotifyPropertyChangedFor(nameof(IsSearchView))]
    [NotifyPropertyChangedFor(nameof(IsCategoryView))]
    [NotifyPropertyChangedFor(nameof(IsWatchChannelView))]
    [NotifyPropertyChangedFor(nameof(IsWatchVideoView))]
    [NotifyPropertyChangedFor(nameof(IsWatchClipView))]
    [NotifyPropertyChangedFor(nameof(CanShowChatDockButton))]
    [NotifyPropertyChangedFor(nameof(ShowNativeChatComposer))]
    public partial TwitchNativeViewKind ActiveNativeView { get; set; } = TwitchNativeViewKind.Live;

    public bool IsWatchView => ActiveNativeView is TwitchNativeViewKind.WatchChannel or TwitchNativeViewKind.WatchVideo or TwitchNativeViewKind.WatchClip;
    public bool IsGridView => !IsWatchView;
    public bool IsLiveView => ActiveNativeView == TwitchNativeViewKind.Live;
    public bool IsFollowingView => ActiveNativeView == TwitchNativeViewKind.Following;
    public bool IsBrowseView => ActiveNativeView == TwitchNativeViewKind.Browse;
    public bool IsSearchView => ActiveNativeView == TwitchNativeViewKind.Search;
    public bool IsCategoryView => ActiveNativeView == TwitchNativeViewKind.Category;
    public bool IsWatchChannelView => ActiveNativeView == TwitchNativeViewKind.WatchChannel;
    public bool IsWatchVideoView => ActiveNativeView == TwitchNativeViewKind.WatchVideo;
    public bool IsWatchClipView => ActiveNativeView == TwitchNativeViewKind.WatchClip;
    public bool CanShowChatDockButton => (IsWebMode && CurrentRoute?.Kind == TwitchRouteKind.Channel) || IsWatchChannelView;
    public bool ShowNativeChatComposer => IsSignedIn && (IsWatchChannelView || (IsWebMode && CurrentRoute?.Kind == TwitchRouteKind.Channel));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowChatDockButton))]
    [NotifyPropertyChangedFor(nameof(ShowNativeChatComposer))]
    public partial TwitchRoute? CurrentRoute { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignInPrompt))]
    [NotifyPropertyChangedFor(nameof(ShowNativeContent))]
    [NotifyPropertyChangedFor(nameof(ShowNativeChatComposer))]
    [NotifyPropertyChangedFor(nameof(HeaderStatusSummary))]
    public partial bool IsSignedIn { get; set; }

    [ObservableProperty] public partial bool HasClientId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAwaitingActivation))]
    public partial TwitchAuthState AuthState { get; set; } = TwitchAuthState.SignedOut;

    public bool IsAwaitingActivation => AuthState == TwitchAuthState.AwaitingActivation;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignInPrompt))]
    public partial bool IsInitializingAuth { get; set; }

    public bool ShowSignInPrompt => !IsSignedIn && !IsWatchView && !IsInitializingAuth;
    public bool ShowNativeContent => IsSignedIn || IsWatchView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountDisplayName))]
    [NotifyPropertyChangedFor(nameof(AccountAvatarUrl))]
    public partial TwitchUserProfile? CurrentUser { get; set; }

    public string AccountDisplayName => CurrentUser?.DisplayName ?? (IsSignedIn ? "Twitch" : "Sign in");
    public string AccountAvatarUrl => CurrentUser?.ProfileImageUrl ?? string.Empty;

    [ObservableProperty] public partial string DeviceUserCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string DeviceVerificationUri { get; set; } = "https://www.twitch.tv/activate";
    [ObservableProperty] public partial string AuthStatusText { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool HasError { get; set; }
    [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasHandoffNotice { get; set; }
    [ObservableProperty] public partial string HandoffNotice { get; set; } = string.Empty;

    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActiveCategoryName { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActiveCategoryId { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchBroadcasterName { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchBroadcasterLogin { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchBroadcasterId { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchBroadcasterAvatarUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchCategoryName { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchViewerCountText { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchUptimeText { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial bool WatchIsLive { get; set; }
    [ObservableProperty] public partial bool IsTheaterMode { get; set; }
    [ObservableProperty] public partial bool IsDockChatOpenInWebMode { get; set; }
    [ObservableProperty] public partial bool CanLoadMore { get; set; }

    // ── Filters & Preferences ──────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial string SelectedLanguageCode { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool SearchLiveOnly { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    public partial bool CompactCards { get; set; }

    [ObservableProperty] public partial bool ShowOfflineFollowed { get; set; }
    [ObservableProperty] public partial bool IsFollowedRailExpanded { get; set; }
    [ObservableProperty] public partial TwitchMultiStreamMode MultiStreamMode { get; set; } = TwitchMultiStreamMode.Single;
    [ObservableProperty] public partial string SelectedVodType { get; set; } = "archive";
    [ObservableProperty] public partial string SelectedVodSort { get; set; } = "time";
    [ObservableProperty] public partial string SelectedVodPeriod { get; set; } = "all";
    [ObservableProperty] public partial bool HasMoreVods { get; set; }
    [ObservableProperty] public partial string WatchBroadcasterType { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchOfflineImageUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial TwitchClipTimeRange SelectedClipRange { get; set; } = TwitchClipTimeRange.Last7Days;
    [ObservableProperty] public partial int AutoRefreshSeconds { get; set; } = 60;
    [ObservableProperty] public partial string EmbedSourceSummary { get; set; } = "Hosted (github.io)";
    [ObservableProperty] public partial bool AccountFirstHome { get; set; } = true;
    [ObservableProperty] public partial bool NotifyPinnedOnly { get; set; }
    [ObservableProperty] public partial bool HideBlockedUsersInChat { get; set; } = true;
    [ObservableProperty] public partial string AccountHomeSummaryText { get; set; } = string.Empty;
    [ObservableProperty] public partial string FavoriteCategoriesHeaderText { get; set; } = "Live in Your Categories";
    [ObservableProperty] public partial string SuggestedLanguageHint { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchFollowRelationshipText { get; set; } = string.Empty;
    [ObservableProperty] public partial string WatchSubscriptionBadgeText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool WatchIsModerator { get; set; }
    [ObservableProperty] public partial bool WatchIsPinned { get; set; }
    [ObservableProperty] public partial bool WatchIsNotificationMuted { get; set; }
    [ObservableProperty] public partial bool AccountScopesRequireReauth { get; set; }

    public int ActiveFilterCount =>
        (!string.IsNullOrWhiteSpace(SelectedLanguageCode) ? 1 : 0) +
        (SearchLiveOnly ? 1 : 0) +
        (CompactCards ? 1 : 0);

    public bool HasActiveFilters => ActiveFilterCount > 0;

    // ── Chat State ─────────────────────────────────────────────────────────────
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChatStatusText))]
    [NotifyPropertyChangedFor(nameof(HeaderStatusSummary))]
    public partial TwitchChatConnectionState ChatConnectionState { get; set; } = TwitchChatConnectionState.Disconnected;

    [ObservableProperty] public partial string ChatNoticeText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ChatShowTimestamps { get; set; } = true;
    [ObservableProperty] public partial bool ChatShowBadges { get; set; } = true;
    [ObservableProperty] public partial bool ChatPauseOnHover { get; set; }
    [ObservableProperty] public partial bool ChatShowDeletedMessages { get; set; } = true;
    [ObservableProperty] public partial double ChatFontSize { get; set; } = 13.0;
    [ObservableProperty] public partial TwitchChatMessage? ReplyTargetMessage { get; set; }
    [ObservableProperty] public partial bool EmotePickerRequiresReauth { get; set; }
    [ObservableProperty] public partial bool IsEmotePickerLoading { get; set; }

    public string ChatStatusText => ChatConnectionState switch
    {
        TwitchChatConnectionState.Connected => "Live chat connected",
        TwitchChatConnectionState.Connecting => "Connecting to chat...",
        TwitchChatConnectionState.Reconnecting => "Reconnecting to chat...",
        TwitchChatConnectionState.Error => "Chat disconnected",
        _ => IsSignedIn ? "Chat idle" : "Sign in to chat"
    };

    public string HeaderStatusSummary
    {
        get
        {
            if (ChatConnectionState == TwitchChatConnectionState.Connected) return "EventSub live";
            if (!IsSignedIn) return "Signed out";
            int count = FollowedLiveStreams.Count;
            return count > 0 ? $"{count} followed live" : "Connected";
        }
    }

    public string CacheSummaryText
    {
        get
        {
            TwitchServiceMetrics m = _twitchService.GetMetrics();
            return $"{m.CacheEntryCount} cached · {m.CacheHits} hits";
        }
    }

    public string LastRefreshedText
    {
        get
        {
            TwitchServiceMetrics m = _twitchService.GetMetrics();
            return m.LastRefreshUtc.HasValue
                ? m.LastRefreshUtc.Value.ToLocalTime().ToString("HH:mm:ss")
                : "Not yet";
        }
    }

    public ObservableCollection<TwitchStreamItem> LiveStreams { get; } = [];
    public ObservableCollection<TwitchStreamItem> FollowedLiveStreams { get; } = [];
    public ObservableCollection<TwitchOfflineFollowedItem> OfflineFollowedChannels { get; } = [];
    public ObservableCollection<TwitchCategoryItem> TopCategories { get; } = [];
    public ObservableCollection<TwitchStreamItem> CategoryStreams { get; } = [];
    public ObservableCollection<TwitchChannelItem> SearchChannels { get; } = [];
    public ObservableCollection<TwitchCategoryItem> SearchCategories { get; } = [];
    public ObservableCollection<TwitchSearchSuggestion> SearchSuggestions { get; } = [];
    public ObservableCollection<TwitchVideoItem> ChannelVideos { get; } = [];
    public ObservableCollection<TwitchClipItem> ChannelClips { get; } = [];
    public ObservableCollection<TwitchClipItem> CategoryClips { get; } = [];
    private string? _vodNextCursor;
    public ObservableCollection<string> WatchTags { get; } = [];
    public ObservableCollection<TwitchChatMessage> ChatMessages { get; } = [];
    public ObservableCollection<string> ChatRoomModeBadges { get; } = [];
    public ObservableCollection<string> ActiveChatterLogins { get; } = [];
    public ObservableCollection<TwitchEmotePickerItem> EmotePickerItems { get; } = [];
    public ObservableCollection<TwitchVodBookmark> VodBookmarks { get; } = [];
    public ObservableCollection<TwitchRecentWatchEntry> RecentWatches { get; } = [];
    public ObservableCollection<TwitchStreamItem> HomeFavoriteCategoryStreams { get; } = [];
    public ObservableCollection<TwitchStreamItem> MultiStreamSlots { get; } = [];
    private string _loadedEmoteBroadcasterId = string.Empty;

    public bool CanNativeGoBack => _nativeBackStack.Count > 0;

    public TwitchViewModel(
        ITwitchAuthService authService,
        ITwitchService twitchService,
        ITwitchChatService chatService,
        ISettingsService settingsService,
        IUiDispatcherQueue? dispatcherQueue = null,
        ITwitchLocalStore? localStore = null)
    {
        _authService = authService;
        _twitchService = twitchService;
        _chatService = chatService;
        _settingsService = settingsService;
        _localStore = localStore ?? (App.Services?.GetService(typeof(ITwitchLocalStore)) as ITwitchLocalStore) ?? new EmptyLocalStore();
        _dispatcher = dispatcherQueue ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        CurrentRoute = new TwitchRoute(TwitchRouteKind.Live);

        AppSettings? s = _settingsService.Current;
        CurrentMode = s?.TwitchPreferredMode ?? TwitchViewMode.Native;
        IsDockChatOpenInWebMode = s?.TwitchDockChatInWebMode ?? false;
        ChatShowTimestamps = s?.TwitchChatShowTimestamps ?? true;
        ChatShowBadges = s?.TwitchChatShowBadges ?? true;
        ChatPauseOnHover = s?.TwitchChatPauseOnHover ?? false;
        ChatShowDeletedMessages = s?.TwitchChatShowDeletedMessages ?? true;
        ChatFontSize = Math.Clamp(s?.TwitchChatFontSize ?? 13.0, 11.0, 18.0);
        SelectedLanguageCode = s?.TwitchStreamLanguage ?? string.Empty;
        SearchLiveOnly = s?.TwitchSearchLiveOnly ?? false;
        CompactCards = s?.TwitchCompactCards ?? false;
        IsFollowedRailExpanded = s?.TwitchFollowedRailExpanded ?? false;
        AutoRefreshSeconds = s?.TwitchAutoRefreshSeconds ?? 60;
        AccountFirstHome = s?.TwitchAccountFirstHome ?? true;
        NotifyPinnedOnly = s?.TwitchNotifyPinnedOnly ?? false;
        HideBlockedUsersInChat = s?.TwitchHideBlockedUsersInChat ?? true;
        VodBookmarks.UpdateInPlace(_localStore.GetBookmarks());
        RecentWatches.UpdateInPlace(_localStore.GetRecentWatches());

        HasClientId = _authService.HasClientId;
        AuthState = _authService.AuthState;
        IsSignedIn = _authService.IsSignedIn;
        CurrentUser = _authService.CurrentUser;
        UpdateAccountScopesState();

        _searchDebounce = new DebounceScheduler(
            TimeSpan.FromMilliseconds(250),
            () => _ = FetchSearchSuggestionsAsync(_pendingSuggestionQuery),
            _dispatcher);

        _authStateChangedHandler = (_, state) => Dispatch(() => OnAuthStateUpdated(state));
        _chatMessageReceivedHandler = (_, msg) => Dispatch(() => AppendChatMessage(msg));
        _chatModerationHandler = (_, evt) => Dispatch(() => ApplyModerationEvent(evt));
        _chatStateChangedHandler = (_, state) => Dispatch(() => ChatConnectionState = state);
        _chatNoticeReceivedHandler = (_, notice) => Dispatch(() =>
        {
            ChatNoticeText = notice;
            AppendSystemNotice(notice);
        });
        _rateLimitNoticeHandler = (_, notice) => Dispatch(() => SetHandoffNotice(notice));
        _settingsChangedHandler = (_, _) => Dispatch(SyncFromSettings);

        _authService.AuthStateChanged += _authStateChangedHandler;
        _chatService.MessageReceived += _chatMessageReceivedHandler;
        _chatService.ModerationReceived += _chatModerationHandler;
        _chatService.ConnectionStateChanged += _chatStateChangedHandler;
        _chatService.NoticeReceived += _chatNoticeReceivedHandler;
        _twitchService.RateLimitNotice += _rateLimitNoticeHandler;
        _settingsService.SettingsChanged += _settingsChangedHandler;

        PopulateRecentSearchSuggestions();
        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("TwitchViewModel", tier =>
        {
            if (tier >= MemoryTrimTier.Normal)
            {
                Dispatch(() => ReleaseTransientUiState(deep: tier >= MemoryTrimTier.Deep));
            }
        });
    }

    private IDisposable? _memoryTrimToken;

    public void ReleaseTransientUiState(bool deep = false)
    {
        if (!IsWatchView)
        {
            ChatMessages.Clear();
            ActiveChatterLogins.Clear();
            EmotePickerItems.Clear();
            _loadedEmoteBroadcasterId = string.Empty;
        }
        CategoryClips.Clear();
        if (deep || !IsSearchView)
        {
            SearchChannels.Clear();
            SearchCategories.Clear();
        }
        if (deep && !IsWatchView)
        {
            ChannelVideos.Clear();
            ChannelClips.Clear();
            _vodNextCursor = null;
        }
    }

    public void SetThemePolarity(bool isDarkTheme)
    {
        if (_isDarkTheme != isDarkTheme)
        {
            _isDarkTheme = isDarkTheme;
            _loadedEmoteBroadcasterId = string.Empty;
        }
    }

    public void SetEmbedSourceSummary(bool isLocalFallback)
    {
        EmbedSourceSummary = isLocalFallback ? "Local fallback (.local)" : "Hosted (github.io)";
    }

    public void NotifyMetricsChanged()
    {
        OnPropertyChanged(nameof(CacheSummaryText));
        OnPropertyChanged(nameof(LastRefreshedText));
        OnPropertyChanged(nameof(HeaderStatusSummary));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var initSw = Stopwatch.StartNew();
        Dispatch(() => IsInitializingAuth = true);
        long authMs = 0;
        bool loadedHome = false;
        try
        {
            HasClientId = _authService.HasClientId;
            await _authService.InitializeAsync(cancellationToken).ConfigureAwait(false);
            authMs = initSw.ElapsedMilliseconds;
            Dispatch(() => OnAuthStateUpdated(_authService.AuthState));

            if (IsNativeMode && _authService.IsSignedIn && LiveStreams.Count == 0 && ActiveNativeView == TwitchNativeViewKind.Live)
            {
                bool hydrated = TryHydrateHomeSnapshot();
                loadedHome = true;
                if (hydrated)
                {
                    _ = LoadLiveStreamsAsync(reset: true, logLaunchTiming: true);
                }
                else
                {
                    await LoadLiveStreamsAsync(reset: true, logLaunchTiming: true).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Dispatch(() => IsInitializingAuth = false);
        }

        LumiereDiagnosticsLogger.Log(
            $"[TwitchLaunch] VmInit Complete | Total={initSw.ElapsedMilliseconds}ms | AuthInit={authMs}ms | LoadedHome={loadedHome} | SignedIn={_authService.IsSignedIn} | Mode={CurrentMode} | Live={LiveStreams.Count} | FollowedLive={FollowedLiveStreams.Count}");
    }

    public void RequestModeSwitch(TwitchViewMode mode)
    {
        if (CurrentMode == mode) return;
        ModeSwitchRequested?.Invoke(this, mode);
    }

    public void CommitMode(TwitchViewMode mode)
    {
        CurrentMode = mode;
        SaveSetting(s => s.TwitchPreferredMode = mode);
    }

    public void SetHandoffNotice(string? message)
    {
        HandoffNotice = message ?? string.Empty;
        HasHandoffNotice = !string.IsNullOrWhiteSpace(message);
    }

    public void ClearHandoffNotice()
    {
        HandoffNotice = string.Empty;
        HasHandoffNotice = false;
    }

    public void ToggleDockChatInWebMode()
    {
        IsDockChatOpenInWebMode = !IsDockChatOpenInWebMode;
        SaveSetting(s => s.TwitchDockChatInWebMode = IsDockChatOpenInWebMode);
    }

    public void ToggleTheaterMode()
    {
        IsTheaterMode = !IsTheaterMode;
        if (IsWatchChannelView && !string.IsNullOrWhiteSpace(WatchBroadcasterLogin))
        {
            _localStore.SetChannelTheaterPreference(WatchBroadcasterLogin, IsTheaterMode);
        }
    }

    public void SetAccountFirstHome(bool enabled)
    {
        if (AccountFirstHome == enabled) return;
        AccountFirstHome = enabled;
        SaveSetting(s => s.TwitchAccountFirstHome = enabled);
    }

    public void SetNotifyPinnedOnly(bool pinnedOnly)
    {
        if (NotifyPinnedOnly == pinnedOnly) return;
        NotifyPinnedOnly = pinnedOnly;
        SaveSetting(s => s.TwitchNotifyPinnedOnly = pinnedOnly);
    }

    public void SetHideBlockedUsersInChat(bool hide)
    {
        if (HideBlockedUsersInChat == hide) return;
        HideBlockedUsersInChat = hide;
        SaveSetting(s => s.TwitchHideBlockedUsersInChat = hide);
    }

    public bool IsNotificationMuted(string? channelLogin) => _localStore.IsNotificationMuted(channelLogin);

    public bool ToggleMuteNotificationsForChannel(string channelLogin)
    {
        bool muted = _localStore.ToggleNotificationMute(channelLogin);
        if (string.Equals(WatchBroadcasterLogin, channelLogin, StringComparison.OrdinalIgnoreCase))
        {
            Dispatch(() => WatchIsNotificationMuted = muted);
        }
        return muted;
    }

    public void RecordEmoteUsage(string emoteName)
    {
        _localStore.RecordEmoteUsage(emoteName);
    }

    public void RemoveRecentWatch(string targetId)
    {
        _localStore.RemoveRecentWatch(targetId);
        Dispatch(() => RecentWatches.UpdateInPlace(_localStore.GetRecentWatches()));
    }

    public void SetLanguageFilter(string languageCode)
    {
        string normalized = languageCode?.Trim() ?? string.Empty;
        if (string.Equals(SelectedLanguageCode, normalized, StringComparison.OrdinalIgnoreCase)) return;
        SelectedLanguageCode = normalized;
        SaveSetting(s => s.TwitchStreamLanguage = normalized);
    }

    public void SetSearchLiveOnly(bool liveOnly)
    {
        if (SearchLiveOnly == liveOnly) return;
        SearchLiveOnly = liveOnly;
        SaveSetting(s => s.TwitchSearchLiveOnly = liveOnly);
    }

    public void SetCompactCards(bool compact)
    {
        if (CompactCards == compact) return;
        CompactCards = compact;
        SaveSetting(s => s.TwitchCompactCards = compact);
    }

    public void SetShowOfflineFollowed(bool showOffline)
    {
        ShowOfflineFollowed = showOffline;
    }

    public void ToggleFollowedRailExpanded()
    {
        IsFollowedRailExpanded = !IsFollowedRailExpanded;
        SaveSetting(s => s.TwitchFollowedRailExpanded = IsFollowedRailExpanded);
    }

    public bool IsPinned(string? channelLogin) => _localStore.IsPinned(channelLogin);

    public bool TogglePinStreamer(string channelLogin)
    {
        bool pinned = _localStore.TogglePin(channelLogin);
        Dispatch(() =>
        {
            if (string.Equals(WatchBroadcasterLogin, channelLogin, StringComparison.OrdinalIgnoreCase))
            {
                WatchIsPinned = pinned;
            }
            ResortFollowedCollections();
            UpdateAccountHomeSummary();
        });
        return pinned;
    }

    public void SaveVodBookmark(string videoId, string channelLogin, string title, string thumbnailUrl, int timestampSeconds)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return;
        _localStore.SaveBookmark(new TwitchVodBookmark(
            videoId,
            channelLogin ?? string.Empty,
            string.IsNullOrWhiteSpace(title) ? $"VOD #{videoId}" : title,
            thumbnailUrl ?? string.Empty,
            Math.Max(0, timestampSeconds),
            DateTimeOffset.UtcNow));
        Dispatch(() => VodBookmarks.UpdateInPlace(_localStore.GetBookmarks()));
    }

    public void RemoveVodBookmark(string videoId)
    {
        _localStore.RemoveBookmark(videoId);
        Dispatch(() => VodBookmarks.UpdateInPlace(_localStore.GetBookmarks()));
    }

    public async Task OpenBookmarkAsync(TwitchVodBookmark bookmark)
    {
        if (bookmark == null || string.IsNullOrWhiteSpace(bookmark.VideoId)) return;
        var route = new TwitchRoute(
            TwitchRouteKind.Video,
            ChannelLogin: bookmark.ChannelLogin,
            VideoId: bookmark.VideoId,
            TimestampSeconds: bookmark.TimestampSeconds > 0 ? bookmark.TimestampSeconds : null);
        await NavigateToRouteAsync(route).ConfigureAwait(false);
    }

    public void AddToMultiStream(TwitchStreamItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.UserLogin)) return;
        Dispatch(() =>
        {
            if (MultiStreamSlots.Any(s => string.Equals(s.UserLogin, item.UserLogin, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            if (MultiStreamSlots.Count >= 4)
            {
                MultiStreamSlots.RemoveAt(0);
            }
            MultiStreamSlots.Add(item);
            if (MultiStreamMode == TwitchMultiStreamMode.Single && MultiStreamSlots.Count >= 2)
            {
                MultiStreamMode = TwitchMultiStreamMode.TwoUp;
            }
            else if (MultiStreamSlots.Count > 2)
            {
                MultiStreamMode = TwitchMultiStreamMode.FourUp;
            }
        });
    }

    public void RemoveFromMultiStream(string channelLogin)
    {
        Dispatch(() =>
        {
            for (int i = MultiStreamSlots.Count - 1; i >= 0; i--)
            {
                if (string.Equals(MultiStreamSlots[i].UserLogin, channelLogin, StringComparison.OrdinalIgnoreCase))
                {
                    MultiStreamSlots.RemoveAt(i);
                }
            }
            if (MultiStreamSlots.Count <= 1)
            {
                MultiStreamMode = TwitchMultiStreamMode.Single;
            }
            else if (MultiStreamSlots.Count == 2 && MultiStreamMode == TwitchMultiStreamMode.FourUp)
            {
                MultiStreamMode = TwitchMultiStreamMode.TwoUp;
            }
        });
    }

    public void SetMultiStreamMode(TwitchMultiStreamMode mode)
    {
        MultiStreamMode = mode;
        if (mode == TwitchMultiStreamMode.Single)
        {
            MultiStreamSlots.Clear();
        }
    }

    private void ResortFollowedCollections()
    {
        foreach (TwitchStreamItem s in FollowedLiveStreams)
        {
            s.IsPinned = _localStore.IsPinned(s.UserLogin);
        }
        foreach (TwitchOfflineFollowedItem o in OfflineFollowedChannels)
        {
            o.IsPinned = _localStore.IsPinned(o.BroadcasterLogin);
        }

        List<TwitchStreamItem> sortedLive = FollowedLiveStreams
            .OrderByDescending(s => s.IsPinned)
            .ThenByDescending(s => s.ViewerCount)
            .ToList();
        List<TwitchOfflineFollowedItem> sortedOffline = OfflineFollowedChannels
            .OrderByDescending(o => o.IsPinned)
            .ThenBy(o => o.BroadcasterName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        FollowedLiveStreams.UpdateInPlace(sortedLive);
        OfflineFollowedChannels.UpdateInPlace(sortedOffline);
    }

    public void SetAutoRefreshSeconds(int seconds)
    {
        int clamped = seconds is 60 or 120 ? seconds : 0;
        if (AutoRefreshSeconds == clamped) return;
        AutoRefreshSeconds = clamped;
        SaveSetting(s => s.TwitchAutoRefreshSeconds = clamped);
    }

    public void SetChatShowTimestamps(bool show)
    {
        ChatShowTimestamps = show;
        SaveSetting(s => s.TwitchChatShowTimestamps = show);
    }

    public void SetChatShowBadges(bool show)
    {
        ChatShowBadges = show;
        SaveSetting(s => s.TwitchChatShowBadges = show);
    }

    public void SetChatPauseOnHover(bool pause)
    {
        ChatPauseOnHover = pause;
        SaveSetting(s => s.TwitchChatPauseOnHover = pause);
    }

    public void SetChatShowDeletedMessages(bool show)
    {
        ChatShowDeletedMessages = show;
        SaveSetting(s => s.TwitchChatShowDeletedMessages = show);
    }

    public void SetReplyTarget(TwitchChatMessage? message)
    {
        ReplyTargetMessage = message != null && !message.IsSystemNotice && !string.IsNullOrWhiteSpace(message.MessageId)
            ? message
            : null;
    }

    public void ClearReplyTarget() => ReplyTargetMessage = null;

    public async Task LoadEmotePickerAsync(bool forceRefresh = false)
    {
        if (!IsSignedIn)
        {
            Dispatch(() =>
            {
                EmotePickerItems.Clear();
                EmotePickerRequiresReauth = false;
            });
            return;
        }

        if (!forceRefresh &&
            EmotePickerItems.Count > 0 &&
            string.Equals(_loadedEmoteBroadcasterId, WatchBroadcasterId, StringComparison.Ordinal))
        {
            return;
        }

        Dispatch(() => IsEmotePickerLoading = true);
        string requestedBroadcasterId = WatchBroadcasterId;
        bool requestedTheme = _isDarkTheme;
        try
        {
            string userId = _authService.CurrentUser?.Id ?? string.Empty;
            Task<TwitchEmoteListResult> officialTask = _twitchService.GetUserEmotesAsync(userId, requestedBroadcasterId, requestedTheme);
            TwitchThirdPartyEmoteService? thirdPartySvc = App.Services?.GetService(typeof(TwitchThirdPartyEmoteService)) as TwitchThirdPartyEmoteService;
            Task<TwitchThirdPartyEmotePack>? tpTask = thirdPartySvc?.GetEmotesForChannelAsync(requestedBroadcasterId);
            await Task.WhenAll(
                officialTask,
                tpTask ?? Task.FromResult(new TwitchThirdPartyEmotePack(new Dictionary<string, TwitchThirdPartyEmote>(), []))).ConfigureAwait(false);

            TwitchEmoteListResult result = await officialTask.ConfigureAwait(false);
            if (!string.Equals(WatchBroadcasterId, requestedBroadcasterId, StringComparison.Ordinal) ||
                _isDarkTheme != requestedTheme)
            {
                return;
            }
            _loadedEmoteBroadcasterId = requestedBroadcasterId;
            var merged = new List<TwitchEmotePickerItem>(result.Items);
            if (tpTask != null)
            {
                TwitchThirdPartyEmotePack tpPack = await tpTask.ConfigureAwait(false);
                var seenNames = new HashSet<string>(merged.Select(m => m.Name), StringComparer.Ordinal);
                foreach (TwitchEmotePickerItem item in tpPack.PickerItems)
                {
                    if (seenNames.Add(item.Name)) merged.Add(item);
                }
            }
            IReadOnlyDictionary<string, int> usage = _localStore.GetEmoteUsageCounts();
            List<TwitchEmotePickerItem> sorted = SortEmotesForUser(merged, usage);
            Dispatch(() =>
            {
                if (!string.Equals(WatchBroadcasterId, requestedBroadcasterId, StringComparison.Ordinal)) return;
                EmotePickerRequiresReauth = result.RequiresReauth;
                EmotePickerItems.UpdateInPlace(sorted);
            });
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        finally
        {
            Dispatch(() => IsEmotePickerLoading = false);
        }
    }

    public void SetChatFontSize(double fontSize)
    {
        double clamped = Math.Clamp(fontSize, 11.0, 18.0);
        ChatFontSize = clamped;
        SaveSetting(s => s.TwitchChatFontSize = clamped);
    }

    [RelayCommand]
    public async Task ResetFiltersAsync()
    {
        SelectedLanguageCode = string.Empty;
        SearchLiveOnly = false;
        CompactCards = false;
        SaveSetting(s =>
        {
            s.TwitchStreamLanguage = string.Empty;
            s.TwitchSearchLiveOnly = false;
            s.TwitchCompactCards = false;
        });
        await RefreshAsync().ConfigureAwait(false);
    }

    public void ClearApiCache()
    {
        _twitchService.ClearCaches();
        NotifyMetricsChanged();
    }

    public void UpdateSearchInput(string text)
    {
        _pendingSuggestionQuery = text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_pendingSuggestionQuery))
        {
            _searchDebounce.Cancel();
            CancelSuggestionCts();
            PopulateRecentSearchSuggestions();
            return;
        }

        if (!IsSignedIn)
        {
            return;
        }

        _searchDebounce.Schedule();
    }

    public void RecordRecentSearch(string query)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        AppSettings? s = _settingsService.Current;
        if (s == null) return;
        s.TwitchRecentSearches ??= [];
        s.TwitchRecentSearches.RemoveAll(q => string.Equals(q, trimmed, StringComparison.OrdinalIgnoreCase));
        s.TwitchRecentSearches.Insert(0, trimmed);
        if (s.TwitchRecentSearches.Count > MaxRecentSearches)
        {
            s.TwitchRecentSearches.RemoveRange(MaxRecentSearches, s.TwitchRecentSearches.Count - MaxRecentSearches);
        }
        _settingsService.Save();
    }

    public void ClearRecentSearches()
    {
        SaveSetting(s => s.TwitchRecentSearches = []);
        PopulateRecentSearchSuggestions();
    }

    public void RemoveRecentSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        AppSettings? s = _settingsService.Current;
        if (s?.TwitchRecentSearches == null) return;
        int removed = s.TwitchRecentSearches.RemoveAll(q => string.Equals(q, query.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            _settingsService.Save();
            PopulateRecentSearchSuggestions();
        }
    }

    public void RefreshVisibleUptimes()
    {
        foreach (TwitchStreamItem item in LiveStreams) item.NotifyUptimeChanged();
        foreach (TwitchStreamItem item in FollowedLiveStreams) item.NotifyUptimeChanged();
        foreach (TwitchStreamItem item in CategoryStreams) item.NotifyUptimeChanged();
        if (IsWatchChannelView && WatchIsLive && _currentWatchStartedAt.HasValue)
        {
            WatchUptimeText = TwitchUrlHelper.FormatUptime(_currentWatchStartedAt);
        }
    }

    private DateTimeOffset? _currentWatchStartedAt;

    public void ClearNativeBackStack()
    {
        _nativeBackStack.Clear();
        OnPropertyChanged(nameof(CanNativeGoBack));
    }

    public async Task<bool> PopNativeBackStackAsync()
    {
        if (_nativeBackStack.Count == 0) return false;

        TwitchRoute previous = _nativeBackStack.Pop();
        OnPropertyChanged(nameof(CanNativeGoBack));
        await _chatService.DisconnectAsync().ConfigureAwait(false);
        await ApplyNativeRouteCoreAsync(previous, pushCurrentToStack: false).ConfigureAwait(false);
        return true;
    }

    public async Task NavigateToRouteAsync(TwitchRoute route, bool pushToStack = true)
    {
        if (route.Kind == TwitchRouteKind.UnsupportedWebOnly)
        {
            SetHandoffNotice(route.UnsupportedReason ?? "That Twitch feature is available in Web mode only.");
            await SelectNavSectionAsync(TwitchNativeViewKind.Live).ConfigureAwait(false);
            return;
        }

        ClearHandoffNotice();
        await ApplyNativeRouteCoreAsync(route, pushToStack).ConfigureAwait(false);
    }

    public async Task SelectNavSectionAsync(TwitchNativeViewKind section)
    {
        if (ActiveNativeView == section && !IsWatchView && section != TwitchNativeViewKind.Search)
        {
            return;
        }

        await _chatService.DisconnectAsync().ConfigureAwait(false);
        ClearNativeBackStack();
        CurrentRoute = section switch
        {
            TwitchNativeViewKind.Following => new TwitchRoute(TwitchRouteKind.Following),
            TwitchNativeViewKind.Browse => new TwitchRoute(TwitchRouteKind.Browse),
            TwitchNativeViewKind.Search => new TwitchRoute(TwitchRouteKind.Search, SearchQuery: SearchQuery),
            _ => new TwitchRoute(TwitchRouteKind.Live)
        };
        ActiveNativeView = section;
        IsTheaterMode = false;

        if (!IsSignedIn) return;

        switch (section)
        {
            case TwitchNativeViewKind.Live:
                await LoadLiveStreamsAsync(reset: true).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Following:
                await LoadFollowedStreamsAsync().ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Browse:
                await LoadTopCategoriesAsync(reset: true).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Search when !string.IsNullOrWhiteSpace(SearchQuery):
                await SearchAsync(SearchQuery).ConfigureAwait(false);
                break;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!IsSignedIn && !IsWatchView) return;

        HasError = false;
        ErrorMessage = string.Empty;

        switch (ActiveNativeView)
        {
            case TwitchNativeViewKind.Live:
                _twitchService.ClearCaches();
                await LoadLiveStreamsAsync(reset: true).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Following:
                _twitchService.ClearCaches();
                await LoadFollowedStreamsAsync().ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Browse:
                _twitchService.ClearCaches();
                await LoadTopCategoriesAsync(reset: true).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Category when !string.IsNullOrWhiteSpace(ActiveCategoryId):
                _twitchService.ClearCaches();
                await LoadCategoryStreamsAsync(ActiveCategoryId, ActiveCategoryName, reset: true).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Search when !string.IsNullOrWhiteSpace(SearchQuery):
                await SearchAsync(SearchQuery).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.WatchChannel when CurrentRoute != null:
                await ApplyNativeRouteCoreAsync(CurrentRoute, pushCurrentToStack: false).ConfigureAwait(false);
                break;
        }

        Dispatch(NotifyMetricsChanged);
    }

    public async Task LoadMoreAsync()
    {
        if (!IsSignedIn || IsLoading || !CanLoadMore) return;

        switch (ActiveNativeView)
        {
            case TwitchNativeViewKind.Live when !string.IsNullOrWhiteSpace(_nextLiveCursor):
                await LoadLiveStreamsAsync(reset: false).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Browse when !string.IsNullOrWhiteSpace(_nextCategoryCursor):
                await LoadTopCategoriesAsync(reset: false).ConfigureAwait(false);
                break;
            case TwitchNativeViewKind.Category when !string.IsNullOrWhiteSpace(_nextLiveCursor) && !string.IsNullOrWhiteSpace(ActiveCategoryId):
                await LoadCategoryStreamsAsync(ActiveCategoryId, ActiveCategoryName, reset: false).ConfigureAwait(false);
                break;
        }
    }

    public async Task OpenChannelAsync(
        string login,
        string? displayName = null,
        string? title = null,
        string? gameName = null,
        int viewerCount = 0,
        string? broadcasterId = null,
        bool isLive = true,
        string? avatarUrl = null,
        DateTimeOffset? startedAt = null,
        IReadOnlyList<string>? tags = null)
    {
        if (string.IsNullOrWhiteSpace(login)) return;

        var route = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: login.Trim().ToLowerInvariant());
        PushCurrentRouteIfApplicable();
        CurrentRoute = route;
        ActiveNativeView = TwitchNativeViewKind.WatchChannel;
        WatchBroadcasterLogin = route.ChannelLogin!;
        WatchBroadcasterName = string.IsNullOrWhiteSpace(displayName) ? route.ChannelLogin! : displayName;
        WatchBroadcasterId = broadcasterId ?? string.Empty;
        WatchTitle = title ?? string.Empty;
        WatchCategoryName = gameName ?? string.Empty;
        WatchViewerCountText = viewerCount > 0 ? TwitchUrlHelper.FormatViewerCount(viewerCount) + " viewers" : string.Empty;
        _currentWatchStartedAt = startedAt;
        WatchUptimeText = TwitchUrlHelper.FormatUptime(startedAt);
        WatchIsLive = isLive;
        WatchBroadcasterAvatarUrl = avatarUrl ?? string.Empty;
        WatchDescription = string.Empty;
        WatchFollowRelationshipText = FormatFollowedRelationship(broadcasterId);
        WatchSubscriptionBadgeText = string.Empty;
        WatchIsModerator = IsBroadcasterModerated(broadcasterId);
        WatchIsPinned = _localStore.IsPinned(route.ChannelLogin);
        WatchIsNotificationMuted = _localStore.IsNotificationMuted(route.ChannelLogin);
        if (_localStore.TryGetChannelTheaterPreference(route.ChannelLogin, out bool preferredTheater))
        {
            IsTheaterMode = preferredTheater;
        }
        else
        {
            IsTheaterMode = false;
        }
        RecordRecentWatchItem(new TwitchRecentWatchEntry(
            nameof(TwitchRouteKind.Channel),
            route.ChannelLogin!,
            route.ChannelLogin!,
            WatchBroadcasterName,
            WatchTitle,
            WatchCategoryName,
            WatchBroadcasterAvatarUrl,
            DateTimeOffset.UtcNow));
        Interlocked.Increment(ref _vodRequestGen);
        Interlocked.Increment(ref _clipRequestGen);
        Dispatch(() =>
        {
            WatchTags.UpdateInPlace(tags?.Take(4).ToList() ?? []);
            ChannelVideos.Clear();
            ChannelClips.Clear();
            ChatRoomModeBadges.Clear();
        });
        ClearChatMessages();

        EmbedRouteRequested?.Invoke(this, route);
        await HydrateChannelMetadataAndChatAsync(route.ChannelLogin!).ConfigureAwait(false);
    }

    public async Task OpenVideoAsync(TwitchVideoItem video)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Id)) return;

        await _chatService.DisconnectAsync().ConfigureAwait(false);
        PushCurrentRouteIfApplicable();
        var route = new TwitchRoute(TwitchRouteKind.Video, VideoId: video.Id, ChannelLogin: video.UserLogin);
        CurrentRoute = route;
        ActiveNativeView = TwitchNativeViewKind.WatchVideo;
        WatchBroadcasterLogin = video.UserLogin;
        WatchBroadcasterName = video.UserName;
        WatchBroadcasterId = video.UserId;
        WatchBroadcasterAvatarUrl = string.Empty;
        WatchDescription = string.Empty;
        _currentWatchStartedAt = null;
        WatchTitle = video.Title;
        WatchCategoryName = "VOD";
        WatchViewerCountText = video.ViewsText;
        WatchUptimeText = video.DurationText;
        WatchIsLive = false;
        Interlocked.Increment(ref _vodRequestGen);
        Interlocked.Increment(ref _clipRequestGen);
        Interlocked.Increment(ref _channelHydrateGen);
        Dispatch(() =>
        {
            WatchTags.Clear();
            ChannelVideos.Clear();
            ChannelClips.Clear();
            ChatRoomModeBadges.Clear();
        });
        ClearChatMessages();
        ChatNoticeText = "VOD chat replay is available in Web mode.";
        EmbedRouteRequested?.Invoke(this, route);
    }

    public async Task OpenClipAsync(TwitchClipItem clip)
    {
        if (clip == null || string.IsNullOrWhiteSpace(clip.Id)) return;

        await _chatService.DisconnectAsync().ConfigureAwait(false);
        PushCurrentRouteIfApplicable();
        var route = new TwitchRoute(TwitchRouteKind.Clip, ClipSlug: clip.Id, ChannelLogin: WatchBroadcasterLogin);
        CurrentRoute = route;
        ActiveNativeView = TwitchNativeViewKind.WatchClip;
        WatchBroadcasterName = clip.BroadcasterName;
        WatchBroadcasterId = clip.BroadcasterId;
        WatchBroadcasterAvatarUrl = string.Empty;
        WatchDescription = string.Empty;
        _currentWatchStartedAt = null;
        WatchTitle = clip.Title;
        WatchCategoryName = "Clip";
        WatchViewerCountText = clip.ViewsText;
        WatchUptimeText = clip.DurationText;
        WatchIsLive = false;
        Interlocked.Increment(ref _vodRequestGen);
        Interlocked.Increment(ref _clipRequestGen);
        Interlocked.Increment(ref _channelHydrateGen);
        Dispatch(() =>
        {
            WatchTags.Clear();
            ChannelVideos.Clear();
            ChannelClips.Clear();
            ChatRoomModeBadges.Clear();
        });
        ClearChatMessages();
        ChatNoticeText = "Clips play without live chat.";
        EmbedRouteRequested?.Invoke(this, route);
    }

    public async Task OpenCategoryAsync(TwitchCategoryItem category)
    {
        if (category == null || string.IsNullOrWhiteSpace(category.Id)) return;

        PushCurrentRouteIfApplicable();
        ActiveCategoryId = category.Id;
        ActiveCategoryName = category.Name;
        CurrentRoute = new TwitchRoute(TwitchRouteKind.Category, CategorySlugOrId: category.Id, CategoryDisplayName: category.Name);
        ActiveNativeView = TwitchNativeViewKind.Category;
        await LoadCategoryStreamsAsync(category.Id, category.Name, reset: true).ConfigureAwait(false);
    }

    public async Task OpenCategoryByNameAsync(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName) || !IsSignedIn) return;
        TwitchCategoryItem? cat = await _twitchService.GetCategoryByNameAsync(categoryName.Trim()).ConfigureAwait(false);
        if (cat != null)
        {
            await OpenCategoryAsync(cat).ConfigureAwait(false);
        }
    }

    public Task SwitchVodTypeAsync(string vodType)
    {
        SelectedVodType = vodType;
        return ReloadChannelVideosAsync();
    }

    public Task SwitchVodSortAsync(string sort)
    {
        SelectedVodSort = sort;
        return ReloadChannelVideosAsync();
    }

    public Task SwitchVodPeriodAsync(string period)
    {
        SelectedVodPeriod = period;
        return ReloadChannelVideosAsync();
    }

    private async Task ReloadChannelVideosAsync()
    {
        string broadcasterId = WatchBroadcasterId;
        if (string.IsNullOrWhiteSpace(broadcasterId) || !IsSignedIn) return;
        int gen = Interlocked.Increment(ref _vodRequestGen);
        _vodNextCursor = null;
        var resp = SelectedVodSort == "time" && SelectedVodPeriod == "all"
            ? await _twitchService.GetVideosAsync(broadcasterId, SelectedVodType, null, 16).ConfigureAwait(false)
            : await _twitchService.GetVideosFilteredAsync(broadcasterId, SelectedVodType, SelectedVodSort, SelectedVodPeriod, null, 16).ConfigureAwait(false);
        if (resp == null || gen != _vodRequestGen || !string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
        {
            return;
        }
        _vodNextCursor = resp.Pagination?.Cursor;
        Dispatch(() =>
        {
            if (gen == _vodRequestGen && string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
            {
                ChannelVideos.UpdateInPlace(resp.Data);
                HasMoreVods = !string.IsNullOrWhiteSpace(_vodNextCursor);
            }
        });
    }

    public async Task LoadMoreVodsAsync()
    {
        string broadcasterId = WatchBroadcasterId;
        if (string.IsNullOrWhiteSpace(broadcasterId) || string.IsNullOrWhiteSpace(_vodNextCursor) || !IsSignedIn) return;
        int gen = Interlocked.Increment(ref _vodRequestGen);
        var resp = SelectedVodSort == "time" && SelectedVodPeriod == "all"
            ? await _twitchService.GetVideosAsync(broadcasterId, SelectedVodType, _vodNextCursor, 16).ConfigureAwait(false)
            : await _twitchService.GetVideosFilteredAsync(broadcasterId, SelectedVodType, SelectedVodSort, SelectedVodPeriod, _vodNextCursor, 16).ConfigureAwait(false);
        if (resp == null || gen != _vodRequestGen || !string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
        {
            return;
        }
        _vodNextCursor = resp.Pagination?.Cursor;
        Dispatch(() =>
        {
            if (gen == _vodRequestGen && string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
            {
                foreach (TwitchVideoItem v in resp.Data)
                {
                    if (ChannelVideos.Count >= 120) break;
                    ChannelVideos.Add(v);
                }
                HasMoreVods = !string.IsNullOrWhiteSpace(_vodNextCursor) && ChannelVideos.Count < 120;
            }
        });
    }

    public async Task LoadCategoryClipsAsync()
    {
        if (string.IsNullOrWhiteSpace(ActiveCategoryId) || !IsSignedIn) return;
        int gen = Interlocked.Increment(ref _clipRequestGen);
        (DateTimeOffset? start, DateTimeOffset? end) = ResolveClipWindow(SelectedClipRange);
        var resp = await _twitchService.GetClipsAsync(gameId: ActiveCategoryId, first: 20, startedAt: start, endedAt: end).ConfigureAwait(false);
        if (gen != _clipRequestGen) return;
        Dispatch(() => CategoryClips.UpdateInPlace(resp.Data));
    }

    public async Task SwitchClipRangeAsync(TwitchClipTimeRange range)
    {
        SelectedClipRange = range;
        string broadcasterId = WatchBroadcasterId;
        if (string.IsNullOrWhiteSpace(broadcasterId) || !IsSignedIn) return;
        int gen = Interlocked.Increment(ref _clipRequestGen);
        (DateTimeOffset? start, DateTimeOffset? end) = ResolveClipWindow(range);
        var resp = await _twitchService.GetClipsAsync(broadcasterId: broadcasterId, first: 16, startedAt: start, endedAt: end).ConfigureAwait(false);
        if (gen != _clipRequestGen || !string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
        {
            return;
        }
        Dispatch(() =>
        {
            if (gen == _clipRequestGen && string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
            {
                ChannelClips.UpdateInPlace(resp.Data);
            }
        });
    }

    public async Task SearchAsync(string query)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        SearchQuery = trimmed;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            Dispatch(() =>
            {
                SearchChannels.Clear();
                SearchCategories.Clear();
            });
            return;
        }

        RecordRecentSearch(trimmed);
        CurrentRoute = new TwitchRoute(TwitchRouteKind.Search, SearchQuery: trimmed);
        ActiveNativeView = TwitchNativeViewKind.Search;
        if (!IsSignedIn) return;

        CancellationToken ct = ResetLoadCts();
        Dispatch(() =>
        {
            IsLoading = true;
            HasError = false;
        });

        try
        {
            Task<TwitchHelixResponse<TwitchChannelItem>> chanTask = _twitchService.SearchChannelsAsync(trimmed, SearchLiveOnly, null, 30, ct);
            Task<TwitchHelixResponse<TwitchCategoryItem>> catTask = _twitchService.SearchCategoriesAsync(trimmed, null, 20, ct);
            await Task.WhenAll(chanTask, catTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            var channels = (await chanTask.ConfigureAwait(false)).Data;
            var cats = (await catTask.ConfigureAwait(false)).Data;
            Dispatch(() =>
            {
                SearchChannels.UpdateInPlace(channels);
                SearchCategories.UpdateInPlace(cats);
                CanLoadMore = false;
                NotifyMetricsChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = $"Search failed: {ex.Message}";
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested) Dispatch(() => IsLoading = false);
        }
    }

    public async Task StartSignInAsync()
    {
        CancelSignIn();
        HasClientId = _authService.HasClientId;
        if (!HasClientId)
        {
            AuthStatusText = "Enter your Twitch Public Client ID in Settings or here before signing in.";
            AuthState = TwitchAuthState.Error;
            return;
        }

        _signInCts = new CancellationTokenSource();
        CancellationToken ct = _signInCts.Token;

        try
        {
            AuthStatusText = "Requesting activation code from Twitch...";
            TwitchDeviceCodeResponse device = await _authService.StartDeviceCodeFlowAsync(ct).ConfigureAwait(false);
            Dispatch(() =>
            {
                DeviceUserCode = device.UserCode;
                DeviceVerificationUri = string.IsNullOrWhiteSpace(device.VerificationUri)
                    ? "https://www.twitch.tv/activate"
                    : device.VerificationUri;
                AuthStatusText = $"Enter code {device.UserCode} at twitch.tv/activate";
            });

            var progress = new Progress<string>(status => Dispatch(() => AuthStatusText = status));
            bool ok = await _authService.CompleteDeviceCodeFlowAsync(device, progress, ct).ConfigureAwait(false);
            if (ok && IsNativeMode)
            {
                await LoadLiveStreamsAsync(reset: true).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            Dispatch(() =>
            {
                AuthStatusText = "Sign-in cancelled.";
                AuthState = _authService.AuthState;
            });
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                AuthStatusText = ex.Message;
                AuthState = TwitchAuthState.Error;
            });
        }
    }

    public void CancelSignIn()
    {
        if (_signInCts != null)
        {
            try { _signInCts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _signInCts.Dispose();
            _signInCts = null;
        }
        DeviceUserCode = string.Empty;
    }

    public async Task SignOutAsync()
    {
        CancelSignIn();
        Interlocked.Increment(ref _vodRequestGen);
        Interlocked.Increment(ref _clipRequestGen);
        Interlocked.Increment(ref _channelHydrateGen);
        await _chatService.DisconnectAsync().ConfigureAwait(false);
        await _authService.SignOutAsync().ConfigureAwait(false);
        _twitchService.ClearCaches();
        _localStore.ClearHomeSnapshot();
        _loadedEmoteBroadcasterId = string.Empty;
        lock (_accountMetaLock)
        {
            _followedAtByBroadcasterId.Clear();
            _moderatedBroadcasterIds.Clear();
            _blockedUserIds.Clear();
        }
        Dispatch(() =>
        {
            LiveStreams.Clear();
            FollowedLiveStreams.Clear();
            OfflineFollowedChannels.Clear();
            HomeFavoriteCategoryStreams.Clear();
            TopCategories.Clear();
            CategoryStreams.Clear();
            SearchChannels.Clear();
            SearchCategories.Clear();
            ChannelVideos.Clear();
            ChannelClips.Clear();
            ChatMessages.Clear();
            ChatRoomModeBadges.Clear();
            ActiveChatterLogins.Clear();
            ReplyTargetMessage = null;
            EmotePickerItems.Clear();
            EmotePickerRequiresReauth = false;
            WatchTags.Clear();
            WatchFollowRelationshipText = string.Empty;
            WatchSubscriptionBadgeText = string.Empty;
            WatchIsModerator = false;
            WatchIsPinned = false;
            WatchIsNotificationMuted = false;
            AccountHomeSummaryText = string.Empty;
            SuggestedLanguageHint = string.Empty;
            AccountScopesRequireReauth = false;
            MultiStreamSlots.Clear();
            MultiStreamMode = TwitchMultiStreamMode.Single;
            AuthStatusText = "Signed out.";
            NotifyMetricsChanged();
        });
    }

    public async Task SendChatMessageAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(WatchBroadcasterId)) return;
        string? replyId = ReplyTargetMessage?.MessageId;
        var (success, error) = await _chatService.SendMessageAsync(WatchBroadcasterId, text, replyId).ConfigureAwait(false);
        if (success && replyId != null)
        {
            Dispatch(() => ReplyTargetMessage = null);
        }
        else if (!success)
        {
            Dispatch(() => AppendSystemNotice(error));
        }
    }

    public async Task ReconnectChatAsync()
    {
        if (!IsSignedIn || string.IsNullOrWhiteSpace(WatchBroadcasterId)) return;
        await _chatService.ConnectToChannelAsync(WatchBroadcasterId, WatchBroadcasterLogin, _isDarkTheme).ConfigureAwait(false);
    }

    public async Task ConnectChatForWebChannelAsync(string login)
    {
        int hydrateGen = Interlocked.Increment(ref _channelHydrateGen);
        if (!IsSignedIn || !IsDockChatOpenInWebMode || string.IsNullOrWhiteSpace(login))
        {
            await _chatService.DisconnectAsync().ConfigureAwait(false);
            return;
        }

        TwitchUserProfile? user = await _twitchService.GetUserByLoginAsync(login).ConfigureAwait(false);
        if (hydrateGen != Volatile.Read(ref _channelHydrateGen) || user == null || string.IsNullOrWhiteSpace(user.Id)) return;

        Dispatch(() =>
        {
            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;
            WatchBroadcasterId = user.Id;
            WatchBroadcasterLogin = user.Login;
            WatchBroadcasterName = user.DisplayName;
            ClearChatMessages();
        });

        await _chatService.ConnectToChannelAsync(user.Id, user.Login, _isDarkTheme).ConfigureAwait(false);
    }

    public async Task DisconnectChatAsync() => await _chatService.DisconnectAsync().ConfigureAwait(false);

    public void ClearChatMessages()
    {
        Dispatch(() =>
        {
            ChatMessages.Clear();
            ChatRoomModeBadges.Clear();
            ActiveChatterLogins.Clear();
            ReplyTargetMessage = null;
            ChatNoticeText = string.Empty;
        });
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;

        _authService.AuthStateChanged -= _authStateChangedHandler;
        _chatService.MessageReceived -= _chatMessageReceivedHandler;
        _chatService.ModerationReceived -= _chatModerationHandler;
        _chatService.ConnectionStateChanged -= _chatStateChangedHandler;
        _chatService.NoticeReceived -= _chatNoticeReceivedHandler;
        _twitchService.RateLimitNotice -= _rateLimitNoticeHandler;
        _settingsService.SettingsChanged -= _settingsChangedHandler;

        _searchDebounce.Dispose();
        CancelSuggestionCts();
        CancelSignIn();
        if (_loadCts != null)
        {
            try { _loadCts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _loadCts.Dispose();
            _loadCts = null;
        }
    }

    private async Task FetchSearchSuggestionsAsync(string query)
    {
        if (_isDisposed || !IsSignedIn || string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        CancelSuggestionCts();
        _suggestionCts = new CancellationTokenSource();
        CancellationToken ct = _suggestionCts.Token;

        try
        {
            Task<TwitchHelixResponse<TwitchChannelItem>> chanTask = _twitchService.SearchChannelsAsync(query, false, null, 5, ct);
            Task<TwitchHelixResponse<TwitchCategoryItem>> catTask = _twitchService.SearchCategoriesAsync(query, null, 4, ct);
            await Task.WhenAll(chanTask, catTask).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            var combined = new List<TwitchSearchSuggestion>();
            foreach (TwitchChannelItem ch in (await chanTask.ConfigureAwait(false)).Data)
            {
                combined.Add(new TwitchSearchSuggestion
                {
                    Kind = TwitchSearchSuggestionKind.Channel,
                    Id = ch.Id,
                    Title = ch.DisplayName,
                    Subtitle = ch.IsLive ? (string.IsNullOrWhiteSpace(ch.GameName) ? "Live now" : $"Live · {ch.GameName}") : "Channel",
                    ImageUrl = ch.ResolvedAvatarUrl,
                    IsLive = ch.IsLive,
                    ChannelLogin = ch.BroadcasterLogin
                });
            }
            foreach (TwitchCategoryItem cat in (await catTask.ConfigureAwait(false)).Data)
            {
                combined.Add(new TwitchSearchSuggestion
                {
                    Kind = TwitchSearchSuggestionKind.Category,
                    Id = cat.Id,
                    Title = cat.Name,
                    Subtitle = "Category",
                    ImageUrl = cat.ResolvedBoxArtUrl,
                    CategoryItem = cat
                });
            }

            Dispatch(() => SearchSuggestions.UpdateInPlace(combined));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void PopulateRecentSearchSuggestions()
    {
        List<string> recent = _settingsService.Current?.TwitchRecentSearches ?? [];
        var items = recent
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Take(MaxRecentSearches)
            .Select(q => new TwitchSearchSuggestion
            {
                Kind = TwitchSearchSuggestionKind.Recent,
                Id = q,
                Title = q,
                Subtitle = "Recent search"
            })
            .ToList();
        Dispatch(() => SearchSuggestions.UpdateInPlace(items));
    }

    private async Task ApplyNativeRouteCoreAsync(TwitchRoute route, bool pushCurrentToStack)
    {
        if (pushCurrentToStack) PushCurrentRouteIfApplicable();

        switch (route.Kind)
        {
            case TwitchRouteKind.Channel when !string.IsNullOrWhiteSpace(route.ChannelLogin):
                await OpenChannelAsync(route.ChannelLogin).ConfigureAwait(false);
                break;

            case TwitchRouteKind.Video when !string.IsNullOrWhiteSpace(route.VideoId):
                await _chatService.DisconnectAsync().ConfigureAwait(false);
                CurrentRoute = route;
                ActiveNativeView = TwitchNativeViewKind.WatchVideo;
                WatchBroadcasterLogin = route.ChannelLogin ?? string.Empty;
                WatchTitle = $"VOD #{route.VideoId}";
                WatchCategoryName = "VOD";
                WatchViewerCountText = route.TimestampSeconds is > 0
                    ? $"Resuming at {TwitchUrlHelper.FormatDuration(TwitchUrlHelper.FormatTwitchTimestamp(route.TimestampSeconds.Value))}"
                    : string.Empty;
                WatchUptimeText = string.Empty;
                WatchIsLive = false;
                ClearChatMessages();
                ChatNoticeText = "VOD chat replay is available in Web mode.";
                EmbedRouteRequested?.Invoke(this, route);
                break;

            case TwitchRouteKind.Clip when !string.IsNullOrWhiteSpace(route.ClipSlug):
                await _chatService.DisconnectAsync().ConfigureAwait(false);
                CurrentRoute = route;
                ActiveNativeView = TwitchNativeViewKind.WatchClip;
                WatchBroadcasterLogin = route.ChannelLogin ?? string.Empty;
                WatchTitle = $"Clip: {route.ClipSlug}";
                WatchCategoryName = "Clip";
                WatchViewerCountText = string.Empty;
                WatchUptimeText = string.Empty;
                WatchIsLive = false;
                ClearChatMessages();
                ChatNoticeText = "Clips play without live chat.";
                EmbedRouteRequested?.Invoke(this, route);
                break;

            case TwitchRouteKind.Category when !string.IsNullOrWhiteSpace(route.CategoryDisplayName ?? route.CategorySlugOrId):
                if (IsSignedIn)
                {
                    string catName = route.CategoryDisplayName ?? route.CategorySlugOrId!;
                    TwitchCategoryItem? cat = await _twitchService.GetCategoryByNameAsync(catName).ConfigureAwait(false);
                    if (cat != null)
                    {
                        CurrentRoute = new TwitchRoute(TwitchRouteKind.Category, CategorySlugOrId: cat.Id, CategoryDisplayName: cat.Name);
                        await LoadCategoryStreamsAsync(cat.Id, cat.Name, reset: true).ConfigureAwait(false);
                        break;
                    }
                }
                ActiveNativeView = TwitchNativeViewKind.Browse;
                CurrentRoute = new TwitchRoute(TwitchRouteKind.Browse);
                if (IsSignedIn) await LoadTopCategoriesAsync(reset: true).ConfigureAwait(false);
                break;

            case TwitchRouteKind.Search:
                await SearchAsync(route.SearchQuery ?? string.Empty).ConfigureAwait(false);
                break;

            case TwitchRouteKind.Following:
                ActiveNativeView = TwitchNativeViewKind.Following;
                CurrentRoute = route;
                if (IsSignedIn) await LoadFollowedStreamsAsync().ConfigureAwait(false);
                break;

            case TwitchRouteKind.Browse:
                ActiveNativeView = TwitchNativeViewKind.Browse;
                CurrentRoute = route;
                if (IsSignedIn) await LoadTopCategoriesAsync(reset: true).ConfigureAwait(false);
                break;

            default:
                ActiveNativeView = TwitchNativeViewKind.Live;
                CurrentRoute = new TwitchRoute(TwitchRouteKind.Live);
                if (IsSignedIn) await LoadLiveStreamsAsync(reset: true).ConfigureAwait(false);
                break;
        }
    }

    public async Task HydrateFocusedChannelAsync(TwitchStreamItem stream)
    {
        if (stream == null || string.IsNullOrWhiteSpace(stream.UserLogin)) return;
        string login = stream.UserLogin.Trim().ToLowerInvariant();
        CurrentRoute = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: login);
        WatchBroadcasterId = stream.UserId;
        WatchBroadcasterLogin = login;
        WatchBroadcasterName = stream.UserName;
        WatchBroadcasterAvatarUrl = stream.BroadcasterAvatarUrl;
        WatchTitle = stream.Title;
        WatchCategoryName = stream.GameName;
        WatchViewerCountText = stream.ViewerCountText;
        _currentWatchStartedAt = stream.StartedAt;
        WatchUptimeText = stream.UptimeText;
        WatchIsLive = true;
        WatchFollowRelationshipText = FormatFollowedRelationship(stream.UserId);
        WatchSubscriptionBadgeText = string.Empty;
        WatchIsModerator = IsBroadcasterModerated(stream.UserId);
        WatchIsPinned = _localStore.IsPinned(login);
        WatchIsNotificationMuted = _localStore.IsNotificationMuted(login);
        Dispatch(() =>
        {
            WatchTags.UpdateInPlace(stream.Tags?.Take(4).ToList() ?? []);
            ChannelVideos.Clear();
            ChannelClips.Clear();
            ChatRoomModeBadges.Clear();
        });
        ClearChatMessages();
        await HydrateChannelMetadataAndChatAsync(login).ConfigureAwait(false);
    }

    private async Task HydrateChannelMetadataAndChatAsync(string login)
    {
        int hydrateGen = Interlocked.Increment(ref _channelHydrateGen);
        if (!IsSignedIn)
        {
            Dispatch(() =>
            {
                ChatNoticeText = "Connecting to read-only chat (sign in to send messages).";
                ChannelVideos.Clear();
                ChannelClips.Clear();
            });
            await _chatService.ConnectToChannelAsync(string.Empty, login, _isDarkTheme).ConfigureAwait(false);
            return;
        }

        try
        {
            Task<TwitchUserProfile?> userTask = _twitchService.GetUserByLoginAsync(login);
            Task<TwitchStreamItem?> liveTask = _twitchService.GetLiveStreamByLoginAsync(login);
            await Task.WhenAll(userTask, liveTask).ConfigureAwait(false);
            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;

            TwitchUserProfile? user = await userTask.ConfigureAwait(false);
            TwitchStreamItem? stream = await liveTask.ConfigureAwait(false);
            if (user == null || hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;

            TwitchChannelInfo? info = await _twitchService.GetChannelInfoAsync(user.Id).ConfigureAwait(false);
            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;

            (DateTimeOffset? clipStart, DateTimeOffset? clipEnd) = ResolveClipWindow(SelectedClipRange);
            Task<TwitchHelixResponse<TwitchVideoItem>> videosTask = SelectedVodSort == "time" && SelectedVodPeriod == "all"
                ? _twitchService.GetVideosAsync(user.Id, SelectedVodType, null, 16)
                : _twitchService.GetVideosFilteredAsync(user.Id, SelectedVodType, SelectedVodSort, SelectedVodPeriod, null, 16);
            Task<TwitchHelixResponse<TwitchClipItem>> clipsTask = _twitchService.GetClipsAsync(broadcasterId: user.Id, first: 16, startedAt: clipStart, endedAt: clipEnd);

            Dispatch(() =>
            {
                if (hydrateGen != Volatile.Read(ref _channelHydrateGen) ||
                    !string.Equals(WatchBroadcasterLogin, login, StringComparison.OrdinalIgnoreCase)) return;
                WatchBroadcasterId = user.Id;
                WatchBroadcasterName = user.DisplayName;
                WatchBroadcasterAvatarUrl = user.ProfileImageUrl;
                WatchBroadcasterType = user.BroadcasterType ?? string.Empty;
                WatchOfflineImageUrl = user.OfflineImageUrl ?? string.Empty;
                WatchDescription = user.Description;
                WatchIsLive = stream != null;
                WatchTitle = stream?.Title ?? info?.Title ?? WatchTitle;
                WatchCategoryName = stream?.GameName ?? info?.GameName ?? WatchCategoryName;
                WatchViewerCountText = stream != null ? stream.ViewerCountText : "Offline";
                _currentWatchStartedAt = stream?.StartedAt;
                WatchUptimeText = stream != null ? stream.UptimeText : string.Empty;
                WatchFollowRelationshipText = FormatFollowedRelationship(user.Id);
                WatchIsModerator = IsBroadcasterModerated(user.Id);
                if (stream?.Tags != null)
                {
                    WatchTags.UpdateInPlace(stream.Tags.Take(4).ToList());
                }
            });

            RecordRecentWatchItem(new TwitchRecentWatchEntry(
                nameof(TwitchRouteKind.Channel),
                login,
                login,
                user.DisplayName,
                stream?.Title ?? info?.Title ?? WatchTitle,
                stream?.GameName ?? info?.GameName ?? WatchCategoryName,
                user.ProfileImageUrl,
                DateTimeOffset.UtcNow));

            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;

            if (_authService.HasScope("user:read:subscriptions") && !string.IsNullOrWhiteSpace(_authService.CurrentUser?.Id))
            {
                _ = HydrateSubscriptionStatusAsync(user.Id, _authService.CurrentUser.Id, login);
            }

            await _chatService.ConnectToChannelAsync(user.Id, user.Login, _isDarkTheme).ConfigureAwait(false);
            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;
            _ = HydrateChatRoomSettingsAsync(user.Id);

            await Task.WhenAll(videosTask, clipsTask).ConfigureAwait(false);
            if (hydrateGen != Volatile.Read(ref _channelHydrateGen)) return;
            var videosResp = await videosTask.ConfigureAwait(false);
            var videos = videosResp.Data;
            _vodNextCursor = videosResp.Pagination?.Cursor;
            var clips = (await clipsTask.ConfigureAwait(false)).Data;
            Dispatch(() =>
            {
                if (hydrateGen != Volatile.Read(ref _channelHydrateGen) ||
                    !string.Equals(WatchBroadcasterLogin, login, StringComparison.OrdinalIgnoreCase)) return;
                ChannelVideos.UpdateInPlace(videos);
                HasMoreVods = !string.IsNullOrWhiteSpace(_vodNextCursor);
                ChannelClips.UpdateInPlace(clips);
                NotifyMetricsChanged();
            });
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task HydrateStreamAvatarsAsync(IReadOnlyList<TwitchStreamItem> streams, CancellationToken ct)
    {
        if (streams.Count == 0) return;
        try
        {
            IReadOnlyList<TwitchUserProfile> users = await _twitchService
                .GetUsersByIdsAsync(streams.Select(s => s.UserId), ct)
                .ConfigureAwait(false);
            if (ct.IsCancellationRequested || users.Count == 0) return;

            var byId = users.ToDictionary(u => u.Id, u => u.ProfileImageUrl, StringComparer.Ordinal);
            List<(TwitchStreamItem Stream, string Avatar)> updates = [];
            foreach (TwitchStreamItem stream in streams)
            {
                if (byId.TryGetValue(stream.UserId, out string? avatar))
                {
                    updates.Add((stream, avatar));
                }
            }
            if (updates.Count > 0)
            {
                Dispatch(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    foreach ((TwitchStreamItem stream, string avatar) in updates)
                    {
                        stream.BroadcasterAvatarUrl = avatar;
                    }
                });
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task LoadLiveStreamsAsync(bool reset, bool logLaunchTiming = false)
    {
        var sw = logLaunchTiming ? Stopwatch.StartNew() : null;
        long apiMs = 0;
        long avatarsMs = 0;
        CancellationToken ct = ResetLoadCts();
        Dispatch(() =>
        {
            IsLoading = true;
            HasError = false;
        });

        try
        {
            if (reset && _authService.IsSignedIn && !string.IsNullOrWhiteSpace(_authService.CurrentUser?.Id))
            {
                _ = RefreshAccountPersonalizationAsync(_authService.CurrentUser.Id, ct, logLaunchTiming, forceRefreshFollowed: logLaunchTiming);
            }

            string? lang = string.IsNullOrWhiteSpace(SelectedLanguageCode) ? null : SelectedLanguageCode;
            var resp = await _twitchService.GetTopLiveStreamsAsync(null, reset ? null : _nextLiveCursor, 30, lang, ct).ConfigureAwait(false);
            if (sw != null) apiMs = sw.ElapsedMilliseconds;
            if (ct.IsCancellationRequested) return;
            await HydrateStreamAvatarsAsync(resp.Data, ct).ConfigureAwait(false);
            if (sw != null) avatarsMs = sw.ElapsedMilliseconds - apiMs;
            if (ct.IsCancellationRequested) return;

            _nextLiveCursor = resp.Pagination?.Cursor;
            Dispatch(() =>
            {
                if (reset) LiveStreams.UpdateInPlace(resp.Data);
                else AppendCollection(LiveStreams, resp.Data);
                CanLoadMore = !string.IsNullOrWhiteSpace(_nextLiveCursor);
                NotifyMetricsChanged();
                if (reset) PersistHomeSnapshot();
            });

            if (sw != null)
            {
                LumiereDiagnosticsLogger.Log(
                    $"[TwitchLaunch] HomeLiveLoaded | Total={sw.ElapsedMilliseconds}ms | TopStreamsApi={apiMs}ms | AvatarHydrate={avatarsMs}ms | Count={resp.Data.Count}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = $"Unable to load live streams: {ex.Message}";
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested) Dispatch(() => IsLoading = false);
        }
    }

    private async Task LoadFollowedStreamsAsync()
    {
        string? userId = _authService.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId)) return;

        CancellationToken ct = ResetLoadCts();
        Dispatch(() =>
        {
            IsLoading = true;
            HasError = false;
        });

        try
        {
            Task<TwitchHelixResponse<TwitchStreamItem>> liveTask = _twitchService.GetFollowedLiveStreamsAsync(userId, null, 100, ct);
            var allFollowed = new List<TwitchFollowedChannel>();
            string? followCursor = null;
            for (int page = 0; page < 5; page++)
            {
                var pageResp = await _twitchService.GetFollowedChannelsAsync(userId, followCursor, 100, ct).ConfigureAwait(false);
                if (pageResp.Data.Count > 0)
                {
                    allFollowed.AddRange(pageResp.Data);
                }
                followCursor = pageResp.Pagination?.Cursor;
                if (string.IsNullOrWhiteSpace(followCursor) || pageResp.Data.Count == 0)
                {
                    break;
                }
            }

            List<TwitchStreamItem> liveItems = (await liveTask.ConfigureAwait(false)).Data;
            if (ct.IsCancellationRequested) return;
            await HydrateStreamAvatarsAsync(liveItems, ct).ConfigureAwait(false);

            var liveIds = new HashSet<string>(liveItems.Select(s => s.UserId), StringComparer.Ordinal);
            List<TwitchOfflineFollowedItem> offline = allFollowed
                .Where(f => !liveIds.Contains(f.BroadcasterId))
                .GroupBy(f => f.BroadcasterId, StringComparer.Ordinal)
                .Select(g => g.First())
                .Select(f => new TwitchOfflineFollowedItem
                {
                    BroadcasterId = f.BroadcasterId,
                    BroadcasterLogin = f.BroadcasterLogin,
                    BroadcasterName = f.BroadcasterName
                })
                .ToList();

            if (offline.Count > 0)
            {
                IReadOnlyList<TwitchUserProfile> profiles = await _twitchService
                    .GetUsersByIdsAsync(offline.Select(o => o.BroadcasterId), ct)
                    .ConfigureAwait(false);
                var byId = profiles.ToDictionary(u => u.Id, u => u.ProfileImageUrl, StringComparer.Ordinal);
                foreach (TwitchOfflineFollowedItem item in offline)
                {
                    if (byId.TryGetValue(item.BroadcasterId, out string? avatar))
                    {
                        item.AvatarUrl = avatar;
                    }
                }
            }

            if (ct.IsCancellationRequested) return;
            lock (_accountMetaLock)
            {
                _followedAtByBroadcasterId.Clear();
                foreach (TwitchFollowedChannel f in allFollowed)
                {
                    if (!string.IsNullOrWhiteSpace(f.BroadcasterId) && f.FollowedAt.HasValue)
                    {
                        _followedAtByBroadcasterId[f.BroadcasterId] = f.FollowedAt.Value;
                    }
                }
            }
            await HydrateAccountRoleSetsAsync(userId, ct).ConfigureAwait(false);
            foreach (TwitchStreamItem s in liveItems)
            {
                s.IsPinned = _localStore.IsPinned(s.UserLogin);
                s.IsModerator = IsBroadcasterModerated(s.UserId);
                s.FollowedAt = GetFollowedAt(s.UserId);
            }
            liveItems = liveItems
                .OrderByDescending(s => s.IsPinned)
                .ThenByDescending(s => s.IsModerator)
                .ThenByDescending(s => s.ViewerCount)
                .ToList();
            foreach (TwitchOfflineFollowedItem o in offline)
            {
                o.IsPinned = _localStore.IsPinned(o.BroadcasterLogin);
                o.IsModerator = IsBroadcasterModerated(o.BroadcasterId);
                o.FollowedAt = GetFollowedAt(o.BroadcasterId);
            }
            offline = offline
                .OrderByDescending(o => o.IsPinned)
                .ThenByDescending(o => o.IsModerator)
                .ThenBy(o => o.BroadcasterName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Dispatch(() =>
            {
                FollowedLiveStreams.UpdateInPlace(liveItems);
                OfflineFollowedChannels.UpdateInPlace(offline);
                UpdateAccountHomeSummary();
                UpdateSuggestedLanguageHint();
                CanLoadMore = false;
                NotifyMetricsChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = $"Unable to load followed channels: {ex.Message}";
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested) Dispatch(() => IsLoading = false);
        }
    }

    private async Task LoadTopCategoriesAsync(bool reset)
    {
        CancellationToken ct = ResetLoadCts();
        Dispatch(() =>
        {
            IsLoading = true;
            HasError = false;
        });

        try
        {
            var resp = await _twitchService.GetTopCategoriesAsync(reset ? null : _nextCategoryCursor, 36, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            _nextCategoryCursor = resp.Pagination?.Cursor;
            Dispatch(() =>
            {
                if (reset) TopCategories.UpdateInPlace(resp.Data);
                else AppendCollection(TopCategories, resp.Data);
                CanLoadMore = !string.IsNullOrWhiteSpace(_nextCategoryCursor);
                NotifyMetricsChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = $"Unable to load categories: {ex.Message}";
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested) Dispatch(() => IsLoading = false);
        }
    }

    private async Task LoadCategoryStreamsAsync(string gameId, string gameName, bool reset)
    {
        CancellationToken ct = ResetLoadCts();
        Dispatch(() =>
        {
            ActiveCategoryId = gameId;
            ActiveCategoryName = gameName;
            ActiveNativeView = TwitchNativeViewKind.Category;
            IsLoading = true;
            HasError = false;
        });

        try
        {
            string? lang = string.IsNullOrWhiteSpace(SelectedLanguageCode) ? null : SelectedLanguageCode;
            var resp = await _twitchService.GetTopLiveStreamsAsync(gameId, reset ? null : _nextLiveCursor, 30, lang, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            await HydrateStreamAvatarsAsync(resp.Data, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            _nextLiveCursor = resp.Pagination?.Cursor;
            Dispatch(() =>
            {
                if (reset) CategoryStreams.UpdateInPlace(resp.Data);
                else AppendCollection(CategoryStreams, resp.Data);
                CanLoadMore = !string.IsNullOrWhiteSpace(_nextLiveCursor);
                NotifyMetricsChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Dispatch(() =>
            {
                HasError = true;
                ErrorMessage = $"Unable to load category streams: {ex.Message}";
            });
        }
        finally
        {
            if (!ct.IsCancellationRequested) Dispatch(() => IsLoading = false);
        }
    }

    private static (DateTimeOffset? Start, DateTimeOffset? End) ResolveClipWindow(TwitchClipTimeRange range)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return range switch
        {
            TwitchClipTimeRange.Last24Hours => (now.AddDays(-1), now),
            TwitchClipTimeRange.Last7Days => (now.AddDays(-7), now),
            TwitchClipTimeRange.Last30Days => (now.AddDays(-30), now),
            _ => (null, null)
        };
    }

    private void PushCurrentRouteIfApplicable()
    {
        if (CurrentRoute != null)
        {
            _nativeBackStack.Push(CurrentRoute);
            OnPropertyChanged(nameof(CanNativeGoBack));
        }
    }

    private CancellationToken ResetLoadCts()
    {
        if (_loadCts != null)
        {
            try { _loadCts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _loadCts.Dispose();
        }
        _loadCts = new CancellationTokenSource();
        return _loadCts.Token;
    }

    private void CancelSuggestionCts()
    {
        if (_suggestionCts != null)
        {
            try { _suggestionCts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _suggestionCts.Dispose();
            _suggestionCts = null;
        }
    }

    private void OnAuthStateUpdated(TwitchAuthState state)
    {
        AuthState = state;
        IsSignedIn = _authService.IsSignedIn;
        CurrentUser = _authService.CurrentUser;
        HasClientId = _authService.HasClientId;
        UpdateAccountScopesState();
        if (state == TwitchAuthState.Error && !string.IsNullOrWhiteSpace(_authService.LastError))
        {
            AuthStatusText = _authService.LastError;
        }
        else if (state == TwitchAuthState.SignedIn)
        {
            DeviceUserCode = string.Empty;
            AuthStatusText = $"Signed in as {CurrentUser?.DisplayName ?? "Twitch user"}";
        }
    }

    private async Task HydrateChatRoomSettingsAsync(string broadcasterId)
    {
        try
        {
            TwitchChatRoomSettings? room = await _twitchService.GetChatSettingsAsync(broadcasterId).ConfigureAwait(false);
            if (room == null) return;
            List<string> labels = room.ToBadgeLabels();
            Dispatch(() =>
            {
                if (string.Equals(WatchBroadcasterId, broadcasterId, StringComparison.Ordinal))
                {
                    ChatRoomModeBadges.UpdateInPlace(labels);
                }
            });
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void SyncFromSettings()
    {
        HasClientId = _authService.HasClientId;
        AppSettings? s = _settingsService.Current;
        if (s != null)
        {
            ChatShowTimestamps = s.TwitchChatShowTimestamps;
            ChatShowBadges = s.TwitchChatShowBadges;
            ChatPauseOnHover = s.TwitchChatPauseOnHover;
            ChatShowDeletedMessages = s.TwitchChatShowDeletedMessages;
            ChatFontSize = Math.Clamp(s.TwitchChatFontSize, 11.0, 18.0);
            SelectedLanguageCode = s.TwitchStreamLanguage ?? string.Empty;
            SearchLiveOnly = s.TwitchSearchLiveOnly;
            CompactCards = s.TwitchCompactCards;
            IsFollowedRailExpanded = s.TwitchFollowedRailExpanded;
            AutoRefreshSeconds = s.TwitchAutoRefreshSeconds;
            AccountFirstHome = s.TwitchAccountFirstHome;
            NotifyPinnedOnly = s.TwitchNotifyPinnedOnly;
            HideBlockedUsersInChat = s.TwitchHideBlockedUsersInChat;
            UpdateSuggestedLanguageHint();
        }
    }

    private void UpdateAccountScopesState()
    {
        if (!IsSignedIn)
        {
            AccountScopesRequireReauth = false;
            return;
        }

        AccountScopesRequireReauth =
            !_authService.HasScope("user:read:subscriptions") ||
            !_authService.HasScope("user:read:moderated_channels") ||
            !_authService.HasScope("user:read:blocked_users");
    }

    private DateTimeOffset? GetFollowedAt(string? broadcasterId)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId)) return null;
        lock (_accountMetaLock)
        {
            return _followedAtByBroadcasterId.TryGetValue(broadcasterId, out DateTimeOffset ts) ? ts : null;
        }
    }

    private string FormatFollowedRelationship(string? broadcasterId) =>
        TwitchUrlHelper.FormatFollowDuration(GetFollowedAt(broadcasterId));

    private bool IsBroadcasterModerated(string? broadcasterId)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId)) return false;
        lock (_accountMetaLock)
        {
            return _moderatedBroadcasterIds.Contains(broadcasterId);
        }
    }

    private bool IsUserBlocked(string? userId)
    {
        if (string.IsNullOrWhiteSpace(userId)) return false;
        lock (_accountMetaLock)
        {
            return _blockedUserIds.Contains(userId);
        }
    }

    private void RecordRecentWatchItem(TwitchRecentWatchEntry entry)
    {
        _localStore.RecordRecentWatch(entry);
        Dispatch(() => RecentWatches.UpdateInPlace(_localStore.GetRecentWatches()));
    }

    private void UpdateAccountHomeSummary()
    {
        if (!IsSignedIn)
        {
            AccountHomeSummaryText = string.Empty;
            return;
        }

        int liveCount = FollowedLiveStreams.Count;
        int pinnedLive = FollowedLiveStreams.Count(s => s.IsPinned);
        AccountHomeSummaryText = liveCount switch
        {
            0 => "All caught up — none of your followed channels are live right now",
            1 => pinnedLive > 0 ? "1 followed channel is live (pinned)" : "1 of your followed channels is live",
            _ => pinnedLive > 0 ? $"{liveCount} followed channels live · {pinnedLive} pinned" : $"{liveCount} of your followed channels are live"
        };
    }

    private void UpdateSuggestedLanguageHint()
    {
        if (!string.IsNullOrWhiteSpace(SelectedLanguageCode) || FollowedLiveStreams.Count == 0)
        {
            SuggestedLanguageHint = string.Empty;
            return;
        }

        string? topCode = FollowedLiveStreams
            .Select(s => s.Language?.Trim().ToLowerInvariant())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .GroupBy(c => c!)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(topCode))
        {
            SuggestedLanguageHint = string.Empty;
            return;
        }

        TwitchLanguageOption? opt = AvailableLanguages.FirstOrDefault(l => string.Equals(l.Code, topCode, StringComparison.OrdinalIgnoreCase));
        SuggestedLanguageHint = opt != null ? $"Most of your followed live channels stream in {opt.DisplayName}." : string.Empty;
    }

    private async Task HydrateSubscriptionStatusAsync(string broadcasterId, string userId, string expectedLogin)
    {
        try
        {
            var (status, requiresReauth) = await _twitchService.GetUserSubscriptionStatusAsync(broadcasterId, userId).ConfigureAwait(false);
            if (requiresReauth)
            {
                Dispatch(() => AccountScopesRequireReauth = true);
                return;
            }
            if (status == null) return;
            Dispatch(() =>
            {
                if (string.Equals(WatchBroadcasterLogin, expectedLogin, StringComparison.OrdinalIgnoreCase))
                {
                    WatchSubscriptionBadgeText = status.BadgeLabel;
                }
            });
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task HydrateAccountRoleSetsAsync(string userId, CancellationToken ct)
    {
        bool needsReauth = false;
        if (_authService.HasScope("user:read:moderated_channels"))
        {
            try
            {
                var (modIds, reauth) = await _twitchService.GetModeratedChannelsAsync(userId, ct).ConfigureAwait(false);
                if (reauth) needsReauth = true;
                else
                {
                    lock (_accountMetaLock)
                    {
                        _moderatedBroadcasterIds.Clear();
                        _moderatedBroadcasterIds.UnionWith(modIds);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        if (_authService.HasScope("user:read:blocked_users"))
        {
            try
            {
                var (blockedIds, reauth) = await _twitchService.GetBlockedUsersAsync(userId, ct).ConfigureAwait(false);
                if (reauth) needsReauth = true;
                else
                {
                    lock (_accountMetaLock)
                    {
                        _blockedUserIds.Clear();
                        _blockedUserIds.UnionWith(blockedIds);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        if (needsReauth)
        {
            Dispatch(() => AccountScopesRequireReauth = true);
        }
    }

    private async Task RefreshAccountPersonalizationAsync(string userId, CancellationToken ct, bool logLaunchTiming = false, bool forceRefreshFollowed = false)
    {
        var sw = logLaunchTiming ? Stopwatch.StartNew() : null;
        long rolesMs = 0;
        long followedApiMs = 0;
        long followedAvatarsMs = 0;
        long favCatsApiMs = 0;
        long favAvatarsMs = 0;
        try
        {
            // Run role sets, follow timestamps (if cold), and followed live streams concurrently.
            Task rolesTask = HydrateAccountRoleSetsAsync(userId, ct);
            bool needFollowDates;
            lock (_accountMetaLock)
            {
                needFollowDates = _followedAtByBroadcasterId.Count == 0;
            }
            Task followDatesTask = needFollowDates ? HydrateFollowedDatesAsync(userId, ct) : Task.CompletedTask;
            List<TwitchStreamItem> followedSnapshot;
            Task<List<TwitchStreamItem>>? followedAvatarsTask = null;

            if (forceRefreshFollowed || FollowedLiveStreams.Count == 0)
            {
                long t0 = sw?.ElapsedMilliseconds ?? 0;
                var followedLiveResp = await _twitchService.GetFollowedLiveStreamsAsync(userId, null, 100, ct).ConfigureAwait(false);
                if (sw != null) followedApiMs = sw.ElapsedMilliseconds - t0;
                if (ct.IsCancellationRequested) return;
                followedSnapshot = followedLiveResp?.Data ?? [];
                foreach (TwitchStreamItem s in followedSnapshot)
                {
                    s.IsPinned = _localStore.IsPinned(s.UserLogin);
                }

                long tAv = sw?.ElapsedMilliseconds ?? 0;
                followedAvatarsTask = Task.Run(async () =>
                {
                    await HydrateStreamAvatarsAsync(followedSnapshot, ct).ConfigureAwait(false);
                    if (sw != null) followedAvatarsMs = sw.ElapsedMilliseconds - tAv;
                    return followedSnapshot;
                }, ct);
            }
            else
            {
                followedSnapshot = [.. FollowedLiveStreams];
            }

            if (ct.IsCancellationRequested) return;
            var favoriteIds = followedSnapshot
                .Where(s => !string.IsNullOrWhiteSpace(s.GameId) && !string.IsNullOrWhiteSpace(s.GameName))
                .GroupBy(s => (s.GameId, s.GameName))
                .OrderByDescending(g => g.Count())
                .Take(3)
                .Select(g => g.Key)
                .ToList();

            Task<TwitchHelixResponse<TwitchStreamItem>[]>? favCatsTask = null;
            if (favoriteIds.Count > 0)
            {
                string? lang = string.IsNullOrWhiteSpace(SelectedLanguageCode) ? null : SelectedLanguageCode;
                long tCat = sw?.ElapsedMilliseconds ?? 0;
                var catTasks = favoriteIds.Select(c => _twitchService.GetTopLiveStreamsAsync(c.GameId, null, 8, lang, ct)).ToList();
                favCatsTask = AwaitFavCatsTimedAsync(catTasks, sw, tCat, elapsed => favCatsApiMs = elapsed);
            }

            if (followedAvatarsTask != null)
            {
                await followedAvatarsTask.ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                await rolesTask.ConfigureAwait(false);
                await followDatesTask.ConfigureAwait(false);
                if (sw != null) rolesMs = sw.ElapsedMilliseconds;
                foreach (TwitchStreamItem s in followedSnapshot)
                {
                    s.IsModerator = IsBroadcasterModerated(s.UserId);
                    s.FollowedAt = GetFollowedAt(s.UserId);
                }
                List<TwitchStreamItem> sortedFollowed = followedSnapshot
                    .OrderByDescending(s => s.IsPinned)
                    .ThenByDescending(s => s.IsModerator)
                    .ThenByDescending(s => s.ViewerCount)
                    .ToList();
                Dispatch(() =>
                {
                    FollowedLiveStreams.UpdateInPlace(sortedFollowed);
                    UpdateAccountHomeSummary();
                    UpdateSuggestedLanguageHint();
                });
            }
            else
            {
                await rolesTask.ConfigureAwait(false);
                await followDatesTask.ConfigureAwait(false);
                if (sw != null) rolesMs = sw.ElapsedMilliseconds;
            }

            if (favoriteIds.Count == 0 || favCatsTask == null)
            {
                Dispatch(() => HomeFavoriteCategoryStreams.Clear());
                if (sw != null)
                {
                    LumiereDiagnosticsLogger.Log(
                        $"[TwitchLaunch] AccountHomeComplete | Total={sw.ElapsedMilliseconds}ms | RoleSets={rolesMs}ms | FollowedApi={followedApiMs}ms | FollowedAvatars={followedAvatarsMs}ms | FavCatsApi=0ms | FavCatsAvatars=0ms | FollowedLive={FollowedLiveStreams.Count} | FavCats=0");
                }
                return;
            }

            TwitchHelixResponse<TwitchStreamItem>[] catResponses = await favCatsTask.ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            var seenLogins = new HashSet<string>(followedSnapshot.Select(s => s.UserLogin), StringComparer.OrdinalIgnoreCase);
            List<TwitchStreamItem> combined = [];
            foreach (var resp in catResponses)
            {
                if (resp?.Data == null) continue;
                foreach (TwitchStreamItem item in resp.Data)
                {
                    if (seenLogins.Add(item.UserLogin))
                    {
                        combined.Add(item);
                    }
                }
            }

            List<TwitchStreamItem> topPicks = combined.OrderByDescending(s => s.ViewerCount).Take(12).ToList();
            long tFavAv = sw?.ElapsedMilliseconds ?? 0;
            await HydrateStreamAvatarsAsync(topPicks, ct).ConfigureAwait(false);
            if (sw != null) favAvatarsMs = sw.ElapsedMilliseconds - tFavAv;
            if (ct.IsCancellationRequested) return;
            string header = "Live in " + string.Join(" · ", favoriteIds.Select(c => c.GameName));
            Dispatch(() =>
            {
                FavoriteCategoriesHeaderText = header;
                HomeFavoriteCategoryStreams.UpdateInPlace(topPicks);
                PersistHomeSnapshot();
            });

            if (sw != null)
            {
                LumiereDiagnosticsLogger.Log(
                    $"[TwitchLaunch] AccountHomeComplete | Total={sw.ElapsedMilliseconds}ms | RoleSets={rolesMs}ms | FollowedApi={followedApiMs}ms | FollowedAvatars={followedAvatarsMs}ms | FavCatsApi={favCatsApiMs}ms | FavCatsAvatars={favAvatarsMs}ms | FollowedLive={FollowedLiveStreams.Count} | FavCats={topPicks.Count}");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private bool TryHydrateHomeSnapshot()
    {
        string? userId = _authService.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId)) return false;

        TwitchHomeSnapshot? snap = _localStore.GetHomeSnapshot();
        if (snap == null ||
            !string.Equals(snap.UserId, userId, StringComparison.Ordinal) ||
            !string.Equals(snap.LanguageCode ?? string.Empty, SelectedLanguageCode ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
            snap.SavedAtUtc == default ||
            DateTimeOffset.UtcNow - snap.SavedAtUtc > HomeSnapshotMaxAge ||
            snap.LiveStreams.Count == 0)
        {
            return false;
        }

        foreach (TwitchStreamItem s in snap.FollowedLiveStreams)
        {
            s.IsPinned = _localStore.IsPinned(s.UserLogin);
        }

        Dispatch(() =>
        {
            if (LiveStreams.Count == 0 && snap.LiveStreams.Count > 0)
            {
                LiveStreams.UpdateInPlace(snap.LiveStreams);
            }
            if (FollowedLiveStreams.Count == 0 && snap.FollowedLiveStreams.Count > 0)
            {
                FollowedLiveStreams.UpdateInPlace(snap.FollowedLiveStreams);
                UpdateAccountHomeSummary();
                UpdateSuggestedLanguageHint();
            }
            if (HomeFavoriteCategoryStreams.Count == 0 && snap.FavoriteCategoryStreams.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(snap.FavoriteCategoriesHeaderText))
                {
                    FavoriteCategoriesHeaderText = snap.FavoriteCategoriesHeaderText;
                }
                HomeFavoriteCategoryStreams.UpdateInPlace(snap.FavoriteCategoryStreams);
            }
        });
        return true;
    }

    private void PersistHomeSnapshot()
    {
        string? userId = _authService.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId) || LiveStreams.Count == 0) return;

        _localStore.SaveHomeSnapshot(new TwitchHomeSnapshot
        {
            UserId = userId,
            LanguageCode = SelectedLanguageCode ?? string.Empty,
            SavedAtUtc = DateTimeOffset.UtcNow,
            LiveStreams = [.. LiveStreams],
            FollowedLiveStreams = [.. FollowedLiveStreams],
            FavoriteCategoryStreams = [.. HomeFavoriteCategoryStreams],
            FavoriteCategoriesHeaderText = FavoriteCategoriesHeaderText ?? string.Empty
        });
    }

    private async Task HydrateFollowedDatesAsync(string userId, CancellationToken ct)
    {
        try
        {
            string? cursor = null;
            var map = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            for (int page = 0; page < 3; page++)
            {
                var resp = await _twitchService.GetFollowedChannelsAsync(userId, cursor, 100, ct).ConfigureAwait(false);
                if (resp?.Data != null)
                {
                    foreach (TwitchFollowedChannel f in resp.Data)
                    {
                        if (!string.IsNullOrWhiteSpace(f.BroadcasterId) && f.FollowedAt.HasValue)
                        {
                            map[f.BroadcasterId] = f.FollowedAt.Value;
                        }
                    }
                }
                cursor = resp?.Pagination?.Cursor;
                if (string.IsNullOrWhiteSpace(cursor) || resp?.Data == null || resp.Data.Count == 0)
                {
                    break;
                }
            }

            if (map.Count > 0)
            {
                lock (_accountMetaLock)
                {
                    foreach (KeyValuePair<string, DateTimeOffset> kv in map)
                    {
                        _followedAtByBroadcasterId[kv.Key] = kv.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static async Task<TwitchHelixResponse<TwitchStreamItem>[]> AwaitFavCatsTimedAsync(
        List<Task<TwitchHelixResponse<TwitchStreamItem>>> catTasks,
        Stopwatch? sw,
        long startMs,
        Action<long> recordMs)
    {
        TwitchHelixResponse<TwitchStreamItem>[] results = await Task.WhenAll(catTasks).ConfigureAwait(false);
        if (sw != null) recordMs(sw.ElapsedMilliseconds - startMs);
        return results;
    }

    private static List<TwitchEmotePickerItem> SortEmotesForUser(
        IReadOnlyList<TwitchEmotePickerItem> items,
        IReadOnlyDictionary<string, int> usage)
    {
        if (items == null || items.Count == 0) return [];
        return items
            .OrderByDescending(em => usage.TryGetValue(em.Name, out int c) ? c : 0)
            .ThenBy(em => em.Group switch
            {
                "Your Emotes" => 0,
                "Channel" => 1,
                "BTTV" => 2,
                "FFZ" => 3,
                "7TV" => 4,
                _ => 5
            })
            .ThenBy(em => em.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void SaveSetting(Action<AppSettings> mutate)
    {
        if (_settingsService.Current == null) return;
        mutate(_settingsService.Current);
        _settingsService.Save();
    }

    private void AppendChatMessage(TwitchChatMessage msg)
    {
        if (!msg.IsSystemNotice && HideBlockedUsersInChat && IsUserBlocked(msg.ChatterUserId))
        {
            return;
        }

        if (!msg.IsSystemNotice && !string.IsNullOrWhiteSpace(msg.ChatterUserLogin))
        {
            string login = msg.ChatterUserLogin;
            if (!ActiveChatterLogins.Any(l => string.Equals(l, login, StringComparison.OrdinalIgnoreCase)))
            {
                while (ActiveChatterLogins.Count >= MaxActiveChatters)
                {
                    ActiveChatterLogins.RemoveAt(0);
                }
                ActiveChatterLogins.Add(login);
            }
        }

        while (ChatMessages.Count >= MaxChatMessages)
        {
            ChatMessages.RemoveAt(0);
        }
        ChatMessages.Add(msg);
    }

    private void ApplyModerationEvent(TwitchChatModerationEvent evt)
    {
        switch (evt.Kind)
        {
            case TwitchChatModerationKind.MessageDeleted when !string.IsNullOrWhiteSpace(evt.MessageId):
                for (int i = ChatMessages.Count - 1; i >= 0; i--)
                {
                    TwitchChatMessage m = ChatMessages[i];
                    if (string.Equals(m.MessageId, evt.MessageId, StringComparison.Ordinal))
                    {
                        m.IsDeleted = true;
                        ChatMessageUpdated?.Invoke(this, m);
                        break;
                    }
                }
                break;

            case TwitchChatModerationKind.UserMessagesCleared when !string.IsNullOrWhiteSpace(evt.TargetUserId):
                foreach (TwitchChatMessage m in ChatMessages)
                {
                    if (string.Equals(m.ChatterUserId, evt.TargetUserId, StringComparison.Ordinal) && !m.IsDeleted)
                    {
                        m.IsDeleted = true;
                        ChatMessageUpdated?.Invoke(this, m);
                    }
                }
                break;

            case TwitchChatModerationKind.ChatCleared:
                ChatMessages.Clear();
                AppendSystemNotice("Chat was cleared by a moderator.");
                break;
        }
    }

    private void AppendSystemNotice(string notice)
    {
        if (string.IsNullOrWhiteSpace(notice)) return;
        AppendChatMessage(new TwitchChatMessage
        {
            MessageId = Guid.NewGuid().ToString("N"),
            ChatterUserName = "Twitch",
            RawText = notice,
            IsSystemNotice = true,
            Timestamp = DateTimeOffset.Now,
            Fragments = [new TwitchChatFragment { Kind = TwitchChatFragmentKind.Text, Text = notice }]
        });
    }

    private void Dispatch(Action action)
    {
        if (_dispatcher.HasThreadAccess) action();
        else _dispatcher.TryEnqueue(action);
    }

    private static void AppendCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        foreach (T item in items)
        {
            target.Add(item);
        }
    }
}
