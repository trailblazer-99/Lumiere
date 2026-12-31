using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingMusicDetailsPage : Page
    {
        public StreamingMusicDetailsViewModel ViewModel { get; } = AppServices.StreamingMusicDetailsViewModel;

        private bool _isCleanedUp;
        private bool _isSynchronizingRegionDropdown;
        private DateTime _lastNavClickTime = DateTime.MinValue;
        private LumenPageSceneHost? _sceneHost;

        public StreamingMusicDetailsPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            _sceneHost = new LumenPageSceneHost(this, PageGlassUnderlayHost, () => MusicDetailsScrollViewer);
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_isCleanedUp) return;

            if (e.PropertyName is nameof(ViewModel.IsLoading) or nameof(ViewModel.Details) or nameof(ViewModel.StreamingLinks) or nameof(ViewModel.LocalMatch))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (_isCleanedUp) return;
                    LoadingOverlay.Visibility = ViewModel.IsLoading && ViewModel.Details == null
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    if (!ViewModel.IsLoading || ViewModel.Details != null)
                    {
                        ApplyViewModelToUi();
                    }
                });
            }
            else if (e.PropertyName is nameof(ViewModel.IsSaved) or nameof(ViewModel.SavedWatchlistCategory))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!_isCleanedUp) UpdateLibraryButtonStatus();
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

                MusicApiTrack? seed = null;
                string region = string.Empty;

                if (e.Parameter is MusicNavigationRequest req)
                {
                    seed = req.Track;
                    region = req.Region;
                }
                else if (e.Parameter is MusicApiTrack rawTrack)
                {
                    seed = rawTrack;
                }

                if (seed == null) return;

                PopulateRegionDropdown(region);
                await ViewModel.LoadDetailsAsync(seed, region);
                if (!_isCleanedUp)
                {
                    ApplyViewModelToUi();
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.OnNavigatedTo] Error: {ex}");
            }
        }

        private void PopulateRegionDropdown(string initialRegion)
        {
            var regions = RegionHelper.GetAllRegions();
            _isSynchronizingRegionDropdown = true;
            try
            {
                RegionDetailComboBox.ItemsSource = regions;
                string targetCode = RegionHelper.NormalizeIsoRegion(!string.IsNullOrWhiteSpace(initialRegion) ? initialRegion : ViewModel.SelectedRegion);
                var matched = regions.FirstOrDefault(r => string.Equals(r.Code, targetCode, StringComparison.OrdinalIgnoreCase));
                RegionDetailComboBox.SelectedValue = matched?.Code ?? targetCode;
            }
            finally
            {
                _isSynchronizingRegionDropdown = false;
            }
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            ComboBoxHelper.ApplyBackdropToVisualTree(this);
            _sceneHost?.Attach();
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
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (ArtworkImage != null) ArtworkImage.Source = null;
            if (TracklistListView != null) TracklistListView.ItemsSource = null;
            if (DiscographyRepeater != null) DiscographyRepeater.ItemsSource = null;
            if (CreditsRepeater != null) CreditsRepeater.ItemsSource = null;
            if (SimilarArtistsRepeater != null) SimilarArtistsRepeater.ItemsSource = null;
            if (VideosListView != null) VideosListView.ItemsSource = null;
            ViewModel.Cleanup();
        }

        private void ApplyViewModelToUi()
        {
            if (_isCleanedUp || ViewModel.Details == null) return;

            try
            {
                var d = ViewModel.Details;
                TitleText.Text = d.Name;
                TypeText.Text = string.IsNullOrWhiteSpace(d.ResultType) ? "Song" : d.ResultType;

                bool showArtistLink = !string.IsNullOrWhiteSpace(d.DisplayArtist) &&
                                      !string.Equals(d.ResultType, "Artist", StringComparison.OrdinalIgnoreCase);
                ArtistLinkButton.Content = d.DisplayArtist;
                ArtistLinkButton.Visibility = showArtistLink ? Visibility.Visible : Visibility.Collapsed;

                ReleaseDateText.Text = !string.IsNullOrWhiteSpace(d.DisplayYear) ? $"\u2022 {d.DisplayYear}" : string.Empty;
                DurationText.Text = !string.IsNullOrWhiteSpace(d.FormattedDuration) ? $"\u2022 {d.FormattedDuration}" : string.Empty;

                if (!string.IsNullOrWhiteSpace(d.HighResArtworkUrl) && Uri.TryCreate(d.HighResArtworkUrl, UriKind.Absolute, out var artUri))
                {
                    ArtworkImage.Source = new BitmapImage { DecodePixelWidth = 420, UriSource = artUri };
                }

                PopulateMetadataBadges(d);

                GenresText.Text = ViewModel.GenresText;
                GenresText.Visibility = string.IsNullOrWhiteSpace(ViewModel.GenresText) ? Visibility.Collapsed : Visibility.Visible;

                var metaParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(ViewModel.RecordLabelText)) metaParts.Add($"Label: {ViewModel.RecordLabelText}");
                if (!string.IsNullOrWhiteSpace(ViewModel.CountryAreaText)) metaParts.Add(ViewModel.CountryAreaText);
                LabelAndOriginText.Text = string.Join(" \u2022 ", metaParts);
                LabelAndOriginText.Visibility = metaParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                BioText.Text = ViewModel.BioSummary;

                // Preview & Music Video buttons (Option 2A)
                PlayPreviewButton.Visibility = d.HasPreview ? Visibility.Visible : Visibility.Collapsed;
                QueuePreviewButton.Visibility = d.HasPreview ? Visibility.Visible : Visibility.Collapsed;
                WatchVideoPreviewButton.Visibility = d.HasMusicVideoPreview ? Visibility.Visible : Visibility.Collapsed;
                PreviewAttributionText.Visibility = (d.HasPreview || d.HasMusicVideoPreview || ViewModel.MusicVideos.Any(v => v.HasMusicVideoPreview))
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                UpdateLibraryButtonStatus();
                PopulateRegionDropdown(ViewModel.SelectedRegion);
                BuildListenOnSection();

                // SelectorBar collections
                TracklistListView.ItemsSource = ViewModel.TracklistItems;
                DiscographyRepeater.ItemsSource = ViewModel.DiscographyAlbums;
                DiscographySection.Visibility = ViewModel.DiscographyAlbums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                CreditsRepeater.ItemsSource = ViewModel.Credits;
                CreditSourcesText.Text = ViewModel.CreditSourcesLabel;
                CreditSourcesText.Visibility = string.IsNullOrWhiteSpace(ViewModel.CreditSourcesLabel)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                SimilarArtistsRepeater.ItemsSource = ViewModel.SimilarArtists;
                VideosListView.ItemsSource = ViewModel.MusicVideos;
                VideosListView.Visibility = ViewModel.MusicVideos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                PopulateLyricsSection();
                PopulateReleaseMetaCard(d);

                bool hasTracks = ViewModel.TracklistItems.Count > 0 || ViewModel.DiscographyAlbums.Count > 0;
                bool hasCredits = ViewModel.Credits.Count > 0;
                bool hasLyrics = ViewModel.Lyrics?.HasAnyLyrics == true;
                bool hasSimilar = ViewModel.SimilarArtists.Count > 0;
                bool hasVideosOrMeta = ViewModel.MusicVideos.Count > 0 || !string.IsNullOrWhiteSpace(ViewModel.IsrcText) || !string.IsNullOrWhiteSpace(ViewModel.ReleaseDateText);

                TracksSelectorItem.Visibility = hasTracks ? Visibility.Visible : Visibility.Collapsed;
                CreditsSelectorItem.Visibility = hasCredits ? Visibility.Visible : Visibility.Collapsed;
                LyricsSelectorItem.Visibility = hasLyrics ? Visibility.Visible : Visibility.Collapsed;
                SimilarSelectorItem.Visibility = hasSimilar ? Visibility.Visible : Visibility.Collapsed;
                VideosSelectorItem.Visibility = hasVideosOrMeta ? Visibility.Visible : Visibility.Collapsed;

                DetailsSelectorBar.Visibility = (hasTracks || hasCredits || hasLyrics || hasSimilar || hasVideosOrMeta)
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                var current = DetailsSelectorBar.SelectedItem;
                if (current == null || current.Visibility == Visibility.Collapsed)
                {
                    var target = hasTracks ? TracksSelectorItem
                        : hasLyrics ? LyricsSelectorItem
                        : hasCredits ? CreditsSelectorItem
                        : hasSimilar ? SimilarSelectorItem
                        : hasVideosOrMeta ? VideosSelectorItem
                        : null;
                    if (target != null)
                    {
                        DetailsSelectorBar.SelectedItem = target;
                    }
                }
                UpdateSelectorPanels(DetailsSelectorBar.SelectedItem);
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.ApplyViewModelToUi] Error: {ex}");
            }
        }

        private void PopulateMetadataBadges(MusicApiTrack d)
        {
            MetadataBadgesPanel.Children.Clear();
            var pills = new List<string>();
            if (!string.IsNullOrWhiteSpace(d.Isrc)) pills.Add($"ISRC: {d.Isrc}");
            if (d.TrackCount is > 0) pills.Add($"{d.TrackCount} Tracks");
            if (d.FanCount is > 0) pills.Add($"{d.FanCount:N0} Fans");
            if (d.ExplicitLyrics) pills.Add("Explicit");
            if (d.HasMusicVideoPreview) pills.Add("1080p Video Preview");

            foreach (var p in pills)
            {
                MetadataBadgesPanel.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = ThemeResourceHelper.GetThemeBrush("LayerFillColorDefaultBrush"),
                    BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = p,
                        FontSize = 12,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    }
                });
            }

            MetadataBadgesPanel.Visibility = pills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BuildListenOnSection()
        {
            ProvidersContainer.Children.Clear();

            if (ViewModel.LocalMatch != null)
            {
                ProvidersContainer.Children.Add(BuildLocalAudioCard(ViewModel.LocalMatch));
            }

            var links = ViewModel.StreamingLinks;
            if (links == null || links.Count == 0)
            {
                ProvidersContainer.Children.Add(new TextBlock
                {
                    Text = "Resolving streaming platform links...",
                    FontSize = 13,
                    Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                });
                return;
            }

            var wrap = new WrapPanel { HorizontalSpacing = 10, VerticalSpacing = 10 };
            foreach (var link in links)
            {
                var btn = new Button
                {
                    Padding = new Thickness(12, 8, 14, 8),
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeResourceHelper.GetThemeBrush("ControlFillColorDefaultBrush"),
                    BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1)
                };
                SpringAnimationHelper.SetEnableHoverSpring(btn, true);
                AutomationProperties.SetName(btn, $"Listen on {link.ServiceName}");
                ToolTipService.SetToolTip(btn, link.IsCanonical ? $"Open directly on {link.ServiceName}" : $"Search on {link.ServiceName}");

                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, IsHitTestVisible = false };
                if (Uri.TryCreate(link.IconUrl, UriKind.Absolute, out var iconUri))
                {
                    row.Children.Add(new Image
                    {
                        Source = new BitmapImage(iconUri) { DecodePixelWidth = 36 },
                        Width = 20,
                        Height = 20,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform
                    });
                }

                var textStack = new StackPanel { Spacing = 0 };
                textStack.Children.Add(new TextBlock
                {
                    Text = link.ServiceName,
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = link.IsCanonical ? "Direct Link" : "Search",
                    FontSize = 11,
                    Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                });
                row.Children.Add(textStack);
                btn.Content = row;

                var captured = link;
                btn.Click += async (_, _) =>
                {
                    try
                    {
                        await LaunchPlatformLinkAsync(captured);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"LaunchPlatformLinkAsync error: {ex.Message}");
                    }
                };
                wrap.Children.Add(btn);
            }

            ProvidersContainer.Children.Add(wrap);
        }

        private Button BuildLocalAudioCard(MediaItem match)
        {
            var card = new Button
            {
                Style = ThemeResourceHelper.TryGetResource<Style>("DefaultButtonStyle", out var ds) ? ds : null,
                Background = ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(8),
                BorderBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            SpringAnimationHelper.SetEnableHoverSpring(card, true);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, IsHitTestVisible = false };
            row.Children.Add(new FontIcon
            {
                Glyph = "\uE768",
                FontSize = 20,
                Foreground = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            });

            var textCol = new StackPanel { Spacing = 2 };
            textCol.Children.Add(new TextBlock
            {
                Text = "Play Local Audio File",
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            textCol.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrWhiteSpace(match.Artist) ? $"{match.Title} \u2022 {match.Artist}" : match.Title,
                FontSize = 12,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
            });
            row.Children.Add(textCol);
            card.Content = row;

            card.Click += (_, _) =>
            {
                try
                {
                    AppServices.PlaybackViewModel.PlayTrack(match);
                }
                catch (Exception ex)
                {
                    LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.PlayLocal] Error: {ex.Message}");
                }
            };
            return card;
        }

        private void PopulateLyricsSection()
        {
            OpenGeniusLyricsButton.Visibility = !string.IsNullOrWhiteSpace(ViewModel.GeniusUrl)
                ? Visibility.Visible
                : Visibility.Collapsed;

            var lyrics = ViewModel.Lyrics;
            if (lyrics == null || !lyrics.HasAnyLyrics)
            {
                LyricsBodyText.Text = string.Empty;
                SyncedLyricsToggle.Visibility = Visibility.Collapsed;
                return;
            }

            if (lyrics.IsInstrumental)
            {
                LyricsSourceLabel.Text = "Instrumental Track (LRCLIB)";
                LyricsBodyText.Text = "This recording is marked as instrumental.";
                SyncedLyricsToggle.Visibility = Visibility.Collapsed;
                return;
            }

            LyricsSourceLabel.Text = $"Lyrics provided by {lyrics.Source}";
            SyncedLyricsToggle.Visibility = lyrics.HasSyncedLyrics && lyrics.HasPlainLyrics
                ? Visibility.Visible
                : Visibility.Collapsed;
            SyncedLyricsToggle.IsChecked = ViewModel.ShowSyncedLyrics && lyrics.HasSyncedLyrics;

            bool showSynced = ViewModel.ShowSyncedLyrics && lyrics.HasSyncedLyrics;
            LyricsBodyText.Text = showSynced
                ? (lyrics.SyncedLyrics ?? string.Empty)
                : (lyrics.PlainLyrics ?? lyrics.SyncedLyrics ?? string.Empty);
        }

        private void PopulateReleaseMetaCard(MusicApiTrack d)
        {
            ReleaseMetaStack.Children.Clear();
            void AddRow(string label, string? val)
            {
                if (string.IsNullOrWhiteSpace(val)) return;
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new TextBlock { Text = label + ":", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13, Width = 130 });
                row.Children.Add(new TextBlock { Text = val, FontSize = 13, Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush"), IsTextSelectionEnabled = true });
                ReleaseMetaStack.Children.Add(row);
            }

            AddRow("Release Date", ViewModel.ReleaseDateText);
            AddRow("Record Label", ViewModel.RecordLabelText);
            AddRow("ISRC", ViewModel.IsrcText);
            AddRow("MusicBrainz ID", d.MusicBrainzId);
            AddRow("Origin / Active", ViewModel.CountryAreaText);
            AddRow("Catalog Storefront", ViewModel.SelectedRegion);

            ReleaseMetaCard.Visibility = ReleaseMetaStack.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateLibraryButtonStatus()
        {
            if (ViewModel.IsSaved)
            {
                LibraryButtonText.Text = string.IsNullOrWhiteSpace(ViewModel.SavedWatchlistCategory)
                    ? "In Music Library"
                    : ViewModel.SavedWatchlistCategory;
                LibraryIcon.Glyph = "\uE73E";
                RemoveLibraryItem.Visibility = Visibility.Visible;
            }
            else
            {
                LibraryButtonText.Text = "Save to Library";
                LibraryIcon.Glyph = "\uE710";
                RemoveLibraryItem.Visibility = Visibility.Collapsed;
            }
        }

        private void OnLibraryFlyoutOpening(object sender, object e)
        {
            RemoveLibraryItem.Visibility = ViewModel.IsSaved ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnSaveLibraryCategoryClick(object sender, RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem item && item.Tag is string category)
            {
                ViewModel.SaveToLibrary(category);
            }
        }

        private void OnRemoveFromLibraryClick(object sender, RoutedEventArgs e)
        {
            ViewModel.RemoveFromLibrary();
        }

        private async void RegionDetailComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            try
            {
                if (_isSynchronizingRegionDropdown || _isCleanedUp) return;
                if (RegionDetailComboBox.SelectedValue is string code && !string.IsNullOrWhiteSpace(code))
                {
                    await ViewModel.ChangeRegionAsync(code);
                    if (!_isCleanedUp)
                    {
                        BuildListenOnSection();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"RegionDetailComboBox_SelectionChanged error: {ex.Message}");
            }
        }

        private void OnDetailsSelectorBarSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            UpdateSelectorPanels(sender.SelectedItem);
        }

        private void UpdateSelectorPanels(SelectorBarItem? selected)
        {
            TracksPanel.Visibility = selected == TracksSelectorItem ? Visibility.Visible : Visibility.Collapsed;
            CreditsPanel.Visibility = selected == CreditsSelectorItem ? Visibility.Visible : Visibility.Collapsed;
            LyricsPanel.Visibility = selected == LyricsSelectorItem ? Visibility.Visible : Visibility.Collapsed;
            SimilarPanel.Visibility = selected == SimilarSelectorItem ? Visibility.Visible : Visibility.Collapsed;
            VideosPanel.Visibility = selected == VideosSelectorItem ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── ACTIONS ────────────────────────────────────────────────────────────────────────────

        private void OnPlayPreviewClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Details != null && ViewModel.Details.HasPreview)
            {
                PlayAudioPreview(ViewModel.Details);
            }
        }

        private void OnQueuePreviewClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Details != null && ViewModel.Details.HasPreview)
            {
                EnqueueAudioPreview(ViewModel.Details);
            }
        }

        private void OnWatchVideoPreviewClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Details != null && ViewModel.Details.HasMusicVideoPreview)
            {
                PlayVideoPreview(ViewModel.Details);
            }
        }

        private void OnWatchYouTubeClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Details == null) return;
            string q = string.IsNullOrWhiteSpace(ViewModel.Details.DisplayArtist)
                ? $"{ViewModel.Details.Name} official music video"
                : $"{ViewModel.Details.Name} {ViewModel.Details.DisplayArtist} official music video";
            string? ytRaw = ViewModel.Details.ExternalUrls?.YouTube;
            bool isSafeYt = !string.IsNullOrWhiteSpace(ytRaw) &&
                Uri.TryCreate(ytRaw.Trim(), UriKind.Absolute, out var ytUri) &&
                (string.Equals(ytUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(ytUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));
            string url = isSafeYt
                ? ytRaw!.Trim()
                : $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(q)}";
            Frame?.Navigate(typeof(StreamingYouTubePage), url);
        }

        private void OnVideoListItemPlayClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack video && video.HasMusicVideoPreview)
            {
                PlayVideoPreview(video);
            }
        }

        private async void OnVideoListItemStoreClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack video)
                {
                    string? url = video.MusicVideoUrl ?? video.ExternalUrls?.AppleMusic;
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        await LaunchUrlSafelyAsync(url);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OnVideoListItemStoreClick error: {ex.Message}");
            }
        }

        private void PlayAudioPreview(MusicApiTrack track)
        {
            if (!track.HasPreview) return;
            var item = new MediaItem
            {
                Id = !string.IsNullOrWhiteSpace(track.Id) ? track.Id : Guid.NewGuid().ToString(),
                Title = track.Name,
                Artist = track.DisplayArtist,
                Album = track.Album,
                PosterUrl = track.HighResArtworkUrl,
                SourcePath = track.PreviewUrl,
                Kind = MediaKind.Audio,
                Duration = TimeSpan.FromMilliseconds(track.DurationMs is > 0 ? track.DurationMs.Value : 30000)
            };
            AppServices.PlaybackViewModel.PlayTrack(item);
        }

        private void EnqueueAudioPreview(MusicApiTrack track)
        {
            if (!track.HasPreview) return;
            var item = new MediaItem
            {
                Id = !string.IsNullOrWhiteSpace(track.Id) ? track.Id : Guid.NewGuid().ToString(),
                Title = track.Name,
                Artist = track.DisplayArtist,
                Album = track.Album,
                PosterUrl = track.HighResArtworkUrl,
                SourcePath = track.PreviewUrl,
                Kind = MediaKind.Audio,
                Duration = TimeSpan.FromMilliseconds(track.DurationMs is > 0 ? track.DurationMs.Value : 30000)
            };
            AppServices.PlaybackViewModel.Enqueue(item);
        }

        private void PlayVideoPreview(MusicApiTrack track)
        {
            string? url = track.MusicVideoPreviewUrl;
            if (string.IsNullOrWhiteSpace(url)) return;

            var videoItem = new MediaItem
            {
                Id = !string.IsNullOrWhiteSpace(track.Id) ? $"mv_{track.Id}" : Guid.NewGuid().ToString(),
                Title = $"{track.Name} (30s Preview - courtesy of iTunes)",
                Artist = track.DisplayArtist,
                Album = track.Album,
                PosterUrl = track.HighResArtworkUrl,
                SourcePath = url,
                Kind = MediaKind.Video,
                Duration = TimeSpan.FromSeconds(30)
            };
            AppServices.PlaybackViewModel.PlayTrack(videoItem);

            if (App.MainWindowInstance != null)
            {
                App.MainWindowInstance.NavigateTo(typeof(VideoPage));
            }
            else
            {
                Frame?.Navigate(typeof(VideoPage));
            }
        }

        private void OnArtistLinkClicked(object sender, RoutedEventArgs e)
        {
            if (ViewModel.Details == null) return;
            string artistName = ViewModel.Details.DisplayArtist.Split(',', '&')[0].Trim();
            if (string.IsNullOrWhiteSpace(artistName)) return;

            var artistSeed = new MusicApiTrack
            {
                Id = ViewModel.Details.ArtistId ?? artistName,
                ArtistId = ViewModel.Details.ArtistId,
                Name = artistName,
                Artist = artistName,
                ArtworkUrl = ViewModel.Details.ArtworkUrl,
                ResultType = "Artist",
                ExternalUrls = new MusicApiExternalUrls
                {
                    AppleMusic = ViewModel.Details.ExternalUrls?.AppleMusic
                }
            };
            NavigateToDetails(artistSeed);
        }

        private void OnTracklistRowClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is MusicApiTrack clicked)
            {
                NavigateToDetails(clicked);
            }
        }

        private void OnTracklistPlayClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack t)
            {
                PlayAudioPreview(t);
            }
        }

        private void OnTracklistQueueClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack t)
            {
                EnqueueAudioPreview(t);
            }
        }

        private void OnRelatedMusicCardClicked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicApiTrack item)
            {
                NavigateToDetails(item);
            }
        }

        private void OnCreditPersonClicked(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is MusicCreditPerson person && !string.IsNullOrWhiteSpace(person.Name))
            {
                try
                {
                    var musicVm = AppServices.StreamingMusicViewModel;
                    musicVm.SearchFilter = person.FilterTarget;
                    musicVm.SearchQuery = person.Name;
                    musicVm.ActiveSearchQuery = person.Name;
                    musicVm.PerformSearchCommand.Execute(person.Name);
                    if (Frame != null && Frame.BackStack.Any(entry => entry.SourcePageType == typeof(StreamingMusicPage)))
                    {
                        while (Frame.CanGoBack && Frame.CurrentSourcePageType != typeof(StreamingMusicPage))
                        {
                            Frame.GoBack();
                        }
                    }
                    else if (App.MainWindowInstance != null)
                    {
                        App.MainWindowInstance.NavigateTo(typeof(StreamingMusicPage), isRootNavSwitch: true);
                    }
                    else
                    {
                        Frame?.Navigate(typeof(StreamingMusicPage));
                    }
                }
                catch (Exception ex)
                {
                    LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.OnCreditPersonClicked] Error: {ex.Message}");
                }
            }
        }

        private void OnSyncedLyricsToggleClick(object sender, RoutedEventArgs e)
        {
            ViewModel.ShowSyncedLyrics = SyncedLyricsToggle.IsChecked == true;
            PopulateLyricsSection();
        }

        private void OnCopyLyricsClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(LyricsBodyText.Text)) return;
            try
            {
                var pkg = new DataPackage();
                pkg.SetText(LyricsBodyText.Text);
                Clipboard.SetContent(pkg);
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        private async void OnOpenGeniusClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(ViewModel.GeniusUrl))
                {
                    await LaunchUrlSafelyAsync(ViewModel.GeniusUrl);
                }
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.OnOpenGeniusClick] Error: {ex.Message}");
            }
        }

        private void NavigateToDetails(MusicApiTrack target)
        {
            if ((DateTime.UtcNow - _lastNavClickTime).TotalMilliseconds < 450) return;
            _lastNavClickTime = DateTime.UtcNow;

            Frame?.Navigate(
                typeof(StreamingMusicDetailsPage),
                new MusicNavigationRequest { Track = target, Region = ViewModel.SelectedRegion },
                Helpers.ThemeHelper.GetDetailNavigationTransition());
        }

        private async Task LaunchPlatformLinkAsync(MusicStreamingLink link)
        {
            try
            {
                if (link.ServiceName.Equals("Spotify", StringComparison.OrdinalIgnoreCase) &&
                    !link.IsCanonical &&
                    ViewModel.Details != null)
                {
                    string itemType = ViewModel.Details.ResultType?.ToLowerInvariant() switch
                    {
                        "artist" => "artist",
                        "album" => "album",
                        "playlist" => "playlist",
                        _ => "track"
                    };
                    var (spNative, spWeb) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                        ViewModel.Details.Name,
                        itemType,
                        ViewModel.Details.DisplayArtist,
                        ViewModel.Details.Album,
                        link.Url,
                        ViewModel.Details.Isrc);
                    await StreamingRouter.LaunchStreamUriAsync(spNative, spWeb);
                    return;
                }

                await LaunchUrlSafelyAsync(link.Url);
            }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[StreamingMusicDetailsPage.LaunchPlatform] Error: {ex.Message}");
            }
        }

        private static async Task LaunchUrlSafelyAsync(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl)) return;
            string cleanUrl = StreamingRouter.CleanFallbackUrl(rawUrl);
            if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var safeUri) ||
                (!string.Equals(safeUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(safeUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var nativeUri = StreamingRouter.GetNativeUri(cleanUrl);
            await StreamingRouter.LaunchStreamUriAsync(nativeUri, cleanUrl);
        }
    }
}
