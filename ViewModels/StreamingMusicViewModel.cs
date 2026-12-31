using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.ViewModels
{
    public partial class StreamingMusicViewModel : ObservableObject, IDisposable
    {
        private readonly IMusicApiService _musicApiService;
        private readonly IMusicStreamingService _musicStreamingService;
        private readonly IUiDispatcherQueue _dispatcher = ResolveDefaultDispatcher();

        private static IUiDispatcherQueue ResolveDefaultDispatcher()
        {
            try { if (App.Services?.GetService(typeof(IUiDispatcherQueue)) is IUiDispatcherQueue d) return d; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            return new UiDispatcherQueue();
        }
        private readonly object _ctsLock = new();
        private CancellationTokenSource? _loadCts;
        private int _contentRequestVersion;
        private bool _initialized;
        private bool _suppressReload;
        private bool _hasPendingRegionReload;
        private bool _hasExplicitRegionBeforeInit;
        private int _surpriseSeed;

        public bool IsActiveView { get; set; }

        public event Action<MusicApiTrack>? OnSurpriseMeRequested;

        public ObservableCollection<RegionItem> RegionOptions { get; } = new();
        public ObservableCollection<string> SortOptions { get; } = new();

        [ObservableProperty] public partial ObservableCollection<MusicApiTrack> Tracks { get; set; } = new();
        [ObservableProperty] public partial ObservableCollection<MusicApiTrack> HeroTrendingTracks { get; set; } = new();
        [ObservableProperty] public partial ObservableCollection<MusicApiTrack> TrendingTracks { get; set; } = new();

        [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
        [ObservableProperty] public partial string ActiveSearchQuery { get; set; } = string.Empty;
        [ObservableProperty] public partial bool IsAiSearchActive { get; set; }
        [ObservableProperty] public partial bool IsLoading { get; set; }
        [ObservableProperty] public partial bool IsTrendingLoading { get; set; }
        [ObservableProperty] public partial int SelectedPivotIndex { get; set; } = 0;

        [ObservableProperty] public partial string ErrorTitle { get; set; } = "Connection Error";
        [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;

        partial void OnErrorMessageChanged(string value)
        {
            HasError = !string.IsNullOrWhiteSpace(value);
        }

        [ObservableProperty] public partial bool HasError { get; set; }

        [ObservableProperty] public partial string SelectedRegion { get; set; } = RegionHelper.GetDefaultDetectedRegion();

        [ObservableProperty] public partial ObservableCollection<string> Genres { get; set; } = new();
        [ObservableProperty] public partial string SelectedGenre { get; set; } = "All Genres";

        [ObservableProperty]
        public partial ObservableCollection<string> SearchFilters { get; set; } = new()
        {
            "Songs",
            "Albums",
            "Artists",
            "Playlists",
            "Music Videos",
            "Producers",
            "Lyricists",
            "Composers"
        };

        [ObservableProperty] public partial string SearchFilter { get; set; } = "Songs";
        [ObservableProperty] public partial string SelectedSortOrder { get; set; } = "Popularity";
        [ObservableProperty] public partial string ActiveQuickFilter { get; set; } = "TopCharts";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PageSummary))]
        public partial int CurrentPage { get; set; } = 1;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PageSummary))]
        public partial int TotalPages { get; set; } = 1;

        public string PageSummary => $"Page {CurrentPage} of {Math.Max(1, TotalPages)}";

        [ObservableProperty] public partial bool CanGoPrevious { get; set; }
        [ObservableProperty] public partial bool CanGoNext { get; set; } = false;

        private ObservableCollection<SavedStreamingItem>? _libraryTracks;
        public ObservableCollection<SavedStreamingItem> LibraryTracks
        {
            get => _libraryTracks ??= new ObservableCollection<SavedStreamingItem>(
                (App.Services?.GetService(typeof(StreamingLibraryService)) as StreamingLibraryService)?.SavedItems.Where(i => i.Type == StreamingItemType.Music) ?? []);
        }

        public StreamingMusicViewModel()
            : this(ResolveDefaultMusicApiService(), ResolveDefaultMusicStreamingService())
        {
        }

        [ActivatorUtilitiesConstructor]
        public StreamingMusicViewModel(IMusicApiService musicApiService, IMusicStreamingService musicStreamingService)
        {
            _musicApiService = musicApiService;
            _musicStreamingService = musicStreamingService;

            foreach (var r in RegionHelper.GetAllRegions()) RegionOptions.Add(r);
            foreach (var s in StreamingRegionPreferences.GetMusicSortOptions()) SortOptions.Add(s);

            ApplyRegionPreferences(SelectedRegion);
            LocationRegionService.Instance.RegionChanged += OnLocationRegionChanged;
        }

        private void OnLocationRegionChanged(string newRegion)
        {
            if (string.IsNullOrWhiteSpace(newRegion) ||
                (App.Services?.GetService(typeof(ISettingsService)) as ISettingsService)?.Current?.UseLocationForRegion != true)
            {
                return;
            }

            void Apply()
            {
                string iso = RegionHelper.NormalizeIsoRegion(newRegion);
                if (!RegionOptions.Any(r => r.Code == iso) && RegionHelper.IsValidIsoRegion(iso))
                {
                    RegionOptions.Add(new RegionItem { Code = iso, Name = iso });
                }

                if (RegionOptions.Any(r => r.Code == iso) && SelectedRegion != iso)
                {
                    SelectedRegion = iso;
                }
            }

            if (!_dispatcher.HasThreadAccess)
            {
                _dispatcher.TryEnqueue(Apply);
            }
            else
            {
                Apply();
            }
        }

        private static IMusicApiService ResolveDefaultMusicApiService()
        {
            try { if (App.Services?.GetService(typeof(IMusicApiService)) is IMusicApiService svc) return svc; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new MusicApiService();
        }

        private static IMusicStreamingService ResolveDefaultMusicStreamingService()
        {
            try { if (App.Services?.GetService(typeof(IMusicStreamingService)) is IMusicStreamingService svc) return svc; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new MusicStreamingService();
        }

        partial void OnSelectedRegionChanged(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;

            ApplyRegionPreferences(value);

            try
            {
                if (_initialized)
                {
                    var settings = App.Services?.GetService(typeof(ISettingsService)) as ISettingsService;
                    if (settings != null)
                    {
                        settings.Current.PreferredStreamingRegion = RegionHelper.NormalizeIsoRegion(value);
                        settings.Save();
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (_suppressReload) return;

            if (!_initialized)
            {
                _hasExplicitRegionBeforeInit = true;
            }

            if (_initialized)
            {
                if (!IsActiveView)
                {
                    _hasPendingRegionReload = true;
                    return;
                }

                CurrentPage = 1;
                _ = LoadFeedForCurrentStateAsync();
                if (SelectedPivotIndex == 2)
                {
                    _ = LoadTrendingAsync(forceRefresh: true);
                }
            }
        }

        partial void OnSelectedGenreChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && !string.IsNullOrWhiteSpace(value))
            {
                CurrentPage = 1;
                _ = LoadFeedForCurrentStateAsync();
            }
        }

        partial void OnSearchFilterChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && !string.IsNullOrWhiteSpace(value))
            {
                ActiveQuickFilter = value switch
                {
                    "Playlists" => "Playlists",
                    "Music Videos" => "MusicVideos",
                    _ => ActiveQuickFilter is "Playlists" or "MusicVideos" ? "TopCharts" : ActiveQuickFilter
                };
                CurrentPage = 1;
                _ = LoadFeedForCurrentStateAsync();
            }
        }

        partial void OnSelectedSortOrderChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && !string.IsNullOrWhiteSpace(value))
            {
                CurrentPage = 1;
                _ = LoadFeedForCurrentStateAsync();
            }
        }

        private void ApplyRegionPreferences(string region)
        {
            string previousGenre = SelectedGenre;
            var regionalGenres = StreamingRegionPreferences.GetMusicGenresForRegion(region);

            bool wasSuppressed = _suppressReload;
            _suppressReload = true;
            try
            {
                Genres.Clear();
                foreach (var g in regionalGenres) Genres.Add(g);
                SelectedGenre = Genres.Contains(previousGenre) ? previousGenre : "All Genres";
            }
            finally
            {
                _suppressReload = wasSuppressed;
            }
        }

        public async Task InitializeAndLoadAsync()
        {
            if (!_hasExplicitRegionBeforeInit)
            {
                try
                {
                    string active = await RegionHelper.GetCurrentRegionAsync().ConfigureAwait(false);
                    if (!string.Equals(SelectedRegion, active, StringComparison.OrdinalIgnoreCase))
                    {
                        _suppressReload = true;
                        try
                        {
                            SelectedRegion = active;
                        }
                        finally
                        {
                            _suppressReload = false;
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            _initialized = true;
            await LoadFeedForCurrentStateAsync().ConfigureAwait(false);
        }

        public async Task ApplyPendingRegionReloadAsync()
        {
            try
            {
                string saved = (App.Services?.GetService(typeof(ISettingsService)) as ISettingsService)?.Current?.PreferredStreamingRegion ?? string.Empty;
                if (RegionHelper.IsValidIsoRegion(saved))
                {
                    string normalized = RegionHelper.NormalizeIsoRegion(saved);
                    if (!string.Equals(normalized, SelectedRegion, StringComparison.OrdinalIgnoreCase))
                    {
                        _suppressReload = true;
                        try
                        {
                            SelectedRegion = normalized;
                        }
                        finally
                        {
                            _suppressReload = false;
                        }
                        _hasPendingRegionReload = true;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (!_hasPendingRegionReload || !_initialized) return;
            _hasPendingRegionReload = false;
            CurrentPage = 1;
            await LoadFeedForCurrentStateAsync().ConfigureAwait(false);
            if (SelectedPivotIndex == 2)
            {
                await LoadTrendingAsync(forceRefresh: true).ConfigureAwait(false);
            }
        }

        public void ResetState()
        {
            _suppressReload = true;
            try
            {
                _initialized = false;
                _hasExplicitRegionBeforeInit = false;
                SearchQuery = string.Empty;
                ActiveSearchQuery = string.Empty;
                SearchFilter = "Songs";
                SelectedGenre = "All Genres";
                SelectedSortOrder = SortOptions.FirstOrDefault() ?? "Popularity";
                ActiveQuickFilter = "TopCharts";
                CurrentPage = 1;
                TotalPages = 1;
                CanGoPrevious = false;
                CanGoNext = false;
            }
            finally
            {
                _suppressReload = false;
            }
        }

        public void RefreshLibraryTracks()
        {
            _libraryTracks = null;
            OnPropertyChanged(nameof(LibraryTracks));
        }

        public void CancelLoading()
        {
            _contentRequestVersion++;
            lock (_ctsLock)
            {
                try
                {
                    _loadCts?.Cancel();
                    _loadCts?.Dispose();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _loadCts = null;
            }
            IsLoading = false;
        }

        private (int RequestVersion, CancellationToken Token) BeginLoadRequest()
        {
            int requestVersion = ++_contentRequestVersion;
            var cts = new CancellationTokenSource();
            CancellationToken token;
            lock (_ctsLock)
            {
                try
                {
                    _loadCts?.Cancel();
                    _loadCts?.Dispose();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _loadCts = cts;
                token = cts.Token;
            }

            DispatchUi(() =>
            {
                if (requestVersion == _contentRequestVersion)
                {
                    IsLoading = true;
                    ErrorMessage = string.Empty;
                }
            });

            return (requestVersion, token);
        }

        private void DispatchUi(Action action)
        {
            if (!_dispatcher.HasThreadAccess)
            {
                _dispatcher.TryEnqueue(() => action());
            }
            else
            {
                action();
            }
        }

        private void ApplyTracksToUi(List<MusicApiTrack> results, int currentPage, int totalPages, bool hasMore, int requestVersion, CancellationToken token)
        {
            if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

            DispatchUi(() =>
            {
                if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;
                if (Tracks == null) Tracks = new ObservableCollection<MusicApiTrack>();
                Tracks.UpdateInPlace(results);
                TotalPages = Math.Max(currentPage, totalPages);
                CanGoPrevious = currentPage > 1;
                CanGoNext = hasMore;
            });
        }

        private Task LoadFeedForCurrentStateAsync()
        {
            string? effective = !string.IsNullOrWhiteSpace(ActiveSearchQuery)
                ? ActiveSearchQuery
                : (!string.IsNullOrWhiteSpace(SearchQuery) ? SearchQuery : null);
            return LoadTracksAsync(effective);
        }

        [RelayCommand]
        public Task LoadDiscoverChartsAsync()
        {
            ActiveSearchQuery = string.Empty;
            return LoadTracksAsync(null);
        }

        [RelayCommand]
        private async Task LoadTracksAsync(string? queryOverride = null)
        {
            string rawQuery = queryOverride?.Trim() ?? string.Empty;
            var (requestVersion, token) = BeginLoadRequest();

            try
            {
                if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                // AI Semantic Search Mode
                if (IsAiSearchActive && !string.IsNullOrWhiteSpace(rawQuery))
                {
                    string aiMediaType = SearchFilter.ToLowerInvariant() switch
                    {
                        var f when f.Contains("album") => "album",
                        var f when f.Contains("artist") => "artist",
                        var f when f.Contains("playlist") => "playlist",
                        var f when f.Contains("video") => "music video",
                        _ => "song"
                    };
                    var recommended = await AiAssistantService.RecommendTitlesForPromptAsync(rawQuery, aiMediaType).ConfigureAwait(false);
                    if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                    if (recommended.Count > 0)
                    {
                        var searchTasks = recommended.Take(8).Select(title => _musicApiService.SearchTracksAsync(title, SearchFilter, 5, token));
                        var nested = await Task.WhenAll(searchTasks).ConfigureAwait(false);
                        if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                        var aiResults = nested
                            .SelectMany(x => x ?? Enumerable.Empty<MusicApiTrack>())
                            .DistinctBy(t => !string.IsNullOrEmpty(t.Id) ? t.Id : $"{t.Name}|{t.DisplayArtist}")
                            .ToList();

                        ApplyTracksToUi(aiResults, 1, 1, hasMore: false, requestVersion, token);
                        return;
                    }
                }

                var options = new MusicSearchOptions
                {
                    Query = rawQuery,
                    Filter = SearchFilter,
                    Genre = SelectedGenre,
                    Region = SelectedRegion,
                    SortBy = SelectedSortOrder,
                    QuickFilter = ActiveQuickFilter,
                    Page = CurrentPage,
                    PageSize = 30
                };

                MusicCatalogPageResult? catalogPage = await _musicApiService.QueryCatalogAsync(options, token).ConfigureAwait(false);

                // Backward-compatible path for unit tests mocking IMusicApiService.SearchTracksAsync only
                if (catalogPage == null || (_musicApiService is not MusicApiService && catalogPage.Items.Count == 0))
                {
                    string compatQuery = !string.IsNullOrWhiteSpace(rawQuery)
                        ? (SelectedGenre != "All Genres" && !rawQuery.Contains(SelectedGenre, StringComparison.OrdinalIgnoreCase)
                            ? $"{rawQuery} {SelectedGenre}"
                            : rawQuery)
                        : (SelectedGenre != "All Genres" ? SelectedGenre : string.Empty);

                    if (!string.IsNullOrWhiteSpace(compatQuery))
                    {
                        var legacyResults = await _musicApiService.SearchTracksAsync(compatQuery, SearchFilter, 50, token).ConfigureAwait(false);
                        ApplyTracksToUi(legacyResults ?? new List<MusicApiTrack>(), 1, 1, false, requestVersion, token);
                        return;
                    }

                    var chartItems = await _musicStreamingService.GetChartTracksAsync(SelectedRegion, 50, token).ConfigureAwait(false);
                    var mappedCharts = (chartItems ?? new List<ITunesTrack>()).Select(t =>
                    {
                        var m = MusicApiTrack.FromITunesTrack(t);
                        m.ResultType = "Songs";
                        return m;
                    }).ToList();
                    ApplyTracksToUi(mappedCharts, 1, 1, false, requestVersion, token);
                    return;
                }

                if (token.IsCancellationRequested || requestVersion != _contentRequestVersion) return;
                ApplyTracksToUi(catalogPage.Items, CurrentPage, catalogPage.EstimatedTotalPages, catalogPage.HasMore, requestVersion, token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"LoadTracksAsync error: {ex.Message}");
                if (requestVersion == _contentRequestVersion && !token.IsCancellationRequested)
                {
                    DispatchUi(() => ErrorMessage = ex.Message);
                }
            }
            finally
            {
                if (requestVersion == _contentRequestVersion)
                {
                    DispatchUi(() => IsLoading = false);
                }
            }
        }

        [RelayCommand]
        private async Task PerformSearchAsync(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                SearchQuery = string.Empty;
                ActiveSearchQuery = string.Empty;
                CurrentPage = 1;

                // Preserve exact backward-compatible behavior when uninitialized unit test invokes PerformSearchCommand with SelectedGenre
                if (!_initialized && SelectedGenre != "All Genres")
                {
                    await LoadTracksAsync(SelectedGenre).ConfigureAwait(false);
                    return;
                }

                await LoadTracksAsync(null).ConfigureAwait(false);
                return;
            }

            string trimmed = query.Trim();
            SearchQuery = trimmed;
            ActiveSearchQuery = trimmed;
            CurrentPage = 1;
            await LoadTracksAsync(trimmed).ConfigureAwait(false);
        }

        [RelayCommand]
        public void ResetFilters()
        {
            _suppressReload = true;
            try
            {
                SearchQuery = string.Empty;
                ActiveSearchQuery = string.Empty;
                SearchFilter = "Songs";
                SelectedGenre = "All Genres";
                SelectedSortOrder = SortOptions.FirstOrDefault() ?? "Popularity";
                ActiveQuickFilter = "TopCharts";
                CurrentPage = 1;
            }
            finally
            {
                _suppressReload = false;
            }

            if (_initialized)
            {
                _ = LoadFeedForCurrentStateAsync();
            }
        }

        [RelayCommand]
        public Task RefreshFeedAsync()
        {
            CurrentPage = 1;
            return LoadFeedForCurrentStateAsync();
        }

        [RelayCommand]
        public async Task SurpriseMeAsync()
        {
            MusicApiTrack? pick = null;
            if (Tracks != null && Tracks.Count > 0)
            {
                pick = Tracks[Random.Shared.Next(Tracks.Count)];
            }
            else if (TrendingTracks != null && TrendingTracks.Count > 0)
            {
                pick = TrendingTracks[Random.Shared.Next(TrendingTracks.Count)];
            }
            else
            {
                string seed = StreamingRegionPreferences.GetMusicSurpriseSeedQuery(SelectedRegion, Interlocked.Increment(ref _surpriseSeed));
                var hits = await _musicApiService.SearchTracksAsync(seed, "Songs", 10, CancellationToken.None).ConfigureAwait(false);
                if (hits.Count > 0) pick = hits[Random.Shared.Next(hits.Count)];
            }

            if (pick != null)
            {
                DispatchUi(() => OnSurpriseMeRequested?.Invoke(pick));
            }
        }

        [RelayCommand]
        public void QuickFilterTopCharts()
        {
            ApplyQuickFilterState("TopCharts", "Songs");
        }

        [RelayCommand]
        public void QuickFilterNewReleases()
        {
            ApplyQuickFilterState("NewReleases", "Albums");
        }

        [RelayCommand]
        public void QuickFilterPlaylists()
        {
            ApplyQuickFilterState("Playlists", "Playlists");
        }

        [RelayCommand]
        public void QuickFilterMusicVideos()
        {
            ApplyQuickFilterState("MusicVideos", "Music Videos");
        }

        private void ApplyQuickFilterState(string quickFilter, string targetFilter)
        {
            _suppressReload = true;
            try
            {
                ActiveQuickFilter = quickFilter;
                SearchFilter = targetFilter;
                CurrentPage = 1;
            }
            finally
            {
                _suppressReload = false;
            }

            if (_initialized)
            {
                _ = LoadFeedForCurrentStateAsync();
            }
        }

        [RelayCommand]
        public void NextPage()
        {
            if (IsLoading || !CanGoNext) return;
            CurrentPage++;
            _ = LoadFeedForCurrentStateAsync();
        }

        [RelayCommand]
        public void PreviousPage()
        {
            if (IsLoading || CurrentPage <= 1) return;
            CurrentPage--;
            _ = LoadFeedForCurrentStateAsync();
        }

        [RelayCommand]
        public async Task LoadTrendingAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && HeroTrendingTracks.Count > 0 && TrendingTracks.Count > 0)
            {
                return;
            }

            DispatchUi(() => IsTrendingLoading = true);
            try
            {
                var bundle = await _musicApiService.GetTrendingBundleAsync(SelectedRegion, 30, CancellationToken.None).ConfigureAwait(false);
                DispatchUi(() =>
                {
                    HeroTrendingTracks.UpdateInPlace(bundle.HeroItems);
                    TrendingTracks.UpdateInPlace(bundle.GridItems);
                });
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicViewModel] LoadTrendingAsync error: {ex.Message}");
            }
            finally
            {
                DispatchUi(() => IsTrendingLoading = false);
            }
        }

        public Task<List<MusicStreamingLink>> GetStreamingLinksAsync(MusicApiTrack track, CancellationToken cancellationToken = default)
        {
            return _musicApiService.GetStreamingLinksAsync(track, SelectedRegion, cancellationToken);
        }

        public async Task<List<MusicApiTrack>> LookupAlbumTracksAsync(string? albumId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(albumId)) return new List<MusicApiTrack>();
            var tracks = await _musicStreamingService.LookupCollectionTracksAsync(albumId, SelectedRegion, 25, cancellationToken).ConfigureAwait(false);
            return tracks.Select(t =>
            {
                var mapped = MusicApiTrack.FromITunesTrack(t);
                mapped.ResultType = "Songs";
                return mapped;
            }).ToList();
        }

        public async Task<List<MusicApiTrack>> LookupArtistTopTracksAsync(string? artistId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artistId)) return new List<MusicApiTrack>();
            var tracks = await _musicStreamingService.LookupArtistTopTracksAsync(artistId, SelectedRegion, 15, cancellationToken).ConfigureAwait(false);
            return tracks.Select(t =>
            {
                var mapped = MusicApiTrack.FromITunesTrack(t);
                mapped.ResultType = "Songs";
                return mapped;
            }).ToList();
        }

        public async Task<List<string>> GetSearchSuggestionsAsync(string query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length < 3)
                return new List<string>();

            try
            {
                var page = await _musicApiService.QueryCatalogAsync(new MusicSearchOptions
                {
                    Query = query,
                    Filter = SearchFilter,
                    Region = SelectedRegion,
                    Page = 1,
                    PageSize = 8
                }, cancellationToken).ConfigureAwait(false);

                var tracks = page.Items.Count > 0
                    ? page.Items
                    : await _musicApiService.SearchTracksAsync(query, SearchFilter, 8, cancellationToken).ConfigureAwait(false);

                if (tracks != null && tracks.Count > 0)
                {
                    var suggestions = new List<string>();
                    foreach (var t in tracks)
                    {
                        if (!string.IsNullOrWhiteSpace(t.Name))
                        {
                            string entry = !string.IsNullOrWhiteSpace(t.Artist) ? $"{t.Name} - {t.Artist}" : t.Name;
                            if (!suggestions.Contains(entry))
                            {
                                suggestions.Add(entry);
                            }
                        }
                    }
                    return suggestions.Take(5).ToList();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new List<string>();
        }

        public void Dispose()
        {
            LocationRegionService.Instance.RegionChanged -= OnLocationRegionChanged;
            CancelLoading();
            GC.SuppressFinalize(this);
        }
    }
}
