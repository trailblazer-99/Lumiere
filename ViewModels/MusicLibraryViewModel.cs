using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Helpers;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System;
using System.IO;
using System.Linq;

namespace LumiereMediaPlayer.ViewModels;

public partial class MusicLibraryViewModel : ObservableObject, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly IUiDispatcherQueue _dispatcherQueue;
    private readonly LumiereMediaPlayer.Services.Streaming.IMusicStreamingService _musicService;
    private readonly IFilePickerService _filePickers;
    private readonly EventHandler _libraryChangedHandler;

    [ObservableProperty]
    public partial ObservableCollection<MediaItem> Tracks { get; set; } = new();

    public ObservableCollection<string> SortOptions { get; } = new()
    {
        "Title (A-Z)",
        "Title (Z-A)",
        "Artist (A-Z)",
        "Artist (Z-A)",
        "Album (A-Z)",
        "Duration (Longest)",
        "Duration (Shortest)"
    };
    [ObservableProperty] public partial string SelectedSort { get; set; } = "Title (A-Z)";
    partial void OnSelectedSortChanged(string value) => ApplySortAndFilter();

    [ObservableProperty] public partial string SelectedGenre { get; set; } = "All";
    partial void OnSelectedGenreChanged(string value) => ApplySortAndFilter();

    [ObservableProperty] public partial bool IsRefreshing { get; set; }

    public ObservableCollection<string> AvailableGenres { get; } = new() { "All" };

    private string _currentSearchQuery = string.Empty;
    private System.Threading.CancellationTokenSource? _metadataCts;
    private readonly System.Threading.SemaphoreSlim _metadataSemaphore = new(1, 1);

    public MusicLibraryViewModel(
        PlaybackViewModel playback,
        IUiDispatcherQueue? dispatcherQueue = null,
        LumiereMediaPlayer.Services.Streaming.IMusicStreamingService? musicService = null,
        IFilePickerService? filePickers = null)
    {
        _playback = playback;
        _dispatcherQueue = dispatcherQueue ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        _musicService = musicService ?? (App.Services?.GetService(typeof(LumiereMediaPlayer.Services.Streaming.IMusicStreamingService)) as LumiereMediaPlayer.Services.Streaming.IMusicStreamingService) ?? new LumiereMediaPlayer.Services.Streaming.MusicStreamingService();
        _filePickers = filePickers ?? (App.Services?.GetService(typeof(IFilePickerService)) as IFilePickerService) ?? new FilePickerService();
        SyncTracks();
        _libraryChangedHandler = (s, e) =>
        {
            SyncTracks();
            _ = PopulateMusicMetadataAsync();
        };
        MediaLibraryService.LibraryChanged += _libraryChangedHandler;
        _ = PopulateMusicMetadataAsync();
    }

    public void Dispose()
    {
        MediaLibraryService.LibraryChanged -= _libraryChangedHandler;
        _searchVersion++;
        try
        {
            _metadataCts?.Cancel();
            _metadataCts?.Dispose();
            _metadataCts = null;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _metadataSemaphore.Dispose();
    }

    private async Task PopulateMusicMetadataAsync()
    {
        System.Threading.CancellationToken token;
        try
        {
            _metadataCts?.Cancel();
            _metadataCts?.Dispose();
            _metadataCts = new System.Threading.CancellationTokenSource();
            token = _metadataCts.Token;
        }
        catch
        {
            return;
        }

        if (!await _metadataSemaphore.WaitAsync(0))
        {
            return;
        }

        try
        {
            var audioTracks = MediaLibraryService.AudioTracks;
            bool changed = false;

            foreach (var track in audioTracks)
            {
                if (token.IsCancellationRequested) break;
                if (track.IsFolder) continue;
                if (!string.IsNullOrEmpty(track.PosterUrl)) continue;

                try
                {
                    string query = track.Title;
                    if (!string.IsNullOrEmpty(track.Artist) && track.Artist != "Unknown Artist")
                    {
                        query += $" {track.Artist}";
                    }

                    var results = await _musicService.SearchTracksAsync(query, limit: 5);
                    if (token.IsCancellationRequested) break;
                    if (results != null && results.Count > 0)
                    {
                        var bestMatch = results.FirstOrDefault(t =>
                            (!string.IsNullOrEmpty(t?.TrackName) && !string.IsNullOrEmpty(track?.Title) &&
                             (t.TrackName.Contains(track.Title, StringComparison.OrdinalIgnoreCase) ||
                              track.Title.Contains(t.TrackName, StringComparison.OrdinalIgnoreCase))));

                        if (bestMatch == null)
                        {
                            bestMatch = results[0];
                        }

                        if (bestMatch != null)
                        {
                            string? posterUrl = bestMatch.HighResArtworkUrl;
                            string? releaseYear = !string.IsNullOrEmpty(bestMatch.ReleaseDate) && bestMatch.ReleaseDate.Length >= 4 ? bestMatch.ReleaseDate.Substring(0, 4) : null;
                            string? genre = bestMatch.PrimaryGenreName;

                            _dispatcherQueue.TryEnqueue(() =>
                            {
                                if (string.IsNullOrEmpty(track.PosterUrl) && !string.IsNullOrEmpty(posterUrl))
                                    track.PosterUrl = posterUrl;
                                if (string.IsNullOrEmpty(track.ReleaseYear) && !string.IsNullOrEmpty(releaseYear))
                                    track.ReleaseYear = releaseYear;
                                if (string.IsNullOrEmpty(track.Genre) && !string.IsNullOrEmpty(genre))
                                    track.Genre = genre;
                            });

                            changed = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] Metadata query failed for '{track.Title}': {ex.Message}");
                }
            }

            if (changed && !token.IsCancellationRequested)
            {
                // Give enqueued dispatcher property changes a tiny bit of time to settle, then save library cache
                await Task.Delay(500);
                if (token.IsCancellationRequested) return;
                await MediaLibraryService.SaveLibraryAsync();
                SyncTracks();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            try { _metadataSemaphore.Release(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
    }

    private void SyncTracks()
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            var allAudio = MediaLibraryService.AudioTracks;
            var genres = allAudio
                .Where(t => !string.IsNullOrWhiteSpace(t.Genre))
                .Select(t => t.Genre!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g)
                .ToList();

            var genreList = new List<string> { "All" };
            genreList.AddRange(genres);
            AvailableGenres.UpdateInPlace(genreList);

            if (!string.Equals(SelectedGenre, "All", StringComparison.OrdinalIgnoreCase) &&
                !genreList.Any(g => string.Equals(g, SelectedGenre, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedGenre = "All";
                return;
            }

            ApplySortAndFilter();
        });
    }

    public void ApplySortAndFilter()
    {
        if (!_dispatcherQueue.HasThreadAccess)
        {
            _dispatcherQueue.TryEnqueue(ApplySortAndFilter);
            return;
        }

        var sourceTracks = MediaLibraryService.AudioTracks.AsEnumerable();

        if (!string.Equals(SelectedGenre, "All", StringComparison.OrdinalIgnoreCase))
        {
            sourceTracks = sourceTracks.Where(t => string.Equals(t.Genre, SelectedGenre, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(_currentSearchQuery))
        {
            var q = _currentSearchQuery.Trim();
            sourceTracks = sourceTracks.Where(t =>
                (t.Title != null && t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (t.Artist != null && t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (t.Album != null && t.Album.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (t.Genre != null && t.Genre.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        sourceTracks = SelectedSort switch
        {
            "Title (A-Z)" => sourceTracks.OrderBy(t => t.Title),
            "Title (Z-A)" => sourceTracks.OrderByDescending(t => t.Title),
            "Artist (A-Z)" => sourceTracks.OrderBy(t => t.Artist),
            "Artist (Z-A)" => sourceTracks.OrderByDescending(t => t.Artist),
            "Album (A-Z)" => sourceTracks.OrderBy(t => t.Album),
            "Duration (Longest)" => sourceTracks.OrderByDescending(t => t.Duration),
            "Duration (Shortest)" => sourceTracks.OrderBy(t => t.Duration),
            _ => sourceTracks
        };

        Tracks.UpdateInPlace(sourceTracks.ToList());
        OnPropertyChanged(nameof(Tracks));
    }

    private int _searchVersion;

    public async Task SearchLibraryAsync(string query, bool useAi, bool debounce = true)
    {
        int version = ++_searchVersion;

        _currentSearchQuery = query ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            if (!_dispatcherQueue.HasThreadAccess)
            {
                _dispatcherQueue.TryEnqueue(ApplySortAndFilter);
            }
            else
            {
                ApplySortAndFilter();
            }
            return;
        }

        if (debounce && useAi)
        {
            await Task.Delay(250);
            if (version != _searchVersion) return;
        }

        if (useAi)
        {
            var sourceTracks = MediaLibraryService.AudioTracks.ToList();
            List<MediaItem> filtered;
            try
            {
                filtered = await AiAssistantService.SemanticSearchAsync(query, sourceTracks);
                if (version != _searchVersion) return;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] SemanticSearchAsync threw unhandled exception: {ex.Message}");
                filtered = new List<MediaItem>();
            }

            if (version == _searchVersion)
            {
                IEnumerable<MediaItem> result = filtered;
                if (!string.Equals(SelectedGenre, "All", StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Where(t => string.Equals(t.Genre, SelectedGenre, StringComparison.OrdinalIgnoreCase));
                }
                result = SelectedSort switch
                {
                    "Title (A-Z)" => result.OrderBy(t => t.Title),
                    "Title (Z-A)" => result.OrderByDescending(t => t.Title),
                    "Artist (A-Z)" => result.OrderBy(t => t.Artist),
                    "Artist (Z-A)" => result.OrderByDescending(t => t.Artist),
                    "Album (A-Z)" => result.OrderBy(t => t.Album),
                    "Duration (Longest)" => result.OrderByDescending(t => t.Duration),
                    "Duration (Shortest)" => result.OrderBy(t => t.Duration),
                    _ => result
                };
                var finalResults = result.ToList();
                _dispatcherQueue.TryEnqueue(() =>
                {
                    Tracks.UpdateInPlace(finalResults);
                });
            }
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                ApplySortAndFilter();
            });
        }
    }

    [RelayCommand]
    public async Task AddFilesAsync()
    {
        var files = await _filePickers.PickMultipleMediaFilesAsync(
            Windows.Storage.Pickers.PickerLocationId.MusicLibrary,
            Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            [.. Helpers.MediaFormatRegistry.AudioExtensions]);

        if (files.Count > 0)
        {
            foreach (var file in files)
            {
                await AddLocalAudioFileAsync(file.Path);
            }
            await MediaLibraryService.SaveLibraryAsync();
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            await MediaLibraryService.SynchronizeLibraryMediaAsync(forceRescan: true);
            SyncTracks();
            await PopulateMusicMetadataAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] RefreshAsync error: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    public async Task AddFolderAsync()
    {
        var folderPath = await _filePickers.PickSingleFolderPathAsync(Windows.Storage.Pickers.PickerLocationId.MusicLibrary);
        if (!string.IsNullOrEmpty(folderPath))
        {
            var settings = App.Services?.GetService(typeof(ISettingsService)) as ISettingsService;
            if (settings is SettingsService settingsSvc)
            {
                settingsSvc.AddLibraryFolder(folderPath, skipBackgroundScan: true);
            }
            else
            {
                settings?.AddLibraryFolder(folderPath);
                MediaLibraryService.StartWatchingDirectory(folderPath);
            }

            List<string> files;
            try
            {
                files = await Task.Run(() =>
                {
                    try
                    {
                        var options = new EnumerationOptions
                        {
                            IgnoreInaccessible = true,
                            RecurseSubdirectories = true,
                            ReturnSpecialDirectories = false
                        };
                        return Directory.EnumerateFiles(folderPath, "*.*", options)
                            .Where(Helpers.MediaFormatRegistry.IsAudioExtension)
                            .ToList();
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] UnauthorizedAccess in AddFolderAsync: {ex.Message}");
                        return new List<string>();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] Error enumerating folder in AddFolderAsync: {ex.Message}");
                        return new List<string>();
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicLibraryViewModel] Task.Run failed in AddFolderAsync: {ex.Message}");
                files = new List<string>();
            }

            foreach (var file in files)
            {
                await AddLocalAudioFileAsync(file);
            }
            await MediaLibraryService.SaveLibraryAsync();
        }
    }

    private async Task AddLocalAudioFileAsync(string path)
    {
        try
        {
            var item = await Task.Run(() =>
            {
                using var file = TagLib.File.Create(path);
                var title = !string.IsNullOrWhiteSpace(file?.Tag?.Title) ? file.Tag.Title : Path.GetFileNameWithoutExtension(path);
                var artist = !string.IsNullOrWhiteSpace(file?.Tag?.FirstPerformer) ? file.Tag.FirstPerformer : "Unknown Artist";
                var album = !string.IsNullOrWhiteSpace(file?.Tag?.Album) ? file.Tag.Album : "Unknown Album";

                return new MediaItem
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = title,
                    Artist = artist,
                    Album = album,
                    Duration = file?.Properties?.Duration ?? TimeSpan.Zero,
                    SourcePath = path,
                    Kind = MediaKind.Audio,
                    Bitrate = (uint)(file?.Properties?.AudioBitrate ?? 0),
                    Codec = file?.Properties?.Description ?? "Audio"
                };
            });

            await MediaLibraryService.AddTrackAsync(item);
        }
        catch
        {
            // Ignore corrupted/unsupported files silently
        }
    }

    [RelayCommand]
    private void PlayTrack(MediaItem? track)
    {
        if (track is not null)
        {
            _playback.PlayTrack(track);
        }
    }
}

