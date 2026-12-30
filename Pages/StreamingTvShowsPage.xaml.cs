using LumiereMediaPlayer.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingTvShowsPage : Page
    {
        public StreamingTvShowsViewModel ViewModel { get; } = AppServices.StreamingTvShowsViewModel;
        private LumiereMediaPlayer.Controls.LumenPageSceneHost? _sceneHost;

        public Visibility GetDiscoverEmptyState(bool isLoading, bool hasError) =>
            (ViewModel.TvShows != null && ViewModel.TvShows.Count == 0 && !isLoading && !hasError) ? Visibility.Visible : Visibility.Collapsed;

        public StreamingTvShowsPage()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Disabled;
            this.DataContext = this;
            _sceneHost = new LumiereMediaPlayer.Controls.LumenPageSceneHost(
                this,
                PageGlassUnderlayHost,
                () => (MainPivot?.SelectedItem as PivotItem)?.Header?.ToString() switch
                {
                    "Library" => LibraryGridView,
                    "Trending" => TrendingGridView,
                    _ => TvShowsGridView
                });
            this.Loaded += (s, e) =>
            {
                LumiereMediaPlayer.Helpers.SpringAnimationHelper.SetupStackedAccordionButtons(new[]
                {
                    VerticalResetButton,
                    VerticalSurpriseButton,
                    VerticalRefreshButton
                }, 50f, 1.08f);
                LumiereMediaPlayer.Helpers.SpringAnimationHelper.SetupStackedAccordionButtons(new[]
                {
                    VerticalTopRatedButton,
                    VerticalFreeButton
                }, 50f, 1.08f);
                UpdateActiveFiltersBadge();
            };
            this.Unloaded += OnUnloaded;
            ViewModel.OnSurpriseMeRequested += OnSurpriseMePicked;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.TvShows.CollectionChanged += OnTvShowsCollectionChanged;
            TrendingHeroCarousel.Loaded += (s, e) => CollapseInternalFlipViewButtons(TrendingHeroCarousel);
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(StreamingTvShowsViewModel.SelectedRegion))
            {
                if (MainPivot?.SelectedItem is PivotItem pi && pi.Header?.ToString() == "Trending")
                {
                    _ = LoadTrendingAsync();
                }
            }
            else if (e.PropertyName is nameof(StreamingTvShowsViewModel.SelectedProvider)
                     or nameof(StreamingTvShowsViewModel.SelectedNetwork)
                     or nameof(StreamingTvShowsViewModel.SelectedGenre)
                     or nameof(StreamingTvShowsViewModel.SelectedAccessType)
                     or nameof(StreamingTvShowsViewModel.SelectedRating)
                     or nameof(StreamingTvShowsViewModel.SelectedSortOrder))
            {
                DispatcherQueue?.TryEnqueue(UpdateActiveFiltersBadge);
            }
        }

        private void UpdateActiveFiltersBadge()
        {
            if (ActiveFiltersBadge == null || ActiveFiltersCountText == null) return;
            int count = 0;
            if (!string.Equals(ViewModel.SelectedProvider, "All Services", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedNetwork, "All Networks", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedGenre, "All Genres", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedAccessType, "All Access Types", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedRating, "All Ratings", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedSortOrder, "Popularity", StringComparison.OrdinalIgnoreCase)) count++;
            ActiveFiltersCountText.Text = count.ToString();
            ActiveFiltersBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnFiltersFlyoutOpening(object sender, object e)
        {
            UpdateActiveFiltersBadge();
            if (FiltersFlyoutPanel != null)
            {
                Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(FiltersFlyoutPanel);
            }
        }

        private void OnTvShowsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (EmptyStatePanel != null)
                {
                    EmptyStatePanel.Visibility = GetDiscoverEmptyState(ViewModel.IsLoading, ViewModel.HasError);
                }
                _sceneHost?.MarkDirty();
            });
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= OnUnloaded;
            _sceneHost?.Detach();
            ViewModel.OnSurpriseMeRequested -= OnSurpriseMePicked;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.TvShows.CollectionChanged -= OnTvShowsCollectionChanged;
            try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _searchSuggestCts = null;
            if (_heroTimer != null)
            {
                _heroTimer.Stop();
                _heroTimer.Tick -= OnHeroTimerTick;
                _heroTimer = null;
            }
            if (TrendingHeroCarousel != null) TrendingHeroCarousel.ItemsSource = null;
            if (TrendingGridView != null) TrendingGridView.ItemsSource = null;
            if (LibraryGridView != null) LibraryGridView.ItemsSource = null;
        }

        private DateTime _lastSurpriseMeTime = DateTime.MinValue;

        private void OnSurpriseMePicked(WatchmodeTitle tvShow)
        {
            if (tvShow == null) return;
            if ((DateTime.UtcNow - _lastSurpriseMeTime).TotalMilliseconds < 500) return;
            _lastSurpriseMeTime = DateTime.UtcNow;

            if (tvShow.TmdbId.HasValue && (tvShow.Id == 0 || tvShow.Id == tvShow.TmdbId.Value))
            {
                Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tvShow.TmdbId.Value}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
            }
            else
            {
                Frame.Navigate(typeof(StreamingDetailsPage), (tvShow.Id, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
            }
        }

        private System.Threading.CancellationTokenSource? _navigationCts;

        protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            ViewModel.IsActiveView = false;
            _sceneHost?.Detach();
            _heroTimer?.Stop();
            try
            {
                ViewModel.CancelLoading();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                _navigationCts?.Cancel();
                _navigationCts?.Dispose();
                _navigationCts = null;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                _searchSuggestCts?.Cancel();
                _searchSuggestCts?.Dispose();
                _searchSuggestCts = null;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        protected override async void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);
                ViewModel.IsActiveView = true;
                _sceneHost?.Attach();

                _navigationCts?.Cancel();
                _navigationCts?.Dispose();
                _navigationCts = new System.Threading.CancellationTokenSource();
                var navToken = _navigationCts.Token;

                // Sweep for any orphaned Apple TV background remnants if previously closed
                _ = Task.Run(() => AppleTvLifecycleService.Instance.CleanupIfOrphaned());

                // Refresh library items in case we are returning from Details Page where they changed
                RefreshLibraryList();

                if (MainPivot?.SelectedIndex == 2)
                {
                    _heroTimer?.Start();
                }

                if (e.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back)
                {
                    await ViewModel.ApplyPendingRegionReloadAsync();
                    // Preserve search results, active filters, and pivot tabs when returning from Details Page
                    if (SearchBox != null && !string.IsNullOrEmpty(ViewModel.ActiveSearchQuery))
                    {
                        SearchBox.Text = ViewModel.ActiveSearchQuery;
                    }
                    return;
                }

                ViewModel.ResetState();

                if (MainPivot != null)
                {
                    MainPivot.SelectedIndex = 0;
                }
                if (SearchBox != null)
                {
                    SearchBox.Text = string.Empty;
                }

                if (navToken.IsCancellationRequested || (!this.IsLoaded && this.Frame == null)) return;

                await ViewModel.InitializeAndLoadAsync();

                if (navToken.IsCancellationRequested || (!this.IsLoaded && this.Frame == null)) return;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Exception in OnNavigatedTo: {ex.Message}");
            }
        }

        private System.Threading.CancellationTokenSource? _searchSuggestCts;

        private async void OnSearchBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            try
            {
                string query = sender?.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(query))
                {
                    try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    _searchSuggestCts = null;
                    if (sender != null) sender.ItemsSource = null;
                    if (!string.IsNullOrWhiteSpace(ViewModel.ActiveSearchQuery))
                    {
                        ViewModel.PerformSearchCommand.Execute(string.Empty);
                    }
                    return;
                }

                if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    _searchSuggestCts = null;

                    if (query.Length >= 3)
                    {
                        var cts = new System.Threading.CancellationTokenSource();
                        _searchSuggestCts = cts;
                        try
                        {
                            await System.Threading.Tasks.Task.Delay(250);
                            if (cts.IsCancellationRequested || sender == null || !this.IsLoaded) return;
                            var suggestions = await ViewModel.WatchmodeSearchSuggestionsAsync(query);
                            if (!cts.IsCancellationRequested && sender.Text == query)
                            {
                                sender.ItemsSource = suggestions;
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[StreamingTvShowsPage] Suggestion error: {ex.Message}");
                        }
                    }
                    else
                    {
                        if (sender != null) sender.ItemsSource = null;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Exception in OnSearchBoxTextChanged: {ex.Message}");
            }
        }

        private void OnInfoBarCloseButtonClick(InfoBar sender, object args)
        {
            ViewModel.HasError = false;
        }

        private void OnSearchBoxSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem != null)
            {
                sender.Text = args.SelectedItem.ToString();
            }
        }

        private void OnSearchBoxQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs? args)
        {
            try
            {
                string? query = args?.ChosenSuggestion != null ? args.ChosenSuggestion.ToString() : (args?.QueryText ?? sender?.Text);
                if (!string.IsNullOrWhiteSpace(query))
                {
                    ViewModel.PerformSearchCommand.Execute(query);
                }
                else
                {
                    ViewModel.PerformSearchCommand.Execute(string.Empty);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingTvShowsPage] OnSearchBoxQuerySubmitted error: {ex.Message}");
            }
        }

        private void RegionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox comboBox && !comboBox.IsDropDownOpen)
            {
                TriggerRegionReload();
            }
        }

        private void RegionComboBox_DropDownClosed(object sender, object e)
        {
            TriggerRegionReload();
        }

        private void TriggerRegionReload()
        {
            if (ViewModel == null) return;
            if (MainPivot?.SelectedItem is PivotItem pi && pi.Header?.ToString() == "Trending")
            {
                _ = LoadTrendingAsync();
            }
        }

        private void OnAiSearchToggleChecked(object sender, RoutedEventArgs e)
        {
            if (AiSearchIcon != null)
                AiSearchIcon.Foreground = LumiereMediaPlayer.Helpers.SpringAnimationHelper.GetAiCheckedIconBrush();
            LumiereMediaPlayer.Helpers.SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, true);
            if (!string.IsNullOrWhiteSpace(SearchBox?.Text))
            {
                OnSearchBoxQuerySubmitted(SearchBox, null!);
            }
            else if (SearchBox != null)
            {
                SearchBox.PlaceholderText = "Describe what to watch (e.g. 'Mystery thriller with unexpected plot twists')...";
                SearchBox.Focus(FocusState.Programmatic);
            }
        }

        private void OnAiSearchToggleUnchecked(object sender, RoutedEventArgs e)
        {
            if (AiSearchIcon != null)
                AiSearchIcon.Foreground = LumiereMediaPlayer.Helpers.SpringAnimationHelper.GetAiUncheckedIconBrush();
            LumiereMediaPlayer.Helpers.SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, false);
            if (SearchBox != null)
            {
                SearchBox.PlaceholderText = "Search TV shows...";
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    OnSearchBoxQuerySubmitted(SearchBox, null!);
                }
            }
        }

        private void OnAiSearchToggleClick(object sender, RoutedEventArgs e)
        {
            if (sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton tb && tb.IsChecked.HasValue)
            {
                ViewModel.IsAiSearchActive = tb.IsChecked.Value;
            }
        }

        private void OnResetFiltersClick(object sender, RoutedEventArgs e)
        {
            if (SearchBox != null)
            {
                SearchBox.Text = string.Empty;
            }
        }

        private DateTime _lastSurpriseMeClick = DateTime.MinValue;

        private void OnSurpriseMeClick(object sender, RoutedEventArgs e)
        {
            if ((DateTime.UtcNow - _lastSurpriseMeClick).TotalMilliseconds < 500) return;
            _lastSurpriseMeClick = DateTime.UtcNow;
            ViewModel.SurpriseMeCommand.Execute(null);
        }

        private void OnRefreshFeedClick(object sender, RoutedEventArgs e)
        {
            ViewModel.RefreshFeedCommand.Execute(null);
        }

        public void OnRefreshClick(object sender, RoutedEventArgs e) => OnRefreshFeedClick(sender, e);

        private void OnQuickFilterTopRatedClick(object sender, RoutedEventArgs e)
        {
            ViewModel.QuickFilterTopRatedCommand.Execute(null);
        }

        public void OnTopRatedClick(object sender, RoutedEventArgs e) => OnQuickFilterTopRatedClick(sender, e);

        private void OnQuickFilterFreeClick(object sender, RoutedEventArgs e)
        {
            ViewModel.QuickFilterFreeCommand.Execute(null);
        }

        public void OnFreeStreamsClick(object sender, RoutedEventArgs e) => OnQuickFilterFreeClick(sender, e);

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            PageContent.Opacity = 1.0;
        }

        private DateTime _lastTvShowClickTime = DateTime.MinValue;

        private void OnTvShowClicked(object sender, ItemClickEventArgs e)
        {
            if ((DateTime.UtcNow - _lastTvShowClickTime).TotalMilliseconds < 500) return;
            _lastTvShowClickTime = DateTime.UtcNow;

            if (e.ClickedItem is WatchmodeTitle tvShow)
            {
                if (tvShow.TmdbId.HasValue && (tvShow.Id == 0 || tvShow.Id == tvShow.TmdbId.Value))
                {
                    Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tvShow.TmdbId.Value}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                }
                else
                {
                    Frame.Navigate(typeof(StreamingDetailsPage), (tvShow.Id, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                }
            }
        }

        private void OnLibraryFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshLibraryList();
        }

        private void RefreshLibraryList()
        {
            if (LibraryGridView == null || LibraryFilterComboBox == null) return;

            var allItems = System.Linq.Enumerable.Where(AppServices.StreamingLibrary.SavedItems, i => i.Type == Services.Streaming.StreamingItemType.TvShow);

            if (LibraryFilterComboBox.SelectedItem is ComboBoxItem selectedItem)
            {
                string category = selectedItem.Content?.ToString() ?? "All";
                if (category != "All")
                {
                    allItems = System.Linq.Enumerable.Where(allItems, i => i.Watchlist == category);
                }
            }

            var list = System.Linq.Enumerable.ToList(allItems);
            LibraryGridView.ItemsSource = list;
            if (LibraryEmptyStatePanel != null)
            {
                LibraryEmptyStatePanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }


        private async void MainPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not Pivot pivot || pivot != MainPivot || e.OriginalSource is ComboBox || e.OriginalSource is ComboBoxItem)
            {
                return;
            }

            try
            {
                var selectedItem = MainPivot.SelectedItem as PivotItem;
                string header = selectedItem?.Header?.ToString() ?? string.Empty;
                if (header == "Library")
                {
                    _heroTimer?.Stop();
                    RefreshLibraryList();
                }
                else if (header == "Trending")
                {
                    _heroTimer?.Start();
                    await LoadTrendingAsync();
                }
                else
                {
                    _heroTimer?.Stop();
                }
                _sceneHost?.MarkDirty();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Exception in MainPivot_SelectionChanged: {ex.Message}");
            }
        }

        private readonly ITmdbService _tmdbService = AppServices.TmdbService;

        private DispatcherTimer? _heroTimer;
        private int _trendingRequestVersion;

        private async System.Threading.Tasks.Task LoadTrendingAsync()
        {
            int requestVersion = ++_trendingRequestVersion;
            if (TrendingLoadingRing != null)
            {
                TrendingLoadingRing.Visibility = Visibility.Visible;
                TrendingLoadingRing.IsActive = true;
            }

            try
            {
                int retries = 0;
                while ((TrendingGridView == null || TrendingHeroCarousel == null) && retries < 20)
                {
                    await System.Threading.Tasks.Task.Delay(50);
                    retries++;
                }
                if (TrendingGridView == null || TrendingHeroCarousel == null) return;
                if (requestVersion != _trendingRequestVersion) return;

                string targetRegion = ViewModel?.SelectedRegion ?? "US";
                var trendingResp = await _tmdbService.GetTrendingPagedAsync("tv", "week", 1, targetRegion);
                if (requestVersion != _trendingRequestVersion) return;
                var finalTvShows = trendingResp?.Results;
                if (finalTvShows == null || finalTvShows.Count == 0)
                {
                    finalTvShows = await _tmdbService.GetStreamablePopularTvShowsAsync(1, targetRegion);
                    if (requestVersion != _trendingRequestVersion) return;
                }
                if (finalTvShows == null || finalTvShows.Count == 0) return;

                var heroItems = finalTvShows.Take(5).ToList();
                var gridItems = finalTvShows.Skip(5).ToList();

                TrendingHeroCarousel.ItemsSource = heroItems;
                TrendingGridView.ItemsSource = gridItems;

                if (_heroTimer == null)
                {
                    _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                    _heroTimer.Tick += OnHeroTimerTick;
                }
                _heroTimer.Start();
                CollapseInternalFlipViewButtons(TrendingHeroCarousel);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadTrendingAsync TV shows error: {ex.Message}");
            }
            finally
            {
                if (TrendingLoadingRing != null && requestVersion == _trendingRequestVersion)
                {
                    TrendingLoadingRing.IsActive = false;
                    TrendingLoadingRing.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void OnHeroTimerTick(object? sender, object e)
        {
            try
            {
                if (TrendingHeroCarousel != null && TrendingHeroCarousel.ItemsSource is System.Collections.IList list && list.Count > 0)
                {
                    TrendingHeroCarousel.SelectedIndex = (TrendingHeroCarousel.SelectedIndex + 1) % list.Count;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void CollapseInternalFlipViewButtons(DependencyObject? parent)
        {
            if (parent == null) return;
            try
            {
                int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
                for (int i = 0; i < count; i++)
                {
                    var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                    if (child is Button btn && (btn.Name == "PreviousButtonHorizontal" || btn.Name == "NextButtonHorizontal" || btn.Name == "PreviousButtonVertical" || btn.Name == "NextButtonVertical"))
                    {
                        btn.Visibility = Visibility.Collapsed;
                        btn.Opacity = 0;
                        btn.Width = 0;
                        btn.Height = 0;
                        btn.MinWidth = 0;
                        btn.MinHeight = 0;
                        btn.MaxWidth = 0;
                        btn.MaxHeight = 0;
                        btn.IsEnabled = false;
                        btn.IsHitTestVisible = false;
                    }
                    else
                    {
                        CollapseInternalFlipViewButtons(child);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void OnCarouselPrevClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (TrendingHeroCarousel?.ItemsSource is System.Collections.IList list && list.Count > 0)
                {
                    int prev = TrendingHeroCarousel.SelectedIndex - 1;
                    if (prev < 0) prev = list.Count - 1;
                    TrendingHeroCarousel.SelectedIndex = prev;
                    _heroTimer?.Stop();
                    _heroTimer?.Start();
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void OnCarouselNextClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (TrendingHeroCarousel?.ItemsSource is System.Collections.IList list && list.Count > 0)
                {
                    int next = (TrendingHeroCarousel.SelectedIndex + 1) % list.Count;
                    TrendingHeroCarousel.SelectedIndex = next;
                    _heroTimer?.Stop();
                    _heroTimer?.Start();
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void OnHeroBannerTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (e.OriginalSource is DependencyObject orig)
            {
                var cur = orig;
                while (cur != null && !ReferenceEquals(cur, sender))
                {
                    if (cur is Button) return; // Handled by View Details or Play Trailer button
                    cur = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(cur);
                }
            }
            if (sender is FrameworkElement fe && fe.DataContext is TmdbMedia tmdbItem)
            {
                Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tmdbItem.Id}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
            }
        }

        private void OnHeroViewDetailsClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is TmdbMedia tmdbItem)
            {
                Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tmdbItem.Id}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
            }
        }

        private async void OnHeroPlayTrailerClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is TmdbMedia tmdbItem)
                {
                    string title = !string.IsNullOrEmpty(tmdbItem.DisplayTitle) ? tmdbItem.DisplayTitle : "TV Show";
                    string query = $"{title} {tmdbItem.DisplayYear} tv trailer".Trim();
                    await NavigateToTrailerAsync(tmdbItem.Id, query);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingTvShowsPage] OnHeroPlayTrailerClick error: {ex.Message}");
            }
        }

        private void OnContextViewDetailsClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                if (fe.DataContext is WatchmodeTitle wm)
                {
                    if (wm.TmdbId.HasValue && (wm.Id == 0 || wm.Id == wm.TmdbId.Value))
                    {
                        Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{wm.TmdbId.Value}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                    }
                    else
                    {
                        Frame.Navigate(typeof(StreamingDetailsPage), (wm.Id, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                    }
                }
                else if (fe.DataContext is TmdbMedia tm)
                    Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tm.Id}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                else if (fe.DataContext is SavedStreamingItem saved)
                {
                    if (saved.Id.StartsWith("tmdb_"))
                        Frame.Navigate(typeof(StreamingDetailsPage), (saved.Id, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                    else if (int.TryParse(saved.Id, out int wid))
                        Frame.Navigate(typeof(StreamingDetailsPage), (wid, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                }
            }
        }

        private void OnContextAddWatchlistClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                if (fe.DataContext is WatchmodeTitle wm)
                {
                    string id = (wm.TmdbId.HasValue && (wm.Id == 0 || wm.Id == wm.TmdbId.Value))
                        ? $"tmdb_tv-{wm.TmdbId.Value}"
                        : wm.Id.ToString();
                    string subtitle = wm.Year.HasValue ? $"({wm.Year.Value})" : "";
                    AppServices.StreamingLibrary.AddItem(new SavedStreamingItem { Id = id, Title = wm.Title ?? "", Subtitle = subtitle, PosterUrl = wm.PosterUrl, Type = Services.Streaming.StreamingItemType.TvShow, Watchlist = "Watchlist" });
                }
                else if (fe.DataContext is TmdbMedia tm)
                {
                    string subtitle = !string.IsNullOrEmpty(tm.DisplayYear) ? $"({tm.DisplayYear})" : "";
                    AppServices.StreamingLibrary.AddItem(new SavedStreamingItem { Id = $"tmdb_tv-{tm.Id}", Title = tm.DisplayTitle ?? "", Subtitle = subtitle, PosterUrl = tm.PosterUrl, Type = Services.Streaming.StreamingItemType.TvShow, Watchlist = "Watchlist" });
                }
            }
        }

        private async void OnContextPlayTrailerClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe)
                {
                    int tmdbId = 0;
                    string? knownTrailer = null;
                    string title = "";
                    if (fe.DataContext is WatchmodeTitle wm)
                    {
                        tmdbId = wm.TmdbId ?? 0;
                        knownTrailer = wm.Details?.Trailer;
                        string yr = wm.Year.HasValue ? wm.Year.Value.ToString() : "";
                        title = $"{wm.Title} {yr} tv trailer".Trim();
                    }
                    else if (fe.DataContext is TmdbMedia tm)
                    {
                        tmdbId = tm.Id;
                        title = $"{tm.DisplayTitle} {tm.DisplayYear} tv trailer".Trim();
                    }

                    await NavigateToTrailerAsync(tmdbId, title, knownTrailer);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingTvShowsPage] OnContextPlayTrailerClick error: {ex.Message}");
            }
        }

        private async Task NavigateToTrailerAsync(int tmdbId, string fallbackQuery, string? knownTrailerUrl = null)
        {
            string? url = await LumiereMediaPlayer.Helpers.StreamingRouter.ResolveTrailerOrSearchUrlAsync(
                _tmdbService,
                tmdbId,
                "tv",
                fallbackQuery,
                knownTrailerUrl);

            if (!string.IsNullOrWhiteSpace(url) && this.IsLoaded && this.Frame != null)
            {
                Frame.Navigate(typeof(StreamingYouTubePage), url);
            }
        }

        private void OnContextRemoveFromLibraryClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is SavedStreamingItem saved)
            {
                AppServices.StreamingLibrary.RemoveItem(saved.Id, Services.Streaming.StreamingItemType.TvShow);
                RefreshLibraryList();
            }
        }

        private void OnTrendingItemClick(object sender, ItemClickEventArgs e)
        {
            if ((DateTime.UtcNow - _lastTvShowClickTime).TotalMilliseconds < 500) return;
            _lastTvShowClickTime = DateTime.UtcNow;

            if (e.ClickedItem is TmdbMedia tmdbItem)
            {
                Frame.Navigate(typeof(StreamingDetailsPage), ($"tmdb_tv-{tmdbItem.Id}", ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
            }
        }

        private void LibraryGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if ((DateTime.UtcNow - _lastTvShowClickTime).TotalMilliseconds < 500) return;
            _lastTvShowClickTime = DateTime.UtcNow;

            if (e.ClickedItem is SavedStreamingItem item)
            {
                if (item.Id.StartsWith("tmdb_"))
                {
                    Frame.Navigate(typeof(StreamingDetailsPage), (item.Id, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                }
                else if (int.TryParse(item.Id, out int watchmodeId))
                {
                    Frame.Navigate(typeof(StreamingDetailsPage), (watchmodeId, ViewModel.SelectedRegion), Helpers.ThemeHelper.GetDetailNavigationTransition());
                }
            }
        }
        private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (sender is Border border)
            {
                try
                {
                    if (!Helpers.ThemeHelper.IsAnimationEnabled)
                    {
                        if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var disabledAnimAccent))
                        {
                            border.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)disabledAnimAccent;
                        }
                        return;
                    }

                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                    if (visual == null) return;
                    var compositor = visual.Compositor;
                    if (compositor == null) return;

                    if (border.Tag is not CardShadowHolder holder)
                    {
                        try
                        {
                            var shadowVisual = compositor.CreateSpriteVisual();
                            var shadow = compositor.CreateDropShadow();
                            shadow.BlurRadius = 32f;
                            shadow.Color = Windows.UI.Color.FromArgb(255, 0, 0, 0);
                            shadow.Opacity = 0.0f;
                            shadow.Offset = new System.Numerics.Vector3(0, 4, 0);

                            shadowVisual.Shadow = shadow;

                            var bindSizeAnimation = compositor.CreateExpressionAnimation("visual.Size");
                            bindSizeAnimation.SetReferenceParameter("visual", visual);
                            shadowVisual.StartAnimation("Size", bindSizeAnimation);

                            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(border, shadowVisual);

                            holder = new CardShadowHolder(shadowVisual, shadow, bindSizeAnimation);
                            border.Tag = holder;
                            border.Unloaded += Card_Unloaded;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }

                    var dropShadow = (border.Tag as CardShadowHolder)?.Shadow;
                    if (dropShadow != null)
                    {
                        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                        opacityAnim.InsertKeyFrame(1.0f, 0.55f);
                        opacityAnim.Duration = TimeSpan.FromMilliseconds(250);
                        dropShadow.StartAnimation("Opacity", opacityAnim);

                        var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
                        offsetAnim.InsertKeyFrame(1.0f, new System.Numerics.Vector3(0, 8, 16));
                        offsetAnim.Duration = TimeSpan.FromMilliseconds(250);
                        dropShadow.StartAnimation("Offset", offsetAnim);
                    }

                    var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                    scaleAnim.InsertKeyFrame(1f, new System.Numerics.Vector3(1.05f, 1.05f, 1.0f), compositor.CreateCubicBezierEasingFunction(
                        new System.Numerics.Vector2(0.0f, 0.0f), new System.Numerics.Vector2(0.0f, 1.0f)));
                    scaleAnim.Duration = TimeSpan.FromMilliseconds(167);

                    visual.CenterPoint = new System.Numerics.Vector3((float)border.RenderSize.Width / 2, (float)border.RenderSize.Height / 2, 0);
                    visual.StartAnimation("Scale", scaleAnim);

                    if (Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accentBrush))
                    {
                        border.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)accentBrush;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        private void Card_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (sender is Border border)
            {
                try
                {
                    if (!Helpers.ThemeHelper.IsAnimationEnabled)
                    {
                        if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var disabledAnimDefault))
                        {
                            border.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)disabledAnimDefault;
                        }
                        return;
                    }

                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                    if (visual == null) return;
                    var compositor = visual.Compositor;
                    if (compositor == null) return;

                    var exitEase = compositor.CreateCubicBezierEasingFunction(
                        new System.Numerics.Vector2(1.0f, 0.0f), new System.Numerics.Vector2(1.0f, 1.0f));

                    var dropShadow = (border.Tag as CardShadowHolder)?.Shadow;
                    if (dropShadow != null)
                    {
                        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                        opacityAnim.InsertKeyFrame(1.0f, 0.0f, exitEase);
                        opacityAnim.Duration = TimeSpan.FromMilliseconds(83);
                        dropShadow.StartAnimation("Opacity", opacityAnim);

                        var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
                        offsetAnim.InsertKeyFrame(1.0f, new System.Numerics.Vector3(0, 8, 12), exitEase);
                        offsetAnim.Duration = TimeSpan.FromMilliseconds(83);
                        dropShadow.StartAnimation("Offset", offsetAnim);
                    }

                    var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                    scaleAnim.InsertKeyFrame(1f, new System.Numerics.Vector3(1.0f, 1.0f, 1.0f), exitEase);
                    scaleAnim.Duration = TimeSpan.FromMilliseconds(83);

                    visual.CenterPoint = new System.Numerics.Vector3((float)border.RenderSize.Width / 2, (float)border.RenderSize.Height / 2, 0);
                    visual.StartAnimation("Scale", scaleAnim);

                    if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var defaultBrush))
                    {
                        border.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)defaultBrush;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        private void Card_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is Border border)
            {
                border.Unloaded -= Card_Unloaded;
                // Reset composition state to prevent recycled cards appearing in hover state
                try
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                    if (visual != null)
                    {
                        visual.Scale = new System.Numerics.Vector3(1f, 1f, 1f);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                try
                {
                    Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(border, null);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                border.Tag = null;
            }
        }

        private sealed class CardShadowHolder
        {
            public Microsoft.UI.Composition.SpriteVisual ShadowVisual { get; }
            public Microsoft.UI.Composition.DropShadow Shadow { get; }
            public Microsoft.UI.Composition.ExpressionAnimation? BindSizeAnimation { get; }

            public CardShadowHolder(
                Microsoft.UI.Composition.SpriteVisual shadowVisual,
                Microsoft.UI.Composition.DropShadow shadow,
                Microsoft.UI.Composition.ExpressionAnimation? bindSizeAnimation = null)
            {
                ShadowVisual = shadowVisual;
                Shadow = shadow;
                BindSizeAnimation = bindSizeAnimation;
            }
        }
    }
}
