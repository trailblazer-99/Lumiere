using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public interface IYouTubeTokenStore
{
    (string AccessToken, string RefreshToken, string MetadataJson) Load();
    void Save(string accessToken, string refreshToken, string metadataJson);
    void Clear();
}

public interface IYouTubeQuotaTracker
{
    YouTubeQuotaSnapshot GetSnapshot();
    void RecordDefaultUnits(int units);
    void RecordSearchCall();
    bool CanPerformSearch();
    void ResetForSignOutOrWipe();
}

public interface IYouTubeLocalStore
{
    IReadOnlyList<YouTubeWatchHistoryEntry> GetHistory();
    void RecordWatchProgress(YouTubeVideoItem video, int positionSeconds);
    int GetResumeSeconds(string? videoId);
    void ClearHistory();

    IReadOnlyList<YouTubeVideoItem> GetLocalWatchLater();
    bool IsInLocalWatchLater(string? videoId);
    bool ToggleLocalWatchLater(YouTubeVideoItem video);

    IReadOnlyCollection<string> GetHiddenVideoIds();
    void HideVideo(string videoId);
    void ClearHiddenVideos();

    IReadOnlyCollection<string> GetPinnedChannelIds();
    bool IsChannelPinned(string? channelId);
    bool ToggleChannelPin(string channelId);

    IReadOnlyList<string> GetRecentSearches();
    void AddRecentSearch(string query);
    void ClearRecentSearches();

    YouTubeQuotaLedger GetQuotaLedger();
    void SaveQuotaLedger(YouTubeQuotaLedger ledger);

    YouTubeHomeSnapshot? GetHomeSnapshot(string regionCode, TimeSpan maxAge);
    void SaveHomeSnapshot(YouTubeHomeSnapshot snapshot);
    void ClearHomeSnapshot();

    DateTimeOffset? GetEmbedUnavailableUntil(string baseUrl);
    void SetEmbedUnavailableUntil(string baseUrl, DateTimeOffset? untilUtc);

    void WipeAllData();
}

public interface IYouTubeAuthService
{
    event EventHandler<YouTubeAuthState>? AuthStateChanged;

    YouTubeAuthState AuthState { get; }
    YouTubeUserProfile? CurrentUser { get; }
    bool IsSignedIn { get; }
    bool HasOAuthClientConfigured { get; }
    bool HasUserApiKey { get; }
    bool HasWriteScope { get; }
    string LastError { get; }
    IReadOnlyCollection<string> GrantedScopes { get; }

    string GetEffectiveClientId();
    string GetUserApiKey();
    void SaveUserApiKey(string apiKey);
    void SaveOAuthCredentials(string clientId, string clientSecret);
    YouTubeOAuthClientConfig? ParseClientSecretsJson(string json);
    void ClearCredentials();

    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<bool> SignInWithLoopbackPkceAsync(bool requestWriteScope, CancellationToken cancellationToken = default);
    Task<string?> GetValidAccessTokenAsync(CancellationToken cancellationToken = default);
    Task<string?> ForceRefreshAccessTokenAsync(CancellationToken cancellationToken = default) => GetValidAccessTokenAsync(cancellationToken);
    Task RevokeAndSignOutAsync(CancellationToken cancellationToken = default);
}

public interface IYouTubeService
{
    YouTubeDataTier CurrentDataTier { get; }
    IYouTubeQuotaTracker QuotaTracker { get; }

    Task<IReadOnlyList<YouTubeCategoryItem>> GetVideoCategoriesAsync(string regionCode, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeVideoItem>> GetPopularVideosAsync(string regionCode, string? categoryId = null, string? pageToken = null, int maxResults = 24, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeSearchResultItem>> SearchAsync(string query, YouTubeSearchFilter filter, string regionCode, string? pageToken = null, int maxResults = 20, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<YouTubeVideoItem>> GetVideosByIdsAsync(IEnumerable<string> videoIds, CancellationToken cancellationToken = default);
    Task<YouTubeVideoItem?> GetVideoDetailsAsync(string videoId, CancellationToken cancellationToken = default);
    Task<YouTubeChannelItem?> GetChannelAsync(string? channelId, string? handle = null, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeVideoItem>> GetChannelVideosAsync(string channelId, YouTubeChannelTab tab, string? pageToken = null, int maxResults = 24, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubePlaylistItem>> GetChannelPlaylistsAsync(string channelId, string? pageToken = null, int maxResults = 24, CancellationToken cancellationToken = default);
    Task<YouTubePlaylistItem?> GetPlaylistMetadataAsync(string playlistId, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeVideoItem>> GetPlaylistVideosAsync(string playlistId, string? pageToken = null, int maxResults = 30, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeChannelItem>> GetMySubscriptionsAsync(string? pageToken = null, int maxResults = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<YouTubeVideoItem>> GetSubscriptionsFeedAsync(IReadOnlyList<YouTubeChannelItem> channels, int channelCap, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubePlaylistItem>> GetMyPlaylistsAsync(string? pageToken = null, int maxResults = 24, CancellationToken cancellationToken = default);
    Task<YouTubePagedResult<YouTubeCommentItem>> GetCommentThreadsAsync(string videoId, bool newestFirst = false, string? pageToken = null, int maxResults = 20, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<YouTubeCommentItem>> GetCommentRepliesAsync(string parentCommentId, int maxResults = 20, CancellationToken cancellationToken = default);
    Task<string?> GetMyVideoRatingAsync(string videoId, CancellationToken cancellationToken = default);
    Task<bool> RateVideoAsync(string videoId, string rating, CancellationToken cancellationToken = default);
    Task<string?> SubscribeToChannelAsync(string channelId, CancellationToken cancellationToken = default);
    Task<bool> UnsubscribeAsync(string subscriptionId, CancellationToken cancellationToken = default);
    Task<bool> AddVideoToPlaylistAsync(string playlistId, string videoId, CancellationToken cancellationToken = default);
    Task<bool> RemovePlaylistItemAsync(string playlistItemId, CancellationToken cancellationToken = default);
    Task<YouTubeCommentItem?> PostCommentAsync(string videoId, string text, CancellationToken cancellationToken = default);
    void ClearMemoryCache();
}

public interface IYouTubeLiveChatService
{
    event EventHandler<IReadOnlyList<YouTubeLiveChatMessage>>? MessagesReceived;
    event EventHandler<string>? StatusChanged;

    bool IsConnected { get; }
    Task StartAsync(string liveChatId, CancellationToken cancellationToken = default);
    Task StopAsync();
    Task<bool> SendMessageAsync(string liveChatId, string text, CancellationToken cancellationToken = default);
}
