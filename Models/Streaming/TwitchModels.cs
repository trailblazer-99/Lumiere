using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Models.Streaming;

public enum TwitchAuthState
{
    SignedOut = 0,
    AwaitingActivation = 1,
    SignedIn = 2,
    Error = 3
}

public enum TwitchChatConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Error = 4
}

public enum TwitchRouteKind
{
    Home = 0,
    Live = 1,
    Following = 2,
    Browse = 3,
    Category = 4,
    Search = 5,
    Channel = 6,
    Video = 7,
    Clip = 8,
    UnsupportedWebOnly = 9
}

public enum TwitchNativeViewKind
{
    Live = 0,
    Following = 1,
    Browse = 2,
    Search = 3,
    Category = 4,
    WatchChannel = 5,
    WatchVideo = 6,
    WatchClip = 7
}

public enum TwitchSearchSuggestionKind
{
    Recent = 0,
    Channel = 1,
    Category = 2
}

public enum TwitchClipTimeRange
{
    All = 0,
    Last24Hours = 1,
    Last7Days = 2,
    Last30Days = 3
}

public sealed record TwitchLanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record TwitchBadgeInfo(string ImageUrl, string Title);

public sealed record TwitchServiceMetrics(
    int CacheEntryCount,
    long CacheHits,
    long CacheMisses,
    DateTimeOffset? LastRefreshUtc,
    int? RateLimitRemaining = null,
    DateTimeOffset? RateLimitResetUtc = null);

public sealed class TwitchSearchSuggestion
{
    public TwitchSearchSuggestionKind Kind { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string ImageUrl { get; init; } = string.Empty;
    public bool IsLive { get; init; }
    public string? ChannelLogin { get; init; }
    public TwitchCategoryItem? CategoryItem { get; init; }

    public bool IsRecent => Kind == TwitchSearchSuggestionKind.Recent;
    public bool IsChannel => Kind == TwitchSearchSuggestionKind.Channel;
    public bool IsCategory => Kind == TwitchSearchSuggestionKind.Category;
    public bool HasImage => !string.IsNullOrWhiteSpace(ImageUrl);
    public string TypeBadgeText => Kind switch
    {
        TwitchSearchSuggestionKind.Channel => IsLive ? "LIVE" : "CHANNEL",
        TwitchSearchSuggestionKind.Category => "CATEGORY",
        _ => "RECENT"
    };

    public override string ToString() => Title;
}

public sealed class TwitchOfflineFollowedItem
{
    public string BroadcasterId { get; init; } = string.Empty;
    public string BroadcasterLogin { get; init; } = string.Empty;
    public string BroadcasterName { get; init; } = string.Empty;
    public string AvatarUrl { get; set; } = string.Empty;
    public bool HasAvatar => !string.IsNullOrWhiteSpace(AvatarUrl);
    public string MonogramInitials => string.IsNullOrWhiteSpace(BroadcasterName)
        ? "?"
        : BroadcasterName.Length >= 2 ? BroadcasterName[..2].ToUpperInvariant() : BroadcasterName[..1].ToUpperInvariant();
    public bool IsPinned { get; set; }
    public bool IsModerator { get; set; }
    public DateTimeOffset? FollowedAt { get; set; }
    public string Subtitle => IsPinned
        ? (IsModerator ? "Pinned · Mod · offline" : "Pinned · offline")
        : (IsModerator ? "Mod · offline" : "Offline · view VODs & clips");
}

public sealed record TwitchVodBookmark(
    string VideoId,
    string ChannelLogin,
    string Title,
    string ThumbnailUrl,
    int TimestampSeconds,
    DateTimeOffset SavedAtUtc)
{
    public string ResumeLabel => TimestampSeconds > 0
        ? $"Resume {TwitchUrlHelper.FormatDuration(TwitchUrlHelper.FormatTwitchTimestamp(TimestampSeconds))}"
        : "Saved VOD";
}

public sealed record TwitchRecentWatchEntry(
    string RouteKind,
    string TargetId,
    string ChannelLogin,
    string DisplayName,
    string Title,
    string CategoryName,
    string ThumbnailUrl,
    DateTimeOffset WatchedAtUtc)
{
    public bool IsChannel => string.Equals(RouteKind, nameof(TwitchRouteKind.Channel), StringComparison.OrdinalIgnoreCase);
    public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailUrl);
    public string MonogramInitials => string.IsNullOrWhiteSpace(DisplayName)
        ? "?"
        : DisplayName.Length >= 2 ? DisplayName[..2].ToUpperInvariant() : DisplayName[..1].ToUpperInvariant();
    public string Subtitle => !string.IsNullOrWhiteSpace(CategoryName)
        ? CategoryName
        : (IsChannel ? "Recently watched channel" : RouteKind);
}

