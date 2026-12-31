using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public sealed class TwitchService : ITwitchService
{
    private const string HelixBase = "https://api.twitch.tv/helix";
    private const int MaxCacheEntries = 256;
    private const int PrunedCacheTarget = 192;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly string[] CheermoteFormats = ["animated", "static"];

    private sealed record CacheEntry(object Value, DateTimeOffset ExpiresAtUtc);

    private readonly HttpClient _httpClient;
    private readonly ITwitchAuthService _authService;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<object?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable _trimToken;
    private long _cacheHits;
    private long _cacheMisses;
    private long _lastRefreshTicks;
    private int _rateLimitRemaining = -1;
    private long _rateLimitResetTicks;
    private long _lastRateLimitNoticeTicks;

    public event EventHandler<string>? RateLimitNotice;

    public TwitchService(IHttpClientFactory httpClientFactory, ITwitchAuthService authService)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereTwitchApi");
        _authService = authService;
        _trimToken = MemoryTrimHelper.RegisterTrimAction("TwitchService.Cache", OnMemoryTrim);
    }

    private void OnMemoryTrim(MemoryTrimTier tier)
    {
        if (tier >= MemoryTrimTier.Deep)
        {
            _cache.Clear();
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var kv in _cache)
        {
            if (kv.Value.ExpiresAtUtc <= now || (tier == MemoryTrimTier.Normal && (kv.Value.ExpiresAtUtc - now) > TimeSpan.FromMinutes(15)))
            {
                _cache.TryRemove(kv.Key, out _);
            }
        }
    }

    public int CacheEntryCount => _cache.Count;

    public TwitchServiceMetrics GetMetrics()
    {
        long ticks = Interlocked.Read(ref _lastRefreshTicks);
        int rem = Volatile.Read(ref _rateLimitRemaining);
        long resetTicks = Interlocked.Read(ref _rateLimitResetTicks);
        return new TwitchServiceMetrics(
            _cache.Count,
            Interlocked.Read(ref _cacheHits),
            Interlocked.Read(ref _cacheMisses),
            ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null,
            rem >= 0 ? rem : null,
            resetTicks > 0 ? new DateTimeOffset(resetTicks, TimeSpan.Zero) : null);
    }

    public void ClearCaches()
    {
        _cache.Clear();
    }

    public async Task<IReadOnlyList<TwitchUserProfile>> GetUsersByIdsAsync(
        IEnumerable<string> userIds,
        CancellationToken cancellationToken = default)
    {
        if (userIds == null)
        {
            return [];
        }

        List<string> distinct = userIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (distinct.Count == 0)
        {
            return [];
        }

        var results = new List<TwitchUserProfile>(distinct.Count);
        foreach (string[] batch in distinct.Chunk(100))
        {
            string query = string.Join("&", batch.Select(id => $"id={Uri.EscapeDataString(id)}"));
            string url = $"{HelixBase}/users?{query}";
            var resp = await GetHelixAsync<TwitchHelixResponse<TwitchUserProfile>>(url, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
            if (resp?.Data != null)
            {
                results.AddRange(resp.Data);
            }
        }

        return results;
    }

    public async Task<TwitchUserProfile?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchUserProfile>>(
            $"{HelixBase}/users",
            TimeSpan.FromMinutes(10),
            cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<TwitchHelixResponse<TwitchStreamItem>> GetFollowedLiveStreamsAsync(
        string userId,
        string? cursor = null,
        int first = 40,
        CancellationToken cancellationToken = default)
    {
        string url = $"{HelixBase}/streams/followed?user_id={Uri.EscapeDataString(userId)}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchStreamItem>>(url, TimeSpan.FromSeconds(45), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchStreamItem>();
    }

    public async Task<TwitchHelixResponse<TwitchFollowedChannel>> GetFollowedChannelsAsync(
        string userId,
        string? cursor = null,
        int first = 50,
        CancellationToken cancellationToken = default)
    {
        string url = $"{HelixBase}/channels/followed?user_id={Uri.EscapeDataString(userId)}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchFollowedChannel>>(url, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchFollowedChannel>();
    }

    public async Task<TwitchHelixResponse<TwitchStreamItem>> GetTopLiveStreamsAsync(
        string? gameId = null,
        string? cursor = null,
        int first = 40,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        string url = $"{HelixBase}/streams?first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            url += $"&game_id={Uri.EscapeDataString(gameId)}";
        }
        if (!string.IsNullOrWhiteSpace(language))
        {
            url += $"&language={Uri.EscapeDataString(language.Trim())}";
        }
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchStreamItem>>(url, TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchStreamItem>();
    }

    public async Task<TwitchHelixResponse<TwitchCategoryItem>> GetTopCategoriesAsync(
        string? cursor = null,
        int first = 40,
        CancellationToken cancellationToken = default)
    {
        string url = $"{HelixBase}/games/top?first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchCategoryItem>>(url, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchCategoryItem>();
    }

    public async Task<TwitchHelixResponse<TwitchChannelItem>> SearchChannelsAsync(
        string query,
        bool liveOnly = false,
        string? cursor = null,
        int first = 30,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new TwitchHelixResponse<TwitchChannelItem>();
        }

        string url = $"{HelixBase}/search/channels?query={Uri.EscapeDataString(query.Trim())}&live_only={(liveOnly ? "true" : "false")}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchChannelItem>>(url, TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchChannelItem>();
    }

    public async Task<TwitchHelixResponse<TwitchCategoryItem>> SearchCategoriesAsync(
        string query,
        string? cursor = null,
        int first = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new TwitchHelixResponse<TwitchCategoryItem>();
        }

        string url = $"{HelixBase}/search/categories?query={Uri.EscapeDataString(query.Trim())}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchCategoryItem>>(url, TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchCategoryItem>();
    }

    public async Task<TwitchUserProfile?> GetUserByLoginAsync(string login, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(login))
        {
            return null;
        }

        string url = $"{HelixBase}/users?login={Uri.EscapeDataString(login.Trim().ToLowerInvariant())}";
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchUserProfile>>(url, TimeSpan.FromMinutes(10), cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<TwitchChannelInfo?> GetChannelInfoAsync(string broadcasterId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId))
        {
            return null;
        }

        string url = $"{HelixBase}/channels?broadcaster_id={Uri.EscapeDataString(broadcasterId)}";
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchChannelInfo>>(url, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<TwitchStreamItem?> GetLiveStreamByLoginAsync(string login, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(login))
        {
            return null;
        }

        string url = $"{HelixBase}/streams?user_login={Uri.EscapeDataString(login.Trim().ToLowerInvariant())}";
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchStreamItem>>(url, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<TwitchCategoryItem?> GetCategoryByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string url = $"{HelixBase}/games?name={Uri.EscapeDataString(name.Trim())}";
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchCategoryItem>>(url, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<TwitchHelixResponse<TwitchVideoItem>> GetVideosAsync(
        string userId,
        string type = "archive",
        string? cursor = null,
        int first = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new TwitchHelixResponse<TwitchVideoItem>();
        }

        string url = $"{HelixBase}/videos?user_id={Uri.EscapeDataString(userId)}&type={Uri.EscapeDataString(type)}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchVideoItem>>(url, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchVideoItem>();
    }

    public async Task<TwitchHelixResponse<TwitchVideoItem>> GetVideosFilteredAsync(
        string userId,
        string type = "archive",
        string sort = "time",
        string period = "all",
        string? cursor = null,
        int first = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new TwitchHelixResponse<TwitchVideoItem>();
        }

        string safeSort = sort is "time" or "trending" or "views" ? sort : "time";
        string safePeriod = period is "all" or "day" or "week" or "month" ? period : "all";
        string url = $"{HelixBase}/videos?user_id={Uri.EscapeDataString(userId)}&type={Uri.EscapeDataString(type)}&sort={safeSort}&period={safePeriod}&first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchVideoItem>>(url, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchVideoItem>();
    }

    public async Task<TwitchHelixResponse<TwitchClipItem>> GetClipsAsync(
        string? broadcasterId = null,
        string? gameId = null,
        string? cursor = null,
        int first = 20,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? endedAt = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId) && string.IsNullOrWhiteSpace(gameId))
        {
            return new TwitchHelixResponse<TwitchClipItem>();
        }

        string url = $"{HelixBase}/clips?first={Math.Clamp(first, 1, 100)}";
        if (!string.IsNullOrWhiteSpace(broadcasterId))
        {
            url += $"&broadcaster_id={Uri.EscapeDataString(broadcasterId)}";
        }
        else if (!string.IsNullOrWhiteSpace(gameId))
        {
            url += $"&game_id={Uri.EscapeDataString(gameId)}";
        }
        if (startedAt.HasValue)
        {
            url += $"&started_at={Uri.EscapeDataString(startedAt.Value.ToUniversalTime().ToString("O"))}";
        }
        if (endedAt.HasValue)
        {
            url += $"&ended_at={Uri.EscapeDataString(endedAt.Value.ToUniversalTime().ToString("O"))}";
        }
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&after={Uri.EscapeDataString(cursor)}";
        }

        return await GetHelixAsync<TwitchHelixResponse<TwitchClipItem>>(url, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false)
               ?? new TwitchHelixResponse<TwitchClipItem>();
    }

    public async Task<IReadOnlyDictionary<string, TwitchBadgeInfo>> GetBadgeMapAsync(
        string? broadcasterId = null,
        CancellationToken cancellationToken = default)
    {
        var map = new Dictionary<string, TwitchBadgeInfo>(StringComparer.OrdinalIgnoreCase);

        var globalResp = await GetHelixAsync<TwitchHelixResponse<TwitchBadgeSet>>(
            $"{HelixBase}/chat/badges/global",
            TimeSpan.FromHours(1),
            cancellationToken).ConfigureAwait(false);
        MergeBadgeSets(map, globalResp?.Data);

        if (!string.IsNullOrWhiteSpace(broadcasterId))
        {
            var chanResp = await GetHelixAsync<TwitchHelixResponse<TwitchBadgeSet>>(
                $"{HelixBase}/chat/badges?broadcaster_id={Uri.EscapeDataString(broadcasterId)}",
                TimeSpan.FromMinutes(30),
                cancellationToken).ConfigureAwait(false);
            MergeBadgeSets(map, chanResp?.Data);
        }

        return map;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetEmoteMapAsync(
        string? broadcasterId = null,
        bool isDarkTheme = true,
        CancellationToken cancellationToken = default)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        string themeMode = isDarkTheme ? "dark" : "light";

        var globalResp = await GetHelixAsync<TwitchEmoteResponse>(
            $"{HelixBase}/chat/emotes/global",
            TimeSpan.FromHours(1),
            cancellationToken).ConfigureAwait(false);
        MergeEmotes(map, globalResp, themeMode);

        if (!string.IsNullOrWhiteSpace(broadcasterId))
        {
            var chanResp = await GetHelixAsync<TwitchEmoteResponse>(
                $"{HelixBase}/chat/emotes?broadcaster_id={Uri.EscapeDataString(broadcasterId)}",
                TimeSpan.FromMinutes(30),
                cancellationToken).ConfigureAwait(false);
            MergeEmotes(map, chanResp, themeMode);
        }

        return map;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetCheermoteMapAsync(
        string? broadcasterId = null,
        bool isDarkTheme = true,
        CancellationToken cancellationToken = default)
    {
        _ = _trimToken;
        string query = string.IsNullOrWhiteSpace(broadcasterId)
            ? string.Empty
            : $"?broadcaster_id={Uri.EscapeDataString(broadcasterId)}";
        string url = $"{HelixBase}/bits/cheermotes{query}";
        string cacheKey = $"cheermotes|{url}|{(isDarkTheme ? "dark" : "light")}";
        if (_cache.TryGetValue(cacheKey, out CacheEntry? cached) &&
            cached.ExpiresAtUtc > DateTimeOffset.UtcNow &&
            cached.Value is Dictionary<string, string> cachedMap)
        {
            Interlocked.Increment(ref _cacheHits);
            return cachedMap;
        }

        // Stream directly into a scoped JsonDocument to avoid cloning the raw cheermotes array onto LOH.
        string clientId = _authService.GetEffectiveClientId();
        string? token = await _authService.GetValidAccessTokenAsync(false, cancellationToken).ConfigureAwait(false);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(token))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.TryAddWithoutValidation("Client-Id", clientId);
                using HttpResponseMessage res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                RecordRateLimitHeaders(res);
                if (res.IsSuccessStatusCode)
                {
                    await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (doc.RootElement.TryGetProperty("data", out JsonElement dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                    {
                        string theme = isDarkTheme ? "dark" : "light";
                        foreach (JsonElement cm in dataArr.EnumerateArray())
                        {
                            string prefix = cm.TryGetProperty("prefix", out JsonElement pEl) ? pEl.GetString() ?? string.Empty : string.Empty;
                            if (string.IsNullOrWhiteSpace(prefix) || !cm.TryGetProperty("tiers", out JsonElement tiers) || tiers.ValueKind != JsonValueKind.Array)
                            {
                                continue;
                            }

                            string? bestUrl = null;
                            foreach (JsonElement tier in tiers.EnumerateArray())
                            {
                                int minBits = tier.TryGetProperty("min_bits", out JsonElement mb) && mb.TryGetInt32(out int m) ? m : 0;
                                if (tier.TryGetProperty("images", out JsonElement imgs) &&
                                    imgs.TryGetProperty(theme, out JsonElement themeObj))
                                {
                                    foreach (string fmt in CheermoteFormats)
                                    {
                                        if (themeObj.TryGetProperty(fmt, out JsonElement fmtObj) &&
                                            (fmtObj.TryGetProperty("2", out JsonElement s2) || fmtObj.TryGetProperty("1.5", out s2) || fmtObj.TryGetProperty("1", out s2)) &&
                                            s2.ValueKind == JsonValueKind.String)
                                        {
                                            bestUrl = s2.GetString();
                                            break;
                                        }
                                    }
                                }
                                if (!string.IsNullOrWhiteSpace(bestUrl) && minBits >= 100)
                                {
                                    break;
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(bestUrl))
                            {
                                map[prefix.ToLowerInvariant()] = bestUrl;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        if (map.Count > 0)
        {
            SetCacheEntry(cacheKey, map, TimeSpan.FromHours(6));
        }
        return map;
    }

    public async Task<TwitchEmoteListResult> GetUserEmotesAsync(
        string userId,
        string? broadcasterId = null,
        bool isDarkTheme = true,
        CancellationToken cancellationToken = default)
    {
        string themeMode = isDarkTheme ? "dark" : "light";
        var items = new List<TwitchEmotePickerItem>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        bool requiresReauth = false;

        if (!string.IsNullOrWhiteSpace(userId))
        {
            string url = $"{HelixBase}/chat/emotes/user?user_id={Uri.EscapeDataString(userId)}";
            if (!string.IsNullOrWhiteSpace(broadcasterId))
            {
                url += $"&broadcaster_id={Uri.EscapeDataString(broadcasterId)}";
            }

            (TwitchEmoteResponse? userEmotes, HttpStatusCode status) = await GetHelixWithStatusAsync<TwitchEmoteResponse>(url, cancellationToken).ConfigureAwait(false);
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                requiresReauth = true;
            }
            else if (userEmotes?.Data != null)
            {
                foreach (TwitchEmoteAsset e in userEmotes.Data)
                {
                    if (string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Name) || !seenNames.Add(e.Name)) continue;
                    string emoteUrl = BuildBestEmoteUrl(e, themeMode);
                    items.Add(new TwitchEmotePickerItem(e.Id, e.Name, emoteUrl, "Your Emotes"));
                }
            }
        }

        // Always include channel & global emotes as fallback or supplementary groups.
        if (!string.IsNullOrWhiteSpace(broadcasterId))
        {
            var chanResp = await GetHelixAsync<TwitchEmoteResponse>(
                $"{HelixBase}/chat/emotes?broadcaster_id={Uri.EscapeDataString(broadcasterId)}",
                TimeSpan.FromMinutes(30),
                cancellationToken).ConfigureAwait(false);
            AddPickerEmotes(items, seenNames, chanResp, themeMode, "Channel");
        }

        var globalResp = await GetHelixAsync<TwitchEmoteResponse>(
            $"{HelixBase}/chat/emotes/global",
            TimeSpan.FromHours(1),
            cancellationToken).ConfigureAwait(false);
        AddPickerEmotes(items, seenNames, globalResp, themeMode, "Global");

        return new TwitchEmoteListResult(items, requiresReauth);
    }

    public async Task<TwitchChatRoomSettings?> GetChatSettingsAsync(
        string broadcasterId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId))
        {
            return null;
        }

        string url = $"{HelixBase}/chat/settings?broadcaster_id={Uri.EscapeDataString(broadcasterId)}";
        var resp = await GetHelixAsync<TwitchHelixResponse<TwitchChatRoomSettings>>(
            url,
            TimeSpan.FromMinutes(1),
            cancellationToken).ConfigureAwait(false);
        return resp?.Data.Count > 0 ? resp.Data[0] : null;
    }

    public async Task<(TwitchUserSubscriptionStatus? Status, bool RequiresReauth)> GetUserSubscriptionStatusAsync(
        string broadcasterId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(broadcasterId) || string.IsNullOrWhiteSpace(userId))
        {
            return (null, false);
        }

        string url = $"{HelixBase}/subscriptions/user?broadcaster_id={Uri.EscapeDataString(broadcasterId)}&user_id={Uri.EscapeDataString(userId)}";
        if (_cache.TryGetValue(url, out CacheEntry? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow && cached.Value is TwitchUserSubscriptionStatus cachedStatus)
        {
            Interlocked.Increment(ref _cacheHits);
            return (cachedStatus, false);
        }

        Interlocked.Increment(ref _cacheMisses);
        (TwitchHelixResponse<TwitchUserSubscriptionResponseItem>? resp, HttpStatusCode status) =
            await GetHelixWithStatusAsync<TwitchHelixResponse<TwitchUserSubscriptionResponseItem>>(url, cancellationToken).ConfigureAwait(false);

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return (null, true);
        }

        TwitchUserSubscriptionStatus result = status == HttpStatusCode.NotFound || resp?.Data == null || resp.Data.Count == 0
            ? new TwitchUserSubscriptionStatus(false, string.Empty, false, string.Empty)
            : new TwitchUserSubscriptionStatus(true, resp.Data[0].Tier, resp.Data[0].IsGift, resp.Data[0].GifterName ?? string.Empty);

        SetCacheEntry(url, result, TimeSpan.FromMinutes(10));
        return (result, false);
    }

    public async Task<(HashSet<string> BroadcasterIds, bool RequiresReauth)> GetModeratedChannelsAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ([], false);
        }

        string url = $"{HelixBase}/moderation/channels?user_id={Uri.EscapeDataString(userId)}&first=100";
        if (_cache.TryGetValue(url, out CacheEntry? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow && cached.Value is HashSet<string> cachedIds)
        {
            Interlocked.Increment(ref _cacheHits);
            return (new HashSet<string>(cachedIds, StringComparer.Ordinal), false);
        }

        Interlocked.Increment(ref _cacheMisses);
        (TwitchHelixResponse<TwitchModeratedChannelItem>? resp, HttpStatusCode status) =
            await GetHelixWithStatusAsync<TwitchHelixResponse<TwitchModeratedChannelItem>>(url, cancellationToken).ConfigureAwait(false);

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return ([], true);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (resp?.Data != null)
        {
            foreach (TwitchModeratedChannelItem item in resp.Data)
            {
                if (!string.IsNullOrWhiteSpace(item.BroadcasterId))
                {
                    ids.Add(item.BroadcasterId);
                }
            }
        }

        SetCacheEntry(url, ids, TimeSpan.FromMinutes(15));
        return (new HashSet<string>(ids, StringComparer.Ordinal), false);
    }

    public async Task<(HashSet<string> BlockedUserIds, bool RequiresReauth)> GetBlockedUsersAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ([], false);
        }

        string url = $"{HelixBase}/users/blocks?broadcaster_id={Uri.EscapeDataString(userId)}&first=100";
        if (_cache.TryGetValue(url, out CacheEntry? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow && cached.Value is HashSet<string> cachedIds)
        {
            Interlocked.Increment(ref _cacheHits);
            return (new HashSet<string>(cachedIds, StringComparer.Ordinal), false);
        }

        Interlocked.Increment(ref _cacheMisses);
        (TwitchHelixResponse<TwitchBlockedUserItem>? resp, HttpStatusCode status) =
            await GetHelixWithStatusAsync<TwitchHelixResponse<TwitchBlockedUserItem>>(url, cancellationToken).ConfigureAwait(false);

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return ([], true);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (resp?.Data != null)
        {
            foreach (TwitchBlockedUserItem item in resp.Data)
            {
                if (!string.IsNullOrWhiteSpace(item.UserId))
                {
                    ids.Add(item.UserId);
                }
            }
        }

        SetCacheEntry(url, ids, TimeSpan.FromMinutes(15));
        return (new HashSet<string>(ids, StringComparer.Ordinal), false);
    }

    private void SetCacheEntry(string url, object value, TimeSpan ttl)
    {
        _cache[url] = new CacheEntry(value, DateTimeOffset.UtcNow.Add(ttl));
        PruneCacheIfNeeded();
    }

    private async Task<(T? Value, HttpStatusCode Status)> GetHelixWithStatusAsync<T>(string url, CancellationToken cancellationToken)
        where T : class
    {
        string clientId = _authService.GetEffectiveClientId();
        string? token = await _authService.GetValidAccessTokenAsync(false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(token))
        {
            return (null, HttpStatusCode.Unauthorized);
        }

        Task<(object? Value, HttpStatusCode Status)> inFlightTask = _inFlightStatus.GetOrAdd(
            url,
            key => FetchWithStatusCoreAsync<T>(key, clientId, token));
        (object? value, HttpStatusCode status) = cancellationToken.CanBeCanceled
            ? await inFlightTask.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await inFlightTask.ConfigureAwait(false);
        return (value as T, status);
    }

    private readonly ConcurrentDictionary<string, Task<(object? Value, HttpStatusCode Status)>> _inFlightStatus = new(StringComparer.Ordinal);

    private async Task<(object? Value, HttpStatusCode Status)> FetchWithStatusCoreAsync<T>(string url, string clientId, string initialToken)
        where T : class
    {
        try
        {
        string? token = initialToken;
        HttpStatusCode lastStatus = HttpStatusCode.InternalServerError;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("Client-Id", clientId);
            using HttpResponseMessage res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None).ConfigureAwait(false);
            RecordRateLimitHeaders(res);
            lastStatus = res.StatusCode;

            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                token = await _authService.GetValidAccessTokenAsync(forceRefresh: true, CancellationToken.None).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(token))
                {
                    return (null, HttpStatusCode.Unauthorized);
                }
                continue;
            }

            if (res.StatusCode == (HttpStatusCode)429)
            {
                if (attempt == 0)
                {
                    TimeSpan delay = ComputeRateLimitDelay(res);
                    EmitRateLimitNotice("Twitch API rate limit reached — retrying shortly.");
                    await Task.Delay(delay, CancellationToken.None).ConfigureAwait(false);
                    continue;
                }

                EmitRateLimitNotice("Twitch API is temporarily rate-limited. Showing cached results where available.");
                return (null, res.StatusCode);
            }

            if (!res.IsSuccessStatusCode)
            {
                return (null, res.StatusCode);
            }

            await using var stream = await res.Content.ReadAsStreamAsync(CancellationToken.None).ConfigureAwait(false);
            T? parsed = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, CancellationToken.None).ConfigureAwait(false);
            return (parsed, res.StatusCode);
        }

        return (null, lastStatus);
        }
        finally
        {
            _inFlightStatus.TryRemove(url, out _);
        }
    }

    private static string BuildBestEmoteUrl(TwitchEmoteAsset emote, string themeMode)
    {
        string format = emote.Format.Contains("animated", StringComparer.OrdinalIgnoreCase) ? "animated" : "static";
        string effectiveTheme = emote.ThemeMode.Contains(themeMode, StringComparer.OrdinalIgnoreCase)
            ? themeMode
            : (emote.ThemeMode.Count > 0 ? emote.ThemeMode[0] : "dark");
        string scale = emote.Scale.Contains("2.0", StringComparer.OrdinalIgnoreCase)
            ? "2.0"
            : (emote.Scale.Count > 0 ? emote.Scale[^1] : "1.0");
        return TwitchUrlHelper.BuildEmoteUrl(emote.Id, format, effectiveTheme, scale);
    }

    private static void AddPickerEmotes(
        List<TwitchEmotePickerItem> target,
        HashSet<string> seenNames,
        TwitchEmoteResponse? resp,
        string themeMode,
        string group)
    {
        if (resp?.Data == null) return;
        foreach (TwitchEmoteAsset e in resp.Data)
        {
            if (string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Name) || !seenNames.Add(e.Name)) continue;
            target.Add(new TwitchEmotePickerItem(e.Id, e.Name, BuildBestEmoteUrl(e, themeMode), group));
        }
    }

    private async Task<T?> GetHelixAsync<T>(string url, TimeSpan ttl, CancellationToken cancellationToken)
        where T : class
    {
        if (_cache.TryGetValue(url, out CacheEntry? cached) && cached.ExpiresAtUtc > DateTimeOffset.UtcNow)
        {
            Interlocked.Increment(ref _cacheHits);
            return cached.Value as T;
        }

        Interlocked.Increment(ref _cacheMisses);
        // Isolate caller cancellation from shared in-flight request so canceling caller A never aborts caller B.
        Task<object?> inFlightTask = _inFlight.GetOrAdd(url, key => FetchWithCacheAndCleanupAsync<T>(key, ttl));
        object? result = cancellationToken.CanBeCanceled
            ? await inFlightTask.WaitAsync(cancellationToken).ConfigureAwait(false)
            : await inFlightTask.ConfigureAwait(false);
        return result as T;
    }

    private async Task<object?> FetchWithCacheAndCleanupAsync<T>(string url, TimeSpan ttl)
        where T : class
    {
        try
        {
            return await FetchWithCacheAsync<T>(url, ttl, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _inFlight.TryRemove(url, out _);
        }
    }

    private async Task<object?> FetchWithCacheAsync<T>(string url, TimeSpan ttl, CancellationToken cancellationToken)
        where T : class
    {
        string clientId = _authService.GetEffectiveClientId();
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return null;
        }

        string? token = await _authService.GetValidAccessTokenAsync(false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("Client-Id", clientId);

            using HttpResponseMessage res = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            RecordRateLimitHeaders(res);
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                token = await _authService.GetValidAccessTokenAsync(forceRefresh: true, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(token))
                {
                    return null;
                }
                continue;
            }

            if (res.StatusCode == (HttpStatusCode)429)
            {
                if (attempt == 0)
                {
                    TimeSpan delay = ComputeRateLimitDelay(res);
                    EmitRateLimitNotice("Twitch API rate limit reached — retrying shortly.");
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                EmitRateLimitNotice("Twitch API is temporarily rate-limited. Showing cached results where available.");
                return null;
            }

            if (!res.IsSuccessStatusCode)
            {
                System.Diagnostics.Debug.WriteLine($"[TwitchService] GET {url} returned {(int)res.StatusCode}");
                return null;
            }

            await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            T? parsed = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (parsed != null)
            {
                _cache[url] = new CacheEntry(parsed, DateTimeOffset.UtcNow.Add(ttl));
                PruneCacheIfNeeded();
                Interlocked.Exchange(ref _lastRefreshTicks, DateTimeOffset.UtcNow.UtcTicks);
            }
            return parsed;
        }

        return null;
    }

    private void RecordRateLimitHeaders(HttpResponseMessage res)
    {
        if (res.Headers.TryGetValues("Ratelimit-Remaining", out IEnumerable<string>? remVals))
        {
            foreach (string raw in remVals)
            {
                if (int.TryParse(raw, out int rem))
                {
                    Volatile.Write(ref _rateLimitRemaining, rem);
                    if (rem <= 15)
                    {
                        EmitRateLimitNotice($"Twitch API quota low ({rem} requests remaining in window).");
                    }
                    break;
                }
            }
        }

        if (res.Headers.TryGetValues("Ratelimit-Reset", out IEnumerable<string>? resetVals))
        {
            foreach (string raw in resetVals)
            {
                if (long.TryParse(raw, out long unixSec))
                {
                    Interlocked.Exchange(ref _rateLimitResetTicks, DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcTicks);
                    break;
                }
            }
        }
    }

    private static TimeSpan ComputeRateLimitDelay(HttpResponseMessage res)
    {
        if (res.Headers.TryGetValues("Ratelimit-Reset", out IEnumerable<string>? vals))
        {
            foreach (string raw in vals)
            {
                if (long.TryParse(raw, out long unixSec))
                {
                    var resetAt = DateTimeOffset.FromUnixTimeSeconds(unixSec);
                    TimeSpan diff = resetAt - DateTimeOffset.UtcNow;
                    if (diff > TimeSpan.Zero && diff <= TimeSpan.FromSeconds(5))
                    {
                        return diff;
                    }
                    break;
                }
            }
        }
        return TimeSpan.FromSeconds(1);
    }

    private void EmitRateLimitNotice(string message)
    {
        long nowTicks = DateTimeOffset.UtcNow.UtcTicks;
        long prevTicks = Interlocked.Read(ref _lastRateLimitNoticeTicks);
        if (prevTicks > 0 && TimeSpan.FromTicks(nowTicks - prevTicks) < TimeSpan.FromSeconds(30))
        {
            return;
        }
        Interlocked.Exchange(ref _lastRateLimitNoticeTicks, nowTicks);
        RateLimitNotice?.Invoke(this, message);
    }

    private void PruneCacheIfNeeded()
    {
        if (_cache.Count <= MaxCacheEntries)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (KeyValuePair<string, CacheEntry> kv in _cache)
        {
            if (kv.Value.ExpiresAtUtc <= now)
            {
                _cache.TryRemove(kv.Key, out _);
            }
        }

        if (_cache.Count <= MaxCacheEntries)
        {
            return;
        }

        int toRemove = _cache.Count - PrunedCacheTarget;
        for (int i = 0; i < toRemove; i++)
        {
            string? oldestKey = null;
            DateTimeOffset oldest = DateTimeOffset.MaxValue;
            foreach (KeyValuePair<string, CacheEntry> kv in _cache)
            {
                if (kv.Value.ExpiresAtUtc < oldest)
                {
                    oldest = kv.Value.ExpiresAtUtc;
                    oldestKey = kv.Key;
                }
            }
            if (oldestKey == null) break;
            _cache.TryRemove(oldestKey, out _);
        }
    }

    private static void MergeBadgeSets(Dictionary<string, TwitchBadgeInfo> target, List<TwitchBadgeSet>? sets)
    {
        if (sets == null) return;
        foreach (TwitchBadgeSet set in sets)
        {
            foreach (TwitchBadgeVersion v in set.Versions)
            {
                string url = !string.IsNullOrWhiteSpace(v.ImageUrl2x) ? v.ImageUrl2x : v.ImageUrl1x;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    string title = !string.IsNullOrWhiteSpace(v.Title) ? v.Title : set.SetId;
                    target[$"{set.SetId}/{v.Id}"] = new TwitchBadgeInfo(url, title);
                }
            }
        }
    }

    private static void MergeEmotes(Dictionary<string, string> target, TwitchEmoteResponse? resp, string themeMode)
    {
        if (resp?.Data == null) return;
        foreach (TwitchEmoteAsset emote in resp.Data)
        {
            if (string.IsNullOrWhiteSpace(emote.Id)) continue;
            target[emote.Id] = BuildBestEmoteUrl(emote, themeMode);
        }
    }
}
