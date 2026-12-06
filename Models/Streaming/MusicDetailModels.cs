using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Models.Streaming
{
    public sealed class MusicNavigationRequest
    {
        public MusicApiTrack Track { get; set; } = new();
        public string Region { get; set; } = "US";
        public bool IsFromLibrary { get; set; }
    }

    public sealed class MusicSearchOptions
    {
        public string Query { get; set; } = string.Empty;
        public string Filter { get; set; } = "Songs";
        public string Genre { get; set; } = "All Genres";
        public string Region { get; set; } = "US";
        public string SortBy { get; set; } = "Popularity";
        public string QuickFilter { get; set; } = string.Empty;
        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 30;
    }

    public sealed class MusicCatalogPageResult
    {
        public List<MusicApiTrack> Items { get; set; } = new();
        public bool HasMore { get; set; }
        public int EstimatedTotalPages { get; set; } = 1;
    }

    public sealed class MusicTrendingBundle
    {
        public List<MusicApiTrack> HeroItems { get; set; } = new();
        public List<MusicApiTrack> GridItems { get; set; } = new();
    }

    public sealed class MusicCreditPerson
    {
        public string Name { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Category { get; set; } = "Artist";
        public string? MusicBrainzId { get; set; }
        public string? ImageUrl { get; set; }
        public string FilterTarget => Category switch
        {
            "Producer" or "Engineer" => "Producers",
            "Lyricist" => "Lyricists",
            "Composer" => "Composers",
            _ => "Artists"
        };
    }

    public sealed class MusicLyricsResult
    {
        public string TrackName { get; set; } = string.Empty;
        public string ArtistName { get; set; } = string.Empty;
        public string? PlainLyrics { get; set; }
        public string? SyncedLyrics { get; set; }
        public bool IsInstrumental { get; set; }
        public string Source { get; set; } = "LRCLIB";
        public bool HasSyncedLyrics => !string.IsNullOrWhiteSpace(SyncedLyrics);
        public bool HasPlainLyrics => !string.IsNullOrWhiteSpace(PlainLyrics);
        public bool HasAnyLyrics => IsInstrumental || HasPlainLyrics || HasSyncedLyrics;
    }

    public sealed class MusicDetailBundle
    {
        public MusicApiTrack Item { get; set; } = new();
        public string Region { get; set; } = "US";
        public string? BioSummary { get; set; }
        public string? BioSourceUrl { get; set; }
        public string? GeniusUrl { get; set; }
        public string? CreditSourcesLabel { get; set; }
        public string? ReleaseDate { get; set; }
        public string? RecordLabel { get; set; }
        public string? CountryArea { get; set; }
        public string? ActiveYears { get; set; }
        public List<string> Genres { get; set; } = new();
        public List<MusicApiTrack> Tracklist { get; set; } = new();
        public List<MusicApiTrack> DiscographyAlbums { get; set; } = new();
        public List<MusicCreditPerson> Credits { get; set; } = new();
        public List<MusicApiTrack> SimilarArtists { get; set; } = new();
        public List<MusicApiTrack> MusicVideos { get; set; } = new();
        public MusicLyricsResult? Lyrics { get; set; }
        public MediaItem? LocalMatch { get; set; }
    }

    public sealed class DeezerListResponse<T>
    {
        [JsonPropertyName("data")]
        public List<T> Data { get; set; } = new();

        [JsonPropertyName("total")]
        public int Total { get; set; }

        [JsonPropertyName("next")]
        public string? Next { get; set; }
    }

    public sealed class DeezerArtistDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("picture")]
        public string? Picture { get; set; }

        [JsonPropertyName("picture_medium")]
        public string? PictureMedium { get; set; }

        [JsonPropertyName("picture_big")]
        public string? PictureBig { get; set; }

        [JsonPropertyName("picture_xl")]
        public string? PictureXl { get; set; }

        [JsonPropertyName("nb_album")]
        public int? NbAlbum { get; set; }

        [JsonPropertyName("nb_fan")]
        public long? NbFan { get; set; }

        public string? BestPicture => !string.IsNullOrWhiteSpace(PictureXl)
            ? PictureXl
            : (!string.IsNullOrWhiteSpace(PictureBig) ? PictureBig : PictureMedium ?? Picture);
    }

    public sealed class DeezerAlbumDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("cover")]
        public string? Cover { get; set; }

        [JsonPropertyName("cover_medium")]
        public string? CoverMedium { get; set; }

        [JsonPropertyName("cover_big")]
        public string? CoverBig { get; set; }

        [JsonPropertyName("cover_xl")]
        public string? CoverXl { get; set; }

        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("fans")]
        public long? Fans { get; set; }

        [JsonPropertyName("nb_tracks")]
        public int? NbTracks { get; set; }

        [JsonPropertyName("artist")]
        public DeezerArtistDto? Artist { get; set; }

        [JsonPropertyName("tracks")]
        public DeezerListResponse<DeezerTrackDto>? Tracks { get; set; }

        public string? BestCover => !string.IsNullOrWhiteSpace(CoverXl)
            ? CoverXl
            : (!string.IsNullOrWhiteSpace(CoverBig) ? CoverBig : CoverMedium ?? Cover);
    }

    public sealed class DeezerContributorDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("role")]
        public string? Role { get; set; }

        [JsonPropertyName("picture_medium")]
        public string? PictureMedium { get; set; }
    }

    public sealed class DeezerTrackDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("readable")]
        public bool Readable { get; set; } = true;

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("title_short")]
        public string? TitleShort { get; set; }

        [JsonPropertyName("isrc")]
        public string? Isrc { get; set; }

        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("duration")]
        public int Duration { get; set; }

        [JsonPropertyName("rank")]
        public int? Rank { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("explicit_lyrics")]
        public bool ExplicitLyrics { get; set; }

        [JsonPropertyName("preview")]
        public string? Preview { get; set; }

        [JsonPropertyName("artist")]
        public DeezerArtistDto? Artist { get; set; }

        [JsonPropertyName("album")]
        public DeezerAlbumDto? Album { get; set; }

        [JsonPropertyName("contributors")]
        public List<DeezerContributorDto>? Contributors { get; set; }
    }

    public sealed class DeezerUserDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    public sealed class DeezerPlaylistDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("nb_tracks")]
        public int? NbTracks { get; set; }

        [JsonPropertyName("fans")]
        public long? Fans { get; set; }

        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("picture")]
        public string? Picture { get; set; }

        [JsonPropertyName("picture_medium")]
        public string? PictureMedium { get; set; }

        [JsonPropertyName("picture_big")]
        public string? PictureBig { get; set; }

        [JsonPropertyName("picture_xl")]
        public string? PictureXl { get; set; }

        [JsonPropertyName("user")]
        public DeezerUserDto? User { get; set; }

        [JsonPropertyName("tracks")]
        public DeezerListResponse<DeezerTrackDto>? Tracks { get; set; }

        public string? BestPicture => !string.IsNullOrWhiteSpace(PictureXl)
            ? PictureXl
            : (!string.IsNullOrWhiteSpace(PictureBig) ? PictureBig : PictureMedium ?? Picture);
    }

    public sealed class WikipediaSummaryDto
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("extract")]
        public string? Extract { get; set; }

        [JsonPropertyName("wikibase_item")]
        public string? WikibaseItem { get; set; }

        [JsonPropertyName("thumbnail")]
        public WikipediaThumbDto? Thumbnail { get; set; }

        [JsonPropertyName("originalimage")]
        public WikipediaThumbDto? OriginalImage { get; set; }
    }

    public sealed class WikipediaThumbDto
    {
        [JsonPropertyName("source")]
        public string? Source { get; set; }
    }

    public sealed class LrclibTrackResponse
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("trackName")]
        public string? TrackName { get; set; }

        [JsonPropertyName("artistName")]
        public string? ArtistName { get; set; }

        [JsonPropertyName("albumName")]
        public string? AlbumName { get; set; }

        [JsonPropertyName("duration")]
        public double? Duration { get; set; }

        [JsonPropertyName("instrumental")]
        public bool Instrumental { get; set; }

        [JsonPropertyName("plainLyrics")]
        public string? PlainLyrics { get; set; }

        [JsonPropertyName("syncedLyrics")]
        public string? SyncedLyrics { get; set; }
    }

    public sealed class ListenBrainzFreshReleasesResponse
    {
        [JsonPropertyName("payload")]
        public ListenBrainzFreshReleasesPayload? Payload { get; set; }
    }

    public sealed class ListenBrainzFreshReleasesPayload
    {
        [JsonPropertyName("releases")]
        public List<ListenBrainzFreshReleaseDto> Releases { get; set; } = new();
    }

    public sealed class ListenBrainzFreshReleaseDto
    {
        [JsonPropertyName("release_mbid")]
        public string? ReleaseMbid { get; set; }

        [JsonPropertyName("release_group_mbid")]
        public string? ReleaseGroupMbid { get; set; }

        [JsonPropertyName("release_name")]
        public string? ReleaseName { get; set; }

        [JsonPropertyName("artist_credit_name")]
        public string? ArtistCreditName { get; set; }

        [JsonPropertyName("artist_mbids")]
        public List<string>? ArtistMbids { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("release_group_primary_type")]
        public string? ReleaseGroupPrimaryType { get; set; }

        [JsonPropertyName("caa_release_mbid")]
        public string? CaaReleaseMbid { get; set; }

        [JsonPropertyName("listen_count")]
        public int? ListenCount { get; set; }
    }

    public sealed class ListenBrainzSimilarArtistDto
    {
        [JsonPropertyName("artist_mbid")]
        public string? ArtistMbid { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("comment")]
        public string? Comment { get; set; }

        [JsonPropertyName("score")]
        public int Score { get; set; }
    }

    // ── PROXY-KEYED PROVIDER DTOs (YOUTUBE / TIDAL / DISCOGS / GENIUS) ────────────────────────

    public sealed class YouTubeDataSearchResponse
    {
        [JsonPropertyName("items")]
        public List<YouTubeDataSearchItem> Items { get; set; } = new();
    }

    public sealed class YouTubeDataSearchItem
    {
        [JsonPropertyName("id")]
        public YouTubeDataVideoId? Id { get; set; }

        [JsonPropertyName("snippet")]
        public YouTubeDataSnippet? Snippet { get; set; }
    }

    public sealed class YouTubeDataVideoId
    {
        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("videoId")]
        public string? VideoId { get; set; }

        [JsonPropertyName("channelId")]
        public string? ChannelId { get; set; }

        [JsonPropertyName("playlistId")]
        public string? PlaylistId { get; set; }
    }

    public sealed class YouTubeDataSnippet
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("channelTitle")]
        public string? ChannelTitle { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    public sealed class DiscogsSearchResponse
    {
        [JsonPropertyName("results")]
        public List<DiscogsSearchResultDto> Results { get; set; } = new();
    }

    public sealed class DiscogsSearchResultDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }
    }

    public sealed class DiscogsReleaseDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("extraartists")]
        public List<DiscogsCreditArtistDto>? ExtraArtists { get; set; }

        [JsonPropertyName("tracklist")]
        public List<DiscogsTrackDto>? Tracklist { get; set; }
    }

    public sealed class DiscogsTrackDto
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("extraartists")]
        public List<DiscogsCreditArtistDto>? ExtraArtists { get; set; }
    }

    public sealed class DiscogsCreditArtistDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("role")]
        public string? Role { get; set; }
    }

    public sealed class GeniusSearchEnvelope
    {
        [JsonPropertyName("response")]
        public GeniusSearchResponseBody? Response { get; set; }
    }

    public sealed class GeniusSearchResponseBody
    {
        [JsonPropertyName("hits")]
        public List<GeniusSearchHitDto> Hits { get; set; } = new();
    }

    public sealed class GeniusSearchHitDto
    {
        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("result")]
        public GeniusSongSummaryDto? Result { get; set; }
    }

    public sealed class GeniusSongEnvelope
    {
        [JsonPropertyName("response")]
        public GeniusSongResponseBody? Response { get; set; }
    }

    public sealed class GeniusSongResponseBody
    {
        [JsonPropertyName("song")]
        public GeniusSongDetailDto? Song { get; set; }
    }

    public sealed class GeniusSongSummaryDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("primary_artist")]
        public GeniusArtistDto? PrimaryArtist { get; set; }
    }

    public sealed class GeniusSongDetailDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("producer_artists")]
        public List<GeniusArtistDto>? ProducerArtists { get; set; }

        [JsonPropertyName("writer_artists")]
        public List<GeniusArtistDto>? WriterArtists { get; set; }

        [JsonPropertyName("custom_performances")]
        public List<GeniusCustomPerformanceDto>? CustomPerformances { get; set; }
    }

    public sealed class GeniusCustomPerformanceDto
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("artists")]
        public List<GeniusArtistDto>? Artists { get; set; }
    }

    public sealed class GeniusArtistDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("image_url")]
        public string? ImageUrl { get; set; }
    }
}