public sealed record TwitchUserSubscriptionStatus(
    bool IsSubscribed,
    string Tier,
    bool IsGift,
    string GifterName)
{
    public string BadgeLabel
    {
        get
        {
            if (!IsSubscribed) return string.Empty;
            string tierLabel = Tier switch
            {
                "2000" => "T2",
                "3000" => "T3",
                _ => "T1"
            };
            return IsGift ? $"Gift Sub · {tierLabel}" : $"Sub · {tierLabel}";
        }
    }
}

public sealed class TwitchUserSubscriptionResponseItem
{
    [JsonPropertyName("broadcaster_id")]
    public string BroadcasterId { get; set; } = string.Empty;

    [JsonPropertyName("tier")]
    public string Tier { get; set; } = "1000";

    [JsonPropertyName("is_gift")]
    public bool IsGift { get; set; }

    [JsonPropertyName("gifter_name")]
    public string GifterName { get; set; } = string.Empty;
}

public sealed class TwitchModeratedChannelItem
{
    [JsonPropertyName("broadcaster_id")]
    public string BroadcasterId { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_login")]
    public string BroadcasterLogin { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_name")]
    public string BroadcasterName { get; set; } = string.Empty;
}

public sealed class TwitchBlockedUserItem
{
    [JsonPropertyName("user_id")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("user_login")]
    public string UserLogin { get; set; } = string.Empty;

    [JsonPropertyName("user_name")]
    public string UserName { get; set; } = string.Empty;
}

public sealed class TwitchHomeSnapshot
{
    public string UserId { get; set; } = string.Empty;
    public string LanguageCode { get; set; } = string.Empty;
    public DateTimeOffset SavedAtUtc { get; set; }
    public List<TwitchStreamItem> LiveStreams { get; set; } = [];
    public List<TwitchStreamItem> FollowedLiveStreams { get; set; } = [];
    public List<TwitchStreamItem> FavoriteCategoryStreams { get; set; } = [];
    public string FavoriteCategoriesHeaderText { get; set; } = string.Empty;
}

public sealed class TwitchLocalData
{
    public List<string> PinnedLogins { get; set; } = [];
    public List<TwitchVodBookmark> VodBookmarks { get; set; } = [];
    public List<TwitchRecentWatchEntry> RecentWatches { get; set; } = [];
    public List<string> MutedNotificationLogins { get; set; } = [];
    public Dictionary<string, bool> ChannelTheaterPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> EmoteUsageCounts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DateTimeOffset> EmbedUnavailableUntilUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public TwitchHomeSnapshot? HomeSnapshot { get; set; }
}

public enum TwitchMultiStreamMode
{
    Single = 0,
    TwoUp = 1,
    FourUp = 2
}

public static class TwitchMultiStreamLayoutMath
{
    public const double MinTileWidthDip = 400.0;
    public const double MinTileHeightDip = 300.0;
    public const double TileHeaderHeightDip = 30.0;
    public const double SplitGapDip = 6.0;

    public static bool CanUseTwoUp(double availableWidthDip, double availableHeightDip) =>
        availableWidthDip >= (MinTileWidthDip * 2.0) + SplitGapDip &&
        availableHeightDip >= MinTileHeightDip + TileHeaderHeightDip;

    public static bool CanUseFourUp(double availableWidthDip, double availableHeightDip) =>
        availableWidthDip >= (MinTileWidthDip * 2.0) + SplitGapDip &&
        availableHeightDip >= ((MinTileHeightDip + TileHeaderHeightDip) * 2.0) + SplitGapDip;
}

public sealed record TwitchRoute(
    TwitchRouteKind Kind,
    string? ChannelLogin = null,
    string? VideoId = null,
    string? ClipSlug = null,
    string? CategorySlugOrId = null,
    string? CategoryDisplayName = null,
    string? SearchQuery = null,
    int? TimestampSeconds = null,
    string? OriginalWebUrl = null,
    string? UnsupportedReason = null);

public sealed class TwitchDeviceCodeResponse
{
    [JsonPropertyName("device_code")]
    public string DeviceCode { get; set; } = string.Empty;

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }

    [JsonPropertyName("interval")]
    public int Interval { get; set; } = 5;

    [JsonPropertyName("user_code")]
    public string UserCode { get; set; } = string.Empty;

    [JsonPropertyName("verification_uri")]
    public string VerificationUri { get; set; } = "https://www.twitch.tv/activate";
}

public sealed class TwitchTokenResponse
{
    [JsonPropertyName("access_token")]
    public string AccessToken { get; set; } = string.Empty;

