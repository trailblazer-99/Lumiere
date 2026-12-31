using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LumiereMediaPlayer.Models.Streaming;

public enum YouTubeAuthState
{
    SignedOut = 0,
    Authorizing = 1,
    SignedIn = 2,
    Error = 3
}

public enum YouTubeDataTier
{
    ProxySignedOut = 0,
    UserApiKey = 1,
    OAuthReadOnly = 2,
    OAuthWriteEnabled = 3
}

public enum YouTubeRouteKind
{
    Home = 0,
    Watch = 1,
    Short = 2,
    Channel = 3,
    Handle = 4,
    Playlist = 5,
    Search = 6,
    Subscriptions = 7,
    Library = 8,
    Settings = 9,
    ExternalWeb = 10
}

public enum YouTubeNativeViewKind
{
    Home = 0,
    Shorts = 1,
    Subscriptions = 2,
    You = 3,
    Search = 4,
    Channel = 5,
    Watch = 6,
    Playlist = 7,
    Settings = 8
}

public enum YouTubeChannelTab
{
    Videos = 0,
    Shorts = 1,
    Live = 2,
    Playlists = 3,
    About = 4
}

public enum YouTubeSearchOrder
{
    Relevance = 0,
    Date = 1,
    ViewCount = 2,
    Rating = 3
}

public enum YouTubeSearchType
{
    Video = 0,
    Channel = 1,
    Playlist = 2
}

public enum YouTubeSearchDuration
{
    Any = 0,
    Short = 1,
    Medium = 2,
    Long = 3
}

public enum YouTubeSearchUploadDate
{
    Any = 0,
    Today = 1,
    ThisWeek = 2,
    ThisMonth = 3,
    ThisYear = 4
}

public sealed record YouTubeRoute(
    YouTubeRouteKind Kind,
    string? VideoId = null,
    string? PlaylistId = null,
    string? ChannelId = null,
    string? Handle = null,
    string? SearchQuery = null,
    int StartSeconds = 0,
    string OriginalWebUrl = "https://www.youtube.com",
    string? UnsupportedReason = null);

public sealed record YouTubeSearchFilter(
    YouTubeSearchType Type = YouTubeSearchType.Video,
    YouTubeSearchOrder Order = YouTubeSearchOrder.Relevance,
    YouTubeSearchDuration Duration = YouTubeSearchDuration.Any,
    YouTubeSearchUploadDate UploadDate = YouTubeSearchUploadDate.Any,
    bool LiveOnly = false,
    bool HighDefinitionOnly = false,
    bool CaptionsOnly = false);

public sealed record YouTubeCategoryItem(string Id, string Title);

public sealed record YouTubeChapterItem(int StartSeconds, string Title, string FormattedTime);

public sealed record YouTubeRegionOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class YouTubeUserProfile
{
    public string ChannelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Handle { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public long SubscriberCount { get; set; }
}

public sealed class YouTubeTokenMetadata
{
    public string ClientId { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; set; } = DateTimeOffset.MinValue;
    public List<string> Scopes { get; set; } = [];
    public YouTubeUserProfile? CachedProfile { get; set; }
}

public sealed class YouTubeOAuthClientConfig
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
}

