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

namespace LumiereMediaPlayer.ViewModels
{
    public abstract partial class StreamingCatalogViewModelBase : ObservableObject, IDisposable
    {
        protected readonly IWatchmodeService _watchmodeService;
        protected readonly ITmdbService _tmdbService;
        private readonly IUiDispatcherQueue _dispatcher = ResolveDefaultDispatcher();

        private static IUiDispatcherQueue ResolveDefaultDispatcher()
        {
            try { if (App.Services?.GetService(typeof(IUiDispatcherQueue)) is IUiDispatcherQueue d) return d; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            return new UiDispatcherQueue();
        }
        protected readonly Dictionary<string, int> _dynamicTmdbProviderMap = new(StringComparer.OrdinalIgnoreCase);

        private static IWatchmodeService ResolveDefaultWatchmodeService()
        {
            try { if (App.Services?.GetService(typeof(IWatchmodeService)) is IWatchmodeService svc) return svc; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new WatchmodeService();
        }

        private static ITmdbService ResolveDefaultTmdbService()
        {
            try { if (App.Services?.GetService(typeof(ITmdbService)) is ITmdbService svc) return svc; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new TmdbService();
        }

        protected int _contentRequestVersion;
        protected bool _initialized;
        protected bool _suppressReload;
        private bool _hasPendingRegionReload;

        public bool IsActiveView { get; set; }

        public ObservableCollection<RegionItem> RegionOptions { get; } = new();

        public event Action<WatchmodeTitle>? OnSurpriseMeRequested;

        [ObservableProperty] public partial string SurpriseMeActionToolTip { get; set; } = "Surprise Me";
        [ObservableProperty] public partial string QuickFilterTopRatedText { get; set; } = "Top Rated";
        [ObservableProperty] public partial string QuickFilterTopRatedToolTip { get; set; } = "Show 8.0+ Rated";
        [ObservableProperty] public partial string QuickFilterFreeText { get; set; } = "Free";
        [ObservableProperty] public partial string QuickFilterFreeToolTip { get; set; } = "Show Free to Stream";

        [ObservableProperty] public partial ObservableCollection<WatchmodeTitle> Items { get; set; } = new();

        partial void OnItemsChanged(ObservableCollection<WatchmodeTitle> value)
        {
            OnItemsReplaced();
        }

        protected virtual void OnItemsReplaced() { }

        [ObservableProperty] public partial bool IsLoading { get; set; }
        [ObservableProperty] public partial string ErrorTitle { get; set; } = "Connection Failed";
        [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;
        [ObservableProperty] public partial bool HasError { get; set; }
        [ObservableProperty] public partial string ActiveSearchQuery { get; set; } = string.Empty;
        [ObservableProperty] public partial bool IsAiSearchActive { get; set; }
        [ObservableProperty] public partial int SelectedPivotIndex { get; set; } = 0;

        public ObservableCollection<string> SortOptions { get; } = new();
        [ObservableProperty] public partial string SelectedSortOrder { get; set; } = "Popularity";

        public ObservableCollection<string> RatingOptions { get; } = new();
        [ObservableProperty] public partial string SelectedRating { get; set; } = "All Ratings";

        public ObservableCollection<string> GenreOptions { get; } = new();
        [ObservableProperty] public partial string SelectedGenre { get; set; } = "All Genres";

        [ObservableProperty] public partial string SelectedRegion { get; set; } = RegionHelper.GetDefaultDetectedRegion();

        public ObservableCollection<string> AccessTypeOptions { get; } = new();
        [ObservableProperty] public partial string SelectedAccessType { get; set; } = "All Access Types";

        public ObservableCollection<string> ProviderOptions { get; } = new();
        [ObservableProperty] public partial string SelectedProvider { get; set; } = "All Services";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PageSummary))]
        public partial int CurrentPage { get; set; } = 1;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(PageSummary))]
        public partial int TotalPages { get; set; } = 1;

        public string PageSummary => $"Page {CurrentPage} of {Math.Max(1, TotalPages)}";

        [ObservableProperty] public partial int PageSize { get; set; } = 20;
        [ObservableProperty] public partial bool CanGoPrevious { get; set; }
        [ObservableProperty] public partial bool CanGoNext { get; set; } = true;

        protected abstract bool IsTvShow { get; }
        protected abstract string CatalogTypeName { get; }
        protected abstract string SearchMediaType { get; }
        protected abstract string PersonTitleType { get; }
        protected abstract string AiPromptMediaType { get; }
        protected virtual bool HasExtraDiscoverFilters => false;

        protected StreamingCatalogViewModelBase()
            : this(null, null)
        {
        }

        protected StreamingCatalogViewModelBase(IWatchmodeService? watchmodeService, ITmdbService? tmdbService)
        {
            _watchmodeService = watchmodeService ?? ResolveDefaultWatchmodeService();
            _tmdbService = tmdbService ?? ResolveDefaultTmdbService();
            var list = RegionHelper.GetAllRegions();
            foreach (var r in list) RegionOptions.Add(r);
            ApplyRegionPreferences(SelectedRegion);
            LocationRegionService.Instance.RegionChanged += OnLocationRegionChanged;
        }