    [JsonPropertyName("refresh_token")]
    public string RefreshToken { get; set; } = string.Empty;

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }

    [JsonPropertyName("scope")]
    public List<string> Scope { get; set; } = [];

    [JsonPropertyName("token_type")]
    public string TokenType { get; set; } = "bearer";
}

public sealed class TwitchValidateTokenResponse
{
    [JsonPropertyName("client_id")]
    public string ClientId { get; set; } = string.Empty;

    [JsonPropertyName("login")]
    public string Login { get; set; } = string.Empty;

    [JsonPropertyName("user_id")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("scopes")]
    public List<string> Scopes { get; set; } = [];

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }
}

public sealed class TwitchTokenMetadata
{
    public string UserId { get; set; } = string.Empty;
    public string Login { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ProfileImageUrl { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public List<string> Scopes { get; set; } = [];
}

public sealed class TwitchPagination
{
    [JsonPropertyName("cursor")]
    public string? Cursor { get; set; }
}

public sealed class TwitchHelixResponse<T>
{
    [JsonPropertyName("data")]
    public List<T> Data { get; set; } = [];

    [JsonPropertyName("pagination")]
    public TwitchPagination? Pagination { get; set; }
}

public sealed class TwitchUserProfile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("login")]
    public string Login { get; set; } = string.Empty;

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("profile_image_url")]
    public string ProfileImageUrl { get; set; } = string.Empty;

    [JsonPropertyName("offline_image_url")]
    public string OfflineImageUrl { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_type")]
    public string BroadcasterType { get; set; } = string.Empty;
}

