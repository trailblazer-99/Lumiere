using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Editing;
using Microsoft.UI.Xaml.Media.Imaging;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Windows.Media.Casting;
using Windows.Media.Playback;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.Graphics.Canvas.Effects;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TransportBar : UserControl
{
    public static readonly DependencyProperty CurrentTrackProperty =
        DependencyProperty.Register(nameof(CurrentTrack), typeof(MediaItem), typeof(TransportBar),
            new PropertyMetadata(null, OnCurrentTrackChanged));

    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(nameof(IsPlaying), typeof(bool), typeof(TransportBar),
            new PropertyMetadata(false, OnIsPlayingChanged));

    public static readonly DependencyProperty PositionProperty =
        DependencyProperty.Register(nameof(Position), typeof(double), typeof(TransportBar),
            new PropertyMetadata(0d, OnPositionChanged));

    public static readonly DependencyProperty VolumeProperty =
        DependencyProperty.Register(nameof(Volume), typeof(double), typeof(TransportBar),
            new PropertyMetadata(100d, OnVolumePropertyChanged));

    public static readonly DependencyProperty IsInPipModeProperty =
        DependencyProperty.Register(nameof(IsInPipMode), typeof(bool), typeof(TransportBar),
            new PropertyMetadata(false, OnIsInPipModeChanged));

    public static readonly DependencyProperty IsMutedProperty =
        DependencyProperty.Register(nameof(IsMuted), typeof(bool), typeof(TransportBar),
            new PropertyMetadata(false, OnIsMutedPropertyChanged));

    private bool _isFullscreenPresentation;
    private bool _isMiniVideoActive;
    private MediaItem? _observedTrack;
    private EventHandler? _settingsChangedHandler;
    private string? _artTrackId;


    public event EventHandler? PlayPauseRequested;
    public event EventHandler? StopRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler? NextRequested;
    public event EventHandler<double>? PositionChanged;
    public event EventHandler<double>? ScrubbingPositionChanged;
    public event EventHandler<double>? ScrubbingEnded;
    public event EventHandler<double>? VolumeChanged;
    public event EventHandler? MuteToggled;
    public event EventHandler? QueueRequested;
    public event EventHandler? TvEpisodeQueueRequested;
    public event EventHandler? TvShowQueueRequested
    {
        add => TvEpisodeQueueRequested += value;
        remove => TvEpisodeQueueRequested -= value;
    }
    public event EventHandler? PipRequested;
    public event EventHandler? FullscreenRequested;
    public event EventHandler? TrackClicked;
    public event EventHandler? InfoButtonClicked;
    public event EventHandler? ShuffleRequested;
    public event EventHandler? RepeatRequested;

    public bool HasOpenFlyout => (VolumeFlyout?.IsOpen == true) || (LiquidGlassTuneFlyout?.IsOpen == true) || (LumexFlyout?.IsOpen == true) || (AudioMenuFlyout?.IsOpen == true) || (SubtitlesMenuFlyout?.IsOpen == true) || (MoreMenuFlyout?.IsOpen == true);

    private void InitializeFlyoutRootBoundsOnce()
    {
        ThemeHelper.InitializeFlyoutRootBoundsOnce(VolumeFlyout);
        ThemeHelper.InitializeFlyoutRootBoundsOnce(LiquidGlassTuneFlyout);
        ThemeHelper.InitializeFlyoutRootBoundsOnce(LumexFlyout);
        ThemeHelper.InitializeFlyoutRootBoundsOnce(MoreMenuFlyout);
        ThemeHelper.InitializeFlyoutRootBoundsOnce(AudioMenuFlyout);
        ThemeHelper.InitializeFlyoutRootBoundsOnce(SubtitlesMenuFlyout);
    }

    public TransportBar()
    {
        StartupProfiler.Mark("TBar.Start");
        InitializeComponent();
        StartupProfiler.Mark("TBar.InitComp");
        InitializeFlyoutRootBoundsOnce();
        ActualThemeChanged += (_, _) =>
        {
            UpdateAcrylicBackground();
            ApplyAllFlyoutsTheming();
            UpdateVolumeIcon();
            UpdateShuffleVisual();
            UpdateReplayVisual();
            UpdateRepeatVisual();
            RefreshTransportButtonsEnabledForeground();
        };
        UpdatePlayPauseIcon();
        UpdateShuffleVisual();
        UpdateReplayVisual();
        UpdateRepeatVisual();
        UpdateThumbVisibility(animate: false);
        InitializeTransportIconTheming();
        StartupProfiler.Mark("TBar.End");
        Loaded += (_, _) =>
        {
            try
            {
                var lumexVm = AppServices.LumexTelemetryViewModel;
                lumexVm.PropertyChanged -= OnLumexTelemetryPropertyChanged;
                lumexVm.PropertyChanged += OnLumexTelemetryPropertyChanged;
                SyncLumexQualityPillUi(lumexVm);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            UpdateAcrylicBackground();
            SyncVolumeUi();
            SyncLiquidGlassPresetsUi();
            Services.Display.LiquidGlassVideoFrameService.Instance.ParametersChanged -= OnLiquidGlassServiceParametersChanged;
            Services.Display.LiquidGlassVideoFrameService.Instance.ParametersChanged += OnLiquidGlassServiceParametersChanged;
            if (_settingsChangedHandler == null && AppServices.Settings != null)
            {
                _settingsChangedHandler = OnAppSettingsChanged;
                AppServices.Settings.SettingsChanged += _settingsChangedHandler;
            }
            UpdateShuffleVisual();
            UpdateReplayVisual();
            UpdateRepeatVisual();
            RefreshSkipIntervalVisuals();
            if (HoverPreviewPopup != null && HoverPreviewPopup.XamlRoot == null)
            {
                HoverPreviewPopup.XamlRoot = this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
            }
            UpdateThumbVisibility(animate: false);
            EnsureSliderHaloUnclipped(ProgressSlider);
            EnsureSliderHaloUnclipped(VolumeSlider);
            UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : 1000);
            RegisterProgressSliderPointerHandlers();
            if (_observedTrack == null && CurrentTrack != null)
            {
                ObserveCurrentTrack(null, CurrentTrack);
            }
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (Player != null && Player.Source == null)
                    {
                        Player.Source = new LottieLogo1();
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
            RefreshAudioDevicesCacheInBackground();
        };
        Unloaded += OnUnloaded;
        SizeChanged += (_, e) =>
        {
            UpdateResponsiveLayout(e.NewSize.Width);
        };

        InitializeScrubber();
    }

    private void OnLiquidGlassServiceParametersChanged()
    {
        void Apply()
        {
            if (LiquidGlassTuneFlyout?.IsOpen == true) return;
            SyncLiquidGlassPresetsUi();
        }

        if (DispatcherQueue != null && !DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(Apply);
        }
        else
        {
            Apply();
        }
    }

    private void OnAppSettingsChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue != null && !DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                RefreshMiniArtworkAndDimensions();
                RefreshSkipIntervalVisuals();
            });
        }
        else
        {
            RefreshMiniArtworkAndDimensions();
            RefreshSkipIntervalVisuals();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _iconDecayTimer?.Stop();
        _iconDecayStates.Clear();
        Services.Display.LiquidGlassVideoFrameService.Instance.ParametersChanged -= OnLiquidGlassServiceParametersChanged;
        if (_settingsChangedHandler != null && AppServices.Settings != null)
        {
            AppServices.Settings.SettingsChanged -= _settingsChangedHandler;
            _settingsChangedHandler = null;
        }
        try { AppServices.LumexTelemetryViewModel.PropertyChanged -= OnLumexTelemetryPropertyChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        FlushLiquidGlassSettingsSave();
        UpdateLiquidGlassBarHost(false);
        UnregisterProgressSliderPointerHandlers();

        if (_observedTrack != null)
        {
            _observedTrack.PropertyChanged -= OnCurrentTrackPropertyChanged;
            _observedTrack = null;
        }
    }

    public Button QueueButtonControl => MoreButton;
    public bool IsFullscreenPresentation => _isFullscreenPresentation ||
        (App.MainWindowInstance?.ExpectedPresenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
        (App.MainWindowInstance?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen) ||
        (App.MainWindowInstance?.CurrentPresentationMode == PresentationMode.Fullscreen);

    public bool IsActiveFullscreenVideo => _isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive;

    public MediaItem? CurrentTrack
    {
        get => (MediaItem?)GetValue(CurrentTrackProperty);
        set => SetValue(CurrentTrackProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public double Position
    {
        get => (double)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public double Volume
    {
        get => (double)GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, value);
    }

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public bool IsInPipMode
    {
        get => (bool)GetValue(IsInPipModeProperty);
        set => SetValue(IsInPipModeProperty, value);
    }

    private static void OnCurrentTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar)
        {
            bar.ObserveCurrentTrack(e.OldValue as MediaItem, e.NewValue as MediaItem);
            bar.UpdateTrackInfo();
            bar.UpdateAcrylicBackground();
            bar.UpdateResponsiveLayout(bar.ActualWidth > 0 ? bar.ActualWidth : 1000);
        }
    }

    private static void OnIsPlayingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar)
        {
            bar.UpdatePlayPauseIcon();
            bar.UpdateThumbVisibility(animate: true);
        }
    }


    private static void OnPositionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar) bar.UpdatePosition();
    }

    private static void OnVolumePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar && !bar._isSeeking)
        {
            bar.SyncVolumeUi();
        }
    }

    private static void OnIsMutedPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar)
        {
            bar.SyncVolumeUi();
        }
    }


    private static void OnIsInPipModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TransportBar bar) bar.UpdatePipState();
    }

    public void UpdateTrackInfo()
    {
        if (CurrentTrack is null)
        {
            _isSeeking = false;
            _scrubThrottleTimer?.Stop();
            TrackTitleText.Text = "No track selected";
            if (TrackLocationBadge != null) TrackLocationBadge.Visibility = Visibility.Collapsed;
            TrackArtistText.Text = "Choose something to play";
            ElapsedTimeText.Text = "0:00";
            TotalTimeText.Text = "0:00";
            _isProgrammaticChange = true;
            ProgressSlider.Value = 0;
            ProgressSlider.Maximum = 100;
            _isProgrammaticChange = false;
            ProgressSlider.IsEnabled = false;
            UpdateThumbVisibility(animate: true);

            SetMiniVideoPlayer(null);
            _artTrackId = null;
            if (ArtImage != null)
            {
                ArtImage.Source = null;
                ArtImage.Visibility = Visibility.Collapsed;
            }
            if (FallbackIcon != null)
            {
                FallbackIcon.Glyph = "\uE8D6";
                FallbackIcon.Visibility = Visibility.Visible;
            }
            if (MiniAlbumArt != null)
            {
                MiniAlbumArt.Visibility = Visibility.Visible;
                RefreshMiniArtDimensions();
            }
            if (TrackArtistText != null) TrackArtistText.Visibility = Visibility.Visible;

            // Disable playback controls when nothing is playing
            if (ShuffleButton != null) ShuffleButton.IsEnabled = false;
            if (RepeatButton != null) RepeatButton.IsEnabled = false;
            if (PreviousButton != null) PreviousButton.IsEnabled = false;
            if (NextButton != null) NextButton.IsEnabled = false;
            if (SkipBackButton != null) SkipBackButton.IsEnabled = false;
            if (SkipForwardButton != null) SkipForwardButton.IsEnabled = false;
            if (ReplayButton != null) ReplayButton.IsEnabled = false;
            if (StopButton != null)
            {
                StopButton.IsEnabled = false;
                Helpers.SpringAnimationHelper.AnimateSpringScale(StopButton, 1.0f);
            }
            if (FullscreenButton != null) FullscreenButton.IsEnabled = false;
            if (PipButton != null) PipButton.IsEnabled = false;
            if (TvEpisodeQueueButton != null)
            {
                TvEpisodeQueueButton.IsEnabled = false;
                TvEpisodeQueueButton.Visibility = Visibility.Collapsed;
            }
            if (SubtitlesButton != null)
            {
                SubtitlesButton.IsEnabled = false;
                SubtitlesButton.Visibility = Visibility.Collapsed;
            }
            if (AudioButton != null)
            {
                AudioButton.IsEnabled = false;
                AudioButton.Visibility = Visibility.Collapsed;
            }
            UpdateShuffleVisual();
            UpdateReplayVisual();
            UpdateRepeatVisual();
            RefreshTransportButtonsEnabledForeground();
            UpdateAcrylicBackground();
            return;
        }

        bool isVideo = CurrentTrack.IsVideo;

        TrackTitleText.Text = CurrentTrack.Title;
        if (TrackLocationBadge != null && TrackLocationText != null)
        {
            if (CurrentTrack.HasLocationRep)
            {
                TrackLocationText.Text = CurrentTrack.LocationRep;
                TrackLocationBadge.Visibility = Visibility.Visible;
                ToolTipService.SetToolTip(TrackLocationBadge, CurrentTrack.SourcePath);
            }
            else
            {
                TrackLocationBadge.Visibility = Visibility.Collapsed;
            }
        }
        _isSeeking = false;
        _scrubThrottleTimer?.Stop();
        TrackArtistText.Text = CurrentTrack.Artist;
        TotalTimeText.Text = CurrentTrack.DurationText;
        _isProgrammaticChange = true;
        try
        {
            ProgressSlider.Maximum = CurrentTrack.Duration.TotalSeconds > 0 ? CurrentTrack.Duration.TotalSeconds : 100;
            ProgressSlider.IsEnabled = CurrentTrack.Duration.TotalSeconds > 0;
        }
        finally
        {
            _isProgrammaticChange = false;
        }
        UpdateThumbVisibility(animate: true);

        // Preserve thumbnail art and populate poster/backdrop image matching selected CardOrientation
        if (MiniAlbumArt != null)
        {
            MiniAlbumArt.Visibility = Visibility.Visible;
        }
        RefreshMiniArtworkAndDimensions();

        if (_isFullscreenPresentation)
        {
            if (TrackArtistText != null)
            {
                TrackArtistText.Visibility = string.IsNullOrWhiteSpace(CurrentTrack.Artist)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                TrackArtistText.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255));
            }
            if (TrackTitleText != null)
            {
                TrackTitleText.VerticalAlignment = string.IsNullOrWhiteSpace(CurrentTrack.Artist)
                    ? VerticalAlignment.Center
                    : VerticalAlignment.Stretch;
                TrackTitleText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
            }
        }
        else
        {
            // Windowed / normal mode: show album art thumbnail and artist
            if (TrackArtistText != null) TrackArtistText.Visibility = Visibility.Visible;
            if (TrackTitleText != null) TrackTitleText.VerticalAlignment = VerticalAlignment.Stretch;
        }

        // Enable common playback buttons
        if (ShuffleButton != null) ShuffleButton.IsEnabled = true;
        if (RepeatButton != null) RepeatButton.IsEnabled = true;
        if (PreviousButton != null) PreviousButton.IsEnabled = true;
        if (NextButton != null) NextButton.IsEnabled = true;
        if (SkipBackButton != null) SkipBackButton.IsEnabled = true;
        if (SkipForwardButton != null) SkipForwardButton.IsEnabled = true;
        if (ReplayButton != null) ReplayButton.IsEnabled = true;
        if (StopButton != null) StopButton.IsEnabled = true;
        if (PipButton != null) PipButton.IsEnabled = true;

        if (isVideo)
        {
            if (SubtitlesButton != null)
            {
                SubtitlesButton.Visibility = Visibility.Visible;
                SubtitlesButton.IsEnabled = true;
            }
            if (AudioButton != null)
            {
                AudioButton.Visibility = Visibility.Visible;
                AudioButton.IsEnabled = true;
            }
            if (FullscreenButton != null) FullscreenButton.IsEnabled = true;
        }
        else
        {
            SetMiniVideoPlayer(null);
            if (SubtitlesButton != null)
            {
                SubtitlesButton.Visibility = Visibility.Collapsed;
                SubtitlesButton.IsEnabled = false;
            }
            if (AudioButton != null)
            {
                AudioButton.Visibility = Visibility.Collapsed;
                AudioButton.IsEnabled = false;
            }
            if (FullscreenButton != null) FullscreenButton.IsEnabled = false;
        }

        bool isTvShow = isVideo && (
            CurrentTrack.IsSeries ||
            CurrentTrack.SeasonNumber > 0 ||
            !string.IsNullOrWhiteSpace(CurrentTrack.SeriesTitle) ||
            Helpers.TvShowHelper.ExtractTvEpisodeInfo(CurrentTrack) != null ||
            (AppServices.PlaybackViewModel?.Queue?.Count > 1 && AppServices.PlaybackViewModel.Queue.Any(t => t.IsSeries || !string.IsNullOrWhiteSpace(t.SeriesTitle)))
        );

        if (TvEpisodeQueueButton != null)
        {
            TvEpisodeQueueButton.Visibility = isTvShow ? Visibility.Visible : Visibility.Collapsed;
            TvEpisodeQueueButton.IsEnabled = isTvShow;
        }

        UpdateShuffleVisual();
        UpdateReplayVisual();
        UpdateRepeatVisual();
        RefreshTransportButtonsEnabledForeground();
        UpdateAcrylicBackground();
    }

    private void ObserveCurrentTrack(MediaItem? oldTrack, MediaItem? newTrack)
    {
        if (_observedTrack != null)
        {
            _observedTrack.PropertyChanged -= OnCurrentTrackPropertyChanged;
        }

        _observedTrack = newTrack;

        if (_observedTrack != null)
        {
            _observedTrack.PropertyChanged += OnCurrentTrackPropertyChanged;
        }
    }

    private void OnCurrentTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaItem.Duration) or nameof(MediaItem.DurationText))
        {
            DispatcherQueue.TryEnqueue(UpdateTrackInfo);
        }
    }

    private void UpdatePlayPauseIcon()
    {
        try
        {
            if (PlayPauseIcon != null)
            {
                PlayPauseIcon.Glyph = IsPlaying ? "\uE769" : "\uE768";
                PlayPauseIcon.Margin = IsPlaying ? new Thickness(0, 0, 0, 0) : new Thickness(2, 0, 0, 0);
            }
            if (PlayPauseButton != null)
            {
                var actionName = IsPlaying ? "Pause" : "Play";
                AutomationProperties.SetName(PlayPauseButton, actionName);
                ToolTipService.SetToolTip(PlayPauseButton, actionName);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UpdatePlayPauseIcon] error: {ex.Message}");
        }
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (PlayPauseIcon != null) TriggerIconClickAccent(PlayPauseIcon, PlayPauseButton);
        try { PlayPauseRequested?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[OnPlayPauseClick] error: {ex.Message}"); }
    }
    private void OnPreviousClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (PreviousIcon != null) TriggerIconClickAccent(PreviousIcon, PreviousButton);
        PreviousRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (StopIcon != null) TriggerIconClickAccent(StopIcon, StopButton);
        if (StopButton != null)
        {
            Helpers.SpringAnimationHelper.AnimateSpringScale(StopButton, 1.0f);
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            StopRequested?.Invoke(this, EventArgs.Empty);
        });
    }
    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (NextIcon != null) TriggerIconClickAccent(NextIcon, NextButton);
        NextRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnShuffleClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        ShuffleRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnRepeatClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        RepeatRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool _isShuffleEnabled;
    public bool IsShuffleEnabled
    {
        get => _isShuffleEnabled;
        set
        {
            if (_isShuffleEnabled != value)
            {
                _isShuffleEnabled = value;
                UpdateShuffleVisual();
            }
        }
    }

    private PlaybackRepeatMode _repeatMode = PlaybackRepeatMode.Off;
    public PlaybackRepeatMode RepeatMode
    {
        get => _repeatMode;
        set
        {
            if (_repeatMode != value)
            {
                _repeatMode = value;
                UpdateRepeatVisual();
            }
        }
    }

    private Brush GetAccentForegroundBrush() =>
        ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            ?? new SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);

    private Brush GetDisabledIconForegroundBrush()
    {
        bool isLight = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        if (ThemeResourceHelper.GetThemeBrush("TextFillColorDisabledBrush") is Brush disabledBrush)
        {
            if (!isLight && disabledBrush is SolidColorBrush scb && scb.Color.R < 128 && scb.Color.G < 128 && scb.Color.B < 128)
            {
                return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(118, 255, 255, 255));
            }
            return disabledBrush;
        }
        return new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(92, 0, 0, 0)
            : Microsoft.UI.ColorHelper.FromArgb(118, 255, 255, 255));
    }

    private static SolidColorBrush CreateActiveTogglePillBackground(Brush accentBrush)
    {
        bool isDarkUi = ThemeHelper.GetEffectiveElementTheme() != ElementTheme.Light;
        byte alpha = (byte)(isDarkUi ? 48 : 34);
        if (accentBrush is SolidColorBrush scb)
        {
            return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(alpha, scb.Color.R, scb.Color.G, scb.Color.B));
        }
        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(alpha, 0, 120, 212));
    }

    private void UpdateShuffleVisual()
    {
        if (ShuffleIcon == null) return;
        CancelIconDecayAnimation(ShuffleIcon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            ShuffleButton?.ClearValue(Button.BackgroundProperty);
            ShuffleIcon.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
            ToolTipService.SetToolTip(ShuffleButton, _isShuffleEnabled ? "Shuffle: On" : "Shuffle: Off");
            return;
        }

        if (ShuffleButton?.IsEnabled == false)
        {
            ShuffleButton.ClearValue(Button.BackgroundProperty);
            ShuffleIcon.Foreground = GetDisabledIconForegroundBrush();
            ToolTipService.SetToolTip(ShuffleButton, _isShuffleEnabled ? "Shuffle: On" : "Shuffle: Off");
            return;
        }

        if (_isShuffleEnabled)
        {
            var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);
            if (ShuffleButton != null) ShuffleButton.Background = CreateActiveTogglePillBackground(accentBrush);
            ShuffleIcon.Foreground = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);
            ToolTipService.SetToolTip(ShuffleButton, "Shuffle: On");
        }
        else
        {
            ShuffleButton?.ClearValue(Button.BackgroundProperty);
            ShuffleIcon.Foreground = GetAccentForegroundBrush();
            ToolTipService.SetToolTip(ShuffleButton, "Shuffle: Off");
        }
    }

    private void UpdateReplayVisual()
    {
        if (ReplayIcon == null) return;
        CancelIconDecayAnimation(ReplayIcon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            ReplayIcon.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
            return;
        }

        ReplayIcon.Foreground = ReplayButton?.IsEnabled == false
            ? GetDisabledIconForegroundBrush()
            : GetAccentForegroundBrush();
    }

    private void UpdateRepeatVisual()
    {
        if (RepeatIcon == null) return;
        CancelIconDecayAnimation(RepeatIcon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            RepeatButton?.ClearValue(Button.BackgroundProperty);
            RepeatIcon.Glyph = _repeatMode == PlaybackRepeatMode.One ? "\uE8ED" : "\uE8EE";
            RepeatIcon.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
            ToolTipService.SetToolTip(RepeatButton, _repeatMode switch
            {
                PlaybackRepeatMode.All => "Repeat: All",
                PlaybackRepeatMode.One => "Repeat: One",
                _ => "Repeat: Off"
            });
            return;
        }

        if (RepeatButton?.IsEnabled == false)
        {
            RepeatIcon.Glyph = _repeatMode == PlaybackRepeatMode.One ? "\uE8ED" : "\uE8EE";
            RepeatButton.ClearValue(Button.BackgroundProperty);
            RepeatIcon.Foreground = GetDisabledIconForegroundBrush();
            ToolTipService.SetToolTip(RepeatButton, _repeatMode switch
            {
                PlaybackRepeatMode.All => "Repeat: All",
                PlaybackRepeatMode.One => "Repeat: One",
                _ => "Repeat: Off"
            });
            return;
        }

        var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);

        switch (_repeatMode)
        {
            case PlaybackRepeatMode.Off:
                RepeatIcon.Glyph = "\uE8EE";
                RepeatButton?.ClearValue(Button.BackgroundProperty);
                RepeatIcon.Foreground = accentBrush;
                ToolTipService.SetToolTip(RepeatButton, "Repeat: Off");
                break;
            case PlaybackRepeatMode.All:
                RepeatIcon.Glyph = "\uE8EE";
                if (RepeatButton != null) RepeatButton.Background = CreateActiveTogglePillBackground(accentBrush);
                RepeatIcon.Foreground = accentBrush;
                ToolTipService.SetToolTip(RepeatButton, "Repeat: All");
                break;
            case PlaybackRepeatMode.One:
                RepeatIcon.Glyph = "\uE8ED";
                if (RepeatButton != null) RepeatButton.Background = CreateActiveTogglePillBackground(accentBrush);
                RepeatIcon.Foreground = accentBrush;
                ToolTipService.SetToolTip(RepeatButton, "Repeat: One");
                break;
        }
    }

    internal void RefreshSkipIntervalVisuals()
    {
        int backSeconds = SkipIntervalHelper.GetConfiguredBackwardSeconds();
        int forwardSeconds = SkipIntervalHelper.GetConfiguredForwardSeconds();

        if (SkipBackIcon != null)
        {
            SkipBackIcon.Glyph = SkipIntervalHelper.GetSkipBackGlyph(backSeconds);
        }
        if (SkipBackBadgeText != null)
        {
            string? backBadge = SkipIntervalHelper.GetSkipBadgeText(backSeconds, isForward: false);
            SkipBackBadgeText.Text = backBadge ?? string.Empty;
            SkipBackBadgeText.Visibility = backBadge != null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (SkipBackButton != null)
        {
            ToolTipService.SetToolTip(SkipBackButton, SkipIntervalHelper.FormatSkipBackToolTip(backSeconds));
            AutomationProperties.SetName(SkipBackButton, SkipIntervalHelper.FormatSkipBackAutomationName(backSeconds));
        }

        if (SkipForwardIcon != null)
        {
            SkipForwardIcon.Glyph = SkipIntervalHelper.GetSkipForwardGlyph(forwardSeconds);
        }
        if (SkipForwardBadgeText != null)
        {
            string? fwdBadge = SkipIntervalHelper.GetSkipBadgeText(forwardSeconds, isForward: true);
            SkipForwardBadgeText.Text = fwdBadge ?? string.Empty;
            SkipForwardBadgeText.Visibility = fwdBadge != null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (SkipForwardButton != null)
        {
            ToolTipService.SetToolTip(SkipForwardButton, SkipIntervalHelper.FormatSkipForwardToolTip(forwardSeconds));
            AutomationProperties.SetName(SkipForwardButton, SkipIntervalHelper.FormatSkipForwardAutomationName(forwardSeconds));
        }
    }
    private void OnQueueClick(object sender, RoutedEventArgs e) => QueueRequested?.Invoke(this, EventArgs.Empty);
    private void OnTvEpisodeQueueButtonClick(object sender, RoutedEventArgs e)
    {
        if (TvEpisodeQueueIcon != null) TriggerIconClickAccent(TvEpisodeQueueIcon, TvEpisodeQueueButton);
        TvEpisodeQueueRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnTvShowQueueButtonClick(object sender, RoutedEventArgs e) => TvEpisodeQueueRequested?.Invoke(this, EventArgs.Empty);
    private void OnPipClick(object sender, RoutedEventArgs e)
    {
        if (PipIcon != null) TriggerIconClickAccent(PipIcon, PipButton);
        PipRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnFullscreenClick(object sender, RoutedEventArgs e)
    {
        if (FullscreenIcon != null) TriggerIconClickAccent(FullscreenIcon, FullscreenButton);
        if (!_isFullscreenPresentation && (CurrentTrack is null || !CurrentTrack.IsVideo)) return;
        FullscreenRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnTrackInfoClick(object sender, RoutedEventArgs e) => TrackClicked?.Invoke(this, EventArgs.Empty);
    private void OnInfoButtonClick(object sender, RoutedEventArgs e) => InfoButtonClicked?.Invoke(this, EventArgs.Empty);


    private void UpdatePipState()
    {
        if (PipButton != null)
        {
            ToolTipService.SetToolTip(PipButton, IsInPipMode ? "Exit Picture in Picture" : "Picture in Picture");
        }
    }

    private void OnSkipBackClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (SkipBackIcon != null) TriggerIconClickAccent(SkipBackIcon, SkipBackButton);
        var interval = AppServices.Settings.Current.SkipBackwardInterval;
        var newPos = Math.Max(0, Position - interval);
        PositionChanged?.Invoke(this, newPos);
    }

    private void OnSkipForwardClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (SkipForwardIcon != null) TriggerIconClickAccent(SkipForwardIcon, SkipForwardButton);
        var interval = AppServices.Settings.Current.SkipForwardInterval;
        var max = CurrentTrack?.Duration.TotalSeconds ?? 100;
        if (max <= 0)
        {
            max = ProgressSlider.Maximum > 0 ? ProgressSlider.Maximum : double.MaxValue;
        }
        var newPos = Math.Min(max, Position + interval);
        PositionChanged?.Invoke(this, newPos);
    }

    public void SetBorderThickness(Thickness thickness)
    {
        if (BarGrid != null)
        {
            if (IsActiveFullscreenVideo && Services.Display.LiquidGlassVideoFrameService.IsLiquidGlassEnabledForVideo)
            {
                BarGrid.BorderThickness = new Thickness(0);
                BarGrid.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            else if (IsActiveFullscreenVideo)
            {
                BarGrid.BorderThickness = new Thickness(0, 1, 0, 0);
                BarGrid.BorderBrush = ThemeHelper.CreateFullscreenSpecularTopHighlightBrush();
            }
            else if (_isFullscreenPresentation && App.MainWindowInstance?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
            {
                BarGrid.BorderThickness = new Thickness(0);
                BarGrid.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            else
            {
                BarGrid.BorderThickness = thickness;
            }
        }
    }

    public void SetFullscreenPresentation(bool isFullscreen)
    {
        _isFullscreenPresentation = isFullscreen;

        if (isFullscreen)
        {
            SetMiniVideoPlayer(null);
            // Increase height slightly in fullscreen for cinematic presence and thumbnail art breathing room
            this.Height = 132;

            // Fullscreen presentation: preserve thumbnail art and adjust typography
            if (MiniAlbumArt != null) MiniAlbumArt.Visibility = Visibility.Visible;
            if (TrackArtistText != null)
            {
                TrackArtistText.Visibility = string.IsNullOrWhiteSpace(CurrentTrack?.Artist)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                TrackArtistText.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255));
            }
            if (TrackTitleText != null)
            {
                TrackTitleText.VerticalAlignment = VerticalAlignment.Center;
                TrackTitleText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
            }

            if (ReplayButton != null) ReplayButton.Visibility = Visibility.Collapsed;
            if (StopButton != null) StopButton.Visibility = Visibility.Collapsed;
            if (Player != null) Player.Visibility = Visibility.Collapsed;

            if (ProgressRowGrid != null)
            {
                ProgressRowGrid.Margin = new Thickness(24, 10, 24, 4);
                ProgressRowGrid.ColumnSpacing = 14;
            }
            if (ControlsRowGrid != null)
            {
                ControlsRowGrid.Padding = new Thickness(24, 4, 24, 10);
            }
            if (ProgressSlider != null)
            {
                // Seek color matches accent color (never hardcoded orange)
                ProgressSlider.ClearValue(Slider.ForegroundProperty);
            }
        }
        else
        {
            // Windowed / normal mode: revert back to exact previous appearance and height
            this.ClearValue(FrameworkElement.HeightProperty);

            if (MiniAlbumArt != null) MiniAlbumArt.Visibility = Visibility.Visible;
            if (TrackArtistText != null)
            {
                TrackArtistText.Visibility = Visibility.Visible;
                TrackArtistText.ClearValue(TextBlock.ForegroundProperty);
            }
            if (TrackTitleText != null)
            {
                TrackTitleText.VerticalAlignment = VerticalAlignment.Center;
                TrackTitleText.ClearValue(TextBlock.ForegroundProperty);
            }

            if (ReplayButton != null) ReplayButton.Visibility = Visibility.Visible;
            if (StopButton != null) StopButton.Visibility = Visibility.Visible;
            if (Player != null) Player.Visibility = Visibility.Visible;

            if (ProgressRowGrid != null)
            {
                ProgressRowGrid.Margin = new Thickness(16, 6, 16, 0);
                ProgressRowGrid.ColumnSpacing = 12;
            }
            if (ControlsRowGrid != null)
            {
                ControlsRowGrid.Padding = new Thickness(16, 4, 16, 8);
            }
            if (ProgressSlider != null)
            {
                ProgressSlider.ClearValue(Slider.ForegroundProperty);
            }
        }

        UpdateAcrylicBackground();
        UpdateFullscreenFontColors(isFullscreen);
        InitializeFlyoutRootBoundsOnce();
        UpdateTrackInfo();
        ApplyAllFlyoutsTheming();
        if (isFullscreen)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }

        if (FullscreenIcon != null)
        {
            FullscreenIcon.Glyph = isFullscreen ? "\uE73F" : "\uE740";
        }
        if (FullscreenButton != null)
        {
            ToolTipService.SetToolTip(FullscreenButton, isFullscreen ? "Exit full screen (Esc)" : "Full screen (F11)");
            AutomationProperties.SetName(FullscreenButton, isFullscreen ? "Exit full screen" : "Full screen");
        }
        if (MenuResponsiveFullscreenItem != null)
        {
            MenuResponsiveFullscreenItem.Text = isFullscreen ? "Exit full screen" : "Full screen";
        }
    }

    public void RefreshTheme()
    {
        UpdateFullscreenFontColors(_isFullscreenPresentation);
        UpdateAcrylicBackground();
        ApplyAllFlyoutsTheming();
        UpdateVolumeIcon();
        UpdateShuffleVisual();
        UpdateReplayVisual();
        UpdateRepeatVisual();
        RefreshTransportButtonsEnabledForeground();
        if (HoverPreviewPopup != null)
        {
            var effectivePopupTheme = IsActiveFullscreenVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
            HoverPreviewPopup.RequestedTheme = effectivePopupTheme;
            if (HoverPreviewPopup.Child is FrameworkElement popupContent)
            {
                popupContent.RequestedTheme = effectivePopupTheme;
                if (popupContent is Border popupBorder)
                {
                    if (IsActiveFullscreenVideo)
                    {
                        popupBorder.Background = ThemeHelper.GetFullscreenControlsBackgroundBrush();
                        popupBorder.BorderBrush = ThemeHelper.GetFullscreenControlsBorderBrush();
                        popupBorder.BorderThickness = ThemeHelper.GetFullscreenControlsBorderThickness();
                    }
                    else if (AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass)
                    {
                        if (App.MainWindowInstance?.IsVideoPlaybackActive != true &&
                            !Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
                        {
                            Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LiquidGlassCaptureHost);
                        }
                        ThemeHelper.ResolveWindowedLiquidGlassPopupState(
                            popupBorder,
                            ProgressSlider,
                            out ElementTheme popupTheme,
                            out bool forceSmoked,
                            out double readabilityLift);
                        popupBorder.RequestedTheme = popupTheme;
                        popupBorder.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                            popupTheme == ElementTheme.Light,
                            forceSmoked || (popupTheme == ElementTheme.Dark && readabilityLift > 0.01));
                        popupBorder.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(AppThemeBackdrop.LiquidGlass, popupTheme);
                        popupBorder.BorderThickness = new Thickness(1);
                    }
                    else
                    {
                        var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;
                        var effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
                        popupBorder.Background = ThemeHelper.GetFlyoutPresenterBackground(backdrop, effectiveTheme);
                        popupBorder.BorderBrush = ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
                        popupBorder.BorderThickness = new Thickness(1);
                    }
                }
            }
            UpdateHoverPreviewLiquidGlassHost();
        }
    }

    internal void UpdateHoverPreviewLiquidGlassHost(bool? forceActive = null)
    {
        if (HoverPreviewGlassHost == null) return;

        bool enableGlass = forceActive ?? (HoverPreviewPopup?.IsOpen == true &&
            (IsActiveFullscreenVideo
                ? Services.Display.LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo
                : AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass));

        if (enableGlass && !Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
        {
            bool forceDarkSmokedGlass = false;
            double readabilityLift = 0.0;
            double minBlurDip = 0.0;
            if (!IsActiveFullscreenVideo && App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
            {
                Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(mw.LiquidGlassCaptureHost);
                ThemeHelper.ResolveWindowedLiquidGlassPopupState(
                    HoverPreviewPopup?.Child as FrameworkElement,
                    ProgressSlider,
                    out _,
                    out forceDarkSmokedGlass,
                    out readabilityLift,
                    out minBlurDip);
            }
            double concentricRadius = LiquidGlassGeometry.ComputeConcentricRadius(8.0, 1.0);
            LiquidGlassVariant activeVariant = IsActiveFullscreenVideo
                ? (ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Acrylic
                    ? LiquidGlassVariant.Acrylic
                    : LiquidGlassVariant.Clear)
                : LiquidGlassVariant.Regular;
            double refractionScale = activeVariant == LiquidGlassVariant.Acrylic ? 0.0 : 1.0;
            bool materialize = activeVariant != LiquidGlassVariant.Acrylic;

            if (HoverPreviewGlassHost.Child is not LiquidGlassRefractionLens lens)
            {
                lens = new LiquidGlassRefractionLens
                {
                    AutoActivateFullscreen = true,
                    MaterializeOnActivate = materialize,
                    Variant = activeVariant,
                    LensCornerRadius = concentricRadius,
                    BlurScale = 1.0,
                    RefractionScale = refractionScale,
                    ForceDarkSmokedGlass = forceDarkSmokedGlass,
                    ReadabilityLift = readabilityLift,
                    MinimumBlurRadiusDip = activeVariant == LiquidGlassVariant.Regular ? minBlurDip : 0.0
                };
                HoverPreviewGlassHost.Child = lens;
            }
            else
            {
                lens.MaterializeOnActivate = materialize;
                lens.Variant = activeVariant;
                lens.LensCornerRadius = concentricRadius;
                lens.BlurScale = 1.0;
                lens.RefractionScale = refractionScale;
                lens.ForceDarkSmokedGlass = forceDarkSmokedGlass;
                lens.ReadabilityLift = readabilityLift;
                lens.MinimumBlurRadiusDip = activeVariant == LiquidGlassVariant.Regular ? minBlurDip : 0.0;
            }
            HoverPreviewGlassHost.Visibility = Visibility.Visible;
            lens.InvalidateOriginCache();
            lens.SetActive(true);
        }
        else
        {
            if (HoverPreviewGlassHost.Child is LiquidGlassRefractionLens existingLens)
            {
                existingLens.SetActive(false);
            }
            HoverPreviewGlassHost.Visibility = Visibility.Collapsed;
            _lastHoverPopupOffsetX = double.NaN;
        }
    }

    private void UpdateFullscreenFontColors(bool isFullscreen)
    {
        ElementTheme elementTheme = isFullscreen
            ? ElementTheme.Dark
            : ThemeHelper.GetEffectiveElementTheme();

        RequestedTheme = elementTheme;
        if (BarGrid != null)
        {
            BarGrid.RequestedTheme = elementTheme;
        }

        if (isFullscreen)
        {
            var whiteBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
            var subWhiteBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255));

            // Set typography directly
            if (TrackTitleText != null) TrackTitleText.Foreground = whiteBrush;
            if (TrackArtistText != null) TrackArtistText.Foreground = subWhiteBrush;
            if (ElapsedTimeText != null) ElapsedTimeText.Foreground = whiteBrush;
            if (TotalTimeText != null) TotalTimeText.Foreground = whiteBrush;
            if (VolumeValueText != null) VolumeValueText.Foreground = whiteBrush;

            // Set all icons directly
            if (ShuffleIcon != null) ShuffleIcon.Foreground = whiteBrush;
            if (SkipBackIcon != null) SkipBackIcon.Foreground = whiteBrush;
            if (PreviousIcon != null) PreviousIcon.Foreground = whiteBrush;
            if (NextIcon != null) NextIcon.Foreground = whiteBrush;
            if (SkipForwardIcon != null) SkipForwardIcon.Foreground = whiteBrush;
            if (RepeatIcon != null) RepeatIcon.Foreground = whiteBrush;
            if (AudioIcon != null) AudioIcon.Foreground = whiteBrush;
            if (SubtitlesIcon != null) SubtitlesIcon.Foreground = whiteBrush;
            if (VolumeIcon != null) VolumeIcon.Foreground = whiteBrush;
            if (FlyoutVolumeIcon != null) FlyoutVolumeIcon.Foreground = whiteBrush;
            if (TvEpisodeQueueIcon != null) TvEpisodeQueueIcon.Foreground = whiteBrush;
            if (LiquidGlassTuneIcon != null) LiquidGlassTuneIcon.Foreground = whiteBrush;
            if (FullscreenIcon != null) FullscreenIcon.Foreground = whiteBrush;
            if (PipIcon != null) PipIcon.Foreground = whiteBrush;
            if (MoreIcon != null) MoreIcon.Foreground = whiteBrush;
            if (FallbackIcon != null) FallbackIcon.Foreground = whiteBrush;

            // Set all button foregrounds directly
            if (ShuffleButton != null) ShuffleButton.Foreground = whiteBrush;
            if (SkipBackButton != null) SkipBackButton.Foreground = whiteBrush;
            if (SkipBackBadgeText != null) SkipBackBadgeText.Foreground = whiteBrush;
            if (PreviousButton != null) PreviousButton.Foreground = whiteBrush;
            if (NextButton != null) NextButton.Foreground = whiteBrush;
            if (SkipForwardButton != null) SkipForwardButton.Foreground = whiteBrush;
            if (SkipForwardBadgeText != null) SkipForwardBadgeText.Foreground = whiteBrush;
            if (RepeatButton != null) RepeatButton.Foreground = whiteBrush;
            if (AudioButton != null) AudioButton.Foreground = whiteBrush;
            if (SubtitlesButton != null) SubtitlesButton.Foreground = whiteBrush;
            if (VolumeButton != null) VolumeButton.Foreground = whiteBrush;
            if (FlyoutVolumeButton != null) FlyoutVolumeButton.Foreground = whiteBrush;
            if (FullscreenButton != null) FullscreenButton.Foreground = whiteBrush;
            if (PipButton != null) PipButton.Foreground = whiteBrush;
            if (LiquidGlassTuneButton != null) LiquidGlassTuneButton.Foreground = whiteBrush;
            if (MoreButton != null) MoreButton.Foreground = whiteBrush;
            if (PlayPauseButton != null) PlayPauseButton.Foreground = whiteBrush;
            if (PlayPauseIcon != null) PlayPauseIcon.Foreground = whiteBrush;
            if (ReplayButton != null) ReplayButton.Foreground = whiteBrush;
            if (ReplayIcon != null) ReplayIcon.Foreground = whiteBrush;
            if (StopButton != null) StopButton.Foreground = whiteBrush;
            if (StopIcon != null) StopIcon.Foreground = whiteBrush;

            // Traverse entire visual tree to catch any other controls/presenters
            if (BarGrid != null)
            {
                ApplyForegroundRecursively(BarGrid, true);
            }

            UpdateShuffleVisual();
            UpdateReplayVisual();
            UpdateRepeatVisual();
        }
        else
        {
            // Clear typography
            TrackTitleText?.ClearValue(TextBlock.ForegroundProperty);
            TrackArtistText?.ClearValue(TextBlock.ForegroundProperty);
            ElapsedTimeText?.ClearValue(TextBlock.ForegroundProperty);
            TotalTimeText?.ClearValue(TextBlock.ForegroundProperty);
            VolumeValueText?.ClearValue(TextBlock.ForegroundProperty);

            // Clear icons
            ShuffleIcon?.ClearValue(FontIcon.ForegroundProperty);
            SkipBackIcon?.ClearValue(FontIcon.ForegroundProperty);
            PreviousIcon?.ClearValue(FontIcon.ForegroundProperty);
            NextIcon?.ClearValue(FontIcon.ForegroundProperty);
            SkipForwardIcon?.ClearValue(FontIcon.ForegroundProperty);
            RepeatIcon?.ClearValue(FontIcon.ForegroundProperty);
            AudioIcon?.ClearValue(FontIcon.ForegroundProperty);
            SubtitlesIcon?.ClearValue(FontIcon.ForegroundProperty);
            VolumeIcon?.ClearValue(FontIcon.ForegroundProperty);
            FlyoutVolumeIcon?.ClearValue(FontIcon.ForegroundProperty);
            TvEpisodeQueueIcon?.ClearValue(FontIcon.ForegroundProperty);
            TvEpisodeQueueButton?.ClearValue(Button.ForegroundProperty);
            LiquidGlassTuneIcon?.ClearValue(FontIcon.ForegroundProperty);
            LiquidGlassTuneButton?.ClearValue(Button.ForegroundProperty);
            FullscreenIcon?.ClearValue(FontIcon.ForegroundProperty);
            PipIcon?.ClearValue(FontIcon.ForegroundProperty);
            MoreIcon?.ClearValue(FontIcon.ForegroundProperty);
            FallbackIcon?.ClearValue(FontIcon.ForegroundProperty);
            PlayPauseIcon?.ClearValue(FontIcon.ForegroundProperty);
            ReplayIcon?.ClearValue(FontIcon.ForegroundProperty);
            StopIcon?.ClearValue(FontIcon.ForegroundProperty);

            // Clear buttons
            ShuffleButton?.ClearValue(Button.ForegroundProperty);
            SkipBackButton?.ClearValue(Button.ForegroundProperty);
            SkipBackBadgeText?.ClearValue(TextBlock.ForegroundProperty);
            PreviousButton?.ClearValue(Button.ForegroundProperty);
            NextButton?.ClearValue(Button.ForegroundProperty);
            SkipForwardButton?.ClearValue(Button.ForegroundProperty);
            SkipForwardBadgeText?.ClearValue(TextBlock.ForegroundProperty);
            RepeatButton?.ClearValue(Button.ForegroundProperty);
            AudioButton?.ClearValue(Button.ForegroundProperty);
            SubtitlesButton?.ClearValue(Button.ForegroundProperty);
            VolumeButton?.ClearValue(Button.ForegroundProperty);
            FlyoutVolumeButton?.ClearValue(Button.ForegroundProperty);
            FullscreenButton?.ClearValue(Button.ForegroundProperty);
            PipButton?.ClearValue(Button.ForegroundProperty);
            MoreButton?.ClearValue(Button.ForegroundProperty);
            PlayPauseButton?.ClearValue(Button.ForegroundProperty);
            ReplayButton?.ClearValue(Button.ForegroundProperty);
            StopButton?.ClearValue(Button.ForegroundProperty);

            if (BarGrid != null)
            {
                ApplyForegroundRecursively(BarGrid, false);
            }

            UpdateVolumeIcon();
            UpdateShuffleVisual();
            UpdateReplayVisual();
            UpdateRepeatVisual();
        }
    }

    private static void ApplyForegroundRecursively(DependencyObject root, bool isFullscreen)
    {
        if (root == null) return;

        var whiteBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
        var subWhiteBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255));

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);

            if (child is TextBlock tb)
            {
                if (isFullscreen)
                {
                    tb.Foreground = (tb.Name == "TrackArtistText") ? subWhiteBrush : whiteBrush;
                }
                else
                {
                    tb.ClearValue(TextBlock.ForegroundProperty);
                }
            }
            else if (child is FontIcon fi)
            {
                if (isFullscreen)
                {
                    fi.Foreground = whiteBrush;
                }
                else
                {
                    fi.ClearValue(FontIcon.ForegroundProperty);
                }
            }
            else if (child is Button btn)
            {
                if (isFullscreen)
                {
                    btn.Foreground = whiteBrush;
                }
                else
                {
                    btn.ClearValue(Button.ForegroundProperty);
                }
            }
            else if (child is ContentPresenter cp)
            {
                if (isFullscreen)
                {
                    cp.Foreground = whiteBrush;
                }
                else
                {
                    cp.ClearValue(ContentPresenter.ForegroundProperty);
                }
            }

            ApplyForegroundRecursively(child, isFullscreen);
        }
    }

    private void UpdateAcrylicBackground()
    {
        _hoverPopupStyleDirty = true;
        if (BarGrid == null)
        {
            return;
        }

        if (IsActiveFullscreenVideo)
        {
            var scheme = ThemeHelper.GetEffectiveFullscreenScheme();
            bool isFullscreenLiquidGlass = scheme == FullscreenControlsScheme.Glassy;
            bool hasVideoBacking = App.MainWindowInstance?.IsVideoPlaybackActive == true ||
                                   AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true;
            bool isFullscreenAcrylicBar = scheme == FullscreenControlsScheme.Acrylic && hasVideoBacking;
            if (isFullscreenLiquidGlass)
            {
                BarGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                BarGrid.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                BarGrid.BorderThickness = new Thickness(0);
            }
            else if (scheme == FullscreenControlsScheme.Acrylic)
            {
                if (isFullscreenAcrylicBar)
                {
                    ApplyBarChrome(
                        new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        ThemeHelper.GetUnifiedAcrylicBorderBrush(isLight: false, elevatedOverVideo: true));
                }
                else
                {
                    ApplyInAppFrostedAcrylic(isLight: false, elevatedOverVideo: true);
                }
            }
            else
            {
                BarGrid.Background = ThemeHelper.GetFullscreenControlsBackgroundBrush();
                BarGrid.BorderBrush = ThemeHelper.CreateFullscreenSpecularTopHighlightBrush();
                BarGrid.BorderThickness = new Thickness(0, 1, 0, 0);
            }
            BarGrid.Margin = new Thickness(0);
            BarGrid.CornerRadius = new CornerRadius(0);
            UpdateLiquidGlassBarHost(isFullscreenLiquidGlass, allowUiBackdrop: false, enableFullscreenAcrylicBar: isFullscreenAcrylicBar);
        }
        else if (_isFullscreenPresentation && App.MainWindowInstance?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
        {
            UpdateLiquidGlassBarHost(false);
            // Fullscreen audio / non-video fallback: smooth vertical gradient scrim float over video
            BarGrid.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0), Offset = 0.0 },
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(60, 0, 0, 0), Offset = 0.25 },
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(160, 0, 0, 0), Offset = 0.65 },
                    new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(230, 0, 0, 0), Offset = 1.0 }
                }
            };
            BarGrid.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            BarGrid.BorderThickness = new Thickness(0);
            BarGrid.Margin = new Thickness(0);
            BarGrid.CornerRadius = new CornerRadius(0);
        }
        else
        {
            // Normal Windowed mode: layout defaults
            ElementTheme effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
            bool isLight = effectiveTheme == ElementTheme.Light;
            BarGrid.Margin = new Thickness(0);
            BarGrid.CornerRadius = new CornerRadius(0);
            BarGrid.BorderThickness = new Thickness(0, 1, 0, 0);
            BarGrid.Translation = System.Numerics.Vector3.Zero;
            try { BarGrid.Shadow = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            var backdrop = AppServices.Settings.Current.BackdropType;
            bool isWindowedLiquidGlass = backdrop == AppThemeBackdrop.LiquidGlass;
            UpdateLiquidGlassBarHost(isWindowedLiquidGlass, allowUiBackdrop: isWindowedLiquidGlass);

            if (backdrop == AppThemeBackdrop.BackdropStudio)
            {
                var studioBar = AppServices.Settings.Current.StudioTransportBar;
                var studioBase = Services.Theme.WindowBackdropManager.ResolveStudioWindowBase();
                switch (studioBar)
                {
                    case StudioTransportBarStyle.FrostedAcrylic:
                        ApplyInAppFrostedAcrylic(
                            isLight,
                            backdrop: AppThemeBackdrop.Acrylic,
                            enableAccentChrome: true);
                        ApplyStudioFrostedAcrylicPolish(studioBase, isLight, effectiveTheme);
                        break;
                    case StudioTransportBarStyle.Transparent:
                        // Match Window base material across Mica, MicaAlt, Desktop Acrylic, or Solid
                        ApplyNonFullscreenBackdropBar(studioBase, isLight, effectiveTheme);
                        break;
                    case StudioTransportBarStyle.Solid:
                    default:
                        ApplySolidBar(isLight, effectiveTheme);
                        break;
                }
            }
            else if (backdrop == AppThemeBackdrop.CinematicAdaptive)
            {
                bool isVideoPlaying = App.MainWindowInstance?.IsVideoPlaybackActive == true;
                ApplyCinematicAdaptiveBar(isLight, effectiveTheme, isVideoPlaying);
            }
            else if (backdrop == AppThemeBackdrop.Acrylic)
            {
                // Keep Acrylic windowed bar on native DesktopAcrylicBackdrop matching the window & nav rail
                ApplyDesktopAcrylicBar(isLight, effectiveTheme);
            }
            else
            {
                // Directly match the active window backdrop
                ApplyNonFullscreenBackdropBar(backdrop, isLight, effectiveTheme);
            }
        }
    }

    private void ApplyNonFullscreenBackdropBar(AppThemeBackdrop backdrop, bool isLight, ElementTheme effectiveTheme)
    {
        switch (backdrop)
        {
            case AppThemeBackdrop.Mica:
                ApplyMicaBar(isLight, effectiveTheme);
                break;

            case AppThemeBackdrop.MicaAlt:
                ApplyMicaAltBar(isLight, effectiveTheme);
                break;

            case AppThemeBackdrop.Acrylic:
                ApplyDesktopAcrylicBar(isLight, effectiveTheme);
                break;

            case AppThemeBackdrop.LiquidGlass:
                ApplyLiquidGlassBar(isLight, effectiveTheme);
                break;

            case AppThemeBackdrop.Fluent:
                ApplyFluentBar(isLight, effectiveTheme);
                break;

            case AppThemeBackdrop.CinematicAdaptive:
                ApplyCinematicAdaptiveBar(isLight, effectiveTheme, App.MainWindowInstance?.IsVideoPlaybackActive == true);
                break;

            case AppThemeBackdrop.Solid:
            default:
                ApplySolidBar(isLight, effectiveTheme);
                break;
        }
    }

    private void ApplyBarChrome(Brush background, Brush borderBrush)
    {
        BarGrid.Background = background;
        BarGrid.BorderBrush = borderBrush;
        BarGrid.BorderThickness = new Thickness(0, 1, 0, 0);
    }

    private static Windows.UI.Color GetActiveAccentColor() =>
        ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default;

    private void ApplyMicaBar(bool isLight, ElementTheme effectiveTheme)
    {
        // Let the window's live MicaBackdrop (Base) flow seamlessly through the bottom chrome,
        // matching the navigation rail under a soft Fluent 2 hairline top divider.
        ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 16, darkDividerAlpha: 22);
    }

    private void ApplyMicaAltBar(bool isLight, ElementTheme effectiveTheme)
    {
        // Let the deeper MicaBackdrop (BaseAlt) shine cleanly through just like the navigation rail,
        // with a slightly crisper hairline divider suited to BaseAlt's richer surface depth.
        ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 20, darkDividerAlpha: 28);
    }

    private void ApplyDesktopAcrylicBar(bool isLight, ElementTheme effectiveTheme)
    {
        // Let the window's live DesktopAcrylicBackdrop flow seamlessly through the bottom bar
        // matching the navigation rail, under a crisp Acrylic hairline top divider.
        ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 24, darkDividerAlpha: 32);
    }

    private void ApplyNativeMicaBarChrome(bool isLight, byte lightDividerAlpha, byte darkDividerAlpha)
    {
        ApplyBarChrome(
            new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(lightDividerAlpha, 0, 0, 0)
                : Microsoft.UI.ColorHelper.FromArgb(darkDividerAlpha, 255, 255, 255)));
        SyncMicaPlayPauseAccentRing(isLight, enable: true);
        SyncMicaTransportButtonStates(enable: true);
        SyncMicaMetadataHoverChrome(isLight, enable: true);
    }

    private void ApplyFluentBar(bool isLight, ElementTheme effectiveTheme)
    {
        // Integrate the bottom transport rail into Layer 0 (MicaAlt shell) with a hairline
        // matching FluentLayerHost's Light/Dark border so TitleBar, Nav Rail, and TransportBar
        // form one cohesive Fluent 2 frame around the elevated Layer 1 workspace canvas.
        ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 16, darkDividerAlpha: 20);
    }

    private void ApplyCinematicAdaptiveBar(bool isLight, ElementTheme effectiveTheme, bool isVideoPlaying)
    {
        if (isVideoPlaying)
        {
            ApplyBarChrome(
                new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(245, 10, 10, 14)),
                ThemeHelper.GetFlyoutBorderBrush(AppThemeBackdrop.CinematicAdaptive, ElementTheme.Dark));
            SyncMicaPlayPauseAccentRing(isLight: false, enable: true);
            SyncMicaTransportButtonStates(enable: true);
            SyncMicaMetadataHoverChrome(isLight: false, enable: true);
            return;
        }

        // Idle mode: let the live MicaBase shell flow seamlessly through the bottom bar in both Light and Dark modes
        ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 18, darkDividerAlpha: 26);
    }

    private void ApplyInAppFrostedAcrylic(
        bool isLight,
        bool elevatedOverVideo = false,
        AppThemeBackdrop backdrop = AppThemeBackdrop.Acrylic,
        bool enableAccentChrome = false)
    {
        // Canonical Gaussian-blurred Acrylic surface calibrated to Screenshot 6 (Dark) and crisp frosted Light
        var bg = ThemeHelper.GetUnifiedAcrylicSurfaceBrush(backdrop, isLight, forPopupOverDesktopAcrylic: false);
        var border = ThemeHelper.GetUnifiedAcrylicBorderBrush(backdrop, isLight, elevatedOverVideo);
        ApplyBarChrome(bg, border);
        if (enableAccentChrome)
        {
            SyncMicaPlayPauseAccentRing(isLight, enable: true);
            SyncMicaTransportButtonStates(enable: true);
            SyncMicaMetadataHoverChrome(isLight, enable: true);
        }
    }

    /// <summary>
    /// Calibrates Backdrop Studio's FrostedAcrylic bar so it forms an unmistakable frosted glass shelf
    /// over Mica, MicaAlt, Acrylic, and Solid window bases in both Light and Dark modes without overlapping cards.
    /// </summary>
    private void ApplyStudioFrostedAcrylicPolish(AppThemeBackdrop studioBase, bool isLight, ElementTheme effectiveTheme)
    {
        var accent = GetActiveAccentColor();
        bool isSolidBase = studioBase == AppThemeBackdrop.Solid;

        if (!Services.Theme.SystemAccentProvider.IsTransparencyEnabled)
        {
            var fallbackFill = isLight
                ? ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 240, 242, 248), accent, 0.04)
                : ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 42, 44, 52), accent, 0.05);
            ApplyBarChrome(
                new SolidColorBrush(fallbackFill),
                ThemeHelper.GetUnifiedAcrylicBorderBrush(studioBase, isLight, elevatedOverVideo: false));
            return;
        }

        Windows.UI.Color tintColor = isLight
            ? ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 248, 249, 253), accent, 0.03)
            : ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 44, 46, 56), accent, 0.05);
        Windows.UI.Color fallbackColor = isLight
            ? Microsoft.UI.ColorHelper.FromArgb(238, 244, 245, 250)
            : Microsoft.UI.ColorHelper.FromArgb(236, 38, 40, 48);

        var frostedBrush = new Microsoft.UI.Xaml.Media.AcrylicBrush
        {
            AlwaysUseFallback = false,
            TintColor = tintColor,
            TintOpacity = isLight ? (isSolidBase ? 0.62 : 0.46) : (isSolidBase ? 0.56 : 0.48),
            TintLuminosityOpacity = isLight ? (isSolidBase ? 0.52 : 0.36) : (isSolidBase ? 0.48 : 0.36),
            FallbackColor = fallbackColor
        };

        Windows.UI.Color borderColor = isLight
            ? ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 208, 210, 218), accent, 0.08)
            : Microsoft.UI.ColorHelper.FromArgb(52, 255, 255, 255);
        if (isLight)
        {
            borderColor = Microsoft.UI.ColorHelper.FromArgb(32, borderColor.R, borderColor.G, borderColor.B);
        }

        ApplyBarChrome(frostedBrush, new SolidColorBrush(borderColor));
    }

    private void ApplySolidBar(bool isLight, ElementTheme effectiveTheme)
    {
        ApplyBarChrome(
            new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 245, 245, 248)
                : Microsoft.UI.ColorHelper.FromArgb(255, 34, 34, 38)),
            ThemeHelper.GetFlyoutBorderBrush(AppThemeBackdrop.Solid, effectiveTheme));
        SyncMicaPlayPauseAccentRing(isLight, enable: true);
        SyncMicaTransportButtonStates(enable: true);
        SyncMicaMetadataHoverChrome(isLight, enable: true);
    }

    private void ApplyLiquidGlassBar(bool isLight, ElementTheme effectiveTheme)
    {
        ApplyBarChrome(
            new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        BarGrid.BorderThickness = new Thickness(0);
    }

    private void UpdateLiquidGlassBarHost(bool active, bool allowUiBackdrop = false, bool enableFullscreenAcrylicBar = false)
    {
        bool shouldActivate = active && (allowUiBackdrop || AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true);

        if (enableFullscreenAcrylicBar && !shouldActivate && LiquidGlassRefractionHost != null)
        {
            if (LiquidGlassRefractionHost.Child is not LiquidGlassRefractionLens acrylicBarLens)
            {
                acrylicBarLens = new LiquidGlassRefractionLens
                {
                    LensCornerRadius = 0.0,
                    IsTopEdgeStrip = false,
                    MaterializeOnActivate = false,
                    Variant = LiquidGlassVariant.Acrylic,
                    BlurScale = 1.0,
                    RefractionScale = 0.0
                };
                LiquidGlassRefractionHost.Child = acrylicBarLens;
            }
            else
            {
                acrylicBarLens.LensCornerRadius = 0.0;
                acrylicBarLens.MaterializeOnActivate = false;
                acrylicBarLens.Variant = LiquidGlassVariant.Acrylic;
                acrylicBarLens.BlurScale = 1.0;
                acrylicBarLens.RefractionScale = 0.0;
            }
            LiquidGlassRefractionHost.Visibility = Visibility.Visible;
            acrylicBarLens.SetActive(true);
        }
        else
        {
            // Keep the full-width bar lens collapsed in favor of unobstructed floating circular droplets and pills
            if (LiquidGlassRefractionHost?.Child is LiquidGlassRefractionLens existingBarLens)
            {
                existingBarLens.SetActive(false);
            }
            if (LiquidGlassRefractionHost != null)
            {
                LiquidGlassRefractionHost.Visibility = Visibility.Collapsed;
            }
        }

        if (!shouldActivate)
        {
            HideHoverButtonGlass();
        }

        UpdateFloatingGlassBarChrome(shouldActivate);
        UpdatePlayPauseLiquidGlassHost(shouldActivate);
        UpdateLiquidGlassTuneButtonVisibility();
    }

    private bool _isCenterClusterAttached;

    private void EnsureCenterClusterAttached()
    {
        if (_isCenterClusterAttached || CenterClusterGlassHost == null || CenterControlsPanel == null)
        {
            return;
        }

        var slots = new System.Collections.Generic.List<ClusterSlotConfig>(9);
        void AddSlot(FrameworkElement? el, double radius, double semanticWeight = 0.0)
        {
            if (el != null)
            {
                slots.Add(new ClusterSlotConfig(el, radius, semanticWeight));
            }
        }

        AddSlot(ShuffleButton, 10.0);
        AddSlot(PreviousButton, 12.0);
        AddSlot(SkipBackButton, 10.0);
        AddSlot(ReplayButton, 10.0);
        AddSlot(PlayPauseButton, 14.0, semanticWeight: 1.0);
        AddSlot(StopButton, 10.0);
        AddSlot(SkipForwardButton, 10.0);
        AddSlot(NextButton, 12.0);
        AddSlot(RepeatButton, 10.0);

        CenterClusterGlassHost.AttachScope(CenterControlsPanel, slots);
        _isCenterClusterAttached = true;
    }

    private void UpdateFloatingGlassBarChrome(bool activate)
    {
        LiquidGlassVariant activeVariant = IsActiveFullscreenVideo
            ? LiquidGlassVariant.Clear
            : LiquidGlassVariant.Regular;
        var activePreset = Services.Display.LiquidGlassVideoFrameService.Instance.ActiveGlassyPreset;
        bool isWindowedFrosted = !IsActiveFullscreenVideo && activePreset == GlassyStylePreset.Frosted;
        double capsuleReadabilityLift = isWindowedFrosted ? 0.45 : 0.0;
        double capsuleMinBlurDip = isWindowedFrosted ? 12.0 : 0.0;

        SetCapsuleGlassHostActive(
            ProgressCapsuleGlassHost,
            activate,
            cornerRadius: LiquidGlassGeometry.ComputeConcentricRadius(15.0, 1.0),
            opticalLift: 0.25,
            variant: activeVariant,
            materialize: false,
            readabilityLift: capsuleReadabilityLift,
            minimumBlurRadiusDip: capsuleMinBlurDip);

        bool showMetadataGlass = activate && TrackMetadataButton?.Visibility == Visibility.Visible;
        if (TrackMetadataButton != null)
        {
            TrackMetadataButton.Padding = showMetadataGlass ? new Thickness(8, 4, 10, 4) : new Thickness(0);
        }
        SetCapsuleGlassHostActive(
            MetadataCapsuleGlassHost,
            showMetadataGlass,
            cornerRadius: LiquidGlassGeometry.ComputeConcentricRadius(16.0, 2.0),
            opticalLift: 0.28,
            variant: activeVariant,
            materialize: false,
            readabilityLift: capsuleReadabilityLift,
            minimumBlurRadiusDip: capsuleMinBlurDip);

        if (RightControlsPanel != null)
        {
            RightControlsPanel.Padding = activate ? new Thickness(6, 2, 6, 2) : new Thickness(0);
        }
        SetCapsuleGlassHostActive(
            RightControlsCapsuleGlassHost,
            activate,
            cornerRadius: LiquidGlassGeometry.ComputeConcentricRadius(22.0, 2.0),
            opticalLift: 0.28,
            variant: activeVariant,
            materialize: false,
            readabilityLift: capsuleReadabilityLift,
            minimumBlurRadiusDip: capsuleMinBlurDip);

        bool useClusterContainer = CenterClusterGlassHost != null;
        UpdatePrimaryCircularDropletButton(PreviousButton, useClusterContainer ? null : PreviousGlassHost, activate);
        UpdatePrimaryCircularDropletButton(NextButton, useClusterContainer ? null : NextGlassHost, activate);
        if (useClusterContainer)
        {
            SetCapsuleGlassHostActive(PreviousGlassHost, activate: false, cornerRadius: 11.0, opticalLift: 0.72);
            SetCapsuleGlassHostActive(NextGlassHost, activate: false, cornerRadius: 11.0, opticalLift: 0.72);
        }

        UpdateSecondaryCenterButtonGlassChrome(activate);
        UpdateRightClusterButtonGlassChrome(activate);

        if (CenterClusterGlassHost != null)
        {
            if (activate)
            {
                EnsureCenterClusterAttached();
                CenterClusterGlassHost.Variant = activeVariant;
                CenterClusterGlassHost.MaterializeOnActivate = false;
                CenterClusterGlassHost.ReadabilityLift = capsuleReadabilityLift;
                CenterClusterGlassHost.MinimumBlurRadiusDip = capsuleMinBlurDip;

                // Recommendation #2: keep fullscreen video .clear droplets colorless crystal glass;
                // apply subtle primary CTA accent presence only on windowed .regular Play/Pause.
                Windows.UI.Color accent = GetActiveAccentColor();
                CenterClusterGlassHost.SemanticAccentTint = IsActiveFullscreenVideo
                    ? Microsoft.UI.Colors.Transparent
                    : Microsoft.UI.ColorHelper.FromArgb(42, accent.R, accent.G, accent.B);
                CenterClusterGlassHost.SetActive(true);
                CenterClusterGlassHost.Invalidate();
            }
            else
            {
                CenterClusterGlassHost.SetActive(false);
            }
        }

        UpdateGlassyTextMicroShadows(activate);
    }

    private void UpdateGlassyTextMicroShadows(bool enable)
    {
        bool isLight = !IsActiveFullscreenVideo && ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        ApplyGlyphMicroShadow(ElapsedTimeShadowHost, ElapsedTimeText, enable, isLight);
        ApplyGlyphMicroShadow(TotalTimeShadowHost, TotalTimeText, enable, isLight);
        ApplyGlyphMicroShadow(TrackTitleShadowHost, TrackTitleText, enable, isLight);
        ApplyGlyphMicroShadow(TrackArtistShadowHost, TrackArtistText, enable, isLight);
    }

    private static void ApplyGlyphMicroShadow(Border? shadowHost, TextBlock? textBlock, bool enable, bool isLight)
    {
        if (shadowHost == null || textBlock == null) return;
        try
        {
            if (!enable || Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
            {
                ElementCompositionPreview.SetElementChildVisual(shadowHost, null);
                return;
            }

            var targetVisual = ElementCompositionPreview.GetElementVisual(textBlock);
            var compositor = targetVisual.Compositor;
            var shadow = compositor.CreateDropShadow();
            shadow.Color = isLight ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            shadow.BlurRadius = isLight ? 3.5f : 5.0f;
            shadow.Offset = new Vector3(0f, 1f, 0f);
            shadow.Opacity = isLight ? 0.65f : 0.72f;
            shadow.Mask = textBlock.GetAlphaMask();

            var sprite = compositor.CreateSpriteVisual();
            sprite.Shadow = shadow;
            var sizeAnim = compositor.CreateExpressionAnimation("target.Size");
            sizeAnim.SetReferenceParameter("target", targetVisual);
            sprite.StartAnimation("Size", sizeAnim);

            ElementCompositionPreview.SetElementChildVisual(shadowHost, sprite);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void UpdatePrimaryCircularDropletButton(Button? button, Border? glassHost, bool activate)
    {
        if (button != null)
        {
            if (activate)
            {
                button.Width = 40;
                button.Height = 40;
                button.ApplyTemplate();
                if (FindVisualChildByName<Border>(button, "ButtonContentBackground") is { } contentBg)
                {
                    contentBg.Width = 40;
                    contentBg.Height = 40;
                    contentBg.CornerRadius = new CornerRadius(12);
                    contentBg.BorderThickness = new Thickness(0);
                    contentBg.Opacity = 0.0;
                }
            }
            else
            {
                button.Width = 36;
                button.Height = 36;
                button.CornerRadius = new CornerRadius(10);
                RestoreTransportIconButtonChrome(button);
            }
        }

        if (glassHost != null)
        {
            SetCapsuleGlassHostActive(glassHost, activate, cornerRadius: 11.0, opticalLift: 0.72);
        }
    }

    private void UpdateSecondaryCenterButtonGlassChrome(bool activate)
    {
        Button?[] secondaryButtons = { ShuffleButton, SkipBackButton, ReplayButton, StopButton, SkipForwardButton, RepeatButton };
        foreach (var btn in secondaryButtons)
        {
            if (btn == null) continue;
            if (activate)
            {
                btn.ApplyTemplate();
                if (FindVisualChildByName<Border>(btn, "ButtonContentBackground") is not { } contentBg) continue;
                contentBg.Width = 34;
                contentBg.Height = 34;
                contentBg.CornerRadius = new CornerRadius(10);
                contentBg.BorderThickness = new Thickness(0);
                contentBg.Opacity = 0.0;
            }
            else
            {
                RestoreTransportIconButtonChrome(btn);
            }
        }
    }

    private void UpdateRightClusterButtonGlassChrome(bool activate)
    {
        Button?[] rightButtons =
        {
            AudioButton, SubtitlesButton, VolumeButton, FullscreenButton,
            PipButton, TvEpisodeQueueButton, LiquidGlassTuneButton, MoreButton
        };
        foreach (var btn in rightButtons)
        {
            if (btn == null) continue;
            if (activate)
            {
                btn.ApplyTemplate();
                if (FindVisualChildByName<Border>(btn, "ButtonContentBackground") is not { } contentBg) continue;
                contentBg.Width = 34;
                contentBg.Height = 34;
                contentBg.CornerRadius = new CornerRadius(10);
                contentBg.BorderThickness = new Thickness(0);
                contentBg.Opacity = 0.0;
            }
            else
            {
                RestoreTransportIconButtonChrome(btn);
            }
        }
    }

    private static void RestoreTransportIconButtonChrome(Button btn)
    {
        btn.ApplyTemplate();
        if (FindVisualChildByName<Border>(btn, "ButtonContentBackground") is not { } contentBg) return;
        contentBg.Width = 32;
        contentBg.Height = 32;
        contentBg.CornerRadius = new CornerRadius(7);
        contentBg.BorderThickness = new Thickness(1);
        contentBg.Opacity = 1.0;
    }

    private static void SetCapsuleGlassHostActive(
        Border? host,
        bool activate,
        double cornerRadius,
        double opticalLift,
        LiquidGlassVariant variant = LiquidGlassVariant.Regular,
        bool materialize = false,
        double readabilityLift = 0.0,
        double minimumBlurRadiusDip = 0.0)
    {
        if (host == null) return;

        if (activate)
        {
            if (host.Child is not LiquidGlassRefractionLens lens)
            {
                lens = new LiquidGlassRefractionLens
                {
                    LensCornerRadius = cornerRadius,
                    Variant = variant,
                    MaterializeOnActivate = materialize,
                    IsTopEdgeStrip = false,
                    IsNestedInGlassSurface = false,
                    BlurScale = 1.0,
                    RefractionScale = 1.0,
                    OpticalLiftStrength = opticalLift,
                    ReadabilityLift = readabilityLift,
                    MinimumBlurRadiusDip = minimumBlurRadiusDip
                };
                host.Child = lens;
            }
            else
            {
                lens.LensCornerRadius = cornerRadius;
                lens.Variant = variant;
                lens.MaterializeOnActivate = materialize;
                lens.IsTopEdgeStrip = false;
                lens.IsNestedInGlassSurface = false;
                lens.BlurScale = 1.0;
                lens.RefractionScale = 1.0;
                lens.OpticalLiftStrength = opticalLift;
                lens.ReadabilityLift = readabilityLift;
                lens.MinimumBlurRadiusDip = minimumBlurRadiusDip;
            }
            host.Visibility = Visibility.Visible;
            lens.SetActive(true);
        }
        else
        {
            if (host.Child is LiquidGlassRefractionLens existingLens)
            {
                existingLens.SetActive(false);
            }
            host.Visibility = Visibility.Collapsed;
        }
    }

    private bool _playPauseMicaHooksAttached;
    private bool _isPlayPauseHovered;
    private bool _isPlayPausePressed;
    private bool _isMicaPlayPauseActive;

    private bool _metadataMicaHooksAttached;
    private bool _isMetadataHovered;
    private bool _isMetadataPressed;
    private bool _isMicaMetadataChromeActive;

    private bool IsNativeMicaBarActive() =>
        (AppServices.Settings.Current.BackdropType == AppThemeBackdrop.Mica && !IsActiveFullscreenVideo) ||
        (AppServices.Settings.Current.BackdropType == AppThemeBackdrop.MicaAlt && !IsActiveFullscreenVideo);

    private static readonly SolidColorBrush _transparentGlassBrush = new(Microsoft.UI.Colors.Transparent);

    private void UpdatePlayPauseLiquidGlassHost(bool shouldActivate)
    {
        if (PlayPauseButton == null) return;

        PlayPauseButton.ApplyTemplate();
        var outerRing = FindVisualChildByName<Border>(PlayPauseButton, "OuterRing");
        var innerCircle = FindVisualChildByName<Border>(PlayPauseButton, "InnerCircle");

        if (shouldActivate)
        {
            _isMicaPlayPauseActive = false;
            SyncMicaTransportButtonStates(enable: false);
            SyncMicaMetadataHoverChrome(false, enable: false);

            // Prevent CleanPlayPauseButtonStyle's PointerOver/Pressed InnerCircle tint from painting over the Glassy glass lens.
            PlayPauseButton.Resources["SubtleFillColorSecondaryBrush"] = _transparentGlassBrush;
            PlayPauseButton.Resources["SubtleFillColorTertiaryBrush"] = _transparentGlassBrush;

            if (outerRing != null)
            {
                outerRing.Width = 48;
                outerRing.Height = 48;
                outerRing.CornerRadius = new CornerRadius(14);
                outerRing.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                outerRing.BorderThickness = new Thickness(0);
            }
            if (innerCircle != null)
            {
                innerCircle.CornerRadius = new CornerRadius(14);
                innerCircle.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                innerCircle.Visibility = Visibility.Collapsed;
            }
            bool useSinglePlayLens = CenterClusterGlassHost == null;
            SetCapsuleGlassHostActive(PlayPauseGlassHost, activate: useSinglePlayLens, cornerRadius: 13.0, opticalLift: 0.72);
        }
        else
        {
            if (innerCircle != null)
            {
                innerCircle.Visibility = Visibility.Visible;
            }
            PlayPauseButton.Resources.Remove("SubtleFillColorSecondaryBrush");
            PlayPauseButton.Resources.Remove("SubtleFillColorTertiaryBrush");

            bool isNativeMica = IsNativeMicaBarActive();
            bool useAccentBarChrome = isNativeMica || (AppServices.Settings.Current.BackdropType is AppThemeBackdrop.Acrylic or AppThemeBackdrop.Solid or AppThemeBackdrop.Fluent or AppThemeBackdrop.CinematicAdaptive or AppThemeBackdrop.BackdropStudio && !IsActiveFullscreenVideo);
            bool isLightMica = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            SyncMicaPlayPauseAccentRing(isLightMica, enable: useAccentBarChrome, outerRing: outerRing, innerCircle: innerCircle);
            if (!useAccentBarChrome)
            {
                SyncMicaTransportButtonStates(enable: false);
                SyncMicaMetadataHoverChrome(isLightMica, enable: false);
            }
            SetCapsuleGlassHostActive(PlayPauseGlassHost, activate: false, cornerRadius: 13.0, opticalLift: 0.72);
        }
    }

    private void EnsureMicaPlayPauseHooks()
    {
        if (_playPauseMicaHooksAttached || PlayPauseButton == null) return;
        _playPauseMicaHooksAttached = true;

        void RefreshIfMica()
        {
            if (_isMicaPlayPauseActive)
            {
                SyncMicaPlayPauseAccentRing(ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light, enable: true);
            }
        }

        PlayPauseButton.PointerEntered += (_, _) => { _isPlayPauseHovered = true; RefreshIfMica(); };
        PlayPauseButton.PointerExited += (_, _) => { _isPlayPauseHovered = false; _isPlayPausePressed = false; RefreshIfMica(); };
        PlayPauseButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { _isPlayPausePressed = true; RefreshIfMica(); }), handledEventsToo: true);
        PlayPauseButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { _isPlayPausePressed = false; RefreshIfMica(); }), handledEventsToo: true);
        PlayPauseButton.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => { _isPlayPausePressed = false; RefreshIfMica(); }), handledEventsToo: true);
        PlayPauseButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => { _isPlayPausePressed = false; _isPlayPauseHovered = false; RefreshIfMica(); }), handledEventsToo: true);
    }

    private void SyncMicaPlayPauseAccentRing(bool isLight, bool enable, Border? outerRing = null, Border? innerCircle = null)
    {
        if (PlayPauseButton == null) return;
        try
        {
            if (outerRing == null || innerCircle == null)
            {
                PlayPauseButton.ApplyTemplate();
                outerRing ??= FindVisualChildByName<Border>(PlayPauseButton, "OuterRing");
                innerCircle ??= FindVisualChildByName<Border>(PlayPauseButton, "InnerCircle");
            }

            _isMicaPlayPauseActive = enable;

            if (enable)
            {
                EnsureMicaPlayPauseHooks();
                Windows.UI.Color accent = GetActiveAccentColor();

                if (outerRing != null)
                {
                    outerRing.Width = 44;
                    outerRing.Height = 44;
                    outerRing.CornerRadius = new CornerRadius(13);
                    outerRing.BorderThickness = new Thickness(2);
                    outerRing.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    outerRing.BorderBrush = new SolidColorBrush(accent);
                }
                if (innerCircle != null)
                {
                    innerCircle.CornerRadius = new CornerRadius(11);
                    innerCircle.BorderThickness = new Thickness(0);
                    Windows.UI.Color fillColor;
                    if (isLight)
                    {
                        if (_isPlayPausePressed)
                        {
                            var pressed = ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 240, 242, 246), accent, 0.14);
                            fillColor = Microsoft.UI.ColorHelper.FromArgb(215, pressed.R, pressed.G, pressed.B);
                        }
                        else if (_isPlayPauseHovered)
                        {
                            var hover = ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255), accent, 0.08);
                            fillColor = Microsoft.UI.ColorHelper.FromArgb(190, hover.R, hover.G, hover.B);
                        }
                        else
                        {
                            // Keep Play/Pause clean squircle with zero persistent fill at rest
                            fillColor = Microsoft.UI.Colors.Transparent;
                        }
                    }
                    else
                    {
                        if (_isPlayPausePressed)
                        {
                            var pressed = ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 38, 38, 44), accent, 0.20);
                            fillColor = Microsoft.UI.ColorHelper.FromArgb(135, pressed.R, pressed.G, pressed.B);
                        }
                        else if (_isPlayPauseHovered)
                        {
                            var hover = ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 58, 58, 66), accent, 0.14);
                            fillColor = Microsoft.UI.ColorHelper.FromArgb(95, hover.R, hover.G, hover.B);
                        }
                        else
                        {
                            fillColor = Microsoft.UI.Colors.Transparent;
                        }
                    }
                    innerCircle.Background = new SolidColorBrush(fillColor);
                }
            }
            else
            {
                if (outerRing != null)
                {
                    outerRing.Width = 44;
                    outerRing.Height = 44;
                    outerRing.CornerRadius = new CornerRadius(13);
                    outerRing.BorderThickness = new Thickness(2);
                    outerRing.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    outerRing.BorderBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                        ?? new SolidColorBrush(GetActiveAccentColor());
                }
                if (innerCircle != null)
                {
                    innerCircle.CornerRadius = new CornerRadius(11);
                    innerCircle.BorderThickness = new Thickness(0);
                    innerCircle.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void SyncMicaTransportButtonStates(bool enable)
    {
        Button?[] iconButtons =
        {
            ShuffleButton, PreviousButton, SkipBackButton, ReplayButton, StopButton,
            SkipForwardButton, NextButton, RepeatButton, AudioButton, SubtitlesButton,
            VolumeButton, FlyoutVolumeButton, FullscreenButton, PipButton,
            TvEpisodeQueueButton, MoreButton
        };

        foreach (var btn in iconButtons)
        {
            if (btn == null) continue;
            try
            {
                RestoreTransportIconButtonChrome(btn);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void EnsureMicaMetadataHooks()
    {
        if (_metadataMicaHooksAttached || TrackMetadataButton == null) return;
        _metadataMicaHooksAttached = true;

        void RefreshIfMica()
        {
            if (_isMicaMetadataChromeActive)
            {
                SyncMicaMetadataHoverChrome(ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light, enable: true);
            }
        }

        TrackMetadataButton.PointerEntered += (_, _) => { _isMetadataHovered = true; RefreshIfMica(); };
        TrackMetadataButton.PointerExited += (_, _) => { _isMetadataHovered = false; _isMetadataPressed = false; RefreshIfMica(); };
        TrackMetadataButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { _isMetadataPressed = true; RefreshIfMica(); }), handledEventsToo: true);
        TrackMetadataButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => { _isMetadataPressed = false; RefreshIfMica(); }), handledEventsToo: true);
        TrackMetadataButton.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => { _isMetadataPressed = false; RefreshIfMica(); }), handledEventsToo: true);
        TrackMetadataButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => { _isMetadataPressed = false; _isMetadataHovered = false; RefreshIfMica(); }), handledEventsToo: true);
    }

    private void SyncMicaMetadataHoverChrome(bool isLight, bool enable)
    {
        if (TrackMetadataButton == null) return;

        bool wasActive = _isMicaMetadataChromeActive;
        _isMicaMetadataChromeActive = enable;

        if (enable)
        {
            EnsureMicaMetadataHooks();
            TrackMetadataButton.Padding = new Thickness(4, 4, 8, 4);
            TrackMetadataButton.CornerRadius = new CornerRadius(6);
            Windows.UI.Color bgColor;
            if (_isMetadataPressed)
            {
                bgColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(16, 0, 0, 0)
                    : Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255);
            }
            else if (_isMetadataHovered)
            {
                bgColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(10, 0, 0, 0)
                    : Microsoft.UI.ColorHelper.FromArgb(14, 255, 255, 255);
            }
            else
            {
                bgColor = Microsoft.UI.Colors.Transparent;
            }
            TrackMetadataButton.Background = new SolidColorBrush(bgColor);
        }
        else if (wasActive)
        {
            TrackMetadataButton.ClearValue(Button.BackgroundProperty);
            TrackMetadataButton.ClearValue(Control.CornerRadiusProperty);
            if (AppServices.Settings.Current.BackdropType != AppThemeBackdrop.LiquidGlass || IsActiveFullscreenVideo)
            {
                TrackMetadataButton.Padding = new Thickness(0);
            }
        }
    }

    private void UpdateLiquidGlassTuneButtonVisibility()
    {
        if (LiquidGlassTuneButton == null) return;
        bool isFullscreen = IsActiveFullscreenVideo || ThemeHelper.IsFullscreenPresentationActive;
        bool isFeatureOn = Services.Display.LiquidGlassVideoFrameService.IsLiquidGlassEnabledForVideo;
        // Fullscreen already exposes the top-right switcher + inline Glassy sliders in MainWindow.
        bool shouldShow = isFeatureOn && !isFullscreen && _currentLayoutState != TransportBarLayoutState.Compact;
        LiquidGlassTuneButton.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        LiquidGlassTuneButton.IsEnabled = shouldShow;
        if (!shouldShow && LiquidGlassTuneFlyout?.IsOpen == true)
        {
            LiquidGlassTuneFlyout.Hide();
        }
    }

    public void SetArtImageSource(ImageSource source)
    {
        if (ArtImage != null)
        {
            ArtImage.Source = source;
            if (!_isMiniVideoActive)
            {
                ArtImage.Visibility = source != null ? Visibility.Visible : Visibility.Collapsed;
                if (FallbackIcon != null)
                {
                    FallbackIcon.Visibility = source != null ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }
    }

    public bool HasActiveArtImage => ArtImage?.Source != null;

    public FrameworkElement? MiniPlayerHost => MiniAlbumArt;

    public void SetMiniVideoPlayer(MediaPlayer? player)
    {
        SetMiniVideoActive(player != null);
    }

    public void SetMiniVideoActive(bool active)
    {
        _isMiniVideoActive = active;
        RefreshMiniArtDimensions();

        if (ArtImage != null)
        {
            ArtImage.Visibility = active ? Visibility.Collapsed : (ArtImage.Source != null ? Visibility.Visible : Visibility.Collapsed);
        }
        if (FallbackIcon != null)
        {
            // Keep subtle centered fallback glyph underneath FloatingVideoContainer so delayed or unready mini-video surfaces never show a blank hole.
            FallbackIcon.Visibility = active
                ? Visibility.Visible
                : (ArtImage?.Source != null ? Visibility.Collapsed : Visibility.Visible);
        }
    }

    public static (string? Url, bool PreferEmbeddedArtwork) ResolveMiniArtworkSelection(
        MediaItem? track,
        CardOrientation orientation) =>
        TransportMiniPosterHelper.ResolveArtworkSelection(track, orientation);

    public static (double Width, double Height) ComputeMiniArtDimensions(
        double targetHeight,
        bool isMiniVideoActive,
        bool isVideoTrack,
        CardOrientation orientation) =>
        TransportMiniPosterHelper.ComputeDimensions(targetHeight, isMiniVideoActive, isVideoTrack, orientation);

    public void RefreshMiniArtworkAndDimensions()
    {
        RefreshMiniArtDimensions();

        if (FallbackIcon != null)
        {
            FallbackIcon.Glyph = CurrentTrack?.IsVideo == true ? "\uE714" : "\uE8D6";
        }

        if (ArtImage != null)
        {
            if (CurrentTrack is null)
            {
                _artTrackId = null;
                ArtImage.Source = null;
            }
            else
            {
                CardOrientation orientation = AppServices.Settings?.Current?.CardOrientation
                    ?? CardOrientation.Vertical;
                var (artUrl, preferEmbeddedArtwork) = ResolveMiniArtworkSelection(CurrentTrack, orientation);
                bool trackChanged = !string.Equals(_artTrackId, CurrentTrack.Id, StringComparison.Ordinal);

                if (preferEmbeddedArtwork)
                {
                    ArtImage.Source = CurrentTrack.Artwork;
                    _artTrackId = CurrentTrack.Id;
                }
                else if (!string.IsNullOrWhiteSpace(artUrl))
                {
                    int decodeWidth = (CurrentTrack.IsVideo && orientation == CardOrientation.Horizontal) ? 200 : 128;
                    ArtImage.Source = Helpers.ImageBindHelper.SafeImageFromUrl(artUrl, decodeWidth);
                    _artTrackId = CurrentTrack.Id;
                }
                else if (trackChanged)
                {
                    // Avoid clearing a live video frame snapshot when switching CardOrientation on local video without URL artwork.
                    ArtImage.Source = null;
                    _artTrackId = CurrentTrack.Id;
                }
            }

            if (!_isMiniVideoActive)
            {
                bool hasImage = ArtImage.Source != null;
                ArtImage.Visibility = hasImage ? Visibility.Visible : Visibility.Collapsed;
                if (FallbackIcon != null)
                {
                    FallbackIcon.Visibility = hasImage ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }
    }

    public void RefreshMiniArtDimensions()
    {
        if (MiniAlbumArt == null)
        {
            return;
        }

        CardOrientation orientation = AppServices.Settings?.Current?.CardOrientation
            ?? CardOrientation.Vertical;
        double baseHeight = _currentLayoutState switch
        {
            TransportBarLayoutState.Compact => 38.0,
            TransportBarLayoutState.Medium => 44.0,
            _ => 48.0
        };
        var (targetWidth, targetHeight) = ComputeMiniArtDimensions(
            baseHeight,
            _isMiniVideoActive,
            CurrentTrack?.IsVideo == true,
            orientation);

        if (Math.Abs(MiniAlbumArt.Width - targetWidth) > 0.5)
        {
            MiniAlbumArt.Width = targetWidth;
        }
        if (Math.Abs(MiniAlbumArt.Height - targetHeight) > 0.5)
        {
            MiniAlbumArt.Height = targetHeight;
        }

        // Always preserve the subtle card background fill even in mini-video mode so unready frames never leave an invisible cutout.
        MiniAlbumArt.ClearValue(Border.BackgroundProperty);
    }

    private void OnTrackClick(object sender, RoutedEventArgs e) => OnTrackInfoClick(sender, e);
    private void OnInfoClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        OnInfoButtonClick(sender, e);
    }
    private void OnReplayClick(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        if (ReplayIcon != null) TriggerIconClickAccent(ReplayIcon, ReplayButton);
        PositionChanged?.Invoke(this, 0d);
    }


    private static void EnsureSliderHaloUnclipped(Slider? slider)
    {
        if (slider == null) return;
        SliderHelper.ApplyCircularThumb(slider);
    }

    private static T? FindVisualChildByName<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T fe && fe.Name == name) return fe;
            var result = FindVisualChildByName<T>(child, name);
            if (result != null) return result;
        }
        return null;
    }

    public static bool IsRootMenuPresenter(MenuFlyoutPresenter? presenter)
    {
        if (presenter == null) return false;
        if (presenter.Tag is string s && s.StartsWith("ROOT_FLYOUT")) return true;
        var bar = App.MainWindowInstance?.TransportBarElement;
        if (bar != null)
        {
            try
            {
                foreach (var item in presenter.Items)
                {
                    if (item is MenuFlyoutItemBase mfib)
                    {
                        if (bar.MoreMenuFlyout?.Items.Contains(mfib) == true) return true;
                        if (bar.AudioMenuFlyout?.Items.Contains(mfib) == true) return true;
                        if (bar.SubtitlesMenuFlyout?.Items.Contains(mfib) == true) return true;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            var items = FindVisualChildren<MenuFlyoutItemBase>(presenter);
            foreach (var item in items)
            {
                if (bar.MoreMenuFlyout?.Items.Contains(item) == true) return true;
                if (bar.AudioMenuFlyout?.Items.Contains(item) == true) return true;
                if (bar.SubtitlesMenuFlyout?.Items.Contains(item) == true) return true;
            }
        }
        return false;
    }

    public static bool TryGetRootMenuPlacement(MenuFlyoutPresenter? presenter, double presenterWidth, double presenterHeight, double rootWidth, double margin, out double left, out double top)
    {
        left = 0;
        top = 0;
        var bar = App.MainWindowInstance?.TransportBarElement;
        if (bar != null)
        {
            FrameworkElement? anchorBtn = null;
            if (bar.AudioButton != null && bar.AudioMenuFlyout?.IsOpen == true)
            {
                anchorBtn = bar.AudioButton;
            }
            else if (bar.SubtitlesButton != null && bar.SubtitlesMenuFlyout?.IsOpen == true)
            {
                anchorBtn = bar.SubtitlesButton;
            }
            else if (bar.MoreButton != null && (bar.MoreMenuFlyout?.IsOpen == true || IsRootMenuPresenter(presenter)))
            {
                anchorBtn = bar.MoreButton;
            }

            if (anchorBtn != null && anchorBtn.IsLoaded)
            {
                try
                {
                    var btnTransform = anchorBtn.TransformToVisual(null);
                    var btnPos = btnTransform.TransformPoint(new Windows.Foundation.Point(0, 0));
                    if (btnPos.X > 0)
                    {
                        left = Math.Clamp(btnPos.X + anchorBtn.ActualWidth - presenterWidth, margin, Math.Max(margin, rootWidth - margin - presenterWidth));
                        top = Math.Max(margin, btnPos.Y - presenterHeight);
                        return true;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        return false;
    }

    private void SafeSetLocalResource(string key, object value)
    {
        // No-op: In WinUI 3, accessing or mutating this.Resources while TransportBar is being
        // reparented or during presentation mode transitions causes unmanaged WinRT IMap.HasKey
        // Access Violations (0xc0000005). Flyouts are styled directly via declarative styles
        // and ThemeHelper.
    }

    private static void SafeSetAppResource(string key, object value)
    {
        // No-op: In WinUI 3, App.MainWindowContent.Resources is sealed/immutable at runtime.
        // Mutating it causes first-chance COMException 0x800F0902. Flyouts are styled via
        // SafeSetLocalResource and declarative FlyoutPresenterStyles.
    }


    private void OnLumexTelemetryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.IsStreamingRemote)
            or nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.CompactQualityPillText)
            or nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.HealthState)
            or nameof(ViewModels.Lumex.LumexTelemetryOverlayViewModel.HealthSummaryText))
        {
            DispatcherQueue?.TryEnqueue(() => SyncLumexQualityPillUi(AppServices.LumexTelemetryViewModel));
        }
    }

    private void SyncLumexQualityPillUi(ViewModels.Lumex.LumexTelemetryOverlayViewModel lumexVm)
    {
        if (LumexStreamButton != null)
        {
            LumexStreamButton.Visibility = lumexVm.IsStreamingRemote ? Visibility.Visible : Visibility.Collapsed;
            string tip = string.IsNullOrWhiteSpace(lumexVm.HealthSummaryText)
                ? $"Lumex Quality & Stream Health ({lumexVm.CompactQualityPillText})"
                : $"Lumex ({lumexVm.CompactQualityPillText}) • {lumexVm.HealthSummaryText}";
            ToolTipService.SetToolTip(LumexStreamButton, tip);
        }

        if (LumexHealthBadgeDot != null)
        {
            string brushKey = lumexVm.HealthState switch
            {
                2 => "SystemFillColorCriticalBrush",
                1 => "SystemFillColorCautionBrush",
                _ => "SystemFillColorSuccessBrush"
            };
            if (Application.Current?.Resources?.TryGetValue(brushKey, out object? val) == true &&
                val is Microsoft.UI.Xaml.Media.Brush brush)
            {
                LumexHealthBadgeDot.Fill = brush;
            }
        }
    }

    private void OnLumexFlyoutOpening(object? sender, object e)
    {
        if (LumexFlyout != null && LumexFlyout.Content == null)
        {
            LumexFlyout.Content = new LumexStreamFlyout();
        }
    }

    public void ApplyAllFlyoutsTheming()
    {
        ApplyVolumeFlyoutTheming();
        ApplyLiquidGlassTuneFlyoutTheming();
        ApplyMenuFlyoutPresenterTheming(MoreButton?.Flyout as MenuFlyout ?? MoreMenuFlyout);
        ApplyMenuFlyoutPresenterTheming(AudioButton?.Flyout as MenuFlyout ?? AudioMenuFlyout);
        ApplyMenuFlyoutPresenterTheming(SubtitlesButton?.Flyout as MenuFlyout ?? SubtitlesMenuFlyout);
    }

    public void ApplyMenuFlyoutPresenterTheming(MenuFlyout? mf)
    {
        if (mf == null) return;

        bool isFullscreenVideo = IsActiveFullscreenVideo;
        var backdrop = AppServices.Settings.Current.BackdropType;
        var effectiveTheme = isFullscreenVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();

        Brush bgBrush = isFullscreenVideo
            ? ThemeHelper.CreateFullscreenFlyoutBackgroundBrush()
            : ThemeHelper.GetMenuFlyoutPresenterBackground(backdrop, effectiveTheme);
        Brush borderBrush = isFullscreenVideo
            ? ThemeHelper.GetFullscreenControlsBorderBrush()
            : ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
        var borderThickness = isFullscreenVideo ? ThemeHelper.GetFullscreenControlsBorderThickness() : new Thickness(1);


        SafeSetLocalResource("MenuFlyoutPresenterBackground", bgBrush);
        SafeSetLocalResource("MenuFlyoutPresenterBorderBrush", borderBrush);
        SafeSetLocalResource("SurfaceStrokeColorFlyoutBrush", borderBrush);
        SafeSetAppResource("MenuFlyoutPresenterBackground", bgBrush);
        SafeSetAppResource("MenuFlyoutPresenterBorderBrush", borderBrush);
        SafeSetAppResource("SurfaceStrokeColorFlyoutBrush", borderBrush);

        if (!mf.IsOpen)
        {
            try
            {
                if (isFullscreenVideo)
                {
                    if (ThemeHelper.GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)
                    {
                        var themedFsStyle = ThemeHelper.CreateThemedMenuFlyoutPresenterStyle(
                            bgBrush,
                            borderBrush,
                            borderThickness,
                            effectiveTheme);
                        if (!ReferenceEquals(mf.MenuFlyoutPresenterStyle, themedFsStyle))
                        {
                            mf.MenuFlyoutPresenterStyle = themedFsStyle;
                        }
                    }
                    else if (Application.Current?.Resources.TryGetValue("FullscreenCinematicMenuFlyoutPresenterStyle", out var fsStyle) == true && fsStyle is Style s && !ReferenceEquals(mf.MenuFlyoutPresenterStyle, s))
                    {
                        mf.MenuFlyoutPresenterStyle = s;
                    }
                }
                else
                {
                    Brush menuBgBrush = ThemeHelper.GetMenuFlyoutPresenterBackground(backdrop, effectiveTheme);
                    var themedStyle = ThemeHelper.CreateThemedMenuFlyoutPresenterStyle(
                        menuBgBrush,
                        borderBrush,
                        borderThickness,
                        effectiveTheme);
                    if (!ReferenceEquals(mf.MenuFlyoutPresenterStyle, themedStyle))
                    {
                        mf.MenuFlyoutPresenterStyle = themedStyle;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ApplyMenuFlyoutPresenterTheming] Style update failed: {ex.Message}");
            }
        }

        if (mf.IsOpen)
        {
            TraverseAndStyleMenuFlyout(mf);
        }
        UpdateOpenFlyoutPresenters(bgBrush, borderBrush, borderThickness, effectiveTheme);
    }

    private void TraverseAndStyleMenuFlyout(MenuFlyout? mf)
    {
        if (mf == null) return;
        bool isFullscreenVideo = IsActiveFullscreenVideo;
        if (!isFullscreenVideo) return;

        var bgBrush = ThemeHelper.CreateFullscreenFlyoutBackgroundBrush();
        var borderBrush = ThemeHelper.GetFullscreenControlsBorderBrush();
        var visitedPresenters = new System.Collections.Generic.HashSet<MenuFlyoutPresenter>();

        void StyleItems(System.Collections.Generic.IList<MenuFlyoutItemBase> items)
        {
            foreach (var item in items)
            {
                if (item is FrameworkElement fe)
                {
                    DependencyObject? curr = fe;
                    while (curr != null)
                    {
                        if (curr is MenuFlyoutPresenter mfp)
                        {
                            if (visitedPresenters.Add(mfp) && !ThemeHelper.IsPresenterStyled(mfp))
                            {
                                ThemeHelper.StyleFullscreenPresenter(mfp, bgBrush, borderBrush);
                            }
                            break;
                        }
                        curr = VisualTreeHelper.GetParent(curr);
                    }
                }
                if (item is MenuFlyoutSubItem sub)
                {
                    StyleItems(sub.Items);
                }
            }
        }

        StyleItems(mf.Items);
    }

    private void UpdateOpenFlyoutPresenters(Brush bgBrush, Brush borderBrush, Thickness borderThickness, ElementTheme effectiveTheme)
    {
        try
        {
            var xamlRoots = new System.Collections.Generic.HashSet<XamlRoot>();
            if (this.XamlRoot is { } xr0) xamlRoots.Add(xr0);
            if (App.MainWindowContent?.XamlRoot is { } xr1) xamlRoots.Add(xr1);
            if (App.MainWindowInstance?.Content?.XamlRoot is { } xr2) xamlRoots.Add(xr2);
            if (App.MainWindowInstance?.TransportBarElement?.XamlRoot is { } xr3) xamlRoots.Add(xr3);

            FlyoutHelper.CollectActiveXamlRoots(xamlRoots);
            bool isFullscreen = IsActiveFullscreenVideo;
            if (isFullscreen)
            {
                FlyoutHelper.StyleAllActiveFlyoutPresenters(bgBrush, borderBrush);
            }

            foreach (var xr in xamlRoots)
            {
                var openPopups = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xr);
                if (openPopups == null) continue;
                foreach (var p in openPopups)
                {
                    if (p == null || !p.IsOpen) continue;
                    if (p.Child is FrameworkElement childFe && childFe.ActualTheme != effectiveTheme && childFe.RequestedTheme != effectiveTheme)
                    {
                        childFe.RequestedTheme = effectiveTheme;
                    }

                    if (p.Child is MenuFlyoutPresenter mfp)
                    {
                        ApplyPresenterProperties(mfp, bgBrush, borderBrush, borderThickness, effectiveTheme);
                    }
                    else if (p.Child is FlyoutPresenter fp)
                    {
                        ApplyPresenterProperties(fp, bgBrush, borderBrush, borderThickness, effectiveTheme);
                    }
                    else if (p.Child is Border b)
                    {
                        var innerPresenter = FindVisualChild<Control>(b);
                        if (innerPresenter is MenuFlyoutPresenter or FlyoutPresenter)
                        {
                            if (b.ActualTheme != effectiveTheme && b.RequestedTheme != effectiveTheme) b.RequestedTheme = effectiveTheme;
                            if (b.Background != null) b.Background = null;
                            if (b.BorderThickness.Left != 0) b.BorderThickness = new Thickness(0);
                            if (b.BorderBrush != null) b.BorderBrush = null;
                            ApplyPresenterProperties(innerPresenter, bgBrush, borderBrush, borderThickness, effectiveTheme);
                        }
                        else if (effectiveTheme == ElementTheme.Dark && IsActiveFullscreenVideo)
                        {
                            b.Background = bgBrush;
                            b.BorderBrush = borderBrush;
                            b.BorderThickness = borderThickness;
                            b.CornerRadius = new CornerRadius(8);
                        }
                    }
                    else if (p.Child != null)
                    {
                        var controls = FindVisualChildren<Control>(p.Child);
                        foreach (var c in controls)
                        {
                            if (c is MenuFlyoutPresenter or FlyoutPresenter)
                            {
                                ApplyPresenterProperties(c, bgBrush, borderBrush, borderThickness, effectiveTheme);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UpdateOpenFlyoutPresenters] Error: {ex.Message}");
        }
    }

    private static void ApplyPresenterProperties(Control presenter, Brush bgBrush, Brush borderBrush, Thickness borderThickness, ElementTheme effectiveTheme)
    {
        bool isFullscreenVideo = ThemeHelper.IsFullscreenPresentationActive;

        if (isFullscreenVideo)
        {
            if (ThemeHelper.IsPresenterStyled(presenter) &&
                ReferenceEquals(presenter.Background, bgBrush) &&
                ReferenceEquals(presenter.BorderBrush, borderBrush))
            {
                return;
            }
            ThemeHelper.StyleFullscreenPresenter(presenter, bgBrush, borderBrush);
            return;
        }

        AppThemeBackdrop activeBackdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
        Brush effectiveBg = presenter is MenuFlyoutPresenter
            ? ThemeHelper.GetMenuFlyoutPresenterBackground(activeBackdrop, effectiveTheme)
            : ThemeHelper.GetVolumeFlyoutBackground(activeBackdrop, effectiveTheme, isFullscreenVideo: false);
        bool useDesktopAcrylic = ThemeHelper.ShouldUsePopupDesktopAcrylic(activeBackdrop, isFullscreenVideo: false);

        if (presenter.ActualTheme != effectiveTheme && presenter.RequestedTheme != effectiveTheme)
        {
            presenter.RequestedTheme = effectiveTheme;
        }
        if (!ReferenceEquals(presenter.Background, effectiveBg))
        {
            presenter.Background = effectiveBg;
        }
        if (!ReferenceEquals(presenter.BorderBrush, borderBrush))
        {
            presenter.BorderBrush = borderBrush;
        }
        if (presenter.BorderThickness != borderThickness)
        {
            presenter.BorderThickness = borderThickness;
        }
        if (presenter is FlyoutPresenter fp)
        {
            if (fp.CornerRadius.TopLeft != 8)
            {
                fp.CornerRadius = new CornerRadius(8);
            }
            FlyoutHelper.SyncPopupAcrylicBackdrop(fp, useDesktopAcrylic);
        }
        else if (presenter is MenuFlyoutPresenter mfp)
        {
            if (mfp.CornerRadius.TopLeft != 8)
            {
                mfp.CornerRadius = new CornerRadius(8);
            }
            FlyoutHelper.SyncPopupAcrylicBackdrop(mfp, useDesktopAcrylic);
        }

        try
        {
            var borders = FindVisualChildren<Border>(presenter);
            if (borders.Count > 0)
            {
                var rootBorder = borders[0];
                if (!ReferenceEquals(rootBorder.Background, effectiveBg)) rootBorder.Background = effectiveBg;
                if (!ReferenceEquals(rootBorder.BorderBrush, borderBrush)) rootBorder.BorderBrush = borderBrush;
                if (rootBorder.BorderThickness != borderThickness) rootBorder.BorderThickness = borderThickness;
                if (rootBorder.CornerRadius.TopLeft != 8) rootBorder.CornerRadius = new CornerRadius(8);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        bool enableLiquidGlass = AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass;
        if (enableLiquidGlass && App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
        {
            Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(mw.LiquidGlassCaptureHost);
        }
        ThemeHelper.UpdatePresenterLiquidGlassRefraction(presenter, enableLiquidGlass);
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var desc = FindVisualChild<T>(child);
            if (desc != null) return desc;
        }
        return null;
    }

    private static System.Collections.Generic.List<T> FindVisualChildren<T>(DependencyObject? parent) where T : DependencyObject
    {
        var results = new System.Collections.Generic.List<T>();
        FindVisualChildrenInternal(parent, results);
        return results;
    }

    private static void FindVisualChildrenInternal<T>(DependencyObject? parent, System.Collections.Generic.List<T> results) where T : DependencyObject
    {
        if (parent == null) return;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                results.Add(match);
            }
            FindVisualChildrenInternal(child, results);
        }
    }

    private static void ApplyDarkThemeToMenuFlyout(MenuFlyout? mf)
    {
        ThemeHelper.ApplyDarkThemeToMenuFlyout(mf);
    }

    private static void ApplyDarkThemeToMenuItem(MenuFlyoutItemBase? item)
    {
        ThemeHelper.ApplyDarkThemeToMenuItem(item);
    }


    private async void OnEditWithClipchampClick(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                try
                {
                    await LumiereMediaPlayer.Helpers.StreamingRouter.LaunchStreamUriAsync(new Uri("microsoft-clipchamp://"), "https://clipchamp.com/");
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnEditWithClipchampClick: {ex.Message}");
        }
    }


    private void EnsureSubmenuTransparencyListeners()
    {
        void AttachToSubItem(MenuFlyoutSubItem? sub)
        {
            if (sub == null) return;
            FlyoutHelper.MakeSubMenuFast(sub);
            sub.PointerEntered -= OnSubItemPointerEntered;
            sub.PointerEntered += OnSubItemPointerEntered;
            foreach (var item in sub.Items)
            {
                if (item is MenuFlyoutSubItem childSub)
                {
                    AttachToSubItem(childSub);
                }
            }
        }

        AttachToSubItem(MenuSpeedSubItem);
        AttachToSubItem(MenuSleepTimerSubItem);
        AttachToSubItem(AudioDevicesSubItem);
        AttachToSubItem(MenuVideoSettingsSubItem);
        AttachToSubItem(MenuAspectRatioItem);
        AttachToSubItem(MenuZoomItem);
    }

    private void OnSubItemPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }
    }

    private void OnMoreButtonClick(object sender, RoutedEventArgs e)
    {
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }
    }

    private static FontFamily SymbolFontFamily =>
        Application.Current?.Resources.TryGetValue("SymbolThemeFontFamily", out var sf) == true && sf is FontFamily ff
            ? ff
            : new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

    public event EventHandler? BarGridTapped;

    private void OnBarGridTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        bool isInteractive = false;
        while (source != null && source != this)
        {
            if (source is Button || source is Slider || source is ToggleButton || source is MenuFlyout || source is FlyoutBase || source is Thumb)
            {
                isInteractive = true;
                break;
            }
            source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source);
        }

        if (!isInteractive)
        {
            BarGridTapped?.Invoke(this, EventArgs.Empty);
        }

        // Always mark as handled to prevent bubbling up to the video player (which toggles play/pause)
        e.Handled = true;
    }

    private enum TransportBarLayoutState
    {
        Wide,
        Medium,
        Compact
    }

    private TransportBarLayoutState _currentLayoutState = TransportBarLayoutState.Wide;

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0) return;

        TransportBarLayoutState targetState;
        if (width >= 960.0)
        {
            targetState = TransportBarLayoutState.Wide;
        }
        else if (width >= 680.0)
        {
            targetState = TransportBarLayoutState.Medium;
        }
        else
        {
            targetState = TransportBarLayoutState.Compact;
        }

        _currentLayoutState = targetState;

        bool isVideo = CurrentTrack?.IsVideo == true;

        switch (targetState)
        {
            case TransportBarLayoutState.Wide:
                if (ShuffleButton != null) ShuffleButton.Visibility = Visibility.Visible;
                if (SkipBackButton != null) SkipBackButton.Visibility = Visibility.Visible;
                if (ReplayButton != null) ReplayButton.Visibility = IsActiveFullscreenVideo ? Visibility.Collapsed : Visibility.Visible;
                if (StopButton != null) StopButton.Visibility = IsActiveFullscreenVideo ? Visibility.Collapsed : Visibility.Visible;
                if (SkipForwardButton != null) SkipForwardButton.Visibility = Visibility.Visible;
                if (RepeatButton != null) RepeatButton.Visibility = Visibility.Visible;
                if (CenterControlsPanel != null) CenterControlsPanel.Spacing = 12;

                if (AudioButton != null) AudioButton.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
                if (SubtitlesButton != null) SubtitlesButton.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
                if (FullscreenButton != null)
                {
                    FullscreenButton.Visibility = Visibility.Visible;
                    FullscreenButton.IsEnabled = isVideo;
                }
                if (PipButton != null) PipButton.Visibility = Visibility.Visible;
                if (RightControlsPanel != null) RightControlsPanel.Spacing = 8;

                if (MenuResponsiveSeparator != null) MenuResponsiveSeparator.Visibility = Visibility.Collapsed;
                if (MenuResponsiveShuffleItem != null) MenuResponsiveShuffleItem.Visibility = Visibility.Collapsed;
                if (MenuResponsiveRepeatItem != null) MenuResponsiveRepeatItem.Visibility = Visibility.Collapsed;
                if (MenuResponsiveFullscreenItem != null) MenuResponsiveFullscreenItem.Visibility = Visibility.Collapsed;
                if (MenuResponsivePipItem != null) MenuResponsivePipItem.Visibility = Visibility.Collapsed;
                break;

            case TransportBarLayoutState.Medium:
                if (ShuffleButton != null) ShuffleButton.Visibility = Visibility.Visible;
                if (SkipBackButton != null) SkipBackButton.Visibility = Visibility.Collapsed;
                if (ReplayButton != null) ReplayButton.Visibility = Visibility.Collapsed;
                if (StopButton != null) StopButton.Visibility = Visibility.Collapsed;
                if (SkipForwardButton != null) SkipForwardButton.Visibility = Visibility.Collapsed;
                if (RepeatButton != null) RepeatButton.Visibility = Visibility.Visible;
                if (CenterControlsPanel != null) CenterControlsPanel.Spacing = 8;

                if (AudioButton != null) AudioButton.Visibility = Visibility.Collapsed;
                if (SubtitlesButton != null) SubtitlesButton.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
                if (FullscreenButton != null)
                {
                    FullscreenButton.Visibility = Visibility.Visible;
                    FullscreenButton.IsEnabled = isVideo;
                }
                if (PipButton != null) PipButton.Visibility = Visibility.Collapsed;
                if (RightControlsPanel != null) RightControlsPanel.Spacing = 6;

                if (MenuResponsiveSeparator != null) MenuResponsiveSeparator.Visibility = Visibility.Visible;
                if (MenuResponsiveShuffleItem != null) MenuResponsiveShuffleItem.Visibility = Visibility.Collapsed;
                if (MenuResponsiveRepeatItem != null) MenuResponsiveRepeatItem.Visibility = Visibility.Collapsed;
                if (MenuResponsiveFullscreenItem != null) MenuResponsiveFullscreenItem.Visibility = Visibility.Collapsed;
                if (MenuResponsivePipItem != null) MenuResponsivePipItem.Visibility = Visibility.Visible;
                break;

            case TransportBarLayoutState.Compact:
                if (ShuffleButton != null) ShuffleButton.Visibility = Visibility.Collapsed;
                if (SkipBackButton != null) SkipBackButton.Visibility = Visibility.Collapsed;
                if (ReplayButton != null) ReplayButton.Visibility = Visibility.Collapsed;
                if (StopButton != null) StopButton.Visibility = Visibility.Collapsed;
                if (SkipForwardButton != null) SkipForwardButton.Visibility = Visibility.Collapsed;
                if (RepeatButton != null) RepeatButton.Visibility = Visibility.Collapsed;
                if (CenterControlsPanel != null) CenterControlsPanel.Spacing = 6;

                if (AudioButton != null) AudioButton.Visibility = Visibility.Collapsed;
                if (SubtitlesButton != null) SubtitlesButton.Visibility = Visibility.Collapsed;
                if (FullscreenButton != null) FullscreenButton.Visibility = Visibility.Collapsed;
                if (PipButton != null) PipButton.Visibility = Visibility.Collapsed;
                if (RightControlsPanel != null) RightControlsPanel.Spacing = 4;

                if (MenuResponsiveSeparator != null) MenuResponsiveSeparator.Visibility = Visibility.Visible;
                if (MenuResponsiveShuffleItem != null) MenuResponsiveShuffleItem.Visibility = Visibility.Visible;
                if (MenuResponsiveRepeatItem != null) MenuResponsiveRepeatItem.Visibility = Visibility.Visible;
                if (MenuResponsiveFullscreenItem != null) MenuResponsiveFullscreenItem.Visibility = Visibility.Visible;
                if (MenuResponsivePipItem != null) MenuResponsivePipItem.Visibility = Visibility.Visible;
                break;
        }

        RefreshMiniArtDimensions();

        if (TrackMetadataButton != null)
        {
            double centerEst = targetState == TransportBarLayoutState.Wide ? 420.0 : (targetState == TransportBarLayoutState.Medium ? 230.0 : 140.0);
            double sideBudget = Math.Max(80.0, (width - centerEst) / 2.0 - 24.0);
            TrackMetadataButton.MaxWidth = sideBudget;
        }

        if (ProgressRowGrid != null)
        {
            ProgressRowGrid.Margin = width < 520.0 ? new Thickness(10, 4, 10, 0) : new Thickness(16, 6, 16, 0);
            ProgressRowGrid.ColumnSpacing = width < 520.0 ? 8 : 12;
        }
        if (ElapsedTimeText != null) ElapsedTimeText.FontSize = width < 520.0 ? 11 : 12;
        if (TotalTimeText != null) TotalTimeText.FontSize = width < 520.0 ? 11 : 12;
        UpdateLiquidGlassTuneButtonVisibility();
        CenterClusterGlassHost?.Invalidate();
    }

    #region Transport Bar Icon Theming and Click Animation

    private sealed class IconDecayState
    {
        public required SolidColorBrush Brush { get; init; }
        public required Windows.UI.Color StartColor { get; init; }
        public required Windows.UI.Color TargetColor { get; init; }
        public required long StartTicks { get; init; }
        public Action? OnCompleted { get; init; }
    }

    private readonly Dictionary<Button, FontIcon> _transportButtonIcons = new();
    private readonly Dictionary<FontIcon, Button> _iconToTransportButton = new();
    private readonly Dictionary<FontIcon, IconDecayState> _iconDecayStates = new();
    private readonly List<FontIcon> _completedIconDecays = new();
    private DispatcherTimer? _iconDecayTimer;
    private readonly HashSet<FontIcon> _pressedIcons = new();
    private Button? _hoveredGlassButton;
    private bool _isIconThemingInitialized;

    private void CancelIconDecayAnimation(FontIcon? icon)
    {
        if (icon != null && _iconDecayStates.Remove(icon) && _iconDecayStates.Count == 0)
        {
            _iconDecayTimer?.Stop();
        }
    }

    public void InitializeTransportIconTheming()
    {
        if (_isIconThemingInitialized) return;
        _isIconThemingInitialized = true;

        if (BarGrid != null)
        {
            BarGrid.PointerExited += (_, _) => HideHoverButtonGlass();
        }

        RegisterTransportButton(PlayPauseButton, PlayPauseIcon);
        RegisterTransportButton(ShuffleButton, ShuffleIcon);
        RegisterTransportButton(PreviousButton, PreviousIcon);
        RegisterTransportButton(SkipBackButton, SkipBackIcon);
        RegisterTransportButton(ReplayButton, ReplayIcon);
        RegisterTransportButton(StopButton, StopIcon);
        RegisterTransportButton(SkipForwardButton, SkipForwardIcon);
        RegisterTransportButton(NextButton, NextIcon);
        RegisterTransportButton(RepeatButton, RepeatIcon);
        RegisterTransportButton(AudioButton, AudioIcon);
        RegisterTransportButton(SubtitlesButton, SubtitlesIcon);
        RegisterTransportButton(VolumeButton, VolumeIcon);
        RegisterTransportButton(FlyoutVolumeButton, FlyoutVolumeIcon);
        RegisterTransportButton(FullscreenButton, FullscreenIcon);
        RegisterTransportButton(PipButton, PipIcon);
        RegisterTransportButton(TvEpisodeQueueButton, TvEpisodeQueueIcon);
        RegisterTransportButton(LiquidGlassTuneButton, LiquidGlassTuneIcon);
        RegisterTransportButton(MoreButton, MoreIcon);

        if (AudioMenuFlyout != null)
        {
            AudioMenuFlyout.Closed += (_, _) =>
            {
                if (AudioIcon != null)
                {
                    if (IsActiveFullscreenVideo || ShouldIconStayAccent(AudioIcon))
                    {
                        RestoreIconIdleForeground(AudioIcon);
                    }
                    else
                    {
                        StartIconDecayAnimation(AudioIcon, GetCurrentAccentColor(), GetNormalIconColor(), () => RestoreIconIdleForeground(AudioIcon));
                    }
                }
            };
        }
        if (SubtitlesMenuFlyout != null)
        {
            SubtitlesMenuFlyout.Closed += (_, _) =>
            {
                if (SubtitlesIcon != null)
                {
                    if (IsActiveFullscreenVideo || ShouldIconStayAccent(SubtitlesIcon))
                    {
                        RestoreIconIdleForeground(SubtitlesIcon);
                    }
                    else
                    {
                        StartIconDecayAnimation(SubtitlesIcon, GetCurrentAccentColor(), GetNormalIconColor(), () => RestoreIconIdleForeground(SubtitlesIcon));
                    }
                }
            };
        }
        if (MoreMenuFlyout != null)
        {
            MoreMenuFlyout.Closed += (_, _) =>
            {
                if (MoreIcon != null)
                {
                    if (IsActiveFullscreenVideo || ShouldIconStayAccent(MoreIcon))
                    {
                        RestoreIconIdleForeground(MoreIcon);
                    }
                    else
                    {
                        StartIconDecayAnimation(MoreIcon, GetCurrentAccentColor(), GetNormalIconColor(), () => RestoreIconIdleForeground(MoreIcon));
                    }
                }
            };
        }
        if (VolumeFlyout != null)
        {
            VolumeFlyout.Closed += (_, _) =>
            {
                if (VolumeIcon != null)
                {
                    RestoreIconIdleForeground(VolumeIcon);
                }
            };
        }
        if (LiquidGlassTuneFlyout != null)
        {
            LiquidGlassTuneFlyout.Closed += (_, _) =>
            {
                FlushLiquidGlassSettingsSave();
                if (LiquidGlassTuneIcon != null)
                {
                    RestoreIconIdleForeground(LiquidGlassTuneIcon);
                }
            };
        }
    }

    private void RefreshTransportButtonsEnabledForeground()
    {
        foreach (var (_, icon) in _transportButtonIcons)
        {
            RestoreIconIdleForeground(icon);
        }
    }

    private void RegisterTransportButton(Button? button, FontIcon? icon)
    {
        if (button == null || icon == null) return;

        _transportButtonIcons[button] = icon;
        _iconToTransportButton[icon] = button;

        button.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (s, _) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                RestoreIconIdleForeground(ico);
            }
        });

        button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((s, e) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                OnTransportButtonPointerPressed(ico, btn);
            }
        }), handledEventsToo: true);

        button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((s, e) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                OnTransportButtonPointerReleased(ico, btn);
            }
        }), handledEventsToo: true);

        button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((s, e) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                OnTransportButtonPointerCanceled(ico, btn);
            }
        }), handledEventsToo: true);

        button.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((s, e) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                OnTransportButtonPointerCanceled(ico, btn);
            }
        }), handledEventsToo: true);

        button.Click += (s, e) =>
        {
            if (s is Button btn && _transportButtonIcons.TryGetValue(btn, out var ico))
            {
                TriggerIconClickAccent(ico, btn);
            }
        };

        button.PointerEntered += (s, _) =>
        {
            if (s is Button btn) ShowHoverButtonGlass(btn);
        };
        button.PointerExited += (s, _) =>
        {
            if (s is Button btn) HideHoverButtonGlass(btn);
        };
    }

    private void ShowHoverButtonGlass(Button button)
    {
        bool isFullscreenLiquidGlass = IsActiveFullscreenVideo &&
            Services.Display.LiquidGlassVideoFrameService.IsLiquidGlassEnabledForVideo &&
            (AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true || App.MainWindowInstance?.IsVideoPlaybackActive == true);
        bool isWindowedLiquidGlass = !IsActiveFullscreenVideo &&
            AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass;

        bool handledByCluster = CenterClusterGlassHost?.Visibility == Visibility.Visible &&
                                ReferenceEquals(button?.Parent, CenterControlsPanel);

        if (button == null ||
            handledByCluster ||
            button == PlayPauseButton ||
            button == PreviousButton ||
            button == NextButton ||
            button == FlyoutVolumeButton ||
            !(isFullscreenLiquidGlass || isWindowedLiquidGlass) ||
            BarGrid == null ||
            HoverButtonGlassCanvas == null ||
            HoverButtonGlassHost == null ||
            !button.IsLoaded ||
            button.Visibility != Visibility.Visible ||
            button.XamlRoot != BarGrid.XamlRoot)
        {
            return;
        }

        try
        {
            double logicalW = (!double.IsNaN(button.Width) && button.Width > 0) ? button.Width : button.ActualWidth;
            double logicalH = (!double.IsNaN(button.Height) && button.Height > 0) ? button.Height : button.ActualHeight;
            if (logicalW <= 0 || logicalH <= 0 || button.ActualWidth <= 0 || button.ActualHeight <= 0) return;

            double scale = BarGrid.XamlRoot?.RasterizationScale > 0 ? BarGrid.XamlRoot.RasterizationScale : 1.0;
            static double SnapDip(double dip, double rasterScale) =>
                Math.Round(dip * rasterScale, MidpointRounding.AwayFromZero) / rasterScale;

            double targetW = SnapDip(Math.Max(30.0, logicalW - 2.0), scale);
            double targetH = SnapDip(Math.Max(30.0, logicalH - 2.0), scale);
            float cornerRadius = (float)Math.Clamp(Math.Round(Math.Min(targetW, targetH) * 0.30, 1), 8.0, 14.0);

            var centerInBar = button.TransformToVisual(BarGrid)
                .TransformPoint(new Windows.Foundation.Point(button.ActualWidth * 0.5, button.ActualHeight * 0.5));
            double snappedLeft = SnapDip(centerInBar.X - targetW * 0.5, scale);
            double snappedTop = SnapDip(centerInBar.Y - targetH * 0.5, scale);
            Canvas.SetLeft(HoverButtonGlassHost, snappedLeft);
            Canvas.SetTop(HoverButtonGlassHost, snappedTop);
            HoverButtonGlassHost.Width = targetW;
            HoverButtonGlassHost.Height = targetH;
            HoverButtonGlassHost.CornerRadius = new CornerRadius(cornerRadius);
            HoverButtonGlassHost.BorderThickness = new Thickness(0);

            bool isNestedInRightCapsule = RightControlsCapsuleGlassHost?.Visibility == Visibility.Visible &&
                                          ReferenceEquals(button.Parent, RightControlsPanel);
            // Outer RightControlsCapsuleGlassHost already runs live backdrop refraction; keep nested hover lens
            // purely optical/sheen with zero overlapping displacement shader dispatch or materialize timer churn.
            double hoverRefraction = isNestedInRightCapsule ? 0.0 : 1.0;
            bool hoverMaterialize = !isNestedInRightCapsule;

            if (HoverButtonGlassHost.Child is not LiquidGlassRefractionLens hoverLens)
            {
                hoverLens = new LiquidGlassRefractionLens
                {
                    LensCornerRadius = cornerRadius,
                    MaterializeOnActivate = hoverMaterialize,
                    Variant = isFullscreenLiquidGlass ? LiquidGlassVariant.Clear : LiquidGlassVariant.Regular,
                    IsTopEdgeStrip = false,
                    IsNestedInGlassSurface = isNestedInRightCapsule,
                    BlurScale = 1.0,
                    RefractionScale = hoverRefraction,
                    OpticalLiftStrength = isNestedInRightCapsule ? 0.45 : 0.65
                };
                HoverButtonGlassHost.Child = hoverLens;
            }
            else
            {
                hoverLens.LensCornerRadius = cornerRadius;
                hoverLens.MaterializeOnActivate = hoverMaterialize;
                hoverLens.Variant = isFullscreenLiquidGlass ? LiquidGlassVariant.Clear : LiquidGlassVariant.Regular;
                hoverLens.IsNestedInGlassSurface = isNestedInRightCapsule;
                hoverLens.BlurScale = 1.0;
                hoverLens.RefractionScale = hoverRefraction;
                hoverLens.OpticalLiftStrength = isNestedInRightCapsule ? 0.45 : 0.65;
            }

            if (_hoveredGlassButton != null && !ReferenceEquals(_hoveredGlassButton, button))
            {
                SpringAnimationHelper.SetCompanionTarget(_hoveredGlassButton, null);
            }
            _hoveredGlassButton = button;
            hoverLens.InvalidateOriginCache();
            HoverButtonGlassCanvas.Visibility = Visibility.Visible;
            HoverButtonGlassHost.Visibility = Visibility.Visible;
            hoverLens.SetActive(true);
            SpringAnimationHelper.SetCompanionTarget(button, HoverButtonGlassHost);
            SpringAnimationHelper.AnimateHoverCompanion(button, HoverButtonGlassHost, targetW, targetH);
        }
        catch
        {
            HideHoverButtonGlass();
        }
    }

    private void HideHoverButtonGlass(Button? leavingButton = null)
    {
        if (leavingButton != null && _hoveredGlassButton != null && !ReferenceEquals(leavingButton, _hoveredGlassButton))
        {
            return;
        }

        if (_hoveredGlassButton != null)
        {
            SpringAnimationHelper.SetCompanionTarget(_hoveredGlassButton, null);
        }
        _hoveredGlassButton = null;
        if (HoverButtonGlassHost != null)
        {
            SpringAnimationHelper.ResetVisualScaleImmediate(HoverButtonGlassHost);
        }
        if (HoverButtonGlassHost?.Child is LiquidGlassRefractionLens existingLens)
        {
            existingLens.SetActive(false);
        }
        if (HoverButtonGlassHost != null)
        {
            HoverButtonGlassHost.Visibility = Visibility.Collapsed;
        }
        if (HoverButtonGlassCanvas != null)
        {
            HoverButtonGlassCanvas.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTransportButtonPointerPressed(FontIcon icon, Button button)
    {
        if (icon == null) return;
        _pressedIcons.Add(icon);

        CancelIconDecayAnimation(icon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            RestoreIconIdleForeground(icon);
            return;
        }

        if (icon == VolumeIcon || icon == FlyoutVolumeIcon)
        {
            UpdateVolumeIcon();
            return;
        }

        var accentColor = GetCurrentAccentColor();
        icon.Foreground = new SolidColorBrush(accentColor);
    }

    private void OnTransportButtonPointerReleased(FontIcon icon, Button button)
    {
        if (icon == null) return;
        _pressedIcons.Remove(icon);
        TriggerIconClickAccent(icon, button);
    }

    private void OnTransportButtonPointerCanceled(FontIcon icon, Button button)
    {
        if (icon == null) return;
        _pressedIcons.Remove(icon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            RestoreIconIdleForeground(icon);
            return;
        }

        if (ShouldIconStayAccent(icon))
        {
            RestoreIconIdleForeground(icon);
        }
        else
        {
            var accentColor = GetCurrentAccentColor();
            var normalColor = GetNormalIconColor();
            StartIconDecayAnimation(icon, accentColor, normalColor, () => RestoreIconIdleForeground(icon));
        }
    }

    public void TriggerIconClickAccent(FontIcon icon, Button? button = null)
    {
        if (icon == null) return;

        CancelIconDecayAnimation(icon);

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            RestoreIconIdleForeground(icon);
            return;
        }

        var accentColor = GetCurrentAccentColor();
        if (ShouldIconStayAccent(icon))
        {
            RestoreIconIdleForeground(icon);
            return;
        }

        var normalColor = GetNormalIconColor();
        StartIconDecayAnimation(icon, accentColor, normalColor, () => RestoreIconIdleForeground(icon));
    }

    private void StartIconDecayAnimation(FontIcon icon, Windows.UI.Color startColor, Windows.UI.Color targetColor, Action? onCompleted = null)
    {
        if (icon == null) return;

        CancelIconDecayAnimation(icon);

        var animBrush = new SolidColorBrush(startColor);
        icon.Foreground = animBrush;

        _iconDecayStates[icon] = new IconDecayState
        {
            Brush = animBrush,
            StartColor = startColor,
            TargetColor = targetColor,
            StartTicks = Environment.TickCount64,
            OnCompleted = onCompleted
        };

        if (_iconDecayTimer == null)
        {
            _iconDecayTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _iconDecayTimer.Tick += OnIconDecayTimerTick;
        }

        if (!_iconDecayTimer.IsEnabled)
        {
            _iconDecayTimer.Start();
        }
    }

    private void OnIconDecayTimerTick(object? sender, object e)
    {
        if (_iconDecayStates.Count == 0)
        {
            _iconDecayTimer?.Stop();
            return;
        }

        const double durationMs = 320.0;
        long nowTicks = Environment.TickCount64;
        _completedIconDecays.Clear();

        foreach (var pair in _iconDecayStates)
        {
            double elapsedMs = Math.Max(0, nowTicks - pair.Value.StartTicks);
            float progress = (float)(elapsedMs / durationMs);
            if (progress >= 1.0f)
            {
                _completedIconDecays.Add(pair.Key);
            }
            else
            {
                float ease = 1.0f - MathF.Pow(1.0f - progress, 3f);
                var s = pair.Value.StartColor;
                var t = pair.Value.TargetColor;
                byte r = (byte)(s.R + (t.R - s.R) * ease);
                byte g = (byte)(s.G + (t.G - s.G) * ease);
                byte b = (byte)(s.B + (t.B - s.B) * ease);
                byte a = (byte)(s.A + (t.A - s.A) * ease);
                pair.Value.Brush.Color = Windows.UI.Color.FromArgb(a, r, g, b);
            }
        }

        if (_completedIconDecays.Count > 0)
        {
            for (int i = 0; i < _completedIconDecays.Count; i++)
            {
                var finishedIcon = _completedIconDecays[i];
                if (_iconDecayStates.Remove(finishedIcon, out var state))
                {
                    state.OnCompleted?.Invoke();
                }
            }
            _completedIconDecays.Clear();
        }

        if (_iconDecayStates.Count == 0)
        {
            _iconDecayTimer?.Stop();
        }
    }

    private bool ShouldIconStayAccent(FontIcon icon)
    {
        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            return false;
        }

        if (icon == ShuffleIcon || icon == RepeatIcon || icon == ReplayIcon)
        {
            return true;
        }

        if (icon == VolumeIcon || icon == FlyoutVolumeIcon)
        {
            return !IsMuted && Volume > 0.001;
        }

        if (icon == AudioIcon && AudioMenuFlyout?.IsOpen == true)
        {
            return true;
        }

        if (icon == SubtitlesIcon && SubtitlesMenuFlyout?.IsOpen == true)
        {
            return true;
        }

        if (icon == MoreIcon && MoreMenuFlyout?.IsOpen == true)
        {
            return true;
        }

        // All non-fullscreen transport icons remain in app accent color (Matching Style TargetType="FontIcon")
        return true;
    }

    private void RestoreIconIdleForeground(FontIcon icon)
    {
        if (icon == ShuffleIcon)
        {
            UpdateShuffleVisual();
            return;
        }

        if (icon == RepeatIcon)
        {
            UpdateRepeatVisual();
            return;
        }

        if (icon == ReplayIcon)
        {
            UpdateReplayVisual();
            return;
        }

        if (icon == VolumeIcon || icon == FlyoutVolumeIcon)
        {
            UpdateVolumeIcon();
            return;
        }

        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            icon.Foreground = ThemeHelper.GetFullscreenWhiteBrush();
            return;
        }

        if (_iconToTransportButton.TryGetValue(icon, out var ownerButton) && !ownerButton.IsEnabled)
        {
            icon.Foreground = GetDisabledIconForegroundBrush();
            return;
        }

        icon.Foreground = GetAccentForegroundBrush();
    }

    private Windows.UI.Color GetCurrentAccentColor()
    {
        try
        {
            var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush");
            if (accentBrush is SolidColorBrush scb)
            {
                return scb.Color;
            }

            var opt = AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault;
            return ThemeHelper.GetAccentPalette(opt).Default;
        }
        catch
        {
            return Microsoft.UI.Colors.DeepSkyBlue;
        }
    }

    private Windows.UI.Color GetNormalIconColor()
    {
        if (_isFullscreenPresentation || ThemeHelper.IsFullscreenPresentationActive)
        {
            return Microsoft.UI.Colors.White;
        }

        return GetCurrentAccentColor();
    }

    #endregion
}