public sealed class YouTubeVideoItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelTitle { get; set; } = string.Empty;
    public string ChannelAvatarUrl { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public string CategoryId { get; set; } = string.Empty;
    public string DurationIso { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public string DurationText { get; set; } = string.Empty;
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public string PublishedRelativeText { get; set; } = string.Empty;
    public long ViewCount { get; set; }
    public long ConcurrentViewers { get; set; }
    public long LikeCount { get; set; }
    public long CommentCount { get; set; }
    public string ViewsText { get; set; } = string.Empty;
    public string MetaLine { get; set; } = string.Empty;
    public bool IsLive { get; set; }
    public bool IsUpcoming { get; set; }
    public bool IsShort { get; set; }
    public bool IsEmbeddable { get; set; } = true;
    public string ActiveLiveChatId { get; set; } = string.Empty;
    public double ResumeProgress { get; set; }
    public int ResumeSeconds { get; set; }
    public string? PlaylistItemId { get; set; }
    public string? PlaylistId { get; set; }
    public bool ShowProgressBar => ResumeProgress > 0.01 && ResumeProgress < 0.99 && !IsLive;
    public bool ShowDurationBadge => !IsLive && !string.IsNullOrWhiteSpace(DurationText);
    public bool HasPlaylistItemId => !string.IsNullOrWhiteSpace(PlaylistItemId);
    public string WatchUrl => $"https://www.youtube.com/watch?v={Id}";
}

public sealed class YouTubeChannelItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Handle { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public string BannerUrl { get; set; } = string.Empty;
    public string UploadsPlaylistId { get; set; } = string.Empty;
    public long SubscriberCount { get; set; }
    public long VideoCount { get; set; }
    public long ViewCount { get; set; }
    public bool HiddenSubscriberCount { get; set; }
    public string SubscriberCountText { get; set; } = string.Empty;
    public string VideoCountText { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public bool IsSubscribed { get; set; }
    public bool IsLive { get; set; }
    public string LiveVideoId { get; set; } = string.Empty;
    public string ChannelUrl => $"https://www.youtube.com/channel/{Id}";
}

public sealed class YouTubePlaylistItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelTitle { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public string PrivacyStatus { get; set; } = string.Empty;
    public string ItemCountText => $"{ItemCount} {(ItemCount == 1 ? "video" : "videos")}";
    public string PlaylistUrl => $"https://www.youtube.com/playlist?list={Id}";
}

public sealed class YouTubeSearchResultItem
{
    public YouTubeSearchType Kind { get; set; }
    public YouTubeVideoItem? Video { get; set; }
    public YouTubeChannelItem? Channel { get; set; }
    public YouTubePlaylistItem? Playlist { get; set; }
    public bool IsVideo => Kind == YouTubeSearchType.Video && Video != null;
    public bool IsChannel => Kind == YouTubeSearchType.Channel && Channel != null;
    public bool IsPlaylist => Kind == YouTubeSearchType.Playlist && Playlist != null;
    public string VideoThumbnailUrl => Video?.ThumbnailUrl ?? string.Empty;
    public string VideoTitle => Video?.Title ?? string.Empty;
    public string VideoChannelTitle => Video?.ChannelTitle ?? string.Empty;
    public string VideoMetaLine => Video?.MetaLine ?? string.Empty;
    public string VideoDescription => Video?.Description ?? string.Empty;
    public string ChannelAvatarUrl => Channel?.AvatarUrl ?? string.Empty;
    public string ChannelTitle => Channel?.Title ?? string.Empty;
    public string ChannelHandle => Channel?.Handle ?? string.Empty;
    public string ChannelDescription => Channel?.Description ?? string.Empty;
    public string PlaylistThumbnailUrl => Playlist?.ThumbnailUrl ?? string.Empty;
    public string PlaylistTitle => Playlist?.Title ?? string.Empty;
    public string PlaylistChannelTitle => Playlist?.ChannelTitle ?? string.Empty;
    public string PlaylistItemCountText => Playlist?.ItemCountText ?? string.Empty;
}

public sealed class YouTubeCommentItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isExpanded;
    private List<YouTubeCommentItem> _replies = [];

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = string.Empty;
    public string ThreadId { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string AuthorAvatarUrl { get; set; } = string.Empty;
    public string AuthorChannelId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public long LikeCount { get; set; }
    public string LikeCountText { get; set; } = string.Empty;
    public int TotalReplyCount { get; set; }
    public DateTimeOffset? PublishedAtUtc { get; set; }
    public string PublishedRelativeText { get; set; } = string.Empty;
    public bool IsReply { get; set; }
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }
    public List<YouTubeCommentItem> Replies
    {
        get => _replies;
        set
        {
            _replies = value ?? [];
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Replies)));
        }
    }
    public bool HasReplies => TotalReplyCount > 0;
    public string RepliesLabel => TotalReplyCount == 1 ? "1 reply" : $"{TotalReplyCount} replies";
}

