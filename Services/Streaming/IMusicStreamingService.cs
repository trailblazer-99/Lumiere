using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    public interface IMusicStreamingService
    {
        Task<List<ITunesTrack>> GetTopTracksAsync(int limit = 150);
        Task<List<ITunesTrack>> SearchTracksAsync(string query, int limit = 150);
        Task<List<ITunesTrack>> SearchAlbumsAsync(string query, int limit = 150);
        Task<List<ITunesTrack>> SearchArtistsAsync(string query, int limit = 150);
        Task<List<OdesliProvider>> GetStreamingLinksAsync(string trackViewUrl);
        Task<List<ITunesTrack>> SearchPlaylistsAsync(string query, int limit = 150);
        Task<List<ITunesTrack>> SearchProducersAsync(string query, int limit = 150);
        Task<List<ITunesTrack>> SearchLyricistsAsync(string query, int limit = 150);
        Task<List<ITunesTrack>> SearchComposersAsync(string query, int limit = 150);

        Task<List<ITunesTrack>> GetChartTracksAsync(string country = "", int limit = 50, CancellationToken cancellationToken = default);
        Task<List<ITunesTrack>> SearchMusicAsync(string query, string entity = "song", int limit = 50, string? attribute = null, CancellationToken cancellationToken = default);
        Task<List<ITunesTrack>> LookupCollectionTracksAsync(string collectionId, string country = "", int limit = 25, CancellationToken cancellationToken = default);
        Task<List<ITunesTrack>> LookupArtistTopTracksAsync(string artistId, string country = "", int limit = 15, CancellationToken cancellationToken = default);
        Task<List<OdesliProvider>> GetStreamingLinksAsync(string trackViewUrl, CancellationToken cancellationToken);

        Task<List<ITunesTrack>> GetChartAlbumsAsync(string country = "", int limit = 25, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<ITunesTrack>());

        Task<List<ITunesTrack>> GetGenreChartTracksAsync(string country, int genreId, string feedType = "topsongs", int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<ITunesTrack>());

        Task<List<ITunesTrack>> SearchMusicRegionalAsync(string query, string entity = "song", string country = "", int limit = 30, int offset = 0, string? attribute = null, CancellationToken cancellationToken = default)
            => SearchMusicAsync(query, entity, limit, attribute, cancellationToken);

        Task<List<ITunesTrack>> LookupArtistDiscographyAsync(string artistId, string country = "", int albumLimit = 20, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<ITunesTrack>());

        Task<List<ITunesTrack>> SearchMusicVideosAsync(string query, string country = "", int limit = 10, CancellationToken cancellationToken = default)
            => Task.FromResult(new List<ITunesTrack>());
    }
}
