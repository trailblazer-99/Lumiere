using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace LumiereMediaPlayer.Models.Streaming
{
    public class MusicApiPublicSearchRequest
    {
        [JsonPropertyName("track")]
        public string? Track { get; set; }

        [JsonPropertyName("artist")]
        public string? Artist { get; set; }

        [JsonPropertyName("album")]
        public string? Album { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; } = "track";

        [JsonPropertyName("sources")]
        public List<string> Sources { get; set; } = new()
        {
            "spotify",
            "appleMusic",
            "youtubeMusic",
            "deezer",
            "tidal"
        };
    }

    public class MusicApiPublicSearchResponse
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("tracks")]
        public List<MusicApiPublicTrackItem> Tracks { get; set; } = new();

        [JsonPropertyName("results")]
        public List<MusicApiPublicTrackItem> Results { get; set; } = new();
    }

    public class MusicApiPublicTrackItem
    {
        [JsonPropertyName("source")]
        public string? Source { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("data")]
        public MusicApiPublicTrackData? Data { get; set; }
    }

    public class MusicApiPublicTrackData
    {
        [JsonPropertyName("externalId")]
        public string? ExternalId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("artistNames")]
        public List<string>? ArtistNames { get; set; }

        [JsonPropertyName("albumName")]
        public string? AlbumName { get; set; }

        [JsonPropertyName("imageUrl")]
        public string? ImageUrl { get; set; }

        [JsonPropertyName("previewUrl")]
        public string? PreviewUrl { get; set; }

        [JsonPropertyName("isrc")]
        public string? Isrc { get; set; }

        [JsonPropertyName("duration")]
        public int? Duration { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }
    }

    public class MusicApiSearchResponse
    {
        [JsonPropertyName("results")]
        public List<MusicApiTrack> Results { get; set; } = new();
    }

    public class MusicApiTrack
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("artist")]
        public string Artist { get; set; } = string.Empty;

        [JsonPropertyName("album")]
        public string Album { get; set; } = string.Empty;

        [JsonPropertyName("artwork_url")]
        public string? ArtworkUrl { get; set; }

        [JsonPropertyName("duration_ms")]
        public int? DurationMs { get; set; }

        [JsonPropertyName("preview_url")]
        public string? PreviewUrl { get; set; }

        [JsonPropertyName("isrc")]
        public string? Isrc { get; set; }

        [JsonPropertyName("artist_id")]
        public string? ArtistId { get; set; }

        [JsonPropertyName("album_id")]
        public string? AlbumId { get; set; }

        [JsonPropertyName("external_urls")]
        public MusicApiExternalUrls? ExternalUrls { get; set; }

        [JsonPropertyName("primary_genre")]
        public string? PrimaryGenre { get; set; }

        [JsonPropertyName("genres")]
        public List<string> Genres { get; set; } = new();

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("record_label")]
        public string? RecordLabel { get; set; }

        [JsonPropertyName("track_count")]
        public int? TrackCount { get; set; }

        [JsonPropertyName("fan_count")]
        public long? FanCount { get; set; }

        [JsonPropertyName("rank")]
        public int? Rank { get; set; }

        [JsonPropertyName("explicit_lyrics")]
        public bool ExplicitLyrics { get; set; }

        [JsonPropertyName("deezer_id")]
        public string? DeezerId { get; set; }

        [JsonPropertyName("playlist_id")]
        public string? PlaylistId { get; set; }

        [JsonPropertyName("musicbrainz_id")]
        public string? MusicBrainzId { get; set; }

        [JsonPropertyName("music_video_url")]
        public string? MusicVideoUrl { get; set; }

        [JsonPropertyName("music_video_preview_url")]
        public string? MusicVideoPreviewUrl { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonIgnore]
        private string _resultType = "Song";

        [JsonIgnore]
        public string ResultType
        {
            get => _resultType;
            set
            {
                _resultType = value switch
                {
                    "Songs" => "Song",
                    "Albums" => "Album",
                    "Artists" => "Artist",
                    "Playlists" => "Playlist",
                    "Music Videos" or "music-video" or "MusicVideo" => "Music Video",
                    "Producers" => "Producer",
                    "Lyricists" => "Lyricist",
                    "Composers" => "Composer",
                    _ => string.IsNullOrWhiteSpace(value) ? "Song" : value
                };
            }
        }

        [JsonIgnore]
        public string DisplaySubtitle
        {
            get
            {
                if (ResultType == "Artist")
                {
                    return FanCount.HasValue && FanCount.Value > 0
                        ? $"Artist \u2022 {FormatCount(FanCount.Value)} fans"
                        : "Artist";
                }
                if (ResultType == "Album")
                {
                    return !string.IsNullOrWhiteSpace(DisplayArtist) ? $"Album \u2022 {DisplayArtist}" : "Album";
                }
                if (ResultType == "Playlist")
                {
                    return TrackCount.HasValue && TrackCount.Value > 0
                        ? (!string.IsNullOrWhiteSpace(DisplayArtist) ? $"{DisplayArtist} \u2022 {TrackCount.Value} tracks" : $"Playlist \u2022 {TrackCount.Value} tracks")
                        : (!string.IsNullOrWhiteSpace(DisplayArtist) ? $"Playlist \u2022 {DisplayArtist}" : "Playlist");
                }
                if (ResultType == "Music Video")
                {
                    return !string.IsNullOrWhiteSpace(DisplayArtist) ? $"Music Video \u2022 {DisplayArtist}" : "Music Video";
                }
                return DisplayArtist;
            }
        }

        [JsonIgnore]
        public string DisplayYear
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ReleaseDate)) return string.Empty;
                string trimmed = ReleaseDate.Trim();
                return trimmed.Length >= 4 && char.IsDigit(trimmed[0]) && char.IsDigit(trimmed[1]) && char.IsDigit(trimmed[2]) && char.IsDigit(trimmed[3])
                    ? trimmed.Substring(0, 4)
                    : trimmed;
            }
        }

        [JsonIgnore]
        public string TrackName => Name;

        [JsonIgnore]
        public string ArtistName => Artist;

        public string HighResArtworkUrl => ArtworkUrl ?? string.Empty;
        public string DisplayArtist => Artist ?? string.Empty;

        [JsonIgnore]
        public bool HasPreview => !string.IsNullOrWhiteSpace(PreviewUrl);

        [JsonIgnore]
        public bool HasMusicVideoPreview => !string.IsNullOrWhiteSpace(MusicVideoPreviewUrl);

        [JsonIgnore]
        public bool HasMusicVideo => HasMusicVideoPreview || !string.IsNullOrWhiteSpace(MusicVideoUrl);

        [JsonIgnore]
        public string PlayToolTip => HasPreview
            ? "Play 30s Preview (courtesy of iTunes)"
            : (HasMusicVideoPreview ? "Play 30s Video Preview (courtesy of iTunes)" : "View Details");

        [JsonIgnore]
        public string QueueToolTip => HasPreview ? "Add 30s Preview to Queue" : "Preview unavailable";

        [JsonIgnore]
        public string FormattedDuration
        {
            get
            {
                if (!DurationMs.HasValue || DurationMs.Value <= 0) return string.Empty;
                var ts = TimeSpan.FromMilliseconds(DurationMs.Value);
                return ts.TotalHours >= 1
                    ? ts.ToString(@"h\:mm\:ss")
                    : ts.ToString(@"m\:ss");
            }
        }

        private static string FormatCount(long count)
        {
            if (count >= 1_000_000) return $"{count / 1_000_000.0:0.#}M";
            if (count >= 1_000) return $"{count / 1_000.0:0.#}K";
            return count.ToString();
        }

        public string? TrackViewUrl =>
            ExternalUrls?.Spotify
            ?? ExternalUrls?.AppleMusic
            ?? ExternalUrls?.YouTubeMusic
            ?? ExternalUrls?.Deezer
            ?? null;

        public bool HasSpotify => !string.IsNullOrEmpty(ExternalUrls?.Spotify);
        public bool HasAppleMusic => !string.IsNullOrEmpty(ExternalUrls?.AppleMusic);
        public bool HasTidal => !string.IsNullOrEmpty(ExternalUrls?.Tidal);
        public bool HasDeezer => !string.IsNullOrEmpty(ExternalUrls?.Deezer);
        public bool HasYouTubeMusic => !string.IsNullOrEmpty(ExternalUrls?.YouTubeMusic);

        public static MusicApiTrack FromITunesTrack(ITunesTrack track)
        {
            bool isMusicVideo = string.Equals(track.Kind, "music-video", StringComparison.OrdinalIgnoreCase);
            string primaryId = track.TrackId > 0
                ? track.TrackId.ToString()
                : (track.CollectionId?.ToString() ?? track.ArtistId?.ToString() ?? string.Empty);

            string? resolvedAppleUrl = !string.IsNullOrWhiteSpace(track.TrackViewUrl)
                ? track.TrackViewUrl
                : (!string.IsNullOrWhiteSpace(track.CollectionViewUrl) ? track.CollectionViewUrl : track.ArtistLinkUrl ?? track.ArtistViewUrl);

            var genres = !string.IsNullOrWhiteSpace(track.PrimaryGenreName)
                ? new List<string> { track.PrimaryGenreName! }
                : new List<string>();

            return new MusicApiTrack
            {
                Id = primaryId,
                Name = track.TrackName ?? string.Empty,
                Artist = track.ArtistName ?? string.Empty,
                Album = track.CollectionName ?? string.Empty,
                ArtworkUrl = track.HighResArtworkUrl,
                DurationMs = track.TrackTimeMillis,
                PreviewUrl = isMusicVideo ? null : track.PreviewUrl,
                ArtistId = track.ArtistId > 0 ? track.ArtistId.ToString() : null,
                AlbumId = track.CollectionId > 0 ? track.CollectionId.ToString() : null,
                PrimaryGenre = track.PrimaryGenreName,
                Genres = genres,
                ReleaseDate = track.ReleaseDate,
                RecordLabel = track.Copyright,
                TrackCount = track.TrackCount,
                ResultType = isMusicVideo ? "Music Video" : "Song",
                MusicVideoUrl = isMusicVideo ? resolvedAppleUrl : null,
                MusicVideoPreviewUrl = isMusicVideo ? track.PreviewUrl : null,
                ExternalUrls = new MusicApiExternalUrls
                {
                    AppleMusic = resolvedAppleUrl
                }
            };
        }

        public static MusicApiTrack? FromMusicApiPublicItem(MusicApiPublicTrackItem item)
        {
            if (item?.Data == null) return null;
            var data = item.Data;
            if (string.IsNullOrWhiteSpace(data.Name) && string.IsNullOrWhiteSpace(data.Url)) return null;

            var urls = new MusicApiExternalUrls();
            AssignSourceUrl(urls, item.Source, data.Url);

            return new MusicApiTrack
            {
                Id = data.ExternalId ?? string.Empty,
                Name = data.Name ?? string.Empty,
                Artist = data.ArtistNames != null && data.ArtistNames.Count > 0
                    ? string.Join(", ", data.ArtistNames)
                    : string.Empty,
                Album = data.AlbumName ?? string.Empty,
                ArtworkUrl = data.ImageUrl,
                DurationMs = data.Duration,
                PreviewUrl = data.PreviewUrl,
                Isrc = data.Isrc,
                ExternalUrls = urls
            };
        }

        public static List<MusicApiTrack> FromMusicApiPublicItems(IEnumerable<MusicApiPublicTrackItem>? items, string resultType = "Song")
        {
            if (items == null) return new List<MusicApiTrack>();

            var aggregated = new List<MusicApiTrack>();
            var keyLookup = new Dictionary<string, MusicApiTrack>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                if (item?.Data == null ||
                    string.Equals(item.Status, "error", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var data = item.Data;
                if (string.IsNullOrWhiteSpace(data.Name) && string.IsNullOrWhiteSpace(data.Url))
                {
                    continue;
                }

                string primaryArtist = data.ArtistNames?.FirstOrDefault() ?? string.Empty;
                string? isrcKey = !string.IsNullOrWhiteSpace(data.Isrc) ? $"isrc:{data.Isrc.Trim()}" : null;
                string nameKey = $"title:{(data.Name ?? string.Empty).Trim().ToLowerInvariant()}|{primaryArtist.Trim().ToLowerInvariant()}";

                MusicApiTrack? existing = null;
                if (isrcKey != null) keyLookup.TryGetValue(isrcKey, out existing);
                if (existing == null) keyLookup.TryGetValue(nameKey, out existing);

                if (existing == null)
                {
                    var created = FromMusicApiPublicItem(item);
                    if (created == null) continue;
                    created.ResultType = resultType;
                    aggregated.Add(created);
                    if (isrcKey != null) keyLookup[isrcKey] = created;
                    keyLookup[nameKey] = created;
                }
                else
                {
                    existing.ExternalUrls ??= new MusicApiExternalUrls();
                    AssignSourceUrl(existing.ExternalUrls, item.Source, data.Url);
                    if (string.IsNullOrWhiteSpace(existing.PreviewUrl) && !string.IsNullOrWhiteSpace(data.PreviewUrl))
                        existing.PreviewUrl = data.PreviewUrl;
                    if (string.IsNullOrWhiteSpace(existing.ArtworkUrl) && !string.IsNullOrWhiteSpace(data.ImageUrl))
                        existing.ArtworkUrl = data.ImageUrl;
                    if (string.IsNullOrWhiteSpace(existing.Album) && !string.IsNullOrWhiteSpace(data.AlbumName))
                        existing.Album = data.AlbumName;
                    if (!existing.DurationMs.HasValue && data.Duration.HasValue)
                        existing.DurationMs = data.Duration;
                    if (string.IsNullOrWhiteSpace(existing.Isrc) && !string.IsNullOrWhiteSpace(data.Isrc))
                        existing.Isrc = data.Isrc;
                    if (string.IsNullOrWhiteSpace(existing.Id) && !string.IsNullOrWhiteSpace(data.ExternalId))
                        existing.Id = data.ExternalId;
                    if (isrcKey != null && !keyLookup.ContainsKey(isrcKey))
                        keyLookup[isrcKey] = existing;
                }
            }

            return aggregated;
        }

        public static MusicApiTrack FromDeezerTrack(DeezerTrackDto track)
        {
            return new MusicApiTrack
            {
                Id = track.Id > 0 ? track.Id.ToString() : string.Empty,
                DeezerId = track.Id > 0 ? track.Id.ToString() : null,
                Name = track.Title ?? track.TitleShort ?? string.Empty,
                Artist = track.Artist?.Name ?? string.Empty,
                Album = track.Album?.Title ?? string.Empty,
                ArtworkUrl = track.Album?.BestCover ?? track.Artist?.BestPicture,
                DurationMs = track.Duration > 0 ? track.Duration * 1000 : null,
                PreviewUrl = !string.IsNullOrWhiteSpace(track.Preview) ? track.Preview : null,
                Isrc = track.Isrc,
                ArtistId = track.Artist != null && track.Artist.Id > 0 ? track.Artist.Id.ToString() : null,
                AlbumId = track.Album != null && track.Album.Id > 0 ? track.Album.Id.ToString() : null,
                ReleaseDate = track.ReleaseDate ?? track.Album?.ReleaseDate,
                RecordLabel = track.Album?.Label,
                Rank = track.Rank,
                ExplicitLyrics = track.ExplicitLyrics,
                ResultType = "Song",
                ExternalUrls = new MusicApiExternalUrls
                {
                    Deezer = track.Link
                }
            };
        }

        public static MusicApiTrack FromDeezerAlbum(DeezerAlbumDto album)
        {
            return new MusicApiTrack
            {
                Id = album.Id > 0 ? $"dz_album_{album.Id}" : string.Empty,
                DeezerId = album.Id > 0 ? album.Id.ToString() : null,
                AlbumId = album.Id > 0 ? $"dz_album_{album.Id}" : null,
                ArtistId = album.Artist != null && album.Artist.Id > 0 ? $"dz_artist_{album.Artist.Id}" : null,
                Name = album.Title ?? string.Empty,
                Artist = album.Artist?.Name ?? string.Empty,
                Album = album.Title ?? string.Empty,
                ArtworkUrl = album.BestCover,
                ReleaseDate = album.ReleaseDate,
                RecordLabel = album.Label,
                FanCount = album.Fans,
                TrackCount = album.NbTracks,
                ResultType = "Album",
                ExternalUrls = new MusicApiExternalUrls
                {
                    Deezer = album.Link
                }
            };
        }

        public static MusicApiTrack FromDeezerArtist(DeezerArtistDto artist)
        {
            return new MusicApiTrack
            {
                Id = artist.Id > 0 ? $"dz_artist_{artist.Id}" : string.Empty,
                DeezerId = artist.Id > 0 ? artist.Id.ToString() : null,
                ArtistId = artist.Id > 0 ? $"dz_artist_{artist.Id}" : null,
                Name = artist.Name ?? string.Empty,
                Artist = artist.Name ?? string.Empty,
                ArtworkUrl = artist.BestPicture,
                FanCount = artist.NbFan,
                TrackCount = artist.NbAlbum,
                ResultType = "Artist",
                ExternalUrls = new MusicApiExternalUrls
                {
                    Deezer = artist.Link
                }
            };
        }

        public static MusicApiTrack FromDeezerPlaylist(DeezerPlaylistDto playlist)
        {
            return new MusicApiTrack
            {
                Id = playlist.Id > 0 ? $"dz_playlist_{playlist.Id}" : string.Empty,
                PlaylistId = playlist.Id > 0 ? playlist.Id.ToString() : null,
                DeezerId = playlist.Id > 0 ? playlist.Id.ToString() : null,
                Name = playlist.Title ?? string.Empty,
                Artist = !string.IsNullOrWhiteSpace(playlist.User?.Name) ? playlist.User!.Name! : "Curated Playlist",
                ArtworkUrl = playlist.BestPicture,
                TrackCount = playlist.NbTracks,
                FanCount = playlist.Fans,
                Description = playlist.Description,
                ResultType = "Playlist",
                ExternalUrls = new MusicApiExternalUrls
                {
                    Deezer = playlist.Link
                }
            };
        }

        private static void AssignSourceUrl(MusicApiExternalUrls urls, string? source, string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(source)) return;
            switch (source.Trim().ToLowerInvariant())
            {
                case "spotify":
                    urls.Spotify ??= url;
                    break;
                case "applemusic":
                case "apple_music":
                    urls.AppleMusic ??= url;
                    break;
                case "youtubemusic":
                case "youtube_music":
                    urls.YouTubeMusic ??= url;
                    break;
                case "amazonmusic":
                case "amazon_music":
                    urls.AmazonMusic ??= url;
                    break;
                case "tidal":
                    urls.Tidal ??= url;
                    break;
                case "deezer":
                    urls.Deezer ??= url;
                    break;
                case "soundcloud":
                    urls.SoundCloud ??= url;
                    break;
                case "genius":
                    urls.Genius ??= url;
                    break;
            }
        }
    }

    public class MusicApiExternalUrls
    {
        [JsonPropertyName("spotify")]
        public string? Spotify { get; set; }

        [JsonPropertyName("apple_music")]
        public string? AppleMusic { get; set; }

        [JsonPropertyName("youtube_music")]
        public string? YouTubeMusic { get; set; }

        [JsonPropertyName("amazon_music")]
        public string? AmazonMusic { get; set; }

        [JsonPropertyName("tidal")]
        public string? Tidal { get; set; }

        [JsonPropertyName("deezer")]
        public string? Deezer { get; set; }

        [JsonPropertyName("soundcloud")]
        public string? SoundCloud { get; set; }

        [JsonPropertyName("youtube")]
        public string? YouTube { get; set; }

        [JsonPropertyName("wikipedia")]
        public string? Wikipedia { get; set; }

        [JsonPropertyName("musicbrainz")]
        public string? MusicBrainz { get; set; }

        [JsonPropertyName("genius")]
        public string? Genius { get; set; }

        [JsonPropertyName("official_website")]
        public string? OfficialWebsite { get; set; }
    }
}