        partial void OnSelectedRatingChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnSelectedRegionChanged(string value)
        {
            if (string.IsNullOrEmpty(value)) return;

            ApplyRegionPreferences(value);

            try
            {
                if (_initialized)
                {
                    var settings = App.Services?.GetService(typeof(ISettingsService)) as ISettingsService;
                    if (settings != null)
                    {
                        settings.Current.PreferredStreamingRegion = value;
                        settings.Save();
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (_initialized)
            {
                if (!IsActiveView)
                {
                    _hasPendingRegionReload = true;
                    return;
                }

                _hasPendingRegionReload = false;
                CurrentPage = 1;
                _ = ReloadForRegionChangeAsync(value);
            }
        }

        public async Task ApplyPendingRegionReloadAsync()
        {
            if (!_initialized || !_hasPendingRegionReload) return;
            _hasPendingRegionReload = false;
            CurrentPage = 1;
            await ReloadForRegionChangeAsync(SelectedRegion);
        }

        private async Task ReloadForRegionChangeAsync(string region)
        {
            if (!IsCuratedUiRegion(region))
            {
                await RefreshDynamicProvidersAsync(region);
            }
            else
            {
                _ = RefreshDynamicProvidersAsync(region);
            }

            if (string.IsNullOrEmpty(ActiveSearchQuery))
            {
                await LoadFeedAsync();
            }
            else
            {
                await PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnSelectedProviderChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnSelectedAccessTypeChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnSelectedSortOrderChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnSelectedGenreChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        partial void OnCurrentPageChanged(int value)
        {
            CanGoPrevious = value > 1;
        }

        [RelayCommand]
        public void SurpriseMe()
        {
            if (Items != null && Items.Count > 0)
            {
                var random = new Random();
                int index = random.Next(Items.Count);
                var luckyItem = Items[index];
                OnSurpriseMeRequested?.Invoke(luckyItem);
            }
            else if (!IsLoading && _initialized)
            {
                _ = LoadFeedAsync();
            }
        }

        [RelayCommand]
        public async Task RefreshFeedAsync()
        {
            CurrentPage = 1;
            if (string.IsNullOrEmpty(ActiveSearchQuery))
            {
                await LoadFeedAsync();
            }
            else
            {
                await PerformSearchAsync(ActiveSearchQuery);
            }
        }

        public virtual void ResetState()
        {
            _initialized = false;
            CurrentPage = 1;
            ActiveSearchQuery = string.Empty;
            SelectedProvider = "All Services";
            SelectedGenre = "All Genres";
            SelectedAccessType = "All Access Types";
            SelectedRating = "All Ratings";
            SelectedSortOrder = SortOptions.Count > 0 ? SortOptions[0] : "Popularity";
            Items?.Clear();
        }

        [RelayCommand]
        public virtual void ResetFilters()
        {
            _suppressReload = true;
            try
            {
                ActiveSearchQuery = string.Empty;
                SelectedProvider = "All Services";
                SelectedGenre = "All Genres";
                SelectedAccessType = "All Access Types";
                SelectedRating = "All Ratings";
                SelectedSortOrder = SortOptions.Count > 0 ? SortOptions[0] : "Popularity";
                CurrentPage = 1;
                ResetExtraFilters();
            }
            finally
            {
                _suppressReload = false;
            }

            if (_initialized)
            {
                _ = LoadFeedAsync();
            }
        }

        protected virtual void ResetExtraFilters() { }

        [RelayCommand]
        public void QuickFilterTopRated()
        {
            _suppressReload = true;
            try
            {
                var topRatedOpt = RatingOptions.FirstOrDefault(r => r.Contains("8.0", StringComparison.OrdinalIgnoreCase));
                SelectedRating = !string.IsNullOrEmpty(topRatedOpt) ? topRatedOpt : "⭐ Top Rated (8.0+)";
                SelectedSortOrder = SortOptions.Count > 0 ? SortOptions[0] : "Popularity";
                CurrentPage = 1;
            }
            finally
            {
                _suppressReload = false;
            }

            if (_initialized)
            {
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        [RelayCommand]
        public void QuickFilterFree()
        {
            _suppressReload = true;
            try
            {
                var freeOpt = AccessTypeOptions.FirstOrDefault(a => a.Contains("Free", StringComparison.OrdinalIgnoreCase));
                SelectedAccessType = !string.IsNullOrEmpty(freeOpt) ? freeOpt : "Free";
                CurrentPage = 1;
            }
            finally
            {
                _suppressReload = false;
            }

            if (_initialized)
            {
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        [RelayCommand]
        public void NextPage()
        {
            if (IsLoading || !CanGoNext) return;
            CurrentPage++;
            if (_initialized)
            {
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        [RelayCommand]
        public void PreviousPage()
        {
            if (IsLoading) return;
            if (CurrentPage > 1)
            {
                CurrentPage--;
                if (_initialized)
                {
                    if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                    else _ = PerformSearchAsync(ActiveSearchQuery);
                }
            }
        }

        protected static bool IsCuratedUiRegion(string? region)
        {
            string iso = RegionHelper.NormalizeIsoRegion(region);
            return iso is "US" or "GB" or "IN" or "CA" or "AU";
        }

        protected string? ResolveSelectedTmdbProviderId(string region)
        {
            if (string.IsNullOrWhiteSpace(SelectedProvider) ||
                string.Equals(SelectedProvider, "All Services", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (_dynamicTmdbProviderMap.TryGetValue(SelectedProvider.Trim(), out int dynId) && dynId > 0)
            {
                return dynId.ToString();
            }

            return StreamingRegionPreferences.GetTmdbProviderId(SelectedProvider, region);
        }

        protected async Task RefreshDynamicProvidersAsync(string? region, CancellationToken cancellationToken = default)
        {
            string isoRegion = RegionHelper.NormalizeIsoRegion(region);
            var providers = await _tmdbService.GetWatchProvidersForRegionAsync(IsTvShow ? "tv" : "movie", isoRegion, cancellationToken);
            if (providers == null || providers.Count == 0 || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            void ApplyProviders()
            {
                if (cancellationToken.IsCancellationRequested) return;
                _dynamicTmdbProviderMap.Clear();
                foreach (var p in providers)
                {
                    if (!string.IsNullOrWhiteSpace(p.ProviderName) && p.ProviderId > 0)
                    {
                        _dynamicTmdbProviderMap.TryAdd(p.ProviderName.Trim(), p.ProviderId);
                    }
                }

                if (!IsCuratedUiRegion(isoRegion))
                {
                    string previous = SelectedProvider;
                    var dynamicOptions = providers
                        .Where(p => !string.IsNullOrWhiteSpace(p.ProviderName))
                        .Select(p => p.ProviderName!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(14)
                        .ToList();

                    _suppressReload = true;
                    try
                    {
                        ProviderOptions.Clear();
                        ProviderOptions.Add("All Services");
                        foreach (var name in dynamicOptions)
                        {
                            ProviderOptions.Add(name);
                        }
                        SelectedProvider = ProviderOptions.Contains(previous) ? previous : "All Services";
                    }
                    finally
                    {
                        _suppressReload = false;
                    }
                }
            }

            if (!_dispatcher.HasThreadAccess)
            {
                _dispatcher.TryEnqueue(ApplyProviders);
            }
            else
            {
                ApplyProviders();
            }
        }

        public virtual void ApplyRegionPreferences(string? region)
        {
            string targetRegion = string.IsNullOrEmpty(region) ? RegionHelper.GetDefaultDetectedRegion() : region;
            _suppressReload = true;
            try
            {
                // 1. Providers
                string previousProvider = SelectedProvider;
                var providers = StreamingRegionPreferences.GetProviderOptions(targetRegion);
                ProviderOptions.Clear();
                foreach (var p in providers) ProviderOptions.Add(p);
                SelectedProvider = ProviderOptions.Contains(previousProvider) ? previousProvider : "All Services";

                ApplyExtraRegionPreferences(targetRegion);

                // 2. Genres
                string previousGenre = SelectedGenre;
                var genres = StreamingRegionPreferences.GetGenreOptions(targetRegion);
                GenreOptions.Clear();
                foreach (var g in genres) GenreOptions.Add(g);
                SelectedGenre = GenreOptions.Contains(previousGenre) ? previousGenre : "All Genres";

                // 3. Access Types
                string previousAccess = SelectedAccessType;
                var accessTypes = StreamingRegionPreferences.GetAccessTypeOptions(targetRegion);
                AccessTypeOptions.Clear();
                foreach (var a in accessTypes) AccessTypeOptions.Add(a);
                SelectedAccessType = AccessTypeOptions.Contains(previousAccess) ? previousAccess : "All Access Types";

                // 4. Ratings
                string previousRating = SelectedRating;
                var ratings = StreamingRegionPreferences.GetRatingOptions(targetRegion, isTvShow: IsTvShow);
                RatingOptions.Clear();
                foreach (var r in ratings) RatingOptions.Add(r);
                SelectedRating = RatingOptions.Contains(previousRating) ? previousRating : "All Ratings";

                // 5. Sort By
                string previousSort = SelectedSortOrder;
                var sorts = StreamingRegionPreferences.GetSortOptions(targetRegion);
                SortOptions.Clear();
                foreach (var s in sorts) SortOptions.Add(s);
                SelectedSortOrder = SortOptions.Contains(previousSort) ? previousSort : (sorts.Count > 0 ? sorts[0] : "Popularity");

                // 6. Quick Actions
                var qa = StreamingRegionPreferences.GetQuickActions(targetRegion, isTvShow: IsTvShow);
                SurpriseMeActionToolTip = qa.SurpriseToolTip;

                // 7. Quick Filters
                var qf = StreamingRegionPreferences.GetQuickFilters(targetRegion, isTvShow: IsTvShow);
                QuickFilterTopRatedText = qf.TopRatedLabel;
                QuickFilterTopRatedToolTip = qf.TopRatedToolTip;
                QuickFilterFreeText = qf.FreeLabel;
                QuickFilterFreeToolTip = qf.FreeToolTip;
            }
            finally
            {
                _suppressReload = false;
            }
        }

        protected virtual void ApplyExtraRegionPreferences(string region) { }

        public async Task InitializeAndLoadAsync()
        {
            LumiereDiagnosticsLogger.Log($"InitializeAndLoadAsync ({CatalogTypeName}) started.");
            if (_initialized)
            {
                await ApplyPendingRegionReloadAsync();
                return;
            }

            string detectedRegion = RegionHelper.GetDefaultDetectedRegion();
            try
            {
                detectedRegion = await RegionHelper.GetCurrentRegionAsync();
                LumiereDiagnosticsLogger.Log($"InitializeAndLoadAsync ({CatalogTypeName}): RegionHelper returned {detectedRegion}");
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"InitializeAndLoadAsync ({CatalogTypeName}) location error: {ex.Message}");
            }

            if (RegionOptions.Any(r => r.Code == detectedRegion))
            {
                SelectedRegion = detectedRegion;
            }
            else if (RegionHelper.IsValidIsoRegion(detectedRegion))
            {
                string iso = RegionHelper.NormalizeIsoRegion(detectedRegion);
                RegionOptions.Add(new RegionItem { Code = iso, Name = iso });
                SelectedRegion = iso;
            }
            else
            {
                SelectedRegion = "US";
            }

            ApplyRegionPreferences(SelectedRegion);

            if ((App.Services?.GetService(typeof(ISettingsService)) as ISettingsService)?.Current?.UseLocationForRegion == true)
            {
                await LocationRegionService.Instance.StartMonitoringAsync();
            }

            _initialized = true;
            _hasPendingRegionReload = false;

            if (!IsCuratedUiRegion(SelectedRegion))
            {
                await RefreshDynamicProvidersAsync(SelectedRegion);
            }
            else
            {
                _ = RefreshDynamicProvidersAsync(SelectedRegion);
            }

            await LoadFeedAsync();
            LumiereDiagnosticsLogger.Log($"InitializeAndLoadAsync ({CatalogTypeName}) completed.");
        }

        protected void OnLocationRegionChanged(string newRegion)
        {
            if (string.IsNullOrEmpty(newRegion) ||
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

        private CancellationTokenSource? _feedCts;

        public virtual void CancelLoading()
        {
            _contentRequestVersion++;
            try
            {
                _feedCts?.Cancel();
                _feedCts?.Dispose();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _feedCts = null;
            IsLoading = false;
        }

        public virtual void Dispose()
        {
            CancelLoading();
            LocationRegionService.Instance.RegionChanged -= OnLocationRegionChanged;
            GC.SuppressFinalize(this);
        }

        protected abstract Task<List<WatchmodeTitle>> FetchWatchmodeCatalogAsync(
            int page,
            string region,
            string sourceTypes,
            string genres,
            string sourceIds,
            string sortBy,
            CancellationToken cancellationToken);

        protected abstract Task<TmdbResponse<TmdbMedia>> FetchTmdbCatalogAsync(
            int page,
            string region,
            string watchMonetizationTypes,
            string? watchProviderIds,
            int? genreId,
            string sortBy,
            bool useTrending,
            double? minVoteAverage,
            int? minVoteCount,
            string? certificationCountry,
            string? certification,
            CancellationToken cancellationToken);

        private void RunOnDispatcher(Action action)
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

        public virtual async Task LoadFeedAsync()
        {
            CancelLoading();
            var cts = new CancellationTokenSource();
            _feedCts = cts;
            var ct = cts.Token;
            var requestVersion = ++_contentRequestVersion;
            LumiereDiagnosticsLogger.Log($"Load{CatalogTypeName}Async started. Version: {requestVersion}, Region: {SelectedRegion}, AccessType: {SelectedAccessType}");
            IsLoading = true;

            try
            {
                if (ct.IsCancellationRequested || requestVersion != _contentRequestVersion) return;
                ErrorMessage = string.Empty;
                HasError = false;

                string region = RegionHelper.NormalizeIsoRegion(SelectedRegion);
                string monetization = StreamingRegionPreferences.MapAccessTypeToWatchmodeParam(SelectedAccessType);
                int? tmdbGenreId = StreamingRegionPreferences.GetTmdbGenreId(SelectedGenre, IsTvShow);
                string? tmdbProviderIds = ResolveSelectedTmdbProviderId(region);
                string tmdbSortBy = StreamingRegionPreferences.MapSortOptionToTmdbParam(SelectedSortOrder, IsTvShow);
                double? minRating = StreamingRegionPreferences.ParseMinUserRating(SelectedRating);
                (string? certCountry, string? cert) = StreamingRegionPreferences.GetTmdbCertificationFilter(SelectedRating, SelectedRegion, IsTvShow);

                string wmSourceTypes = StreamingRegionPreferences.MapAccessTypeToWatchmodeParam(SelectedAccessType);
                string wmGenres = (!string.Equals(SelectedGenre, "All Genres", StringComparison.OrdinalIgnoreCase) &&
                                   StreamingRegionPreferences.GenreMap.TryGetValue(SelectedGenre, out int wmGId))
                    ? wmGId.ToString()
                    : string.Empty;
                string? wmProviderId = (!string.Equals(SelectedProvider, "All Services", StringComparison.OrdinalIgnoreCase))
                    ? StreamingRegionPreferences.GetProviderId(SelectedProvider)
                    : null;
                string wmSortBy = StreamingRegionPreferences.MapSortOptionToWatchmodeParam(SelectedSortOrder);

                bool hasDiscoverOnlyFilters =
                    tmdbGenreId.HasValue ||
                    !string.IsNullOrEmpty(tmdbProviderIds) ||
                    HasExtraDiscoverFilters ||
                    minRating.HasValue ||
                    !string.IsNullOrEmpty(cert) ||
                    (!string.IsNullOrWhiteSpace(SelectedAccessType) && !SelectedAccessType.StartsWith("All", StringComparison.OrdinalIgnoreCase));

                bool useTrending = StreamingRegionPreferences.IsTrendingSort(SelectedSortOrder) && !hasDiscoverOnlyFilters;
                bool requiresTmdbOnlyProvider = !string.Equals(SelectedProvider, "All Services", StringComparison.OrdinalIgnoreCase) &&
                                                string.IsNullOrEmpty(wmProviderId) &&
                                                !string.IsNullOrEmpty(tmdbProviderIds);

                List<WatchmodeTitle> itemList = new();
                bool usedWatchmodeCatalog = false;
                int totalPages = CurrentPage;

                // Watchmode-primary Discover (as before): preserves native Watchmode IDs & deep-link compatibility
                if (!useTrending && !requiresTmdbOnlyProvider)
                {
                    var wmItems = await FetchWatchmodeCatalogAsync(
                        CurrentPage,
                        region,
                        wmSourceTypes,
                        wmGenres,
                        wmProviderId ?? string.Empty,
                        wmSortBy,
                        ct);

                    if (ct.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                    if (wmItems != null && wmItems.Count > 0)
                    {
                        itemList = wmItems;
                        usedWatchmodeCatalog = true;
                        totalPages = wmItems.Count >= 20 ? CurrentPage + 1 : CurrentPage;
                    }
                }

                // Fallback to TMDB Discover/Trending only when Trending sort is chosen, niche non-Watchmode provider is chosen, or Watchmode is unavailable
                if (itemList.Count == 0)
                {
                    int? minVoteCount = (tmdbSortBy.StartsWith("vote_average", StringComparison.OrdinalIgnoreCase) || minRating.HasValue) ? 100 : 25;
                    var response = await FetchTmdbCatalogAsync(
                        CurrentPage,
                        region,
                        StreamingRegionPreferences.MapAccessTypeToTmdbMonetization(SelectedAccessType),
                        tmdbProviderIds,
                        tmdbGenreId,
                        tmdbSortBy,
                        useTrending,
                        minRating,
                        minVoteCount,
                        certCountry,
                        cert,
                        ct);

                    if (ct.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                    itemList = (response?.Results ?? new List<TmdbMedia>())
                        .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                        .Select(m => m.ToWatchmodeTitle(PersonTitleType))
                        .ToList();
                    totalPages = Math.Clamp(response?.TotalPages ?? 1, 1, 500);
                }

                LumiereDiagnosticsLogger.Log($"Load{CatalogTypeName}Async finished API. Version: {requestVersion}, WatchmodePrimary={usedWatchmodeCatalog}, Count: {itemList.Count}");

                if (requestVersion == _contentRequestVersion)
                {
                    if (minRating.HasValue)
                    {
                        itemList = itemList
                            .Where(m =>
                            {
                                double? rating = m.Details?.UserRating ?? m.VoteAverage;
                                return rating == null || rating.Value >= minRating.Value;
                            })
                            .ToList();
                    }

                    RunOnDispatcher(() =>
                    {
                        if (requestVersion != _contentRequestVersion) return;
                        if (Items == null) Items = new ObservableCollection<WatchmodeTitle>();
                        Items.UpdateInPlace(itemList);
                        TotalPages = totalPages;
                        CanGoNext = usedWatchmodeCatalog
                            ? itemList.Count >= 20
                            : (CurrentPage < totalPages && itemList.Count > 0);
                        CanGoPrevious = CurrentPage > 1;
                    });

                    if (itemList.Any(m => m.Details == null && (string.IsNullOrEmpty(m.PosterUrl) || minRating.HasValue)))
                    {
                        _ = EnrichWatchmodeCatalogDetailsBackgroundAsync(itemList, minRating, requestVersion, ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"Load{CatalogTypeName}Async error: {ex.Message}");
                if (requestVersion == _contentRequestVersion)
                {
                    ErrorMessage = ex.Message;
                    ErrorTitle = "Connection Failed";
                    HasError = true;
                }
            }
            finally
            {
                if (requestVersion == _contentRequestVersion)
                {
                    RunOnDispatcher(() =>
                    {
                        if (requestVersion == _contentRequestVersion)
                        {
                            IsLoading = false;
                        }
                    });
                    LumiereDiagnosticsLogger.Log($"Load{CatalogTypeName}Async IsLoading set to false.");
                }
            }
        }

        private async Task EnrichWatchmodeCatalogDetailsBackgroundAsync(
            List<WatchmodeTitle> loadedItems,
            double? minRating,
            long requestVersion,
            CancellationToken ct)
        {
            using var throttler = new SemaphoreSlim(4);
            var tasks = loadedItems
                .Where(item => item != null && item.Details == null && item.TmdbId is > 0 && (string.IsNullOrEmpty(item.PosterUrl) || minRating.HasValue))
                .Select(async item =>
                {
                    await throttler.WaitAsync(ct);
                    try
                    {
                        if (ct.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                        WatchmodeDetails? details = null;
                        if (IsTvShow)
                        {
                            var tv = await _tmdbService.GetTvFullDetailsAsync(item.TmdbId!.Value, ct);
                            details = tv?.MapToWatchmodeDetails();
                        }
                        else
                        {
                            var movie = await _tmdbService.GetMovieFullDetailsAsync(item.TmdbId!.Value, ct);
                            details = movie?.MapToWatchmodeDetails();
                        }

                        if (details == null || ct.IsCancellationRequested || requestVersion != _contentRequestVersion) return;

                        RunOnDispatcher(() =>
                        {
                            if (requestVersion != _contentRequestVersion) return;
                            if (minRating.HasValue && (details.UserRating ?? 0) < minRating.Value)
                            {
                                Items?.Remove(item);
                            }
                            else
                            {
                                item.Details = details;
                            }
                        });
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    finally
                    {
                        throttler.Release();
                    }
                })
                .ToList();

            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) { }
        }

        protected abstract Task<List<TmdbMedia>> SearchTmdbTitlesAsync(string query);
        protected abstract Task<List<TmdbMedia>> GetPersonCreditsAsync(int personId);
        protected abstract Task<WatchmodeTitle?> SearchSingleTitleAsync(string title);
        protected abstract Task<List<WatchmodeTitle>> FetchGenreFallbackAsync(int tmdbGenreId, string region, string watchMonetizationTypes, string? watchProviderIds, CancellationToken cancellationToken);

        protected virtual async Task<List<WatchmodeTitle>> SearchFallbackAsync(string query)
        {
            var wmSearch = await SearchWatchmodeTitlesSafeAsync(query);
            var tmdbSearch = await SearchTmdbTitlesSafeAsync(query);
            return MergeWatchmodeFirstSearchResults(wmSearch, tmdbSearch);
        }

        [RelayCommand]
        public virtual async Task PerformSearchAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                CurrentPage = 1;
                ActiveSearchQuery = string.Empty;
                if (_initialized) _ = LoadFeedAsync();
                return;
            }
            CancelLoading();
            var cts = new CancellationTokenSource();
            _feedCts = cts;
            var ct = cts.Token;
            string trimmedQuery = query.Trim();
            CurrentPage = 1;
            ActiveSearchQuery = trimmedQuery;
            var requestVersion = ++_contentRequestVersion;
            IsLoading = true;

            try
            {
                ErrorMessage = string.Empty;
                HasError = false;
                List<WatchmodeTitle> itemList = new();

                // 1. If AI Search is explicitly active, run AI recommendation search first
                if (IsAiSearchActive)
                {
                    itemList = await RunAiSearchAsync(trimmedQuery, ct);
                }

                // 2. Run TMDB title search & person lookup concurrently so incidental person matches never hijack real titles
                if (itemList.Count == 0 && !ct.IsCancellationRequested)
                {
                    itemList = await RunTitleAndPersonSearchAsync(trimmedQuery, ct);
                }

                if (!ct.IsCancellationRequested && requestVersion == _contentRequestVersion)
                {
                    double? minRating = StreamingRegionPreferences.ParseMinUserRating(SelectedRating);
                    if (minRating.HasValue)
                    {
                        itemList = itemList
                            .Where(m => (m.VoteAverage ?? m.Details?.UserRating) == null ||
                                        ((m.VoteAverage ?? m.Details?.UserRating) ?? 0) >= minRating.Value)
                            .ToList();
                    }

                    var dispatcher = _dispatcher;
                    Action updateAction = () =>
                    {
                        if (requestVersion != _contentRequestVersion) return;
                        if (Items == null) Items = new ObservableCollection<WatchmodeTitle>();
                        Items.UpdateInPlace(itemList);
                        TotalPages = 1;
                        CanGoNext = false;
                        CanGoPrevious = false;

                        if (itemList.Count == 0 && IsAiSearchActive)
                        {
                            ErrorMessage = "AI Search could not find matches for this prompt. Check your AI settings (Gemini API key or local Ollama) or try specific keywords.";
                            ErrorTitle = "AI Search";
                            HasError = true;
                        }
                    };

                    RunOnDispatcher(() => updateAction());
                    if (itemList.Any(m => m.Details == null && (string.IsNullOrEmpty(m.PosterUrl) || minRating.HasValue)))
                    {
                        _ = EnrichWatchmodeCatalogDetailsBackgroundAsync(itemList, minRating, requestVersion, ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"PerformSearchAsync error: {ex.Message}");
                if (requestVersion == _contentRequestVersion)
                {
                    ErrorMessage = ex.Message;
                    ErrorTitle = "Search Error";
                    HasError = true;
                }
            }
            finally
            {
                if (requestVersion == _contentRequestVersion)
                {
                    RunOnDispatcher(() =>
                    {
                        if (requestVersion == _contentRequestVersion)
                        {
                            IsLoading = false;
                        }
                    });
                }
            }
        }

        private async Task<List<WatchmodeTitle>> RunAiSearchAsync(string query, CancellationToken ct)
        {
            List<WatchmodeTitle> itemList = new();
            int? matchedWmGenreId = ResolveGenreId(query);

            var aiTitles = await Services.AiAssistantService.RecommendTitlesForPromptAsync(query, AiPromptMediaType);
            if (ct.IsCancellationRequested) return itemList;

            if (aiTitles.Count > 0)
            {
                var searchTasks = aiTitles.Select(async title =>
                {
                    try
                    {
                        return await SearchSingleTitleAsync(title);
                    }
                    catch
                    {
                        return null;
                    }
                });

                var found = await Task.WhenAll(searchTasks);
                itemList = found
                    .Where(m => m != null)
                    .DistinctBy(m => m!.TmdbId ?? m!.Id)
                    .Select(m => m!)
                    .ToList();
            }

            if (itemList.Count == 0 && matchedWmGenreId.HasValue && !ct.IsCancellationRequested)
            {
                int? tmdbGenreId = StreamingRegionPreferences.MapWatchmodeGenreIdToTmdb(matchedWmGenreId.Value, IsTvShow);
                if (tmdbGenreId.HasValue)
                {
                    string region = RegionHelper.NormalizeIsoRegion(SelectedRegion);
                    string monetization = StreamingRegionPreferences.MapAccessTypeToTmdbMonetization(SelectedAccessType);
                    string? providerIds = ResolveSelectedTmdbProviderId(region);
                    itemList = await FetchGenreFallbackAsync(tmdbGenreId.Value, region, monetization, providerIds, ct);
                }
            }

            return itemList;
        }

        private async Task<List<WatchmodeTitle>> RunTitleAndPersonSearchAsync(string query, CancellationToken ct)
        {
            var wmSearchTask = SearchWatchmodeTitlesSafeAsync(query);
            var tmdbTitlesTask = SearchTmdbTitlesSafeAsync(query);
            var personSearchTask = SearchPersonSafeAsync(query);

            await Task.WhenAll(wmSearchTask, tmdbTitlesTask, personSearchTask);
            if (ct.IsCancellationRequested) return new List<WatchmodeTitle>();

            var wmTitles = await wmSearchTask;
            var tmdbTitles = (await tmdbTitlesTask)
                .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                .ToList();
            var matchedPerson = SelectMatchedPerson(
                await personSearchTask,
                query,
                hasTitleResults: tmdbTitles.Count > 0 || wmTitles.Count > 0);

            if (matchedPerson != null && ShouldPreferPersonOverTitles(query, tmdbTitles, matchedPerson))
            {
                var credits = await GetPersonCreditsSafeAsync(matchedPerson.Id);
                if (ct.IsCancellationRequested) return new List<WatchmodeTitle>();

                List<WatchmodeTitle> personTitles = credits.Count > 0
                    ? credits.Where(c => !string.IsNullOrEmpty(c.DisplayTitle)).Select(c => c.ToWatchmodeTitle(PersonTitleType)).ToList()
                    : matchedPerson.KnownFor.Where(k => !string.IsNullOrEmpty(k.DisplayTitle)).Select(k => k.ToWatchmodeTitle(PersonTitleType)).ToList();

                bool personHasCredibleCredit = credits.Any(c => c.VoteCount >= 5) ||
                                               (credits.Count == 0 && matchedPerson.KnownFor.Any(k => k.VoteCount >= 5));

                if (personTitles.Count > 0 && (tmdbTitles.Count == 0 || personHasCredibleCredit || matchedPerson.Popularity >= 15.0))
                {
                    return personTitles;
                }
            }

            return MergeWatchmodeFirstSearchResults(wmTitles, tmdbTitles);
        }

        private List<WatchmodeTitle> MergeWatchmodeFirstSearchResults(
            IReadOnlyList<WatchmodeTitle> wmTitles,
            IReadOnlyList<TmdbMedia> tmdbTitles)
        {
            var combined = new List<WatchmodeTitle>();
            var tmdbList = tmdbTitles?
                .Where(t => t != null && !string.IsNullOrEmpty(t.DisplayTitle))
                .ToList() ?? new List<TmdbMedia>();
            var wmList = wmTitles?
                .Where(w => w != null && !string.IsNullOrEmpty(w.Title))
                .ToList() ?? new List<WatchmodeTitle>();

            var tmdbRankById = new Dictionary<int, int>();
            for (int i = 0; i < tmdbList.Count; i++)
            {
                tmdbRankById.TryAdd(tmdbList[i].Id, i);
            }

            // Watchmode items whose TmdbId matches a TMDB hit stay ahead (preserving WatchmodeId > 0 for the primary film).
            // Unmatched homonyms sharing a title (e.g. an unrelated indie sharing "The Odyssey") trail credible TMDB hits.
            var matchedWm = new List<WatchmodeTitle>();
            var unmatchedWm = new List<WatchmodeTitle>();
            foreach (var w in wmList)
            {
                if (w.TmdbId.HasValue && tmdbRankById.ContainsKey(w.TmdbId.Value))
                {
                    matchedWm.Add(w);
                }
                else
                {
                    unmatchedWm.Add(w);
                }
            }

            combined.AddRange(matchedWm.OrderBy(w => tmdbRankById[w.TmdbId!.Value]));

            var deferredWmAfterCredibleTmdb = new List<WatchmodeTitle>();
            foreach (var u in unmatchedWm)
            {
                bool shadowedByCredibleDifferentTmdb = u.TmdbId.HasValue && tmdbList.Any(tm =>
                    tm.Id != u.TmdbId.Value &&
                    tm.VoteCount >= 20 &&
                    string.Equals(tm.DisplayTitle.Trim(), u.Title?.Trim(), StringComparison.OrdinalIgnoreCase));

                if (shadowedByCredibleDifferentTmdb)
                {
                    deferredWmAfterCredibleTmdb.Add(u);
                }
                else
                {
                    combined.Add(u);
                }
            }

            foreach (var tm in tmdbList)
            {
                bool alreadyPresent = combined.Any(c =>
                    (c.TmdbId.HasValue && c.TmdbId.Value == tm.Id) ||
                    (!c.TmdbId.HasValue &&
                     string.Equals(c.Title?.Trim(), tm.DisplayTitle.Trim(), StringComparison.OrdinalIgnoreCase) &&
                     (!c.Year.HasValue || string.IsNullOrEmpty(tm.ReleaseDate) || tm.ReleaseDate.StartsWith(c.Year.Value.ToString(), StringComparison.Ordinal))));
                if (!alreadyPresent)
                {
                    combined.Add(tm.ToWatchmodeTitle(PersonTitleType));
                }
            }

            combined.AddRange(deferredWmAfterCredibleTmdb);
            return combined;
        }

        private async Task<List<WatchmodeTitle>> SearchWatchmodeTitlesSafeAsync(string query)
        {
            try
            {
                return await _watchmodeService.SearchAsync(query, SearchMediaType) ?? new List<WatchmodeTitle>();
            }
            catch
            {
                return new List<WatchmodeTitle>();
            }
        }

        private async Task<List<TmdbMedia>> SearchTmdbTitlesSafeAsync(string query)
        {
            try
            {
                return await SearchTmdbTitlesAsync(query) ?? new List<TmdbMedia>();
            }
            catch
            {
                return new List<TmdbMedia>();
            }
        }

        private async Task<List<TmdbPerson>> SearchPersonSafeAsync(string query)
        {
            try
            {
                return await _tmdbService.SearchPersonAsync(query) ?? new List<TmdbPerson>();
            }
            catch
            {
                return new List<TmdbPerson>();
            }
        }

        private async Task<List<TmdbMedia>> GetPersonCreditsSafeAsync(int personId)
        {
            try
            {
                return await GetPersonCreditsAsync(personId) ?? new List<TmdbMedia>();
            }
            catch
            {
                return new List<TmdbMedia>();
            }
        }

        internal static TmdbPerson? SelectMatchedPerson(IReadOnlyList<TmdbPerson>? people, string query, bool hasTitleResults)
        {
            if (people == null || people.Count == 0 || string.IsNullOrWhiteSpace(query))
            {
                return null;
            }

            string trimmed = query.Trim();

            var exactMatch = people
                .Where(p => string.Equals(p.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Popularity)
                .FirstOrDefault();

            if (exactMatch != null)
            {
                return exactMatch;
            }

            // Avoid partial name hijacks on short single-word queries (e.g. "Dark") when titles exist.
            bool isMultiWord = trimmed.Contains(' ');
            if (!isMultiWord && (hasTitleResults || trimmed.Length < 5))
            {
                return null;
            }

            return people
                .Where(p => !string.IsNullOrWhiteSpace(p.Name) &&
                            p.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) &&
                            p.Popularity >= 5.0 &&
                            p.KnownFor.Count > 0)
                .OrderByDescending(p => p.Popularity)
                .FirstOrDefault();
        }

        internal static bool ShouldPreferPersonOverTitles(string query, IReadOnlyList<TmdbMedia>? tmdbTitles, TmdbPerson matchedPerson)
        {
            if (tmdbTitles == null || tmdbTitles.Count == 0)
            {
                return true;
            }

            string trimmed = query.Trim();
            bool isExactPerson = string.Equals(matchedPerson.Name?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase);

            var exactTitleMatches = tmdbTitles
                .Where(m => string.Equals(m.DisplayTitle?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int bestExactTitleVotes = exactTitleMatches.Count > 0 ? exactTitleMatches.Max(m => m.VoteCount) : 0;
            int bestAnyTitleVotes = tmdbTitles.Max(m => m.VoteCount);

            if (exactTitleMatches.Count > 0)
            {
                if (bestExactTitleVotes >= 20 || !isExactPerson || matchedPerson.Popularity < 15.0)
                {
                    return false;
                }
            }

            if (!isExactPerson && bestAnyTitleVotes >= 20)
            {
                return false;
            }

            if (isExactPerson)
            {
                return bestExactTitleVotes < 20 &&
                       (matchedPerson.Popularity >= 5.0 || bestAnyTitleVotes < 20);
            }

            return bestAnyTitleVotes < 20 && matchedPerson.Popularity >= 5.0;
        }

        protected static int? ResolveGenreId(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            var q = query.Trim();

            if (StreamingRegionPreferences.GenreMap.TryGetValue(q, out int id)) return id;

            var lower = q.ToLowerInvariant();
            if (lower.Contains("sci-fi") || lower.Contains("scifi") || lower.Contains("science fiction") || lower.Contains("space")) return 15;
            if (lower.Contains("action")) return 1;
            if (lower.Contains("adventure")) return 2;
            if (lower.Contains("animation") || lower.Contains("anime") || lower.Contains("animated") || lower.Contains("cartoon")) return 3;
            if (lower.Contains("comedy") || lower.Contains("comedies") || lower.Contains("funny") || lower.Contains("humor")) return 4;
            if (lower.Contains("crime") || lower.Contains("gangster") || lower.Contains("mafia") || lower.Contains("heist")) return 5;
            if (lower.Contains("documentary") || lower.Contains("docs") || lower.Contains("documentaries")) return 6;
            if (lower.Contains("drama") || lower.Contains("dramatic")) return 7;
            if (lower.Contains("family") || lower.Contains("kids") || lower.Contains("children")) return 8;
            if (lower.Contains("fantasy") || lower.Contains("magic") || lower.Contains("myth")) return 9;
            if (lower.Contains("history") || lower.Contains("historical") || lower.Contains("period")) return 10;
            if (lower.Contains("horror") || lower.Contains("scary") || lower.Contains("spooky") || lower.Contains("creepy")) return 11;
            if (lower.Contains("music") || lower.Contains("musical")) return 12;
            if (lower.Contains("mystery") || lower.Contains("detective") || lower.Contains("whodunit")) return 13;
            if (lower.Contains("romance") || lower.Contains("romantic") || lower.Contains("love")) return 14;
            if (lower.Contains("thriller") || lower.Contains("suspense") || lower.Contains("psychological")) return 17;
            if (lower.Contains("war") || lower.Contains("military") || lower.Contains("combat")) return 18;
            if (lower.Contains("western") || lower.Contains("cowboy")) return 19;

            return null;
        }

        public async Task<List<string>> WatchmodeSearchSuggestionsAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length < 3)
                return new List<string>();

            try
            {
                // Route keystroke autocomplete to TMDB first (0 Watchmode credits consumed while typing)
                var tmdbResults = IsTvShow
                    ? await _tmdbService.SearchTvShowsAsync(query)
                    : await _tmdbService.SearchMoviesAsync(query);

                if (tmdbResults != null && tmdbResults.Count > 0)
                {
                    return tmdbResults
                        .Select(m => m.DisplayTitle)
                        .Where(title => !string.IsNullOrEmpty(title))
                        .Distinct()
                        .Take(5)
                        .ToList();
                }

                var wmResults = await _watchmodeService.SearchAsync(query, SearchMediaType);
                if (wmResults != null && wmResults.Count > 0)
                {
                    return wmResults
                        .Select(m => m.Title)
                        .Where(title => !string.IsNullOrEmpty(title))
                        .Distinct()
                        .Take(5)
                        .ToList()!;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new List<string>();
        }
    }
}
