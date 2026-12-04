using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.Services.Streaming
{
    public partial class WatchmodeService : IWatchmodeService
    {
        private static string ApiKey => "";
        private const string BaseUrl = "https://api.watchmode.com/v1";

        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

        private static readonly TimeSpan ShortSearchCacheTtl = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(20);
        private static readonly TimeSpan NegativeResolveTtl = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan DetailsCacheTtl = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan ChangesCacheTtl = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan StaticMetadataCacheTtl = TimeSpan.FromHours(6);

        private static readonly ConcurrentDictionary<int, (string? ImdbId, string? TmdbId, string? Type)> IdMap = new();
        private static readonly ConcurrentDictionary<(int TmdbId, string MediaType), int> ReverseIdMap = new();
        private static readonly ConcurrentDictionary<string, DateTime> NegativeResolveCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, DateTime> UnsupportedRegionFilterCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<int, (DateTime ExpiresUtc, List<WatchmodeSource> Sources)> _detailsSourcesCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime CachedAt, List<WatchmodeLiveEvent> Events)> _liveEventsCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, List<WatchmodeLiveSource>> _eventSourcesCache = new();

        private readonly ITmdbService _tmdbService;

        public WatchmodeService() : this(null)
        {
        }

        [ActivatorUtilitiesConstructor]
        public WatchmodeService(ITmdbService? tmdbService)
        {
            _tmdbService = tmdbService ?? ResolveDefaultTmdbService();
        }

        private static ITmdbService ResolveDefaultTmdbService()
        {
            try
            {
                if (App.Services?.GetService(typeof(ITmdbService)) is ITmdbService svc)
                {
                    return svc;
                }
            }
            catch
            {
                // Unit tests or standalone construction before DI initializes
            }
            return new TmdbService();
        }

        internal static void ClearMetadataCaches()
        {
            IdMap.Clear();
            ReverseIdMap.Clear();
            NegativeResolveCache.Clear();
            UnsupportedRegionFilterCache.Clear();
            _detailsSourcesCache.Clear();
        }

        private static bool IsUnsupportedRegionFilter(string? region)
        {
            if (string.IsNullOrWhiteSpace(region)) return false;
            if (UnsupportedRegionFilterCache.TryGetValue(region, out DateTime expiresUtc))
            {
                if (DateTime.UtcNow < expiresUtc) return true;
                UnsupportedRegionFilterCache.TryRemove(region, out _);
            }
            return false;
        }

        private static void MarkUnsupportedRegionFilter(string? region)
        {
            if (string.IsNullOrWhiteSpace(region)) return;
            PruneDictionary(UnsupportedRegionFilterCache, maxEntries: 128, pruneCount: 32);
            UnsupportedRegionFilterCache[region] = DateTime.UtcNow.Add(StaticMetadataCacheTtl);
        }

        private static void PruneDictionary<TKey, TValue>(ConcurrentDictionary<TKey, TValue> dictionary, int maxEntries = 500, int pruneCount = 100)
            where TKey : notnull
        {
            if (dictionary.Count <= maxEntries) return;
            foreach (var key in dictionary.Keys.Take(pruneCount).ToList())
            {
                dictionary.TryRemove(key, out _);
            }
        }

        private static string NormalizeMediaBucket(string? type)
        {
            if (IsTvMediaType(type)) return "tv";
            if (!string.IsNullOrWhiteSpace(type) &&
                (string.Equals(type, "movie", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "short_film", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(type, "tv_movie", StringComparison.OrdinalIgnoreCase)))
            {
                return "movie";
            }
            return string.Empty;
        }

        private static void CacheId(int id, (string? ImdbId, string? TmdbId, string? Type) value)
        {
            if (id <= 0) return;
            PruneDictionary(IdMap);
            IdMap[id] = value;

            var cleanTmdbId = GetCleanTmdbId(value.TmdbId);
            if (cleanTmdbId.HasValue && cleanTmdbId.Value > 0)
            {
                PruneDictionary(ReverseIdMap);
                string bucket = NormalizeMediaBucket(value.Type);
                ReverseIdMap[(cleanTmdbId.Value, bucket)] = id;
                if (!string.IsNullOrEmpty(bucket))
                {
                    ReverseIdMap.TryAdd((cleanTmdbId.Value, string.Empty), id);
                }
            }
        }

        private static (int NumericWatchmodeId, int TmdbId, string MediaType) ParseTitleId(string? titleId)
        {
            if (string.IsNullOrWhiteSpace(titleId)) return (0, -1, string.Empty);

            if (titleId.StartsWith("tmdb_tv-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(titleId.AsSpan(8), out int tvTmdbId))
            {
                return (0, tvTmdbId, "tv");
            }

            if (titleId.StartsWith("tmdb_movie-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(titleId.AsSpan(11), out int movieTmdbId))
            {
                return (0, movieTmdbId, "movie");
            }

            if (titleId.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(titleId.AsSpan(5), out int genericTmdbId))
            {
                return (0, genericTmdbId, string.Empty);
            }

            if (int.TryParse(titleId, out int numericId))
            {
                return (numericId, -1, string.Empty);
            }

            return (0, -1, string.Empty);
        }

        private static int? GetCleanTmdbId(string? tmdbIdStr)
        {
            if (string.IsNullOrEmpty(tmdbIdStr)) return null;
            var parts = tmdbIdStr.Split('/');
            if (parts.Length > 1 && int.TryParse(parts[1], out int idVal))
            {
                return idVal;
            }
            if (int.TryParse(tmdbIdStr, out int idValRaw))
            {
                return idValRaw;
            }
            return null;
        }

        private static async Task<string> GetEffectiveRegionAsync(string? region)
        {
            if (string.IsNullOrWhiteSpace(region))
            {
                return await RegionHelper.GetCurrentRegionAsync().ConfigureAwait(false);
            }
            return RegionHelper.NormalizeIsoRegion(region);
        }

        private async Task<List<WatchmodeTitle>> ListTitlesWithRegionFallbackAsync(string baseQuery, string effectiveRegion)
        {
            bool tryRegionFilter = !string.IsNullOrEmpty(effectiveRegion) && !IsUnsupportedRegionFilter(effectiveRegion);
            if (tryRegionFilter)
            {
                string query = $"{baseQuery}&regions={effectiveRegion}";
                var (hadValidJson, filteredResults) = await FetchTitleListCoreAsync(
                    $"watchmode/list-titles/?{query}",
                    $"{BaseUrl}/list-titles/?apiKey={ApiKey}&{query}");

                if (hadValidJson)
                {
                    return filteredResults;
                }

                // HTTP 400 / error on Free-tier country limit: remember for 6h so future calls don't repeat the failed regional request.
                MarkUnsupportedRegionFilter(effectiveRegion);
            }

            var (_, unfilteredResults) = await FetchTitleListCoreAsync(
                $"watchmode/list-titles/?{baseQuery}",
                $"{BaseUrl}/list-titles/?apiKey={ApiKey}&{baseQuery}");
            return unfilteredResults;
        }

        public async Task<List<WatchmodeTitle>> ListMoviesAsync(int page = 1, int limit = 20, string region = "", string sourceTypes = "", string genres = "", string sourceIds = "", string sortBy = "")
        {
            var effectiveRegion = await GetEffectiveRegionAsync(region);
            var effectiveSourceTypes = string.IsNullOrWhiteSpace(sourceTypes) ? "sub,free,rent,buy" : sourceTypes;

            var query = $"types=movie&page={page}&limit={limit}";
            if (!string.IsNullOrEmpty(effectiveSourceTypes)) query += $"&source_types={effectiveSourceTypes}";
            if (!string.IsNullOrEmpty(genres)) query += $"&genres={genres}";
            if (!string.IsNullOrEmpty(sourceIds)) query += $"&source_ids={sourceIds}";
            if (!string.IsNullOrEmpty(sortBy)) query += $"&sort_by={sortBy}";

            return await ListTitlesWithRegionFallbackAsync(query, effectiveRegion);
        }

        public async Task<List<WatchmodeTitle>> ListTvShowsAsync(int page = 1, int limit = 20, string region = "", string sourceTypes = "", string genres = "", string sourceIds = "", string networkIds = "", string sortBy = "")
        {
            var effectiveRegion = await GetEffectiveRegionAsync(region);
            var effectiveSourceTypes = string.IsNullOrWhiteSpace(sourceTypes) ? "sub,free,rent,buy" : sourceTypes;

            var query = $"types=tv_series&page={page}&limit={limit}";
            if (!string.IsNullOrEmpty(effectiveSourceTypes)) query += $"&source_types={effectiveSourceTypes}";
            if (!string.IsNullOrEmpty(genres)) query += $"&genres={genres}";
            if (!string.IsNullOrEmpty(sourceIds)) query += $"&source_ids={sourceIds}";
            if (!string.IsNullOrEmpty(networkIds)) query += $"&network_ids={networkIds}";
            if (!string.IsNullOrEmpty(sortBy)) query += $"&sort_by={sortBy}";

            return await ListTitlesWithRegionFallbackAsync(query, effectiveRegion);
        }

        private (int? tmdbId, string? mediaType) ResolveTmdbId(int id)
        {
            if (IdMap.TryGetValue(id, out var ids))
            {
                var cleaned = GetCleanTmdbId(ids.TmdbId);
                if (cleaned.HasValue)
                {
                    return (cleaned.Value, ids.Type);
                }
            }
            return (null, null);
        }

        private async Task<WatchmodeDetails?> GetTmdbDetailsMappedAsync(int tmdbId, string? knownType, CancellationToken cancellationToken = default)
        {
            if (tmdbId <= 0) return null;

            try
            {
                if (IsTvMediaType(knownType))
                {
                    var tvDetails = await _tmdbService.GetTvFullDetailsAsync(tmdbId, cancellationToken);
                    if (tvDetails != null && !string.IsNullOrEmpty(tvDetails.Name))
                    {
                        return tvDetails.MapToWatchmodeDetails();
                    }
                    return null;
                }

                if (string.Equals(knownType, "movie", StringComparison.OrdinalIgnoreCase))
                {
                    var movieDetails = await _tmdbService.GetMovieFullDetailsAsync(tmdbId, cancellationToken);
                    if (movieDetails != null && !string.IsNullOrEmpty(movieDetails.Title))
                    {
                        return movieDetails.MapToWatchmodeDetails();
                    }
                    return null;
                }

                var fallbackMovie = await _tmdbService.GetMovieFullDetailsAsync(tmdbId, cancellationToken);
                if (fallbackMovie != null && !string.IsNullOrEmpty(fallbackMovie.Title))
                {
                    return fallbackMovie.MapToWatchmodeDetails();
                }

                var fallbackTv = await _tmdbService.GetTvFullDetailsAsync(tmdbId, cancellationToken);
                if (fallbackTv != null && !string.IsNullOrEmpty(fallbackTv.Name))
                {
                    return fallbackTv.MapToWatchmodeDetails();
                }
            }
            catch (Exception tmdbEx)
            {
                System.Diagnostics.Debug.WriteLine($"TMDB GetDetails Fallback Error: {tmdbEx.Message}");
            }

            return null;
        }

        public Task<WatchmodeDetails?> GetDetailsAsync(int watchmodeId)
        {
            return GetDetailsWithSourcesAsync(watchmodeId);
        }

        public async Task<WatchmodeDetails?> GetDetailsWithSourcesAsync(int watchmodeId, string region = "", CancellationToken cancellationToken = default)
        {
            if (watchmodeId <= 0) return null;

            // Omit &regions= on /details/?append_to_response=sources: Watchmode Free tier returns HTTP 400
            // whenever a requested country is outside the key's allowed regions, which would drop details too.
            var servicePath = $"watchmode/title/{watchmodeId}/details/?append_to_response=sources";
            var url = $"{BaseUrl}/title/{watchmodeId}/details/?apiKey={ApiKey}&append_to_response=sources";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, cancellationToken, DetailsCacheTtl);
                if (!string.IsNullOrWhiteSpace(response))
                {
                    var res = JsonSerializer.Deserialize<WatchmodeDetails>(response, _jsonOptions);
                    if (res != null && (!string.IsNullOrEmpty(res.Title) || res.Id > 0))
                    {
                        int resolvedId = res.Id > 0 ? res.Id : watchmodeId;
                        CacheId(resolvedId, (res.ImdbId, res.TmdbId?.ToString(), res.Type));

                        if (res.Sources != null && res.Sources.Count > 0)
                        {
                            PruneDictionary(_detailsSourcesCache);
                            _detailsSourcesCache[resolvedId] = (DateTime.UtcNow.Add(DetailsCacheTtl), res.Sources);
                        }

                        return res;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetDetails Error: {ex.Message}");
            }

            // Fallback: If Watchmode fails and we have a mapped TMDB ID, query TMDB via ITmdbService
            var (tmdbId, knownType) = ResolveTmdbId(watchmodeId);
            if (tmdbId.HasValue && tmdbId.Value > 0)
            {
                return await GetTmdbDetailsMappedAsync(tmdbId.Value, knownType, cancellationToken);
            }

            return null;
        }

        public async Task<WatchmodeDetails?> GetDetailsAsync(string titleId)
        {
            if (string.IsNullOrWhiteSpace(titleId)) return null;

            int watchmodeId = await ResolveWatchmodeIdAsync(titleId);
            if (watchmodeId > 0)
            {
                var watchmodeDetails = await GetDetailsAsync(watchmodeId);
                if (watchmodeDetails != null)
                {
                    return watchmodeDetails;
                }
            }

            var (_, parsedTmdbId, knownMediaType) = ParseTitleId(titleId);
            if (parsedTmdbId > 0)
            {
                return await GetTmdbDetailsMappedAsync(parsedTmdbId, knownMediaType);
            }

            if (titleId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                var find = await _tmdbService.FindByImdbIdAsync(titleId);
                var movieMatch = find?.MovieResults?.FirstOrDefault();
                if (movieMatch != null && movieMatch.Id > 0)
                {
                    return await GetTmdbDetailsMappedAsync(movieMatch.Id, "movie");
                }
                var tvMatch = find?.TvResults?.FirstOrDefault();
                if (tvMatch != null && tvMatch.Id > 0)
                {
                    return await GetTmdbDetailsMappedAsync(tvMatch.Id, "tv");
                }
            }

            return null;
        }

        public static void EnsureAppleOriginalSource(List<WatchmodeSource> sources, string? title, string? region = "US")
        {
            if (sources == null) return;
            string clean = title?.Trim() ?? "";
            var knownAppleOriginals = new[]
            {
                "Presumed Innocent", "Ted Lasso", "Severance", "The Morning Show", "For All Mankind",
                "Slow Horses", "Shrinking", "Silo", "Foundation", "Bad Monkey", "Pachinko",
                "Hijack", "Black Bird", "Dark Matter", "Sugar", "Masters of the Air",
                "Monarch: Legacy of Monsters", "See", "Servant", "Mythic Quest", "Dickinson",
                "Physical", "Invasion", "Lady in the Lake", "Defending Jacob", "Platonic",
                "Palm Royale", "The Afterparty", "Schmigadoon!", "Trying", "Loot",
                "Wolfs", "The Instigators", "Argylle", "Napoleon", "Killers of the Flower Moon",
                "CODA", "Greyhound", "Finch", "Spirited", "Tetris", "Ghosted", "The Family Plan",
                "Fly Me to the Moon", "Sharper", "The Banker", "Cherry"
            };

            bool isKnownApple = knownAppleOriginals.Any(t => string.Equals(clean, t, StringComparison.OrdinalIgnoreCase) ||
                                                             clean.StartsWith(t, StringComparison.OrdinalIgnoreCase));
            if (isKnownApple)
            {
                bool hasDirectSub = sources.Any(s =>
                    s != null &&
                    s.Name != null &&
                    (string.Equals(s.Name, "Apple TV+", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(s.Name, "Apple TV", StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(s.Type, "sub", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Amazon", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Channel", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Roku", StringComparison.OrdinalIgnoreCase));

                if (!hasDirectSub)
                {
                    string targetReg = string.IsNullOrEmpty(region) ? "us" : region.ToLowerInvariant();
                    string? canonicalPath = AppleTvDeepLinkHelper.GetKnownCanonicalPath(clean);
                    string targetUrl = !string.IsNullOrEmpty(canonicalPath)
                        ? $"https://tv.apple.com/{targetReg}/{canonicalPath}"
                        : $"https://tv.apple.com/{targetReg}/search?term={Uri.EscapeDataString(clean)}";

                    sources.Add(new WatchmodeSource
                    {
                        SourceId = 350,
                        Name = "Apple TV+",
                        Type = "sub",
                        Region = string.IsNullOrEmpty(region) ? "US" : region.ToUpperInvariant(),
                        WebUrl = targetUrl
                    });
                }
            }
        }

        public async Task<List<WatchmodeSource>> GetSourcesAsync(int watchmodeId, string region = "", string title = "")
        {
            return await GetSourcesAsync(watchmodeId.ToString(), region, title);
        }


        public async Task<int> ResolveWatchmodeIdAsync(string titleId, string? titleHint = null)
        {
            if (string.IsNullOrWhiteSpace(titleId)) return -1;

            var (numericId, parsedTmdbId, mediaType) = ParseTitleId(titleId);
            if (numericId > 0) return numericId;

            string bucket = NormalizeMediaBucket(mediaType);
            if (parsedTmdbId > 0)
            {
                if (ReverseIdMap.TryGetValue((parsedTmdbId, bucket), out int exactWmId) && exactWmId > 0)
                    return exactWmId;

                if (string.IsNullOrEmpty(bucket))
                {
                    if (ReverseIdMap.TryGetValue((parsedTmdbId, "movie"), out int movieWmId) && movieWmId > 0)
                        return movieWmId;
                    if (ReverseIdMap.TryGetValue((parsedTmdbId, "tv"), out int tvWmId) && tvWmId > 0)
                        return tvWmId;
                }
                else if (ReverseIdMap.TryGetValue((parsedTmdbId, string.Empty), out int genericWmId) && genericWmId > 0)
                {
                    return genericWmId;
                }
            }

            string negKey = parsedTmdbId > 0
                ? $"tmdb:{(string.IsNullOrEmpty(bucket) ? "any" : bucket)}:{parsedTmdbId}:{(string.IsNullOrWhiteSpace(titleHint) ? 0 : 1)}"
                : $"raw:{titleId.Trim()}:{(string.IsNullOrWhiteSpace(titleHint) ? 0 : 1)}";

            if (NegativeResolveCache.TryGetValue(negKey, out DateTime expiresAt))
            {
                if (DateTime.UtcNow < expiresAt) return -1;
                NegativeResolveCache.TryRemove(negKey, out _);
            }

            if (titleId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            {
                int byImdb = await ResolveByImdbIdAsync(titleId, null);
                if (byImdb > 0) return byImdb;
            }

            if (parsedTmdbId > 0)
            {
                // 1. Try Watchmode Search using exact tmdb_movie_id or tmdb_tv_id field
                try
                {
                    string searchField = mediaType == "tv" ? "tmdb_tv_id" : (mediaType == "movie" ? "tmdb_movie_id" : "");
                    if (!string.IsNullOrEmpty(searchField))
                    {
                        string searchTypeParam = mediaType == "tv" ? "&types=tv_series,tv" : (mediaType == "movie" ? "&types=movie" : "");
                        var searchServicePath = $"watchmode/search/?search_field={searchField}&search_value={parsedTmdbId}{searchTypeParam}";
                        var searchUrl = $"{BaseUrl}/search/?apiKey={ApiKey}&search_field={searchField}&search_value={parsedTmdbId}{searchTypeParam}";

                        var response = await HttpHelper.GetStringAsync(searchServicePath, searchUrl, CancellationToken.None, ShortSearchCacheTtl);
                        if (!string.IsNullOrWhiteSpace(response))
                        {
                            var searchResponse = JsonSerializer.Deserialize<WatchmodeSearchResponse>(response, _jsonOptions);
                            if (searchResponse?.TitleResults != null && searchResponse.TitleResults.Count > 0)
                            {
                                var match = searchResponse.TitleResults.FirstOrDefault(r => r.TmdbId == parsedTmdbId)
                                            ?? searchResponse.TitleResults.FirstOrDefault(r =>
                                                (mediaType == "tv" && IsTvMediaType(r.Type)) ||
                                                (mediaType == "movie" && string.Equals(r.Type, "movie", StringComparison.OrdinalIgnoreCase)));

                                if (match != null && match.Id > 0 && (match.TmdbId == parsedTmdbId || !match.TmdbId.HasValue))
                                {
                                    CacheId(match.Id, (match.ImdbId, match.TmdbId?.ToString() ?? parsedTmdbId.ToString(), match.Type ?? mediaType));
                                    return match.Id;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode TMDB Search Error: {ex.Message}");
                }

                // 2. Reuse coalesced TMDB full details for external IMDb ID, then query Watchmode by imdb_id
                try
                {
                    string? imdbId = null;
                    if (mediaType == "tv")
                    {
                        imdbId = (await _tmdbService.GetTvFullDetailsAsync(parsedTmdbId))?.ExternalIds?.ImdbId;
                    }
                    else if (mediaType == "movie")
                    {
                        var movie = await _tmdbService.GetMovieFullDetailsAsync(parsedTmdbId);
                        imdbId = movie?.ExternalIds?.ImdbId ?? movie?.ImdbId;
                    }
                    else
                    {
                        var movie = await _tmdbService.GetMovieFullDetailsAsync(parsedTmdbId);
                        imdbId = movie?.ExternalIds?.ImdbId ?? movie?.ImdbId;
                        if (string.IsNullOrEmpty(imdbId))
                        {
                            imdbId = (await _tmdbService.GetTvFullDetailsAsync(parsedTmdbId))?.ExternalIds?.ImdbId;
                        }
                    }

                    if (!string.IsNullOrEmpty(imdbId))
                    {
                        int byImdb = await ResolveByImdbIdAsync(imdbId, parsedTmdbId, mediaType);
                        if (byImdb > 0) return byImdb;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode IMDB Search Error: {ex.Message}");
                }
            }

            // 3. Fallback: Search by title hint if available
            if (!string.IsNullOrWhiteSpace(titleHint))
            {
                try
                {
                    string searchTypes = mediaType == "tv" ? "tv_series,tv_miniseries,tv" : (mediaType == "movie" ? "movie" : "");
                    var nameResults = await SearchAsync(titleHint, searchTypes);
                    if (nameResults != null && nameResults.Count > 0)
                    {
                        var exact = (parsedTmdbId > 0 ? nameResults.FirstOrDefault(n => n.TmdbId == parsedTmdbId) : null)
                            ?? nameResults.FirstOrDefault(n =>
                                (!n.TmdbId.HasValue || parsedTmdbId <= 0 || n.TmdbId.Value == parsedTmdbId) &&
                                string.Equals(n.Title?.Trim(), titleHint.Trim(), StringComparison.OrdinalIgnoreCase));

                        if (exact != null && exact.Id > 0)
                        {
                            CacheId(exact.Id, (exact.ImdbId, exact.TmdbId?.ToString() ?? (parsedTmdbId > 0 ? parsedTmdbId.ToString() : null), exact.Type));
                            return exact.Id;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode Name Search Error: {ex.Message}");
                }
            }

            PruneDictionary(NegativeResolveCache);
            NegativeResolveCache[negKey] = DateTime.UtcNow.Add(NegativeResolveTtl);
            return -1;
        }

        private async Task<int> ResolveByImdbIdAsync(string imdbId, int? parsedTmdbId, string? mediaType = null)
        {
            var imdbServicePath = $"watchmode/search/?search_field=imdb_id&search_value={Uri.EscapeDataString(imdbId)}";
            var imdbUrl = $"{BaseUrl}/search/?apiKey={ApiKey}&search_field=imdb_id&search_value={Uri.EscapeDataString(imdbId)}";

            var imdbResponse = await HttpHelper.GetStringAsync(imdbServicePath, imdbUrl, CancellationToken.None, ShortSearchCacheTtl);
            if (string.IsNullOrWhiteSpace(imdbResponse)) return -1;

            var imdbSearchResponse = JsonSerializer.Deserialize<WatchmodeSearchResponse>(imdbResponse, _jsonOptions);
            if (imdbSearchResponse?.TitleResults == null || imdbSearchResponse.TitleResults.Count == 0) return -1;

            var match = imdbSearchResponse.TitleResults.FirstOrDefault(r =>
                string.Equals(r.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase))
                ?? imdbSearchResponse.TitleResults[0];

            if (match != null && match.Id > 0 &&
                (string.Equals(match.ImdbId, imdbId, StringComparison.OrdinalIgnoreCase) ||
                 (parsedTmdbId.HasValue && parsedTmdbId.Value > 0 && match.TmdbId == parsedTmdbId.Value)))
            {
                string? resolvedTmdb = match.TmdbId?.ToString() ?? (parsedTmdbId.HasValue && parsedTmdbId.Value > 0 ? parsedTmdbId.Value.ToString() : null);
                CacheId(match.Id, (match.ImdbId ?? imdbId, resolvedTmdb, match.Type ?? mediaType));
                return match.Id;
            }

            return -1;
        }

        private async Task<(bool HadValidJson, List<WatchmodeSource>? Sources)> FetchWatchmodeSourcesEndpointAsync(int watchmodeId, string? regionParam)
        {
            string query = !string.IsNullOrWhiteSpace(regionParam) ? $"?regions={regionParam}" : string.Empty;
            var servicePath = $"watchmode/title/{watchmodeId}/sources/{query}";
            var url = $"{BaseUrl}/title/{watchmodeId}/sources/?apiKey={ApiKey}{(!string.IsNullOrWhiteSpace(regionParam) ? $"&regions={regionParam}" : string.Empty)}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                if (!string.IsNullOrWhiteSpace(response))
                {
                    return (true, JsonSerializer.Deserialize<List<WatchmodeSource>>(response, _jsonOptions));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetSources Error: {ex.Message}");
            }
            return (false, null);
        }

        public async Task<List<WatchmodeSource>> GetSourcesAsync(string titleId, string region = "", string title = "")
        {
            string targetRegionUpper = await GetEffectiveRegionAsync(region);
            List<WatchmodeSource>? watchmodeSources = null;

            int watchmodeIdToUse = await ResolveWatchmodeIdAsync(titleId, title);

            if (watchmodeIdToUse > 0)
            {
                bool hasCachedBundle = _detailsSourcesCache.TryGetValue(watchmodeIdToUse, out var cachedBundle) &&
                                       DateTime.UtcNow < cachedBundle.ExpiresUtc;
                if (hasCachedBundle)
                {
                    if (cachedBundle.Sources.Any(s => string.Equals(s.Region, targetRegionUpper, StringComparison.OrdinalIgnoreCase)))
                    {
                        return cachedBundle.Sources;
                    }
                    watchmodeSources = cachedBundle.Sources;
                }

                // 1. Query dedicated /sources/ with uppercase ISO region unless known unsupported on this Free-tier key
                List<WatchmodeSource>? sources = null;
                bool regionFilterFailed = IsUnsupportedRegionFilter(targetRegionUpper);
                if (!regionFilterFailed)
                {
                    var (hadValidJson, regionalSources) = await FetchWatchmodeSourcesEndpointAsync(watchmodeIdToUse, targetRegionUpper);
                    if (hadValidJson)
                    {
                        sources = regionalSources;
                    }
                    else
                    {
                        MarkUnsupportedRegionFilter(targetRegionUpper);
                        regionFilterFailed = true;
                    }
                }

                // 2. If regional filter failed (HTTP 400) and we don't already hold unfiltered sources from /details/, query unfiltered /sources/ once
                if (regionFilterFailed && watchmodeSources == null)
                {
                    var (_, unfilteredSources) = await FetchWatchmodeSourcesEndpointAsync(watchmodeIdToUse, null);
                    sources = unfilteredSources;
                }

                if (sources != null && sources.Count > 0)
                {
                    bool hasTargetRegion = sources.Any(s => string.Equals(s.Region, targetRegionUpper, StringComparison.OrdinalIgnoreCase));
                    if (hasTargetRegion)
                    {
                        return sources;
                    }
                    watchmodeSources ??= sources;
                }
            }

            // Fallback directly to TMDB API for watch providers when Watchmode lacks target region or is unavailable
            var (parsedNumeric, parsedTmdbId, knownMediaType) = ParseTitleId(titleId);
            int numericId = parsedNumeric > 0 ? parsedNumeric : (watchmodeIdToUse > 0 ? watchmodeIdToUse : 0);

            if (numericId > 0 || parsedTmdbId > 0 || !string.IsNullOrWhiteSpace(title))
            {
                try
                {
                    int tmdbId = parsedTmdbId;
                    string mediaType = knownMediaType;

                    if (tmdbId <= 0 && numericId > 0)
                    {
                        var (resTmdbId, resMediaType) = ResolveTmdbId(numericId);
                        if (resTmdbId.HasValue)
                        {
                            tmdbId = resTmdbId.Value;
                            mediaType = IsTvMediaType(resMediaType) ? "tv" : "movie";
                        }
                    }

                    if (tmdbId <= 0 && titleId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                    {
                        var found = await _tmdbService.FindByImdbIdAsync(titleId);
                        var fm = found?.MovieResults?.FirstOrDefault();
                        var ft = found?.TvResults?.FirstOrDefault();
                        if (fm != null && fm.Id > 0)
                        {
                            tmdbId = fm.Id;
                            mediaType = "movie";
                        }
                        else if (ft != null && ft.Id > 0)
                        {
                            tmdbId = ft.Id;
                            mediaType = "tv";
                        }
                    }

                    // Fallback to TMDB multi-search if tmdbId is still unknown and title is available
                    if (tmdbId <= 0 && !string.IsNullOrWhiteSpace(title))
                    {
                        var results = await _tmdbService.SearchMultiMediaAsync(title);
                        var match = results.FirstOrDefault(m =>
                            (string.Equals(m.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(m.MediaType, "tv", StringComparison.OrdinalIgnoreCase)) &&
                            m.Id > 0);
                        if (match != null)
                        {
                            tmdbId = match.Id;
                            mediaType = !string.IsNullOrEmpty(match.MediaType) ? match.MediaType : (!string.IsNullOrEmpty(match.Title) ? "movie" : "tv");
                            if (numericId > 0)
                            {
                                CacheId(numericId, (null, tmdbId.ToString(), mediaType));
                            }
                        }
                    }

                    if (tmdbId > 0)
                    {
                        TmdbProviderResponse? providerData = null;
                        if (IsTvMediaType(mediaType))
                        {
                            providerData = (await _tmdbService.GetTvFullDetailsAsync(tmdbId))?.WatchProviders
                                ?? await _tmdbService.QueryAsync<TmdbProviderResponse>($"tv/{tmdbId}/watch/providers", CancellationToken.None, DetailsCacheTtl);
                        }
                        else if (string.Equals(mediaType, "movie", StringComparison.OrdinalIgnoreCase))
                        {
                            providerData = (await _tmdbService.GetMovieFullDetailsAsync(tmdbId))?.WatchProviders
                                ?? await _tmdbService.QueryAsync<TmdbProviderResponse>($"movie/{tmdbId}/watch/providers", CancellationToken.None, DetailsCacheTtl);
                        }
                        else
                        {
                            providerData = (await _tmdbService.GetMovieFullDetailsAsync(tmdbId))?.WatchProviders
                                ?? (await _tmdbService.GetTvFullDetailsAsync(tmdbId))?.WatchProviders
                                ?? await _tmdbService.QueryAsync<TmdbProviderResponse>($"movie/{tmdbId}/watch/providers", CancellationToken.None, DetailsCacheTtl)
                                ?? await _tmdbService.QueryAsync<TmdbProviderResponse>($"tv/{tmdbId}/watch/providers", CancellationToken.None, DetailsCacheTtl);
                        }

                        if (providerData?.Results != null)
                        {
                            var regionalSources = new List<WatchmodeSource>();
                            if (providerData.Results.TryGetValue(targetRegionUpper, out var regionalObj) && regionalObj != null)
                            {
                                regionalSources.AddRange(regionalObj.MapToWatchmodeSources(targetRegionUpper, title));
                            }

                            if (regionalSources.Count > 0)
                            {
                                if (watchmodeSources != null && watchmodeSources.Count > 0)
                                {
                                    var combined = new List<WatchmodeSource>(regionalSources);
                                    foreach (var ws in watchmodeSources)
                                    {
                                        if (!string.Equals(ws.Region, targetRegionUpper, StringComparison.OrdinalIgnoreCase))
                                        {
                                            combined.Add(ws);
                                        }
                                    }
                                    return combined;
                                }
                                return regionalSources;
                            }
                        }
                    }
                }
                catch (Exception fallbackEx)
                {
                    System.Diagnostics.Debug.WriteLine($"TMDB GetSources Fallback Error: {fallbackEx.Message}");
                }
            }

            if (watchmodeSources != null && watchmodeSources.Count > 0)
            {
                return watchmodeSources;
            }

            return new List<WatchmodeSource>();
        }

        public async Task<List<WatchmodeSeason>> GetSeasonsAsync(int watchmodeId)
        {
            if (watchmodeId <= 0) return new List<WatchmodeSeason>();

            var servicePath = $"watchmode/title/{watchmodeId}/seasons/";
            var url = $"{BaseUrl}/title/{watchmodeId}/seasons/?apiKey={ApiKey}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                if (!string.IsNullOrWhiteSpace(response))
                {
                    var seasons = JsonSerializer.Deserialize<List<WatchmodeSeason>>(response, _jsonOptions);
                    if (seasons != null && seasons.Count > 0) return seasons;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetSeasons Error: {ex.Message}");
            }

            // Fallback directly to TMDB API for seasons when Watchmode is unavailable
            var (tmdbId, _) = ResolveTmdbId(watchmodeId);
            if (tmdbId.HasValue && tmdbId.Value > 0)
            {
                var tvDetails = await _tmdbService.GetTvFullDetailsAsync(tmdbId.Value);
                if (tvDetails != null)
                {
                    return tvDetails.MapToWatchmodeSeasons();
                }
            }

            return new List<WatchmodeSeason>();
        }

        public async Task<List<WatchmodeEpisode>> GetEpisodesAsync(int watchmodeId)
        {
            if (watchmodeId <= 0) return new List<WatchmodeEpisode>();

            var servicePath = $"watchmode/title/{watchmodeId}/episodes/";
            var url = $"{BaseUrl}/title/{watchmodeId}/episodes/?apiKey={ApiKey}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                if (!string.IsNullOrWhiteSpace(response))
                {
                    var episodes = JsonSerializer.Deserialize<List<WatchmodeEpisode>>(response, _jsonOptions);
                    if (episodes != null && episodes.Count > 0) return episodes;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetEpisodes Error: {ex.Message}");
            }

            // Fallback directly to TMDB API for episodes when Watchmode is unavailable
            var (tmdbIdOpt, _) = ResolveTmdbId(watchmodeId);
            if (tmdbIdOpt.HasValue && tmdbIdOpt.Value > 0)
            {
                int tmdbId = tmdbIdOpt.Value;
                var tvDetails = await _tmdbService.GetTvFullDetailsAsync(tmdbId);
                if (tvDetails?.Seasons != null)
                {
                    var seasonTasks = tvDetails.Seasons
                        .Where(s => s.SeasonNumber > 0)
                        .Select(s => _tmdbService.GetTvSeasonAsync(tmdbId, s.SeasonNumber))
                        .ToList();

                    var seasonResponses = await Task.WhenAll(seasonTasks);
                    var allEpisodes = new List<WatchmodeEpisode>();
                    foreach (var seasonDetails in seasonResponses)
                    {
                        if (seasonDetails != null)
                        {
                            allEpisodes.AddRange(seasonDetails.MapToWatchmodeEpisodes());
                        }
                    }
                    if (allEpisodes.Count > 0) return allEpisodes;
                }
            }

            return new List<WatchmodeEpisode>();
        }

        public async Task<List<WatchmodeCastCrew>> GetCastCrewAsync(int watchmodeId, int? tmdbId = null, string? mediaType = null)
        {
            int? resolvedTmdbId = tmdbId;
            string? resolvedType = mediaType;

            if (!resolvedTmdbId.HasValue && watchmodeId > 0 && IdMap.TryGetValue(watchmodeId, out var ids))
            {
                resolvedTmdbId = GetCleanTmdbId(ids.TmdbId);
                resolvedType ??= ids.Type;
            }

            // 1. If we have a TMDB ID, TMDB credits (including TV aggregate_credits) are preferred
            if (resolvedTmdbId.HasValue && resolvedTmdbId.Value > 0)
            {
                bool isTv = IsTvMediaType(resolvedType);
                var mapped = await FetchTmdbCastCrewAsync(resolvedTmdbId.Value, isTv);
                if (mapped.Count > 0) return mapped;
            }

            // 2. Fetch from Watchmode API
            if (watchmodeId > 0)
            {
                var servicePath = $"watchmode/title/{watchmodeId}/cast-crew/";
                var url = $"{BaseUrl}/title/{watchmodeId}/cast-crew/?apiKey={ApiKey}";
                try
                {
                    var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        var list = JsonSerializer.Deserialize<List<WatchmodeCastCrew>>(response, _jsonOptions);
                        if (list != null && list.Count > 0)
                        {
                            return list;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode GetCastCrew Error: {ex.Message}");
                }
            }

            return new List<WatchmodeCastCrew>();
        }

        private async Task<List<WatchmodeCastCrew>> FetchTmdbCastCrewAsync(int tmdbId, bool isTv)
        {
            if (isTv)
            {
                var tvDetails = await _tmdbService.GetTvFullDetailsAsync(tmdbId);
                var fromFull = tvDetails?.AggregateCredits?.MapToWatchmodeCastCrew();
                if (fromFull != null && fromFull.Count > 0) return fromFull;
            }
            else
            {
                var movieDetails = await _tmdbService.GetMovieFullDetailsAsync(tmdbId);
                var fromFull = movieDetails?.Credits?.MapToWatchmodeCastCrew();
                if (fromFull != null && fromFull.Count > 0) return fromFull;
            }

            return await _tmdbService.GetCastCrewAsync(tmdbId, isTv ? "tv" : "movie");
        }

        private static bool IsTvMediaType(string? mediaType)
        {
            return string.Equals(mediaType, "tv", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(mediaType, "tv_series", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(mediaType, "tv_miniseries", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<WatchmodeChangesResponse?> GetChangesAsync(string startDate, string endDate)
        {
            var servicePath = $"watchmode/changes/?start_date={startDate}&end_date={endDate}";
            var url = $"{BaseUrl}/changes/?apiKey={ApiKey}&start_date={startDate}&end_date={endDate}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, ChangesCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return null;
                return JsonSerializer.Deserialize<WatchmodeChangesResponse>(response, _jsonOptions);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetChanges Error (Gracefully Caught): {ex.Message}");
                return null;
            }
        }

        public async Task<List<WatchmodeTitle>> SearchAsync(string query, string type = "")
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<WatchmodeTitle>();
            var encodedQuery = Uri.EscapeDataString(query);

            var servicePath = $"watchmode/search/?search_field=name&search_value={encodedQuery}" + (!string.IsNullOrEmpty(type) ? $"&types={type}" : "");
            var url = $"{BaseUrl}/search/?apiKey={ApiKey}&search_field=name&search_value={encodedQuery}" + (!string.IsNullOrEmpty(type) ? $"&types={type}" : "");

            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, ShortSearchCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return new List<WatchmodeTitle>();
                var searchResponse = JsonSerializer.Deserialize<WatchmodeSearchResponse>(response, _jsonOptions);
                var results = new List<WatchmodeTitle>();
                if (searchResponse?.TitleResults != null)
                {
                    foreach (var res in searchResponse.TitleResults)
                    {
                        results.Add(res.ToWatchmodeTitle());
                    }
                }
                if (results.Count > 0)
                {
                    foreach (var title in results)
                    {
                        CacheId(title.Id, (title.ImdbId, title.TmdbId?.ToString(), title.Type));
                    }
                    return results;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode Search failed: {ex.Message}");
            }

            return new List<WatchmodeTitle>();
        }

        private async Task<List<WatchmodeTitle>> FetchTitleListAsync(string servicePath, string url)
        {
            var (_, list) = await FetchTitleListCoreAsync(servicePath, url);
            return list;
        }

        private async Task<(bool HadValidJson, List<WatchmodeTitle> Titles)> FetchTitleListCoreAsync(string servicePath, string url)
        {
            var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, CatalogCacheTtl);
            if (string.IsNullOrWhiteSpace(response)) return (false, new List<WatchmodeTitle>());
            var data = JsonSerializer.Deserialize<WatchmodeListResponse>(response, _jsonOptions);
            var list = data?.Titles ?? new List<WatchmodeTitle>();
            foreach (var title in list)
            {
                CacheId(title.Id, (title.ImdbId, title.TmdbId?.ToString(), title.Type));
            }
            return (true, list);
        }

        public async Task<List<WatchmodeTitle>> GetSimilarTitlesAsync(int watchmodeId, int? tmdbId = null, string? expectedType = null)
        {
            int? resolvedTmdbId = tmdbId;
            string? resolvedType = expectedType;

            if (!resolvedTmdbId.HasValue && watchmodeId > 0 && IdMap.TryGetValue(watchmodeId, out var ids))
            {
                resolvedTmdbId = GetCleanTmdbId(ids.TmdbId);
                resolvedType ??= ids.Type;
            }

            // 1. Try TMDB Recommendations (reusing coalesced full details when available)
            if (resolvedTmdbId.HasValue && resolvedTmdbId.Value > 0)
            {
                bool isTv = IsTvMediaType(resolvedType);
                try
                {
                    TmdbResponse<TmdbMedia>? recs = isTv
                        ? (await _tmdbService.GetTvFullDetailsAsync(resolvedTmdbId.Value))?.Recommendations
                        : (await _tmdbService.GetMovieFullDetailsAsync(resolvedTmdbId.Value))?.Recommendations;

                    if (recs == null || recs.Results.Count == 0)
                    {
                        string tmdbEndpoint = $"{(isTv ? "tv" : "movie")}/{resolvedTmdbId.Value}/recommendations";
                        recs = await _tmdbService.QueryAsync<TmdbResponse<TmdbMedia>>(tmdbEndpoint, CancellationToken.None, DetailsCacheTtl);
                    }

                    if (recs?.Results != null && recs.Results.Count > 0)
                    {
                        return recs.Results
                            .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                            .Select(m => m.ToWatchmodeTitle(isTv ? "tv_series" : "movie"))
                            .ToList();
                    }
                }
                catch (Exception tmdbEx)
                {
                    System.Diagnostics.Debug.WriteLine($"TMDB GetSimilarTitles Error: {tmdbEx.Message}");
                }
            }

            // 2. Fallback to Watchmode API if watchmodeId is valid
            if (watchmodeId > 0)
            {
                var servicePath = $"watchmode/title/{watchmodeId}/similar/";
                var url = $"{BaseUrl}/title/{watchmodeId}/similar/?apiKey={ApiKey}";
                try
                {
                    var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        var results = JsonSerializer.Deserialize<List<WatchmodeTitle>>(response, _jsonOptions);
                        if (results != null && results.Count > 0)
                        {
                            if (!string.IsNullOrEmpty(expectedType))
                            {
                                bool wantTv = IsTvMediaType(expectedType);
                                results = results.Where(t =>
                                {
                                    if (string.IsNullOrEmpty(t.Type)) return true;
                                    bool isTv = IsTvMediaType(t.Type);
                                    return wantTv ? isTv : !isTv;
                                }).ToList();
                            }
                            return results;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode GetSimilarTitles Error: {ex.Message}");
                }
            }

            return new List<WatchmodeTitle>();
        }

        public async Task<List<WatchmodeProviderInfo>> GetAvailableProvidersAsync(string region = "")
        {
            string effectiveRegion = await GetEffectiveRegionAsync(region);
            bool tryRegionFilter = !string.IsNullOrEmpty(effectiveRegion) && !IsUnsupportedRegionFilter(effectiveRegion);

            try
            {
                string response = string.Empty;
                if (tryRegionFilter)
                {
                    var servicePath = $"watchmode/sources/?regions={effectiveRegion}";
                    var url = $"{BaseUrl}/sources/?apiKey={ApiKey}&regions={effectiveRegion}";
                    response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, StaticMetadataCacheTtl);
                    if (string.IsNullOrWhiteSpace(response))
                    {
                        MarkUnsupportedRegionFilter(effectiveRegion);
                    }
                }

                if (string.IsNullOrWhiteSpace(response))
                {
                    response = await HttpHelper.GetStringAsync(
                        "watchmode/sources/",
                        $"{BaseUrl}/sources/?apiKey={ApiKey}",
                        CancellationToken.None,
                        StaticMetadataCacheTtl);
                }

                if (string.IsNullOrWhiteSpace(response)) return new List<WatchmodeProviderInfo>();
                return JsonSerializer.Deserialize<List<WatchmodeProviderInfo>>(response, _jsonOptions) ?? new List<WatchmodeProviderInfo>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetAvailableProviders Error: {ex.Message}");
                return new List<WatchmodeProviderInfo>();
            }
        }

        public async Task<WatchmodeScores?> GetScoresAsync(int watchmodeId, int? tmdbId = null, WatchmodeDetails? details = null)
        {
            WatchmodeScores? scores = null;

            // 1. Try Watchmode /scores/ endpoint
            if (watchmodeId > 0)
            {
                var servicePath = $"watchmode/title/{watchmodeId}/scores/";
                var url = $"{BaseUrl}/title/{watchmodeId}/scores/?apiKey={ApiKey}";
                try
                {
                    var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, DetailsCacheTtl);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        scores = JsonSerializer.Deserialize<WatchmodeScores>(response, _jsonOptions);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode GetScores Error: {ex.Message}");
                }
            }

            // 2. Synthesize or complement scores from details
            if (scores == null || (scores.TmdbScore == null && scores.CriticScore == null))
            {
                if (details != null && (details.UserRating.HasValue || details.CriticScore.HasValue))
                {
                    scores ??= new WatchmodeScores();
                    scores.TmdbScore ??= details.UserRating;
                    scores.CriticScore ??= details.CriticScore;
                }
            }

            return scores;
        }

        public Task<List<WatchmodeRelease>> GetReleasesAsync(int watchmodeId, int? tmdbId = null)
        {
            return GetReleasesAsync(watchmodeId, tmdbId, null, CancellationToken.None);
        }

        public async Task<List<WatchmodeRelease>> GetReleasesAsync(int watchmodeId, int? tmdbId, string? mediaType, CancellationToken cancellationToken = default)
        {
            int? resolvedTmdbId = tmdbId;
            string? resolvedType = mediaType;

            if (watchmodeId > 0 && IdMap.TryGetValue(watchmodeId, out var ids))
            {
                resolvedTmdbId ??= GetCleanTmdbId(ids.TmdbId);
                resolvedType ??= ids.Type;
            }

            // 1. Try TMDB Releases / TV Content Ratings (reusing coalesced full details when available)
            if (resolvedTmdbId.HasValue && resolvedTmdbId.Value > 0)
            {
                try
                {
                    if (IsTvMediaType(resolvedType))
                    {
                        var tvFull = await _tmdbService.GetTvFullDetailsAsync(resolvedTmdbId.Value, cancellationToken);
                        var tvReleases = tvFull?.ContentRatings?.MapToWatchmodeReleases(tvFull.FirstAirDate);
                        if (tvReleases != null && tvReleases.Count > 0)
                        {
                            return tvReleases;
                        }

                        var rawRatings = await _tmdbService.QueryAsync<TmdbContentRatingsContainer>(
                            $"tv/{resolvedTmdbId.Value}/content_ratings",
                            cancellationToken,
                            DetailsCacheTtl);
                        var mappedRatings = rawRatings.MapToWatchmodeReleases();
                        if (mappedRatings.Count > 0)
                        {
                            return mappedRatings;
                        }
                    }
                    else
                    {
                        var movieFull = await _tmdbService.GetMovieFullDetailsAsync(resolvedTmdbId.Value, cancellationToken);
                        var movieReleases = movieFull?.ReleaseDates?.MapToWatchmodeReleases();
                        if (movieReleases != null && movieReleases.Count > 0)
                        {
                            return movieReleases;
                        }

                        var rawReleases = await _tmdbService.QueryAsync<TmdbReleaseDatesContainer>(
                            $"movie/{resolvedTmdbId.Value}/release_dates",
                            cancellationToken,
                            DetailsCacheTtl);
                        var mappedReleases = rawReleases.MapToWatchmodeReleases();
                        if (mappedReleases.Count > 0)
                        {
                            return mappedReleases;
                        }
                    }
                }
                catch (Exception tmdbEx)
                {
                    System.Diagnostics.Debug.WriteLine($"TMDB GetReleases Error: {tmdbEx.Message}");
                }
            }

            // 2. Fallback to Watchmode Releases endpoint only if TMDB lacks data
            if (watchmodeId > 0)
            {
                var servicePath = $"watchmode/title/{watchmodeId}/releases/";
                var url = $"{BaseUrl}/title/{watchmodeId}/releases/?apiKey={ApiKey}";
                try
                {
                    var response = await HttpHelper.GetStringAsync(servicePath, url, cancellationToken, DetailsCacheTtl);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        var res = JsonSerializer.Deserialize<List<WatchmodeRelease>>(response, _jsonOptions);
                        if (res != null && res.Count > 0) return res;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode GetReleases Error: {ex.Message}");
                }
            }

            return new List<WatchmodeRelease>();
        }

        public Task<WatchmodePersonDetails?> GetPersonDetailsAsync(int personId, string? fullName = null)
        {
            return GetPersonDetailsAsync(personId, fullName, isTmdbPersonId: true, CancellationToken.None);
        }

        public async Task<WatchmodePersonDetails?> GetPersonDetailsAsync(int personId, string? fullName, bool isTmdbPersonId, CancellationToken cancellationToken = default)
        {
            // 1. When triggered from TMDB-backed cast/crew cards, fetch full person + combined_credits in 1 TMDB call (0 Watchmode credits)
            if (isTmdbPersonId && personId > 0)
            {
                try
                {
                    var personFull = await _tmdbService.GetPersonFullDetailsAsync(personId, cancellationToken);
                    if (personFull != null &&
                        (string.IsNullOrWhiteSpace(fullName) ||
                         string.IsNullOrWhiteSpace(personFull.Name) ||
                         string.Equals(personFull.Name.Trim(), fullName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                         personFull.CombinedCredits?.Cast?.Count > 0 ||
                         personFull.CombinedCredits?.Crew?.Count > 0))
                    {
                        var mapped = personFull.MapToWatchmodePersonDetails();
                        if (mapped.KnownFor.Count > 0 || !string.IsNullOrWhiteSpace(mapped.Biography))
                        {
                            return mapped;
                        }
                    }
                }
                catch (Exception tmdbEx)
                {
                    System.Diagnostics.Debug.WriteLine($"TMDB GetPersonDetails Error: {tmdbEx.Message}");
                }
            }

            // 2. When given a genuine Watchmode personId, query Watchmode person metadata (preferring TMDB combined_credits over N+1 GetDetailsAsync)
            if (!isTmdbPersonId && personId > 0)
            {
                WatchmodePersonRawResponse? raw = null;
                var servicePath = $"watchmode/person/{personId}/";
                var url = $"{BaseUrl}/person/{personId}/?apiKey={ApiKey}";
                try
                {
                    var response = await HttpHelper.GetStringAsync(servicePath, url, cancellationToken, DetailsCacheTtl);
                    if (!string.IsNullOrWhiteSpace(response))
                    {
                        raw = JsonSerializer.Deserialize<WatchmodePersonRawResponse>(response, _jsonOptions);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Watchmode GetPersonDetails Error: {ex.Message}");
                }

                bool nameMatches = raw != null &&
                    (string.IsNullOrWhiteSpace(fullName) ||
                     string.IsNullOrWhiteSpace(raw.FullName) ||
                     string.Equals(raw.FullName.Trim(), fullName.Trim(), StringComparison.OrdinalIgnoreCase));

                if (raw != null && nameMatches)
                {
                    if (raw.TmdbId.HasValue && raw.TmdbId.Value > 0)
                    {
                        var personFull = await _tmdbService.GetPersonFullDetailsAsync(raw.TmdbId.Value, cancellationToken);
                        if (personFull != null)
                        {
                            var mapped = personFull.MapToWatchmodePersonDetails();
                            if (mapped.KnownFor.Count > 0 || !string.IsNullOrWhiteSpace(mapped.Biography))
                            {
                                return mapped;
                            }
                        }
                    }

                    var details = new WatchmodePersonDetails
                    {
                        Id = raw.Id,
                        FullName = raw.FullName ?? fullName,
                        HeadshotUrl = raw.HeadshotUrl
                    };

                    if (raw.KnownFor != null && raw.KnownFor.Count > 0)
                    {
                        var idsToFetch = raw.KnownFor.Take(10).ToList();
                        var results = await Task.WhenAll(idsToFetch.Select(id => GetDetailsAsync(id)));
                        foreach (var res in results)
                        {
                            if (res != null && !string.IsNullOrEmpty(res.Title) && !IsNonFilmographyWatchmodeTitle(res, fullName))
                            {
                                details.KnownFor.Add(new WatchmodeTitle
                                {
                                    Id = res.Id,
                                    Title = res.Title,
                                    Year = res.Year,
                                    Type = res.Type,
                                    ImdbId = res.ImdbId,
                                    TmdbId = res.TmdbId,
                                    JsonPosterUrl = res.DisplayPoster
                                });
                            }
                        }
                    }

                    if (details.KnownFor.Count > 0) return details;
                }
            }

            // 3. Fallback: Search TMDB by fullName and resolve full profile + combined_credits
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                try
                {
                    var searchResults = await _tmdbService.SearchPersonAsync(fullName);
                    var match = searchResults.FirstOrDefault();
                    if (match != null && match.Id > 0)
                    {
                        var personFull = await _tmdbService.GetPersonFullDetailsAsync(match.Id, cancellationToken);
                        if (personFull != null)
                        {
                            return personFull.MapToWatchmodePersonDetails();
                        }
                    }
                }
                catch (Exception searchEx)
                {
                    System.Diagnostics.Debug.WriteLine($"TMDB Person Search Fallback Error: {searchEx.Message}");
                }
            }

            return null;
        }

        private static bool IsNonFilmographyWatchmodeTitle(WatchmodeDetails details, string? personFullName)
        {
            if (details.GenreNames != null &&
                details.GenreNames.Any(g =>
                    string.Equals(g, "Talk", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(g, "News", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(g, "Reality", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(g, "Soap", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (details.GenreNames != null &&
                details.GenreNames.Any(g => string.Equals(g, "Documentary", StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(personFullName) &&
                !string.IsNullOrWhiteSpace(details.Title) &&
                details.Title.Contains(personFullName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        public async Task<List<WatchmodeNetwork>> GetNetworksAsync()
        {
            var servicePath = "watchmode/networks/";
            var url = $"{BaseUrl}/networks/?apiKey={ApiKey}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, StaticMetadataCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return new List<WatchmodeNetwork>();
                return JsonSerializer.Deserialize<List<WatchmodeNetwork>>(response, _jsonOptions) ?? new List<WatchmodeNetwork>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetNetworks Error: {ex.Message}");
                return new List<WatchmodeNetwork>();
            }
        }

        public async Task<List<WatchmodeGenre>> GetGenresAsync()
        {
            var servicePath = "watchmode/genres/";
            var url = $"{BaseUrl}/genres/?apiKey={ApiKey}";
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, StaticMetadataCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return new List<WatchmodeGenre>();
                return JsonSerializer.Deserialize<List<WatchmodeGenre>>(response, _jsonOptions) ?? new List<WatchmodeGenre>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Watchmode GetGenres Error: {ex.Message}");
                return new List<WatchmodeGenre>();
            }
        }
    }
}
