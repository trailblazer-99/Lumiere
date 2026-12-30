using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingMusicPage : Page
    {
        public StreamingMusicViewModel ViewModel { get; } = AppServices.StreamingMusicViewModel;
        private LumiereMediaPlayer.Controls.LumenPageSceneHost? _sceneHost;

        private CancellationTokenSource? _searchSuggestCts;
        private CancellationTokenSource? _navigationCts;
        private DispatcherTimer? _heroTimer;
        private DateTime _lastNavClickTime = DateTime.MinValue;

        public Visibility GetDiscoverEmptyState(bool isLoading, bool hasError) =>
            (ViewModel.Tracks != null && ViewModel.Tracks.Count == 0 && !isLoading && !hasError) ? Visibility.Visible : Visibility.Collapsed;

        public StreamingMusicPage()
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
                    _ => MusicGridView
                });
            this.Unloaded += OnUnloaded;
            this.Loaded += OnControlLoadedSetup;
            ViewModel.Tracks.CollectionChanged += OnTracksCollectionChanged;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.OnSurpriseMeRequested += OnSurpriseMePicked;
            if (TrendingHeroCarousel != null)
            {
                TrendingHeroCarousel.Loaded += (_, _) => CollapseInternalFlipViewButtons(TrendingHeroCarousel);
            }
        }

        private void OnControlLoadedSetup(object sender, RoutedEventArgs e)
        {
            SpringAnimationHelper.SetupStackedAccordionButtons(new[]
            {
                VerticalResetButton,
                VerticalSurpriseButton,
                VerticalRefreshButton
            }, 50f, 1.08f);

            SpringAnimationHelper.SetupStackedAccordionButtons(new[]
            {
                VerticalTopChartsButton,
                VerticalNewReleasesButton,
                VerticalPlaylistsButton,
                VerticalMusicVideosButton
            }, 50f, 1.08f);

            UpdateQuickFilterHighlights();
            UpdateActiveFiltersBadge();
            ComboBoxHelper.ApplyBackdropToVisualTree(this);
        }

        private void OnTracksCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateEmptyStateVisibility();
                _sceneHost?.MarkDirty();
            });
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ViewModel.IsLoading) or nameof(ViewModel.HasError))
            {
                DispatcherQueue?.TryEnqueue(UpdateEmptyStateVisibility);
            }
            else if (e.PropertyName is nameof(ViewModel.ActiveQuickFilter))
            {
                DispatcherQueue?.TryEnqueue(UpdateQuickFilterHighlights);
            }
            else if (e.PropertyName == nameof(ViewModel.SelectedRegion))
            {
                DispatcherQueue?.TryEnqueue(UpdateTrendingCaption);
            }
            else if (e.PropertyName is nameof(ViewModel.SearchFilter)
                     or nameof(ViewModel.SelectedGenre)
                     or nameof(ViewModel.SelectedSortOrder))
            {
                DispatcherQueue?.TryEnqueue(UpdateActiveFiltersBadge);
            }
        }

        private void UpdateActiveFiltersBadge()
        {
            if (ActiveFiltersBadge == null || ActiveFiltersCountText == null) return;
            int count = 0;
            if (!string.Equals(ViewModel.SearchFilter, "Songs", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedGenre, "All Genres", StringComparison.OrdinalIgnoreCase)) count++;
            if (!string.Equals(ViewModel.SelectedSortOrder, "Popularity", StringComparison.OrdinalIgnoreCase)) count++;
            ActiveFiltersCountText.Text = count.ToString();
            ActiveFiltersBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnFiltersFlyoutOpening(object sender, object e)
        {
            UpdateActiveFiltersBadge();
            if (FiltersFlyoutPanel != null)
            {
                ComboBoxHelper.ApplyBackdropToVisualTree(FiltersFlyoutPanel);
            }
        }

        private void UpdateTrendingCaption()
        {
            if (TrendingHeaderCaption == null) return;
            string regionName = ViewModel.RegionOptions.FirstOrDefault(r => string.Equals(r.Code, ViewModel.SelectedRegion, StringComparison.OrdinalIgnoreCase))?.Name
                ?? ViewModel.SelectedRegion;
            TrendingHeaderCaption.Text = $"Trending songs and top albums in {regionName}.";
        }

        private void UpdateQuickFilterHighlights()
        {
            static void ApplyButtonAccent(Button? btn, bool active)
            {
                if (btn == null) return;
                btn.BorderBrush = active
                    ? ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                    : null;
                btn.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            }

            string qf = ViewModel.ActiveQuickFilter ?? "TopCharts";
            ApplyButtonAccent(VerticalTopChartsButton, qf == "TopCharts");
            ApplyButtonAccent(VerticalNewReleasesButton, qf == "NewReleases");
            ApplyButtonAccent(VerticalPlaylistsButton, qf == "Playlists");
            ApplyButtonAccent(VerticalMusicVideosButton, qf == "MusicVideos");
        }

        private void UpdateEmptyStateVisibility()
        {
            if (EmptyStatePanel != null)
            {
                EmptyStatePanel.Visibility = GetDiscoverEmptyState(ViewModel.IsLoading, ViewModel.HasError);
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= OnUnloaded;
            this.Loaded -= OnControlLoadedSetup;
            ViewModel.Tracks.CollectionChanged -= OnTracksCollectionChanged;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.OnSurpriseMeRequested -= OnSurpriseMePicked;
            try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _searchSuggestCts = null;
            try { _navigationCts?.Cancel(); _navigationCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _navigationCts = null;

            if (_heroTimer != null)
            {
                _heroTimer.Stop();
                _heroTimer.Tick -= OnHeroTimerTick;
                _heroTimer = null;
            }
            if (TrendingHeroCarousel != null) TrendingHeroCarousel.ItemsSource = null;
            if (TrendingGridView != null) TrendingGridView.ItemsSource = null;
            if (MusicGridView != null) MusicGridView.ItemsSource = null;
            if (LibraryGridView != null) LibraryGridView.ItemsSource = null;
            _sceneHost?.Detach();
        }

        protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            ViewModel.IsActiveView = false;
            _sceneHost?.Detach();
            _heroTimer?.Stop();
            try { ViewModel.CancelLoading(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try { _navigationCts?.Cancel(); _navigationCts?.Dispose(); _navigationCts = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); _searchSuggestCts = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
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
                _navigationCts = new CancellationTokenSource();
                var navToken = _navigationCts.Token;

                RefreshLibraryItems();
                UpdateTrendingCaption();

                if (MainPivot?.SelectedIndex == 2)
                {
                    StartHeroTimer();
                }

                if (e.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back)
                {
                    await ViewModel.ApplyPendingRegionReloadAsync();
                    return;
                }

                ViewModel.ResetState();
                if (MainPivot != null) MainPivot.SelectedIndex = 0;
                if (SearchBox != null) SearchBox.Text = string.Empty;

                if (navToken.IsCancellationRequested || (!this.IsLoaded && this.Frame == null)) return;

                await ViewModel.InitializeAndLoadAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage.OnNavigatedTo] error: {ex.Message}");
            }
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            PageContent.Opacity = 1.0;
        }

        // ── SEARCH & TOOLBAR ────────────────────────────────────────────────────────────────────

        private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            try
            {
                if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    try { _searchSuggestCts?.Cancel(); _searchSuggestCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    string query = sender.Text ?? string.Empty;
                    ViewModel.SearchQuery = query;
                    if (string.IsNullOrWhiteSpace(query))
                    {
                        sender.ItemsSource = null;
                        if (!string.IsNullOrWhiteSpace(ViewModel.ActiveSearchQuery))
                        {
                            _ = ViewModel.PerformSearchCommand.ExecuteAsync(string.Empty);
                        }
                    }
                    else if (query.Length >= 3)
                    {
                        var cts = new CancellationTokenSource();
                        _searchSuggestCts = cts;
                        try
                        {
                            await Task.Delay(250, cts.Token);
                            if (cts.IsCancellationRequested || sender.Text != query) return;
                            var suggestions = await ViewModel.GetSearchSuggestionsAsync(query, cts.Token);
                            if (!cts.IsCancellationRequested && sender.Text == query)
                            {
                                sender.ItemsSource = suggestions;
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception) { }
                    }
                    else
                    {
                        sender.ItemsSource = null;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage] OnSearchTextChanged error: {ex.Message}");
            }
        }

        private void OnSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem != null)
            {
                string text = args.SelectedItem.ToString() ?? string.Empty;
                sender.Text = text;
                ViewModel.SearchQuery = text;
                ViewModel.PerformSearchCommand.Execute(text);
            }
        }

        private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs? args)
        {
            string? query = args?.ChosenSuggestion != null ? args.ChosenSuggestion.ToString() : (args?.QueryText ?? sender?.Text);
            if (!string.IsNullOrWhiteSpace(query))
            {
                ViewModel.SearchQuery = query;
                ViewModel.PerformSearchCommand.Execute(query);
            }
            else
            {
                ViewModel.PerformSearchCommand.Execute(string.Empty);
            }
        }

        private void OnResetFiltersClick(object sender, RoutedEventArgs e)
        {
            if (SearchBox != null) SearchBox.Text = string.Empty;
        }

        private void OnAiSearchToggleChecked(object sender, RoutedEventArgs e)
        {
            if (AiSearchIcon != null)
                AiSearchIcon.Foreground = SpringAnimationHelper.GetAiCheckedIconBrush();
            SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, true);
            if (SearchBox != null)
            {
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    ViewModel.PerformSearchCommand.Execute(SearchBox.Text);
                }
                else
                {
                    SearchBox.PlaceholderText = "Describe mood or genre (e.g. 'late night synth drive')...";
                    SearchBox.Focus(FocusState.Programmatic);
                }
            }
        }

        private void OnAiSearchToggleUnchecked(object sender, RoutedEventArgs e)
        {
            if (AiSearchIcon != null)
                AiSearchIcon.Foreground = SpringAnimationHelper.GetAiUncheckedIconBrush();
            SpringAnimationHelper.AnimateAiToggle(AiSearchToggle, AiSearchIcon, false);
            if (SearchBox != null)
            {
                SearchBox.PlaceholderText = "Search artists, songs, playlists...";
                if (!string.IsNullOrWhiteSpace(SearchBox.Text))
                {
                    ViewModel.PerformSearchCommand.Execute(SearchBox.Text);
                }
            }
        }

        // ── NAVIGATION TO FULL STREAMING MUSIC DETAILS PAGE (OPTION 1) ─────────────────────────

        private void OnSurpriseMePicked(MusicApiTrack track)
        {
            if (track == null) return;
            NavigateToMusicDetails(track, isFromLibrary: false);
        }

        private void OnTrackClicked(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MusicApiTrack track)
            {
                NavigateToMusicDetails(track, isFromLibrary: false);
            }
        }

        private void OnTrendingItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MusicApiTrack track)
            {
                NavigateToMusicDetails(track, isFromLibrary: false);
            }
        }

        private void LibraryGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is SavedStreamingItem item)
            {
                NavigateToMusicDetails(item.ToMusicApiTrack(), isFromLibrary: true);
            }
        }

        private void OnHeroViewDetailsClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack track)
            {
                NavigateToMusicDetails(track, isFromLibrary: false);
            }
        }

        private void NavigateToMusicDetails(MusicApiTrack track, bool isFromLibrary)
        {
            if (track == null) return;
            if ((DateTime.UtcNow - _lastNavClickTime).TotalMilliseconds < 450) return;
            _lastNavClickTime = DateTime.UtcNow;

            Frame?.Navigate(
                typeof(StreamingMusicDetailsPage),
                new MusicNavigationRequest
                {
                    Track = track,
                    Region = ViewModel.SelectedRegion,
                    IsFromLibrary = isFromLibrary
                },
                Helpers.ThemeHelper.GetDetailNavigationTransition());
        }

        // ── TRENDING CAROUSEL ──────────────────────────────────────────────────────────────────

        private void StartHeroTimer()
        {
            if (_heroTimer == null)
            {
                _heroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _heroTimer.Tick += OnHeroTimerTick;
            }
            _heroTimer.Start();
        }

        private void OnHeroTimerTick(object? sender, object e)
        {
            try
            {
                if (TrendingHeroCarousel != null && ViewModel.HeroTrendingTracks.Count > 0)
                {
                    TrendingHeroCarousel.SelectedIndex = (TrendingHeroCarousel.SelectedIndex + 1) % ViewModel.HeroTrendingTracks.Count;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private void OnCarouselPrevClick(object sender, RoutedEventArgs e)
        {
            if (TrendingHeroCarousel == null || ViewModel.HeroTrendingTracks.Count == 0) return;
            int count = ViewModel.HeroTrendingTracks.Count;
            TrendingHeroCarousel.SelectedIndex = (TrendingHeroCarousel.SelectedIndex - 1 + count) % count;
            _heroTimer?.Stop();
            _heroTimer?.Start();
        }

        private void OnCarouselNextClick(object sender, RoutedEventArgs e)
        {
            if (TrendingHeroCarousel == null || ViewModel.HeroTrendingTracks.Count == 0) return;
            int count = ViewModel.HeroTrendingTracks.Count;
            TrendingHeroCarousel.SelectedIndex = (TrendingHeroCarousel.SelectedIndex + 1) % count;
            _heroTimer?.Stop();
            _heroTimer?.Start();
        }

        private void CollapseInternalFlipViewButtons(DependencyObject? parent)
        {
            if (parent == null) return;
            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is Button btn && (btn.Name == "PreviousButtonHorizontal" || btn.Name == "NextButtonHorizontal"))
                {
                    btn.Visibility = Visibility.Collapsed;
                    btn.IsHitTestVisible = false;
                    btn.Opacity = 0;
                    btn.Width = 0;
                    btn.Height = 0;
                }
                CollapseInternalFlipViewButtons(child);
            }
        }

        private void OnHeroWatchVideoClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack track)
            {
                OpenTrackVideoOrSearch(track);
            }
        }

        // ── CARD HOVER ANIMATIONS & PLAYBACK HELPERS ───────────────────────────────────────────

        private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (sender is Border border)
            {
                try
                {
                    if (!Helpers.ThemeHelper.IsAnimationEnabled)
                    {
                        if (border.Child is Grid noAnimGrid)
                        {
                            var hoverOverlay = noAnimGrid.Children.OfType<Border>().FirstOrDefault(b => b.Name == "HoverOverlay");
                            if (hoverOverlay != null)
                            {
                                hoverOverlay.IsHitTestVisible = true;
                                hoverOverlay.Opacity = 1.0;
                            }
                        }
                        if (ThemeResourceHelper.TryGetThemeBrush("AccentFillColorDefaultBrush", out var noAnimAccent))
                        {
                            border.BorderBrush = noAnimAccent;
                        }
                        return;
                    }

                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                    if (visual == null) return;
                    var compositor = visual.Compositor;
                    if (compositor == null) return;

                    if (border.Tag is not CardShadowHolder)
                    {
                        var shadowVisual = compositor.CreateSpriteVisual();
                        var shadow = compositor.CreateDropShadow();
                        shadow.BlurRadius = 24f;
                        shadow.Color = Windows.UI.Color.FromArgb(255, 0, 0, 0);
                        shadow.Opacity = 0.0f;
                        shadow.Offset = new System.Numerics.Vector3(0, 4, 0);
                        shadowVisual.Shadow = shadow;
                        shadowVisual.Size = new System.Numerics.Vector2((float)border.ActualWidth, (float)border.ActualHeight);

                        if (visual.Parent is Microsoft.UI.Composition.ContainerVisual container)
                        {
                            container.Children.InsertAtBottom(shadowVisual);
                        }
                        border.Tag = new CardShadowHolder(shadowVisual, shadow);
                        border.Unloaded += Card_Unloaded;
                    }

                    var dropShadow = (border.Tag as CardShadowHolder)?.Shadow;
                    if (dropShadow != null)
                    {
                        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                        opacityAnim.InsertKeyFrame(1.0f, 0.45f);
                        opacityAnim.Duration = TimeSpan.FromMilliseconds(200);
                        dropShadow.StartAnimation("Opacity", opacityAnim);
                    }

                    var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                    scaleAnim.InsertKeyFrame(1f, new System.Numerics.Vector3(1.04f, 1.04f, 1.0f));
                    scaleAnim.Duration = TimeSpan.FromMilliseconds(167);
                    visual.CenterPoint = new System.Numerics.Vector3((float)border.RenderSize.Width / 2, (float)border.RenderSize.Height / 2, 0);
                    visual.StartAnimation("Scale", scaleAnim);

                    if (border.Child is Grid grid)
                    {
                        var hoverOverlay = grid.Children.OfType<Border>().FirstOrDefault(b => b.Name == "HoverOverlay");
                        if (hoverOverlay != null)
                        {
                            hoverOverlay.IsHitTestVisible = true;
                            var overlayVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(hoverOverlay);
                            var overlayAnim = compositor.CreateScalarKeyFrameAnimation();
                            overlayAnim.InsertKeyFrame(1.0f, 1.0f);
                            overlayAnim.Duration = TimeSpan.FromMilliseconds(150);
                            overlayVisual.StartAnimation("Opacity", overlayAnim);
                        }
                    }

                    if (ThemeResourceHelper.TryGetThemeBrush("AccentFillColorDefaultBrush", out var accentBrush))
                    {
                        border.BorderBrush = accentBrush;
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
                        if (border.Child is Grid noAnimGrid)
                        {
                            var hoverOverlay = noAnimGrid.Children.OfType<Border>().FirstOrDefault(b => b.Name == "HoverOverlay");
                            if (hoverOverlay != null)
                            {
                                hoverOverlay.Opacity = 0.0;
                                hoverOverlay.IsHitTestVisible = false;
                            }
                        }
                        if (ThemeResourceHelper.TryGetThemeBrush("CardStrokeColorDefaultBrush", out var noAnimDefault))
                        {
                            border.BorderBrush = noAnimDefault;
                        }
                        return;
                    }

                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                    if (visual == null) return;
                    var compositor = visual.Compositor;
                    if (compositor == null) return;

                    var dropShadow = (border.Tag as CardShadowHolder)?.Shadow;
                    if (dropShadow != null)
                    {
                        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
                        opacityAnim.InsertKeyFrame(1.0f, 0.0f);
                        opacityAnim.Duration = TimeSpan.FromMilliseconds(83);
                        dropShadow.StartAnimation("Opacity", opacityAnim);
                    }

                    var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
                    scaleAnim.InsertKeyFrame(1f, new System.Numerics.Vector3(1.0f, 1.0f, 1.0f));
                    scaleAnim.Duration = TimeSpan.FromMilliseconds(83);
                    visual.CenterPoint = new System.Numerics.Vector3((float)border.RenderSize.Width / 2, (float)border.RenderSize.Height / 2, 0);
                    visual.StartAnimation("Scale", scaleAnim);

                    if (border.Child is Grid grid)
                    {
                        var hoverOverlay = grid.Children.OfType<Border>().FirstOrDefault(b => b.Name == "HoverOverlay");
                        if (hoverOverlay != null)
                        {
                            hoverOverlay.IsHitTestVisible = false;
                            var overlayVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(hoverOverlay);
                            var overlayAnim = compositor.CreateScalarKeyFrameAnimation();
                            overlayAnim.InsertKeyFrame(1.0f, 0.0f);
                            overlayAnim.Duration = TimeSpan.FromMilliseconds(83);
                            overlayVisual.StartAnimation("Opacity", overlayAnim);
                        }
                    }

                    if (ThemeResourceHelper.TryGetThemeBrush("CardStrokeColorDefaultBrush", out var defaultBrush))
                    {
                        border.BorderBrush = defaultBrush;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        private static Models.MediaItem BuildPreviewMediaItem(MusicApiTrack track) => new()
        {
            Id = !string.IsNullOrEmpty(track.Id) ? track.Id : Guid.NewGuid().ToString(),
            Title = track.Name,
            Artist = track.DisplayArtist,
            Album = track.Album,
            PosterUrl = track.HighResArtworkUrl,
            SourcePath = track.PreviewUrl,
            Kind = Models.MediaKind.Audio,
            Duration = TimeSpan.FromMilliseconds(track.DurationMs is > 0 ? track.DurationMs.Value : 30000)
        };

        private void PlayPreviewTrack(MusicApiTrack track)
        {
            if (!track.HasPreview) return;
            AppServices.PlaybackViewModel.PlayTrack(BuildPreviewMediaItem(track));
        }

        private void OpenTrackVideoOrSearch(MusicApiTrack track)
        {
            if (track.HasMusicVideoPreview)
            {
                var videoItem = new Models.MediaItem
                {
                    Id = !string.IsNullOrEmpty(track.Id) ? $"mv_{track.Id}" : Guid.NewGuid().ToString(),
                    Title = $"{track.Name} (30s Preview - courtesy of iTunes)",
                    Artist = track.DisplayArtist,
                    Album = track.Album,
                    PosterUrl = track.HighResArtworkUrl,
                    SourcePath = track.MusicVideoPreviewUrl,
                    Kind = Models.MediaKind.Video,
                    Duration = TimeSpan.FromSeconds(30)
                };
                AppServices.PlaybackViewModel.PlayTrack(videoItem);
                if (App.MainWindowInstance != null) App.MainWindowInstance.NavigateTo(typeof(VideoPage));
                else Frame?.Navigate(typeof(VideoPage));
                return;
            }

            string q = string.IsNullOrWhiteSpace(track.DisplayArtist)
                ? $"{track.Name} official music video"
                : $"{track.Name} {track.DisplayArtist} official music video";
            Frame?.Navigate(typeof(StreamingYouTubePage), $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(q)}");
        }

        private async Task PlayTrackAsync(MusicApiTrack track)
        {
            try
            {
                if (track.HasPreview)
                {
                    PlayPreviewTrack(track);
                    return;
                }
                if (track.HasMusicVideoPreview)
                {
                    OpenTrackVideoOrSearch(track);
                    return;
                }
                NavigateToMusicDetails(track, isFromLibrary: false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage] PlayTrackAsync error: {ex.Message}");
            }
        }

        private void EnqueueMusicTrack(MusicApiTrack track)
        {
            try
            {
                if (!track.HasPreview) return;
                AppServices.PlaybackViewModel.Enqueue(BuildPreviewMediaItem(track));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage] EnqueueMusicTrack error: {ex.Message}");
            }
        }

        private static MusicApiTrack? ExtractTrackFromSender(object sender, out bool isFromLibrary)
        {
            isFromLibrary = false;
            if (sender is FrameworkElement fe)
            {
                if (fe.Tag is MusicApiTrack tagTrack) return tagTrack;
                if (fe.DataContext is MusicApiTrack dcTrack) return dcTrack;
                if (fe.Tag is SavedStreamingItem tagSaved)
                {
                    isFromLibrary = true;
                    return tagSaved.ToMusicApiTrack();
                }
                if (fe.DataContext is SavedStreamingItem dcSaved)
                {
                    isFromLibrary = true;
                    return dcSaved.ToMusicApiTrack();
                }
            }
            return null;
        }

        private async void OnCardPlayButtonClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var track = ExtractTrackFromSender(sender, out _);
                if (track != null) await PlayTrackAsync(track);
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnCardPlayButtonClick error: {ex.Message}");
            }
        }

        private void OnCardQueueButtonClick(object sender, RoutedEventArgs e)
        {
            var track = ExtractTrackFromSender(sender, out _);
            if (track != null) EnqueueMusicTrack(track);
        }

        private void OnCardRemoveLibraryButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                string? id = (fe.Tag as SavedStreamingItem)?.Id ?? (fe.DataContext as SavedStreamingItem)?.Id;
                if (!string.IsNullOrEmpty(id))
                {
                    AppServices.StreamingLibrary.RemoveItem(id, StreamingItemType.Music);
                    RefreshLibraryItems();
                }
            }
        }

        private async Task HandleCardPlatformClickAsync(object sender, string platformName, Func<MusicApiTrack, string?> resolveUrl)
        {
            var track = ExtractTrackFromSender(sender, out _);
            if (track != null) await LaunchMusicServiceLinkAsync(platformName, resolveUrl(track), track);
        }

        private async void OnCardSpotifyClick(object sender, RoutedEventArgs e)
        {
            try { await HandleCardPlatformClickAsync(sender, "Spotify", t => t.ExternalUrls?.Spotify); }
            catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnCardSpotifyClick error: {ex.Message}"); }
        }

        private async void OnCardAppleMusicClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await HandleCardPlatformClickAsync(sender, "Apple Music", t =>
                    !string.IsNullOrEmpty(t.ExternalUrls?.AppleMusic)
                        ? t.ExternalUrls.AppleMusic
                        : $"https://music.apple.com/{ViewModel.SelectedRegion.ToLowerInvariant()}/search?term={Uri.EscapeDataString(t.Name + " " + t.DisplayArtist)}");
            }
            catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnCardAppleMusicClick error: {ex.Message}"); }
        }

        private async void OnCardYouTubeMusicClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await HandleCardPlatformClickAsync(sender, "YouTube Music", t =>
                    !string.IsNullOrEmpty(t.ExternalUrls?.YouTubeMusic)
                        ? t.ExternalUrls.YouTubeMusic
                        : $"https://music.youtube.com/search?q={Uri.EscapeDataString(t.Name + " " + t.DisplayArtist)}");
            }
            catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnCardYouTubeMusicClick error: {ex.Message}"); }
        }

        private async void OnCardDeezerClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await HandleCardPlatformClickAsync(sender, "Deezer", t =>
                    !string.IsNullOrEmpty(t.ExternalUrls?.Deezer)
                        ? t.ExternalUrls.Deezer
                        : $"https://www.deezer.com/search/{Uri.EscapeDataString(t.Name + " " + t.DisplayArtist)}");
            }
            catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnCardDeezerClick error: {ex.Message}"); }
        }

        private async void OnContextPlayClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var track = ExtractTrackFromSender(sender, out _);
                if (track != null) await PlayTrackAsync(track);
            }
            catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[StreamingMusicPage] OnContextPlayClick error: {ex.Message}"); }
        }

        private void OnContextWatchVideoClick(object sender, RoutedEventArgs e)
        {
            var track = ExtractTrackFromSender(sender, out _);
            if (track != null) OpenTrackVideoOrSearch(track);
        }

        private void OnContextAddToQueueClick(object sender, RoutedEventArgs e)
        {
            var track = ExtractTrackFromSender(sender, out _);
            if (track != null) EnqueueMusicTrack(track);
        }

        private void OnContextViewDetailsClick(object sender, RoutedEventArgs e)
        {
            var track = ExtractTrackFromSender(sender, out bool isFromLibrary);
            if (track != null) NavigateToMusicDetails(track, isFromLibrary);
        }

        private void OnContextRemoveFromLibraryClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is SavedStreamingItem item)
            {
                AppServices.StreamingLibrary.RemoveItem(item.Id, StreamingItemType.Music);
                RefreshLibraryItems();
            }
        }

        private void OnSaveMusicClicked(object sender, RoutedEventArgs e)
        {
            var track = ExtractTrackFromSender(sender, out _);
            if (track != null)
            {
                var saved = SavedStreamingItem.FromMusicApiTrack(track);
                saved.Watchlist = "Favorites";
                AppServices.StreamingLibrary.AddItem(saved);
                RefreshLibraryItems();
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
                    RefreshLibraryItems();
                }
                else if (header == "Trending")
                {
                    StartHeroTimer();
                    await ViewModel.LoadTrendingAsync();
                    CollapseInternalFlipViewButtons(TrendingHeroCarousel);
                }
                else
                {
                    _heroTimer?.Stop();
                }
                _sceneHost?.MarkDirty();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage.MainPivot_SelectionChanged] error: {ex.Message}");
            }
        }

        private void OnLibraryFilterChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshLibraryItems();
        }

        private void RefreshLibraryItems()
        {
            var items = AppServices.StreamingLibrary.SavedItems
                .Where(i => i.Type == StreamingItemType.Music);

            if (LibraryFilterComboBox?.SelectedItem is ComboBoxItem selectedItem)
            {
                string cat = selectedItem.Content?.ToString() ?? "All";
                if (!string.Equals(cat, "All", StringComparison.OrdinalIgnoreCase))
                {
                    items = items.Where(i => string.Equals(i.Watchlist, cat, StringComparison.OrdinalIgnoreCase));
                }
            }

            var list = items.ToList();
            if (LibraryGridView != null) LibraryGridView.ItemsSource = list;
            if (LibraryEmptyStatePanel != null)
            {
                LibraryEmptyStatePanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async Task LaunchMusicServiceLinkAsync(string serviceName, string? linkUrl, MusicApiTrack track)
        {
            try
            {
                if (serviceName.Equals("Spotify", StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(linkUrl) || linkUrl.Contains("/search", StringComparison.OrdinalIgnoreCase)))
                {
                    string itemType = track.ResultType?.ToLowerInvariant() switch
                    {
                        "artist" => "artist",
                        "album" => "album",
                        "playlist" => "playlist",
                        _ => "track"
                    };
                    var (spNative, spWeb) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                        track.Name,
                        itemType,
                        track.DisplayArtist,
                        track.Album,
                        currentUrl: null,
                        isrc: track.Isrc);
                    await StreamingRouter.LaunchStreamUriAsync(spNative, spWeb);
                    return;
                }

                if (string.IsNullOrWhiteSpace(linkUrl)) return;

                string cleanUrl = StreamingRouter.CleanFallbackUrl(linkUrl);
                if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var safeUri) ||
                    (!string.Equals(safeUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(safeUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
                {
                    return;
                }

                var nativeUri = StreamingRouter.GetNativeUri(cleanUrl);
                await StreamingRouter.LaunchStreamUriAsync(nativeUri, cleanUrl);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingMusicPage] LaunchMusicServiceLinkAsync error: {ex.Message}");
            }
        }

        private void Card_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is Border border)
            {
                border.Unloaded -= Card_Unloaded;
                if (border.Tag is CardShadowHolder holder)
                {
                    try
                    {
                        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(border);
                        if (visual?.Parent is Microsoft.UI.Composition.ContainerVisual container)
                        {
                            container.Children.Remove(holder.ShadowVisual);
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    holder.ShadowVisual.Dispose();
                    holder.Shadow.Dispose();
                    border.Tag = null;
                }
            }
        }

        private sealed class CardShadowHolder
        {
            public Microsoft.UI.Composition.SpriteVisual ShadowVisual { get; }
            public Microsoft.UI.Composition.DropShadow Shadow { get; }
            public CardShadowHolder(Microsoft.UI.Composition.SpriteVisual shadowVisual, Microsoft.UI.Composition.DropShadow shadow)
            {
                ShadowVisual = shadowVisual;
                Shadow = shadow;
            }
        }
    }
}
