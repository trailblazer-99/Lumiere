using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Official YouTube Data API v3 client supporting:
/// <list type="bullet">
/// <item>Tier 0: Existing Lumière proxy (<c>search</c> and <c>videos</c> only, untouched server route)</item>
/// <item>Tier 1: User-supplied Data API v3 key (direct read-only endpoints)</item>
/// <item>Tier 2/3: Google OAuth 2.0 Bearer token (personalized reads + opt-in write actions)</item>
/// </list>
/// </summary>
public sealed class YouTubeService : IYouTubeService
{
    private const string ApiBaseUrl = "https://www.googleapis.com/youtube/v3";
    private const int MaxCacheEntries = 256;
    private const int PrunedCacheTarget = 192;
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CategoriesCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(30);

    private readonly HttpClient _httpClient;
    private readonly IYouTubeAuthService _authService;
    private readonly IConfigService _configService;
    private readonly IYouTubeQuotaTracker _quotaTracker;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAtUtc, object Payload)> _cache = new(StringComparer.Ordinal);
    private readonly IDisposable _trimToken;

    public int CacheEntryCount => _cache.Count;

    public IYouTubeQuotaTracker QuotaTracker => _quotaTracker;

    public YouTubeDataTier CurrentDataTier
    {
        get
        {
            if (_authService.IsSignedIn)
            {
                return _authService.HasWriteScope ? YouTubeDataTier.OAuthWriteEnabled : YouTubeDataTier.OAuthReadOnly;
            }
            return _authService.HasUserApiKey ? YouTubeDataTier.UserApiKey : YouTubeDataTier.ProxySignedOut;
        }
    }

    public YouTubeService(
        IHttpClientFactory httpClientFactory,
        IYouTubeAuthService authService,
        IConfigService configService,
        IYouTubeQuotaTracker quotaTracker)
    {
        _httpClient = httpClientFactory.CreateClient("LumiereYouTubeApi");
        _authService = authService;
        _configService = configService;
        _quotaTracker = quotaTracker;
        _trimToken = MemoryTrimHelper.RegisterTrimAction("YouTubeService.Cache", OnMemoryTrim);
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
            if (kv.Value.ExpiresAtUtc <= now || (tier == MemoryTrimTier.Normal && (kv.Value.ExpiresAtUtc - now) > TimeSpan.FromMinutes(10)))
            {
                _cache.TryRemove(kv.Key, out _);
            }
        }
    }

    public void ClearMemoryCache() => _cache.Clear();

    public async Task<IReadOnlyList<YouTubeCategoryItem>> GetVideoCategoriesAsync(string regionCode, CancellationToken cancellationToken = default)
    {
        string region = NormalizeRegion(regionCode);
        string cacheKey = $"cats|{region}";
        if (TryGetCache(cacheKey, out IReadOnlyList<YouTubeCategoryItem>? cached) && cached != null)
        {
            return cached;
        }

        // LumiereProxy only permits 'search' and 'videos'; return curated standard IDs cleanly in Tier 0.
        if (CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return GetFallbackCategories();
        }

        string query = $"part=snippet&regionCode={Uri.EscapeDataString(region)}";
        string? json = await SendGetAsync("videoCategories", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return GetFallbackCategories();
        }

        var list = new List<YouTubeCategoryItem> { new("0", "All") };
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in items.EnumerateArray())
                {
                    string? id = GetString(item, "id");
                    if (!TryGetObject(item, "snippet", out JsonElement snippet)) continue;
                    bool assignable = snippet.TryGetProperty("assignable", out JsonElement asg) && asg.ValueKind == JsonValueKind.True;
                    string? title = GetString(snippet, "title");
                    if (assignable && !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
                    {
                        list.Add(new YouTubeCategoryItem(id, title));
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return GetFallbackCategories();
        }

        if (list.Count <= 1) return GetFallbackCategories();
        SetCache(cacheKey, list, CategoriesCacheTtl);
        return list;
    }

    public async Task<YouTubePagedResult<YouTubeVideoItem>> GetPopularVideosAsync(
        string regionCode,
        string? categoryId = null,
        string? pageToken = null,
        int maxResults = 24,
        CancellationToken cancellationToken = default)
    {
        string region = NormalizeRegion(regionCode);
        string cat = string.IsNullOrWhiteSpace(categoryId) || categoryId == "0" ? string.Empty : categoryId.Trim();
        int count = Math.Clamp(maxResults, 1, 50);
        string cacheKey = $"pop|{region}|{cat}|{pageToken ?? string.Empty}|{count}";
        if (TryGetCache(cacheKey, out YouTubePagedResult<YouTubeVideoItem>? cached) && cached != null)
        {
            return cached;
        }

        var sb = new StringBuilder();
        sb.Append("part=snippet,contentDetails,statistics,status,liveStreamingDetails&chart=mostPopular&regionCode=")
          .Append(Uri.EscapeDataString(region))
          .Append("&maxResults=")
          .Append(count);
        if (!string.IsNullOrEmpty(cat))
        {
            sb.Append("&videoCategoryId=").Append(Uri.EscapeDataString(cat));
        }
        if (!string.IsNullOrWhiteSpace(pageToken))
        {
            sb.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
        }

        string? json = await SendGetAsync("videos", sb.ToString(), quotaUnits: 1, isSearch: false, allowProxy: true, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        (List<YouTubeVideoItem> videos, string? nextPage, int total) = ParseVideosResponse(json);
        await EnrichChannelAvatarsAsync(videos, cancellationToken).ConfigureAwait(false);
        var result = new YouTubePagedResult<YouTubeVideoItem>(videos, nextPage, total);
        SetCache(cacheKey, result, DefaultCacheTtl);
        return result;
    }

    public async Task<YouTubePagedResult<YouTubeSearchResultItem>> SearchAsync(
        string query,
        YouTubeSearchFilter filter,
        string regionCode,
        string? pageToken = null,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new YouTubePagedResult<YouTubeSearchResultItem>([]);
        }

        string trimmed = query.Trim();
        string region = NormalizeRegion(regionCode);
        int count = Math.Clamp(maxResults, 1, 50);
        string cacheKey = $"srch|{trimmed}|{filter.Type}|{filter.Order}|{filter.Duration}|{filter.UploadDate}|{filter.LiveOnly}|{filter.HighDefinitionOnly}|{filter.CaptionsOnly}|{region}|{pageToken ?? string.Empty}|{count}";
        if (TryGetCache(cacheKey, out YouTubePagedResult<YouTubeSearchResultItem>? cached) && cached != null)
        {
            return cached;
        }

        if (!_quotaTracker.CanPerformSearch())
        {
            throw new InvalidOperationException("Daily YouTube Data API search limit (100 calls/day) reached. Switch to Web mode for unlimited search.");
        }

        string typeParam = filter.Type switch
        {
            YouTubeSearchType.Channel => "channel",
            YouTubeSearchType.Playlist => "playlist",
            _ => "video"
        };
        string orderParam = filter.Order switch
        {
            YouTubeSearchOrder.Date => "date",
            YouTubeSearchOrder.ViewCount => "viewCount",
            YouTubeSearchOrder.Rating => "rating",
            _ => "relevance"
        };

        var sb = new StringBuilder();
        sb.Append("part=snippet&type=").Append(typeParam)
          .Append("&q=").Append(Uri.EscapeDataString(trimmed))
          .Append("&order=").Append(orderParam)
          .Append("&regionCode=").Append(Uri.EscapeDataString(region))
          .Append("&maxResults=").Append(count)
          .Append("&safeSearch=moderate");

        if (filter.Type == YouTubeSearchType.Video)
        {
            if (filter.Duration != YouTubeSearchDuration.Any)
            {
                sb.Append("&videoDuration=").Append(filter.Duration switch
                {
                    YouTubeSearchDuration.Short => "short",
                    YouTubeSearchDuration.Medium => "medium",
                    _ => "long"
                });
            }
            if (filter.LiveOnly) sb.Append("&eventType=live");
            if (filter.HighDefinitionOnly) sb.Append("&videoDefinition=high");
            if (filter.CaptionsOnly) sb.Append("&videoCaption=closedCaption");
        }

        if (filter.UploadDate != YouTubeSearchUploadDate.Any)
        {
            DateTimeOffset cutoff = filter.UploadDate switch
            {
                YouTubeSearchUploadDate.Today => DateTimeOffset.UtcNow.AddDays(-1),
                YouTubeSearchUploadDate.ThisWeek => DateTimeOffset.UtcNow.AddDays(-7),
                YouTubeSearchUploadDate.ThisMonth => DateTimeOffset.UtcNow.AddDays(-30),
                _ => DateTimeOffset.UtcNow.AddDays(-365)
            };
            sb.Append("&publishedAfter=").Append(Uri.EscapeDataString(cutoff.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)));
        }

        if (!string.IsNullOrWhiteSpace(pageToken))
        {
            sb.Append("&pageToken=").Append(Uri.EscapeDataString(pageToken));
        }

        string? json = await SendGetAsync("search", sb.ToString(), quotaUnits: 0, isSearch: true, allowProxy: true, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new YouTubePagedResult<YouTubeSearchResultItem>([]);
        }

        var items = new List<YouTubeSearchResultItem>();
        var videoIds = new List<string>();
        var channelIds = new List<string>();
        var playlistIds = new List<string>();
        string? nextPage = null;
        int total = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pageInfo))
            {
                total = GetInt(pageInfo, "totalResults");
            }

            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement el in arr.EnumerateArray())
                {
                    if (!TryGetObject(el, "id", out JsonElement idObj) ||
                        !TryGetObject(el, "snippet", out JsonElement snippet))
                    {
                        continue;
                    }

                    string? vid = GetString(idObj, "videoId");
                    string? cid = GetString(idObj, "channelId");
                    string? pid = GetString(idObj, "playlistId");
                    if (!string.IsNullOrWhiteSpace(vid))
                    {
                        videoIds.Add(vid);
                        items.Add(new YouTubeSearchResultItem
                        {
                            Kind = YouTubeSearchType.Video,
                            Video = ParseVideoSnippetOnly(vid, snippet)
                        });
                    }
                    else if (!string.IsNullOrWhiteSpace(cid))
                    {
                        channelIds.Add(cid);
                        items.Add(new YouTubeSearchResultItem
                        {
                            Kind = YouTubeSearchType.Channel,
                            Channel = new YouTubeChannelItem
                            {
                                Id = cid,
                                Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty),
                                Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty),
                                AvatarUrl = ExtractThumbnailUrl(snippet)
                            }
                        });
                    }
                    else if (!string.IsNullOrWhiteSpace(pid))
                    {
                        playlistIds.Add(pid);
                        items.Add(new YouTubeSearchResultItem
                        {
                            Kind = YouTubeSearchType.Playlist,
                            Playlist = new YouTubePlaylistItem
                            {
                                Id = pid,
                                Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty),
                                Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty),
                                ChannelId = GetString(snippet, "channelId") ?? string.Empty,
                                ChannelTitle = WebUtility.HtmlDecode(GetString(snippet, "channelTitle") ?? string.Empty),
                                ThumbnailUrl = ExtractThumbnailUrl(snippet)
                            }
                        });
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return new YouTubePagedResult<YouTubeSearchResultItem>([]);
        }

        // Batch-enrich search videos with exact duration, view count, live status, and embeddability (1 quota unit).
        if (videoIds.Count > 0)
        {
            IReadOnlyList<YouTubeVideoItem> hydrated = await GetVideosByIdsAsync(videoIds, cancellationToken).ConfigureAwait(false);
            var byId = hydrated.ToDictionary(v => v.Id, StringComparer.Ordinal);
            foreach (YouTubeSearchResultItem entry in items)
            {
                if (entry.Video != null && byId.TryGetValue(entry.Video.Id, out YouTubeVideoItem? rich))
                {
                    entry.Video = rich;
                }
            }
        }

        // Batch-enrich search channels (handle, subscriber count) and playlists (item count) when direct API key/OAuth is active.
        if (CurrentDataTier != YouTubeDataTier.ProxySignedOut)
        {
            if (channelIds.Count > 0)
            {
                string chQuery = $"part=snippet,statistics&id={Uri.EscapeDataString(string.Join(',', channelIds.Distinct(StringComparer.Ordinal).Take(50)))}";
                string? chJson = await SendGetAsync("channels", chQuery, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(chJson))
                {
                    try
                    {
                        using JsonDocument chDoc = JsonDocument.Parse(chJson);
                        if (chDoc.RootElement.TryGetProperty("items", out JsonElement chArr) && chArr.ValueKind == JsonValueKind.Array)
                        {
                            var byId = new Dictionary<string, YouTubeChannelItem>(StringComparer.Ordinal);
                            foreach (JsonElement el in chArr.EnumerateArray())
                            {
                                string? id = GetString(el, "id");
                                if (string.IsNullOrWhiteSpace(id)) continue;
                                var ch = new YouTubeChannelItem { Id = id };
                                if (TryGetObject(el, "snippet", out JsonElement sn))
                                {
                                    ch.Handle = GetString(sn, "customUrl") ?? string.Empty;
                                    ch.AvatarUrl = ExtractThumbnailUrl(sn);
                                }
                                if (TryGetObject(el, "statistics", out JsonElement st))
                                {
                                    ch.SubscriberCount = GetLong(st, "subscriberCount");
                                    ch.HiddenSubscriberCount = st.TryGetProperty("hiddenSubscriberCount", out JsonElement hs) && hs.ValueKind == JsonValueKind.True;
                                    ch.SubscriberCountText = ch.HiddenSubscriberCount ? string.Empty : $"{YouTubeUrlHelper.FormatCompactCount(ch.SubscriberCount)} subscribers";
                                }
                                byId[id] = ch;
                            }
                            foreach (YouTubeSearchResultItem entry in items)
                            {
                                if (entry.Channel != null && byId.TryGetValue(entry.Channel.Id, out YouTubeChannelItem? richCh))
                                {
                                    if (!string.IsNullOrWhiteSpace(richCh.Handle)) entry.Channel.Handle = richCh.Handle;
                                    if (!string.IsNullOrWhiteSpace(richCh.AvatarUrl)) entry.Channel.AvatarUrl = richCh.AvatarUrl;
                                    entry.Channel.SubscriberCount = richCh.SubscriberCount;
                                    entry.Channel.SubscriberCountText = richCh.SubscriberCountText;
                                }
                            }
                        }
                    }
                    catch (JsonException ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                }
            }

            if (playlistIds.Count > 0)
            {
                string plQuery = $"part=contentDetails&id={Uri.EscapeDataString(string.Join(',', playlistIds.Distinct(StringComparer.Ordinal).Take(50)))}";
                string? plJson = await SendGetAsync("playlists", plQuery, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(plJson))
                {
                    try
                    {
                        using JsonDocument plDoc = JsonDocument.Parse(plJson);
                        if (plDoc.RootElement.TryGetProperty("items", out JsonElement plArr) && plArr.ValueKind == JsonValueKind.Array)
                        {
                            var countById = new Dictionary<string, int>(StringComparer.Ordinal);
                            foreach (JsonElement el in plArr.EnumerateArray())
                            {
                                string? id = GetString(el, "id");
                                if (!string.IsNullOrWhiteSpace(id) && TryGetObject(el, "contentDetails", out JsonElement cd))
                                {
                                    countById[id] = GetInt(cd, "itemCount");
                                }
                            }
                            foreach (YouTubeSearchResultItem entry in items)
                            {
                                if (entry.Playlist != null && countById.TryGetValue(entry.Playlist.Id, out int plItemCount))
                                {
                                    entry.Playlist.ItemCount = plItemCount;
                                }
                            }
                        }
                    }
                    catch (JsonException ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                }
            }
        }

        var result = new YouTubePagedResult<YouTubeSearchResultItem>(items, nextPage, total);
        SetCache(cacheKey, result, SearchCacheTtl);
        return result;
    }

    public async Task<IReadOnlyList<YouTubeVideoItem>> GetVideosByIdsAsync(IEnumerable<string> videoIds, CancellationToken cancellationToken = default)
    {
        List<string> unique = videoIds
            .Where(YouTubeUrlHelper.IsValidVideoId)
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (unique.Count == 0) return [];

        var results = new List<YouTubeVideoItem>(unique.Count);
        for (int i = 0; i < unique.Count; i += 50)
        {
            var batch = unique.Skip(i).Take(50);
            string idsParam = string.Join(',', batch);
            string query = $"part=snippet,contentDetails,statistics,status,liveStreamingDetails&id={Uri.EscapeDataString(idsParam)}";
            string? json = await SendGetAsync("videos", query, quotaUnits: 1, isSearch: false, allowProxy: true, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                (List<YouTubeVideoItem> parsed, _, _) = ParseVideosResponse(json);
                results.AddRange(parsed);
            }
        }

        await EnrichChannelAvatarsAsync(results, cancellationToken).ConfigureAwait(false);
        return results;
    }

    public async Task<YouTubeVideoItem?> GetVideoDetailsAsync(string videoId, CancellationToken cancellationToken = default)
    {
        if (!YouTubeUrlHelper.IsValidVideoId(videoId)) return null;
        string cacheKey = $"vid|{videoId}";
        if (TryGetCache(cacheKey, out YouTubeVideoItem? cached) && cached != null)
        {
            return cached;
        }

        IReadOnlyList<YouTubeVideoItem> list = await GetVideosByIdsAsync(new[] { videoId }, cancellationToken).ConfigureAwait(false);
        YouTubeVideoItem? video = list.FirstOrDefault();
        if (video != null)
        {
            SetCache(cacheKey, video, DefaultCacheTtl);
        }
        return video;
    }

    public async Task<YouTubeChannelItem?> GetChannelAsync(string? channelId, string? handle = null, CancellationToken cancellationToken = default)
    {
        if (CurrentDataTier == YouTubeDataTier.ProxySignedOut) return null;
        string filter;
        string cacheKey;
        if (!string.IsNullOrWhiteSpace(channelId))
        {
            filter = $"id={Uri.EscapeDataString(channelId.Trim())}";
            cacheKey = $"ch|id|{channelId.Trim()}";
        }
        else if (!string.IsNullOrWhiteSpace(handle))
        {
            string h = handle.Trim();
            if (!h.StartsWith('@')) h = "@" + h;
            filter = $"forHandle={Uri.EscapeDataString(h)}";
            cacheKey = $"ch|h|{h.ToLowerInvariant()}";
        }
        else
        {
            return null;
        }

        if (TryGetCache(cacheKey, out YouTubeChannelItem? cached) && cached != null)
        {
            return cached;
        }

        string query = $"part=snippet,statistics,contentDetails,brandingSettings&{filter}";
        string? json = await SendGetAsync("channels", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;

        List<YouTubeChannelItem> parsed = ParseChannelsResponse(json);
        YouTubeChannelItem? channel = parsed.FirstOrDefault();
        if (channel != null)
        {
            SetCache(cacheKey, channel, DefaultCacheTtl);
        }
        return channel;
    }

    public async Task<YouTubePagedResult<YouTubeVideoItem>> GetChannelVideosAsync(
        string channelId,
        YouTubeChannelTab tab,
        string? pageToken = null,
        int maxResults = 24,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(channelId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        string uploadsId = YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UU");
        string preferredId = tab switch
        {
            YouTubeChannelTab.Shorts => YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UUSH"),
            YouTubeChannelTab.Videos => YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UULF"),
            YouTubeChannelTab.Live => YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UULV"),
            _ => uploadsId
        };

        if (string.IsNullOrEmpty(preferredId))
        {
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        YouTubePagedResult<YouTubeVideoItem> result = await GetPlaylistVideosAsync(preferredId, pageToken, maxResults, cancellationToken).ConfigureAwait(false);
        if (result.Items.Count > 0 || string.Equals(preferredId, uploadsId, StringComparison.Ordinal))
        {
            return result;
        }

        // Graceful fallback to official UU uploads playlist + client-side duration/live filtering.
        YouTubePagedResult<YouTubeVideoItem> fallback = await GetPlaylistVideosAsync(uploadsId, pageToken, Math.Min(50, maxResults * 2), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<YouTubeVideoItem> filtered = tab switch
        {
            YouTubeChannelTab.Shorts => fallback.Items.Where(v => v.IsShort).ToList(),
            YouTubeChannelTab.Live => fallback.Items.Where(v => v.IsLive || v.IsUpcoming || !string.IsNullOrEmpty(v.ActiveLiveChatId)).ToList(),
            YouTubeChannelTab.Videos => fallback.Items.Where(v => !v.IsShort).ToList(),
            _ => fallback.Items
        };
        return new YouTubePagedResult<YouTubeVideoItem>(filtered, fallback.NextPageToken, fallback.TotalResults);
    }

    public async Task<YouTubePagedResult<YouTubePlaylistItem>> GetChannelPlaylistsAsync(
        string channelId,
        string? pageToken = null,
        int maxResults = 24,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(channelId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return new YouTubePagedResult<YouTubePlaylistItem>([]);
        }

        int count = Math.Clamp(maxResults, 1, 50);
        string query = $"part=snippet,contentDetails,status&channelId={Uri.EscapeDataString(channelId.Trim())}&maxResults={count}" +
                       (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        string? json = await SendGetAsync("playlists", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? new YouTubePagedResult<YouTubePlaylistItem>([]) : ParsePlaylistsResponse(json);
    }

    public async Task<YouTubePagedResult<YouTubeVideoItem>> GetPlaylistVideosAsync(
        string playlistId,
        string? pageToken = null,
        int maxResults = 30,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        int count = Math.Clamp(maxResults, 1, 50);
        string query = $"part=snippet,contentDetails&playlistId={Uri.EscapeDataString(playlistId.Trim())}&maxResults={count}" +
                       (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        string? json = await SendGetAsync("playlistItems", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        var ids = new List<string>();
        var itemIdByVideo = new Dictionary<string, string>(StringComparer.Ordinal);
        string? nextPage = null;
        int total = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pageInfo))
            {
                total = GetInt(pageInfo, "totalResults");
            }
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string? plItemId = GetString(item, "id");
                    if (TryGetObject(item, "contentDetails", out JsonElement cd))
                    {
                        string? vid = GetString(cd, "videoId");
                        if (!string.IsNullOrWhiteSpace(vid) && YouTubeUrlHelper.IsValidVideoId(vid))
                        {
                            ids.Add(vid);
                            if (!string.IsNullOrWhiteSpace(plItemId))
                            {
                                itemIdByVideo[vid] = plItemId;
                            }
                        }
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return new YouTubePagedResult<YouTubeVideoItem>([]);
        }

        if (ids.Count == 0)
        {
            return new YouTubePagedResult<YouTubeVideoItem>([], nextPage, total);
        }

        IReadOnlyList<YouTubeVideoItem> hydrated = await GetVideosByIdsAsync(ids, cancellationToken).ConfigureAwait(false);
        var byId = hydrated.ToDictionary(v => v.Id, StringComparer.Ordinal);
        var ordered = new List<YouTubeVideoItem>(ids.Count);
        foreach (string id in ids)
        {
            if (byId.TryGetValue(id, out YouTubeVideoItem? v))
            {
                v.PlaylistId = playlistId;
                if (itemIdByVideo.TryGetValue(id, out string? plItemId))
                {
                    v.PlaylistItemId = plItemId;
                }
                ordered.Add(v);
            }
        }

        return new YouTubePagedResult<YouTubeVideoItem>(ordered, nextPage, total);
    }

    public async Task<YouTubePagedResult<YouTubeChannelItem>> GetMySubscriptionsAsync(
        string? pageToken = null,
        int maxResults = 50,
        CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn) return new YouTubePagedResult<YouTubeChannelItem>([]);

        int count = Math.Clamp(maxResults, 1, 50);
        string query = $"part=snippet,contentDetails&mine=true&order=alphabetical&maxResults={count}" +
                       (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        string? json = await SendGetAsync("subscriptions", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return new YouTubePagedResult<YouTubeChannelItem>([]);

        var list = new List<YouTubeChannelItem>();
        string? nextPage = null;
        int total = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pageInfo))
            {
                total = GetInt(pageInfo, "totalResults");
            }
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string? subId = GetString(item, "id");
                    if (!TryGetObject(item, "snippet", out JsonElement snippet)) continue;
                    string? channelId = TryGetObject(snippet, "resourceId", out JsonElement resId) ? GetString(resId, "channelId") : null;
                    if (string.IsNullOrWhiteSpace(channelId)) continue;
                    list.Add(new YouTubeChannelItem
                    {
                        Id = channelId,
                        SubscriptionId = subId ?? string.Empty,
                        IsSubscribed = true,
                        Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty),
                        Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty),
                        AvatarUrl = ExtractThumbnailUrl(snippet),
                        UploadsPlaylistId = YouTubeUrlHelper.ToChannelPlaylistId(channelId, "UU")
                    });
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return new YouTubePagedResult<YouTubeChannelItem>(list, nextPage, total);
    }

    public async Task<IReadOnlyList<YouTubeVideoItem>> GetSubscriptionsFeedAsync(
        IReadOnlyList<YouTubeChannelItem> channels,
        int channelCap,
        CancellationToken cancellationToken = default)
    {
        if (channels.Count == 0) return [];
        int cap = Math.Clamp(channelCap, 1, 50);
        var targetChannels = channels.Take(cap).ToList();
        using var gate = new SemaphoreSlim(6, 6);

        var tasks = targetChannels.Select(async ch =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Zero-quota official YouTube RSS/Atom feed first (0 API units per channel).
                IReadOnlyList<YouTubeVideoItem> rssItems = await TryFetchChannelRssFeedAsync(ch.Id, ch.AvatarUrl, cancellationToken).ConfigureAwait(false);
                if (rssItems.Count > 0)
                {
                    return rssItems;
                }

                if (CurrentDataTier == YouTubeDataTier.ProxySignedOut)
                {
                    return (IReadOnlyList<YouTubeVideoItem>)[];
                }

                string uploads = !string.IsNullOrWhiteSpace(ch.UploadsPlaylistId)
                    ? ch.UploadsPlaylistId
                    : YouTubeUrlHelper.ToChannelPlaylistId(ch.Id, "UU");
                if (string.IsNullOrEmpty(uploads)) return (IReadOnlyList<YouTubeVideoItem>)[];
                YouTubePagedResult<YouTubeVideoItem> page = await GetPlaylistVideosAsync(uploads, pageToken: null, maxResults: 3, cancellationToken).ConfigureAwait(false);
                foreach (YouTubeVideoItem v in page.Items)
                {
                    if (string.IsNullOrWhiteSpace(v.ChannelAvatarUrl)) v.ChannelAvatarUrl = ch.AvatarUrl;
                }
                return page.Items;
            }
            finally
            {
                gate.Release();
            }
        });

        IReadOnlyList<YouTubeVideoItem>[] batches = await Task.WhenAll(tasks).ConfigureAwait(false);
        return batches
            .SelectMany(b => b)
            .OrderByDescending(v => v.IsLive)
            .ThenByDescending(v => v.PublishedAtUtc ?? DateTimeOffset.MinValue)
            .Take(48)
            .ToList();
    }

    private async Task<IReadOnlyList<YouTubeVideoItem>> TryFetchChannelRssFeedAsync(
        string channelId,
        string channelAvatarUrl,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(channelId) || !channelId.StartsWith("UC", StringComparison.Ordinal))
        {
            return [];
        }

        string url = $"https://www.youtube.com/feeds/videos.xml?channel_id={Uri.EscapeDataString(channelId)}";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return [];
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            XDocument doc = await XDocument.LoadAsync(stream, LoadOptions.None, ct).ConfigureAwait(false);
            return ParseRssAtomDocument(doc, channelId, channelAvatarUrl);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return [];
        }
    }

    internal static List<YouTubeVideoItem> ParseRssAtomFeed(string xml, string channelId, string channelAvatarUrl = "")
    {
        if (string.IsNullOrWhiteSpace(xml)) return [];
        try
        {
            XDocument doc = XDocument.Parse(xml, LoadOptions.None);
            return ParseRssAtomDocument(doc, channelId, channelAvatarUrl);
        }
        catch
        {
            return [];
        }
    }

    private static List<YouTubeVideoItem> ParseRssAtomDocument(XDocument doc, string channelId, string channelAvatarUrl)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace yt = "http://www.youtube.com/xml/schemas/2015";
        XNamespace media = "http://search.yahoo.com/mrss/";

        var items = new List<YouTubeVideoItem>();
        if (doc.Root == null) return items;

        foreach (XElement entry in doc.Root.Elements(atom + "entry").Take(5))
        {
            string videoId = entry.Element(yt + "videoId")?.Value?.Trim() ?? string.Empty;
            if (!YouTubeUrlHelper.IsValidVideoId(videoId)) continue;

            string title = entry.Element(atom + "title")?.Value?.Trim() ?? string.Empty;
            string authorName = entry.Element(atom + "author")?.Element(atom + "name")?.Value?.Trim() ?? string.Empty;
            DateTimeOffset? published = DateTimeOffset.TryParse(
                entry.Element(atom + "published")?.Value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset dt)
                ? dt
                : null;

            XElement? mediaGroup = entry.Element(media + "group");
            string thumb = mediaGroup?.Element(media + "thumbnail")?.Attribute("url")?.Value
                ?? $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg";
            string description = mediaGroup?.Element(media + "description")?.Value ?? string.Empty;
            long views = 0;
            string? viewsAttr = mediaGroup?.Element(media + "community")?.Element(media + "statistics")?.Attribute("views")?.Value;
            if (long.TryParse(viewsAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedViews))
            {
                views = parsedViews;
            }

            items.Add(new YouTubeVideoItem
            {
                Id = videoId,
                Title = WebUtility.HtmlDecode(title),
                Description = WebUtility.HtmlDecode(description),
                ChannelId = channelId,
                ChannelTitle = WebUtility.HtmlDecode(authorName),
                ChannelAvatarUrl = channelAvatarUrl,
                ThumbnailUrl = thumb,
                PublishedAtUtc = published,
                PublishedRelativeText = YouTubeUrlHelper.FormatRelativeTime(published),
                ViewCount = views,
                ViewsText = YouTubeUrlHelper.FormatCompactCount(views),
                MetaLine = YouTubeUrlHelper.BuildVideoMetaLine(views, published, isLive: false, isUpcoming: false)
            });
        }
        return items;
    }

    public async Task<YouTubePagedResult<YouTubePlaylistItem>> GetMyPlaylistsAsync(
        string? pageToken = null,
        int maxResults = 24,
        CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn) return new YouTubePagedResult<YouTubePlaylistItem>([]);
        int count = Math.Clamp(maxResults, 1, 50);
        string query = $"part=snippet,contentDetails,status&mine=true&maxResults={count}" +
                       (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        string? json = await SendGetAsync("playlists", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? new YouTubePagedResult<YouTubePlaylistItem>([]) : ParsePlaylistsResponse(json);
    }

    public async Task<YouTubePlaylistItem?> GetPlaylistMetadataAsync(string playlistId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return null;
        }
        string query = $"part=snippet,contentDetails,status&id={Uri.EscapeDataString(playlistId.Trim())}";
        string? json = await SendGetAsync("playlists", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? null : ParsePlaylistsResponse(json).Items.FirstOrDefault();
    }

    public async Task<YouTubePagedResult<YouTubeCommentItem>> GetCommentThreadsAsync(
        string videoId,
        bool newestFirst = false,
        string? pageToken = null,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        if (!YouTubeUrlHelper.IsValidVideoId(videoId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut)
        {
            return new YouTubePagedResult<YouTubeCommentItem>([]);
        }

        int count = Math.Clamp(maxResults, 1, 100);
        string order = newestFirst ? "time" : "relevance";
        string query = $"part=snippet&videoId={Uri.EscapeDataString(videoId)}&order={order}&textFormat=plainText&maxResults={count}" +
                       (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        string? json = await SendGetAsync("commentThreads", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return new YouTubePagedResult<YouTubeCommentItem>([]);

        var list = new List<YouTubeCommentItem>();
        string? nextPage = null;
        int total = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pi))
            {
                total = GetInt(pi, "totalResults");
            }
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    if (!TryGetObject(item, "snippet", out JsonElement snippet) ||
                        !TryGetObject(snippet, "topLevelComment", out JsonElement tlc))
                    {
                        continue;
                    }
                    YouTubeCommentItem? comment = ParseComment(tlc, isReply: false);
                    if (comment != null)
                    {
                        comment.ThreadId = GetString(item, "id") ?? comment.Id;
                        comment.TotalReplyCount = GetInt(snippet, "totalReplyCount");
                        list.Add(comment);
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return new YouTubePagedResult<YouTubeCommentItem>(list, nextPage, total);
    }

    public async Task<IReadOnlyList<YouTubeCommentItem>> GetCommentRepliesAsync(
        string parentCommentId,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(parentCommentId) || CurrentDataTier == YouTubeDataTier.ProxySignedOut) return [];
        int count = Math.Clamp(maxResults, 1, 100);
        string query = $"part=snippet&parentId={Uri.EscapeDataString(parentCommentId)}&textFormat=plainText&maxResults={count}";
        string? json = await SendGetAsync("comments", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return [];

        var list = new List<YouTubeCommentItem>();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    YouTubeCommentItem? c = ParseComment(item, isReply: true);
                    if (c != null) list.Add(c);
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return list;
    }

    public async Task<string?> GetMyVideoRatingAsync(string videoId, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !YouTubeUrlHelper.IsValidVideoId(videoId)) return null;
        string? json = await SendGetAsync("videos/getRating", $"id={Uri.EscapeDataString(videoId)}", quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
            {
                return GetString(arr[0], "rating");
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return null;
    }

    public async Task<bool> RateVideoAsync(string videoId, string rating, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || !YouTubeUrlHelper.IsValidVideoId(videoId)) return false;
        string safeRating = rating is "like" or "dislike" ? rating : "none";
        return await SendAuthorizedWriteStatusAsync(HttpMethod.Post, $"videos/rate?id={Uri.EscapeDataString(videoId)}&rating={safeRating}", quotaUnits: 50, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SendAuthorizedWriteStatusAsync(HttpMethod method, string relativeUrl, int quotaUnits, CancellationToken cancellationToken)
    {
        string? token = await _authService.GetValidAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(method, $"{ApiBaseUrl}/{relativeUrl}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    string? refreshed = await _authService.ForceRefreshAccessTokenAsync(cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(refreshed))
                    {
                        token = refreshed;
                        continue;
                    }
                }
                if (resp.IsSuccessStatusCode)
                {
                    if (quotaUnits > 0) _quotaTracker.RecordDefaultUnits(quotaUnits);
                    return true;
                }
                LumiereDiagnosticsLogger.Log($"[YouTubeApi] {method.Method} {relativeUrl} failed HTTP {(int)resp.StatusCode}");
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                return false;
            }
        }
        return false;
    }

    public async Task<string?> SubscribeToChannelAsync(string channelId, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || string.IsNullOrWhiteSpace(channelId)) return null;
        string body = JsonSerializer.Serialize(new
        {
            snippet = new { resourceId = new { kind = "youtube#channel", channelId = channelId.Trim() } }
        });
        string? json = await SendWriteAsync(HttpMethod.Post, "subscriptions?part=snippet", body, quotaUnits: 50, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return GetString(doc.RootElement, "id");
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    public Task<bool> UnsubscribeAsync(string subscriptionId, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || string.IsNullOrWhiteSpace(subscriptionId)) return Task.FromResult(false);
        return SendAuthorizedWriteStatusAsync(HttpMethod.Delete, $"subscriptions?id={Uri.EscapeDataString(subscriptionId.Trim())}", quotaUnits: 50, cancellationToken);
    }

    public async Task<bool> AddVideoToPlaylistAsync(string playlistId, string videoId, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || string.IsNullOrWhiteSpace(playlistId) || !YouTubeUrlHelper.IsValidVideoId(videoId)) return false;
        string body = JsonSerializer.Serialize(new
        {
            snippet = new { playlistId = playlistId.Trim(), resourceId = new { kind = "youtube#video", videoId = videoId.Trim() } }
        });
        string? json = await SendWriteAsync(HttpMethod.Post, "playlistItems?part=snippet", body, quotaUnits: 50, cancellationToken).ConfigureAwait(false);
        return !string.IsNullOrWhiteSpace(json);
    }

    public Task<bool> RemovePlaylistItemAsync(string playlistItemId, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || string.IsNullOrWhiteSpace(playlistItemId)) return Task.FromResult(false);
        return SendAuthorizedWriteStatusAsync(HttpMethod.Delete, $"playlistItems?id={Uri.EscapeDataString(playlistItemId.Trim())}", quotaUnits: 50, cancellationToken);
    }

    public async Task<YouTubeCommentItem?> PostCommentAsync(string videoId, string text, CancellationToken cancellationToken = default)
    {
        if (!_authService.IsSignedIn || !_authService.HasWriteScope || !YouTubeUrlHelper.IsValidVideoId(videoId) || string.IsNullOrWhiteSpace(text)) return null;
        string body = JsonSerializer.Serialize(new
        {
            snippet = new
            {
                videoId = videoId.Trim(),
                topLevelComment = new { snippet = new { textOriginal = text.Trim() } }
            }
        });
        string? json = await SendWriteAsync(HttpMethod.Post, "commentThreads?part=snippet", body, quotaUnits: 50, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (TryGetObject(doc.RootElement, "snippet", out JsonElement snip) &&
                TryGetObject(snip, "topLevelComment", out JsonElement tlc))
            {
                YouTubeCommentItem? comment = ParseComment(tlc, isReply: false);
                if (comment != null) comment.ThreadId = GetString(doc.RootElement, "id") ?? comment.Id;
                return comment;
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return null;
    }

    private async Task EnrichChannelAvatarsAsync(List<YouTubeVideoItem> videos, CancellationToken cancellationToken)
    {
        if (videos.Count == 0 || CurrentDataTier == YouTubeDataTier.ProxySignedOut) return;
        List<string> missingIds = videos
            .Where(v => string.IsNullOrWhiteSpace(v.ChannelAvatarUrl) && !string.IsNullOrWhiteSpace(v.ChannelId))
            .Select(v => v.ChannelId)
            .Distinct(StringComparer.Ordinal)
            .Take(50)
            .ToList();
        if (missingIds.Count == 0) return;

        var avatarMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var toFetch = new List<string>();
        foreach (string id in missingIds)
        {
            if (TryGetCache($"av|{id}", out string? cachedAv) && !string.IsNullOrWhiteSpace(cachedAv))
            {
                avatarMap[id] = cachedAv;
            }
            else
            {
                toFetch.Add(id);
            }
        }

        if (toFetch.Count > 0)
        {
            string query = $"part=snippet&id={Uri.EscapeDataString(string.Join(',', toFetch))}";
            string? json = await SendGetAsync("channels", query, quotaUnits: 1, isSearch: false, allowProxy: false, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                foreach (YouTubeChannelItem ch in ParseChannelsResponse(json))
                {
                    if (!string.IsNullOrWhiteSpace(ch.Id) && !string.IsNullOrWhiteSpace(ch.AvatarUrl))
                    {
                        avatarMap[ch.Id] = ch.AvatarUrl;
                        SetCache($"av|{ch.Id}", ch.AvatarUrl, TimeSpan.FromHours(12));
                    }
                }
            }
        }

        foreach (YouTubeVideoItem v in videos)
        {
            if (string.IsNullOrWhiteSpace(v.ChannelAvatarUrl) && avatarMap.TryGetValue(v.ChannelId, out string? av))
            {
                v.ChannelAvatarUrl = av;
            }
        }
    }

    private async Task<string?> SendGetAsync(
        string endpoint,
        string query,
        int quotaUnits,
        bool isSearch,
        bool allowProxy,
        CancellationToken cancellationToken)
    {
        string? bearerToken = _authService.IsSignedIn
            ? await _authService.GetValidAccessTokenAsync(cancellationToken).ConfigureAwait(false)
            : null;
        string userApiKey = _authService.GetUserApiKey();

        for (int attempt = 0; attempt < 2; attempt++)
        {
            HttpRequestMessage req;
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/{endpoint}?{query}");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }
            else if (!string.IsNullOrWhiteSpace(userApiKey))
            {
                req = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/{endpoint}?{query}&key={Uri.EscapeDataString(userApiKey)}");
            }
            else if (allowProxy && _configService.Config.UseProxy && !string.IsNullOrWhiteSpace(_configService.Config.ProxyBaseUrl))
            {
                string baseUrl = _configService.Config.ProxyBaseUrl.TrimEnd('/');
                req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/youtube/{endpoint}?{query}");
                if (!string.IsNullOrWhiteSpace(_configService.Config.ProxyAppToken))
                {
                    req.Headers.TryAddWithoutValidation("X-Lumiere-App-Token", _configService.Config.ProxyAppToken);
                }
            }
            else
            {
                return null;
            }

            using (req)
            {
                try
                {
                    using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.Unauthorized && !string.IsNullOrWhiteSpace(bearerToken) && attempt == 0)
                    {
                        string? refreshed = await _authService.ForceRefreshAccessTokenAsync(cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(refreshed))
                        {
                            bearerToken = refreshed;
                            continue;
                        }
                    }

                    if (!resp.IsSuccessStatusCode)
                    {
                        string errBody = string.Empty;
                        try
                        {
                            errBody = await ReadCappedStringAsync(resp.Content, 4096, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                        }

                        (string reason, string message) = ParseGoogleApiError(errBody);
                        string activeTier = !string.IsNullOrWhiteSpace(bearerToken)
                            ? "OAuth"
                            : !string.IsNullOrWhiteSpace(userApiKey)
                                ? "UserApiKey"
                                : "Proxy";
                        LumiereDiagnosticsLogger.Log(
                            $"[YouTubeApi] HTTP {(int)resp.StatusCode} endpoint={endpoint} tier={activeTier} reason={reason} msg={message}");

                        if (endpoint is "videos" or "search")
                        {
                            string friendly = FormatFriendlyApiError(resp.StatusCode, activeTier, reason, message);
                            if (!string.IsNullOrEmpty(friendly))
                            {
                                throw new InvalidOperationException(friendly);
                            }
                        }

                        return null;
                    }

                    if (isSearch) _quotaTracker.RecordSearchCall();
                    else if (quotaUnits > 0) _quotaTracker.RecordDefaultUnits(quotaUnits);

                    return await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                    return null;
                }
            }
        }
        return null;
    }

    private async Task<string?> SendWriteAsync(HttpMethod method, string relativeUrl, string jsonBody, int quotaUnits, CancellationToken cancellationToken)
    {
        string? token = await _authService.GetValidAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var req = new HttpRequestMessage(method, $"{ApiBaseUrl}/{relativeUrl}")
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string errBody = string.Empty;
                try { errBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                (string reason, string message) = ParseGoogleApiError(errBody);
                LumiereDiagnosticsLogger.Log($"[YouTubeApi] WRITE {method.Method} {relativeUrl} HTTP {(int)resp.StatusCode} reason={reason} msg={message}");
                return null;
            }
            if (quotaUnits > 0) _quotaTracker.RecordDefaultUnits(quotaUnits);
            return await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    private static (List<YouTubeVideoItem> Videos, string? NextPageToken, int Total) ParseVideosResponse(string json)
    {
        var list = new List<YouTubeVideoItem>();
        string? nextPage = null;
        int total = 0;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pi))
            {
                total = GetInt(pi, "totalResults");
            }

            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string? id = GetString(item, "id");
                    if (string.IsNullOrWhiteSpace(id) || !TryGetObject(item, "snippet", out JsonElement snippet)) continue;
                    YouTubeVideoItem v = ParseVideoSnippetOnly(id, snippet);

                    if (TryGetObject(item, "contentDetails", out JsonElement cd))
                    {
                        v.DurationIso = GetString(cd, "duration") ?? string.Empty;
                        v.DurationSeconds = YouTubeUrlHelper.ParseIsoDurationSeconds(v.DurationIso);
                        v.DurationText = v.DurationSeconds > 0 ? YouTubeUrlHelper.FormatSeconds(v.DurationSeconds) : string.Empty;
                    }

                    if (TryGetObject(item, "statistics", out JsonElement st))
                    {
                        v.ViewCount = GetLong(st, "viewCount");
                        v.LikeCount = GetLong(st, "likeCount");
                        v.CommentCount = GetLong(st, "commentCount");
                    }

                    if (TryGetObject(item, "status", out JsonElement status) &&
                        status.TryGetProperty("embeddable", out JsonElement embEl))
                    {
                        v.IsEmbeddable = embEl.ValueKind != JsonValueKind.False;
                    }

                    if (TryGetObject(item, "liveStreamingDetails", out JsonElement live))
                    {
                        v.ActiveLiveChatId = GetString(live, "activeLiveChatId") ?? string.Empty;
                        long concurrent = GetLong(live, "concurrentViewers");
                        if (concurrent > 0) v.ConcurrentViewers = concurrent;
                    }

                    long displayCount = v.IsLive && v.ConcurrentViewers > 0 ? v.ConcurrentViewers : v.ViewCount;
                    v.IsShort = YouTubeUrlHelper.IsShortCandidate(v.DurationSeconds, v.IsLive);
                    v.ViewsText = YouTubeUrlHelper.FormatCompactCount(displayCount);
                    v.PublishedRelativeText = YouTubeUrlHelper.FormatRelativeTime(v.PublishedAtUtc);
                    v.MetaLine = YouTubeUrlHelper.BuildVideoMetaLine(displayCount, v.PublishedAtUtc, v.IsLive, v.IsUpcoming);
                    list.Add(v);
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return (list, nextPage, total);
    }

    private static YouTubeVideoItem ParseVideoSnippetOnly(string id, JsonElement snippet)
    {
        string liveContent = GetString(snippet, "liveBroadcastContent") ?? "none";
        DateTimeOffset? published = TryGetDate(snippet, "publishedAt");
        return new YouTubeVideoItem
        {
            Id = id,
            Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty),
            Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty),
            ChannelId = GetString(snippet, "channelId") ?? string.Empty,
            ChannelTitle = WebUtility.HtmlDecode(GetString(snippet, "channelTitle") ?? string.Empty),
            ThumbnailUrl = ExtractThumbnailUrl(snippet),
            CategoryId = GetString(snippet, "categoryId") ?? string.Empty,
            PublishedAtUtc = published,
            PublishedRelativeText = YouTubeUrlHelper.FormatRelativeTime(published),
            IsLive = string.Equals(liveContent, "live", StringComparison.OrdinalIgnoreCase),
            IsUpcoming = string.Equals(liveContent, "upcoming", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static List<YouTubeChannelItem> ParseChannelsResponse(string json)
    {
        var list = new List<YouTubeChannelItem>();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string? id = GetString(item, "id");
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    var ch = new YouTubeChannelItem { Id = id };

                    if (TryGetObject(item, "snippet", out JsonElement snippet))
                    {
                        ch.Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty);
                        ch.Handle = GetString(snippet, "customUrl") ?? string.Empty;
                        ch.Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty);
                        ch.AvatarUrl = ExtractThumbnailUrl(snippet);
                    }
                    if (TryGetObject(item, "statistics", out JsonElement st))
                    {
                        ch.SubscriberCount = GetLong(st, "subscriberCount");
                        ch.VideoCount = GetLong(st, "videoCount");
                        ch.ViewCount = GetLong(st, "viewCount");
                        ch.HiddenSubscriberCount = st.TryGetProperty("hiddenSubscriberCount", out JsonElement h) && h.ValueKind == JsonValueKind.True;
                        ch.SubscriberCountText = ch.HiddenSubscriberCount ? string.Empty : $"{YouTubeUrlHelper.FormatCompactCount(ch.SubscriberCount)} subscribers";
                        ch.VideoCountText = $"{YouTubeUrlHelper.FormatCompactCount(ch.VideoCount)} videos";
                    }
                    if (TryGetObject(item, "contentDetails", out JsonElement cd) &&
                        TryGetObject(cd, "relatedPlaylists", out JsonElement rel))
                    {
                        ch.UploadsPlaylistId = GetString(rel, "uploads") ?? YouTubeUrlHelper.ToChannelPlaylistId(id, "UU");
                    }
                    if (TryGetObject(item, "brandingSettings", out JsonElement br) &&
                        TryGetObject(br, "image", out JsonElement img))
                    {
                        ch.BannerUrl = GetString(img, "bannerExternalUrl") ?? string.Empty;
                    }
                    list.Add(ch);
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return list;
    }

    private static YouTubePagedResult<YouTubePlaylistItem> ParsePlaylistsResponse(string json)
    {
        var list = new List<YouTubePlaylistItem>();
        string? nextPage = null;
        int total = 0;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            nextPage = GetString(doc.RootElement, "nextPageToken");
            if (TryGetObject(doc.RootElement, "pageInfo", out JsonElement pi)) total = GetInt(pi, "totalResults");
            if (doc.RootElement.TryGetProperty("items", out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in arr.EnumerateArray())
                {
                    string? id = GetString(item, "id");
                    if (string.IsNullOrWhiteSpace(id) || !TryGetObject(item, "snippet", out JsonElement snippet)) continue;
                    var pl = new YouTubePlaylistItem
                    {
                        Id = id,
                        Title = WebUtility.HtmlDecode(GetString(snippet, "title") ?? string.Empty),
                        Description = WebUtility.HtmlDecode(GetString(snippet, "description") ?? string.Empty),
                        ChannelId = GetString(snippet, "channelId") ?? string.Empty,
                        ChannelTitle = WebUtility.HtmlDecode(GetString(snippet, "channelTitle") ?? string.Empty),
                        ThumbnailUrl = ExtractThumbnailUrl(snippet)
                    };
                    if (TryGetObject(item, "contentDetails", out JsonElement cd)) pl.ItemCount = GetInt(cd, "itemCount");
                    if (TryGetObject(item, "status", out JsonElement st)) pl.PrivacyStatus = GetString(st, "privacyStatus") ?? string.Empty;
                    list.Add(pl);
                }
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return new YouTubePagedResult<YouTubePlaylistItem>(list, nextPage, total);
    }

    private static YouTubeCommentItem? ParseComment(JsonElement commentObj, bool isReply)
    {
        string? id = GetString(commentObj, "id");
        if (string.IsNullOrWhiteSpace(id) || !TryGetObject(commentObj, "snippet", out JsonElement s)) return null;
        long likes = GetLong(s, "likeCount");
        DateTimeOffset? pub = TryGetDate(s, "publishedAt");
        string authorChannelId = TryGetObject(s, "authorChannelId", out JsonElement aci) ? GetString(aci, "value") ?? string.Empty : string.Empty;
        return new YouTubeCommentItem
        {
            Id = id,
            AuthorName = GetString(s, "authorDisplayName") ?? "YouTube user",
            AuthorAvatarUrl = GetString(s, "authorProfileImageUrl") ?? string.Empty,
            AuthorChannelId = authorChannelId,
            Text = GetString(s, "textOriginal") ?? GetString(s, "textDisplay") ?? string.Empty,
            LikeCount = likes,
            LikeCountText = likes > 0 ? YouTubeUrlHelper.FormatCompactCount(likes) : string.Empty,
            PublishedAtUtc = pub,
            PublishedRelativeText = YouTubeUrlHelper.FormatRelativeTime(pub),
            IsReply = isReply
        };
    }

    private static string ExtractThumbnailUrl(JsonElement snippet)
    {
        if (!TryGetObject(snippet, "thumbnails", out JsonElement thumbs)) return string.Empty;
        string[] order = ["maxres", "standard", "high", "medium", "default"];
        foreach (string key in order)
        {
            if (TryGetObject(thumbs, key, out JsonElement t))
            {
                string? url = GetString(t, "url");
                if (!string.IsNullOrWhiteSpace(url)) return url;
            }
        }
        return string.Empty;
    }

    private static IReadOnlyList<YouTubeCategoryItem> GetFallbackCategories() => new YouTubeCategoryItem[]
    {
        new("0", "All"),
        new("10", "Music"),
        new("20", "Gaming"),
        new("25", "News & Politics"),
        new("17", "Sports"),
        new("24", "Entertainment"),
        new("28", "Science & Tech"),
        new("1", "Film & Animation")
    };

    private static string NormalizeRegion(string? regionCode)
    {
        if (string.IsNullOrWhiteSpace(regionCode) || string.Equals(regionCode, "auto", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string name = RegionInfo.CurrentRegion.TwoLetterISORegionName;
                if (!string.IsNullOrWhiteSpace(name) && name.Length == 2) return name.ToUpperInvariant();
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
            return "US";
        }
        return regionCode.Trim().ToUpperInvariant();
    }

    private static async Task<string> ReadCappedStringAsync(HttpContent content, int maxChars, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
        char[] buf = new char[maxChars];
        int read = await reader.ReadAsync(buf.AsMemory(0, maxChars), ct).ConfigureAwait(false);
        return read > 0 ? new string(buf, 0, read) : string.Empty;
    }

    private bool TryGetCache<T>(string key, out T? value) where T : class
    {
        _ = _trimToken;
        if (_cache.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAtUtc > DateTimeOffset.UtcNow && entry.Payload is T typed)
            {
                value = typed;
                return true;
            }
            if (entry.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                _cache.TryRemove(key, out _);
            }
        }
        value = null;
        return false;
    }

    private void SetCache(string key, object payload, TimeSpan ttl)
    {
        _cache[key] = (DateTimeOffset.UtcNow.Add(ttl), payload);
        PruneCacheIfNeeded();
    }

    internal int CacheCount => _cache.Count;

    internal void SeedCacheForTest(string key, object payload, DateTimeOffset expiresAtUtc)
    {
        _cache[key] = (expiresAtUtc, payload);
        PruneCacheIfNeeded();
    }

    internal bool HasCacheKeyForTest(string key) => _cache.ContainsKey(key);

    private void PruneCacheIfNeeded()
    {
        if (_cache.Count <= MaxCacheEntries)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (KeyValuePair<string, (DateTimeOffset ExpiresAtUtc, object Payload)> kv in _cache)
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
        foreach (string key in _cache
                     .OrderBy(kv => kv.Value.ExpiresAtUtc)
                     .Take(toRemove)
                     .Select(kv => kv.Key)
                     .ToList())
        {
            _cache.TryRemove(key, out _);
        }
    }

    private static (string Reason, string Message) ParseGoogleApiError(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (string.Empty, string.Empty);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!TryGetObject(doc.RootElement, "error", out JsonElement err))
            {
                return (string.Empty, json.Length > 180 ? json[..180] : json);
            }

            string msg = GetString(err, "message") ?? string.Empty;
            string reason = string.Empty;
            if (err.TryGetProperty("errors", out JsonElement errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
            {
                reason = GetString(errs[0], "reason") ?? string.Empty;
            }
            if (string.IsNullOrEmpty(reason) && err.TryGetProperty("details", out JsonElement details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement d in details.EnumerateArray())
                {
                    string? r = GetString(d, "reason");
                    if (!string.IsNullOrWhiteSpace(r))
                    {
                        reason = r;
                        break;
                    }
                }
            }
            return (reason, msg);
        }
        catch (JsonException)
        {
            return (string.Empty, json.Length > 180 ? json[..180] : json);
        }
    }

    private static string FormatFriendlyApiError(HttpStatusCode status, string activeTier, string reason, string message)
    {
        if (reason.Contains("quotaExceeded", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("quotaExceeded", StringComparison.OrdinalIgnoreCase))
        {
            return "YouTube Data API daily quota exceeded. Switch to Web mode or add your own API key in YouTube Settings.";
        }

        if (activeTier == "UserApiKey")
        {
            if (reason.Equals("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
                reason.Equals("keyInvalid", StringComparison.OrdinalIgnoreCase))
            {
                return "Your YouTube Data API v3 key is invalid (HTTP 400). Re-check it in YouTube Settings or clear it to use the built-in proxy.";
            }
            if (reason.Equals("accessNotConfigured", StringComparison.OrdinalIgnoreCase) ||
                reason.Equals("SERVICE_DISABLED", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("has not been used", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("is disabled", StringComparison.OrdinalIgnoreCase))
            {
                return "YouTube Data API v3 is not enabled on your Google Cloud project (HTTP 403). Enable it under APIs & Services → Library, wait ~1 min, and retry.";
            }
            if (reason.Contains("REFERRER", StringComparison.OrdinalIgnoreCase) ||
                reason.Equals("ipRefererBlocked", StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("API_KEY_SERVICE_BLOCKED", StringComparison.OrdinalIgnoreCase))
            {
                return "Your API key restrictions are blocking desktop requests (HTTP 403). Set Application restrictions to 'None' and allow 'YouTube Data API v3' in Google Cloud Console.";
            }
        }

        string detail = !string.IsNullOrWhiteSpace(reason) ? reason : (!string.IsNullOrWhiteSpace(message) ? message : status.ToString());
        return $"YouTube API request failed (HTTP {(int)status}: {detail}). Check YouTube Settings or switch to Web view.";
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement obj)
    {
        if (parent.TryGetProperty(name, out obj) && obj.ValueKind == JsonValueKind.Object) return true;
        obj = default;
        return false;
    }

    private static string? GetString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static int GetInt(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) return v;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv)) return sv;
        return 0;
    }

    private static long GetLong(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)) return v;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long sv)) return sv;
        return 0;
    }

    private static DateTimeOffset? TryGetDate(JsonElement parent, string name)
    {
        string? raw = GetString(parent, name);
        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dt)
            ? dt
            : null;
    }
}
