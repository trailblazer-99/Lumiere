using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Pages;

public sealed partial class NowPlayingPage : Page, ILumenOverlayRefreshable, IVideoStagePage
{
    private static readonly Regex LrcLineRegex = new(@"^\[(?:(\d+):)?(\d+):(\d+)(?:[.:](\d+))?\](.*)$", RegexOptions.Compiled);
    public NowPlayingViewModel ViewModel { get; } = AppServices.NowPlayingViewModel;
    private readonly IMusicStreamingService _musicService = AppServices.MusicStreamingService;
    private System.ComponentModel.PropertyChangedEventHandler? _viewModelPropertyChangedHandler;
    private System.ComponentModel.PropertyChangedEventHandler? _playbackPropertyChangedHandler;
    private EventHandler? _settingsChangedHandler;
    private string? _lastAutoTranslatedKey;
    private bool _isMetadataModalTracked;
    private bool _isNavigatedFrom;
    private CancellationTokenSource? _metadataLookupCts;
    private CancellationTokenSource? _inlineTmdbCts;
    private readonly HashSet<string> _inlineTmdbCheckedKeys = new(StringComparer.OrdinalIgnoreCase);
    private long _metadataLookupVersion;
    private LumenPageSceneHost? _sceneHost;

    public bool IsNavigatedFrom => _isNavigatedFrom;

    public bool IsHostingVideoOnScreen =>
        !_isNavigatedFrom &&
        AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true &&
        AppServices.PlaybackViewModel?.IsVideoPlayerActive == true;

    public Panel? GetVideoHostPanel() => NowPlayingVideoHost;

    public event EventHandler? VideoPlayerHostLayoutChanged;

    public NowPlayingPage()
    {
        InitializeComponent();
        _sceneHost = new LumenPageSceneHost(this, PageGlassUnderlayHost, () => ContentScrollViewer);

        AttachPageHandlers();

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
        ApplyMediaModeVisuals();
        UpdateResponsiveLayout(this.ActualWidth, this.ActualHeight, force: true);
    }

    private void AttachPageHandlers()
    {
        if (_viewModelPropertyChangedHandler == null)
        {
            _viewModelPropertyChangedHandler = OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        }
        if (_playbackPropertyChangedHandler == null && AppServices.PlaybackViewModel != null)
        {
            _playbackPropertyChangedHandler = OnPlaybackViewModelPropertyChanged;
            AppServices.PlaybackViewModel.PropertyChanged += _playbackPropertyChangedHandler;
        }
        this.Unloaded -= OnPageUnloaded;
        this.Unloaded += OnPageUnloaded;
        this.SizeChanged -= OnPageSizeChanged;
        this.SizeChanged += OnPageSizeChanged;
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
    }

    private double _lastLayoutWidth;
    private double _lastLayoutHeight;

