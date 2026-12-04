using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.Pages;

public sealed partial class NowPlayingPage : Page, IGlassyOverlayRefreshable
{
    public NowPlayingViewModel ViewModel { get; } = AppServices.NowPlayingViewModel;
    private readonly MusicStreamingService _musicService = new();
    private System.ComponentModel.PropertyChangedEventHandler? _viewModelPropertyChangedHandler;
    private bool _isMetadataModalTracked;

    public NowPlayingPage()
    {
        InitializeComponent();

        _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;

        this.Unloaded += OnPageUnloaded;
        this.SizeChanged += OnPageSizeChanged;

        ApplyAccentColor(ViewModel.AccentColor);
        SetupVisualizer();

        var track = AppServices.PlaybackViewModel.CurrentTrack;
        if (track != null)
        {
            LoadLyrics(track.SourcePath);
        }
        else
        {
            ShowNoLyrics();
        }
        UpdateEmptyState();
        UpdateResponsiveLayout(this.ActualWidth, this.ActualHeight);
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private double _lastLayoutWidth;
    private double _lastLayoutHeight;

    private void UpdateResponsiveLayout(double width, double height)
    {
        if (width <= 0 || ContentGrid == null) return;
        if (Math.Abs(width - _lastLayoutWidth) < 2.0 && Math.Abs(height - _lastLayoutHeight) < 2.0) return;
        _lastLayoutWidth = width;
        _lastLayoutHeight = height;

        bool isCompact = width < 768.0;
        double targetArtSize = isCompact ? Math.Clamp(Math.Min(width * 0.45, (height > 0 ? height : 600) * 0.40), 180.0, 280.0) : 340.0;

        if (HeroArtGrid != null)
        {
            HeroArtGrid.Width = targetArtSize;
            HeroArtGrid.Height = targetArtSize;
        }
        if (HeroAlbumArt != null)
        {
            HeroAlbumArt.Width = targetArtSize;
            HeroAlbumArt.Height = targetArtSize;
        }
        if (MetadataOverlay != null)
        {
            MetadataOverlay.Width = targetArtSize;
            MetadataOverlay.Height = targetArtSize;
        }
        if (AlbumArtContainer != null)
        {
            AlbumArtContainer.Margin = isCompact ? new Thickness(0, 0, 16, 0) : new Thickness(0, 0, 40, 0);
        }
        if (LyricsCard != null && height > 0)
        {
            LyricsCard.Height = isCompact ? Math.Clamp(height - targetArtSize - 180.0, 140.0, 240.0) : 240.0;
        }
        if (ContentGrid != null)
        {
            ContentGrid.Margin = isCompact ? new Thickness(16, 0, 16, 24) : new Thickness(32, 0, 32, 24);
        }
    }

    private void UpdateEmptyState()
    {
        if (IdleEmptyState == null || ContentGrid == null) return;
        bool isPlaying = AppServices.PlaybackViewModel.CurrentTrack != null;
        ContentGrid.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
        if (AmbientArtworkHost != null)
        {
            AmbientArtworkHost.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
        }
        IdleEmptyState.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnIdleOpenFileClick(object sender, RoutedEventArgs e)
    {
        _ = App.MainWindowInstance?.OpenFilePickerAndPlay();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NowPlayingViewModel.AccentColor))
        {
            ApplyAccentColor(ViewModel.AccentColor);
        }
        else if (e.PropertyName is nameof(NowPlayingViewModel.Title))
        {
            DispatcherQueue.TryEnqueue(UpdateEmptyState);
            var currentTrack = AppServices.PlaybackViewModel.CurrentTrack;
            if (currentTrack != null)
            {
                LoadLyrics(currentTrack.SourcePath);
            }
            else
            {
                ShowNoLyrics();
            }
        }
    }

    private void ApplyAccentColor(string hex)
    {
        var color = ColorHelper.FromHex(hex);
        HeroAlbumArt.Background = new SolidColorBrush(color);
        GradientStart.Color = color;
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (_viewModelPropertyChangedHandler == null)
        {
            _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        }
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        CleanupResources();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        CleanupResources();
    }

