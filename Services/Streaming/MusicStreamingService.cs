using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Networking;

namespace LumiereMediaPlayer.Services.Streaming
{
    public struct OdesliProvider
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }

    public class MusicStreamingService : IMusicStreamingService
    {
        private static HttpClient ResolveDefaultClient() =>
            SharedHttpClients.Resolve("LumiereMusicStreaming", TimeSpan.FromSeconds(14));

        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
        private static readonly TimeSpan ChartSearchCacheTtl = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan LookupOdesliCacheTtl = TimeSpan.FromMinutes(20);
        private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(15);
        private const int MaxCacheEntries = 256;

        private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, string Payload, bool IsEmpty)> _responseCache =
            new(StringComparer.Ordinal);

        private static volatile bool _odesliDeprecated;
        private readonly HttpClient _httpClient;
        private readonly bool _isCustomClient;

        public MusicStreamingService()
        {
            _httpClient = ResolveDefaultClient();
            _isCustomClient = false;
        }

        internal MusicStreamingService(HttpClient httpClient)
        {
            _httpClient = httpClient ?? ResolveDefaultClient();
            _isCustomClient = httpClient != null;
        }

        private static readonly IDisposable _trimToken = Helpers.MemoryTrimHelper.RegisterTrimAction(
            "MusicStreamingService.ResponseCache",
            tier =>
            {
                if (tier >= Helpers.MemoryTrimTier.Deep) ClearCache();
            });

        internal static void ClearCache()
        {
            _responseCache.Clear();
            _odesliDeprecated = false;
        }

        private static string ResolveEffectiveCountry(string? country = null)
        {
            if (!string.IsNullOrWhiteSpace(country))
            {
                return RegionHelper.NormalizeIsoRegion(country).ToLowerInvariant();
            }
            return RegionHelper.GetDefaultDetectedRegion().ToLowerInvariant();
        }

        private async Task<string?> GetCachedStringAsync(string url, TimeSpan ttl, CancellationToken cancellationToken)
        {
            if (_responseCache.TryGetValue(url, out var cached) && DateTime.UtcNow < cached.ExpiresUtc)
            {
                return cached.IsEmpty ? null : cached.Payload;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode == HttpStatusCode.Unauthorized &&
                    url.Contains("api.song.link", StringComparison.OrdinalIgnoreCase))
                {
                    _odesliDeprecated = true;
                }
                CacheResponse(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                return null;
            }

            string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                CacheResponse(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                return null;
            }

            CacheResponse(url, body, ttl, isEmpty: false);
            return body;
        }

        private static void CacheResponse(string url, string body, TimeSpan ttl, bool isEmpty)
        {
            _ = _trimToken;
            if (_responseCache.Count >= MaxCacheEntries)
            {
                foreach (var key in _responseCache.Keys.Take(64).ToList())
                {
                    _responseCache.TryRemove(key, out _);
                }
            }
            _responseCache[url] = (DateTime.UtcNow.Add(ttl), body, isEmpty);
        }

        private Task<List<ITunesTrack>> SearchITunesInternalAsync(
            string query,
            string entity,
            int limit,
            string? attribute,
            string? country,
            CancellationToken cancellationToken)
            => SearchITunesInternalAsync(query, entity, limit, 0, attribute, country, cancellationToken);

        private async Task<List<ITunesTrack>> SearchITunesInternalAsync(
            string query,
            string entity,
            int limit,
            int offset,
            string? attribute,
            string? country,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<ITunesTrack>();

            string countryCode = ResolveEffectiveCountry(country);
            string encodedQuery = Uri.EscapeDataString(query.Trim());
            string attrParam = !string.IsNullOrWhiteSpace(attribute) ? $"&attribute={Uri.EscapeDataString(attribute)}" : string.Empty;
            string offsetParam = offset > 0 ? $"&offset={offset}" : string.Empty;
            string url = $"https://itunes.apple.com/search?term={encodedQuery}&entity={Uri.EscapeDataString(entity)}&country={countryCode}&limit={Math.Clamp(limit, 1, 100)}{offsetParam}{attrParam}";

            try
            {
                string? json = await GetCachedStringAsync(url, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return new List<ITunesTrack>();

                var data = JsonSerializer.Deserialize<ITunesResponse>(json, _jsonOptions);
                var results = data?.Results ?? new List<ITunesTrack>();

                if (entity.Equals("album", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var t in results)
                    {
                        t.TrackName = string.IsNullOrEmpty(t.TrackName) ? t.CollectionName : t.TrackName;
                        t.TrackViewUrl = string.IsNullOrEmpty(t.TrackViewUrl) ? t.CollectionViewUrl : t.TrackViewUrl;
                    }
                }
                else if (entity.Equals("musicArtist", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var t in results)
                    {
                        t.TrackName = string.IsNullOrEmpty(t.TrackName) ? t.ArtistName : t.TrackName;
                        t.TrackViewUrl = string.IsNullOrEmpty(t.TrackViewUrl) ? (t.ArtistLinkUrl ?? t.ArtistViewUrl) : t.TrackViewUrl;
                    }
                }
                else if (entity.Equals("mix", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var t in results)
                    {
                        t.TrackName = string.IsNullOrEmpty(t.TrackName) ? t.CollectionName : t.TrackName;
                        t.TrackViewUrl = string.IsNullOrEmpty(t.TrackViewUrl) ? t.CollectionViewUrl : t.TrackViewUrl;
                    }
                }
                else if (entity.Equals("musicVideo", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var t in results)
                    {
                        t.Kind ??= "music-video";
                    }
                }

                return results;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"iTunes Search ({entity}) Error: {ex.Message}");
                return new List<ITunesTrack>();
            }
        }

        public Task<List<ITunesTrack>> GetChartTracksAsync(string country = "", int limit = 50, CancellationToken cancellationToken = default)
            => FetchMarketingRssChartAsync(country, "songs", limit, cancellationToken);

        public Task<List<ITunesTrack>> GetChartAlbumsAsync(string country = "", int limit = 25, CancellationToken cancellationToken = default)
            => FetchMarketingRssChartAsync(country, "albums", limit, cancellationToken);

        private async Task<List<ITunesTrack>> FetchMarketingRssChartAsync(
            string country,
            string assetType,
            int limit,
            CancellationToken cancellationToken)
        {
            string countryCode = ResolveEffectiveCountry(country);
            int clampedLimit = Math.Clamp(limit, 1, 100);
            bool isAlbumFeed = string.Equals(assetType, "albums", StringComparison.OrdinalIgnoreCase);
            string url = $"https://rss.marketingtools.apple.com/api/v2/{countryCode}/music/most-played/{clampedLimit}/{assetType}.json";

            try
            {
                string? json = await GetCachedStringAsync(url, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json) && countryCode != "us")
                {
                    countryCode = "us";
                    url = $"https://rss.marketingtools.apple.com/api/v2/us/music/most-played/{clampedLimit}/{assetType}.json";
                    json = await GetCachedStringAsync(url, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                }

                if (!string.IsNullOrWhiteSpace(json))
                {
                    var feedResp = JsonSerializer.Deserialize<AppleRssFeedResponse>(json, _jsonOptions);
                    var chartItems = feedResp?.Feed?.Results;
                    if (chartItems != null && chartItems.Count > 0)
                    {
                        var ids = chartItems
                            .Select(r => r.Id)
                            .Where(id => !string.IsNullOrWhiteSpace(id) && long.TryParse(id, out _))
                            .Take(50)
                            .ToList();

                        var lookupById = new Dictionary<long, ITunesTrack>();
                        if (ids.Count > 0)
                        {
                            try
                            {
                                string lookupUrl = $"https://itunes.apple.com/lookup?id={string.Join(",", ids)}&country={countryCode}";
                                string? lookupJson = await GetCachedStringAsync(lookupUrl, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(lookupJson))
                                {
                                    var lookupData = JsonSerializer.Deserialize<ITunesResponse>(lookupJson, _jsonOptions);
                                    if (lookupData?.Results != null)
                                    {
                                        foreach (var item in lookupData.Results)
                                        {
                                            long key = isAlbumFeed ? (item.CollectionId ?? item.TrackId) : item.TrackId;
                                            if (key > 0)
                                            {
                                                if (isAlbumFeed)
                                                {
                                                    item.TrackName = string.IsNullOrEmpty(item.TrackName) ? item.CollectionName : item.TrackName;
                                                    item.TrackViewUrl = string.IsNullOrEmpty(item.TrackViewUrl) ? item.CollectionViewUrl : item.TrackViewUrl;
                                                }
                                                lookupById[key] = item;
                                            }
                                        }
                                    }
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception lookupEx)
                            {
                                System.Diagnostics.Debug.WriteLine($"iTunes RSS Chart Batch Lookup Warning: {lookupEx.Message}");
                            }
                        }

                        var tracks = new List<ITunesTrack>(chartItems.Count);
                        foreach (var r in chartItems)
                        {
                            if (long.TryParse(r.Id, out long parsedId) && lookupById.TryGetValue(parsedId, out var hydrated))
                            {
                                tracks.Add(hydrated);
                            }
                            else
                            {
                                long.TryParse(r.Id, out long rawId);
                                long.TryParse(r.ArtistId, out long rawArtistId);
                                tracks.Add(new ITunesTrack
                                {
                                    WrapperType = isAlbumFeed ? "collection" : "track",
                                    TrackId = isAlbumFeed ? 0 : rawId,
                                    CollectionId = isAlbumFeed && rawId > 0 ? rawId : null,
                                    ArtistId = rawArtistId > 0 ? rawArtistId : null,
                                    TrackName = r.Name ?? string.Empty,
                                    CollectionName = isAlbumFeed ? (r.Name ?? string.Empty) : string.Empty,
                                    ArtistName = r.ArtistName ?? string.Empty,
                                    ArtworkUrl100 = r.ArtworkUrl100,
                                    TrackViewUrl = r.Url,
                                    CollectionViewUrl = isAlbumFeed ? r.Url : null,
                                    ArtistLinkUrl = r.ArtistUrl,
                                    ReleaseDate = r.ReleaseDate,
                                    PrimaryGenreName = r.Genres?.FirstOrDefault()?.Name
                                });
                            }
                        }

                        if (tracks.Count > 0) return tracks;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Apple RSS Charts ({assetType}) Error: {ex.Message}");
            }

            return await SearchITunesInternalAsync("hits", isAlbumFeed ? "album" : "song", Math.Min(limit, 50), 0, null, countryCode, cancellationToken).ConfigureAwait(false);
        }

        public async Task<List<ITunesTrack>> GetGenreChartTracksAsync(
            string country,
            int genreId,
            string feedType = "topsongs",
            int limit = 50,
            CancellationToken cancellationToken = default)
        {
            if (genreId <= 0) return new List<ITunesTrack>();

            string countryCode = ResolveEffectiveCountry(country);
            int clampedLimit = Math.Clamp(limit, 10, 100);
            string safeFeed = string.Equals(feedType, "topalbums", StringComparison.OrdinalIgnoreCase) ? "topalbums" : "topsongs";
            string url = $"https://itunes.apple.com/{countryCode}/rss/{safeFeed}/limit={clampedLimit}/genre={genreId}/json";

            try
            {
                string? json = await GetCachedStringAsync(url, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json) && countryCode != "us")
                {
                    url = $"https://itunes.apple.com/us/rss/{safeFeed}/limit={clampedLimit}/genre={genreId}/json";
                    json = await GetCachedStringAsync(url, ChartSearchCacheTtl, cancellationToken).ConfigureAwait(false);
                }

                if (string.IsNullOrWhiteSpace(json)) return new List<ITunesTrack>();

                return ParseLegacyITunesGenreRss(json, isAlbumFeed: safeFeed == "topalbums");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"iTunes Genre RSS Error: {ex.Message}");
                return new List<ITunesTrack>();
            }
        }

        internal static List<ITunesTrack> ParseLegacyITunesGenreRss(string json, bool isAlbumFeed)
        {
            var results = new List<ITunesTrack>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("feed", out var feedEl) ||
                !feedEl.TryGetProperty("entry", out var entryEl))
            {
                return results;
            }

            IEnumerable<JsonElement> entries = entryEl.ValueKind == JsonValueKind.Array
                ? entryEl.EnumerateArray()
                : (entryEl.ValueKind == JsonValueKind.Object ? new[] { entryEl } : Array.Empty<JsonElement>());

            foreach (var item in entries)
            {
                string title = ReadRssLabel(item, "im:name");
                if (string.IsNullOrWhiteSpace(title)) continue;

                string artist = ReadRssLabel(item, "im:artist");
                string rights = ReadRssLabel(item, "rights");
                string releaseDate = ReadRssLabel(item, "im:releaseDate");

                string albumName = string.Empty;
                if (item.TryGetProperty("im:collection", out var colEl))
                {
                    albumName = ReadRssLabel(colEl, "im:name");
                }
                if (isAlbumFeed && string.IsNullOrWhiteSpace(albumName)) albumName = title;

                string? artwork = null;
                if (item.TryGetProperty("im:image", out var imgEl))
                {
                    if (imgEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var img in imgEl.EnumerateArray())
                        {
                            if (img.TryGetProperty("label", out var l) && !string.IsNullOrWhiteSpace(l.GetString()))
                                artwork = l.GetString();
                        }
                    }
                    else if (imgEl.TryGetProperty("label", out var singleImg))
                    {
                        artwork = singleImg.GetString();
                    }
                }
                if (!string.IsNullOrWhiteSpace(artwork))
                {
                    artwork = Regex.Replace(artwork, @"/\d+x\d+bb\.", "/600x600bb.");
                }

                string? viewUrl = null;
                string? previewUrl = null;
                int? durationMs = null;

                if (item.TryGetProperty("link", out var linkEl))
                {
                    IEnumerable<JsonElement> links = linkEl.ValueKind == JsonValueKind.Array
                        ? linkEl.EnumerateArray()
                        : (linkEl.ValueKind == JsonValueKind.Object ? new[] { linkEl } : Array.Empty<JsonElement>());

                    foreach (var l in links)
                    {
                        if (!l.TryGetProperty("attributes", out var attrs)) continue;
                        string rel = attrs.TryGetProperty("rel", out var relEl) ? relEl.GetString() ?? "" : "";
                        string href = attrs.TryGetProperty("href", out var hrefEl) ? hrefEl.GetString() ?? "" : "";
                        if (rel.Equals("alternate", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(href))
                        {
                            viewUrl ??= href;
                        }
                        else if (rel.Equals("enclosure", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(href))
                        {
                            previewUrl ??= href;
                            if (l.TryGetProperty("im:duration", out var durEl) &&
                                durEl.TryGetProperty("label", out var durLbl) &&
                                int.TryParse(durLbl.GetString(), out int parsedDur))
                            {
                                durationMs = parsedDur;
                            }
                        }
                    }
                }

                long parsedId = 0;
                if (item.TryGetProperty("id", out var idEl) &&
                    idEl.TryGetProperty("attributes", out var idAttrs) &&
                    idAttrs.TryGetProperty("im:id", out var imIdEl))
                {
                    long.TryParse(imIdEl.GetString(), out parsedId);
                }

                long? parsedArtistId = null;
                string? artistUrl = null;
                if (item.TryGetProperty("im:artist", out var artistObj) &&
                    artistObj.TryGetProperty("attributes", out var artistAttrs) &&
                    artistAttrs.TryGetProperty("href", out var artistHref))
                {
                    artistUrl = artistHref.GetString();
                    var m = Regex.Match(artistUrl ?? "", @"/id(\d+)");
                    if (!m.Success) m = Regex.Match(artistUrl ?? "", @"/(\d+)(?:\?|$)");
                    if (m.Success && long.TryParse(m.Groups[1].Value, out long aid)) parsedArtistId = aid;
                }

                long? parsedCollectionId = null;
                if (!string.IsNullOrWhiteSpace(viewUrl))
                {
                    var cm = Regex.Match(viewUrl, @"/album/[^/]+/(\d+)");
                    if (cm.Success && long.TryParse(cm.Groups[1].Value, out long cid)) parsedCollectionId = cid;
                }

                string? genreName = null;
                if (item.TryGetProperty("category", out var catEl) &&
                    catEl.TryGetProperty("attributes", out var catAttrs) &&
                    catAttrs.TryGetProperty("label", out var catLbl))
                {
                    genreName = catLbl.GetString();
                }

                results.Add(new ITunesTrack
                {
                    WrapperType = isAlbumFeed ? "collection" : "track",
                    TrackId = isAlbumFeed ? 0 : parsedId,
                    CollectionId = isAlbumFeed && parsedId > 0 ? parsedId : parsedCollectionId,
                    ArtistId = parsedArtistId,
                    TrackName = title,
                    ArtistName = artist,
                    CollectionName = albumName,
                    ArtworkUrl100 = artwork,
                    PreviewUrl = previewUrl,
                    TrackTimeMillis = durationMs,
                    TrackViewUrl = viewUrl,
                    CollectionViewUrl = isAlbumFeed ? viewUrl : null,
                    ArtistLinkUrl = artistUrl,
                    ReleaseDate = releaseDate,
                    PrimaryGenreName = genreName,
                    Copyright = string.IsNullOrWhiteSpace(rights) ? null : rights
                });
            }

            return results;
        }

        private static string ReadRssLabel(JsonElement obj, string propName)
        {
            if (obj.TryGetProperty(propName, out var child) &&
                child.TryGetProperty("label", out var labelEl))
            {
                return labelEl.GetString() ?? string.Empty;
            }
            return string.Empty;
        }

        public Task<List<ITunesTrack>> GetTopTracksAsync(int limit = 150)
        {
            return SearchITunesInternalAsync("hits", "song", limit, 0, null, null, CancellationToken.None);
        }

        public Task<List<ITunesTrack>> SearchTracksAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync(query, "song", limit, 0, null, null, CancellationToken.None);
        }

        public Task<List<ITunesTrack>> SearchMusicAsync(string query, string entity = "song", int limit = 50, string? attribute = null, CancellationToken cancellationToken = default)
        {
            return SearchITunesInternalAsync(query, entity, limit, 0, attribute, null, cancellationToken);
        }

        public Task<List<ITunesTrack>> SearchMusicRegionalAsync(
            string query,
            string entity = "song",
            string country = "",
            int limit = 30,
            int offset = 0,
            string? attribute = null,
            CancellationToken cancellationToken = default)
        {
            return SearchITunesInternalAsync(query, entity, limit, offset, attribute, country, cancellationToken);
        }

        public Task<List<ITunesTrack>> SearchMusicVideosAsync(string query, string country = "", int limit = 10, CancellationToken cancellationToken = default)
        {
            return SearchITunesInternalAsync(query, "musicVideo", limit, 0, null, country, cancellationToken);
        }

        public Task<List<ITunesTrack>> SearchAlbumsAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync(query, "album", limit, 0, null, null, CancellationToken.None);
        }

        public Task<List<ITunesTrack>> SearchArtistsAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync(query, "musicArtist", limit, 0, null, null, CancellationToken.None);
        }

        public async Task<List<ITunesTrack>> LookupCollectionTracksAsync(string collectionId, string country = "", int limit = 25, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(collectionId)) return new List<ITunesTrack>();
            return await LookupByIdInternalAsync(collectionId, "song", country, limit, cancellationToken).ConfigureAwait(false);
        }

        public async Task<List<ITunesTrack>> LookupArtistTopTracksAsync(string artistId, string country = "", int limit = 15, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artistId)) return new List<ITunesTrack>();
            return await LookupByIdInternalAsync(artistId, "song", country, limit, cancellationToken).ConfigureAwait(false);
        }

        public async Task<List<ITunesTrack>> LookupArtistDiscographyAsync(string artistId, string country = "", int albumLimit = 20, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artistId)) return new List<ITunesTrack>();
            return await LookupByIdInternalAsync(artistId, "album", country, albumLimit, cancellationToken).ConfigureAwait(false);
        }

        private async Task<List<ITunesTrack>> LookupByIdInternalAsync(string id, string entity, string country, int limit, CancellationToken cancellationToken)
        {
            string cleanId = id.Trim();
            if (!long.TryParse(cleanId, out _)) return new List<ITunesTrack>();

            string countryCode = ResolveEffectiveCountry(country);
            string url = $"https://itunes.apple.com/lookup?id={Uri.EscapeDataString(cleanId)}&entity={Uri.EscapeDataString(entity)}&country={countryCode}&limit={Math.Clamp(limit, 1, 50)}";

            try
            {
                string? json = await GetCachedStringAsync(url, LookupOdesliCacheTtl, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return new List<ITunesTrack>();

                var data = JsonSerializer.Deserialize<ITunesResponse>(json, _jsonOptions);
                if (data?.Results == null) return new List<ITunesTrack>();

                if (entity.Equals("album", StringComparison.OrdinalIgnoreCase))
                {
                    return data.Results
                        .Where(t => string.Equals(t.WrapperType, "collection", StringComparison.OrdinalIgnoreCase) && t.CollectionId is > 0)
                        .Select(t =>
                        {
                            t.TrackName = string.IsNullOrEmpty(t.TrackName) ? t.CollectionName : t.TrackName;
                            t.TrackViewUrl = string.IsNullOrEmpty(t.TrackViewUrl) ? t.CollectionViewUrl : t.TrackViewUrl;
                            return t;
                        })
                        .Take(limit)
                        .ToList();
                }

                return data.Results
                    .Where(t => string.Equals(t.WrapperType, "track", StringComparison.OrdinalIgnoreCase) && t.TrackId > 0)
                    .Take(limit)
                    .ToList();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"iTunes Lookup Error: {ex.Message}");
                return new List<ITunesTrack>();
            }
        }

        public Task<List<OdesliProvider>> GetStreamingLinksAsync(string trackViewUrl)
        {
            return GetStreamingLinksAsync(trackViewUrl, CancellationToken.None);
        }

        public async Task<List<OdesliProvider>> GetStreamingLinksAsync(string trackViewUrl, CancellationToken cancellationToken)
        {
            var providers = new List<OdesliProvider>();
            if (string.IsNullOrWhiteSpace(trackViewUrl) || _odesliDeprecated) return providers;

            // Default public production client avoids hitting retired Odesli endpoint (HTTP 401 PUBLIC_API_ACCESS_DEPRECATED).
            if (!_isCustomClient) return providers;

            string countryCode = ResolveEffectiveCountry(null).ToUpperInvariant();
            try
            {
                var encodedUrl = Uri.EscapeDataString(trackViewUrl);
                var odesliUrl = $"https://api.song.link/v1-alpha.1/links?url={encodedUrl}&userCountry={countryCode}";
                var response = await GetCachedStringAsync(odesliUrl, LookupOdesliCacheTtl, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(response)) return providers;

                using var document = JsonDocument.Parse(response);
                if (document.RootElement.TryGetProperty("linksByPlatform", out var linksByPlatform))
                {
                    string[] platforms = { "spotify", "youtube", "appleMusic", "deezer", "soundcloud", "youtubeMusic", "amazonMusic", "tidal" };
                    foreach (var platform in platforms)
                    {
                        if (linksByPlatform.TryGetProperty(platform, out var platformElement) &&
                            platformElement.TryGetProperty("url", out var urlElement))
                        {
                            string? resolved = urlElement.GetString();
                            if (!string.IsNullOrWhiteSpace(resolved))
                            {
                                providers.Add(new OdesliProvider
                                {
                                    Name = platform,
                                    Url = resolved
                                });
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Odesli Links Error: {ex.Message}");
            }
            return providers;
        }

        public async Task<List<ITunesTrack>> SearchPlaylistsAsync(string query, int limit = 150)
        {
            var results = await SearchITunesInternalAsync(query, "mix", limit, 0, null, null, CancellationToken.None).ConfigureAwait(false);
            if (results.Count > 0) return results;

            return await SearchITunesInternalAsync($"{query} playlist", "album", limit, 0, null, null, CancellationToken.None).ConfigureAwait(false);
        }

        public Task<List<ITunesTrack>> SearchProducersAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync($"{query} producer", "song", limit, 0, null, null, CancellationToken.None);
        }

        public Task<List<ITunesTrack>> SearchLyricistsAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync($"{query} lyricist", "song", limit, 0, null, null, CancellationToken.None);
        }

        public Task<List<ITunesTrack>> SearchComposersAsync(string query, int limit = 150)
        {
            return SearchITunesInternalAsync(query, "song", limit, 0, "composerTerm", null, CancellationToken.None);
        }
    }
}