public sealed class TwitchStreamItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("user_id")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("user_login")]
    public string UserLogin { get; set; } = string.Empty;

    [JsonPropertyName("user_name")]
    public string UserName { get; set; } = string.Empty;

    [JsonPropertyName("game_id")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("game_name")]
    public string GameName { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("viewer_count")]
    public int ViewerCount { get; set; }

    [JsonPropertyName("started_at")]
    public DateTimeOffset? StartedAt { get; set; }

    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    [JsonPropertyName("thumbnail_url")]
    public string ThumbnailUrl { get; set; } = string.Empty;

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    private string _broadcasterAvatarUrl = string.Empty;
    public string BroadcasterAvatarUrl
    {
        get => _broadcasterAvatarUrl;
        set
        {
            if (string.Equals(_broadcasterAvatarUrl, value, StringComparison.Ordinal)) return;
            _broadcasterAvatarUrl = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasBroadcasterAvatar));
        }
    }

    public bool HasBroadcasterAvatar => !string.IsNullOrWhiteSpace(BroadcasterAvatarUrl);
    public string ResolvedThumbnailUrl => TwitchUrlHelper.ResolveThumbnailUrl(ThumbnailUrl, 480, 270);
    public string ViewerCountText => TwitchUrlHelper.FormatViewerCount(ViewerCount) + " viewers";
    public string DisplayGame => string.IsNullOrWhiteSpace(GameName) ? "Just Chatting" : GameName;
    public string UptimeText => TwitchUrlHelper.FormatUptime(StartedAt);
    public bool HasUptime => !string.IsNullOrEmpty(UptimeText);
    public string PrimaryTag => Tags.Count > 0 ? Tags[0] : string.Empty;
    public bool HasPrimaryTag => !string.IsNullOrWhiteSpace(PrimaryTag);
    private bool _isPinned;
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value) return;
            _isPinned = value;
            OnPropertyChanged();
        }
    }

    private bool _isModerator;
    public bool IsModerator
    {
        get => _isModerator;
        set
        {
            if (_isModerator == value) return;
            _isModerator = value;
            OnPropertyChanged();
        }
    }

    public DateTimeOffset? FollowedAt { get; set; }

    public string MonogramInitials => string.IsNullOrWhiteSpace(UserName)
        ? "?"
        : UserName.Length >= 2 ? UserName[..2].ToUpperInvariant() : UserName[..1].ToUpperInvariant();

    public void NotifyUptimeChanged()
    {
        OnPropertyChanged(nameof(UptimeText));
        OnPropertyChanged(nameof(HasUptime));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class TwitchFollowedChannel
{
    [JsonPropertyName("broadcaster_id")]
    public string BroadcasterId { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_login")]
    public string BroadcasterLogin { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_name")]
    public string BroadcasterName { get; set; } = string.Empty;

    [JsonPropertyName("followed_at")]
    public DateTimeOffset? FollowedAt { get; set; }
}

public sealed class TwitchChannelItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_login")]
    public string BroadcasterLogin { get; set; } = string.Empty;

    [JsonPropertyName("display_name")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("game_id")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("game_name")]
    public string GameName { get; set; } = string.Empty;

    [JsonPropertyName("is_live")]
    public bool IsLive { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("thumbnail_url")]
    public string ThumbnailUrl { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_language")]
    public string Language { get; set; } = string.Empty;

    public string ResolvedAvatarUrl => TwitchUrlHelper.ResolveThumbnailUrl(ThumbnailUrl, 150, 150);
    public string LiveBadgeText => IsLive ? "LIVE" : "OFFLINE";
}

public sealed class TwitchChannelInfo
{
    [JsonPropertyName("broadcaster_id")]
    public string BroadcasterId { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_login")]
    public string BroadcasterLogin { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_name")]
    public string BroadcasterName { get; set; } = string.Empty;

    [JsonPropertyName("game_name")]
    public string GameName { get; set; } = string.Empty;

    [JsonPropertyName("game_id")]
    public string GameId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;
}

public sealed class TwitchCategoryItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("box_art_url")]
    public string BoxArtUrl { get; set; } = string.Empty;

    public string ResolvedBoxArtUrl => TwitchUrlHelper.ResolveThumbnailUrl(BoxArtUrl, 285, 380);
}

public sealed class TwitchVideoItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("user_id")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("user_login")]
    public string UserLogin { get; set; } = string.Empty;

    [JsonPropertyName("user_name")]
    public string UserName { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("thumbnail_url")]
    public string ThumbnailUrl { get; set; } = string.Empty;

    [JsonPropertyName("view_count")]
    public int ViewCount { get; set; }

    [JsonPropertyName("duration")]
    public string Duration { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    public string ResolvedThumbnailUrl => TwitchUrlHelper.ResolveThumbnailUrl(ThumbnailUrl, 640, 360);
    public string DurationText => TwitchUrlHelper.FormatDuration(Duration);
    public string ViewsText => TwitchUrlHelper.FormatViewerCount(ViewCount) + " views";
}

public sealed class TwitchClipItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("embed_url")]
    public string EmbedUrl { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_id")]
    public string BroadcasterId { get; set; } = string.Empty;

    [JsonPropertyName("broadcaster_name")]
    public string BroadcasterName { get; set; } = string.Empty;

    [JsonPropertyName("creator_name")]
    public string CreatorName { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("view_count")]
    public int ViewCount { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; set; }

    [JsonPropertyName("thumbnail_url")]
    public string ThumbnailUrl { get; set; } = string.Empty;

    [JsonPropertyName("duration")]
    public double Duration { get; set; }

    public string DurationText => $"{Math.Max(0, (int)Math.Round(Duration))}s";
    public string ViewsText => TwitchUrlHelper.FormatViewerCount(ViewCount) + " views";
}

public sealed class TwitchEmoteResponse
{
    [JsonPropertyName("data")]
    public List<TwitchEmoteAsset> Data { get; set; } = [];

    [JsonPropertyName("template")]
    public string Template { get; set; } = "https://static-cdn.jtvnw.net/emoticons/v2/{{id}}/{{format}}/{{theme_mode}}/{{scale}}";
}

public sealed class TwitchEmoteAsset
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("format")]
    public List<string> Format { get; set; } = [];

    [JsonPropertyName("scale")]
    public List<string> Scale { get; set; } = [];

    [JsonPropertyName("theme_mode")]
    public List<string> ThemeMode { get; set; } = [];
}

public sealed class TwitchBadgeSet
{
    [JsonPropertyName("set_id")]
    public string SetId { get; set; } = string.Empty;

    [JsonPropertyName("versions")]
    public List<TwitchBadgeVersion> Versions { get; set; } = [];
}

