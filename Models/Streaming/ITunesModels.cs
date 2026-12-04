using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LumiereMediaPlayer.Models.Streaming
{
    public class ITunesResponse
    {
        [JsonPropertyName("results")]
        public List<ITunesTrack> Results { get; set; } = new();
    }

    public class ITunesTrack
    {
        [JsonPropertyName("wrapperType")]
        public string? WrapperType { get; set; }

        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("trackId")]
        public long TrackId { get; set; }

        [JsonPropertyName("collectionId")]
        public long? CollectionId { get; set; }

        [JsonPropertyName("artistId")]
        public long? ArtistId { get; set; }

        [JsonPropertyName("trackCount")]
        public int? TrackCount { get; set; }

        [JsonPropertyName("trackTimeMillis")]
        public int? TrackTimeMillis { get; set; }

        [JsonPropertyName("previewUrl")]
        public string? PreviewUrl { get; set; }

        [JsonPropertyName("trackName")]
        public string TrackName { get; set; } = string.Empty;

        [JsonPropertyName("artistName")]
        public string ArtistName { get; set; } = string.Empty;

        [JsonPropertyName("collectionName")]
        public string CollectionName { get; set; } = string.Empty;

        [JsonPropertyName("artworkUrl100")]
        public string? ArtworkUrl100 { get; set; }

        [JsonPropertyName("trackViewUrl")]
        public string? TrackViewUrl { get; set; }

        [JsonPropertyName("artistLinkUrl")]
        public string? ArtistLinkUrl { get; set; }

        [JsonPropertyName("artistViewUrl")]
        public string? ArtistViewUrl { get; set; }

        [JsonPropertyName("collectionViewUrl")]
        public string? CollectionViewUrl { get; set; }

        [JsonPropertyName("releaseDate")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("primaryGenreName")]
        public string? PrimaryGenreName { get; set; }

        [JsonPropertyName("copyright")]
        public string? Copyright { get; set; }

        public string? HighResArtworkUrl => GetArtworkUrl(600);

        public string? GetArtworkUrl(int sizePx)
        {
            if (string.IsNullOrEmpty(ArtworkUrl100)) return null;
            return ArtworkUrl100
                .Replace("100x100bb", $"{sizePx}x{sizePx}bb")
                .Replace("170x170bb", $"{sizePx}x{sizePx}bb");
        }
    }

    public class AppleRssFeedResponse
    {
        [JsonPropertyName("feed")]
        public AppleRssFeed? Feed { get; set; }
    }

    public class AppleRssFeed
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("country")]
        public string? Country { get; set; }

        [JsonPropertyName("results")]
        public List<AppleRssTrackResult> Results { get; set; } = new();
    }

    public class AppleRssTrackResult
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("artistName")]
        public string? ArtistName { get; set; }

        [JsonPropertyName("artistId")]
        public string? ArtistId { get; set; }

        [JsonPropertyName("artistUrl")]
        public string? ArtistUrl { get; set; }

        [JsonPropertyName("artworkUrl100")]
        public string? ArtworkUrl100 { get; set; }

        [JsonPropertyName("releaseDate")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("genres")]
        public List<AppleRssGenre> Genres { get; set; } = new();
    }

    public class AppleRssGenre
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }
}
