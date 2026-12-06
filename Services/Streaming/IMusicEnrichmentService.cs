using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    public sealed class MusicArtistMetadataResult
    {
        public string? MusicBrainzId { get; set; }
        public string? DeezerArtistId { get; set; }
        public string? WikipediaSlug { get; set; }
        public string? WikidataId { get; set; }
        public string? CountryArea { get; set; }
        public string? ActiveYears { get; set; }
        public string? ArtworkUrl { get; set; }
        public long? FanCount { get; set; }
        public List<string> Genres { get; set; } = new();
        public MusicApiExternalUrls ExternalUrls { get; set; } = new();
    }

    public sealed class MusicTrackCreditsResult
    {
        public string? MusicBrainzId { get; set; }
        public string? Isrc { get; set; }
        public string? WikidataId { get; set; }
        public List<MusicCreditPerson> Credits { get; set; } = new();
        public MusicApiExternalUrls ExternalUrls { get; set; } = new();
    }

    public sealed class MusicDeezerAlbumResult
    {
        public MusicApiTrack? Album { get; set; }
        public List<MusicApiTrack> Tracks { get; set; } = new();
    }

    public interface IMusicEnrichmentService
    {
        Task<List<MusicApiTrack>> SearchDeezerTracksAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> SearchDeezerAlbumsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> SearchDeezerArtistsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> SearchDeezerPlaylistsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> GetDeezerChartTracksAsync(int limit = 25, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> GetDeezerGenreArtistsAsync(int deezerGenreId, int limit = 20, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> GetDeezerPlaylistTracksAsync(string playlistId, int limit = 50, CancellationToken cancellationToken = default);
        Task<MusicDeezerAlbumResult> GetDeezerAlbumDetailsAsync(string albumId, CancellationToken cancellationToken = default);
        Task<(MusicApiTrack? Track, List<MusicCreditPerson> Credits)> LookupDeezerTrackByIsrcAsync(string isrc, CancellationToken cancellationToken = default);
        Task<(MusicApiTrack? Track, List<MusicCreditPerson> Credits)> GetDeezerTrackByIdAsync(string trackId, CancellationToken cancellationToken = default);
        Task<(MusicApiTrack? Artist, List<MusicApiTrack> RelatedArtists)> GetDeezerArtistAndRelatedAsync(string artistId, int limit = 15, CancellationToken cancellationToken = default);

        Task<List<MusicApiTrack>> SearchMusicBrainzCreditsAsync(string query, string roleFilter, int limit = 15, CancellationToken cancellationToken = default);
        Task<MusicTrackCreditsResult> GetTrackCreditsAndUrlsAsync(string trackName, string? artistName, string? isrc, CancellationToken cancellationToken = default);
        Task<MusicArtistMetadataResult> GetArtistMetadataAsync(string artistName, CancellationToken cancellationToken = default);
        Task<MusicArtistMetadataResult> GetReleaseGroupMetadataAsync(string albumTitle, string? artistName, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MusicArtistMetadataResult());

        Task<List<MusicApiTrack>> GetListenBrainzFreshReleasesAsync(int days = 14, int limit = 25, CancellationToken cancellationToken = default);
        Task<List<MusicApiTrack>> GetListenBrainzSimilarArtistsAsync(string artistMbid, int limit = 15, CancellationToken cancellationToken = default);

        Task<WikipediaSummaryDto?> GetWikipediaSummaryAsync(string titleOrSlug, CancellationToken cancellationToken = default);
        Task<MusicApiExternalUrls> GetWikidataExternalUrlsAsync(string wikidataId, CancellationToken cancellationToken = default);

        Task<MusicLyricsResult?> GetLyricsAsync(string trackName, string artistName, string? albumName = null, int? durationSeconds = null, CancellationToken cancellationToken = default);
    }
}