public sealed class TwitchBadgeVersion
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("image_url_1x")]
    public string ImageUrl1x { get; set; } = string.Empty;

    [JsonPropertyName("image_url_2x")]
    public string ImageUrl2x { get; set; } = string.Empty;

    [JsonPropertyName("image_url_4x")]
    public string ImageUrl4x { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;
}

public sealed class TwitchChatBadgeRef
{
    public string SetId { get; set; } = string.Empty;
    public string VersionId { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

public enum TwitchChatFragmentKind
{
    Text = 0,
    Emote = 1,
    Mention = 2,
    Cheermote = 3,
    Link = 4
}

public enum TwitchChatModerationKind
{
    MessageDeleted = 0,
    ChatCleared = 1,
    UserMessagesCleared = 2
}

public sealed record TwitchChatModerationEvent(
    TwitchChatModerationKind Kind,
    string? MessageId = null,
    string? TargetUserId = null);

public sealed record TwitchEmotePickerItem(
    string Id,
    string Name,
    string ImageUrl,
    string Group);

public sealed record TwitchEmoteListResult(
    IReadOnlyList<TwitchEmotePickerItem> Items,
    bool RequiresReauth);

public sealed class TwitchChatRoomSettings
{
    [JsonPropertyName("slow_mode")]
    public bool SlowMode { get; set; }

    [JsonPropertyName("slow_mode_wait_time")]
    public int? SlowModeWaitTime { get; set; }

    [JsonPropertyName("subscriber_mode")]
    public bool SubscriberMode { get; set; }

    [JsonPropertyName("follower_mode")]
    public bool FollowerMode { get; set; }

    [JsonPropertyName("follower_mode_duration")]
    public int? FollowerModeDuration { get; set; }

    [JsonPropertyName("emote_mode")]
    public bool EmoteMode { get; set; }

    [JsonPropertyName("unique_chat_mode")]
    public bool UniqueChatMode { get; set; }

    public List<string> ToBadgeLabels()
    {
        var labels = new List<string>();
        if (SlowMode)
        {
            labels.Add(SlowModeWaitTime is > 0 ? $"Slow {SlowModeWaitTime}s" : "Slow");
        }
        if (SubscriberMode)
        {
            labels.Add("Sub-only");
        }
        if (FollowerMode)
        {
            labels.Add(FollowerModeDuration is > 0 ? $"Follow {FollowerModeDuration}m" : "Follow-only");
        }
        if (EmoteMode)
        {
            labels.Add("Emote-only");
        }
        if (UniqueChatMode)
        {
            labels.Add("Unique");
        }
        return labels;
    }
}

public sealed class TwitchChatFragment
{
    public TwitchChatFragmentKind Kind { get; set; } = TwitchChatFragmentKind.Text;
    public string Text { get; set; } = string.Empty;
    public string? EmoteId { get; set; }
    public string? EmoteImageUrl { get; set; }
}

public sealed class TwitchChatMessage
{
    public string MessageId { get; set; } = string.Empty;
    public string ChatterUserId { get; set; } = string.Empty;
    public string ChatterUserLogin { get; set; } = string.Empty;
    public string ChatterUserName { get; set; } = string.Empty;
    public string RawText { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#9146FF";
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public bool IsSystemNotice { get; set; }
    public bool IsNotification { get; set; }
    public string? NotificationCategory { get; set; }
    public string? SystemTitle { get; set; }
    public string? AccentColorHex { get; set; }
    public bool IsDeleted { get; set; }
    public string? ReplyParentMessageId { get; set; }
    public string? ReplyParentUserName { get; set; }
    public string? ReplyParentText { get; set; }
    public bool HasReplyParent => !string.IsNullOrWhiteSpace(ReplyParentMessageId) && !string.IsNullOrWhiteSpace(ReplyParentUserName);
    public List<TwitchChatBadgeRef> Badges { get; set; } = [];
    public List<TwitchChatFragment> Fragments { get; set; } = [];

    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm");
}

public sealed class TwitchSendChatResponse
{
    [JsonPropertyName("message_id")]
    public string MessageId { get; set; } = string.Empty;

    [JsonPropertyName("is_sent")]
    public bool IsSent { get; set; }

    [JsonPropertyName("drop_reason")]
    public TwitchSendChatDropReason? DropReason { get; set; }
}

public sealed class TwitchSendChatDropReason
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}