    private void CleanupResources()
    {
        this.SizeChanged -= OnPageSizeChanged;
        SetMetadataModalTracked(false);
        ThemeHelper.UpdateHostLiquidGlassLens(NowPlayingMetadataGlassHost, false);

        if (_viewModelPropertyChangedHandler != null)
        {
            ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
            _viewModelPropertyChangedHandler = null;
        }

        try
        {
            _visualizerTimer?.Stop();
        }
        catch { }

        try
        {
            if (this.Resources["AmbientAnimation"] is Microsoft.UI.Xaml.Media.Animation.Storyboard ambientStory)
            {
                ambientStory.Stop();
            }
        }
        catch { }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModelPropertyChangedHandler == null)
        {
            _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        }

        if (AppServices.PlaybackViewModel.IsPlaying)
        {
            _visualizerTimer?.Start();
        }

        UpdateEmptyState();
        PlayEntranceAnimation();

        try
        {
            if (this.Resources["AmbientAnimation"] is Microsoft.UI.Xaml.Media.Animation.Storyboard ambientStory)
            {
                ambientStory.Begin();
            }
        }
        catch { }
    }

    private void PlayEntranceAnimation()
    {
        try
        {
            if (AppServices.Settings.Current.ReduceMotion)
            {
                try
                {
                    var cv = ElementCompositionPreview.GetElementVisual(ContentGrid);
                    cv.Opacity = 1f;
                    var lv = ElementCompositionPreview.GetElementVisual(LyricsCard);
                    lv.Opacity = 1f;
                }
                catch { }
                ContentGrid.Opacity = 1.0;
                LyricsCard.Opacity = 1.0;
                return;
            }

            var contentVisual = ElementCompositionPreview.GetElementVisual(ContentGrid);
            var compositor = contentVisual.Compositor;

            // Main content fade + slide
            var easing = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.0f, 0.0f), new System.Numerics.Vector2(0.0f, 1.0f));

            var fadeIn = compositor.CreateScalarKeyFrameAnimation();
            fadeIn.InsertKeyFrame(0f, 0f);
            fadeIn.InsertKeyFrame(1f, 1f, easing);
            fadeIn.Duration = TimeSpan.FromMilliseconds(500);
            contentVisual.StartAnimation("Opacity", fadeIn);

            var slideUp = compositor.CreateVector3KeyFrameAnimation();
            slideUp.InsertKeyFrame(0f, new System.Numerics.Vector3(0, 40, 0));
            slideUp.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, easing);
            slideUp.Duration = TimeSpan.FromMilliseconds(600);
            contentVisual.StartAnimation("Offset", slideUp);

            // Album art — subtle scale-in
            try
            {
                var artVisual = ElementCompositionPreview.GetElementVisual(HeroAlbumArt);
                artVisual.CenterPoint = new System.Numerics.Vector3(170, 170, 0);
                var scaleIn = compositor.CreateVector3KeyFrameAnimation();
                scaleIn.InsertKeyFrame(0f, new System.Numerics.Vector3(0.9f));
                scaleIn.InsertKeyFrame(1f, new System.Numerics.Vector3(1f), easing);
                scaleIn.Duration = TimeSpan.FromMilliseconds(700);
                scaleIn.DelayTime = TimeSpan.FromMilliseconds(100);
                artVisual.StartAnimation("Scale", scaleIn);
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to animate album art: {ex.Message}");
            }

            // Lyrics card delayed entrance
            try
            {
                var lyricsVisual = ElementCompositionPreview.GetElementVisual(LyricsCard);
                var lyricsFade = compositor.CreateScalarKeyFrameAnimation();
                lyricsFade.InsertKeyFrame(0f, 0f);
                lyricsFade.InsertKeyFrame(1f, 1f);
                lyricsFade.Duration = TimeSpan.FromMilliseconds(350);
                lyricsFade.DelayTime = TimeSpan.FromMilliseconds(300);

                var lyricsSlide = compositor.CreateVector3KeyFrameAnimation();
                lyricsSlide.InsertKeyFrame(0f, new System.Numerics.Vector3(0, 16, 0));
                lyricsSlide.InsertKeyFrame(1f, System.Numerics.Vector3.Zero);
                lyricsSlide.Duration = TimeSpan.FromMilliseconds(400);
                lyricsSlide.DelayTime = TimeSpan.FromMilliseconds(300);

                lyricsVisual.StartAnimation("Opacity", lyricsFade);
                lyricsVisual.StartAnimation("Offset", lyricsSlide);
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to animate lyrics card: {ex.Message}");
                LyricsCard.Opacity = 1.0;
            }
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to animate NowPlayingPage entrance: {ex.Message}");
            ContentGrid.Opacity = 1.0;
            LyricsCard.Opacity = 1.0;
        }
    }

    public void RefreshGlassyOverlays()
    {
        if (MetadataOverlay == null || NowPlayingMetadataGlassHost == null) return;
        if (MetadataOverlay.Visibility == Visibility.Visible)
        {
            ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, NowPlayingMetadataGlassHost, isFullscreenVideo: false);
        }
        else
        {
            ThemeHelper.UpdateHostLiquidGlassLens(NowPlayingMetadataGlassHost, false);
        }
    }

    private void SetMetadataModalTracked(bool tracked)
    {
        if (_isMetadataModalTracked == tracked) return;
        _isMetadataModalTracked = tracked;
        if (tracked)
        {
            LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.IncrementInPageModalOpen();
        }
        else
        {
            LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.DecrementInPageModalOpen();
        }
    }

    public async Task ToggleMetadataOverlay()
    {
        try
        {
            try
            {
                if (MetadataOverlay.Visibility == Visibility.Visible)
                {
                    MetadataOverlay.Visibility = Visibility.Collapsed;
                    ThemeHelper.UpdateHostLiquidGlassLens(NowPlayingMetadataGlassHost, false);
                    SetMetadataModalTracked(false);
                }
                else
                {
                    SetMetadataModalTracked(true);
                    MetadataOverlay.Visibility = Visibility.Visible;
                    ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, NowPlayingMetadataGlassHost, isFullscreenVideo: false);
                    InternetMetadataPanel.Children.Clear();

                    var title = ViewModel.Title ?? "";
                    var artist = ViewModel.Artist ?? "";

                    if (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(artist))
                    {
                        var results = await _musicService.SearchTracksAsync($"{title} {artist}");
                        if (results != null && results.Count > 0)
                        {
                            var track = results[0];
                            RenderProviders(track.TrackName, track.ArtistName, track.CollectionName);
                        }
                        else
                        {
                            RenderProviders(title, artist, ViewModel.Album);
                        }
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in ToggleMetadataOverlay: {ex.Message}");
        }
    }

    private void RenderProviders(string trackName, string artistName, string? albumName = null)
    {
        InternetMetadataPanel.Children.Clear();

        // Warm up true Spotify deep link in background
        _ = LumiereMediaPlayer.Helpers.SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(trackName, "track", artistName, albumName);

        var header = new TextBlock
        {
            Text = "Listen on",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 18,
            Margin = new Thickness(0, 0, 0, 12)
        };
        InternetMetadataPanel.Children.Add(header);

        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var providers = new[]
        {
            new { Name = "Spotify", Icon = "https://storage.googleapis.com/pr-newsroom-wp/1/2018/11/Spotify_Logo_RGB_Green.png" },
            new { Name = "Apple Music", Icon = "https://upload.wikimedia.org/wikipedia/commons/thumb/d/df/Apple_Music_logo.svg/512px-Apple_Music_logo.svg.png" },
            new { Name = "YouTube Music", Icon = "https://upload.wikimedia.org/wikipedia/commons/thumb/6/69/YouTube_Music.svg/512px-YouTube_Music.svg.png" },
            new { Name = "Amazon Music", Icon = "https://upload.wikimedia.org/wikipedia/commons/thumb/a/a2/Amazon_Music_logo.svg/512px-Amazon_Music_logo.svg.png" },
            new { Name = "SoundCloud", Icon = "https://upload.wikimedia.org/wikipedia/commons/thumb/a/a2/SoundCloud_logo.svg/512px-SoundCloud_logo.svg.png" }
        };

        int col = 0;
        int row = 0;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        foreach (var p in providers)
        {
            var btn = new Button
            {
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                Background = ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };

            var contentPanel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };

            var img = new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(p.Icon)) { DecodePixelWidth = 48 },
                Width = 48,
                Height = 48,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform
            };

            var text = new TextBlock
            {
                Text = p.Name,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            contentPanel.Children.Add(img);
            contentPanel.Children.Add(text);
            btn.Content = contentPanel;

            var encodedTitle = Uri.EscapeDataString(trackName);
            var encodedArtist = Uri.EscapeDataString(artistName);
            var q = Uri.EscapeDataString(trackName + " " + artistName);
            string searchWebUrl = "";
            string deepLinkUrl = "";

            switch (p.Name.ToLower())
            {
                case "spotify":
                    // Spotify deep link is resolved dynamically on click and pre-warmed above
                    deepLinkUrl = $"spotify:search:{q}";
                    searchWebUrl = $"https://open.spotify.com/search/{q}";
                    break;
                case "apple music":
                    deepLinkUrl = $"musics://music.apple.com/search?term={q}";
                    searchWebUrl = $"https://music.apple.com/search?term={q}";
                    break;
                case "youtube music":
                    searchWebUrl = $"https://music.youtube.com/search?q={q}";
                    break;
                case "amazon music":
                    deepLinkUrl = $"amznmp3://search?q={q}";
                    searchWebUrl = $"https://music.amazon.com/search/{q}";
                    break;
                case "soundcloud":
                    searchWebUrl = $"https://soundcloud.com/search/sounds?q={q}";
                    break;
                case "tidal":
                    deepLinkUrl = $"tidal://search?q={q}";
                    searchWebUrl = $"https://listen.tidal.com/search?q={q}";
                    break;
                case "deezer":
                    deepLinkUrl = $"deezer://search/{q}";
                    searchWebUrl = $"https://www.deezer.com/search/{q}";
                    break;
                case "pandora":
                    searchWebUrl = $"https://www.pandora.com/search/{q}/all";
                    break;
                default:
                    string cleanName = p.Name.ToLower().Replace(" ", "");
                    searchWebUrl = $"https://{cleanName}.com/search?q={q}";
                    break;
            }

            btn.Click += async (s, args) =>
            {
                try
                {
                    if (p.Name.Equals("Spotify", StringComparison.OrdinalIgnoreCase))
                    {
                        var (spotifyNative, spotifyWeb) = await LumiereMediaPlayer.Helpers.SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                            trackName,
                            "track",
                            artistName,
                            albumName);
                        await LumiereMediaPlayer.Helpers.StreamingRouter.LaunchStreamUriAsync(spotifyNative, spotifyWeb);
                        return;
                    }

                    Uri? nativeUri = !string.IsNullOrEmpty(deepLinkUrl) ? new Uri(deepLinkUrl) : null;
                    await LumiereMediaPlayer.Helpers.StreamingRouter.LaunchStreamUriAsync(nativeUri, searchWebUrl);
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
            };

            Grid.SetColumn(btn, col);
            Grid.SetRow(btn, row);
            grid.Children.Add(btn);

            col++;
            if (col > 2) { col = 0; row++; grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
        }

        InternetMetadataPanel.Children.Add(grid);
    }

    private DispatcherTimer? _visualizerTimer;
    private readonly double[] _currentHeights = new double[16];
    private readonly double[] _targetHeights = new double[16];
    private readonly Visual?[] _barVisuals = new Visual?[16];
    private readonly float[] _lastBarScales = new float[16];
    private readonly Random _random = new();
    private double _visualizerPhase = 0;
    private long _lastLyricsSyncMs;

    private const float MaxVisualizerBarHeight = 60.0f;

    private void SetupVisualizer()
    {
        ResetVisualizerBars();
        _visualizerTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _visualizerTimer.Tick += OnVisualizerTimerTick;
        _visualizerTimer.Start();

        this.Loaded += (_, _) => ResetVisualizerBars();
        this.Unloaded += (s, e) =>
        {
            _visualizerTimer?.Stop();
            Array.Clear(_barVisuals, 0, _barVisuals.Length);
            if (_viewModelPropertyChangedHandler != null)
            {
                ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
            }
        };
    }

    private void ResetVisualizerBars()
    {
        for (int i = 0; i < 16; i++)
        {
            _currentHeights[i] = 6.0;
            _targetHeights[i] = 6.0;
            _lastBarScales[i] = -1f;
            SetBarHeightVisual(i, 6.0);
        }
    }

    private void SetBarHeightVisual(int index, double heightPx)
    {
        var rect = FindBarControl(index);
        if (rect == null)
        {
            return;
        }

        var visual = _barVisuals[index] ??= ElementCompositionPreview.GetElementVisual(rect);
        if (visual == null)
        {
            return;
        }

        // Anchor scale at bottom center (width=8, fixed layout height=60) to drive bars on GPU without XAML layout passes
        visual.CenterPoint = new System.Numerics.Vector3(4f, MaxVisualizerBarHeight, 0f);
        float scaleY = Math.Clamp((float)(heightPx / MaxVisualizerBarHeight), 6f / MaxVisualizerBarHeight, 1f);
        if (MathF.Abs(scaleY - _lastBarScales[index]) > 0.008f)
        {
            visual.Scale = new System.Numerics.Vector3(1f, scaleY, 1f);
            _lastBarScales[index] = scaleY;
        }
    }

    private void OnVisualizerTimerTick(object? sender, object e)
    {
        var isPlaying = AppServices.PlaybackViewModel.IsPlaying;
        if (!isPlaying)
        {
            for (int i = 0; i < 16; i++)
            {
                if (Math.Abs(_currentHeights[i] - 6.0) > 0.1 || _lastBarScales[i] > (6.5f / MaxVisualizerBarHeight))
                {
                    _currentHeights[i] = 6.0;
                    _targetHeights[i] = 6.0;
                    SetBarHeightVisual(i, 6.0);
                }
            }
            return;
        }

        long nowMs = Environment.TickCount64;
        if (_lyrics.Count > 0 && nowMs - _lastLyricsSyncMs >= 150)
        {
            _lastLyricsSyncMs = nowMs;
            try
            {
                var position = AppServices.PlaybackViewModel.Session.MediaPlayer.Position;
                UpdateLyricsHighlight(position);
            }
            catch { }
        }

        var volume = AppServices.PlaybackViewModel.Volume / 100.0;
        if (volume < 0.1) volume = 0.1;

        _visualizerPhase += 0.15;

        for (int i = 0; i < 16; i++)
        {
            double sineWave = Math.Sin(_visualizerPhase + (i * 0.5)) * Math.Cos(_visualizerPhase * 0.7 - (i * 0.3));
            double noise = _random.NextDouble();
            double frequencyWeight;

            if (i < 4)
            {
                frequencyWeight = 48.0 + (noise * 12.0);
            }
            else if (i < 10)
            {
                frequencyWeight = 32.0 + (noise * 24.0);
            }
            else
            {
                frequencyWeight = 16.0 + (noise * 36.0);
            }

            double target = 6.0 + Math.Max(0.0, (sineWave + 1.0) / 2.0 * frequencyWeight * volume);
            _targetHeights[i] = Math.Min(MaxVisualizerBarHeight, target);

            _currentHeights[i] += (_targetHeights[i] - _currentHeights[i]) * 0.22;
            SetBarHeightVisual(i, _currentHeights[i]);
        }
    }

    private Microsoft.UI.Xaml.Shapes.Rectangle? FindBarControl(int index)
    {
        return index switch
        {
            0 => Bar0,
            1 => Bar1,
            2 => Bar2,
            3 => Bar3,
            4 => Bar4,
            5 => Bar5,
            6 => Bar6,
            7 => Bar7,
            8 => Bar8,
            9 => Bar9,
            10 => Bar10,
            11 => Bar11,
            12 => Bar12,
            13 => Bar13,
            14 => Bar14,
            15 => Bar15,
            _ => null
        };
    }

    // ── Synced Lyrics Parser & Synchronization Logic ──────────────────

    public class LyricLine
    {
        public TimeSpan Timestamp { get; set; }
        public string Text { get; set; } = string.Empty;
        public string Translation { get; set; } = string.Empty;
        public Visibility HasTranslation => string.IsNullOrEmpty(Translation) ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<LyricLine> _lyrics = new();
    private int _currentLyricIndex = -1;

    private void LoadLyrics(string? audioPath)
    {
        _lyrics.Clear();
        _currentLyricIndex = -1;

        if (LyricsListView != null)
        {
            LyricsListView.ItemsSource = null;
        }

        try
        {
            if (string.IsNullOrEmpty(audioPath) || !File.Exists(audioPath))
            {
                ShowNoLyrics();
                return;
            }

            string lrcPath = Path.ChangeExtension(audioPath, ".lrc");
            if (!File.Exists(lrcPath))
            {
                ShowNoLyrics();
                return;
            }

            var lines = File.ReadAllLines(lrcPath);
            var tempLyrics = new List<LyricLine>();

            // Matches [mm:ss.xx] or [mm:ss:xx] or [h:mm:ss.xx]
            var lrcRegex = new Regex(@"^\[(\d+):(\d+)(?:[.:](\d+))?\](.*)$");

            foreach (var line in lines)
            {
                var match = lrcRegex.Match(line.Trim());
                if (match.Success)
                {
                    int min = int.Parse(match.Groups[1].Value);
                    int sec = int.Parse(match.Groups[2].Value);
                    int ms = 0;
                    if (match.Groups[3].Success)
                    {
                        string msStr = match.Groups[3].Value;
                        if (msStr.Length == 2) ms = int.Parse(msStr) * 10;
                        else if (msStr.Length == 3) ms = int.Parse(msStr);
                    }

                    string text = match.Groups[4].Value.Trim();
                    var timestamp = new TimeSpan(0, 0, min, sec, ms);
                    tempLyrics.Add(new LyricLine { Timestamp = timestamp, Text = text });
                }
            }

            if (tempLyrics.Count > 0)
            {
                _lyrics = tempLyrics.OrderBy(l => l.Timestamp).ToList();
                if (LyricsListView != null)
                {
                    LyricsListView.ItemsSource = _lyrics;
                    LyricsListView.Visibility = Visibility.Visible;
                }
                if (NoLyricsPlaceholder != null)
                {
                    NoLyricsPlaceholder.Visibility = Visibility.Collapsed;
                }
                if (TranslateLyricsButton != null)
                {
                    TranslateLyricsButton.Visibility = Visibility.Visible;
                }
            }
            else
            {
                ShowNoLyrics();
            }
        }
        catch
        {
            ShowNoLyrics();
        }
    }

    private void ShowNoLyrics()
    {
        if (LyricsListView != null)
        {
            LyricsListView.Visibility = Visibility.Collapsed;
        }
        if (NoLyricsPlaceholder != null)
        {
            NoLyricsPlaceholder.Visibility = Visibility.Visible;
        }
        if (TranslateLyricsButton != null)
        {
            TranslateLyricsButton.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnTranslateLyricsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                if (_lyrics == null || _lyrics.Count == 0) return;

                bool hasAnyTranslation = _lyrics.Any(l => !string.IsNullOrEmpty(l.Translation));
                if (hasAnyTranslation)
                {
                    foreach (var line in _lyrics)
                    {
                        line.Translation = string.Empty;
                    }
                    if (LyricsListView != null)
                    {
                        LyricsListView.ItemsSource = null;
                        LyricsListView.ItemsSource = _lyrics;
                    }
                    return;
                }

                if (TranslateLyricsButton != null)
                {
                    TranslateLyricsButton.IsEnabled = false;
                }

                try
                {
                    var rawLines = _lyrics.Select(l => l.Text).ToList();
                    var targetLang = AppServices.Settings.Current.AiTranslationTargetLanguage;
                    var currentTrack = AppServices.PlaybackViewModel.CurrentTrack;
                    var currentTrackId = !string.IsNullOrWhiteSpace(currentTrack?.Id)
                        ? currentTrack.Id
                        : $"lyrics_{string.Concat(rawLines.Take(3)).GetHashCode():X8}";

                    var translations = await Services.AiAssistantService.TranslateLyricsAsync(currentTrackId, rawLines, targetLang);

                    // Ensure track has not changed during async translation
                    if (AppServices.PlaybackViewModel.CurrentTrack?.Id != currentTrack?.Id || _lyrics == null)
                    {
                        return;
                    }

                    if (translations != null && translations.Count == _lyrics.Count)
                    {
                        for (int i = 0; i < _lyrics.Count; i++)
                        {
                            _lyrics[i].Translation = translations[i];
                        }
                    }

                    if (LyricsListView != null)
                    {
                        LyricsListView.ItemsSource = null;
                        LyricsListView.ItemsSource = _lyrics;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Translation failed: {ex.Message}");
                }
                finally
                {
                    if (TranslateLyricsButton != null)
                    {
                        TranslateLyricsButton.IsEnabled = true;
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}"); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnTranslateLyricsClick: {ex.Message}");
        }
    }

    private void UpdateLyricsHighlight(TimeSpan position)
    {
        if (_lyrics.Count == 0 || LyricsListView == null || LyricsListView.Visibility != Visibility.Visible) return;

        int activeIndex = -1;
        for (int i = 0; i < _lyrics.Count; i++)
        {
            if (_lyrics[i].Timestamp <= position)
            {
                activeIndex = i;
            }
            else
            {
                break;
            }
        }

        if (activeIndex == -1) activeIndex = 0;

        if (activeIndex != _currentLyricIndex)
        {
            _currentLyricIndex = activeIndex;

            // Trigger container updates to style items
            for (int i = 0; i < _lyrics.Count; i++)
            {
                var container = LyricsListView.ContainerFromIndex(i) as ListViewItem;
                if (container != null)
                {
                    StyleLyricItem(container, i == activeIndex);
                }
            }

            // Scroll the active line to the top of list view viewport
            try
            {
                LyricsListView.ScrollIntoView(_lyrics[activeIndex], ScrollIntoViewAlignment.Leading);
            }
            catch { }
        }
    }

    private void OnLyricsLineClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LyricLine line)
        {
            try
            {
                AppServices.PlaybackViewModel.Session.MediaPlayer.Position = line.Timestamp;
            }
            catch { }
        }
    }

    private void StyleLyricItem(DependencyObject container, bool isActive)
    {
        var textBlock = FindVisualChild<TextBlock>(container);
        if (textBlock != null)
        {
            if (isActive)
            {
                textBlock.Foreground = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush");
                textBlock.Opacity = 1.0;
                textBlock.FontSize = 16;
                textBlock.FontWeight = Microsoft.UI.Text.FontWeights.Bold;
            }
            else
            {
                textBlock.Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush");
                textBlock.Opacity = 0.4;
                textBlock.FontSize = 13;
                textBlock.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject obj) where T : DependencyObject
    {
        if (obj == null) return null;
        try
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            {
                var child = VisualTreeHelper.GetChild(obj, i);
                if (child is T t)
                {
                    return t;
                }
                var childOfChild = FindVisualChild<T>(child);
                if (childOfChild != null)
                {
                    return childOfChild;
                }
            }
        }
        catch { }
        return null;
    }
}
