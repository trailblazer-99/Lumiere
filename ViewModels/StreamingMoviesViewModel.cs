using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.ViewModels
{
    public partial class StreamingMoviesViewModel : StreamingCatalogViewModelBase
    {
        public ObservableCollection<WatchmodeTitle> Movies
        {
            get => Items;
            set
            {
                Items = value;
                OnPropertyChanged();
            }
        }

        protected override bool IsTvShow => false;
        protected override string CatalogTypeName => "Movies";
        protected override string SearchMediaType => "movie";
        protected override string PersonTitleType => "movie";
        protected override string AiPromptMediaType => "movie";

        public StreamingMoviesViewModel() : base()
        {
            InitializeCatalogCopy();
        }

        internal StreamingMoviesViewModel(Services.Streaming.IWatchmodeService? watchmodeService, Services.Streaming.ITmdbService? tmdbService)
            : base(watchmodeService, tmdbService)
        {
            InitializeCatalogCopy();
        }

        private void InitializeCatalogCopy()
        {
            SurpriseMeActionToolTip = "Surprise Me (Pick a Random Movie)";
            QuickFilterTopRatedToolTip = "Show 8.0+ Rated Movies";
            QuickFilterFreeText = "Free Movies";
            QuickFilterFreeToolTip = "Show Free to Stream Movies";
        }

        protected override void OnItemsReplaced()
        {
            OnPropertyChanged(nameof(Movies));
        }

        [RelayCommand]
        public Task LoadMoviesAsync() => LoadFeedAsync();

        protected override Task<List<WatchmodeTitle>> FetchWatchmodeCatalogAsync(
            int page,
            string region,
            string sourceTypes,
            string genres,
            string sourceIds,
            string sortBy,
            CancellationToken cancellationToken)
        {
            return _watchmodeService.ListMoviesAsync(page, 20, region, sourceTypes, genres, sourceIds, sortBy);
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
                return _tmdbService.GetTrendingPagedAsync("movie", "week", page, region, cancellationToken);
            }

            return _tmdbService.DiscoverMoviesPagedAsync(
                page,
                region,
                watchMonetizationTypes,
                watchProviderIds,
                genreId,
                sortBy,
                minVoteAverage,
                minVoteCount,
                certificationCountry,
                certification,
                cancellationToken);
        }

        protected override Task<List<TmdbMedia>> SearchTmdbTitlesAsync(string query)
        {
            return _tmdbService.SearchMoviesAsync(query);
        }

        protected override Task<List<TmdbMedia>> GetPersonCreditsAsync(int personId)
        {
            return _tmdbService.GetPersonMovieCreditsAsync(personId);
        }

        protected override async Task<WatchmodeTitle?> SearchSingleTitleAsync(string title)
        {
            var wmRes = await _watchmodeService.SearchAsync(title, "movie");
            if (wmRes != null && wmRes.Count > 0)
            {
                return wmRes[0];
            }

            var tmdbRes = await _tmdbService.SearchMoviesAsync(title);
            return tmdbRes?.FirstOrDefault()?.ToWatchmodeTitle("movie");
        }

        protected override async Task<List<WatchmodeTitle>> FetchGenreFallbackAsync(
            int tmdbGenreId,
            string region,
            string watchMonetizationTypes,
            string? watchProviderIds,
            CancellationToken cancellationToken)
        {
            var response = await _tmdbService.DiscoverMoviesPagedAsync(
                1,
                region,
                watchMonetizationTypes,
                watchProviderIds,
                tmdbGenreId,
                "popularity.desc",
                null,
                25,
                null,
                null,
                cancellationToken);

            return response.Results
                .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                .Select(m => m.ToWatchmodeTitle("movie"))
                .ToList();
        }
    }
}
