using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Windows.Media.Casting;
using Windows.Media.Playback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TransportBar : UserControl
{
    #region Audio Routing Fields and State

    private bool _isUpdatingVolume;
    private static IReadOnlyList<DeviceInformation>? _cachedAudioDevices;
    private static DateTime _cachedAudioDevicesTime = DateTime.MinValue;
    private static bool _isRefreshingAudioDevices;
    private long _audioDevicesRefreshSeq;

    #endregion

    public void SyncVolumeUi()
    {
        _isUpdatingVolume = true;
        try
        {
            if (IsMuted)
            {
                if (VolumeSlider != null) VolumeSlider.Value = 0;
                if (VolumeValueText != null) VolumeValueText.Text = "0";
            }
            else
            {
                double targetVal = Math.Clamp(Volume, 0, 100);
                if (VolumeSlider != null) VolumeSlider.Value = targetVal;
                if (VolumeValueText != null) VolumeValueText.Text = ((int)targetVal).ToString();
            }
        }
        finally
        {
            _isUpdatingVolume = false;
        }
        UpdateVolumeIcon();
    }


    private void OnVolumeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (e.OldValue != e.NewValue)
        {
            VolumeChanged?.Invoke(this, e.NewValue);
        }
    }


    private void OnVolumeClick(object sender, RoutedEventArgs e)
    {
        if (FlyoutVolumeIcon != null) TriggerIconClickAccent(FlyoutVolumeIcon, FlyoutVolumeButton);
        MuteToggled?.Invoke(this, EventArgs.Empty);
    }

    private void OnVolumeButtonRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        MuteToggled?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnVolumeButtonPointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var pointerPoint = e.GetCurrentPoint(sender as UIElement ?? this);
        var delta = pointerPoint.Properties.MouseWheelDelta;
        if (delta != 0)
        {
            double step = delta > 0 ? 5 : -5;
            double current = (IsMuted && delta > 0)
                ? Volume
                : (VolumeSlider != null ? VolumeSlider.Value : Volume);
            if (IsMuted && delta > 0)
            {
                IsMuted = false;
                MuteToggled?.Invoke(this, EventArgs.Empty);
            }
            double next = Math.Clamp(current + step, 0, 100);
            if (VolumeSlider != null)
            {
                VolumeSlider.Value = next;
            }
            else
            {
                Volume = next;
                if (next > 0 && IsMuted) IsMuted = false;
                VolumeChanged?.Invoke(this, next);
            }

            if (next <= 0 && !IsMuted)
            {
                IsMuted = true;
                MuteToggled?.Invoke(this, EventArgs.Empty);
            }

            UpdateVolumeIcon();
            e.Handled = true;
        }
    }

    private void OnVolumeFlyoutOpening(object? sender, object? e)
    {
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch { }

        bool isFullscreenVideo = ThemeHelper.IsFullscreenPresentationActive;
        if (VolumeValueText != null)
        {
            if (isFullscreenVideo)
            {
                VolumeValueText.Foreground = ThemeHelper.GetFullscreenWhiteBrush();
            }
            else
            {
                VolumeValueText.ClearValue(TextBlock.ForegroundProperty);
            }
        }
        if (sender is Flyout f && f.Content is FrameworkElement fe)
        {
            fe.RequestedTheme = isFullscreenVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
        }
        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }
        ApplyVolumeFlyoutTheming();
        SyncVolumeUi();
    }

    private void OnVolumeFlyoutOpened(object? sender, object? e)
    {
        ApplyVolumeFlyoutPresenterInstanceTheming();
        EnsureSliderHaloUnclipped(VolumeSlider);
        ThemeHelper.ProcessFullscreenPopups();
    }


    public static bool IsVolumeFlyout(FlyoutBase? flyout)
    {
        if (flyout == null) return false;
        if (flyout is Flyout fl && fl.Content is FrameworkElement fe && fe.Name == "VolumeFlyoutContentGrid") return true;
        if (App.MainWindowInstance?.TransportBarElement?.VolumeFlyout == flyout) return true;
        return false;
    }

    public static bool IsVolumeFlyout(FlyoutPresenter? presenter)
    {
        if (presenter == null) return false;
        if (presenter.Content is FrameworkElement fe && fe.Name == "VolumeFlyoutContentGrid") return true;
        if (presenter.Name == "VolumeFlyoutPresenter") return true;
        return false;
    }


    public void ApplyVolumeFlyoutTheming()
    {
        UpdateVolumeIcon();
        ApplyStyledFlyoutTheming(VolumeFlyout, new Thickness(12, 8, 12, 8), 48.0);
    }

    public void ApplyVolumeFlyoutPresenterInstanceTheming() =>
        ApplyStyledFlyoutPresenterTheming(VolumeFlyout, new Thickness(12, 8, 12, 8), 48.0);

    public void ApplyLiquidGlassTuneFlyoutTheming() =>
        ApplyStyledFlyoutTheming(LiquidGlassTuneFlyout, new Thickness(14, 10, 14, 10), 152.0);

    private void ApplyStyledFlyoutTheming(Flyout? flyout, Thickness padding, double minHeight)
    {
        if (flyout == null) return;
        ThemeHelper.ApplySystemBackdropToFlyout(flyout);
        ApplyStyledFlyoutPresenterTheming(flyout, padding, minHeight);
    }

    private void ApplyStyledFlyoutPresenterTheming(Flyout? flyout, Thickness padding, double minHeight)
    {
        if (flyout == null) return;

        bool isFullscreenVideo = IsActiveFullscreenVideo;
        var effectiveTheme = isFullscreenVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
        var backdrop = AppServices.Settings?.Current?.BackdropType ?? AppThemeBackdrop.Mica;

        Brush bgBrush = ThemeHelper.GetVolumeFlyoutBackground(backdrop, effectiveTheme, isFullscreenVideo);
        Brush borderBrush = ThemeHelper.GetVolumeFlyoutBorderBrush(backdrop, effectiveTheme, isFullscreenVideo);
        var borderThickness = isFullscreenVideo ? ThemeHelper.GetFullscreenControlsBorderThickness() : new Thickness(1);
        bool useDesktopAcrylic = ThemeHelper.ShouldUsePopupDesktopAcrylic(backdrop, isFullscreenVideo);

        SafeSetLocalResource("VolumeFlyoutPresenterBackground", bgBrush);
        SafeSetLocalResource("VolumeFlyoutPresenterBorderBrush", borderBrush);
        SafeSetAppResource("VolumeFlyoutPresenterBackground", bgBrush);
        SafeSetAppResource("VolumeFlyoutPresenterBorderBrush", borderBrush);

        if (!flyout.IsOpen)
        {
            try
            {
                if (!isFullscreenVideo && backdrop == AppThemeBackdrop.LiquidGlass && App.MainWindowInstance?.IsVideoPlaybackActive != true)
                {
                    Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LiquidGlassCaptureHost);
                }
                var style = new Style(typeof(FlyoutPresenter));
                if (isFullscreenVideo &&
                    Application.Current?.Resources.TryGetValue("FullscreenFlyoutPresenterStyle", out var fsStyleObj) == true &&
                    fsStyleObj is Style fsStyle)
                {
                    style.BasedOn = fsStyle;
                }
                else if (!isFullscreenVideo &&
                         backdrop == AppThemeBackdrop.LiquidGlass &&
                         Application.Current?.Resources.TryGetValue("LiquidGlassFlyoutPresenterStyle", out var lgStyleObj) == true &&
                         lgStyleObj is Style lgStyle)
                {
                    style.BasedOn = lgStyle;
                }
                else if (Application.Current?.Resources.TryGetValue("CinematicFlyoutPresenterStyle", out var cinStyle) == true &&
                         cinStyle is Style cinematicBaseStyle)
                {
                    style.BasedOn = cinematicBaseStyle;
                }
                else if (Application.Current?.Resources.TryGetValue("DefaultFlyoutPresenterStyle", out var defStyle) == true &&
                         defStyle is Style baseStyle)
                {
                    style.BasedOn = baseStyle;
                }
                style.Setters.Add(new Setter(FlyoutPresenter.RequestedThemeProperty, effectiveTheme));
                if (isFullscreenVideo)
                {
                    style.Setters.Add(new Setter(Control.ForegroundProperty, ThemeHelper.GetFullscreenWhiteBrush()));
                }
                style.Setters.Add(new Setter(FlyoutPresenter.PaddingProperty, padding));
                style.Setters.Add(new Setter(FlyoutPresenter.BackgroundProperty, bgBrush));
                style.Setters.Add(new Setter(FlyoutPresenter.BorderBrushProperty, borderBrush));
                style.Setters.Add(new Setter(FlyoutPresenter.BorderThicknessProperty, borderThickness));
                style.Setters.Add(new Setter(FlyoutPresenter.CornerRadiusProperty, new CornerRadius(8)));
                style.Setters.Add(new Setter(FlyoutPresenter.MinHeightProperty, minHeight));
                style.Setters.Add(new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
                style.Setters.Add(new Setter(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled));
                if (useDesktopAcrylic)
                {
                    style.Setters.Add(new Setter(FlyoutHelper.MicaAutoBackdropProperty, true));
                }
                flyout.FlyoutPresenterStyle = style;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ApplyStyledFlyoutPresenterTheming] Style update failed: {ex.Message}");
            }
        }

        try
        {
            FlyoutPresenter? presenter = null;
            if (flyout.Content is FrameworkElement fe)
            {
                fe.RequestedTheme = effectiveTheme;
                if (fe.Parent is FlyoutPresenter fp)
                {
                    presenter = fp;
                }
                else
                {
                    DependencyObject? current = fe;
                    while (current != null)
                    {
                        current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
                        if (current is FlyoutPresenter p)
                        {
                            presenter = p;
                            break;
                        }
                    }
                }
            }

            if (presenter != null)
            {
                if (isFullscreenVideo)
                {
                    ThemeHelper.StyleFullscreenPresenter(presenter, bgBrush, borderBrush);
                }
                else
                {
                    presenter.RequestedTheme = effectiveTheme;
                    presenter.Background = bgBrush;
                    presenter.BorderBrush = borderBrush;
                    presenter.CornerRadius = new CornerRadius(8);
                    presenter.BorderThickness = borderThickness;
                    FlyoutHelper.SyncPopupAcrylicBackdrop(presenter, useDesktopAcrylic);
                    ThemeHelper.ApplyFlyoutDropShadow(presenter);
                    var borders = FindVisualChildren<Border>(presenter);
                    if (borders.Count > 0)
                    {
                        var rootBorder = borders[0];
                        rootBorder.Background = bgBrush;
                        rootBorder.BorderBrush = borderBrush;
                        rootBorder.BorderThickness = borderThickness;
                        rootBorder.CornerRadius = new CornerRadius(8);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApplyStyledFlyoutPresenterTheming] Presenter direct update failed: {ex.Message}");
        }
    }

    private bool _isUpdatingLiquidGlassSliders;
    private bool _liquidGlassSettingsDirty;
    private DispatcherTimer? _liquidGlassSaveDebounceTimer;
    private DispatcherTimer? _liquidGlassNotifyCoalesceTimer;
    private Services.Display.LiquidGlassParameterChangeKind _pendingLiquidGlassNotifyKinds;

    private void SyncLiquidGlassSlidersUi()
    {
        _isUpdatingLiquidGlassSliders = true;
        try
        {
            var cur = AppServices.Settings?.Current;
            double blur = Math.Clamp(cur?.LiquidGlassBlurAmount ?? Services.Display.LiquidGlassVideoFrameService.DefaultBlurAmount, 0.0, 100.0);
            double refraction = Math.Clamp(cur?.LiquidGlassRefractionAmount ?? Services.Display.LiquidGlassVideoFrameService.DefaultRefractionAmount, 0.0, 100.0);
            double passThrough = Math.Clamp(cur?.LiquidGlassPassThroughAmount ?? Services.Display.LiquidGlassVideoFrameService.DefaultPassThroughAmount, 0.0, 100.0);
            double sheen = Math.Clamp(cur?.LiquidGlassSheenAmount ?? Services.Display.LiquidGlassVideoFrameService.DefaultSheenAmount, 0.0, 100.0);

            if (LiquidGlassBlurSlider != null) LiquidGlassBlurSlider.Value = blur;
            if (LiquidGlassBlurValueText != null) LiquidGlassBlurValueText.Text = $"{blur:0.#}";
            if (LiquidGlassRefractionSlider != null) LiquidGlassRefractionSlider.Value = refraction;
            if (LiquidGlassRefractionValueText != null) LiquidGlassRefractionValueText.Text = ((int)Math.Round(refraction)).ToString();
            if (LiquidGlassPassThroughSlider != null) LiquidGlassPassThroughSlider.Value = passThrough;
            if (LiquidGlassPassThroughValueText != null) LiquidGlassPassThroughValueText.Text = ((int)Math.Round(passThrough)).ToString();
            if (LiquidGlassSheenSlider != null) LiquidGlassSheenSlider.Value = sheen;
            if (LiquidGlassSheenValueText != null) LiquidGlassSheenValueText.Text = ((int)Math.Round(sheen)).ToString();
        }
        finally
        {
            _isUpdatingLiquidGlassSliders = false;
        }
    }

    private void QueueLiquidGlassSettingsSave()
    {
        _liquidGlassSettingsDirty = true;
        if (_liquidGlassSaveDebounceTimer == null)
        {
            _liquidGlassSaveDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _liquidGlassSaveDebounceTimer.Tick += (_, _) =>
            {
                _liquidGlassSaveDebounceTimer?.Stop();
                _liquidGlassSettingsDirty = false;
                AppServices.Settings?.SaveImmediate();
            };
        }
        _liquidGlassSaveDebounceTimer.Stop();
        _liquidGlassSaveDebounceTimer.Start();
    }

    private void FlushLiquidGlassSettingsSave()
    {
        if (_liquidGlassNotifyCoalesceTimer != null && _liquidGlassNotifyCoalesceTimer.IsEnabled)
        {
            _liquidGlassNotifyCoalesceTimer.Stop();
        }
        if (_pendingLiquidGlassNotifyKinds != Services.Display.LiquidGlassParameterChangeKind.None)
        {
            var pending = _pendingLiquidGlassNotifyKinds;
            _pendingLiquidGlassNotifyKinds = Services.Display.LiquidGlassParameterChangeKind.None;
            Services.Display.LiquidGlassVideoFrameService.Instance.NotifyParametersChanged(pending);
        }

        bool hadPendingSave = _liquidGlassSettingsDirty;
        if (_liquidGlassSaveDebounceTimer != null && _liquidGlassSaveDebounceTimer.IsEnabled)
        {
            _liquidGlassSaveDebounceTimer.Stop();
            hadPendingSave = true;
        }
        if (hadPendingSave)
        {
            _liquidGlassSettingsDirty = false;
            AppServices.Settings?.SaveImmediate();
        }
    }

    private void OnLiquidGlassTuneFlyoutOpening(object? sender, object? e)
    {
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch { }

        bool isFullscreenVideo = ThemeHelper.IsFullscreenPresentationActive;
        Brush? whiteBrush = isFullscreenVideo ? ThemeHelper.GetFullscreenWhiteBrush() : null;

        static void ApplyLabelTheme(TextBlock? tb, Brush? fsBrush)
        {
            if (tb == null) return;
            if (fsBrush != null) tb.Foreground = fsBrush;
            else tb.ClearValue(TextBlock.ForegroundProperty);
        }

        ApplyLabelTheme(LiquidGlassBlurLabel, whiteBrush);
        ApplyLabelTheme(LiquidGlassBlurValueText, whiteBrush);
        ApplyLabelTheme(LiquidGlassRefractionLabel, whiteBrush);
        ApplyLabelTheme(LiquidGlassRefractionValueText, whiteBrush);
        ApplyLabelTheme(LiquidGlassPassThroughLabel, whiteBrush);
        ApplyLabelTheme(LiquidGlassPassThroughValueText, whiteBrush);
        ApplyLabelTheme(LiquidGlassSheenLabel, whiteBrush);
        ApplyLabelTheme(LiquidGlassSheenValueText, whiteBrush);

        if (sender is Flyout f && f.Content is FrameworkElement fe)
        {
            fe.RequestedTheme = isFullscreenVideo ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
        }
        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }
        ApplyLiquidGlassTuneFlyoutTheming();
        SyncLiquidGlassSlidersUi();
    }

    private void OnLiquidGlassTuneFlyoutOpened(object? sender, object? e)
    {
        ApplyStyledFlyoutPresenterTheming(LiquidGlassTuneFlyout, new Thickness(14, 10, 14, 10), 152.0);
        EnsureSliderHaloUnclipped(LiquidGlassBlurSlider);
        EnsureSliderHaloUnclipped(LiquidGlassRefractionSlider);
        EnsureSliderHaloUnclipped(LiquidGlassPassThroughSlider);
        EnsureSliderHaloUnclipped(LiquidGlassSheenSlider);
        ThemeHelper.ProcessFullscreenPopups();
    }

    private void ApplyLiquidGlassTuneSliderChange(
        RangeBaseValueChangedEventArgs e,
        TextBlock? valueText,
        bool useOneDecimal,
        Services.Display.LiquidGlassParameterChangeKind changeKind,
        Action<double> applySetting)
    {
        if (_isUpdatingLiquidGlassSliders || LiquidGlassTuneFlyout?.IsOpen != true || Math.Abs(e.OldValue - e.NewValue) < 0.001)
        {
            return;
        }

        double val = Math.Clamp(e.NewValue, 0.0, 100.0);
        if (valueText != null)
        {
            valueText.Text = useOneDecimal ? $"{val:0.#}" : ((int)Math.Round(val)).ToString();
        }
        if (AppServices.Settings?.Current != null)
        {
            applySetting(val);
            _pendingLiquidGlassNotifyKinds |= changeKind;
            if (_liquidGlassNotifyCoalesceTimer == null)
            {
                _liquidGlassNotifyCoalesceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(16)
                };
                _liquidGlassNotifyCoalesceTimer.Tick += (_, _) =>
                {
                    _liquidGlassNotifyCoalesceTimer?.Stop();
                    var kinds = _pendingLiquidGlassNotifyKinds;
                    _pendingLiquidGlassNotifyKinds = Services.Display.LiquidGlassParameterChangeKind.None;
                    if (kinds != Services.Display.LiquidGlassParameterChangeKind.None)
                    {
                        Services.Display.LiquidGlassVideoFrameService.Instance.NotifyParametersChanged(kinds);
                    }
                };
            }
            if (!_liquidGlassNotifyCoalesceTimer.IsEnabled)
            {
                _liquidGlassNotifyCoalesceTimer.Start();
            }
            QueueLiquidGlassSettingsSave();
        }
    }

    private void OnLiquidGlassBlurSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        ApplyLiquidGlassTuneSliderChange(e, LiquidGlassBlurValueText, useOneDecimal: true, Services.Display.LiquidGlassParameterChangeKind.Blur, val => AppServices.Settings.Current.LiquidGlassBlurAmount = val);

    private void OnLiquidGlassRefractionSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        ApplyLiquidGlassTuneSliderChange(e, LiquidGlassRefractionValueText, useOneDecimal: false, Services.Display.LiquidGlassParameterChangeKind.Refraction, val => AppServices.Settings.Current.LiquidGlassRefractionAmount = val);

    private void OnLiquidGlassPassThroughSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        ApplyLiquidGlassTuneSliderChange(e, LiquidGlassPassThroughValueText, useOneDecimal: false, Services.Display.LiquidGlassParameterChangeKind.PassThrough, val => AppServices.Settings.Current.LiquidGlassPassThroughAmount = val);

    private void OnLiquidGlassSheenSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        ApplyLiquidGlassTuneSliderChange(e, LiquidGlassSheenValueText, useOneDecimal: false, Services.Display.LiquidGlassParameterChangeKind.Sheen, val => AppServices.Settings.Current.LiquidGlassSheenAmount = val);


    private void OnVolumeValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isUpdatingVolume && e.OldValue != e.NewValue)
        {
            double val = e.NewValue;
            if (val > 0)
            {
                Volume = val;
                if (IsMuted) IsMuted = false;
                if (VolumeValueText != null) VolumeValueText.Text = ((int)val).ToString();
                VolumeChanged?.Invoke(this, val);
            }
            else
            {
                if (!IsMuted) IsMuted = true;
                if (VolumeValueText != null) VolumeValueText.Text = "0";
                VolumeChanged?.Invoke(this, 0);
            }
        }
        UpdateVolumeIcon();
    }

    public void UpdateVolumeIcon()
    {
        bool isSilenced = IsMuted || (VolumeSlider != null && VolumeSlider.Value == 0);
        double val = VolumeSlider != null ? VolumeSlider.Value : Volume;
        string glyph;
        if (isSilenced)
        {
            glyph = "\uE74F"; // Mute
        }
        else
        {
            glyph = val switch
            {
                <= 33 => "\uE992", // Volume 1
                <= 66 => "\uE993", // Volume 2
                _ => "\uE995"      // Volume 3
            };
        }

        var criticalBrush = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush")
            ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 77, 77));
        var whiteBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        var themeBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
            ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);

        bool isFullscreen = IsActiveFullscreenVideo;

        if (VolumeIcon != null)
        {
            VolumeIcon.Glyph = glyph;
            if (isSilenced)
            {
                VolumeIcon.Foreground = criticalBrush;
            }
            else
            {
                VolumeIcon.Foreground = isFullscreen ? whiteBrush : themeBrush;
            }
        }
        if (FlyoutVolumeIcon != null)
        {
            FlyoutVolumeIcon.Glyph = glyph;
            if (isSilenced)
            {
                FlyoutVolumeIcon.Foreground = criticalBrush;
            }
            else
            {
                FlyoutVolumeIcon.Foreground = isFullscreen ? whiteBrush : themeBrush;
            }
        }

        try
        {
            string toolTipText = isSilenced ? "Unmute" : $"Volume ({(int)val}%)";
            if (VolumeButton != null) ToolTipService.SetToolTip(VolumeButton, toolTipText);
            if (FlyoutVolumeButton != null) ToolTipService.SetToolTip(FlyoutVolumeButton, isSilenced ? "Unmute" : "Mute");
        }
        catch { }
    }

    private void OnSpeedClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioMenuFlyoutItem radioItem && radioItem.Tag is string speedStr &&
            double.TryParse(speedStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double speed))
        {
            try
            {
                AppServices.Playback.MediaPlayer.PlaybackRate = speed;
                radioItem.IsChecked = true;
            }
            catch { }
        }
        else if (sender is MenuFlyoutItem item && item.Tag is string speedStr2 &&
            double.TryParse(speedStr2, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double speed2))
        {
            try
            {
                AppServices.Playback.MediaPlayer.PlaybackRate = speed2;
            }
            catch { }
        }
    }


    private async void OnEqualiserClick(object sender, RoutedEventArgs e)
    {
        try
        {
            try
            {
                var settings = AppServices.Settings.Current;

                var stack = new StackPanel { Spacing = 16, Width = 520 };

                var presetRow = new Grid();
                presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                presetRow.ColumnSpacing = 16;

                var presetPanel = new StackPanel { Spacing = 4 };
                presetPanel.Children.Add(new TextBlock { Text = "Equaliser Preset", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12 });
                var presetCombo = new ComboBox
                {
                    ItemsSource = Enum.GetValues(typeof(EqualizerPreset)),
                    SelectedItem = settings.Equalizer,
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                presetPanel.Children.Add(presetCombo);
                Grid.SetColumn(presetPanel, 0);
                presetRow.Children.Add(presetPanel);

                var reverbPanel = new StackPanel { Spacing = 4 };
                reverbPanel.Children.Add(new TextBlock { Text = "Reverb Environment", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12 });
                var reverbCombo = new ComboBox
                {
                    ItemsSource = Services.AudioDspManager.ReverbPresets,
                    SelectedItem = Services.AudioDspManager.NormalizeReverbPreset(settings.SelectedReverbPreset),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                reverbPanel.Children.Add(reverbCombo);
                Grid.SetColumn(reverbPanel, 1);
                presetRow.Children.Add(reverbPanel);

                stack.Children.Add(presetRow);

                var sliderGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
                for (int i = 0; i < 10; i++)
                {
                    sliderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                }

                string[] freqLabels = { "32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
                var sliders = new Slider[10];
                var valueTexts = new TextBlock[10];
                bool isApplyingPreset = false;

                float[] gains = settings.Equalizer == EqualizerPreset.Custom
                    ? Services.AudioDspManager.ParseCustomGainsDb(settings.SavedCustomEqualizerGains)
                    : Services.AudioDspManager.GetPresetGainsDb(settings.Equalizer);

                for (int i = 0; i < 10; i++)
                {
                    int index = i;
                    var cell = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };

                    valueTexts[i] = new TextBlock
                    {
                        Text = $"{(int)gains[i]}dB",
                        FontSize = 10,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush")
                    };
                    cell.Children.Add(valueTexts[i]);

                    sliders[i] = new Slider
                    {
                        Orientation = Orientation.Vertical,
                        Height = 150,
                        Minimum = -12,
                        Maximum = 12,
                        Value = gains[i],
                        StepFrequency = 1,
                        TickFrequency = 3,
                        TickPlacement = TickPlacement.Outside,
                        HorizontalAlignment = HorizontalAlignment.Center
                    };

                    sliders[i].ValueChanged += (s, ev) =>
                    {
                        valueTexts[index].Text = $"{(int)ev.NewValue}dB";
                        if (!isApplyingPreset && presetCombo.SelectedItem?.ToString() != "Custom")
                        {
                            presetCombo.Tag = "SwitchingToCustomFromSlider";
                            try
                            {
                                presetCombo.SelectedItem = EqualizerPreset.Custom;
                            }
                            finally
                            {
                                presetCombo.Tag = null;
                            }
                        }
                    };
                    cell.Children.Add(sliders[i]);
                    SliderHelper.ApplyCircularThumb(sliders[i]);

                    cell.Children.Add(new TextBlock
                    {
                        Text = freqLabels[i],
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center
                    });

                    Grid.SetColumn(cell, i);
                    sliderGrid.Children.Add(cell);
                }

                stack.Children.Add(sliderGrid);

                presetCombo.SelectionChanged += (s, ev) =>
                {
                    if (presetCombo.Tag as string == "SwitchingToCustomFromSlider")
                    {
                        return;
                    }
                    if (presetCombo.SelectedItem is EqualizerPreset p)
                    {
                        float[] presetGains = p == EqualizerPreset.Custom
                            ? Services.AudioDspManager.ParseCustomGainsDb(settings.SavedCustomEqualizerGains)
                            : Services.AudioDspManager.GetPresetGainsDb(p);

                        isApplyingPreset = true;
                        try
                        {
                            for (int i = 0; i < 10; i++)
                            {
                                sliders[i].Value = presetGains[i];
                                valueTexts[i].Text = $"{(int)presetGains[i]}dB";
                            }
                        }
                        finally
                        {
                            isApplyingPreset = false;
                        }
                    }
                };

                var dialog = new ContentDialog
                {
                    Title = "Equaliser & Reverb Environment",
                    Content = stack,
                    PrimaryButtonText = "Save",
                    CloseButtonText = "Cancel",
                    XamlRoot = this.XamlRoot ?? App.MainWindowContent?.XamlRoot,
                    RequestedTheme = ThemeHelper.GetEffectiveElementTheme(),
                    CornerRadius = new CornerRadius(8)
                };
                ThemeHelper.ApplyThemeToContentDialog(dialog);

                dialog.PrimaryButtonClick += (s, args) =>
                {
                    if (presetCombo.SelectedItem is EqualizerPreset preset)
                    {
                        settings.Equalizer = preset;
                        settings.SelectedReverbPreset = Services.AudioDspManager.NormalizeReverbPreset(reverbCombo.SelectedItem?.ToString());

                        var newGains = Services.AudioDspManager.FormatGainsCsv(sliders.Select(sl => (float)sl.Value).ToArray());
                        settings.CustomEqualizerGains = newGains;
                        if (preset == EqualizerPreset.Custom)
                        {
                            settings.SavedCustomEqualizerGains = newGains;
                        }

                        AppServices.Settings.Save();
                        if (AppServices.SettingsViewModel != null)
                        {
                            AppServices.SettingsViewModel.SelectedEqualizer = preset;
                            AppServices.SettingsViewModel.Audio.SelectedReverbPreset = settings.SelectedReverbPreset;
                        }

                        AppServices.PlaybackViewModel.Session.ApplyAudioEffects();
                    }
                };

                try
                {
                    await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
                }
                catch { }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnEqualiserClick: {ex.Message}");
        }
    }

    private void OnCastToDeviceClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new CastingDevicePicker();
            var button = sender as FrameworkElement;
            if (button != null && button.IsLoaded && button.XamlRoot != null)
            {
                var transform = button.TransformToVisual(null);
                var point = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
                var rect = new Windows.Foundation.Rect(point.X, point.Y, button.ActualWidth, button.ActualHeight);
                picker.Show(rect, Windows.UI.Popups.Placement.Above);
            }
            else
            {
                picker.Show(new Windows.Foundation.Rect(100, 100, 10, 10));
            }
        }
        catch { }
    }


    private void RefreshAudioDevicesCacheInBackground(bool repopulateIfOpen = false)
    {
        if (_isRefreshingAudioDevices) return;
        _isRefreshingAudioDevices = true;
        long seq = System.Threading.Interlocked.Increment(ref _audioDevicesRefreshSeq);
        var dispatcher = DispatcherQueue;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var selector = MediaDevice.GetAudioRenderSelector();
                var collection = await DeviceInformation.FindAllAsync(selector).AsTask().ConfigureAwait(false);
                var list = new System.Collections.Generic.List<DeviceInformation>(collection.Count);
                foreach (var d in collection)
                {
                    list.Add(d);
                }
                if (seq != System.Threading.Interlocked.Read(ref _audioDevicesRefreshSeq)) return;
                _cachedAudioDevices = list;
                _cachedAudioDevicesTime = DateTime.UtcNow;
                if (repopulateIfOpen && dispatcher != null)
                {
                    dispatcher.TryEnqueue(() =>
                    {
                        try
                        {
                            if (seq == System.Threading.Interlocked.Read(ref _audioDevicesRefreshSeq) &&
                                MoreMenuFlyout?.IsOpen == true &&
                                AudioDevicesSubItem != null)
                            {
                                PopulateAudioDevicesSubItem(AudioDevicesSubItem, list);
                                ApplyDarkThemeToMenuItem(AudioDevicesSubItem);
                            }
                        }
                        catch { }
                    });
                }
            }
            catch
            {
            }
            finally
            {
                _isRefreshingAudioDevices = false;
            }
        });
    }

    private void OnAudioDevicesMenuOpening(object sender, object e)
    {
        try
        {
            var subItem = AudioDevicesSubItem;
            if (subItem == null) return;

            var cached = _cachedAudioDevices;
            bool isStale = cached == null || (DateTime.UtcNow - _cachedAudioDevicesTime) > TimeSpan.FromSeconds(15);
            if (isStale)
            {
                RefreshAudioDevicesCacheInBackground(repopulateIfOpen: cached == null);
            }

            PopulateAudioDevicesSubItem(subItem, cached ?? System.Array.Empty<DeviceInformation>());
            ApplyDarkThemeToMenuItem(subItem);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Exception in OnAudioDevicesMenuOpening: {ex.Message}");
        }
    }

    private void PopulateAudioDevicesSubItem(MenuFlyoutSubItem subItem, System.Collections.Generic.IReadOnlyList<DeviceInformation> devices)
    {
        try
        {
            subItem.Items.Clear();

            var playback = AppServices.Playback;
            var currentDevice = playback.MediaPlayer.AudioDevice;

            bool isDark = ThemeHelper.IsFullscreenPresentationActive || ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
            var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush")
                ?? new SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault).Default);
            Brush normalBrush = isDark
                ? ThemeHelper.GetFullscreenWhiteBrush()
                : ThemeResourceHelper.GetThemeBrush("TextFillColorPrimaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Black));

            string? defaultDeviceId = null;
            try
            {
                defaultDeviceId = MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default);
            }
            catch { }

            DeviceInformation? defaultDevice = null;
            if (!string.IsNullOrEmpty(defaultDeviceId))
            {
                foreach (var d in devices)
                {
                    if (string.Equals(d.Id, defaultDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        defaultDevice = d;
                        break;
                    }
                }
            }

            bool isDefaultActive = (currentDevice == null);
            string defaultGlyph = defaultDevice != null ? MediaTrackFormatHelper.GetAudioDeviceGlyph(defaultDevice.Name) : "\uE7F5";
            string defaultText = defaultDevice != null ? $"Default ({defaultDevice.Name})" : "Default";

            var defaultItem = new MenuFlyoutItem
            {
                Text = defaultText,
                Icon = new FontIcon
                {
                    Glyph = defaultGlyph,
                    FontFamily = SymbolFontFamily,
                    Foreground = isDefaultActive ? accentBrush : normalBrush
                },
                KeyboardAcceleratorTextOverride = isDefaultActive ? "✓" : ""
            };

            defaultItem.Click += (s, args) =>
            {
                try
                {
                    playback.SetAudioDevice(null);
                    if (AudioDevicesSubItem is { } currentSub)
                    {
                        foreach (var itm in currentSub.Items)
                        {
                            if (itm is MenuFlyoutItem mItm)
                            {
                                bool isThis = ReferenceEquals(mItm, defaultItem);
                                mItm.KeyboardAcceleratorTextOverride = isThis ? "✓" : "";
                                if (mItm.Icon is FontIcon fontIcon)
                                {
                                    fontIcon.Foreground = isThis ? accentBrush : normalBrush;
                                }
                            }
                        }
                        currentSub.Icon = new FontIcon
                        {
                            Glyph = defaultGlyph,
                            FontFamily = SymbolFontFamily,
                            Foreground = accentBrush
                        };
                    }
                }
                catch (Exception devEx)
                {
                    System.Diagnostics.Debug.WriteLine($"[AudioDevice] Switch to default failed: {devEx.Message}");
                }
            };

            subItem.Items.Add(defaultItem);
            subItem.Items.Add(new MenuFlyoutSeparator());

            bool foundSelected = isDefaultActive;
            if (isDefaultActive)
            {
                subItem.Icon = new FontIcon
                {
                    Glyph = defaultGlyph,
                    FontFamily = SymbolFontFamily,
                    Foreground = accentBrush
                };
            }

            foreach (var device in devices)
            {
                var name = device.Name;
                bool isSelected = !isDefaultActive && currentDevice != null && string.Equals(currentDevice.Id, device.Id, StringComparison.OrdinalIgnoreCase);

                var glyph = MediaTrackFormatHelper.GetAudioDeviceGlyph(name);
                var trackItem = new MenuFlyoutItem
                {
                    Text = name,
                    Icon = new FontIcon
                    {
                        Glyph = glyph,
                        FontFamily = SymbolFontFamily,
                        Foreground = isSelected ? accentBrush : normalBrush
                    },
                    KeyboardAcceleratorTextOverride = isSelected ? "✓" : ""
                };

                if (isSelected)
                {
                    foundSelected = true;
                    subItem.Icon = new FontIcon
                    {
                        Glyph = glyph,
                        FontFamily = SymbolFontFamily,
                        Foreground = accentBrush
                    };
                }

                trackItem.Click += (s, args) =>
                {
                    try
                    {
                        playback.SetAudioDevice(device);
                        if (AudioDevicesSubItem is { } currentSub)
                        {
                            foreach (var itm in currentSub.Items)
                            {
                                if (itm is MenuFlyoutItem mItm)
                                {
                                    bool isThis = ReferenceEquals(mItm, trackItem);
                                    mItm.KeyboardAcceleratorTextOverride = isThis ? "✓" : "";
                                    if (mItm.Icon is FontIcon fontIcon)
                                    {
                                        fontIcon.Foreground = isThis ? accentBrush : normalBrush;
                                    }
                                }
                            }
                            currentSub.Icon = new FontIcon
                            {
                                Glyph = glyph,
                                FontFamily = SymbolFontFamily,
                                Foreground = accentBrush
                            };
                        }
                    }
                    catch (Exception devEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"[AudioDevice] Switch failed: {devEx.Message}");
                    }
                };

                subItem.Items.Add(trackItem);
            }

            if (!foundSelected)
            {
                subItem.Icon = new FontIcon
                {
                    Glyph = "\uE7F5",
                    FontFamily = SymbolFontFamily,
                    Foreground = accentBrush
                };
            }
        }
        catch (Exception ex)
        {
            var errorItem = new MenuFlyoutItem { Text = "Error loading devices: " + ex.Message, IsEnabled = false };
            subItem.Items.Add(errorItem);
        }
    }


    private void OnAudioMenuOpening(object sender, object e)
    {
        if (AudioIcon != null)
        {
            CancelIconDecayAnimation(AudioIcon);
            AudioIcon.Foreground = IsActiveFullscreenVideo
                ? ThemeHelper.GetFullscreenWhiteBrush()
                : GetAccentForegroundBrush();
        }
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch { }

        if (AudioMenuFlyout == null) return;

        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }

        AudioMenuFlyout.Items.Clear();

        var playback = AppServices.PlaybackViewModel.Session;
        string? activeExtPath = playback.ExternalAudioTrackPath;
        bool hasExtTrackActive = !string.IsNullOrEmpty(activeExtPath);

        if (playback.MediaPlayer.Source is MediaPlaybackItem playbackItem)
        {
            var tracks = playbackItem.AudioTracks;
            var selectedIndex = tracks.SelectedIndex;

            if (tracks.Count == 0 && !hasExtTrackActive)
            {
                var noTracksItem = new MenuFlyoutItem { Text = "No audio tracks available", IsEnabled = false };
                AudioMenuFlyout.Items.Add(noTracksItem);
                ApplyDarkThemeToMenuFlyout(AudioMenuFlyout);
                ApplyMenuFlyoutPresenterTheming(AudioMenuFlyout);
                return;
            }

            for (int i = 0; i < tracks.Count; i++)
            {
                int index = i;
                var track = tracks[i];
                var name = MediaTrackFormatHelper.FormatAudioTrack(track, i);

                var trackItem = new RadioMenuFlyoutItem
                {
                    Text = name,
                    GroupName = "AudioTrackGroup",
                    IsChecked = !hasExtTrackActive && (i == selectedIndex)
                };

                trackItem.Click += async (s, args) =>
                {
                    try
                    {
                        await playback.SetExternalAudioTrackAsync(null);
                        tracks.SelectedIndex = index;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[TransportBar] Audio track switch error: {ex.Message}");
                    }
                };

                AudioMenuFlyout.Items.Add(trackItem);
            }

            // Discover and display external sidecar audio tracks
            string? currentPath = AppServices.PlaybackViewModel.CurrentTrack?.SourcePath;
            var externalAudio = MediaTrackFormatHelper.GetSidecarAudioFiles(currentPath);
            if (externalAudio.Count > 0)
            {
                AudioMenuFlyout.Items.Add(new MenuFlyoutSeparator());
                var headerItem = new MenuFlyoutItem { Text = "External Audio Tracks", IsEnabled = false };
                AudioMenuFlyout.Items.Add(headerItem);

                foreach (var extTrack in externalAudio)
                {
                    var capturedTrack = extTrack;
                    var extItem = new RadioMenuFlyoutItem
                    {
                        Text = extTrack.DisplayName,
                        GroupName = "AudioTrackGroup",
                        IsChecked = hasExtTrackActive && string.Equals(activeExtPath, extTrack.FilePath, StringComparison.OrdinalIgnoreCase)
                    };
                    extItem.Click += async (s, args) =>
                    {
                        try
                        {
                            await playback.SetExternalAudioTrackAsync(capturedTrack.FilePath);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[TransportBar] External audio switch error: {ex.Message}");
                        }
                    };
                    AudioMenuFlyout.Items.Add(extItem);
                }
            }
        }
        else
        {
            var noMediaItem = new MenuFlyoutItem { Text = "No media loaded", IsEnabled = false };
            AudioMenuFlyout.Items.Add(noMediaItem);
        }
        ApplyDarkThemeToMenuFlyout(AudioMenuFlyout);
        ApplyMenuFlyoutPresenterTheming(AudioMenuFlyout);
    }

    private void OnAudioMenuOpened(object sender, object e)
    {
        if (IsActiveFullscreenVideo)
        {
            TraverseAndStyleMenuFlyout(AudioMenuFlyout);
            ThemeHelper.StartFullscreenPopupWatcher();
            ThemeHelper.ProcessFullscreenPopups();
        }
        else
        {
            ThemeHelper.ProcessFullscreenPopups();
        }
    }


    public void TriggerEqualiser()
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        OnEqualiserClick(this, new RoutedEventArgs());
    }

    public void TriggerCastToDevice()
    {
        if (App.MainWindowInstance?.IsAppLocked == true) return;
        OnCastToDeviceClick(this, new RoutedEventArgs());
    }
}
