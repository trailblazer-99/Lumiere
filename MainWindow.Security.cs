using System;
using System.Numerics;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Security.Credentials.UI;
using WinRT.Interop;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private bool _isLocked;

    private bool _isMinimizedForLock;

    public bool IsAppLocked => _isLocked;

    public void LockApp(bool autoPrompt = true)
    {
        if (IsFullscreenVideoActive)
        {
            try { SetFullScreenMode(false); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        AppWindow appWindow = AppWindow;
        if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            TogglePipMode();
        }
        _isLocked = true;
        if (_playback.IsPlaying)
        {
            _playback.Pause();
        }
        if (RootNavigationView != null)
        {
            RootNavigationView.IsEnabled = false;
        }
        if (TransportControls != null)
        {
            TransportControls.IsEnabled = false;
        }
        if (AppLockOverlay != null)
        {
            AppLockOverlay.Opacity = 1.0;
            AppLockOverlay.Visibility = Visibility.Visible;
            ApplyAppLockCardGlassyChrome(true);
            if (AppLockStatusMessage != null)
            {
                AppLockStatusMessage.Visibility = Visibility.Collapsed;
            }
            if (AppLockUnlockButton != null)
            {
                AppLockUnlockButton.IsEnabled = true;
                try { AppLockUnlockButton.Focus(FocusState.Programmatic); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        if (autoPrompt)
        {
            _ = RequestAppUnlockAsync();
        }
    }

    private async Task RequestAppUnlockAsync()
    {
        if (AppLockUnlockButton != null)
        {
            AppLockUnlockButton.IsEnabled = false;
        }
        if (AppLockStatusMessage != null)
        {
            AppLockStatusMessage.Text = "Waiting for Windows Hello verification...";
            AppLockStatusMessage.Visibility = Visibility.Visible;
        }
        try
        {
            UserConsentVerificationResult userConsentVerificationResult = await WindowsHelloHelper.RequestVerificationAsync(WindowNative.GetWindowHandle(this));
            if (userConsentVerificationResult == UserConsentVerificationResult.Verified)
            {
                _isLocked = false;
                _isMinimizedForLock = false;
                if (RootNavigationView != null)
                {
                    RootNavigationView.IsEnabled = true;
                }
                if (TransportControls != null)
                {
                    TransportControls.IsEnabled = true;
                }
                UnlockAppWithAnimation();
                return;
            }
            if (AppLockStatusMessage != null)
            {
                if (userConsentVerificationResult == UserConsentVerificationResult.Canceled)
                {
                    AppLockStatusMessage.Text = "Authentication canceled. Click 'Unlock with Windows Hello' to try again.";
                }
                else if (userConsentVerificationResult is UserConsentVerificationResult.DeviceNotPresent
                         or UserConsentVerificationResult.NotConfiguredForUser
                         or UserConsentVerificationResult.DisabledByPolicy
                         or UserConsentVerificationResult.DeviceBusy)
                {
                    var avail = await WindowsHelloHelper.CheckAvailabilityAsync();
                    AppLockStatusMessage.Text = $"{WindowsHelloHelper.GetAvailabilityDescription(avail)}. Click 'Unlock with Windows Hello' to try again.";
                }
                else
                {
                    AppLockStatusMessage.Text = "Authentication not recognized. Click 'Unlock with Windows Hello' to try again.";
                }
                AppLockStatusMessage.Visibility = Visibility.Visible;
            }
            if (AppLockUnlockButton != null)
            {
                AppLockUnlockButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            if (AppLockStatusMessage != null)
            {
                AppLockStatusMessage.Text = "Authentication error: " + ex.Message;
                AppLockStatusMessage.Visibility = Visibility.Visible;
            }
            if (AppLockUnlockButton != null)
            {
                AppLockUnlockButton.IsEnabled = true;
            }
        }
    }

    private void UnlockAppWithAnimation()
    {
        if (AppLockOverlay == null)
        {
            return;
        }
        try
        {
            if (!Helpers.ThemeHelper.IsAnimationEnabled)
            {
                AppLockOverlay.Visibility = Visibility.Collapsed;
                ApplyAppLockCardGlassyChrome(false);
                return;
            }
            Visual elementVisual = ElementCompositionPreview.GetElementVisual(AppLockOverlay);
            if (elementVisual != null)
            {
                Compositor compositor = elementVisual.Compositor;
                if ((object)compositor != null)
                {
                    ScalarKeyFrameAnimation scalarKeyFrameAnimation = compositor.CreateScalarKeyFrameAnimation();
                    scalarKeyFrameAnimation.InsertKeyFrame(1f, 0f, compositor.CreateCubicBezierEasingFunction(new Vector2(1f, 0f), new Vector2(1f, 1f)));
                    scalarKeyFrameAnimation.Duration = TimeSpan.FromMilliseconds(250L);
                    CompositionScopedBatch scopedBatch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
                    scopedBatch.Completed += (object s, CompositionBatchCompletedEventArgs e) =>
                    {
                        try
                        {
                            AppLockOverlay.Visibility = Visibility.Collapsed;
                            AppLockOverlay.Opacity = 1.0;
                            ApplyAppLockCardGlassyChrome(false);
                        }
                        finally
                        {
                            scopedBatch.Dispose();
                        }
                    };
                    elementVisual.StartAnimation("Opacity", scalarKeyFrameAnimation);
                    scopedBatch.End();
                    return;
                }
            }
            AppLockOverlay.Visibility = Visibility.Collapsed;
            ApplyAppLockCardGlassyChrome(false);
        }
        catch
        {
            AppLockOverlay.Visibility = Visibility.Collapsed;
            ApplyAppLockCardGlassyChrome(false);
        }
    }

    internal void ApplyAppLockCardGlassyChrome(bool isOpen)
    {
        if (AppLockOverlay == null || AppLockCardBorder == null) return;
        try
        {
            var backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            bool enable = isOpen &&
                AppLockOverlay.Visibility == Visibility.Visible &&
                backdrop == Models.AppThemeBackdrop.LiquidGlass;

            if (enable)
            {
                if (!IsVideoPlaybackActive && !Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
                {
                    Services.Display.LiquidGlassUiBackdropService.Instance.EnsureFreshCapture(LiquidGlassCaptureHost);
                }
                Helpers.ThemeHelper.ResolveWindowedLiquidGlassPopupState(
                    AppLockCardBorder,
                    null,
                    out ElementTheme lockTheme,
                    out bool forceSmoked,
                    out double readabilityLift,
                    out double minBlurDip);

                AppLockOverlay.Background = Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive
                    ? Helpers.ThemeResourceHelper.GetThemeBrush("LayerFillColorDefaultBrush")
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        lockTheme == ElementTheme.Light
                            ? Microsoft.UI.ColorHelper.FromArgb(245, 244, 246, 250)
                            : Microsoft.UI.ColorHelper.FromArgb(245, 12, 14, 20));
                AppLockCardBorder.RequestedTheme = lockTheme;
                AppLockCardBorder.Background = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    lockTheme == ElementTheme.Light,
                    forceSmoked || (lockTheme == ElementTheme.Dark && readabilityLift > 0.01));
                AppLockCardBorder.BorderBrush = Helpers.ThemeHelper.GetFlyoutBorderBrush(backdrop, lockTheme);
                Helpers.ThemeHelper.UpdateHostLiquidGlassLens(
                    AppLockCardGlassHost,
                    true,
                    cornerRadius: 15.0,
                    forceDarkSmokedGlass: forceSmoked,
                    readabilityLift: readabilityLift,
                    materializeOnActivate: true,
                    minimumBlurRadiusDip: minBlurDip);
            }
            else
            {
                Helpers.ThemeHelper.UpdateHostLiquidGlassLens(AppLockCardGlassHost, false);
                AppLockOverlay.Background = Helpers.ThemeResourceHelper.GetThemeBrush("LayerFillColorDefaultBrush");
                AppLockCardBorder.RequestedTheme = Helpers.ThemeHelper.GetEffectiveElementTheme();
                AppLockCardBorder.Background = Helpers.ThemeResourceHelper.GetThemeBrush("CardBackgroundFillColorDefaultBrush");
                AppLockCardBorder.BorderBrush = Helpers.ThemeResourceHelper.GetThemeBrush("CardStrokeColorDefaultBrush");
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnAppLockUnlockClicked(object sender, RoutedEventArgs e)
    {
        _ = RequestAppUnlockAsync();
    }

    private void OnAppLockExitClicked(object sender, RoutedEventArgs e)
    {
        Close();
    }

}
