using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    public interface ITmdbService
    {
        Task<List<TmdbGenre>> GetMovieGenresAsync();
        Task<List<TmdbGenre>> GetTvGenresAsync();
        Task<List<TmdbMedia>> GetPopularMoviesAsync(int page = 1);
        Task<List<TmdbMedia>> GetStreamablePopularMoviesAsync(int page = 1, string region = "US");
        Task<List<TmdbMedia>> GetPopularTvShowsAsync(int page = 1);
        Task<List<TmdbMedia>> GetStreamablePopularTvShowsAsync(int page = 1, string region = "US");
        Task<List<TmdbMedia>> DiscoverMoviesAsync(int genreId, string sortBy = "popularity.desc");
        Task<List<TmdbMedia>> DiscoverTvShowsAsync(int genreId, string sortBy = "popularity.desc");
        Task<List<TmdbMedia>> SearchMoviesAsync(string query, int? year = null);
        Task<List<TmdbMedia>> SearchTvShowsAsync(string query, int? year = null);
        Task<TmdbEpisode?> GetTvEpisodeAsync(int tvId, int seasonNumber, int episodeNumber);
        Task<List<TmdbPerson>> SearchPersonAsync(string query);
        Task<List<TmdbMedia>> GetPersonMovieCreditsAsync(int personId);
        Task<List<TmdbMedia>> GetPersonTvCreditsAsync(int personId);
        Task<List<TmdbMedia>> AdvancedSearchMoviesAsync(string query, string filter = "All");
        Task<TmdbProviderRegion?> GetProvidersAsync(int tmdbId, string type, string? targetRegion = null);
        Task<TmdbCreditsResponse?> GetCreditsAsync(int tmdbId, string mediaType = "movie");
        Task<List<WatchmodeCastCrew>> GetCastCrewAsync(int tmdbId, string mediaType = "movie");
        Task<string?> GetMovieLogoAsync(int movieId);
        Task<string?> GetTvShowLogoAsync(int tvShowId);
        Task<(string? CleanBackdropUrl, string? LogoUrl)> GetMovieBackdropAndLogoAsync(int movieId);
        Task<(string? CleanBackdropUrl, string? LogoUrl)> GetTvShowBackdropAndLogoAsync(int tvShowId);

        // Enhanced Paged, Append-To-Response & Multi-Resource Methods
        Task<TmdbResponse<TmdbMedia>> GetTrendingPagedAsync(string mediaType, string timeWindow = "week", int page = 1, string region = "US", CancellationToken cancellationToken = default);
        Task<TmdbResponse<TmdbMedia>> DiscoverMoviesPagedAsync(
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
            CancellationToken cancellationToken = default);
        Task<TmdbResponse<TmdbMedia>> DiscoverTvShowsPagedAsync(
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
            CancellationToken cancellationToken = default);
        Task<TmdbMovieDetails?> GetMovieFullDetailsAsync(int movieId, CancellationToken cancellationToken = default);
        Task<TmdbTvDetails?> GetTvFullDetailsAsync(int tvId, CancellationToken cancellationToken = default);
        Task<TmdbSeasonDetailsResponse?> GetTvSeasonAsync(int tvId, int seasonNumber, CancellationToken cancellationToken = default);
        Task<TmdbPersonDetails?> GetPersonFullDetailsAsync(int personId, CancellationToken cancellationToken = default);
        Task<string?> GetOfficialTrailerUrlAsync(int tmdbId, string mediaType, CancellationToken cancellationToken = default);
        Task<TmdbFindResponse?> FindByImdbIdAsync(string imdbId, CancellationToken cancellationToken = default);
        Task<List<TmdbProvider>> GetWatchProvidersForRegionAsync(string mediaType, string region, CancellationToken cancellationToken = default);
        Task<List<TmdbMedia>> SearchMultiMediaAsync(string query, CancellationToken cancellationToken = default);
        Task<T?> QueryAsync<T>(string endpoint, CancellationToken cancellationToken = default, TimeSpan? cacheTtl = null);
    }
}
