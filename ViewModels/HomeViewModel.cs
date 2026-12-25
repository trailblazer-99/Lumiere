using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.ViewModels;

public partial class HomeViewModel : ObservableObject, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly IHistoryService _history;
    private readonly ITmdbService _tmdbService;
    private readonly IMusicStreamingService _musicService;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly IPreviewOverlayController _previewOverlay;
    private readonly EventHandler _libraryChangedHandler;
    private bool _isEnriching;

    public HomeViewModel(
        PlaybackViewModel playback,
        IHistoryService history,
        ITmdbService? tmdbService = null,
        IMusicStreamingService? musicService = null,
        IUiDispatcherQueue? dispatcher = null,
        IPreviewOverlayController? previewOverlay = null)
    {
        _playback = playback;
        _history = history;
        _tmdbService = tmdbService ?? (App.Services?.GetService(typeof(ITmdbService)) as ITmdbService) ?? new TmdbService();
        _musicService = musicService ?? (App.Services?.GetService(typeof(IMusicStreamingService)) as IMusicStreamingService) ?? new MusicStreamingService();
        _dispatcher = dispatcher ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        _previewOverlay = previewOverlay ?? (App.Services?.GetService(typeof(IPreviewOverlayController)) as IPreviewOverlayController) ?? new Services.Shell.MainWindowShellAdapter();

        _libraryChangedHandler = (s, e) =>
        {
            UpdateFavoriteVideos();
        };
        MediaLibraryService.LibraryChanged += _libraryChangedHandler;
        UpdateFavoriteVideos();
    }

    public void Dispose()
    {
        MediaLibraryService.LibraryChanged -= _libraryChangedHandler;
    }

    public HomeViewModel(PlaybackViewModel playback)
        : this(playback, AppServices.History)
    {
    }

    public System.Collections.ObjectModel.ObservableCollection<MediaItem> RecentlyPlayed => _history.RecentlyPlayed;
    public System.Collections.ObjectModel.ObservableCollection<MediaItem> FavoriteVideos { get; } = new();
    public Microsoft.UI.Xaml.Visibility FavoriteVideosVisibility => VisibilityHelper.FromBoolean(FavoriteVideos.Count > 0);

    private void UpdateFavoriteVideos()
    {
        var favs = MediaLibraryService.FavoriteVideos.ToList();
        if (App.MainDispatcher != null && !App.MainDispatcher.HasThreadAccess)
        {
            App.MainDispatcher.TryEnqueue(() =>
            {
                FavoriteVideos.UpdateInPlace(favs);
                OnPropertyChanged(nameof(FavoriteVideosVisibility));
            });
        }
        else
        {
            FavoriteVideos.UpdateInPlace(favs);
            OnPropertyChanged(nameof(FavoriteVideosVisibility));
        }
    }

    [RelayCommand]
    private void PlayTrack(MediaItem? track)
    {
        if (track is null) return;
        _previewOverlay.ClosePreview();
        if (track.IsLumexStream)
        {
            _ = PlayLumexHistoryItemAsync(track);
            return;
        }
        if (track.IsVideo)
        {
            (App.Services?.GetService(typeof(VideoViewModel)) as VideoViewModel)?.PlayVideo(track);
            (App.Services?.GetService(typeof(INavigationService)) as INavigationService)?.NavigateTo(PageKeys.Videos);
        }
        else
        {
            _playback.PlayTrack(track);
        }
    }

    private static async Task PlayLumexHistoryItemAsync(MediaItem track)
    {
        try
        {
            var lumexPlayback = App.Services?.GetService(typeof(LumiereMediaPlayer.Services.Lumex.IPeerPlaybackAdapter)) as LumiereMediaPlayer.Services.Lumex.IPeerPlaybackAdapter;
            if (lumexPlayback != null)
            {
                await lumexPlayback.TryPlayHistoryItemAsync(track).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HomeViewModel] PlayLumexHistoryItemAsync error: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        await _history.ClearHistoryAsync();
    }

    public async Task EnrichRecentlyPlayedMetadataAsync()
    {
        if (_isEnriching) return;
        _isEnriching = true;

        try
        {
            var items = RecentlyPlayed.ToList();
            bool changed = false;

            foreach (var item in items)
            {
                if (item.IsFolder) continue;

                // 1. Sync from MediaLibraryService if a local library item already has a poster or metadata
                //    (never overwrite Lumex P2P history entries with a matching local file).
                var match = item.IsLumexStream
                    ? null
                    : MediaLibraryService.AllTracks.FirstOrDefault(t =>
                        (!string.IsNullOrEmpty(t.SourcePath) && string.Equals(t.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(t.Id) && string.Equals(t.Id, item.Id, StringComparison.OrdinalIgnoreCase)));

                if (match != null && !string.IsNullOrEmpty(match.PosterUrl))
                {
                    if (item.PosterUrl != match.PosterUrl || item.ReleaseYear != match.ReleaseYear)
                    {
                        _dispatcher.TryEnqueue(() =>
                        {
                            item.PosterUrl = match.PosterUrl;
                            if (!string.IsNullOrEmpty(match.ReleaseYear)) item.ReleaseYear = match.ReleaseYear;
                            if (!string.IsNullOrEmpty(match.Artist)) item.Artist = match.Artist;
                            if (!string.IsNullOrEmpty(match.Director)) item.Director = match.Director;
                            if (!string.IsNullOrEmpty(match.Genre)) item.Genre = match.Genre;
                        });
                        changed = true;
                    }
                    continue;
                }

                // 2. If it's a video, heal Lumex cached posters + metadata first, then use VideoMetadataHelper (TMDB movie + TV matching)
                if (item.Kind == MediaKind.Video)
                {
                    if (item.IsLumexStream)
                    {
                        string cachedPeerPoster = item.LumexVirtualMediaId.HasValue
                            ? Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "LumiereMediaPlayer", "Lumex", "posters",
                                $"{item.LumexVirtualMediaId.Value:N}.jpg")
                            : string.Empty;

                        var (cleanTitle, extractedYear, _) = VideoMetadataHelper.CleanTitleAndExtractYear(item.Title, null);
                        string formattedCodec = LumiereMediaPlayer.Services.Lumex.PeerPlaybackAdapter.FormatCodecLabel(item.Codec);
                        bool localHealed = false;
                        if (!string.IsNullOrWhiteSpace(cachedPeerPoster) && File.Exists(cachedPeerPoster) && string.IsNullOrEmpty(item.PosterUrl))
                        {
                            _dispatcher.TryEnqueue(() =>
                            {
                                item.PosterUrl = cachedPeerPoster;
                                if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = cachedPeerPoster;
                            });
                            localHealed = true;
                        }
                        if (!string.IsNullOrWhiteSpace(cleanTitle) && item.Title != cleanTitle && !item.IsSeries && item.EpisodeNumber <= 0)
                        {
                            _dispatcher.TryEnqueue(() => item.Title = cleanTitle);
                            localHealed = true;
                        }
                        if (extractedYear.HasValue && (string.IsNullOrEmpty(item.ReleaseYear) || item.ReleaseYear.Length != 4))
                        {
                            string y = extractedYear.Value.ToString();
                            _dispatcher.TryEnqueue(() => item.ReleaseYear = y);
                            localHealed = true;
                        }
                        if (!string.Equals(formattedCodec, item.Codec, StringComparison.Ordinal))
                        {
                            _dispatcher.TryEnqueue(() => item.Codec = formattedCodec);
                            localHealed = true;
                        }
                        if (localHealed) changed = true;
                    }

                    bool populated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, _tmdbService);
                    if (populated)
                    {
                        changed = true;
                    }
                    else if (!item.IsLumexStream &&
                             string.IsNullOrEmpty(item.PosterUrl) &&
                             !string.IsNullOrEmpty(item.SourcePath) &&
                             !item.SourcePath.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        var thumb = await MediaMetadataScanner.ExtractThumbnailAsync(item);
                        if (!string.IsNullOrEmpty(thumb))
                        {
                            _dispatcher.TryEnqueue(() =>
                            {
                                item.PosterUrl = thumb;
                                if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = thumb;
                            });
                            changed = true;
                        }
                    }
                }
                // 3. If it's audio
                else if (item.Kind == MediaKind.Audio)
                {
                    if (string.IsNullOrEmpty(item.PosterUrl) && !string.IsNullOrEmpty(item.SourcePath) && File.Exists(item.SourcePath))
                    {
                        var thumb = await MediaMetadataScanner.ExtractThumbnailAsync(item);
                        if (!string.IsNullOrEmpty(thumb))
                        {
                            _dispatcher.TryEnqueue(() =>
                            {
                                item.PosterUrl = thumb;
                                if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = thumb;
                            });
                            changed = true;
                        }
                    }

                    if (string.IsNullOrEmpty(item.PosterUrl))
                    {
                        string query = item.Title;
                        if (!string.IsNullOrEmpty(item.Artist) && item.Artist != "Unknown Artist")
                        {
                            query += $" {item.Artist}";
                        }

                        var results = await _musicService.SearchTracksAsync(query, limit: 3);
                        var best = results?.FirstOrDefault();
                        if (best != null && !string.IsNullOrEmpty(best.HighResArtworkUrl))
                        {
                            _dispatcher.TryEnqueue(() =>
                            {
                                item.PosterUrl = best.HighResArtworkUrl;
                                if (string.IsNullOrEmpty(item.ReleaseYear) && !string.IsNullOrEmpty(best.ReleaseDate) && best.ReleaseDate.Length >= 4)
                                    item.ReleaseYear = best.ReleaseDate.Substring(0, 4);
                            });
                            changed = true;
                        }
                    }
                }
            }

            if (changed)
            {
                await Task.Delay(200);
                await _history.SaveHistoryAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HomeViewModel] EnrichRecentlyPlayedMetadataAsync error: {ex.Message}");
        }
        finally
        {
            _isEnriching = false;
        }
    }
}