    private void UpdateResponsiveLayout(double width, double height, bool force = false)
    {
        if (width <= 0 || ContentGrid == null) return;
        if (!force && Math.Abs(width - _lastLayoutWidth) < 2.0 && Math.Abs(height - _lastLayoutHeight) < 2.0) return;
        _lastLayoutWidth = width;
        _lastLayoutHeight = height;

        bool isStackedNarrow = width < 820.0;
        bool isCompact = width < 768.0;
        double effectiveWidth = Math.Min(width, 1180.0);
        double safeHeight = height > 0 ? height : 720.0;

        if (LeftStageColumnDef != null && RightInfoColumnDef != null && PrimaryRowDef != null && SecondaryRowDef != null)
        {
            if (isStackedNarrow)
            {
                PrimaryRowDef.Height = GridLength.Auto;
                SecondaryRowDef.Height = GridLength.Auto;
                ContentGrid.ColumnSpacing = 0;
                Grid.SetRow(LeftStageRoot, 0);
                Grid.SetColumn(LeftStageRoot, 0);
                Grid.SetColumnSpan(LeftStageRoot, 2);
                Grid.SetRow(TrackInfoPanel, 1);
                Grid.SetColumn(TrackInfoPanel, 0);
                Grid.SetColumnSpan(TrackInfoPanel, 2);
                LeftStageRoot.Margin = new Thickness(0, 0, 0, 20);
                TrackInfoPanel.VerticalAlignment = VerticalAlignment.Top;
            }
            else
            {
                PrimaryRowDef.Height = new GridLength(1, GridUnitType.Star);
                SecondaryRowDef.Height = GridLength.Auto;
                ContentGrid.ColumnSpacing = width < 980.0 ? 24.0 : 36.0;
                Grid.SetRow(LeftStageRoot, 0);
                Grid.SetColumn(LeftStageRoot, 0);
                Grid.SetColumnSpan(LeftStageRoot, 1);
                Grid.SetRow(TrackInfoPanel, 0);
                Grid.SetColumn(TrackInfoPanel, 1);
                Grid.SetColumnSpan(TrackInfoPanel, 1);
                LeftStageRoot.Margin = new Thickness(0);
                TrackInfoPanel.VerticalAlignment = VerticalAlignment.Center;
            }
        }

        double targetArtSize = isCompact
            ? Math.Clamp(Math.Min(effectiveWidth * 0.44, safeHeight * 0.36), 180.0, 260.0)
            : 340.0;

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

        double colWidthBudget = isStackedNarrow
            ? Math.Max(260.0, effectiveWidth - 40.0)
            : Math.Clamp((effectiveWidth - 96.0) * 0.48, 320.0, 540.0);
        double maxVideoHeight = isStackedNarrow
            ? Math.Clamp(safeHeight * 0.34, 155.0, 240.0)
            : Math.Clamp((safeHeight - 190.0) * 0.72, 180.0, 315.0);
        double targetVideoWidth = Math.Clamp(Math.Min(colWidthBudget, maxVideoHeight * 16.0 / 9.0), 260.0, 540.0);
        double targetVideoHeight = Math.Round(targetVideoWidth * 9.0 / 16.0);

        if (NowPlayingVideoContainer != null)
        {
            NowPlayingVideoContainer.Width = targetVideoWidth;
            NowPlayingVideoContainer.Height = targetVideoHeight;
        }
        if (NowPlayingVideoStagePanel != null)
        {
            NowPlayingVideoStagePanel.Width = targetVideoWidth;
        }
        if (MetadataOverlay != null)
        {
            if (ViewModel.IsVideo)
            {
                MetadataOverlay.Width = Math.Clamp(targetVideoWidth, 260.0, 440.0);
                MetadataOverlay.Height = Math.Clamp(targetVideoHeight + 44.0, 220.0, 340.0);
            }
            else
            {
                MetadataOverlay.Width = targetArtSize;
                MetadataOverlay.Height = targetArtSize;
            }
        }

        ApplyVideoPosterDimensions(isStackedNarrow || isCompact);

        double lowerCardHeight = isStackedNarrow
            ? Math.Clamp(safeHeight - (ViewModel.IsVideo ? targetVideoHeight : targetArtSize) - 240.0, 140.0, 240.0)
            : (ViewModel.IsVideo ? Math.Clamp(safeHeight - 360.0, 150.0, 300.0) : Math.Clamp(safeHeight - 360.0, 180.0, 240.0));
        if (LyricsCard != null)
        {
            LyricsCard.Height = lowerCardHeight;
        }
        if (VideoDetailsCard != null)
        {
            VideoDetailsCard.MaxHeight = lowerCardHeight;
        }

        if (ContentGrid != null)
        {
            // Reserve bottom clearance so cards and visualizer never clip behind the floating TransportBar.
            ContentGrid.Margin = isCompact ? new Thickness(16, 40, 16, 92) : new Thickness(32, 48, 32, 96);
        }

        if (IsHostingVideoOnScreen)
        {
            VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyVideoPosterDimensions(bool compact)
    {
        if (VideoPosterCard == null)
        {
            return;
        }

        CardOrientation orientation = AppServices.Settings?.Current?.CardOrientation ?? CardOrientation.Vertical;
        if (orientation == CardOrientation.Horizontal)
        {
            VideoPosterCard.Width = compact ? 120.0 : 152.0;
            VideoPosterCard.Height = compact ? 68.0 : 86.0;
        }
        else
        {
            VideoPosterCard.Width = compact ? 68.0 : 84.0;
            VideoPosterCard.Height = compact ? 102.0 : 126.0;
        }
    }

    private void RefreshArtworkVisuals()
    {
        var track = AppServices.PlaybackViewModel.CurrentTrack;
        CardOrientation orientation = AppServices.Settings?.Current?.CardOrientation ?? CardOrientation.Vertical;

        if (AmbientArtworkImage != null)
        {
            string? ambientUrl = ViewModel.ResolveAmbientArtworkUrl(orientation);
            AmbientArtworkImage.Source = track?.Artwork != null && string.IsNullOrWhiteSpace(ambientUrl)
                ? track.Artwork
                : ImageBindHelper.SafeImageFromUrl(ambientUrl, 360);
        }

        if (track?.IsVideo == true)
        {
            if (VideoPosterImage != null)
            {
                var (artUrl, preferEmbedded) = TransportMiniPosterHelper.ResolveArtworkSelection(track, orientation);
                if (string.IsNullOrWhiteSpace(artUrl) && orientation == CardOrientation.Horizontal && !string.IsNullOrWhiteSpace(track.EpisodeStillUrl))
                {
                    artUrl = track.EpisodeStillUrl;
                }

                ImageSource? posterSource = preferEmbedded
                    ? track.Artwork
                    : ImageBindHelper.SafeImageFromUrl(artUrl, orientation == CardOrientation.Horizontal ? 360 : 240);

                VideoPosterImage.Source = posterSource;
                VideoPosterImage.Visibility = posterSource != null ? Visibility.Visible : Visibility.Collapsed;
                if (VideoPosterFallbackIcon != null)
                {
                    VideoPosterFallbackIcon.Visibility = posterSource != null ? Visibility.Collapsed : Visibility.Visible;
                }
            }
            ApplyVideoPosterDimensions(this.ActualWidth > 0 && this.ActualWidth < 820.0);
        }
        else if (AlbumArtImage != null)
        {
            ImageSource? albumSource = track?.Artwork ?? ImageBindHelper.SafeImageFromUrl(track?.PosterUrl, 480);
            AlbumArtImage.Source = albumSource;
            AlbumArtImage.Visibility = albumSource != null ? Visibility.Visible : Visibility.Collapsed;
            if (AudioFallbackIcon != null)
            {
                AudioFallbackIcon.Visibility = albumSource != null ? Visibility.Collapsed : Visibility.Visible;
            }
        }
    }

    private void ApplyMediaModeVisuals()
    {
        bool isPlaying = AppServices.PlaybackViewModel.CurrentTrack != null;
        bool isVideo = isPlaying && ViewModel.IsVideo;
        bool hasLyrics = _lyrics != null && _lyrics.Count > 0;

        if (AlbumArtContainer != null)
        {
            AlbumArtContainer.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        }
        if (NowPlayingVideoStagePanel != null)
        {
            NowPlayingVideoStagePanel.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        }
        if (VideoPosterCard != null)
        {
            VideoPosterCard.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(
                VideoPosterCard,
                (isVideo && ViewModel.IsFilmOrSeries) ? "View online info & streaming details" : null);
        }
        if (MediaKindBadgeIcon != null)
        {
            MediaKindBadgeIcon.Glyph = isVideo ? "\uE714" : "\uE8D6";
        }
        if (LyricsCard != null)
        {
            LyricsCard.Visibility = (!isVideo || hasLyrics) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (VideoDetailsCard != null)
        {
            VideoDetailsCard.Visibility = (isVideo && !hasLyrics) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (AmbientArtworkHost != null)
        {
            AmbientArtworkHost.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
            AmbientArtworkHost.Opacity = isVideo ? 0.08 : 0.14;
        }

        UpdateAmbientStoryboardState(isVideo);
        RefreshArtworkVisuals();
        UpdateVisualizerTimerState();

        if (isVideo)
        {
            EnsurePlayerDocked();
        }
        else if (NowPlayingVideoHost != null && App.MainWindowInstance?.GlobalVideoPlayer?.Parent == NowPlayingVideoHost)
        {
            App.MainWindowInstance.UndockGlobalVideoPlayerToFloatingContainer(NowPlayingVideoHost);
        }

        UpdateResponsiveLayout(this.ActualWidth, this.ActualHeight, force: true);
    }

    private void UpdateAmbientStoryboardState(bool isVideo)
    {
        try
        {
            if (this.Resources["AmbientAnimation"] is Microsoft.UI.Xaml.Media.Animation.Storyboard ambientStory)
            {
                if (isVideo || _isNavigatedFrom || !Helpers.ThemeHelper.IsAnimationEnabled)
                {
                    ambientStory.Stop();
                }
                else if (AppServices.PlaybackViewModel.CurrentTrack != null && this.IsLoaded)
                {
                    ambientStory.Begin();
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UpdateVisualizerTimerState()
    {
        if (_visualizerTimer == null)
        {
            return;
        }

        bool shouldRun = !_isNavigatedFrom &&
                         AppServices.PlaybackViewModel.IsPlaying &&
                         (!ViewModel.IsVideo || _lyrics.Count > 0);
        if (shouldRun)
        {
            if (!_visualizerTimer.IsEnabled)
            {
                _visualizerTimer.Start();
            }
        }
        else if (_visualizerTimer.IsEnabled)
        {
            _visualizerTimer.Stop();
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

    private void OnOpenVideoPlayerClick(object sender, RoutedEventArgs e)
    {
        var track = AppServices.PlaybackViewModel.CurrentTrack;
        if (track?.IsVideo == true && App.MainWindowInstance != null)
        {
            AppServices.PlaybackViewModel.IsVideoPlayerActive = true;
            if (AppServices.VideoViewModel.CurrentVideo != track)
            {
                AppServices.VideoViewModel.CurrentVideo = track;
            }
            AppServices.VideoViewModel.ShowNoSourceOverlay = false;
            App.MainWindowInstance.NavigateTo(typeof(VideoPage));
        }
    }

    private void OnEnterFullscreenClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsVideo)
        {
            AppServices.PlaybackViewModel.IsVideoPlayerActive = true;
            App.MainWindowInstance?.ToggleFullscreen();
        }
    }

    private void OnVideoPosterTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (!ViewModel.IsFilmOrSeries)
        {
            return;
        }
        e.Handled = true;
        _ = ToggleMetadataOverlay();
    }

    private void OnToggleMetadataOverlayClick(object sender, RoutedEventArgs e)
    {
        _ = ToggleMetadataOverlay();
    }

    private void OnCloseMetadataOverlayClick(object sender, RoutedEventArgs e)
    {
        HideMetadataOverlay();
    }

    private void OnNowPlayingVideoHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsHostingVideoOnScreen)
        {
            VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnNowPlayingVideoHostLoaded(object sender, RoutedEventArgs e)
    {
        if (IsHostingVideoOnScreen)
        {
            EnsurePlayerDocked();
            VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private Windows.Foundation.Rect _lastVideoHostBounds;

    private void OnNowPlayingVideoHostLayoutUpdated(object? sender, object e)
    {
        if (IsHostingVideoOnScreen && NowPlayingVideoHost != null && NowPlayingVideoHost.IsLoaded && NowPlayingVideoHost.ActualWidth > 0)
        {
            try
            {
                var pt = NowPlayingVideoHost.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0));
                var bounds = new Windows.Foundation.Rect(pt.X, pt.Y, NowPlayingVideoHost.ActualWidth, NowPlayingVideoHost.ActualHeight);
                if (Math.Abs(bounds.X - _lastVideoHostBounds.X) < 0.5 &&
                    Math.Abs(bounds.Y - _lastVideoHostBounds.Y) < 0.5 &&
                    Math.Abs(bounds.Width - _lastVideoHostBounds.Width) < 0.5 &&
                    Math.Abs(bounds.Height - _lastVideoHostBounds.Height) < 0.5)
                {
                    return;
                }
                _lastVideoHostBounds = bounds;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            VideoPlayerHostLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void EnsurePlayerDocked()
    {
        if (!IsHostingVideoOnScreen || NowPlayingVideoHost == null)
        {
            return;
        }

        if (!this.IsLoaded || this.XamlRoot == null || !NowPlayingVideoHost.IsLoaded)
        {
            return;
        }

        var mainWin = App.MainWindowInstance;
        if (mainWin == null || mainWin.GlobalVideoPlayer == null)
        {
            return;
        }

        if ((mainWin.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (mainWin.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay) ||
            (mainWin.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
            (mainWin.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay) ||
            mainWin.CurrentPresentationMode == PresentationMode.Pip ||
            mainWin.IsFullscreenTransitioning)
        {
            return;
        }

        VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(NowPlayingVideoContainer, nameof(NowPlayingVideoContainer));
        VisualDiagnosticsHelper.EnsureElementBackgroundIsTransparent(NowPlayingVideoHost, nameof(NowPlayingVideoHost));
        mainWin.DockGlobalVideoPlayerToPageHost(NowPlayingVideoHost);
    }

    private void OnPlaybackViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaybackViewModel.IsPlaying) or nameof(PlaybackViewModel.IsVideoPlayerActive) or nameof(PlaybackViewModel.CurrentTrack))
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                UpdateVisualizerTimerState();
                if (e.PropertyName is nameof(PlaybackViewModel.IsVideoPlayerActive) or nameof(PlaybackViewModel.CurrentTrack))
                {
                    ApplyMediaModeVisuals();
                }
            });
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NowPlayingViewModel.AccentColor))
        {
            DispatcherQueue?.TryEnqueue(() => ApplyAccentColor(ViewModel.AccentColor));
        }
        else if (e.PropertyName is nameof(NowPlayingViewModel.Title) or nameof(NowPlayingViewModel.IsVideo))
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                HideMetadataOverlay();
                UpdateEmptyState();
                var currentTrack = AppServices.PlaybackViewModel.CurrentTrack;
                if (currentTrack != null)
                {
                    LoadLyrics(currentTrack.SourcePath);
                    _ = EnsureOnlineVideoDetailsAsync(currentTrack);
                }
                else
                {
                    ShowNoLyrics();
                }
                ApplyMediaModeVisuals();
            });
        }
        else if (e.PropertyName is nameof(NowPlayingViewModel.IsFilmOrSeries))
        {
            DispatcherQueue?.TryEnqueue(ApplyMediaModeVisuals);
        }
        else if (e.PropertyName is nameof(NowPlayingViewModel.PosterUrl) or nameof(NowPlayingViewModel.BackdropUrl))
        {
            DispatcherQueue?.TryEnqueue(RefreshArtworkVisuals);
        }
    }

    private void ApplyAccentColor(string hex)
    {
        var color = ColorHelper.FromHex(hex);
        if (HeroAlbumArt != null)
        {
            HeroAlbumArt.Background = new SolidColorBrush(color);
        }
        if (GradientStart != null)
        {
            GradientStart.Color = color;
        }
        ApplyFullscreenButtonContrast();
    }

    private void ApplyFullscreenButtonContrast()
    {
        try
        {
            var palette = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault());
            var accentBg = palette.Default;
            double luminance = (0.2126 * accentBg.R + 0.7152 * accentBg.G + 0.0722 * accentBg.B) / 255.0;
            var fg = luminance > 0.58 ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White;
            var fgBrush = new SolidColorBrush(fg);

            if (EnterFullscreenButton != null)
            {
                EnterFullscreenButton.Background = new SolidColorBrush(accentBg);
                EnterFullscreenButton.BorderBrush = new SolidColorBrush(palette.Light1);
                EnterFullscreenButton.BorderThickness = new Thickness(1);
                EnterFullscreenButton.Foreground = fgBrush;
            }
            if (EnterFullscreenIcon != null)
            {
                EnterFullscreenIcon.Foreground = fgBrush;
            }
            if (EnterFullscreenLabel != null)
            {
                EnterFullscreenLabel.Foreground = fgBrush;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _isNavigatedFrom = false;
        AttachPageHandlers();
        if (_settingsChangedHandler == null && AppServices.Settings != null)
        {
            _settingsChangedHandler = OnAppSettingsChanged;
            AppServices.Settings.SettingsChanged += _settingsChangedHandler;
        }
        ApplyLyricsTranslationPreference(triggerAutoTranslate: true);
        UpdateEmptyState();
        ApplyMediaModeVisuals();
        ApplyFullscreenButtonContrast();
        _ = EnsureOnlineVideoDetailsAsync(AppServices.PlaybackViewModel.CurrentTrack);
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _isNavigatedFrom = true;
        if (NowPlayingVideoHost != null)
        {
            App.MainWindowInstance?.UndockGlobalVideoPlayerToFloatingContainer(NowPlayingVideoHost);
        }
        CleanupResources();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        CleanupResources();
    }

    private void CleanupResources()
    {
        _sceneHost?.Detach();
        this.SizeChanged -= OnPageSizeChanged;
        try { _metadataLookupCts?.Cancel(); _metadataLookupCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _metadataLookupCts = null;
        try { _inlineTmdbCts?.Cancel(); _inlineTmdbCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _inlineTmdbCts = null;

        SetMetadataModalTracked(false);
        ThemeHelper.UpdateHostLumenLens(NowPlayingMetadataGlassHost, false);

        if (_viewModelPropertyChangedHandler != null)
        {
            ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
            _viewModelPropertyChangedHandler = null;
        }

        if (_playbackPropertyChangedHandler != null && AppServices.PlaybackViewModel != null)
        {
            AppServices.PlaybackViewModel.PropertyChanged -= _playbackPropertyChangedHandler;
            _playbackPropertyChangedHandler = null;
        }

        if (_settingsChangedHandler != null && AppServices.Settings != null)
        {
            AppServices.Settings.SettingsChanged -= _settingsChangedHandler;
            _settingsChangedHandler = null;
        }

        try
        {
            _visualizerTimer?.Stop();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            if (this.Resources["AmbientAnimation"] is Microsoft.UI.Xaml.Media.Animation.Storyboard ambientStory)
            {
                ambientStory.Stop();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        AttachPageHandlers();
        if (_settingsChangedHandler == null && AppServices.Settings != null)
        {
            _settingsChangedHandler = OnAppSettingsChanged;
            AppServices.Settings.SettingsChanged += _settingsChangedHandler;
        }

        ApplyLyricsTranslationPreference(triggerAutoTranslate: true);
        UpdateEmptyState();
        ApplyMediaModeVisuals();
        _sceneHost?.Attach();
        PlayEntranceAnimation();
        _ = EnsureOnlineVideoDetailsAsync(AppServices.PlaybackViewModel.CurrentTrack);
    }

    private async Task EnsureOnlineVideoDetailsAsync(MediaItem? track)
    {
        if (track == null || !track.IsVideo || track.IsFolder || _isNavigatedFrom)
        {
            return;
        }

        try
        {
            bool isPlaceholderDirector = VideoMetadataHelper.IsPlaceholderDirector(track.Director);
            bool isLikelyPersonal = VideoMetadataHelper.IsLikelyPersonalOrScreenRecording(track.Title, track.SourcePath);
            bool hasHttpPoster = !string.IsNullOrEmpty(track.PosterUrl) &&
                                 track.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);

            bool needsPersonalHeal = isLikelyPersonal &&
                                     (hasHttpPoster || isPlaceholderDirector || !string.IsNullOrEmpty(track.LogoUrl));
            bool needsOnlineDetails = !isLikelyPersonal &&
                                      (isPlaceholderDirector ||
                                       string.IsNullOrWhiteSpace(track.OfficialTitle) ||
                                       string.IsNullOrWhiteSpace(track.Director) ||
                                       !hasHttpPoster ||
                                       string.IsNullOrWhiteSpace(track.Description));

            if (!needsPersonalHeal && !needsOnlineDetails)
            {
                return;
            }

            string cacheKey = $"{track.Id}|{track.SourcePath}|{track.Title}";
            if (!isPlaceholderDirector && !_inlineTmdbCheckedKeys.Add(cacheKey))
            {
                return;
            }

            try { _inlineTmdbCts?.Cancel(); _inlineTmdbCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            var cts = new CancellationTokenSource();
            _inlineTmdbCts = cts;

            bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(track, AppServices.TmdbService);
            if (!updated || cts.IsCancellationRequested || _isNavigatedFrom)
            {
                return;
            }

            if (ReferenceEquals(AppServices.PlaybackViewModel.CurrentTrack, track))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (_isNavigatedFrom) return;
                    RefreshArtworkVisuals();
                    UpdateResponsiveLayout(this.ActualWidth, this.ActualHeight, force: true);
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[NowPlayingPage.EnsureOnlineVideoDetailsAsync] Error: {ex.Message}");
        }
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
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                ContentGrid.Opacity = 1.0;
                if (LyricsCard != null) LyricsCard.Opacity = 1.0;
                return;
            }

            var contentVisual = ElementCompositionPreview.GetElementVisual(ContentGrid);
            var compositor = contentVisual.Compositor;

            var easing = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.0f, 0.0f), new System.Numerics.Vector2(0.0f, 1.0f));

            var fadeIn = compositor.CreateScalarKeyFrameAnimation();
            fadeIn.InsertKeyFrame(0f, 0f);
            fadeIn.InsertKeyFrame(1f, 1f, easing);
            fadeIn.Duration = TimeSpan.FromMilliseconds(420);
            contentVisual.StartAnimation("Opacity", fadeIn);

            if (!ViewModel.IsVideo)
            {
                var slideUp = compositor.CreateVector3KeyFrameAnimation();
                slideUp.InsertKeyFrame(0f, new System.Numerics.Vector3(0, 32, 0));
                slideUp.InsertKeyFrame(1f, System.Numerics.Vector3.Zero, easing);
                slideUp.Duration = TimeSpan.FromMilliseconds(520);
                contentVisual.StartAnimation("Offset", slideUp);

                try
                {
                    var artVisual = ElementCompositionPreview.GetElementVisual(HeroAlbumArt);
                    float center = (float)((HeroAlbumArt.Width > 0 ? HeroAlbumArt.Width : 340.0) / 2.0);
                    artVisual.CenterPoint = new System.Numerics.Vector3(center, center, 0);
                    var scaleIn = compositor.CreateVector3KeyFrameAnimation();
                    scaleIn.InsertKeyFrame(0f, new System.Numerics.Vector3(0.92f));
                    scaleIn.InsertKeyFrame(1f, new System.Numerics.Vector3(1f), easing);
                    scaleIn.Duration = TimeSpan.FromMilliseconds(600);
                    scaleIn.DelayTime = TimeSpan.FromMilliseconds(80);
                    artVisual.StartAnimation("Scale", scaleIn);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Failed to animate album art: {ex.Message}");
                }
            }
            else
            {
                contentVisual.Offset = System.Numerics.Vector3.Zero;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to animate NowPlayingPage entrance: {ex.Message}");
            ContentGrid.Opacity = 1.0;
            if (LyricsCard != null) LyricsCard.Opacity = 1.0;
        }
    }

    public void RefreshLumenOverlays()
    {
        if (MetadataOverlay == null || NowPlayingMetadataGlassHost == null) return;
        if (MetadataOverlay.Visibility == Visibility.Visible)
        {
            ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, NowPlayingMetadataGlassHost, isFullscreenVideo: false);
        }
        else
        {
            ThemeHelper.UpdateHostLumenLens(NowPlayingMetadataGlassHost, false);
        }
    }

    private void SetMetadataModalTracked(bool tracked)
    {
        if (_isMetadataModalTracked == tracked) return;
        _isMetadataModalTracked = tracked;
        if (tracked)
        {
            LumiereMediaPlayer.Services.Display.LumenUiBackdropService.Instance.IncrementInPageModalOpen();
        }
        else
        {
            LumiereMediaPlayer.Services.Display.LumenUiBackdropService.Instance.DecrementInPageModalOpen();
        }
    }

    internal bool IsMetadataOverlayVisible => MetadataOverlay != null && MetadataOverlay.Visibility == Visibility.Visible;

    internal void HideMetadataOverlay()
    {
        try { _metadataLookupCts?.Cancel(); _metadataLookupCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _metadataLookupCts = null;

        if (MetadataOverlay != null && MetadataOverlay.Visibility == Visibility.Visible)
        {
            MetadataOverlay.Visibility = Visibility.Collapsed;
        }
        ThemeHelper.UpdateHostLumenLens(NowPlayingMetadataGlassHost, false);
        SetMetadataModalTracked(false);
    }

    public async Task ToggleMetadataOverlay()
    {
        try
        {
            if (MetadataOverlay.Visibility == Visibility.Visible)
            {
                HideMetadataOverlay();
                return;
            }

            SetMetadataModalTracked(true);
            MetadataOverlay.Visibility = Visibility.Visible;
            ThemeHelper.ApplyMetadataOverlayTheming(MetadataOverlay, NowPlayingMetadataGlassHost, isFullscreenVideo: false);
            InternetMetadataPanel.Children.Clear();

            var track = AppServices.PlaybackViewModel.CurrentTrack;
            if (track?.IsVideo == true)
            {
                await RenderVideoMetadataOverlayAsync(track);
                return;
            }

            var title = ViewModel.Title ?? "";
            var artist = ViewModel.Artist ?? "";

            if (!string.IsNullOrEmpty(title) || !string.IsNullOrEmpty(artist))
            {
                var results = await _musicService.SearchTracksAsync($"{title} {artist}");
                if (_isNavigatedFrom || MetadataOverlay.Visibility != Visibility.Visible || AppServices.PlaybackViewModel.CurrentTrack?.IsVideo == true)
                {
                    return;
                }
                if (results != null && results.Count > 0)
                {
                    var found = results[0];
                    RenderProviders(found.TrackName, found.ArtistName, found.CollectionName);
                }
                else
                {
                    RenderProviders(title, artist, ViewModel.Album);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in ToggleMetadataOverlay: {ex.Message}");
        }
    }

    private async Task RenderVideoMetadataOverlayAsync(MediaItem video)
    {
        long reqVer = Interlocked.Increment(ref _metadataLookupVersion);
        try { _metadataLookupCts?.Cancel(); _metadataLookupCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        var cts = new CancellationTokenSource();
        _metadataLookupCts = cts;

        InternetMetadataPanel.Children.Clear();
        InternetMetadataPanel.Children.Add(new TextBlock
        {
            Text = "Video Info",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 18,
            Margin = new Thickness(0, 0, 32, 0)
        });

        var loadingRing = new ProgressRing { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Left };
        InternetMetadataPanel.Children.Add(loadingRing);

        try
        {
            var tmdbService = AppServices.TmdbService;
            var (cleanTitle, year, isTvShow) = VideoMetadataHelper.CleanTitleAndExtractYear(video.Title, video.SourcePath);

            List<TmdbMedia>? results = null;
            if (!string.IsNullOrWhiteSpace(cleanTitle) && tmdbService != null)
            {
                if (isTvShow)
                {
                    results = await tmdbService.SearchTvShowsAsync(cleanTitle);
                    if (results == null || results.Count == 0)
                    {
                        results = await tmdbService.SearchMoviesAsync(cleanTitle, year);
                        if (results != null && results.Count > 0) isTvShow = false;
                    }
                }
                else
                {
                    results = await tmdbService.SearchMoviesAsync(cleanTitle, year);
                    if (results == null || results.Count == 0)
                    {
                        results = await tmdbService.SearchTvShowsAsync(cleanTitle);
                        if (results != null && results.Count > 0) isTvShow = true;
                    }
                }
            }

            if (cts.IsCancellationRequested || reqVer != Volatile.Read(ref _metadataLookupVersion))
            {
                return;
            }

            InternetMetadataPanel.Children.Remove(loadingRing);
            loadingRing.IsActive = false;

            var bestMatch = (results != null && results.Count > 0)
                ? VideoMetadataHelper.PickBestTmdbMatch(results, cleanTitle, year)
                : null;

            string? targetId = bestMatch != null
                ? (isTvShow ? $"tmdb_tv-{bestMatch.Id}" : $"tmdb_movie-{bestMatch.Id}")
                : (!string.IsNullOrWhiteSpace(cleanTitle) ? $"search:{(isTvShow ? "tv" : "movie")}:{cleanTitle}" : null);

            string displayTitle = !string.IsNullOrWhiteSpace(bestMatch?.DisplayTitle)
                ? bestMatch.DisplayTitle
                : ViewModel.Title;
            string? directorInfo = (!string.IsNullOrWhiteSpace(video.Director) && !VideoMetadataHelper.IsPlaceholderDirector(video.Director))
                ? $"Directed by {video.Director}"
                : null;
            string metaSub = bestMatch != null
                ? string.Join("  •  ", new[] { bestMatch.DisplayYear, $"★ {bestMatch.VoteAverage:0.0}", directorInfo }
                    .Where(s => !string.IsNullOrWhiteSpace(s)))
                : ViewModel.SecondaryInfoText;
            string overview = !string.IsNullOrWhiteSpace(bestMatch?.Overview)
                ? bestMatch.Overview
                : (ViewModel.HasDescription ? ViewModel.DisplayDescription : "Open Streaming Details for cast, trailers, and watch availability.");

            InternetMetadataPanel.Children.Add(new TextBlock
            {
                Text = displayTitle,
                FontSize = 15,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.WrapWholeWords
            });

            if (!string.IsNullOrWhiteSpace(metaSub))
            {
                InternetMetadataPanel.Children.Add(new TextBlock
                {
                    Text = metaSub,
                    FontSize = 12,
                    Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                });
            }

            InternetMetadataPanel.Children.Add(new TextBlock
            {
                Text = overview,
                FontSize = 12.5,
                LineHeight = 18,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxLines = 5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (!string.IsNullOrWhiteSpace(targetId))
            {
                var detailsBtn = new Button
                {
                    Content = "View Streaming Details",
                    Style = Application.Current.Resources.TryGetValue("AccentButtonStyle", out var st) && st is Style accentSt ? accentSt : null,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 4, 0, 0)
                };
                detailsBtn.Click += async (_, _) =>
                {
                    try
                    {
                        HideMetadataOverlay();
                        if (App.MainWindowInstance != null)
                        {
                            await App.MainWindowInstance.NavigateToStreamingDetailsAsync(targetId);
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                };
                InternetMetadataPanel.Children.Add(detailsBtn);
            }
        }
        catch (Exception ex)
        {
            if (_isNavigatedFrom || cts.IsCancellationRequested || reqVer != Volatile.Read(ref _metadataLookupVersion))
            {
                return;
            }
            InternetMetadataPanel.Children.Remove(loadingRing);
            InternetMetadataPanel.Children.Add(new TextBlock
            {
                Text = "Could not load online video details.",
                FontSize = 12,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
            });
            System.Diagnostics.Debug.WriteLine($"[NowPlayingPage.RenderVideoMetadataOverlayAsync] Error: {ex.Message}");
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
            Margin = new Thickness(0, 0, 32, 12)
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

            var q = Uri.EscapeDataString(trackName + " " + artistName);
            string searchWebUrl = "";
            string deepLinkUrl = "";

            switch (p.Name.ToLower())
            {
                case "spotify":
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
                default:
                    string cleanName = p.Name.ToLower().Replace(" ", "");
                    searchWebUrl = $"https://{cleanName}.com/search?q={q}";
                    break;
            }

            btn.Click += async (s, args) =>
            {
                try
                {
                    Uri? nativeUri = null;
                    if (p.Name.Equals("Spotify", StringComparison.OrdinalIgnoreCase))
                    {
                        var (spotifyNative, spotifyWeb) = await LumiereMediaPlayer.Helpers.SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                            trackName,
                            "track",
                            artistName,
                            albumName);
                        nativeUri = spotifyNative;
                        searchWebUrl = spotifyWeb;
                    }

                    bool launched = false;
                    if (nativeUri != null)
                    {
                        try { launched = await Windows.System.Launcher.LaunchUriAsync(nativeUri); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                    else if (!string.IsNullOrEmpty(deepLinkUrl))
                    {
                        try { launched = await Windows.System.Launcher.LaunchUriAsync(new Uri(deepLinkUrl)); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                    if (!launched && !string.IsNullOrEmpty(searchWebUrl))
                    {
                        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(searchWebUrl)); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            };

            Grid.SetColumn(btn, col);
            Grid.SetRow(btn, row);
            grid.Children.Add(btn);

            col++;
            if (col >= 3)
            {
                col = 0;
                row++;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
        }

        InternetMetadataPanel.Children.Add(grid);
    }

    // ── Visualizer Animation Logic ─────────────────────────────────────

    private DispatcherTimer _visualizerTimer = null!;
    private readonly Random _random = new();
    private readonly double[] _currentHeights = new double[16];
    private readonly double[] _targetHeights = new double[16];
    private readonly Visual?[] _barVisuals = new Visual?[16];
    private readonly float[] _lastBarScales = new float[16];
    private double _visualizerPhase = 0;
    private long _lastLyricsSyncMs = 0;
    private const float MaxVisualizerBarHeight = 60f;

    private void SetupVisualizer()
    {
        _visualizerTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33) // ~30 FPS responsive pulse
        };
        _visualizerTimer.Tick += OnVisualizerTimerTick;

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
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        if (ViewModel.IsVideo)
        {
            return;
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

    public class LyricLine : System.ComponentModel.INotifyPropertyChanged
    {
        public TimeSpan Timestamp { get; set; }
        public string Text { get; set; } = string.Empty;
        private string _translation = string.Empty;
        public string Translation
        {
            get => _translation;
            set
            {
                if (!string.Equals(_translation, value, StringComparison.Ordinal))
                {
                    _translation = value ?? string.Empty;
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Translation)));
                    PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasTranslation)));
                }
            }
        }
        public Visibility HasTranslation => string.IsNullOrEmpty(Translation) ? Visibility.Collapsed : Visibility.Visible;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    private List<LyricLine> _lyrics = new();
    private int _currentLyricIndex = -1;
    private int _lyricsLoadVersion;

    private void LoadLyrics(string? audioPath)
    {
        int version = Interlocked.Increment(ref _lyricsLoadVersion);
        _lyrics.Clear();
        _currentLyricIndex = -1;

        if (LyricsListView != null)
        {
            LyricsListView.ItemsSource = null;
        }

        if (string.IsNullOrEmpty(audioPath))
        {
            ShowNoLyrics();
            return;
        }

        _ = LoadLyricsAsync(audioPath, version);
    }

    private async Task LoadLyricsAsync(string audioPath, int version)
    {
        try
        {
            var parsed = await Task.Run(() =>
            {
                if (!File.Exists(audioPath)) return null;
                string lrcPath = Path.ChangeExtension(audioPath, ".lrc");
                if (!File.Exists(lrcPath)) return null;

                var lines = File.ReadAllLines(lrcPath);
                var tempLyrics = new List<LyricLine>();
                // Matches [mm:ss.xx], [mm:ss:xx], or [h:mm:ss.xx]

                foreach (var line in lines)
                {
                    var match = LrcLineRegex.Match(line.Trim());
                    if (!match.Success) continue;

                    int hours = 0;
                    if (match.Groups[1].Success && !int.TryParse(match.Groups[1].Value, out hours)) continue;
                    if (!int.TryParse(match.Groups[2].Value, out int min)) continue;
                    if (!int.TryParse(match.Groups[3].Value, out int sec)) continue;

                    int ms = 0;
                    if (match.Groups[4].Success)
                    {
                        string msStr = match.Groups[4].Value;
                        if (msStr.Length == 1 && int.TryParse(msStr, out int d1)) ms = d1 * 100;
                        else if (msStr.Length == 2 && int.TryParse(msStr, out int d2)) ms = d2 * 10;
                        else if (msStr.Length >= 3 && int.TryParse(msStr[..3], out int d3)) ms = d3;
                    }

                    string text = match.Groups[5].Value.Trim();
                    var timestamp = new TimeSpan(0, hours, min, sec, ms);
                    tempLyrics.Add(new LyricLine { Timestamp = timestamp, Text = text });
                }

                return tempLyrics.Count > 0 ? tempLyrics.OrderBy(l => l.Timestamp).ToList() : null;
            }).ConfigureAwait(false);

            void Apply()
            {
                if (_isNavigatedFrom || version != Volatile.Read(ref _lyricsLoadVersion)) return;

                if (parsed != null && parsed.Count > 0)
                {
                    _lyrics = parsed;
                    _lastAutoTranslatedKey = null;
                    if (LyricsListView != null)
                    {
                        LyricsListView.ItemsSource = _lyrics;
                        LyricsListView.Visibility = Visibility.Visible;
                    }
                    if (NoLyricsPlaceholder != null)
                    {
                        NoLyricsPlaceholder.Visibility = Visibility.Collapsed;
                    }
                    ApplyLyricsTranslationPreference(triggerAutoTranslate: true);
                }
                else
                {
                    ShowNoLyrics();
                }
            }

            if (DispatcherQueue != null)
            {
                if (DispatcherQueue.HasThreadAccess) Apply();
                else DispatcherQueue.TryEnqueue(Apply);
            }
        }
        catch
        {
            if (DispatcherQueue != null)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_isNavigatedFrom && version == Volatile.Read(ref _lyricsLoadVersion))
                    {
                        ShowNoLyrics();
                    }
                });
            }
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

    private void OnAppSettingsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            ApplyLyricsTranslationPreference(triggerAutoTranslate: true);
            RefreshArtworkVisuals();
            UpdateAmbientStoryboardState(ViewModel.IsVideo);
            ApplyFullscreenButtonContrast();
        });
    }

    private void ApplyLyricsTranslationPreference(bool triggerAutoTranslate)
    {
        bool enabled = AppServices.Settings?.Current?.AiLyricsTranslationEnabled == true;
        bool hasLyrics = _lyrics != null && _lyrics.Count > 0;

        if (TranslateLyricsButton != null)
        {
            TranslateLyricsButton.Visibility = (enabled && hasLyrics) ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!hasLyrics) return;

        if (!enabled)
        {
            _lastAutoTranslatedKey = null;
            bool hadTranslations = _lyrics!.Any(l => !string.IsNullOrEmpty(l.Translation));
            if (hadTranslations)
            {
                foreach (var line in _lyrics!)
                {
                    line.Translation = string.Empty;
                }
            }
            return;
        }

        if (triggerAutoTranslate)
        {
            _ = TranslateLoadedLyricsAsync();
        }
    }

    private async Task TranslateLoadedLyricsAsync()
    {
        if (_lyrics == null || _lyrics.Count == 0 ||
            AppServices.Settings?.Current?.AiLyricsTranslationEnabled != true)
        {
            return;
        }

        var rawLines = _lyrics.Select(l => l.Text).ToList();
        var targetLang = AppServices.Settings.Current.AiTranslationTargetLanguage ?? "Hindi";
        var currentTrack = AppServices.PlaybackViewModel.CurrentTrack;
        var currentTrackId = !string.IsNullOrWhiteSpace(currentTrack?.Id)
            ? currentTrack.Id
            : $"lyrics_{string.Concat(rawLines.Take(3)).GetHashCode():X8}";

        var key = $"{currentTrackId}|{targetLang}";
        if (string.Equals(_lastAutoTranslatedKey, key, StringComparison.Ordinal) &&
            _lyrics.Any(l => !string.IsNullOrEmpty(l.Translation)))
        {
            return;
        }

        _lastAutoTranslatedKey = key;

        if (TranslateLyricsButton != null)
        {
            TranslateLyricsButton.IsEnabled = false;
        }

        try
        {
            var translations = await Services.AiAssistantService.TranslateLyricsAsync(currentTrackId, rawLines, targetLang);

            if (_isNavigatedFrom ||
                AppServices.PlaybackViewModel.CurrentTrack?.Id != currentTrack?.Id ||
                _lyrics == null ||
                AppServices.Settings?.Current?.AiLyricsTranslationEnabled != true)
            {
                return;
            }

            if (translations != null && translations.Count > 0)
            {
                int count = Math.Min(_lyrics.Count, translations.Count);
                for (int i = 0; i < count; i++)
                {
                    _lyrics[i].Translation = translations[i];
                }
                for (int i = count; i < _lyrics.Count; i++)
                {
                    _lyrics[i].Translation = string.Empty;
                }
            }
            else
            {
                _lastAutoTranslatedKey = null;
            }
        }
        catch (Exception ex)
        {
            _lastAutoTranslatedKey = null;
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

    private async void OnTranslateLyricsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lyrics == null || _lyrics.Count == 0 ||
                AppServices.Settings?.Current?.AiLyricsTranslationEnabled != true)
            {
                return;
            }

            bool hasAnyTranslation = _lyrics.Any(l => !string.IsNullOrEmpty(l.Translation));
            if (hasAnyTranslation)
            {
                _lastAutoTranslatedKey = null;
                foreach (var line in _lyrics)
                {
                    line.Translation = string.Empty;
                }
                return;
            }

            await TranslateLoadedLyricsAsync();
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

            for (int i = 0; i < _lyrics.Count; i++)
            {
                var container = LyricsListView.ContainerFromIndex(i) as ListViewItem;
                if (container != null)
                {
                    StyleLyricItem(container, i == activeIndex);
                }
            }

            try
            {
                LyricsListView.ScrollIntoView(_lyrics[activeIndex], ScrollIntoViewAlignment.Leading);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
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
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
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
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }
}
