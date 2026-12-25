using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LumiereMediaPlayer.Services.Streaming
{
    public enum StreamingItemType
    {
        Music,
        Movie,
        TvShow
    }

    public partial class SavedStreamingItem : ObservableObject
    {
        [ObservableProperty] public partial string Id { get; set; } = string.Empty;
        [ObservableProperty] public partial string Title { get; set; } = string.Empty;
        [ObservableProperty] public partial string Subtitle { get; set; } = string.Empty; // Artist or Year
        [ObservableProperty] public partial string? PosterUrl { get; set; }
        [ObservableProperty] public partial StreamingItemType Type { get; set; }
        [ObservableProperty] public partial string Watchlist { get; set; } = "Watchlist";

        // Rich optional Music metadata persisted cleanly with backward compatibility
        public string? Album { get; set; }
        public string? ResultType { get; set; }
        public string? PreviewUrl { get; set; }
        public int? DurationMs { get; set; }
        public string? Isrc { get; set; }
        public string? ArtistId { get; set; }
        public string? AlbumId { get; set; }
        public string? SpotifyUrl { get; set; }
        public string? AppleMusicUrl { get; set; }
        public string? YouTubeMusicUrl { get; set; }
        public string? TidalUrl { get; set; }
        public string? DeezerUrl { get; set; }
        public string? AmazonMusicUrl { get; set; }
        public string? ReleaseDate { get; set; }
        public string? PrimaryGenre { get; set; }
        public string? RecordLabel { get; set; }
        public int? TrackCount { get; set; }
        public string? MusicVideoUrl { get; set; }
        public string? MusicVideoPreviewUrl { get; set; }
        public string? MusicBrainzId { get; set; }
        public string? PlaylistId { get; set; }
        public string? DeezerId { get; set; }

        public LumiereMediaPlayer.Models.Streaming.MusicApiTrack ToMusicApiTrack()
        {
            return new LumiereMediaPlayer.Models.Streaming.MusicApiTrack
            {
                Id = Id,
                Name = Title,
                Artist = Subtitle,
                Album = Album ?? string.Empty,
                ArtworkUrl = PosterUrl,
                DurationMs = DurationMs,
                PreviewUrl = PreviewUrl,
                Isrc = Isrc,
                ArtistId = ArtistId,
                AlbumId = AlbumId,
                ReleaseDate = ReleaseDate,
                PrimaryGenre = PrimaryGenre,
                RecordLabel = RecordLabel,
                TrackCount = TrackCount,
                MusicVideoUrl = MusicVideoUrl,
                MusicVideoPreviewUrl = MusicVideoPreviewUrl,
                MusicBrainzId = MusicBrainzId,
                PlaylistId = PlaylistId,
                DeezerId = DeezerId,
                ResultType = !string.IsNullOrWhiteSpace(ResultType) ? ResultType : "Song",
                ExternalUrls = new LumiereMediaPlayer.Models.Streaming.MusicApiExternalUrls
                {
                    Spotify = SpotifyUrl,
                    AppleMusic = AppleMusicUrl,
                    YouTubeMusic = YouTubeMusicUrl,
                    Tidal = TidalUrl,
                    Deezer = DeezerUrl,
                    AmazonMusic = AmazonMusicUrl
                }
            };
        }

        public static SavedStreamingItem FromMusicApiTrack(LumiereMediaPlayer.Models.Streaming.MusicApiTrack track)
        {
            return new SavedStreamingItem
            {
                Id = !string.IsNullOrWhiteSpace(track.Id) ? track.Id : $"{track.Name}|{track.DisplayArtist}",
                Title = track.Name,
                Subtitle = track.DisplayArtist,
                PosterUrl = track.HighResArtworkUrl,
                Type = StreamingItemType.Music,
                Album = string.IsNullOrWhiteSpace(track.Album) ? null : track.Album,
                ResultType = track.ResultType,
                PreviewUrl = track.PreviewUrl,
                DurationMs = track.DurationMs,
                Isrc = track.Isrc,
                ArtistId = track.ArtistId,
                AlbumId = track.AlbumId,
                ReleaseDate = track.ReleaseDate,
                PrimaryGenre = track.PrimaryGenre,
                RecordLabel = track.RecordLabel,
                TrackCount = track.TrackCount,
                MusicVideoUrl = track.MusicVideoUrl,
                MusicVideoPreviewUrl = track.MusicVideoPreviewUrl,
                MusicBrainzId = track.MusicBrainzId,
                PlaylistId = track.PlaylistId,
                DeezerId = track.DeezerId,
                SpotifyUrl = track.ExternalUrls?.Spotify,
                AppleMusicUrl = track.ExternalUrls?.AppleMusic,
                YouTubeMusicUrl = track.ExternalUrls?.YouTubeMusic,
                TidalUrl = track.ExternalUrls?.Tidal,
                DeezerUrl = track.ExternalUrls?.Deezer,
                AmazonMusicUrl = track.ExternalUrls?.AmazonMusic
            };
        }
    }

    public class StreamingLibraryService : IStreamingLibraryService
    {
        private readonly object _lock = new();
        private readonly string _filePath;
        private List<SavedStreamingItem> _savedItems = new();

        public List<SavedStreamingItem> SavedItems
        {
            get
            {
                lock (_lock)
                {
                    return new List<SavedStreamingItem>(_savedItems);
                }
            }
        }

        public StreamingLibraryService()
        {
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var appFolder = Path.Combine(appDataPath, "LumiereMediaPlayer");
            Directory.CreateDirectory(appFolder);
            _filePath = Path.Combine(appFolder, "streaming_library.json");

            Load();
        }

        public void AddItem(SavedStreamingItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Id)) return;
            lock (_lock)
            {
                if (!_savedItems.Exists(i => i.Id == item.Id && i.Type == item.Type))
                {
                    _savedItems.Add(item);
                    SaveInternal();
                }
            }
        }

        public void RemoveItem(string id, StreamingItemType type)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (_lock)
            {
                var item = _savedItems.Find(i => i.Id == id && i.Type == type);
                if (item != null)
                {
                    _savedItems.Remove(item);
                    SaveInternal();
                }
            }
        }

        public void Load()
        {
            lock (_lock)
            {
                if (File.Exists(_filePath))
                {
                    try
                    {
                        var json = File.ReadAllText(_filePath);
                        if (string.IsNullOrWhiteSpace(json))
                        {
                            _savedItems = new List<SavedStreamingItem>();
                            return;
                        }
                        _savedItems = JsonSerializer.Deserialize<List<SavedStreamingItem>>(json) ?? new List<SavedStreamingItem>();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StreamingLibraryService] Load error: {ex.Message}");
                        _savedItems = new List<SavedStreamingItem>();
                    }
                }
                else
                {
                    _savedItems = new List<SavedStreamingItem>();
                }
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                SaveInternal();
            }
        }

        private void SaveInternal()
        {
            string? tempFile = null;
            try
            {
                var json = JsonSerializer.Serialize(_savedItems, new JsonSerializerOptions { WriteIndented = true });
                var dir = Path.GetDirectoryName(_filePath) ?? "";
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                tempFile = _filePath + ".tmp";
                File.WriteAllText(tempFile, json);
                File.Move(tempFile, _filePath, overwrite: true);
                tempFile = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingLibraryService] Save error: {ex.Message}");
            }
            finally
            {
                if (tempFile != null && File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }
            }
        }
    }
}
