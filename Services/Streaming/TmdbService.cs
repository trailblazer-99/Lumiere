using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Services.Streaming
{
    public class TmdbService : ITmdbService
    {
        private static string ApiKey => "";
        private const string BaseUrl = "https://api.tmdb.org/3";
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

        private static readonly TimeSpan ShortSearchCacheTtl = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan DetailsCacheTtl = TimeSpan.FromMinutes(20);
        private static readonly TimeSpan StaticMetadataCacheTtl = TimeSpan.FromHours(6);

        private static readonly HashSet<int> ExcludedCreditGenreIds = new()
        {
            10767, // Talk
            10763, // News
            10764  // Reality
        };

        public async Task<List<TmdbGenre>> GetMovieGenresAsync()
            => await FetchGenresAsync("tmdb/genre/movie/list?language=en-US", $"{BaseUrl}/genre/movie/list?api_key={ApiKey}&language=en-US");

        public async Task<List<TmdbGenre>> GetTvGenresAsync()
            => await FetchGenresAsync("tmdb/genre/tv/list?language=en-US", $"{BaseUrl}/genre/tv/list?api_key={ApiKey}&language=en-US");

        public async Task<List<TmdbMedia>> GetPopularMoviesAsync(int page = 1)
        {
            var servicePath = $"tmdb/movie/popular?page={page}&language=en-US";
            var url = $"{BaseUrl}/movie/popular?api_key={ApiKey}&page={page}&language=en-US";
            return (await FetchMediaResponseAsync(servicePath, url, CatalogCacheTtl)).Results;
        }

        public async Task<List<TmdbMedia>> GetStreamablePopularMoviesAsync(int page = 1, string region = "US")
        {
            var paged = await DiscoverMoviesPagedAsync(page: page, region: region, minVoteCount: 25);
            if (paged.Results.Count > 0) return paged.Results;
            return await GetPopularMoviesAsync(page);
        }

        public async Task<List<TmdbMedia>> GetPopularTvShowsAsync(int page = 1)
        {
            var servicePath = $"tmdb/tv/popular?page={page}&language=en-US";
            var url = $"{BaseUrl}/tv/popular?api_key={ApiKey}&page={page}&language=en-US";
            return (await FetchMediaResponseAsync(servicePath, url, CatalogCacheTtl)).Results;
        }

        public async Task<List<TmdbMedia>> GetStreamablePopularTvShowsAsync(int page = 1, string region = "US")
        {
            var paged = await DiscoverTvShowsPagedAsync(page: page, region: region, minVoteCount: 20);
            if (paged.Results.Count > 0) return paged.Results;
            return await GetPopularTvShowsAsync(page);
        }

        public async Task<List<TmdbMedia>> DiscoverMoviesAsync(int genreId, string sortBy = "popularity.desc")
        {
            var paged = await DiscoverMoviesPagedAsync(
                genreId: genreId > 0 ? genreId : null,
                sortBy: sortBy,
                region: RegionHelper.GetDefaultDetectedRegion());
            return paged.Results;
        }

        public async Task<List<TmdbMedia>> DiscoverTvShowsAsync(int genreId, string sortBy = "popularity.desc")
        {
            var paged = await DiscoverTvShowsPagedAsync(
                genreId: genreId > 0 ? genreId : null,
                sortBy: sortBy,
                region: RegionHelper.GetDefaultDetectedRegion());
            return paged.Results;
        }

        public Task<TmdbResponse<TmdbMedia>> GetTrendingPagedAsync(
            string mediaType,
            string timeWindow = "week",
            int page = 1,
            string region = "US",
            CancellationToken cancellationToken = default)
        {
            string type = (mediaType is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            string window = string.Equals(timeWindow, "day", StringComparison.OrdinalIgnoreCase) ? "day" : "week";
            string reg = RegionHelper.NormalizeIsoRegion(region);

            var servicePath = $"tmdb/trending/{type}/{window}?page={page}&language=en-US&region={reg}";
            var url = $"{BaseUrl}/trending/{type}/{window}?api_key={ApiKey}&page={page}&language=en-US&region={reg}";
            return FetchMediaResponseAsync(servicePath, url, CatalogCacheTtl, cancellationToken);
        }

        public Task<TmdbResponse<TmdbMedia>> DiscoverMoviesPagedAsync(
            int page = 1,
            string region = "US",
            string watchMonetizationTypes = "flatrate|free|ads|rent|buy",
            string? watchProviderIds = null,
            int? genreId = null,
            string sortBy = "popularity.desc",
            double? minVoteAverage = null,
            int? minVoteCount = null,
            string? certificationCountry = null,
            string? certification = null,
            CancellationToken cancellationToken = default)
        {
            string query = BuildDiscoverQuery(
                page: page,
                region: region,
                watchMonetizationTypes: watchMonetizationTypes,
                watchProviderIds: watchProviderIds,
                genreId: genreId,
                networkId: null,
                sortBy: sortBy,
                minVoteAverage: minVoteAverage,
                minVoteCount: minVoteCount,
                certificationCountry: certificationCountry,
                certification: certification);

            return FetchMediaResponseAsync($"tmdb/discover/movie?{query}", $"{BaseUrl}/discover/movie?api_key={ApiKey}&{query}", CatalogCacheTtl, cancellationToken);
        }

        public Task<TmdbResponse<TmdbMedia>> DiscoverTvShowsPagedAsync(
            int page = 1,
            string region = "US",
            string watchMonetizationTypes = "flatrate|free|ads|rent|buy",
            string? watchProviderIds = null,
            int? genreId = null,
            int? networkId = null,
            string sortBy = "popularity.desc",
            double? minVoteAverage = null,
            int? minVoteCount = null,
            string? certificationCountry = null,
            string? certification = null,
            CancellationToken cancellationToken = default)
        {
            string query = BuildDiscoverQuery(
                page: page,
                region: region,
                watchMonetizationTypes: watchMonetizationTypes,
                watchProviderIds: watchProviderIds,
                genreId: genreId,
                networkId: networkId,
                sortBy: sortBy,
                minVoteAverage: minVoteAverage,
                minVoteCount: minVoteCount,
                certificationCountry: certificationCountry,
                certification: certification);

            return FetchMediaResponseAsync($"tmdb/discover/tv?{query}", $"{BaseUrl}/discover/tv?api_key={ApiKey}&{query}", CatalogCacheTtl, cancellationToken);
        }

        private static string BuildDiscoverQuery(
            int page,
            string region,
            string watchMonetizationTypes,
            string? watchProviderIds,
            int? genreId,
            int? networkId,
            string sortBy,
            double? minVoteAverage,
            int? minVoteCount,
            string? certificationCountry,
            string? certification)
        {
            string reg = RegionHelper.NormalizeIsoRegion(region);
            string effectiveSort = string.IsNullOrWhiteSpace(sortBy) ? "popularity.desc" : sortBy;

            var sb = new StringBuilder();
            sb.Append($"page={Math.Max(1, page)}");
            sb.Append("&language=en-US");
            sb.Append("&include_adult=false");
            sb.Append($"&sort_by={Uri.EscapeDataString(effectiveSort)}");
            sb.Append($"&watch_region={reg}");

            if (!string.IsNullOrWhiteSpace(watchMonetizationTypes))
            {
                sb.Append($"&with_watch_monetization_types={Uri.EscapeDataString(watchMonetizationTypes)}");
            }
            if (!string.IsNullOrWhiteSpace(watchProviderIds))
            {
                sb.Append($"&with_watch_providers={Uri.EscapeDataString(watchProviderIds)}");
            }
            if (genreId is > 0)
            {
                sb.Append($"&with_genres={genreId.Value}");
            }
            if (networkId is > 0)
            {
                sb.Append($"&with_networks={networkId.Value}");
            }
            if (minVoteAverage is > 0)
            {
                sb.Append($"&vote_average.gte={minVoteAverage.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            }
            int? effectiveMinVotes = minVoteCount;
            if (!effectiveMinVotes.HasValue && (effectiveSort.Contains("vote_average", StringComparison.OrdinalIgnoreCase) || minVoteAverage is > 0))
            {
                effectiveMinVotes = 50;
            }
            if (effectiveMinVotes is > 0)
            {
                sb.Append($"&vote_count.gte={effectiveMinVotes.Value}");
            }
            if (!string.IsNullOrWhiteSpace(certificationCountry) && !string.IsNullOrWhiteSpace(certification))
            {
                sb.Append($"&certification_country={Uri.EscapeDataString(certificationCountry)}");
                sb.Append($"&certification={Uri.EscapeDataString(certification)}");
            }

            return sb.ToString();
        }

        public async Task<List<TmdbMedia>> SearchMoviesAsync(string query, int? year = null)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<TmdbMedia>();
            var yearParam = year.HasValue ? $"&year={year.Value}" : "";
            var servicePath = $"tmdb/search/movie?query={Uri.EscapeDataString(query)}{yearParam}&language=en-US&include_adult=false";
            var url = $"{BaseUrl}/search/movie?api_key={ApiKey}&query={Uri.EscapeDataString(query)}{yearParam}&language=en-US&include_adult=false";
            return (await FetchMediaResponseAsync(servicePath, url, ShortSearchCacheTtl)).Results;
        }

        public async Task<List<TmdbMedia>> SearchTvShowsAsync(string query, int? year = null)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<TmdbMedia>();
            var yearParam = year.HasValue ? $"&first_air_date_year={year.Value}" : "";
            var servicePath = $"tmdb/search/tv?query={Uri.EscapeDataString(query)}{yearParam}&language=en-US&include_adult=false";
            var url = $"{BaseUrl}/search/tv?api_key={ApiKey}&query={Uri.EscapeDataString(query)}{yearParam}&language=en-US&include_adult=false";
            return (await FetchMediaResponseAsync(servicePath, url, ShortSearchCacheTtl)).Results;
        }

        public async Task<List<TmdbMedia>> SearchMultiMediaAsync(string query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<TmdbMedia>();
            var servicePath = $"tmdb/search/multi?query={Uri.EscapeDataString(query)}&language=en-US&include_adult=false";
            var url = $"{BaseUrl}/search/multi?api_key={ApiKey}&query={Uri.EscapeDataString(query)}&language=en-US&include_adult=false";
            return (await FetchMediaResponseAsync(servicePath, url, ShortSearchCacheTtl, cancellationToken)).Results;
        }

        public async Task<TmdbEpisode?> GetTvEpisodeAsync(int tvId, int seasonNumber, int episodeNumber)
        {
            var servicePath = $"tmdb/tv/{tvId}/season/{seasonNumber}/episode/{episodeNumber}";
            var url = $"{BaseUrl}/tv/{tvId}/season/{seasonNumber}/episode/{episodeNumber}?api_key={ApiKey}";
            return await QueryAsync<TmdbEpisode>($"tv/{tvId}/season/{seasonNumber}/episode/{episodeNumber}", CancellationToken.None, DetailsCacheTtl);
        }

        public Task<TmdbSeasonDetailsResponse?> GetTvSeasonAsync(int tvId, int seasonNumber, CancellationToken cancellationToken = default)
        {
            return QueryAsync<TmdbSeasonDetailsResponse>($"tv/{tvId}/season/{seasonNumber}?language=en-US", cancellationToken, DetailsCacheTtl);
        }

        public Task<TmdbMovieDetails?> GetMovieFullDetailsAsync(int movieId, CancellationToken cancellationToken = default)
        {
            return QueryAsync<TmdbMovieDetails>(
                $"movie/{movieId}?append_to_response=credits,videos,watch/providers,recommendations,release_dates,external_ids,images&include_image_language=en,null&language=en-US",
                cancellationToken,
                DetailsCacheTtl);
        }

        public Task<TmdbTvDetails?> GetTvFullDetailsAsync(int tvId, CancellationToken cancellationToken = default)
        {
            return QueryAsync<TmdbTvDetails>(
                $"tv/{tvId}?append_to_response=aggregate_credits,videos,watch/providers,recommendations,content_ratings,external_ids,images&include_image_language=en,null&language=en-US",
                cancellationToken,
                DetailsCacheTtl);
        }

        public Task<TmdbPersonDetails?> GetPersonFullDetailsAsync(int personId, CancellationToken cancellationToken = default)
        {
            return QueryAsync<TmdbPersonDetails>(
                $"person/{personId}?append_to_response=combined_credits&language=en-US",
                cancellationToken,
                DetailsCacheTtl);
        }

        public async Task<string?> GetOfficialTrailerUrlAsync(int tmdbId, string mediaType, CancellationToken cancellationToken = default)
        {
            if (tmdbId <= 0) return null;
            string type = (mediaType is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            var videos = await QueryAsync<TmdbVideosResponse>($"{type}/{tmdbId}/videos?language=en-US", cancellationToken, DetailsCacheTtl);
            return videos?.SelectBestTrailerUrl();
        }

        public Task<TmdbFindResponse?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(imdbId)) return Task.FromResult<TmdbFindResponse?>(null);
            return QueryAsync<TmdbFindResponse>($"find/{Uri.EscapeDataString(imdbId)}?external_source=imdb_id", cancellationToken, DetailsCacheTtl);
        }

        public async Task<List<TmdbProvider>> GetWatchProvidersForRegionAsync(string mediaType, string region, CancellationToken cancellationToken = default)
        {
            string type = (mediaType is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            string reg = RegionHelper.NormalizeIsoRegion(region);
            var catalog = await QueryAsync<TmdbWatchProvidersCatalogResponse>(
                $"watch/providers/{type}?watch_region={reg}&language=en-US",
                cancellationToken,
                StaticMetadataCacheTtl);
            return catalog?.Results?.OrderBy(p => p.DisplayPriority).ToList() ?? new List<TmdbProvider>();
        }

        public async Task<List<TmdbPerson>> SearchPersonAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<TmdbPerson>();
            var data = await QueryAsync<TmdbResponse<TmdbPerson>>($"search/person?query={Uri.EscapeDataString(query)}&language=en-US", CancellationToken.None, ShortSearchCacheTtl);
            return data?.Results ?? new List<TmdbPerson>();
        }

        public async Task<List<TmdbMedia>> GetPersonMovieCreditsAsync(int personId)
        {
            var data = await QueryAsync<TmdbPersonCreditsResponse>($"person/{personId}/movie_credits?language=en-US", CancellationToken.None, DetailsCacheTtl);
            if (data == null) return new List<TmdbMedia>();

            var directed = data.Crew
                .Where(c => c.Job is "Director" or "Screenplay" or "Writer" or "Producer")
                .Where(c => IsValidCreditMedia(c))
                .Cast<TmdbMedia>();
            var cast = data.Cast.Where(c => IsValidCreditMedia(c));

            return directed.Concat(cast)
                .DistinctBy(m => m.Id)
                .OrderByDescending(m => ComputeCreditScore(m))
                .ThenByDescending(m => m.DisplayYear)
                .ToList();
        }

        public async Task<List<TmdbMedia>> GetPersonTvCreditsAsync(int personId)
        {
            var data = await QueryAsync<TmdbPersonCreditsResponse>($"person/{personId}/tv_credits?language=en-US", CancellationToken.None, DetailsCacheTtl);
            if (data == null) return new List<TmdbMedia>();

            var created = data.Crew
                .Where(c => c.Job is "Executive Producer" or "Creator" or "Director" or "Writer")
                .Where(c => IsValidCreditMedia(c))
                .Cast<TmdbMedia>();
            var cast = data.Cast.Where(c => IsValidCreditMedia(c));

            return created.Concat(cast)
                .DistinctBy(m => m.Id)
                .OrderByDescending(m => ComputeCreditScore(m))
                .ThenByDescending(m => m.DisplayYear)
                .ToList();
        }

        private static bool IsValidCreditMedia(TmdbMedia media)
        {
            if (media.GenreIds != null && media.GenreIds.Any(g => ExcludedCreditGenreIds.Contains(g)))
            {
                return false;
            }
            return media.VoteCount >= 10 || !string.IsNullOrEmpty(media.PosterPath);
        }

        private static double ComputeCreditScore(TmdbMedia m)
        {
            double voteWeight = m.VoteCount > 0 ? Math.Log10(m.VoteCount + 1.0) * (m.VoteCount >= 25 ? 12.0 : 4.0) : 0.0;
            double ratingWeight = m.VoteCount >= 25 ? m.VoteAverage * 1.5 : 0.0;
            return voteWeight + ratingWeight;
        }

        /// <summary>
        /// Search movies with an optional filter category.
        /// </summary>
        public async Task<List<TmdbMedia>> AdvancedSearchMoviesAsync(string query, string filter = "All")
        {
            return await SearchMoviesAsync(query);
        }

        public async Task<TmdbProviderRegion?> GetProvidersAsync(int tmdbId, string type, string? targetRegion = null)
        {
            string normalizedType = (type is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            var data = await QueryAsync<TmdbProviderResponse>($"{normalizedType}/{tmdbId}/watch/providers", CancellationToken.None, DetailsCacheTtl);

            if (data?.Results != null)
            {
                var region = !string.IsNullOrEmpty(targetRegion) ? targetRegion : await RegionHelper.GetCurrentRegionAsync();
                string regCode = RegionHelper.NormalizeIsoRegion(region);
                if (data.Results.TryGetValue(regCode, out var localRegion))
                {
                    return localRegion;
                }
                if (string.IsNullOrEmpty(targetRegion))
                {
                    return data.Results.Values.FirstOrDefault();
                }
            }
            return null;
        }

        public static bool HasStreamingProviders(TmdbProviderRegion? region)
        {
            if (region == null) return false;
            return (region.Flatrate != null && region.Flatrate.Count > 0) ||
                   (region.Free != null && region.Free.Count > 0) ||
                   (region.Ads != null && region.Ads.Count > 0) ||
                   (region.Rent != null && region.Rent.Count > 0) ||
                   (region.Buy != null && region.Buy.Count > 0);
        }

        private async Task<List<TmdbGenre>> FetchGenresAsync(string servicePath, string url)
        {
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, CancellationToken.None, StaticMetadataCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return new List<TmdbGenre>();
                var data = JsonSerializer.Deserialize<TmdbGenreResponse>(response, _jsonOptions);
                return data?.Genres ?? new List<TmdbGenre>();
            }
            catch
            {
                return new List<TmdbGenre>();
            }
        }

        public async Task<TmdbCreditsResponse?> GetCreditsAsync(int tmdbId, string mediaType = "movie")
        {
            var type = (mediaType is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            return await QueryAsync<TmdbCreditsResponse>($"{type}/{tmdbId}/credits", CancellationToken.None, DetailsCacheTtl);
        }

        public async Task<TmdbAggregateCreditsResponse?> GetAggregateTvCreditsAsync(int tmdbId)
        {
            return await QueryAsync<TmdbAggregateCreditsResponse>($"tv/{tmdbId}/aggregate_credits", CancellationToken.None, DetailsCacheTtl);
        }

        public async Task<List<WatchmodeCastCrew>> GetCastCrewAsync(int tmdbId, string mediaType = "movie")
        {
            if (mediaType is "tv" or "tv_series" or "tv_miniseries")
            {
                var aggregate = await GetAggregateTvCreditsAsync(tmdbId);
                var mappedAggregate = aggregate?.MapToWatchmodeCastCrew();
                if (mappedAggregate != null && mappedAggregate.Count > 0)
                {
                    return mappedAggregate;
                }
            }

            var credits = await GetCreditsAsync(tmdbId, mediaType);
            return credits?.MapToWatchmodeCastCrew() ?? new List<WatchmodeCastCrew>();
        }

        public async Task<string?> GetMovieLogoAsync(int movieId)
        {
            var (_, logo) = await GetMovieBackdropAndLogoAsync(movieId);
            return logo;
        }

        public async Task<string?> GetTvShowLogoAsync(int tvShowId)
        {
            var (_, logo) = await GetTvShowBackdropAndLogoAsync(tvShowId);
            return logo;
        }

        public Task<(string? CleanBackdropUrl, string? LogoUrl)> GetMovieBackdropAndLogoAsync(int movieId)
        {
            var servicePath = $"tmdb/movie/{movieId}/images?include_image_language=en,null";
            var url = $"{BaseUrl}/movie/{movieId}/images?api_key={ApiKey}&include_image_language=en,null";
            return FetchBackdropAndLogoAsync(servicePath, url);
        }

        public Task<(string? CleanBackdropUrl, string? LogoUrl)> GetTvShowBackdropAndLogoAsync(int tvShowId)
        {
            var servicePath = $"tmdb/tv/{tvShowId}/images?include_image_language=en,null";
            var url = $"{BaseUrl}/tv/{tvShowId}/images?api_key={ApiKey}&include_image_language=en,null";
            return FetchBackdropAndLogoAsync(servicePath, url);
        }

        private async Task<(string? CleanBackdropUrl, string? LogoUrl)> FetchBackdropAndLogoAsync(string servicePath, string fallbackUrl)
        {
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, fallbackUrl, CancellationToken.None, DetailsCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return (null, null);
                var data = JsonSerializer.Deserialize<TmdbImagesResponse>(response, _jsonOptions);
                if (data == null) return (null, null);

                string? cleanBackdropUrl = null;
                if (data.Backdrops != null && data.Backdrops.Count > 0)
                {
                    var cleanBackdrop = data.Backdrops.FirstOrDefault(b => string.IsNullOrEmpty(b.Iso639_1))
                                        ?? data.Backdrops[0];
                    cleanBackdropUrl = cleanBackdrop.BackdropUrl;
                }

                string? bestLogoUrl = null;
                if (data.Logos != null && data.Logos.Count > 0)
                {
                    var best = data.Logos.FirstOrDefault(l => string.Equals(l.Iso639_1, "en", StringComparison.OrdinalIgnoreCase))
                               ?? data.Logos[0];
                    bestLogoUrl = best.LogoUrl;
                }

                return (cleanBackdropUrl, bestLogoUrl);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TmdbService] Failed to fetch images/logos: {ex.Message}");
            }
            return (null, null);
        }

        public async Task<T?> QueryAsync<T>(string endpoint, CancellationToken cancellationToken = default, TimeSpan? cacheTtl = null)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return default;
            string cleanEndpoint = endpoint.TrimStart('/');
            string servicePath = $"tmdb/{cleanEndpoint}";
            string url = $"{BaseUrl}/{cleanEndpoint}";

            try
            {
                var response = await HttpHelper.GetStringAsync(
                    servicePath,
                    url,
                    cancellationToken,
                    cacheTtl ?? CatalogCacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return default;
                return JsonSerializer.Deserialize<T>(response, _jsonOptions);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TmdbService] QueryAsync Error ({cleanEndpoint}): {ex.Message}");
                return default;
            }
        }

        private async Task<TmdbResponse<TmdbMedia>> FetchMediaResponseAsync(
            string servicePath,
            string url,
            TimeSpan cacheTtl,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var response = await HttpHelper.GetStringAsync(servicePath, url, cancellationToken, cacheTtl);
                if (string.IsNullOrWhiteSpace(response)) return new TmdbResponse<TmdbMedia>();
                return JsonSerializer.Deserialize<TmdbResponse<TmdbMedia>>(response, _jsonOptions) ?? new TmdbResponse<TmdbMedia>();
            }
            catch
            {
                return new TmdbResponse<TmdbMedia>();
            }
        }
    }
}
