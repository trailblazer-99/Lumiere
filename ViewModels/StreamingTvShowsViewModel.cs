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

namespace LumiereMediaPlayer.ViewModels
{
    public partial class StreamingTvShowsViewModel : StreamingCatalogViewModelBase
    {
        public ObservableCollection<WatchmodeTitle> TvShows
        {
            get => Items;
            set
            {
                Items = value;
                OnPropertyChanged();
            }
        }


        public ObservableCollection<string> NetworkOptions { get; } = new();
        [ObservableProperty] public partial string SelectedNetwork { get; set; } = "All Networks";

        partial void OnSelectedNetworkChanged(string value)
        {
            if (_suppressReload) return;
            if (_initialized && value != null)
            {
                CurrentPage = 1;
                if (string.IsNullOrEmpty(ActiveSearchQuery)) _ = LoadFeedAsync();
                else _ = PerformSearchAsync(ActiveSearchQuery);
            }
        }

        protected override bool IsTvShow => true;
        protected override string CatalogTypeName => "TvShows";
        protected override string SearchMediaType => "tv";
        protected override string PersonTitleType => "tv_series";
        protected override string AiPromptMediaType => "tv show";
        protected override bool HasExtraDiscoverFilters =>
            !string.IsNullOrWhiteSpace(SelectedNetwork) &&
            !string.Equals(SelectedNetwork, "All Networks", StringComparison.OrdinalIgnoreCase);

        public StreamingTvShowsViewModel() : base()
        {
            InitializeCatalogCopy();
        }

        internal StreamingTvShowsViewModel(Services.Streaming.IWatchmodeService? watchmodeService, Services.Streaming.ITmdbService? tmdbService)
            : base(watchmodeService, tmdbService)
        {
            InitializeCatalogCopy();
        }

        private void InitializeCatalogCopy()
        {
            SurpriseMeActionToolTip = "Surprise Me (Pick a Random Show)";
            QuickFilterTopRatedToolTip = "Show 8.0+ Rated TV Shows";
            QuickFilterFreeText = "Free Shows";
            QuickFilterFreeToolTip = "Show Free to Stream TV Shows";
            ApplyRegionPreferences(SelectedRegion);
        }

        protected override void OnItemsReplaced()
        {
            OnPropertyChanged(nameof(TvShows));
        }

        public override void ResetState()
        {
            SelectedPivotIndex = 0;
            SelectedNetwork = "All Networks";
            base.ResetState();
        }

        protected override void ResetExtraFilters()
        {
            SelectedNetwork = "All Networks";
        }

        protected override void ApplyExtraRegionPreferences(string region)
        {
            string previousNetwork = SelectedNetwork;
            var networks = StreamingRegionPreferences.GetNetworkOptions(region);
            NetworkOptions.Clear();
            foreach (var n in networks) NetworkOptions.Add(n);
            SelectedNetwork = NetworkOptions.Contains(previousNetwork) ? previousNetwork : "All Networks";
        }

        [RelayCommand]
        public Task LoadTvShowsAsync() => LoadFeedAsync();

        protected override Task<List<WatchmodeTitle>> FetchWatchmodeCatalogAsync(
            int page,
            string region,
            string sourceTypes,
            string genres,
            string sourceIds,
            string sortBy,
            CancellationToken cancellationToken)
        {
            string networkIds = (!string.Equals(SelectedNetwork, "All Networks", StringComparison.OrdinalIgnoreCase))
                ? (StreamingRegionPreferences.GetNetworkId(SelectedNetwork) ?? string.Empty)
                : string.Empty;
            return _watchmodeService.ListTvShowsAsync(page, 20, region, sourceTypes, genres, sourceIds, networkIds, sortBy);
        }

        protected override Task<TmdbResponse<TmdbMedia>> FetchTmdbCatalogAsync(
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
            CancellationToken cancellationToken)
        {
            if (useTrending)
            {
                return _tmdbService.GetTrendingPagedAsync("tv", "week", page, region, cancellationToken);
            }

            int? networkId = StreamingRegionPreferences.GetTmdbNetworkId(SelectedNetwork);
            return _tmdbService.DiscoverTvShowsPagedAsync(
                page,
                region,
                watchMonetizationTypes,
                watchProviderIds,
                genreId,
                networkId,
                sortBy,
                minVoteAverage,
                minVoteCount,
                certificationCountry,
                certification,
                cancellationToken);
        }

        protected override Task<List<TmdbMedia>> SearchTmdbTitlesAsync(string query)
        {
            return _tmdbService.SearchTvShowsAsync(query);
        }

        protected override Task<List<TmdbMedia>> GetPersonCreditsAsync(int personId)
        {
            return _tmdbService.GetPersonTvCreditsAsync(personId);
        }

        protected override async Task<WatchmodeTitle?> SearchSingleTitleAsync(string title)
        {
            var wmRes = await _watchmodeService.SearchAsync(title, "tv");
            if (wmRes != null && wmRes.Count > 0)
            {
                return wmRes[0];
            }

            var tmdbRes = await _tmdbService.SearchTvShowsAsync(title);
            return tmdbRes?.FirstOrDefault()?.ToWatchmodeTitle("tv_series");
        }

        protected override async Task<List<WatchmodeTitle>> FetchGenreFallbackAsync(
            int tmdbGenreId,
            string region,
            string watchMonetizationTypes,
            string? watchProviderIds,
            CancellationToken cancellationToken)
        {
            int? networkId = StreamingRegionPreferences.GetTmdbNetworkId(SelectedNetwork);
            var response = await _tmdbService.DiscoverTvShowsPagedAsync(
                1,
                region,
                watchMonetizationTypes,
                watchProviderIds,
                tmdbGenreId,
                networkId,
                "popularity.desc",
                null,
                25,
                null,
                null,
                cancellationToken);

            return response.Results
                .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                .Select(m => m.ToWatchmodeTitle("tv_series"))
                .ToList();
        }
    }
}
