using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public interface ITwitchService
{
    event EventHandler<string>? RateLimitNotice;

    Task<TwitchUserProfile?> GetCurrentUserAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TwitchUserProfile>> GetUsersByIdsAsync(IEnumerable<string> userIds, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchStreamItem>> GetFollowedLiveStreamsAsync(string userId, string? cursor = null, int first = 40, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchFollowedChannel>> GetFollowedChannelsAsync(string userId, string? cursor = null, int first = 50, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchStreamItem>> GetTopLiveStreamsAsync(string? gameId = null, string? cursor = null, int first = 40, string? language = null, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchCategoryItem>> GetTopCategoriesAsync(string? cursor = null, int first = 40, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchChannelItem>> SearchChannelsAsync(string query, bool liveOnly = false, string? cursor = null, int first = 30, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchCategoryItem>> SearchCategoriesAsync(string query, string? cursor = null, int first = 20, CancellationToken cancellationToken = default);
    Task<TwitchUserProfile?> GetUserByLoginAsync(string login, CancellationToken cancellationToken = default);
    Task<TwitchChannelInfo?> GetChannelInfoAsync(string broadcasterId, CancellationToken cancellationToken = default);
    Task<TwitchStreamItem?> GetLiveStreamByLoginAsync(string login, CancellationToken cancellationToken = default);
    Task<TwitchCategoryItem?> GetCategoryByNameAsync(string name, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchVideoItem>> GetVideosAsync(string userId, string type = "archive", string? cursor = null, int first = 20, CancellationToken cancellationToken = default);
    Task<TwitchHelixResponse<TwitchVideoItem>> GetVideosFilteredAsync(string userId, string type = "archive", string sort = "time", string period = "all", string? cursor = null, int first = 20, CancellationToken cancellationToken = default)
        => GetVideosAsync(userId, type, cursor, first, cancellationToken);
    Task<TwitchHelixResponse<TwitchClipItem>> GetClipsAsync(string? broadcasterId = null, string? gameId = null, string? cursor = null, int first = 20, DateTimeOffset? startedAt = null, DateTimeOffset? endedAt = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, TwitchBadgeInfo>> GetBadgeMapAsync(string? broadcasterId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetEmoteMapAsync(string? broadcasterId = null, bool isDarkTheme = true, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, string>> GetCheermoteMapAsync(string? broadcasterId = null, bool isDarkTheme = true, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    Task<TwitchEmoteListResult> GetUserEmotesAsync(string userId, string? broadcasterId = null, bool isDarkTheme = true, CancellationToken cancellationToken = default);
    Task<TwitchChatRoomSettings?> GetChatSettingsAsync(string broadcasterId, CancellationToken cancellationToken = default);
    Task<(TwitchUserSubscriptionStatus? Status, bool RequiresReauth)> GetUserSubscriptionStatusAsync(string broadcasterId, string userId, CancellationToken cancellationToken = default);
    Task<(HashSet<string> BroadcasterIds, bool RequiresReauth)> GetModeratedChannelsAsync(string userId, CancellationToken cancellationToken = default);
    Task<(HashSet<string> BlockedUserIds, bool RequiresReauth)> GetBlockedUsersAsync(string userId, CancellationToken cancellationToken = default);
    TwitchServiceMetrics GetMetrics();
    void ClearCaches();
}
