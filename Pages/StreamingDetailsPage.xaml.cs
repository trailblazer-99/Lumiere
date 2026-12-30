using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingDetailsPage : Page
    {
        public StreamingDetailsViewModel ViewModel { get; } = AppServices.StreamingDetailsViewModel;

        public string? CurrentTitleType => ViewModel.CurrentTitleType;

        private bool _isPersonDialogOpen;
        private bool _isCleanedUp;
        private RoutedEventHandler? _pendingOnLoaded;
        private DataTemplate? _filmographyItemTemplate;
        private Controls.LumenPageSceneHost? _sceneHost;

        public StreamingDetailsPage()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = NavigationCacheMode.Disabled;
            _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => DetailsScrollViewer);
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            if (EpisodesTreeView != null)
            {
                EpisodesTreeView.Expanding += EpisodesTreeView_Expanding;
            }
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ViewModel.LocalMatch) || e.PropertyName == nameof(ViewModel.GroupedSources))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    try
                    {
                        BuildProvidersSection();
                    }
                    catch (Exception ex)
                    {
                        LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.OnViewModelPropertyChanged] Error: {ex}");
                    }
                });
            }
            else if (e.PropertyName == nameof(ViewModel.IsSaved) || e.PropertyName == nameof(ViewModel.SavedWatchlistCategory))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    try
                    {
                        UpdateLibraryButtonStatus();
                    }
                    catch (Exception ex)
                    {
                        LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.OnViewModelPropertyChanged] Error: {ex}");
                    }
                });
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            CleanupResources();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            try
            {
                base.OnNavigatedTo(e);

                // Sweep for any orphaned Apple TV background remnants if previously closed
                _ = Task.Run(() =>
                {
                    try
                    {
                        AppleTvLifecycleService.Instance.CleanupIfOrphaned();
                    }
                    catch (Exception ex)
                    {
                        LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.OnNavigatedTo] CleanupIfOrphaned error: {ex}");
                    }
                });



                int watchmodeId = 0;
                string selectedRegion = string.Empty;
                string fallback = string.Empty;
                string mediaTypeHint = string.Empty;

                if (e.Parameter is int id)
                {
                    watchmodeId = id;
                }
                else if (e.Parameter is (int tupleId, string region))
                {
                    watchmodeId = tupleId;
                    selectedRegion = region;
                }
                else if (e.Parameter is (int tupleId3, string region3, string hint3))
                {
                    watchmodeId = tupleId3;
                    selectedRegion = region3;
                    mediaTypeHint = hint3;
                }
                else if (e.Parameter is (string tupleStr, string tupleReg))
                {
                    if (int.TryParse(tupleStr, out int parsedId) && !tupleStr.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase))
                    {
                        watchmodeId = parsedId;
                    }
                    else
                    {
                        fallback = tupleStr;
                        watchmodeId = -1;
                    }
                    selectedRegion = tupleReg;
                }
                else if (e.Parameter is (string tupleStr3, string tupleReg3, string tupleHint3))
                {
                    if (int.TryParse(tupleStr3, out int parsedId) && !tupleStr3.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase))
                    {
                        watchmodeId = parsedId;
                    }
                    else
                    {
                        fallback = tupleStr3;
                        watchmodeId = -1;
                    }
                    selectedRegion = tupleReg3;
                    mediaTypeHint = tupleHint3;
                }
                else if (e.Parameter is string tmdbStr)
                {
                    if (int.TryParse(tmdbStr, out int parsedId) && !tmdbStr.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase))
                    {
                        watchmodeId = parsedId;
                    }
                    else
                    {
                        fallback = tmdbStr;
                        watchmodeId = -1;
                    }
                }

                if (LoadingOverlay != null) LoadingOverlay.Visibility = Visibility.Visible;

                try
                {
                    await ViewModel.LoadDetailsAsync(watchmodeId, selectedRegion, fallback, mediaTypeHint);
                    if (!this.IsLoaded && this.Frame != null)
                    {
                        if (_pendingOnLoaded != null)
                        {
                            this.Loaded -= _pendingOnLoaded;
                            _pendingOnLoaded = null;
                        }

                        _pendingOnLoaded = (s, args) =>
                        {
                            try
                            {
                                if (_pendingOnLoaded != null)
                                {
                                    this.Loaded -= _pendingOnLoaded;
                                    _pendingOnLoaded = null;
                                }
                                ApplyViewModelToUI();
                            }
                            catch (Exception ex)
                            {
                                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.onLoaded] Error: {ex}");
                            }
                        };
                        this.Loaded += _pendingOnLoaded;
                    }
                    else if (this.IsLoaded)
                    {
                        ApplyViewModelToUI();
                    }
                }
                finally
                {
                    if (LoadingOverlay != null) LoadingOverlay.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.OnNavigatedTo] Exception: {ex}");
                System.Diagnostics.Debug.WriteLine($"Exception in OnNavigatedTo: {ex.Message}");
                if (LoadingOverlay != null) LoadingOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyViewModelToUI()
        {
            try
            {
                LumiereDiagnosticsLogger.Log("[StreamingDetailsPage] ApplyViewModelToUI started");
                var details = ViewModel.Details;
                if (details == null)
                {
                    LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage] ApplyViewModelToUI aborted: Details is null (ErrorMessage={ViewModel.ErrorMessage ?? "none"})");
                    TitleText.Text = ViewModel.ErrorMessage ?? "Failed to load details.";
                    TypeText.Text = string.Empty;
                    YearText.Text = string.Empty;
                    RatingText.Text = string.Empty;
                    RuntimeText.Text = string.Empty;
                    GenresText.Text = string.Empty;
                    OverviewText.Text = string.Empty;
                    if (TypeBadge != null) TypeBadge.Visibility = Visibility.Collapsed;
                    if (DetailsSelectorBar != null) DetailsSelectorBar.Visibility = Visibility.Collapsed;
                    return;
                }

                if (TypeBadge != null) TypeBadge.Visibility = Visibility.Visible;

                // Populate text fields
                TitleText.Text = details.Title ?? "Unknown Title";
                YearText.Text = details.Year?.ToString() ?? string.Empty;
                RatingText.Text = details.UserRating != null ? $"⭐ {details.UserRating:F1}" : "No Rating";
                RuntimeText.Text = details.RuntimeMinutes != null ? $"{details.RuntimeMinutes} min" : string.Empty;

                TypeText.Text = details.Type?.ToLowerInvariant() switch
                {
                    "movie" => "MOVIE",
                    "tv_series" or "tv" => "TV SHOW",
                    "tv_miniseries" => "MINISERIES",
                    _ => details.Type?.ToUpperInvariant() ?? "UNKNOWN"
                };

                if (details.GenreNames != null)
                {
                    GenresText.Text = string.Join(" • ", details.GenreNames);
                }

                // Multi-platform scores
                PopulateScores(ViewModel.Scores);

                OverviewText.Text = details.PlotOverview ?? "No synopsis available.";

                // Poster
                if (!string.IsNullOrEmpty(details.DisplayPoster) && Uri.TryCreate(details.DisplayPoster, UriKind.Absolute, out var posterUri))
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 360, UriSource = posterUri };
                    PosterImage.Source = bmp;
                }

                // Watchlist status
                UpdateLibraryButtonStatus();

                // Trailer button
                TrailerButton.Visibility = ViewModel.HasTrailer ? Visibility.Visible : Visibility.Collapsed;

                // Region Detail Dropdown
                var regions = RegionHelper.GetAllRegions();
                RegionDetailComboBox.ItemsSource = regions;
                var matchedRegion = regions.FirstOrDefault(r => string.Equals(r.Code, ViewModel.SelectedRegion, StringComparison.OrdinalIgnoreCase));
                RegionDetailComboBox.SelectedValue = matchedRegion?.Code ?? ViewModel.SelectedRegion?.ToUpperInvariant();

                // Where to Watch section
                BuildProvidersSection();

                // Cast & Crew
                CastGridView.ItemsSource = ViewModel.Cast;
                CrewGridView.ItemsSource = ViewModel.Crew;

                bool hasCast = ViewModel.Cast != null && ViewModel.Cast.Count > 0;
                bool hasCrew = ViewModel.Crew != null && ViewModel.Crew.Count > 0;
                bool isTv = details.Type is "tv_series" or "tv_miniseries" or "tv";
                bool hasSimilar = ViewModel.SimilarTitles != null && ViewModel.SimilarTitles.Count > 0;
                bool hasReleases = ViewModel.Releases != null && ViewModel.Releases.Count > 0;

                if (DetailsSelectorBar != null)
                {
                    DetailsSelectorBar.Visibility = (hasCast || hasCrew || isTv || hasSimilar || hasReleases) ? Visibility.Visible : Visibility.Collapsed;
                }

                if (CastSelectorItem != null) CastSelectorItem.Visibility = hasCast ? Visibility.Visible : Visibility.Collapsed;
                if (CrewSelectorItem != null) CrewSelectorItem.Visibility = hasCrew ? Visibility.Visible : Visibility.Collapsed;
                if (EpisodesSelectorItem != null) EpisodesSelectorItem.Visibility = isTv ? Visibility.Visible : Visibility.Collapsed;
                if (SimilarSelectorItem != null) SimilarSelectorItem.Visibility = hasSimilar ? Visibility.Visible : Visibility.Collapsed;
                if (ReleasesSelectorItem != null) ReleasesSelectorItem.Visibility = hasReleases ? Visibility.Visible : Visibility.Collapsed;

                // Similar titles
                if (hasSimilar)
                {
                    SimilarTitlesGridView.ItemsSource = ViewModel.SimilarTitles;
                }

                // Releases
                if (hasReleases)
                {
                    ReleasesListView.ItemsSource = ViewModel.Releases;
                }

                // TV show hierarchy TreeView
                if (isTv)
                {
                    PopulateEpisodesTree(ViewModel.Seasons, ViewModel.Episodes);
                }

                // Ensure valid SelectorBar selection
                if (DetailsSelectorBar != null)
                {
                    var currentSelected = DetailsSelectorBar.SelectedItem;
                    if (currentSelected == null || currentSelected.Visibility == Visibility.Collapsed)
                    {
                        var target = hasCast ? CastSelectorItem
                            : hasCrew ? CrewSelectorItem
                            : hasSimilar ? SimilarSelectorItem
                            : hasReleases ? ReleasesSelectorItem
                            : isTv ? EpisodesSelectorItem
                            : null;
                        if (target != null)
                        {
                            DetailsSelectorBar.SelectedItem = target;
                        }
                    }
                    UpdateSelectorBarPanels(DetailsSelectorBar.SelectedItem);
                }

                LumiereDiagnosticsLogger.Log("[StreamingDetailsPage] ApplyViewModelToUI completed successfully");
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage] ApplyViewModelToUI Exception: {ex}");
            }
        }

        private void OnDetailsSelectorBarSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            var selected = sender.SelectedItem;
            if (selected == null && sender.Items.Count > 0)
            {
                selected = sender.Items.FirstOrDefault(item => item.Visibility == Visibility.Visible);
            }
            UpdateSelectorBarPanels(selected);
        }

        private void UpdateSelectorBarPanels(SelectorBarItem? selected)
        {
            try
            {
                bool isCast = selected == CastSelectorItem || string.Equals(selected?.Text, "Cast", StringComparison.OrdinalIgnoreCase);
                bool isCrew = selected == CrewSelectorItem || string.Equals(selected?.Text, "Crew", StringComparison.OrdinalIgnoreCase);
                bool isEpisodes = selected == EpisodesSelectorItem || (selected?.Text != null && selected.Text.Contains("Episode", StringComparison.OrdinalIgnoreCase));
                bool isSimilar = selected == SimilarSelectorItem || (selected?.Text != null && (selected.Text.Contains("Like", StringComparison.OrdinalIgnoreCase) || selected.Text.Contains("Recommend", StringComparison.OrdinalIgnoreCase)));
                bool isReleases = selected == ReleasesSelectorItem || (selected?.Text != null && selected.Text.Contains("Release", StringComparison.OrdinalIgnoreCase));

                if (CastPanel != null) CastPanel.Visibility = isCast ? Visibility.Visible : Visibility.Collapsed;
                if (CrewPanel != null) CrewPanel.Visibility = isCrew ? Visibility.Visible : Visibility.Collapsed;
                if (EpisodesPanel != null) EpisodesPanel.Visibility = isEpisodes ? Visibility.Visible : Visibility.Collapsed;
                if (SimilarPanel != null) SimilarPanel.Visibility = isSimilar ? Visibility.Visible : Visibility.Collapsed;
                if (ReleasesPanel != null) ReleasesPanel.Visibility = isReleases ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.UpdateSelectorBarPanels] Warning: {ex.Message}");
            }
        }

        private void PopulateScores(WatchmodeScores? scores)
        {
            bool anyScore = false;
            if (scores != null)
            {
                if (scores.RottenTomatoesScore != null && scores.RottenTomatoesScore > 0)
                {
                    RtScoreText.Text = $"{scores.RottenTomatoesScore}%";
                    RtScoreBorder.Visibility = Visibility.Visible;
                    anyScore = true;
                }
                else { RtScoreBorder.Visibility = Visibility.Collapsed; }

                if (scores.ImdbScore != null && scores.ImdbScore > 0)
                {
                    ImdbScoreText.Text = scores.ImdbVotes != null ? $"{scores.ImdbScore:F1} ({scores.ImdbVotes:N0})" : $"{scores.ImdbScore:F1}";
                    ImdbScoreBorder.Visibility = Visibility.Visible;
                    anyScore = true;
                }
                else { ImdbScoreBorder.Visibility = Visibility.Collapsed; }

                if (scores.CriticScore != null && scores.CriticScore > 0)
                {
                    CriticScoreText.Text = $"{scores.CriticScore}";
                    CriticScoreBorder.Visibility = Visibility.Visible;
                    anyScore = true;
                }
                else { CriticScoreBorder.Visibility = Visibility.Collapsed; }

                if (scores.AudienceScore != null && scores.AudienceScore > 0)
                {
                    AudienceScoreText.Text = $"{scores.AudienceScore}%";
                    AudienceScoreBorder.Visibility = Visibility.Visible;
                    anyScore = true;
                }
                else { AudienceScoreBorder.Visibility = Visibility.Collapsed; }
            }
            ScoresPanel.Visibility = anyScore ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PopulateQualityBadges()
        {
            QualityBadgesPanel.Children.Clear();
            QualityBadgesPanel.Visibility = Visibility.Collapsed;

            var badges = ViewModel.QualityBadges;
            if (badges == null || badges.Count == 0) return;

            foreach (var badge in badges)
            {
                QualityBadgesPanel.Children.Add(CreateBadge(badge.Text, badge.Tooltip));
            }

            if (QualityBadgesPanel.Children.Count > 0)
            {
                QualityBadgesPanel.Visibility = Visibility.Visible;
            }
        }

        private Border CreateBadge(string text, string tooltip = "")
        {
            var border = new Border
            {
                BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 2),
                Background = ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            var textBlock = new TextBlock
            {
                Text = text,
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            border.Child = textBlock;
            if (!string.IsNullOrEmpty(tooltip))
            {
                ToolTipService.SetToolTip(border, tooltip);
            }
            return border;
        }

        private void BuildProvidersSection()
        {
            try
            {
                ProvidersContainer.Children.Clear();

                // Local media card
                if (ViewModel.LocalMatch != null)
                {
                    var card = BuildLocalMediaCard(ViewModel.LocalMatch);
                    ProvidersContainer.Children.Add(card);
                    ProvidersContainer.Children.Add(new Border { Height = 16 });
                }

                // Quality badges
                PopulateQualityBadges();

                var grouped = ViewModel.GroupedSources;
                if (!grouped.HasAnySources)
                {
                    ProvidersContainer.Children.Add(new TextBlock
                    {
                        Text = "Streaming Not Available",
                        FontStyle = Windows.UI.Text.FontStyle.Italic,
                        FontSize = 15,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    });
                    return;
                }

                if (grouped.SubscriptionSources.Count > 0)
                {
                    ProvidersContainer.Children.Add(new TextBlock { Text = "Subscription Streaming", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 0) });
                    ProvidersContainer.Children.Add(BuildProviderWrapPanel(grouped.SubscriptionSources, "Subscription"));
                }

                if (grouped.FreeSources.Count > 0)
                {
                    ProvidersContainer.Children.Add(new TextBlock { Text = "Free Streaming", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 8, 0, 0) });
                    ProvidersContainer.Children.Add(BuildProviderWrapPanel(grouped.FreeSources, "Free"));
                }

                if (grouped.PurchaseSources.Count > 0)
                {
                    ProvidersContainer.Children.Add(new TextBlock { Text = "Buy or Rent", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 8, 0, 0) });
                    ProvidersContainer.Children.Add(BuildProviderWrapPanel(grouped.PurchaseSources, "Rent/Buy"));
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage] BuildProvidersSection Exception: {ex}");
            }
        }

        private Button BuildLocalMediaCard(MediaItem match)
        {
            var card = new Button
            {
                Style = ThemeResourceHelper.TryGetResource<Style>("DefaultButtonStyle", out var defaultBtnStyle)
                    ? defaultBtnStyle
                    : (Application.Current.Resources.TryGetValue("DefaultButtonStyle", out var ds) && ds is Style s ? s : null),
                Background = ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                Padding = new Thickness(16, 12, 16, 12),
                CornerRadius = new CornerRadius(6),
                BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            SpringAnimationHelper.SetEnableHoverSpring(card, true);
            ToolTipService.SetToolTip(card, $"Play local copy: {match.Title}");
            AutomationProperties.SetName(card, $"Play local copy {match.Title}");

            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal };
            rowPanel.Children.Add(new FontIcon
            {
                Glyph = "\uE768",
                FontSize = 24,
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeResourceHelper.GetThemeBrush("AccentTextFillColorPrimaryBrush")
            });

            var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(new TextBlock
            {
                Text = "Play Local Copy",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 14
            });

            string subText = !string.IsNullOrEmpty(match.Resolution) ? $"{match.Resolution} · In Library" : "In Library";
            textCol.Children.Add(new TextBlock
            {
                Text = subText,
                FontSize = 12,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
            });

            rowPanel.IsHitTestVisible = false;
            rowPanel.Children.Add(textCol);
            card.Content = rowPanel;

            var capturedItem = match;
            void ExecutePlayLocalMedia()
            {
                try
                {
                    AppServices.PlaybackViewModel.PlayTrack(capturedItem);
                    // Navigate to VideoPage for video content so rendering is visible
                    if (capturedItem.IsVideo)
                    {
                        if (App.MainWindowInstance != null)
                        {
                            App.MainWindowInstance.NavigateTo(typeof(Pages.VideoPage));
                        }
                        else
                        {
                            Frame?.Navigate(typeof(Pages.VideoPage));
                        }
                    }
                }
                catch (Exception ex)
                {
                    LumiereDiagnosticsLogger.Log($"[BuildLocalMediaCard.Click] Error: {ex.Message}");
                }
            }

            card.Click += (_, _) => ExecutePlayLocalMedia();

            return card;
        }

        private FrameworkElement BuildProviderWrapPanel(List<WatchmodeSource> sourcesList, string labelType)
        {
            var panel = new LumiereMediaPlayer.Controls.WrapPanel
            {
                HorizontalSpacing = 8,
                VerticalSpacing = 8,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            foreach (var source in sourcesList)
            {
                var initialResolvedUrl = StreamingProviderHelper.ResolveProviderUrl(source, ViewModel.Details);
                if (string.IsNullOrEmpty(initialResolvedUrl) && string.IsNullOrEmpty(source.WebUrl) && string.IsNullOrEmpty(source.Name)) continue;

                var btn = new Button
                {
                    Width = 158,
                    MinHeight = 140,
                    Padding = new Thickness(10),
                    CornerRadius = new CornerRadius(12),
                    Background = ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    ManipulationMode = ManipulationModes.None
                };
                SpringAnimationHelper.SetEnableHoverSpring(btn, true);

                var contentPanel = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false, ManipulationMode = ManipulationModes.None };

                var iconUrl = StreamingProviderHelper.GetProviderIconUrl(source);
                if (!string.IsNullOrEmpty(iconUrl) && Uri.TryCreate(iconUrl, UriKind.Absolute, out var iconUri))
                {
                    var bmp = new BitmapImage { DecodePixelWidth = 48, UriSource = iconUri };
                    var logo = new Image
                    {
                        Source = bmp,
                        Width = 40,
                        Height = 40,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform
                    };
                    contentPanel.Children.Add(logo);
                }

                var text = new TextBlock
                {
                    Text = source.Name,
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center
                };
                contentPanel.Children.Add(text);

                string typeLabel = (source.Type ?? string.Empty).ToLowerInvariant() switch
                {
                    "rent" => "Rent",
                    "purchase" or "buy" => "Buy",
                    "sub" => "Stream",
                    "sub_addon" or "addon" => "Add-on",
                    "free" or "free_with_ads" => "Free",
                    _ => source.Type?.ToUpperInvariant() ?? ""
                };
                string formatText = !string.IsNullOrEmpty(source.Format) ? $" {source.Format}" : "";
                var typeFormatText = new TextBlock
                {
                    Text = $"{typeLabel}{formatText}",
                    FontSize = 11,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = 0.72
                };
                contentPanel.Children.Add(typeFormatText);

                string priceRegion = !string.IsNullOrWhiteSpace(source.Region) ? source.Region : ViewModel.SelectedRegion;
                string currencySymbol = StreamingProviderHelper.GetCurrencySymbol(priceRegion);
                string priceLabel = source.Price != null ? $"{currencySymbol}{source.Price:F2}" : labelType;
                var priceText = new TextBlock
                {
                    Text = priceLabel,
                    FontSize = 11,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = 0.9
                };
                contentPanel.Children.Add(priceText);

                btn.Content = contentPanel;

                ToolTipService.SetToolTip(btn, $"Watch on {source.Name} ({typeLabel})");
                AutomationProperties.SetName(btn, $"{source.Name} {typeLabel}");

                btn.Tag = initialResolvedUrl;

                bool isLaunching = false;
                async Task LaunchProviderAsync(object? s)
                {
                    if (isLaunching) return;
                    isLaunching = true;

                    var clickBtn = btn;
                    try
                    {
                        clickBtn.Opacity = 0.6;

                        // Dynamically invoke Watchmode provider URL resolver at click time without debouncing lockouts
                        string url = StreamingProviderHelper.ResolveProviderUrl(source, ViewModel.Details);
                        if (string.IsNullOrEmpty(url))
                        {
                            url = clickBtn.Tag as string ?? source.WebUrl ?? "";
                        }

                        if (!string.IsNullOrEmpty(url) && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            url = "https://" + url;
                        }

                        if (string.IsNullOrEmpty(url))
                            return;

                        string cleanUrl = await ResolveLaunchFallbackUrlAsync(source, url);

                        try
                        {
                            var nativeUri = StreamingRouter.GetNativeUri(cleanUrl);
                            LumiereDiagnosticsLogger.Log($"Launching provider URI (Native): {nativeUri}, Fallback: {cleanUrl}");

                            await StreamingRouter.LaunchStreamUriAsync(nativeUri, cleanUrl);
                        }
                        catch (Exception ex)
                        {
                            LumiereDiagnosticsLogger.Log($"Failed to launch URI: {ex.Message}");
                            try
                            {
                                if (cleanUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) ||
                                    cleanUrl.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase))
                                {
                                    AppleTvLifecycleService.Instance.NotifyAppleTvLaunched();
                                }
                                if (Uri.TryCreate(cleanUrl, UriKind.Absolute, out var fbUri) &&
                                    (string.Equals(fbUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(fbUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
                                {
                                    await Windows.System.Launcher.LaunchUriAsync(fbUri);
                                }
                            }
                            catch (Exception fallbackEx)
                            {
                                LumiereDiagnosticsLogger.Log($"Failed fallback launch URI: {fallbackEx.Message}");
                            }
                        }
                    }
                    catch (Exception outerEx)
                    {
                        LumiereDiagnosticsLogger.Log($"Provider click error: {outerEx.Message}");
                    }
                    finally
                    {
                        clickBtn.Opacity = 1.0;
                        isLaunching = false;
                    }
                }

                btn.Click += async (s, args) =>
                {
                    try
                    {
                        await LaunchProviderAsync(s);
                    }
                    catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                };

                panel.Children.Add(btn);
            }

            return panel;
        }

        private async Task<string> ResolveLaunchFallbackUrlAsync(WatchmodeSource source, string url)
        {
            string cleanUrl = StreamingRouter.CleanFallbackUrl(url);

            bool isPrimeProvider = source.Name != null &&
                (source.Name.Contains("prime", StringComparison.OrdinalIgnoreCase) ||
                 source.Name.Contains("amazon", StringComparison.OrdinalIgnoreCase));

            if (isPrimeProvider)
            {
                if (cleanUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) ||
                    cleanUrl.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(cleanUrl))
                {
                    string title = ViewModel.Details?.Title?.Trim() ?? "";
                    cleanUrl = !string.IsNullOrEmpty(title)
                        ? $"https://www.primevideo.com/search/ref=atv_sr_sug_?phrase={Uri.EscapeDataString(title)}"
                        : "https://www.primevideo.com";
                }
            }
            else if (cleanUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) ||
                     cleanUrl.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase))
            {
                string targetRegion = !string.IsNullOrEmpty(ViewModel.SelectedRegion)
                    ? ViewModel.SelectedRegion.ToLowerInvariant()
                    : AppleTvDeepLinkHelper.GetCurrentRegion();
                string mediaType = (CurrentTitleType?.Equals("movie", StringComparison.OrdinalIgnoreCase) == true) ? "movie" : "tvShow";
                cleanUrl = await AppleTvDeepLinkHelper.ResolveAppleTvUrlAsync(ViewModel.Details?.Title ?? "", mediaType, cleanUrl, targetRegion);
                LumiereDiagnosticsLogger.Log($"Apple TV URL resolved to canonical deep link: {cleanUrl}");
            }

            return cleanUrl;
        }

        private void PopulateEpisodesTree(List<WatchmodeSeason> seasons, List<WatchmodeEpisode> episodes)
        {
            try
            {
                EpisodesTreeView.RootNodes.Clear();

                if (seasons == null || seasons.Count == 0) return;

                var sortedSeasons = seasons.OrderBy(s => s.Number).ToList();

                foreach (var season in sortedSeasons)
                {
                    var seasonContent = new TreeViewItemContent
                    {
                        Title = season.Name ?? $"Season {season.Number}",
                        Subtitle = $"{season.EpisodeCount} Episodes",
                        SeasonNumber = season.Number
                    };

                    var seasonEpisodes = episodes
                        .Where(e => e.SeasonNumber == season.Number || e.SeasonId == season.Id)
                        .OrderBy(e => e.EpisodeNumber)
                        .ToList();

                    var seasonNode = new TreeViewNode
                    {
                        Content = seasonContent,
                        HasUnrealizedChildren = seasonEpisodes.Count == 0 && season.EpisodeCount > 0 && ViewModel.Details?.TmdbId > 0
                    };

                    if (sortedSeasons.IndexOf(season) == 0)
                    {
                        seasonNode.IsExpanded = true;
                    }

                    foreach (var ep in seasonEpisodes)
                    {
                        var epContent = new TreeViewItemContent
                        {
                            Title = $"{ep.EpisodeNumber}. {ep.Name ?? "Episode"}",
                            Subtitle = ep.ReleaseDate ?? string.Empty,
                            Description = ep.Overview ?? "No description available.",
                            Episode = ep
                        };

                        seasonNode.Children.Add(new TreeViewNode { Content = epContent });
                    }

                    EpisodesTreeView.RootNodes.Add(seasonNode);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[PopulateEpisodesTree] Exception: {ex}");
            }
        }

        private async void EpisodesTreeView_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
        {
            try
            {
                if (args.Node.HasUnrealizedChildren &&
                    args.Item is TreeViewItemContent content &&
                    content.SeasonNumber.HasValue)
                {
                    args.Node.HasUnrealizedChildren = false;
                    var loaded = await ViewModel.LoadSeasonEpisodesAsync(content.SeasonNumber.Value);
                    foreach (var ep in loaded.OrderBy(e => e.EpisodeNumber))
                    {
                        var epContent = new TreeViewItemContent
                        {
                            Title = $"{ep.EpisodeNumber}. {ep.Name ?? "Episode"}",
                            Subtitle = ep.ReleaseDate ?? string.Empty,
                            Description = ep.Overview ?? "No description available.",
                            Episode = ep
                        };
                        args.Node.Children.Add(new TreeViewNode { Content = epContent });
                    }
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[EpisodesTreeView_Expanding] Error: {ex.Message}");
            }
        }

        private async void EpisodesTreeView_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
        {
            try
            {
                if (args.InvokedItem is TreeViewNode node)
                {
                    if (node.HasUnrealizedChildren || node.Children.Count > 0)
                    {
                        node.IsExpanded = !node.IsExpanded;
                    }
                    else if (node.Content is TreeViewItemContent content && content.Episode != null)
                    {
                        await ShowEpisodeDetailsDialogAsync(content.Episode);
                    }
                }
                else if (args.InvokedItem is TreeViewItemContent content)
                {
                    if (content.Episode != null)
                    {
                        await ShowEpisodeDetailsDialogAsync(content.Episode);
                    }
                    else
                    {
                        var matchingNode = EpisodesTreeView.RootNodes.FirstOrDefault(n => n.Content == content);
                        if (matchingNode != null && (matchingNode.HasUnrealizedChildren || matchingNode.Children.Count > 0))
                        {
                            matchingNode.IsExpanded = !matchingNode.IsExpanded;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[EpisodesTreeView_ItemInvoked] Error: {ex.Message}");
            }
        }

        private async Task ShowEpisodeDetailsDialogAsync(WatchmodeEpisode ep)
        {
            try
            {
                var container = new StackPanel { Spacing = 12, MaxWidth = 460 };

                if (!string.IsNullOrEmpty(ep.ThumbnailUrl) && Uri.TryCreate(ep.ThumbnailUrl, UriKind.Absolute, out var thumbUri))
                {
                    var imgBorder = new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        BorderThickness = new Thickness(1),
                        BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                        Height = 160,
                        Child = new Image
                        {
                            Source = new BitmapImage { UriSource = thumbUri, DecodePixelWidth = 460 },
                            Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
                        }
                    };
                    container.Children.Add(imgBorder);
                }

                var metaPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
                if (ep.SeasonNumber > 0 && ep.EpisodeNumber > 0)
                {
                    metaPanel.Children.Add(new TextBlock
                    {
                        Text = $"Season {ep.SeasonNumber}, Episode {ep.EpisodeNumber}",
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        FontSize = 13,
                        Foreground = ThemeResourceHelper.GetThemeBrush("AccentTextFillColorPrimaryBrush")
                    });
                }
                if (!string.IsNullOrEmpty(ep.ReleaseDate))
                {
                    metaPanel.Children.Add(new TextBlock
                    {
                        Text = ep.ReleaseDate,
                        FontSize = 13,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    });
                }
                if (ep.RuntimeMinutes.HasValue && ep.RuntimeMinutes.Value > 0)
                {
                    metaPanel.Children.Add(new TextBlock
                    {
                        Text = $"{ep.RuntimeMinutes.Value} min",
                        FontSize = 13,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    });
                }
                if (metaPanel.Children.Count > 0)
                {
                    container.Children.Add(metaPanel);
                }

                if (!string.IsNullOrWhiteSpace(ep.Overview))
                {
                    container.Children.Add(new TextBlock
                    {
                        Text = ep.Overview,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 14,
                        LineHeight = 20,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorPrimaryBrush")
                    });
                }
                else
                {
                    container.Children.Add(new TextBlock
                    {
                        Text = "No description available for this episode.",
                        FontStyle = Windows.UI.Text.FontStyle.Italic,
                        FontSize = 13,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    });
                }

                var dialog = new ContentDialog
                {
                    Title = ep.Name ?? $"Episode {ep.EpisodeNumber}",
                    Content = container,
                    CloseButtonText = "Close",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot
                };
                ThemeHelper.ApplyThemeToContentDialog(dialog);
                await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[ShowEpisodeDetailsDialogAsync] Error: {ex.Message}");
            }
        }

        private void UpdateLibraryButtonStatus()
        {
            ViewModel.UpdateLibraryStatus();
            if (ViewModel.IsSaved)
            {
                LibraryIcon.Glyph = "\uE73E"; // Checkmark
                LibraryButtonText.Text = $"Saved ({ViewModel.SavedWatchlistCategory})";
            }
            else
            {
                LibraryIcon.Glyph = "\uE710"; // Add
                LibraryButtonText.Text = "Add to Watchlist";
            }
        }

        private void OnLibraryFlyoutOpening(object sender, object e)
        {
            ViewModel.UpdateLibraryStatus();
            foreach (var item in LibraryMenuFlyout.Items)
            {
                if (item is MenuFlyoutItem menuItem)
                {
                    if (menuItem.Name == "RemoveLibraryItem")
                    {
                        menuItem.Visibility = ViewModel.IsSaved ? Visibility.Visible : Visibility.Collapsed;
                    }
                    else if (menuItem.Tag is string category)
                    {
                        if (ViewModel.IsSaved && ViewModel.SavedWatchlistCategory == category)
                        {
                            menuItem.Icon = new SymbolIcon(Symbol.Accept);
                        }
                        else
                        {
                            menuItem.Icon = null;
                        }
                    }
                }
            }
            Helpers.ThemeHelper.ApplyDarkThemeToMenuFlyout(LibraryMenuFlyout);
        }

        private void OnSaveWatchlistClick(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuFlyoutItem menuItem || menuItem.Tag is not string category) return;
            ViewModel.SaveToWatchlist(category);
            UpdateLibraryButtonStatus();
        }

        private void OnRemoveFromLibraryClick(object sender, RoutedEventArgs e)
        {
            ViewModel.RemoveFromWatchlist();
            UpdateLibraryButtonStatus();
        }

        private async void OnTrailerButtonClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var trailer = ViewModel.Details?.Trailer?.Trim();
                if (!string.IsNullOrEmpty(trailer))
                {
                    if (!trailer.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !trailer.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        if (trailer.Contains("youtube.com") || trailer.Contains("youtu.be"))
                        {
                            trailer = "https://" + trailer.TrimStart('/');
                        }
                        else if (!trailer.Contains('/') && !trailer.Contains('.'))
                        {
                            trailer = $"https://www.youtube.com/watch?v={trailer}";
                        }
                        else
                        {
                            trailer = "https://" + trailer;
                        }
                    }

                    if (Uri.TryCreate(trailer, UriKind.Absolute, out var trailerUri) &&
                        (string.Equals(trailerUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(trailerUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (trailerUri.Host.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                            trailerUri.Host.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
                        {
                            App.MainWindowInstance?.NavigateToYouTube(trailerUri.ToString());
                        }
                        else
                        {
                            await Windows.System.Launcher.LaunchUriAsync(trailerUri);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingDetailsPage.OnTrailerButtonClick] Error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Exception in OnTrailerButtonClick: {ex.Message}");
            }
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            PageContent.Opacity = 1.0;
            _sceneHost?.Attach();
        }

        private async void RegionDetailComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (RegionDetailComboBox.SelectedValue is string newRegion && !string.IsNullOrEmpty(newRegion))
                {
                    if (!string.Equals(newRegion, ViewModel.SelectedRegion, StringComparison.OrdinalIgnoreCase))
                    {
                        if (AppServices.StreamingMoviesViewModel != null)
                            AppServices.StreamingMoviesViewModel.SelectedRegion = newRegion;
                        if (AppServices.StreamingTvShowsViewModel != null)
                            AppServices.StreamingTvShowsViewModel.SelectedRegion = newRegion;

                        ProvidersContainer.Children.Clear();
                        var progressRing = new ProgressRing
                        {
                            IsActive = true,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Width = 32,
                            Height = 32,
                            Margin = new Thickness(0, 16, 0, 16)
                        };
                        ProvidersContainer.Children.Add(progressRing);

                        await ViewModel.ChangeRegionAsync(newRegion);
                        BuildProvidersSection();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Exception in RegionDetailComboBox_SelectionChanged: {ex.Message}");
            }
        }

        private static readonly System.Reflection.PropertyInfo? _protectedCursorProp =
            typeof(UIElement).GetProperty("ProtectedCursor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        private static void SetHandCursor(UIElement? element)
        {
            if (element == null) return;
            try
            {
                _protectedCursorProp?.SetValue(element, Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Hand));
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        private void OnPersonCardLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is UIElement element)
            {
                SetHandCursor(element);
            }
        }

        private async void OnPersonCardClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is WatchmodeCastCrew person)
                {
                    LumiereDiagnosticsLogger.Log($"[OnPersonCardClicked] Person clicked: {person.FullName} (PersonId: {person.PersonId})");
                    await ShowPersonFilmographyDialogAsync(person);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[OnPersonCardClicked] Error: {ex.Message}");
            }
        }

        private async void OnPersonCardTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is WatchmodeCastCrew person)
                {
                    LumiereDiagnosticsLogger.Log($"[OnPersonCardTapped] Person tapped: {person.FullName} (PersonId: {person.PersonId})");
                    await ShowPersonFilmographyDialogAsync(person);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[OnPersonCardTapped] Error: {ex.Message}");
            }
        }

        private void OnSimilarCardLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is UIElement element)
            {
                SetHandCursor(element);
            }
        }

        private void OnSimilarCardClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is WatchmodeTitle clickedTitle)
                {
                    LumiereDiagnosticsLogger.Log($"[OnSimilarCardClicked] Title clicked: {clickedTitle.DisplayTitle} (Id: {clickedTitle.Id})");
                    NavigateToTitle(clickedTitle);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[OnSimilarCardClicked] Error: {ex.Message}");
            }
        }

        private void OnSimilarCardTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.DataContext is WatchmodeTitle clickedTitle)
                {
                    LumiereDiagnosticsLogger.Log($"[OnSimilarCardTapped] Title tapped: {clickedTitle.DisplayTitle} (Id: {clickedTitle.Id})");
                    NavigateToTitle(clickedTitle);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[OnSimilarCardTapped] Error: {ex.Message}");
            }
        }

        private DateTime _lastSimilarClickTime = DateTime.MinValue;

        private void NavigateToTitle(WatchmodeTitle clickedTitle)
        {
            if (clickedTitle == null) return;
            if ((DateTime.UtcNow - _lastSimilarClickTime).TotalMilliseconds < 500) return;
            _lastSimilarClickTime = DateTime.UtcNow;

            LumiereDiagnosticsLogger.Log($"[NavigateToTitle] Navigating to title: {clickedTitle.DisplayTitle} (Id: {clickedTitle.Id}, TmdbId: {clickedTitle.TmdbId})");
            string hint = (clickedTitle.Type is "tv" or "tv_series" or "tv_miniseries") ? "tv" : "movie";
            if (clickedTitle.TmdbId.HasValue && clickedTitle.TmdbId.Value > 0 &&
                (clickedTitle.Id == 0 || clickedTitle.Id == clickedTitle.TmdbId.Value))
            {
                string prefix = hint == "tv" ? "tmdb_tv-" : "tmdb_movie-";
                Frame?.Navigate(typeof(StreamingDetailsPage), ($"{prefix}{clickedTitle.TmdbId.Value}", ViewModel.SelectedRegion, hint));
            }
            else if (clickedTitle.Id > 0)
            {
                Frame?.Navigate(typeof(StreamingDetailsPage), (clickedTitle.Id, ViewModel.SelectedRegion, hint));
            }
            else if (clickedTitle.TmdbId.HasValue && clickedTitle.TmdbId.Value > 0)
            {
                string prefix = hint == "tv" ? "tmdb_tv-" : "tmdb_movie-";
                Frame?.Navigate(typeof(StreamingDetailsPage), ($"{prefix}{clickedTitle.TmdbId.Value}", ViewModel.SelectedRegion, hint));
            }
        }

        private void SimilarTitlesGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            try
            {
                if (e.ClickedItem is WatchmodeTitle clickedTitle)
                {
                    LumiereDiagnosticsLogger.Log($"[SimilarTitlesGridView_ItemClick] Title clicked: {clickedTitle.DisplayTitle} (Id: {clickedTitle.Id})");
                    NavigateToTitle(clickedTitle);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[SimilarTitlesGridView_ItemClick] Error: {ex.Message}");
            }
        }

        private async void CastGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            try
            {
                if (e.ClickedItem is WatchmodeCastCrew person)
                {
                    LumiereDiagnosticsLogger.Log($"[CastGridView_ItemClick] Person clicked: {person.FullName} (PersonId: {person.PersonId})");
                    await ShowPersonFilmographyDialogAsync(person);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[CastGridView_ItemClick] Error: {ex.Message}");
            }
        }

        private DateTime _lastPersonDialogTime = DateTime.MinValue;

        private async Task ShowPersonFilmographyDialogAsync(WatchmodeCastCrew person)
        {
            if ((DateTime.UtcNow - _lastPersonDialogTime).TotalMilliseconds < 500) return;
            _lastPersonDialogTime = DateTime.UtcNow;

            bool acquiredLock = false;
            try
            {
                if (_isPersonDialogOpen || person == null)
                    return;

                _isPersonDialogOpen = true;
                acquiredLock = true;

                LumiereDiagnosticsLogger.Log($"[ShowPersonFilmographyDialogAsync] Opening filmography dialog for {person.FullName} (PersonId: {person.PersonId})");

                var progressRing = new ProgressRing { IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, Width = 36, Height = 36, Margin = new Thickness(0, 24, 0, 24) };
                var container = new StackPanel { Spacing = 12 };
                container.Children.Add(progressRing);

                var targetRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot ?? App.MainWindowContent?.XamlRoot;
                var dialog = new ContentDialog
                {
                    Title = $"{person.FullName} — Filmography",
                    Content = container,
                    CloseButtonText = "Close",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = targetRoot
                };
                ThemeHelper.ApplyThemeToContentDialog(dialog);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        var details = await ViewModel.GetPersonDetailsAsync(person.PersonId, person.FullName);
                        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                        {
                            try
                            {
                                var theme = ThemeHelper.GetEffectiveElementTheme();
                                container.RequestedTheme = theme;
                                container.Children.Clear();
                                container.MaxWidth = 520;

                                if (details != null)
                                {
                                    var headerGrid = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 4) };
                                    headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                                    headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                                    string? headshot = !string.IsNullOrWhiteSpace(details.HeadshotUrl)
                                        ? details.HeadshotUrl
                                        : person.ProfileImageUrl;
                                    if (!string.IsNullOrWhiteSpace(headshot) && Uri.TryCreate(headshot, UriKind.Absolute, out var headshotUri))
                                    {
                                        var avatarBorder = new Border
                                        {
                                            Width = 72,
                                            Height = 72,
                                            CornerRadius = new CornerRadius(36),
                                            BorderThickness = new Thickness(1),
                                            BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                                            Child = new Image
                                            {
                                                Source = new BitmapImage { UriSource = headshotUri, DecodePixelWidth = 144 },
                                                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
                                            }
                                        };
                                        Grid.SetColumn(avatarBorder, 0);
                                        headerGrid.Children.Add(avatarBorder);
                                    }

                                    var bioCol = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                                    if (!string.IsNullOrWhiteSpace(details.KnownForDepartment))
                                    {
                                        bioCol.Children.Add(new TextBlock
                                        {
                                            Text = details.KnownForDepartment,
                                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                            FontSize = 13,
                                            Foreground = ThemeResourceHelper.GetThemeBrush("AccentTextFillColorPrimaryBrush")
                                        });
                                    }

                                    var metaParts = new List<string>();
                                    if (!string.IsNullOrWhiteSpace(details.Birthday)) metaParts.Add($"Born {details.Birthday}");
                                    if (!string.IsNullOrWhiteSpace(details.PlaceOfBirth)) metaParts.Add(details.PlaceOfBirth);
                                    if (metaParts.Count > 0)
                                    {
                                        bioCol.Children.Add(new TextBlock
                                        {
                                            Text = string.Join(" \u2022 ", metaParts),
                                            FontSize = 12,
                                            TextWrapping = TextWrapping.Wrap,
                                            Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                                        });
                                    }

                                    Grid.SetColumn(bioCol, 1);
                                    headerGrid.Children.Add(bioCol);
                                    container.Children.Add(headerGrid);

                                    if (!string.IsNullOrWhiteSpace(details.Biography))
                                    {
                                        string fullBio = details.Biography.Trim();
                                        bool isLongBio = fullBio.Length > 260;
                                        var bioText = new TextBlock
                                        {
                                            Text = fullBio,
                                            FontSize = 13,
                                            LineHeight = 19,
                                            TextWrapping = TextWrapping.Wrap,
                                            TextTrimming = TextTrimming.CharacterEllipsis,
                                            MaxLines = isLongBio ? 3 : 0,
                                            Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorPrimaryBrush")
                                        };
                                        container.Children.Add(bioText);

                                        if (isLongBio)
                                        {
                                            bool expanded = false;
                                            var toggleBio = new HyperlinkButton
                                            {
                                                Content = "Show full bio",
                                                Padding = new Thickness(0),
                                                FontSize = 12
                                            };
                                            toggleBio.Click += (_, _) =>
                                            {
                                                expanded = !expanded;
                                                bioText.MaxLines = expanded ? 0 : 3;
                                                toggleBio.Content = expanded ? "Show less" : "Show full bio";
                                            };
                                            container.Children.Add(toggleBio);
                                        }
                                    }
                                }

                                if (details?.KnownFor != null && details.KnownFor.Count > 0)
                                {
                                    var titleBlock = new TextBlock
                                    {
                                        Text = $"Known for ({details.KnownFor.Count} titles):",
                                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                                        Margin = new Thickness(0, 4, 0, 4),
                                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                                    };
                                    container.Children.Add(titleBlock);

                                    var listView = new ListView
                                    {
                                        SelectionMode = ListViewSelectionMode.None,
                                        IsItemClickEnabled = true,
                                        MaxHeight = 320,
                                        RequestedTheme = theme,
                                        ItemTemplate = CreateFilmographyItemTemplate(),
                                        ItemsSource = details.KnownFor
                                    };

                                    listView.ItemClick += async (s, args) =>
                                    {
                                        try
                                        {
                                            if (args.ClickedItem is WatchmodeTitle clickedTitle)
                                            {
                                                dialog.Hide();
                                                await Task.Yield();
                                                NavigateToTitle(clickedTitle);
                                            }
                                        }
                                        catch (Exception navEx)
                                        {
                                            LumiereDiagnosticsLogger.Log($"[CastGridView_ItemClick.FilmographyNavigate] Error: {navEx.Message}");
                                        }
                                    };

                                    container.Children.Add(listView);
                                }
                                else
                                {
                                    container.Children.Add(new TextBlock
                                    {
                                        Text = "No filmography information available.",
                                        FontStyle = Windows.UI.Text.FontStyle.Italic,
                                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush"),
                                        Margin = new Thickness(0, 12, 0, 12)
                                    });
                                }
                                ThemeHelper.ApplyThemeToContentDialog(dialog);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        });
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StreamingDetailsPage] GetPersonDetailsAsync error: {ex.Message}");
                    }
                });

                if (AppServices.Dialogs != null)
                {
                    await AppServices.Dialogs.ShowDialogAsync(dialog, targetRoot);
                }
                else
                {
                    await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ShowPersonFilmographyDialogAsync Error: {ex.Message}");
            }
            finally
            {
                if (acquiredLock) _isPersonDialogOpen = false;
            }
        }

        private DataTemplate CreateFilmographyItemTemplate()
        {
            if (_filmographyItemTemplate != null) return _filmographyItemTemplate;
            if (Resources.TryGetValue("FilmographyItemTemplate", out var template) && template is DataTemplate dt)
            {
                _filmographyItemTemplate = dt;
                return dt;
            }
            return (DataTemplate)Resources["FilmographyItemTemplate"];
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            CleanupResources();
        }

        private void CleanupResources()
        {
            if (_isCleanedUp) return;
            _isCleanedUp = true;
            _sceneHost?.Detach();

            try
            {
                ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                if (_pendingOnLoaded != null)
                {
                    this.Loaded -= _pendingOnLoaded;
                    _pendingOnLoaded = null;
                }
                _isPersonDialogOpen = false;
                if (PosterImage != null) PosterImage.Source = null;
                if (CastGridView != null) CastGridView.ItemsSource = null;
                if (CrewGridView != null) CrewGridView.ItemsSource = null;
                if (SimilarTitlesGridView != null) SimilarTitlesGridView.ItemsSource = null;
                if (ReleasesListView != null) ReleasesListView.ItemsSource = null;
                if (ProvidersContainer != null) ProvidersContainer.Children.Clear();
                if (EpisodesTreeView != null)
                {
                    EpisodesTreeView.Expanding -= EpisodesTreeView_Expanding;
                    EpisodesTreeView.RootNodes.Clear();
                }
                ViewModel.Cleanup();

                try
                {
                    MemoryTrimHelper.TrimAsync(MemoryTrimTier.Light, delayMs: 350);
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingDetailsPage] CleanupResources error: {ex.Message}");
            }
        }
    }
}
