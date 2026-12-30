using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Xaml;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Threading.Tasks;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.ViewModels;

public partial class VideoViewModel : ObservableObject, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly IHdrPipelineService _hdrPipeline;
    private readonly ISettingsService _settings;
    private readonly ITmdbService _tmdbService;
    private readonly IFilePickerService _filePickers;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly IPreviewOverlayController _previewOverlay;
    private readonly IHistoryService? _history;
    private static readonly System.Threading.SemaphoreSlim _tmdbSemaphore = new(3, 3);
    private List<MediaItem> _rawVideos = new();
    public IReadOnlyList<MediaItem> RawVideos => _rawVideos;

    private readonly EventHandler _sessionStateChangedHandler;
    private readonly System.ComponentModel.PropertyChangedEventHandler _playbackPropertyChangedHandler;
    private readonly EventHandler _libraryChangedHandler;
    private readonly EventHandler _settingsChangedHandler;
    private readonly EventHandler _historyLoadedHandler;
    private readonly System.Collections.Specialized.NotifyCollectionChangedEventHandler _historyChangedHandler;
    private int _searchVersion;

    [ObservableProperty] public partial ObservableCollection<MediaItem> FilteredVideos { get; set; } = new();
    [ObservableProperty] public partial ObservableCollection<MediaItem> UpNextVideos { get; set; } = new();

    public ObservableCollection<string> SortOptions { get; } = new()
    {
        "Name (A-Z)",
        "Name (Z-A)",
        "Date Added (Newest)",
        "Date Added (Oldest)",
        "Duration (Longest)",
        "Duration (Shortest)",
        "Size (Largest)",
        "Size (Smallest)"
    };
    [ObservableProperty] public partial string SelectedSort { get; set; } = "Name (A-Z)";
    partial void OnSelectedSortChanged(string value) => ApplySortAndFilter();

    [ObservableProperty] public partial bool IsAiSearchActive { get; set; }
    partial void OnIsAiSearchActiveChanged(bool value)
        => _ = RunSearchAsync(SearchQuery, value, debounce: false);

    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    partial void OnSearchQueryChanged(string value)
    {
        if (IsAiSearchActive && !string.IsNullOrWhiteSpace(value))
        {
            _ = RunSearchAsync(value, useAi: true, debounce: true);
        }
        else
        {
            _searchVersion++;
            ApplySortAndFilter();
        }
    }

    public ObservableCollection<string> FilterExtensionOptions { get; } = new() { "All Formats", "Favorites", ".mp4", ".mkv", ".avi", ".mov", ".wmv" };
    [ObservableProperty] public partial string SelectedFilterExtension { get; set; } = "All Formats";
    partial void OnSelectedFilterExtensionChanged(string value) => ApplySortAndFilter();

    [ObservableProperty] public partial bool ShowFavoritesOnly { get; set; }
    partial void OnShowFavoritesOnlyChanged(bool value) => ApplySortAndFilter();

    [ObservableProperty] public partial bool IsRefreshing { get; set; }

    [ObservableProperty] public partial MediaItem? CurrentVideo { get; set; }

    [ObservableProperty] public partial bool IsPlaying { get; set; }

    [ObservableProperty] public partial string OverlayTitle { get; set; } = "Select a video to play";

    [ObservableProperty] public partial string OverlaySubtitle { get; set; } = "Choose from your library below";

    [ObservableProperty] public partial bool ShowNoSourceOverlay { get; set; } = true;

    // ── HDR status ─────────────────────────────────────────────────

    [ObservableProperty] public partial bool IsHdrActive { get; set; }
    [ObservableProperty] public partial string HdrContentLabel { get; set; } = "SDR";
    [ObservableProperty] public partial string DisplayCapabilityLabel { get; set; } = "SDR Display";
    [ObservableProperty] public partial bool ShowHdrBadge { get; set; }
    [ObservableProperty] public partial bool IsFullscreen { get; set; }
    partial void OnIsFullscreenChanged(bool value)
    {
        OnPropertyChanged(nameof(HdrBadgeVisibility));
    }

    public Visibility HdrBadgeVisibility => VisibilityHelper.FromBoolean(!IsFullscreen && ShowHdrBadge && (IsHdrActive || (HdrContentLabel != "SDR" && !string.IsNullOrWhiteSpace(HdrContentLabel))));
    public Visibility OverlayVisibility => VisibilityHelper.FromBoolean(ShowNoSourceOverlay);
    public Visibility PlayerVisibility => VisibilityHelper.FromBoolean(!ShowNoSourceOverlay);

    public VideoViewModel(
        PlaybackViewModel playback,
        IHdrPipelineService hdrPipeline,
        ISettingsService settings,
        ITmdbService? tmdbService = null,
        IFilePickerService? filePickers = null,
        IUiDispatcherQueue? dispatcher = null,
        IPreviewOverlayController? previewOverlay = null)
    {
        _playback = playback;
        _hdrPipeline = hdrPipeline;
        _settings = settings;
        _tmdbService = tmdbService ?? (App.Services?.GetService(typeof(ITmdbService)) as ITmdbService) ?? new TmdbService();
        _filePickers = filePickers ?? (App.Services?.GetService(typeof(IFilePickerService)) as IFilePickerService) ?? new FilePickerService();
        _dispatcher = dispatcher ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        _previewOverlay = previewOverlay ?? (App.Services?.GetService(typeof(IPreviewOverlayController)) as IPreviewOverlayController) ?? new Services.Shell.MainWindowShellAdapter();
        _history = App.Services?.GetService(typeof(IHistoryService)) as IHistoryService;

        _sessionStateChangedHandler = (_, _) => SyncFromPlayback();
        _playback.Session.StateChanged += _sessionStateChangedHandler;

        _playbackPropertyChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(PlaybackViewModel.IsVideoPlayerActive)
                || e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
            {
                SyncFromPlayback();
            }
        };
        _playback.PropertyChanged += _playbackPropertyChangedHandler;

        // Subscribe to HDR pipeline and Settings changes
        _hdrPipeline.HdrStateChanged += OnHdrStateChanged;
        _settingsChangedHandler = (_, _) =>
        {
            void UpdateBadge()
            {
                ShowHdrBadge = _settings.Current.ShowHdrBadge;
                OnPropertyChanged(nameof(HdrBadgeVisibility));
            }
            if (!_dispatcher.HasThreadAccess)
            {
                _dispatcher.TryEnqueue(UpdateBadge);
            }
            else
            {
                UpdateBadge();
            }
        };
        _settings.SettingsChanged += _settingsChangedHandler;
        ShowHdrBadge = _settings.Current.ShowHdrBadge;

        SyncFromPlayback();
        _libraryChangedHandler = (s, e) =>
        {
            List<MediaItem> snapshot;
            lock (_rawVideos)
            {
                _rawVideos = MediaLibraryService.VideoTracks.ToList();
                snapshot = _rawVideos.ToList();
            }
            _ = PopulateAllTmdbDataAsync(snapshot);
            ApplySortAndFilter();
        };
        MediaLibraryService.LibraryChanged += _libraryChangedHandler;

        _historyLoadedHandler = (_, _) => ApplySortAndFilter();
        _historyChangedHandler = (_, _) => ApplySortAndFilter();
        if (_history != null)
        {
            _history.HistoryLoaded += _historyLoadedHandler;
            _history.RecentlyPlayed.CollectionChanged += _historyChangedHandler;
        }

        lock (_rawVideos)
        {
            _rawVideos = MediaLibraryService.VideoTracks.ToList();
        }
        _ = PopulateAllTmdbDataAsync(_rawVideos.ToList());
        ApplySortAndFilter();
    }

    public void Dispose()
    {
        _playback.Session.StateChanged -= _sessionStateChangedHandler;
        _playback.PropertyChanged -= _playbackPropertyChangedHandler;
        _hdrPipeline.HdrStateChanged -= OnHdrStateChanged;
        _settings.SettingsChanged -= _settingsChangedHandler;
        MediaLibraryService.LibraryChanged -= _libraryChangedHandler;
        if (_history != null)
        {
            _history.HistoryLoaded -= _historyLoadedHandler;
            _history.RecentlyPlayed.CollectionChanged -= _historyChangedHandler;
        }
    }

    public VideoViewModel(PlaybackViewModel playback)
        : this(playback, AppServices.HdrPipeline, AppServices.Settings)
    {
    }

    private async Task PopulateAllTmdbDataAsync(List<MediaItem> items)
    {
        bool anyModified = false;
        var tasks = items.Select(async item =>
        {
            await _tmdbSemaphore.WaitAsync();
            try
            {
                bool modified = await PopulateTmdbDataAsync(item);
                if (modified) anyModified = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VideoViewModel] Error populating TMDb data for {item.Title}: {ex.Message}");
            }
            finally
            {
                _tmdbSemaphore.Release();
            }
        });
        await Task.WhenAll(tasks);
        if (anyModified)
        {
            TvShowHelper.InvalidateConsolidatedCache();
            ApplySortAndFilter();
            await MediaLibraryService.SaveLibraryAsync();
        }
    }

    internal async Task<bool> PopulateTmdbDataAsync(MediaItem item)
    {
        if (item == null || item.IsFolder) return false;
        if (item.IsSeries)
        {
            try
            {
                var tvResults = await _tmdbService.SearchTvShowsAsync(item.Title);
                var show = VideoMetadataHelper.SelectBestMatch(tvResults, item.Title);
                if (show != null)
                {
                    bool modified = false;
                    if (!string.IsNullOrEmpty(show.PosterPath))
                    {
                        item.PosterUrl = $"https://image.tmdb.org/t/p/w500{show.PosterPath}";
                        modified = true;
                    }
                    var (cleanBackdrop, showLogo) = await _tmdbService.GetTvShowBackdropAndLogoAsync(show.Id);
                    if (!string.IsNullOrEmpty(cleanBackdrop))
                    {
                        item.BackdropUrl = cleanBackdrop;
                        modified = true;
                    }
                    else if (!string.IsNullOrEmpty(show.BackdropPath))
                    {
                        item.BackdropUrl = $"https://image.tmdb.org/t/p/w1280{show.BackdropPath}";
                        modified = true;
                    }

                    if (!string.IsNullOrEmpty(showLogo))
                    {
                        item.LogoUrl = showLogo;
                        modified = true;
                    }
                    if (!string.IsNullOrEmpty(show.Overview))
                    {
                        item.Description = show.Overview;
                        modified = true;
                    }

                    if (item.Episodes != null && item.Episodes.Count > 0)
                    {
                        var episodePairs = item.Episodes
                            .Select(ep =>
                            {
                                var epLookup = VideoMetadataHelper.TryCreateEpisodeLookup(ep);
                                int seasonNum = epLookup?.SeasonNumber ?? ep.SeasonNumber;
                                int episodeNum = epLookup?.EpisodeNumber ?? ep.EpisodeNumber;
                                return (Episode: ep, SeasonNumber: seasonNum, EpisodeNumber: episodeNum);
                            })
                            .ToList();

                        var distinctSeasons = episodePairs
                            .Where(p => p.SeasonNumber >= 0 && p.EpisodeNumber > 0)
                            .Select(p => p.SeasonNumber)
                            .Distinct()
                            .ToList();

                        var seasonMap = new Dictionary<int, TmdbSeasonDetailsResponse>();
                        if (distinctSeasons.Count > 0)
                        {
                            var seasonTasks = distinctSeasons.Select(async sNum =>
                                (SeasonNumber: sNum, Data: await _tmdbService.GetTvSeasonAsync(show.Id, sNum)));
                            var fetchedSeasons = await Task.WhenAll(seasonTasks);
                            foreach (var entry in fetchedSeasons)
                            {
                                if (entry.Data != null)
                                {
                                    seasonMap[entry.SeasonNumber] = entry.Data;
                                }
                            }
                        }

                        foreach (var pair in episodePairs)
                        {
                            TmdbEpisodeSummary? tmdbEp = null;
                            if (seasonMap.TryGetValue(pair.SeasonNumber, out var seasonData) && seasonData.Episodes != null)
                            {
                                tmdbEp = seasonData.Episodes.FirstOrDefault(e => e.EpisodeNumber == pair.EpisodeNumber);
                            }

                            if (tmdbEp != null)
                            {
                                if (!string.IsNullOrEmpty(tmdbEp.Name)) pair.Episode.EpisodeTitle = tmdbEp.Name;
                                if (!string.IsNullOrEmpty(tmdbEp.StillPath)) pair.Episode.EpisodeStillUrl = $"https://image.tmdb.org/t/p/w300{tmdbEp.StillPath}";
                                if (!string.IsNullOrEmpty(showLogo)) pair.Episode.LogoUrl = showLogo;
                                modified = true;
                            }
                        }
                    }
                    return modified;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VideoViewModel] TMDb series lookup failed for {item.Title}: {ex.Message}");
            }
            return false;
        }

        return await VideoMetadataHelper.PopulateTmdbDataAsync(item, _tmdbService);
    }

    private void ApplySortAndFilter()
    {
        List<MediaItem> snapshot;
        lock (_rawVideos)
        {
            snapshot = _rawVideos.ToList();
        }
        if (_history != null)
        {
            var localTitles = new HashSet<string>(
                snapshot.Select(v => (v.Title ?? string.Empty).Trim()),
                StringComparer.OrdinalIgnoreCase);
            foreach (var h in _history.RecentlyPlayed.ToList())
            {
                if (!h.IsLumexStream || h.Kind != MediaKind.Video) continue;
                bool alreadyPresent = snapshot.Any(v =>
                    (!string.IsNullOrEmpty(v.Id) && string.Equals(v.Id, h.Id, StringComparison.OrdinalIgnoreCase)) ||
                    (v.LumexVirtualMediaId.HasValue && h.LumexVirtualMediaId.HasValue && v.LumexVirtualMediaId == h.LumexVirtualMediaId) ||
                    (localTitles.Contains((h.Title ?? string.Empty).Trim()) && v.FileSize > 0 && h.FileSize > 0 && v.FileSize == h.FileSize));
                if (!alreadyPresent)
                {
                    snapshot.Add(h);
                }
            }
        }
        var consolidated = TvShowHelper.ConsolidateVideoLibrary(snapshot);
        var filtered = consolidated.AsEnumerable();

        if (ShowFavoritesOnly || SelectedFilterExtension == "Favorites")
        {
            filtered = filtered.Where(x => x.IsFavorite);
        }
        else if (SelectedFilterExtension != "All Formats")
        {
            filtered = filtered.Where(x => x.IsFolder ||
                string.Equals(x.FileExtension, SelectedFilterExtension, StringComparison.OrdinalIgnoreCase) ||
                (x.IsSeries && x.Episodes?.Any(e => string.Equals(e.FileExtension, SelectedFilterExtension, StringComparison.OrdinalIgnoreCase)) == true));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var q = SearchQuery.Trim();
            filtered = filtered.Where(x =>
                (x.Title != null && x.Title.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (x.Artist != null && x.Artist.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (x.Genre != null && x.Genre.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (x.Resolution != null && x.Resolution.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (x.ReleaseYear != null && x.ReleaseYear.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (x.IsSeries && x.Episodes != null && x.Episodes.Any(e => e.Title != null && e.Title.Contains(q, StringComparison.OrdinalIgnoreCase))));
        }

        filtered = ApplySortOrder(filtered);

        var newItems = filtered.ToList();

        void ApplyOnUi()
        {
            if (FilteredVideos.UpdateInPlace(newItems))
            {
                OnPropertyChanged(nameof(FilteredVideos));
            }
        }

        if (App.MainDispatcher != null && !App.MainDispatcher.HasThreadAccess)
        {
            App.MainDispatcher.TryEnqueue(ApplyOnUi);
        }
        else
        {
            ApplyOnUi();
        }
    }

    public async Task RunSearchAsync(string? query, bool useAi, bool debounce = false)
    {
        int version = ++_searchVersion;

        if (!useAi || string.IsNullOrWhiteSpace(query))
        {
            ApplySortAndFilter();
            return;
        }

        if (debounce)
        {
            await Task.Delay(250);
            if (version != _searchVersion) return;
        }

        List<MediaItem> snapshot;
        lock (_rawVideos)
        {
            snapshot = _rawVideos.ToList();
        }
        if (_history != null)
        {
            var localTitles = new HashSet<string>(
                snapshot.Select(v => (v.Title ?? string.Empty).Trim()),
                StringComparer.OrdinalIgnoreCase);
            foreach (var h in _history.RecentlyPlayed.ToList())
            {
                if (!h.IsLumexStream || h.Kind != MediaKind.Video) continue;
                bool alreadyPresent = snapshot.Any(v =>
                    (!string.IsNullOrEmpty(v.Id) && string.Equals(v.Id, h.Id, StringComparison.OrdinalIgnoreCase)) ||
                    (v.LumexVirtualMediaId.HasValue && h.LumexVirtualMediaId.HasValue && v.LumexVirtualMediaId == h.LumexVirtualMediaId) ||
                    (localTitles.Contains((h.Title ?? string.Empty).Trim()) && v.FileSize > 0 && h.FileSize > 0 && v.FileSize == h.FileSize));
                if (!alreadyPresent)
                {
                    snapshot.Add(h);
                }
            }
        }
        var consolidated = TvShowHelper.ConsolidateVideoLibrary(snapshot);

        List<MediaItem> matched;
        try
        {
            matched = await AiAssistantService.SemanticSearchAsync(query.Trim(), consolidated);
            if (version != _searchVersion) return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoViewModel] RunSearchAsync error: {ex.Message}");
            matched = new List<MediaItem>();
        }

        var filtered = ApplyFormatAndFavoritesFilter(matched);
        var sorted = ApplySortOrder(filtered).ToList();

        void ApplyOnUi()
        {
            if (version == _searchVersion && FilteredVideos.UpdateInPlace(sorted))
            {
                OnPropertyChanged(nameof(FilteredVideos));
            }
        }

        if (App.MainDispatcher != null && !App.MainDispatcher.HasThreadAccess)
        {
            App.MainDispatcher.TryEnqueue(ApplyOnUi);
        }
        else
        {
            ApplyOnUi();
        }
    }

    private IEnumerable<MediaItem> ApplyFormatAndFavoritesFilter(IEnumerable<MediaItem> items)
    {
        if (ShowFavoritesOnly || SelectedFilterExtension == "Favorites")
        {
            return items.Where(x => x.IsFavorite);
        }
        if (SelectedFilterExtension != "All Formats")
        {
            return items.Where(x => x.IsFolder ||
                string.Equals(x.FileExtension, SelectedFilterExtension, StringComparison.OrdinalIgnoreCase) ||
                (x.IsSeries && x.Episodes?.Any(e => string.Equals(e.FileExtension, SelectedFilterExtension, StringComparison.OrdinalIgnoreCase)) == true));
        }
        return items;
    }

    private IEnumerable<MediaItem> ApplySortOrder(IEnumerable<MediaItem> filtered) => SelectedSort switch
    {
        "Name (A-Z)" => filtered.OrderBy(x => !x.IsFolder).ThenBy(x => x.Title),
        "Name (Z-A)" => filtered.OrderBy(x => !x.IsFolder).ThenByDescending(x => x.Title),
        "Date Added (Newest)" => filtered.OrderBy(x => !x.IsFolder).ThenByDescending(x => x.DateAdded),
        "Date Added (Oldest)" => filtered.OrderBy(x => !x.IsFolder).ThenBy(x => x.DateAdded),
        "Duration (Longest)" => filtered.OrderBy(x => !x.IsFolder).ThenByDescending(x => x.Duration),
        "Duration (Shortest)" => filtered.OrderBy(x => !x.IsFolder).ThenBy(x => x.Duration),
        "Size (Largest)" => filtered.OrderBy(x => !x.IsFolder).ThenByDescending(x => x.FileSize),
        "Size (Smallest)" => filtered.OrderBy(x => !x.IsFolder).ThenBy(x => x.FileSize),
        _ => filtered
    };

    [RelayCommand]
    public async Task AddFilesAsync()
    {
        try
        {
            var files = await _filePickers.PickMultipleMediaFilesAsync(
                Windows.Storage.Pickers.PickerLocationId.VideosLibrary,
                Windows.Storage.Pickers.PickerViewMode.Thumbnail,
                ".mp4", ".mkv", ".avi", ".mov", ".wmv");

            if (files.Count > 0)
            {
                foreach (var file in files)
                {
                    try
                    {
                        var item = new MediaItem
                        {
                            Id = Guid.NewGuid().ToString(),
                            Title = file.DisplayName,
                            SourcePath = file.Path,
                            Kind = MediaKind.Video,
                            FileSize = file.SizeBytes,
                            DateCreated = file.DateCreated.DateTime,
                            DateAdded = DateTime.Now,
                            IsFolder = false,
                            FileExtension = file.FileType
                        };
                        await MediaLibraryService.AddTrackAsync(item);
                        _ = Helpers.MediaMetadataScanner.ScanMetadataAsync(item);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[VideoViewModel] Error reading file {file?.Path}: {ex.Message}");
                    }
                }
                await MediaLibraryService.SaveLibraryAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoViewModel] AddFilesAsync error: {ex.Message}");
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
            _rawVideos = MediaLibraryService.VideoTracks.ToList();
            await PopulateAllTmdbDataAsync(_rawVideos.ToList());
            ApplySortAndFilter();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoViewModel] RefreshAsync error: {ex.Message}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    public async Task AddFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        FilePickerHelper.Initialize(picker);
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.VideosLibrary;
        picker.FileTypeFilter.Add("*");

        var folder = await picker.PickSingleFolderAsync();
        if (folder != null)
        {
            _settings.AddLibraryFolder(folder.Path);
            MediaLibraryService.StartWatchingDirectory(folder.Path);
            await MediaLibraryService.ScanFolderAsync(folder);
        }
    }

    [RelayCommand]
    public async Task ClearAllVideosAsync()
    {
        if (_playback.CurrentTrack is { IsVideo: true })
        {
            _playback.Stop();
        }

        await MediaLibraryService.ClearVideoTracksAsync();
        _rawVideos.Clear();
        FilteredVideos.Clear();
        CurrentVideo = null;
        IsPlaying = false;
        ShowNoSourceOverlay = true;
        OverlayTitle = "Select a video to play";
        OverlaySubtitle = "Choose from your library below";
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(OverlayVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        OnPropertyChanged(nameof(CurrentPosterUrl));
    }

    public bool HasSource => !string.IsNullOrWhiteSpace(CurrentVideo?.SourcePath);

    [RelayCommand]
    public void PlayVideo(MediaItem? video)
    {
        if (video is null) return;
        _previewOverlay.ClosePreview();

        if (video.IsLumexStream)
        {
            _ = PlayLumexVideoAsync(video);
            return;
        }

        // Capture multi-selection before clearing IsSelected for player mode
        var selected = FilteredVideos.Where(v => v.IsSelected && !v.IsSeries).ToList();

        // Deselect any selected items so selection ribbons do not persist into player mode
        foreach (var v in FilteredVideos)
        {
            v.IsSelected = false;
        }
        lock (_rawVideos)
        {
            foreach (var v in _rawVideos)
            {
                v.IsSelected = false;
            }
        }

        // Instantly switch UI to player mode (0ms latency feedback)
        _playback.IsVideoPlayerActive = true;
        CurrentVideo = video;
        IsPlaying = true;
        ShowNoSourceOverlay = false;
        OverlayTitle = video.Title;
        OverlaySubtitle = video.Artist;
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(OverlayVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        OnPropertyChanged(nameof(CurrentPosterUrl));

        if (video.IsSeries && video.Episodes?.Count > 0)
        {
            _playback.SetQueue(video.Episodes, 0);
        }
        else
        {
            var parentSeries = FilteredVideos.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                e.Equals(video) ||
                (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, video.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, video.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);
            if (parentSeries?.Episodes != null)
            {
                int epIdx = parentSeries.Episodes.FindIndex(e =>
                    e.Equals(video) ||
                    (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, video.Id, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, video.SourcePath, StringComparison.OrdinalIgnoreCase)));
                _playback.SetQueue(parentSeries.Episodes, Math.Max(0, epIdx));
            }
            else
            {
                // Standalone movie or normal video:
                if (selected.Count > 1 && selected.Contains(video))
                {
                    int selIdx = selected.IndexOf(video);
                    _playback.SetQueue(selected, Math.Max(0, selIdx));
                }
                else
                {
                    _playback.SetQueue(new[] { video }, 0);
                }
            }
        }
        RefreshUpNextQueue();
    }

    private static async Task PlayLumexVideoAsync(MediaItem video)
    {
        try
        {
            var lumexPlayback = App.Services?.GetService(typeof(LumiereMediaPlayer.Services.Lumex.IPeerPlaybackAdapter)) as LumiereMediaPlayer.Services.Lumex.IPeerPlaybackAdapter;
            if (lumexPlayback != null)
            {
                await lumexPlayback.TryPlayHistoryItemAsync(video);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VideoViewModel] PlayLumexVideoAsync error: {ex.Message}");
        }
    }

    public void RefreshUpNextQueue()
    {
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(RefreshUpNextQueue);
            return;
        }

        var currentQueue = _playback.Session.Queue;
        var current = _playback.CurrentTrack;

        List<MediaItem> itemsToDisplay;
        if (currentQueue != null && currentQueue.Count > 1)
        {
            // Playlist, Series, or multi-item queue is active!
            itemsToDisplay = currentQueue.Where(q => q.IsVideo).ToList();
            if (itemsToDisplay.Count == 0) itemsToDisplay = currentQueue.ToList();
        }
        else if (current != null && TvShowHelper.IsSeriesEpisode(current))
        {
            // Playing a TV series: find series episodes
            var parentSeries = FilteredVideos.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
                e.Equals(current) ||
                (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, current.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, current.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);
            itemsToDisplay = parentSeries?.Episodes?.ToList() ?? new List<MediaItem> { current };
        }
        else if (current != null && TvShowHelper.GetCollectionPeers(current, _rawVideos) is { Count: >= 2 } collectionPeers)
        {
            itemsToDisplay = collectionPeers;
        }
        else
        {
            // Standalone video or library view: display filtered videos
            itemsToDisplay = FilteredVideos.Where(v => !v.IsSeries).ToList();
        }

        UpNextVideos.UpdateInPlace(itemsToDisplay);
        OnPropertyChanged(nameof(UpNextVideos));
    }

    public void PlayEpisodeFromSeries(MediaItem? series, MediaItem episode)
    {
        if (episode == null) return;

        // Deselect any selected items so selection ribbons do not persist into player mode
        foreach (var v in FilteredVideos)
        {
            v.IsSelected = false;
        }
        lock (_rawVideos)
        {
            foreach (var v in _rawVideos)
            {
                v.IsSelected = false;
            }
        }

        // Instantly switch UI to player mode (0ms latency feedback)
        _playback.IsVideoPlayerActive = true;
        CurrentVideo = episode;
        IsPlaying = true;
        ShowNoSourceOverlay = false;
        OverlayTitle = !string.IsNullOrWhiteSpace(episode.EpisodeTitle)
            ? $"{episode.EpisodeNumber}. {episode.EpisodeTitle}"
            : (!string.IsNullOrWhiteSpace(episode.Title) ? episode.Title : "Episode");
        OverlaySubtitle = !string.IsNullOrWhiteSpace(episode.Artist)
            ? episode.Artist
            : (series?.Title ?? "TV Show");
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(OverlayVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        OnPropertyChanged(nameof(CurrentPosterUrl));

        var parentSeries = series ?? FilteredVideos.FirstOrDefault(s => s.IsSeries && s.Episodes?.Any(e =>
            e.Equals(episode) ||
            (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, episode.Id, StringComparison.Ordinal)) ||
            (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, episode.SourcePath, StringComparison.OrdinalIgnoreCase))) == true);

        var episodesList = parentSeries?.Episodes;

        if (episodesList != null && episodesList.Count > 0)
        {
            int epIdx = episodesList.FindIndex(e =>
                e.Equals(episode) ||
                (!string.IsNullOrEmpty(e.Id) && string.Equals(e.Id, episode.Id, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(e.SourcePath) && string.Equals(e.SourcePath, episode.SourcePath, StringComparison.OrdinalIgnoreCase)));

            _playback.SetQueue(episodesList, Math.Max(0, epIdx));
        }
        else
        {
            _playback.SetQueue(new[] { episode }, 0);
        }
    }

    private void OnHdrStateChanged(object? sender, HdrStateChangedEventArgs e)
    {
        void UpdateState()
        {
            IsHdrActive = e.IsHdrActive;
            HdrContentLabel = _hdrPipeline.ContentFormatLabel;
            DisplayCapabilityLabel = _hdrPipeline.DisplayCapabilityLabel;
            ShowHdrBadge = _settings.Current.ShowHdrBadge;
            OnPropertyChanged(nameof(HdrBadgeVisibility));
        }

        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(UpdateState);
        }
        else
        {
            UpdateState();
        }
    }

    public string? CurrentPosterUrl => CurrentVideo?.PosterUrl;
    public string? CurrentBackdropUrl => CurrentVideo?.BackdropUrl;

    public void SyncFromPlayback()
    {
        if (_playback.IsVideoPlayerActive && _playback.CurrentTrack is { IsVideo: true } track)
        {
            if (CurrentVideo != track)
            {
                CurrentVideo = track;
            }
            IsPlaying = _playback.IsPlaying;
            OverlayTitle = track.Title;
            OverlaySubtitle = track.Artist;
            ShowNoSourceOverlay = string.IsNullOrWhiteSpace(track.SourcePath);
            OnPropertyChanged(nameof(HasSource));
            OnPropertyChanged(nameof(OverlayVisibility));
            OnPropertyChanged(nameof(PlayerVisibility));
            OnPropertyChanged(nameof(CurrentPosterUrl));
            OnPropertyChanged(nameof(CurrentBackdropUrl));
            RefreshUpNextQueue();
            return;
        }

        CurrentVideo = null;
        IsPlaying = false;
        OverlayTitle = "Select a video to play";
        OverlaySubtitle = "Choose from your library below";
        ShowNoSourceOverlay = true;
        IsHdrActive = false;
        HdrContentLabel = "SDR";
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(OverlayVisibility));
        OnPropertyChanged(nameof(PlayerVisibility));
        OnPropertyChanged(nameof(HdrBadgeVisibility));
        OnPropertyChanged(nameof(CurrentPosterUrl));
        OnPropertyChanged(nameof(CurrentBackdropUrl));
        RefreshUpNextQueue();
    }

    private sealed record EpisodeLookup(string SeriesTitle, int SeasonNumber, int EpisodeNumber);
}



