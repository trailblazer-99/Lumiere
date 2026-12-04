using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    public interface IWatchmodeService
    {
        Task<List<WatchmodeTitle>> ListMoviesAsync(int page = 1, int limit = 20, string region = "", string sourceTypes = "", string genres = "", string sourceIds = "", string sortBy = "");
        Task<List<WatchmodeTitle>> ListTvShowsAsync(int page = 1, int limit = 20, string region = "", string sourceTypes = "", string genres = "", string sourceIds = "", string networkIds = "", string sortBy = "");
        Task<WatchmodeDetails?> GetDetailsAsync(int watchmodeId);
        Task<WatchmodeDetails?> GetDetailsWithSourcesAsync(int watchmodeId, string region = "", CancellationToken cancellationToken = default);
        Task<WatchmodeDetails?> GetDetailsAsync(string titleId);
        Task<List<WatchmodeSource>> GetSourcesAsync(int watchmodeId, string region = "", string title = "");
        Task<int> ResolveWatchmodeIdAsync(string titleId, string? titleHint = null);
        Task<List<WatchmodeSource>> GetSourcesAsync(string titleId, string region = "", string title = "");
        Task<List<WatchmodeSeason>> GetSeasonsAsync(int watchmodeId);
        Task<List<WatchmodeEpisode>> GetEpisodesAsync(int watchmodeId);
        Task<List<WatchmodeCastCrew>> GetCastCrewAsync(int watchmodeId, int? tmdbId = null, string? mediaType = null);
        Task<WatchmodeChangesResponse?> GetChangesAsync(string startDate, string endDate);
        Task<List<WatchmodeTitle>> SearchAsync(string query, string type = "");
        Task<List<WatchmodeTitle>> GetSimilarTitlesAsync(int watchmodeId, int? tmdbId = null, string? expectedType = null);
        Task<List<WatchmodeProviderInfo>> GetAvailableProvidersAsync(string region = "");
        Task<WatchmodeScores?> GetScoresAsync(int watchmodeId, int? tmdbId = null, WatchmodeDetails? details = null);
        Task<List<WatchmodeRelease>> GetReleasesAsync(int watchmodeId, int? tmdbId = null);
        Task<List<WatchmodeRelease>> GetReleasesAsync(int watchmodeId, int? tmdbId, string? mediaType, CancellationToken cancellationToken = default);
        Task<WatchmodePersonDetails?> GetPersonDetailsAsync(int personId, string? fullName = null);
        Task<WatchmodePersonDetails?> GetPersonDetailsAsync(int personId, string? fullName, bool isTmdbPersonId, CancellationToken cancellationToken = default);
        Task<List<WatchmodeNetwork>> GetNetworksAsync();
        Task<List<WatchmodeGenre>> GetGenresAsync();
        Task<List<WatchmodeLiveEvent>> ListLiveEventsAsync(string? sport = null, string? league = null, string? status = null, int page = 1, int limit = 25);
        Task<List<WatchmodeLiveSource>> GetLiveEventSourcesAsync(int eventId);
        Task<WatchmodeLiveCoverageResponse> GetLiveCoverageAsync();
    }
}
