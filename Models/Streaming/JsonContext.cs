using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LumiereMediaPlayer.Models.Streaming
{
    [JsonSerializable(typeof(TmdbResponse<TmdbMedia>))]
    [JsonSerializable(typeof(TmdbMovieDetails))]
    [JsonSerializable(typeof(TmdbTvDetails))]
    [JsonSerializable(typeof(TmdbSeasonDetailsResponse))]
    [JsonSerializable(typeof(TmdbPersonDetails))]
    [JsonSerializable(typeof(TmdbVideosResponse))]
    [JsonSerializable(typeof(TmdbFindResponse))]
    [JsonSerializable(typeof(TmdbWatchProvidersCatalogResponse))]
    [JsonSerializable(typeof(TmdbEpisode))]
    [JsonSerializable(typeof(TmdbGenreResponse))]
    [JsonSerializable(typeof(TmdbProviderResponse))]
    [JsonSerializable(typeof(WatchmodeDetails))]
    [JsonSerializable(typeof(WatchmodePersonDetails))]
    [JsonSerializable(typeof(List<WatchmodeSource>))]
    [JsonSerializable(typeof(List<WatchmodeSeason>))]
    [JsonSerializable(typeof(List<WatchmodeEpisode>))]
    [JsonSerializable(typeof(List<WatchmodeCastCrew>))]
    [JsonSerializable(typeof(List<WatchmodeRelease>))]
    [JsonSerializable(typeof(ITunesResponse))]
    [JsonSerializable(typeof(AppleRssFeedResponse))]
    [JsonSerializable(typeof(MusicApiSearchResponse))]
    [JsonSerializable(typeof(MusicApiPublicSearchRequest))]
    [JsonSerializable(typeof(MusicApiPublicSearchResponse))]
    [JsonSerializable(typeof(DeezerListResponse<DeezerArtistDto>))]
    [JsonSerializable(typeof(DeezerListResponse<DeezerAlbumDto>))]
    [JsonSerializable(typeof(DeezerListResponse<DeezerTrackDto>))]
    [JsonSerializable(typeof(DeezerListResponse<DeezerPlaylistDto>))]
    [JsonSerializable(typeof(DeezerAlbumDto))]
    [JsonSerializable(typeof(DeezerPlaylistDto))]
    [JsonSerializable(typeof(DeezerTrackDto))]
    [JsonSerializable(typeof(WikipediaSummaryDto))]
    [JsonSerializable(typeof(LrclibTrackResponse))]
    [JsonSerializable(typeof(List<LrclibTrackResponse>))]
    [JsonSerializable(typeof(ListenBrainzFreshReleasesResponse))]
    [JsonSerializable(typeof(List<ListenBrainzSimilarArtistDto>))]
    [JsonSerializable(typeof(YouTubeDataSearchResponse))]
    [JsonSerializable(typeof(DiscogsSearchResponse))]
    [JsonSerializable(typeof(DiscogsReleaseDto))]
    [JsonSerializable(typeof(GeniusSearchEnvelope))]
    [JsonSerializable(typeof(GeniusSongEnvelope))]
    [JsonSerializable(typeof(WatchmodeLiveEventsResponse))]
    [JsonSerializable(typeof(WatchmodeLiveEventSourcesResponse))]
    [JsonSerializable(typeof(WatchmodeLiveCoverageResponse))]

    [JsonSerializable(typeof(LumiereMediaPlayer.Models.AppConfig))]
    [JsonSourceGenerationOptions(
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true)]
    internal partial class StreamingJsonContext : JsonSerializerContext
    {
    }
}