public sealed class YouTubeLiveChatMessage
{
    public string Id { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string AuthorAvatarUrl { get; set; } = string.Empty;
    public string AuthorChannelId { get; set; } = string.Empty;
    public string MessageText { get; set; } = string.Empty;
    public string TimestampText { get; set; } = string.Empty;
    public bool IsChatOwner { get; set; }
    public bool IsChatModerator { get; set; }
    public bool IsChatSponsor { get; set; }
    public bool IsVerified { get; set; }
    public bool IsSuperChat { get; set; }
    public string SuperChatAmount { get; set; } = string.Empty;
    public string BadgeText => IsChatOwner ? "OWNER" : IsChatModerator ? "MOD" : IsChatSponsor ? "MEMBER" : string.Empty;
    public Microsoft.UI.Xaml.Visibility VerifiedVisibility => IsVerified ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility SuperChatVisibility => IsSuperChat && !string.IsNullOrWhiteSpace(SuperChatAmount) ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Thickness SuperChatBorderThickness => IsSuperChat ? new Microsoft.UI.Xaml.Thickness(3, 0, 0, 0) : new Microsoft.UI.Xaml.Thickness(0);
}

public sealed record YouTubePagedResult<T>(IReadOnlyList<T> Items, string? NextPageToken = null, int TotalResults = 0);

public sealed record YouTubeQuotaSnapshot(
    string PacificDateKey,
    int DefaultUnitsUsed,
    int DefaultUnitsLimit,
    int SearchCallsUsed,
    int SearchCallsLimit)
{
    public int DefaultUnitsRemaining => Math.Max(0, DefaultUnitsLimit - DefaultUnitsUsed);
    public int SearchCallsRemaining => Math.Max(0, SearchCallsLimit - SearchCallsUsed);
    public double DefaultUsageRatio => DefaultUnitsLimit > 0 ? Math.Clamp((double)DefaultUnitsUsed / DefaultUnitsLimit, 0.0, 1.0) : 0.0;
    public double SearchUsageRatio => SearchCallsLimit > 0 ? Math.Clamp((double)SearchCallsUsed / SearchCallsLimit, 0.0, 1.0) : 0.0;
    public string SummaryText => $"API: {DefaultUnitsUsed:N0}/{DefaultUnitsLimit:N0} · Search: {SearchCallsUsed}/{SearchCallsLimit}";
}

public sealed class YouTubeQuotaLedger
{
    public string PacificDateKey { get; set; } = string.Empty;
    public int DefaultUnitsUsed { get; set; }
    public int SearchCallsUsed { get; set; }
}

public sealed class YouTubeWatchHistoryEntry
{
    public string VideoId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelTitle { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public int ResumeSeconds { get; set; }
    public int DurationSeconds { get; set; }
    public DateTimeOffset WatchedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool IsShort { get; set; }
    public double ResumeProgress => DurationSeconds > 0 && ResumeSeconds > 0 ? Math.Clamp((double)ResumeSeconds / DurationSeconds, 0.0, 1.0) : 0.0;
    public bool ShowProgressBar => ResumeProgress > 0.01 && ResumeProgress < 0.99;
}

public sealed class YouTubeHomeSnapshot
{
    public string RegionCode { get; set; } = "US";
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<YouTubeVideoItem> HomeVideos { get; set; } = [];
    public List<YouTubeChannelItem> SubscribedChannels { get; set; } = [];
    public List<YouTubeVideoItem> SubscriptionVideos { get; set; } = [];
}

public sealed class YouTubeLocalData
{
    public List<YouTubeWatchHistoryEntry> History { get; set; } = [];
    public List<YouTubeVideoItem> LocalWatchLater { get; set; } = [];
    public List<string> HiddenVideoIds { get; set; } = [];
    public List<string> PinnedChannelIds { get; set; } = [];
    public List<string> RecentSearches { get; set; } = [];
    public YouTubeQuotaLedger Quota { get; set; } = new();
    public YouTubeHomeSnapshot? HomeSnapshot { get; set; }
    public Dictionary<string, DateTimeOffset> EmbedUnavailableUntilUtc { get; set; } = [];
}

public sealed class YouTubeSearchSuggestion
{
    public string Label { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Query { get; set; } = string.Empty;
    public string? ChannelId { get; set; }
    public string? AvatarUrl { get; set; }
    public bool IsChannel => !string.IsNullOrWhiteSpace(ChannelId);
}

public sealed class YouTubeApiErrorInfo
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
