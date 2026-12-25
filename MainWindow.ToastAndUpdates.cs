using LumiereMediaPlayer.Helpers;
using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private DispatcherTimer? _bottomToastTimer;
    private DispatcherTimer? _hideBottomToastTimer;
    private Microsoft.UI.Xaml.Media.ThemeShadow? _bottomToastThemeShadow;

    internal void ApplyBottomToastGlassyChrome(bool isOpen)
    {
        if (BottomToastHost == null) return;
        try
        {
            var backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            bool enable = isOpen &&
                BottomToastHost.Visibility == Visibility.Visible &&
                backdrop == Models.AppThemeBackdrop.LiquidGlass;

            if (enable)
            {
                ElementTheme effectiveTheme = Helpers.ThemeHelper.GetEffectiveElementTheme();
                bool forceSmoked = false;
                double readabilityLift = 0.0;
                double minBlurDip = 0.0;
                if (!IsFullscreenVideoActive && !IsVideoPlaybackActive)
                {
                    if (!Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
                    {
                        Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(LiquidGlassCaptureHost);
                    }
                    Helpers.ThemeHelper.ResolveWindowedLiquidGlassPopupState(
                        BottomToastHost,
                        null,
                        out effectiveTheme,
                        out forceSmoked,
                        out readabilityLift,
                        out minBlurDip);
                }
                else
                {
                    effectiveTheme = IsFullscreenVideoActive ? ElementTheme.Dark : effectiveTheme;
                }

                if (BottomToastHost.RequestedTheme != effectiveTheme)
                {
                    BottomToastHost.RequestedTheme = effectiveTheme;
                }
                _bottomToastThemeShadow ??= BottomToastHost.Shadow as Microsoft.UI.Xaml.Media.ThemeShadow;
                BottomToastHost.Shadow = null;
                BottomToastHost.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    effectiveTheme == ElementTheme.Light,
                    forceSmoked || (effectiveTheme == ElementTheme.Dark && readabilityLift > 0.01));
                BottomToastHost.BorderBrush = Helpers.ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
                Helpers.ThemeHelper.UpdateHostLiquidGlassLens(
                    BottomToastGlassHost,
                    true,
                    cornerRadius: 9.0,
                    forceDarkSmokedGlass: forceSmoked,
                    readabilityLift: readabilityLift,
                    materializeOnActivate: true,
                    minimumBlurRadiusDip: minBlurDip);
            }
            else
            {
                Helpers.ThemeHelper.UpdateHostLiquidGlassLens(BottomToastGlassHost, false);
                if (BottomToastHost.Shadow == null)
                {
                    BottomToastHost.Shadow = _bottomToastThemeShadow ??= new Microsoft.UI.Xaml.Media.ThemeShadow();
                }
                BottomToastHost.RequestedTheme = Helpers.ThemeHelper.GetEffectiveElementTheme();
                BottomToastHost.Background = Helpers.ThemeResourceHelper.GetThemeBrush("SolidBackgroundFillColorSecondaryBrush")
                    ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                BottomToastHost.BorderBrush = Helpers.ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush");
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void StopToastTimers()
    {
        _bottomToastTimer?.Stop();
        _bottomToastTimer = null;
        _hideBottomToastTimer?.Stop();
        _hideBottomToastTimer = null;
    }

    public void ShowBottomToast(string title, string? subtitle = null, string glyph = "\ue73e")
    {
        try
        {
            if (DispatcherQueue != null && !DispatcherQueue.HasThreadAccess)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ShowBottomToast(title, subtitle, glyph);
                });
                return;
            }
            if (BottomToastHost == null || BottomToastTitle == null)
            {
                return;
            }
            BottomToastTitle.Text = title;
            if (BottomToastSubtitle != null)
            {
                BottomToastSubtitle.Text = string.IsNullOrEmpty(subtitle) ? string.Empty : ("— " + subtitle);
                BottomToastSubtitle.Visibility = string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
            }
            if (BottomToastIcon != null)
            {
                BottomToastIcon.Glyph = glyph;
            }
            Visual elementVisual = ElementCompositionPreview.GetElementVisual(BottomToastHost);
            Compositor compositor = elementVisual.Compositor;
            _hideBottomToastTimer?.Stop();
            BottomToastHost.Visibility = Visibility.Visible;
            BottomToastHost.IsHitTestVisible = true;
            ApplyBottomToastGlassyChrome(true);
            if (!Helpers.ThemeHelper.IsAnimationEnabled)
            {
                elementVisual.StopAnimation("Opacity");
                elementVisual.StopAnimation("Offset");
                elementVisual.Opacity = 1f;
                elementVisual.Offset = Vector3.Zero;
            }
            else
            {
                elementVisual.Opacity = 0f;
                elementVisual.Offset = new Vector3(0f, 20f, 0f);
                ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
                scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(250L);
                scalarKeyFrameAnimation.InsertKeyFrame(1f, 1f, compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)));
                elementVisual.StartAnimation("Opacity", scalarKeyFrameAnimation);
                Vector3KeyFrameAnimation vector3KeyFrameAnimation = compositor.CreateVector3KeyFrameAnimation();
                vector3KeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(250L);
                vector3KeyFrameAnimation.InsertKeyFrame(1f, new Vector3(0f, 0f, 0f), compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f)));
                elementVisual.StartAnimation("Offset", vector3KeyFrameAnimation);
            }
            if (_bottomToastTimer == null)
            {
                _bottomToastTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(4L)
                };
                _bottomToastTimer.Tick += (object? s, object e) =>
                {
                    _bottomToastTimer.Stop();
                    HideBottomToast();
                };
            }
            _bottomToastTimer.Stop();
            _bottomToastTimer.Start();
        }
        catch (Exception)
        {
            if (BottomToastHost != null)
            {
                _hideBottomToastTimer?.Stop();
                Helpers.ThemeHelper.UpdateHostLiquidGlassLens(BottomToastGlassHost, false);
                BottomToastHost.Visibility = Visibility.Visible;
                BottomToastHost.Opacity = 1.0;
                BottomToastHost.IsHitTestVisible = true;
            }
        }
    }

    private void HideBottomToast()
    {
        try
        {
            if (BottomToastHost == null || BottomToastHost.Visibility != Visibility.Visible)
            {
                return;
            }
            Visual elementVisual = ElementCompositionPreview.GetElementVisual(BottomToastHost);
            Compositor compositor = elementVisual.Compositor;
            BottomToastHost.IsHitTestVisible = false;
            if (!Helpers.ThemeHelper.IsAnimationEnabled)
            {
                _hideBottomToastTimer?.Stop();
                elementVisual.StopAnimation("Opacity");
                elementVisual.StopAnimation("Offset");
                elementVisual.Opacity = 0f;
                elementVisual.Offset = Vector3.Zero;
                BottomToastHost.Visibility = Visibility.Collapsed;
                ApplyBottomToastGlassyChrome(false);
                return;
            }
            ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
            scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(200L);
            scalarKeyFrameAnimation.InsertKeyFrame(1f, 0f);
            elementVisual.StartAnimation("Opacity", scalarKeyFrameAnimation);
            Vector3KeyFrameAnimation vector3KeyFrameAnimation = compositor.CreateVector3KeyFrameAnimation();
            vector3KeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(200L);
            vector3KeyFrameAnimation.InsertKeyFrame(1f, new Vector3(0f, 20f, 0f));
            elementVisual.StartAnimation("Offset", vector3KeyFrameAnimation);
            if (_hideBottomToastTimer == null)
            {
                _hideBottomToastTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(200L)
                };
                _hideBottomToastTimer.Tick += (object? s, object e) =>
                {
                    _hideBottomToastTimer.Stop();
                    if (BottomToastHost != null && !BottomToastHost.IsHitTestVisible)
                    {
                        BottomToastHost.Visibility = Visibility.Collapsed;
                        ApplyBottomToastGlassyChrome(false);
                    }
                };
            }
            _hideBottomToastTimer.Stop();
            _hideBottomToastTimer.Start();
        }
        catch
        {
            if (BottomToastHost != null)
            {
                BottomToastHost.Visibility = Visibility.Collapsed;
                ApplyBottomToastGlassyChrome(false);
            }
        }
    }

    private void OnDismissBottomToastClicked(object sender, RoutedEventArgs e)
    {
        _bottomToastTimer?.Stop();
        HideBottomToast();
    }
}
