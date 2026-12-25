using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// A custom system backdrop that uses <see cref="DesktopAcrylicController"/> configured
/// with <see cref="DesktopAcrylicKind.Base"/> to provide genuine, translucent frosted-glass
/// acrylic transparency behind the window.
/// </summary>
public sealed class CustomAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _acrylicController;
    private ICompositionSupportsSystemBackdrop? _target;
    private XamlRoot? _xamlRoot;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        // Do NOT call base.OnTargetConnected: In Windows App SDK, calling base.OnTargetConnected
        // while also managing DesktopAcrylicController attaches two targets to the same compositor target,
        // throwing ArgumentException (0x80070057: The parameter is incorrect. Parameter name: target).

        try
        {
            if (DesktopAcrylicController.IsSupported() && connectedTarget != null)
            {
                // Safely clean up any existing controller before creating a new one
                if (_acrylicController != null)
                {
                    try { _acrylicController.RemoveSystemBackdropTarget(connectedTarget); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    try { _acrylicController.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    _acrylicController = null;
                }

                _acrylicController = new DesktopAcrylicController
                {
                    Kind = DesktopAcrylicKind.Base
                };

                // Per Windows App SDK lifecycle contract, target must be attached BEFORE configuration
                _acrylicController.AddSystemBackdropTarget(connectedTarget);
                _target = connectedTarget;
                _xamlRoot = xamlRoot;

                var xr = xamlRoot ?? App.MainWindowContent?.XamlRoot;
                if (xr != null)
                {
                    var config = GetDefaultSystemBackdropConfiguration(connectedTarget, xr);
                    if (config != null)
                    {
                        _acrylicController.SetSystemBackdropConfiguration(config);
                        UpdateControllerConfiguration(config);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomAcrylicBackdrop.OnTargetConnected] Error: {ex.Message}");
        }
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // Do NOT call base.OnDefaultSystemBackdropConfigurationChanged:
        // In Windows App SDK, the base SystemBackdrop implementation throws ArgumentException
        // when custom controllers manage their own SystemBackdropConfiguration.
        try
        {
            if (_acrylicController != null && target != null)
            {
                var xr = xamlRoot ?? _xamlRoot ?? App.MainWindowContent?.XamlRoot;
                if (xr != null && xr.Content != null)
                {
                    var config = GetDefaultSystemBackdropConfiguration(target, xr);
                    if (config != null)
                    {
                        _acrylicController.SetSystemBackdropConfiguration(config);
                        UpdateControllerConfiguration(config);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomAcrylicBackdrop.OnDefaultSystemBackdropConfigurationChanged] Error: {ex.Message}");
        }
    }

    private void UpdateControllerConfiguration(SystemBackdropConfiguration? config)
    {
        if (_acrylicController == null) return;

        try
        {
            bool isLight = !ThemeHelper.IsFullscreenPresentationActive &&
                           ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
            if (config != null)
            {
                config.Theme = isLight ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark;
            }

            _acrylicController.Kind = DesktopAcrylicKind.Base;
            var accent = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default;
            if (isLight)
            {
                _acrylicController.TintColor = Windows.UI.Color.FromArgb(255, 248, 248, 252);
                _acrylicController.TintOpacity = 0.28f;
                _acrylicController.LuminosityOpacity = 0.48f;
                _acrylicController.FallbackColor = Windows.UI.Color.FromArgb(242, 240, 240, 244);
            }
            else
            {
                var tint = ThemeHelper.Mix(Microsoft.UI.ColorHelper.FromArgb(255, 24, 24, 28), accent, 0.03);
                _acrylicController.TintColor = Windows.UI.Color.FromArgb(255, tint.R, tint.G, tint.B);
                _acrylicController.TintOpacity = 0.22f;
                _acrylicController.LuminosityOpacity = 0.56f;
                _acrylicController.FallbackColor = Windows.UI.Color.FromArgb(240, 28, 28, 32);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomAcrylicBackdrop.UpdateControllerConfiguration] Error: {ex.Message}");
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        _target = null;
        _xamlRoot = null;

        try
        {
            if (_acrylicController != null)
            {
                if (disconnectedTarget != null)
                {
                    try
                    {
                        _acrylicController.RemoveSystemBackdropTarget(disconnectedTarget);
                    }
                    catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }

                try
                {
                    _acrylicController.Dispose();
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

                _acrylicController = null;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomAcrylicBackdrop.OnTargetDisconnected] Error: {ex.Message}");
        }

        // Do NOT call base.OnTargetDisconnected since base.OnTargetConnected was not invoked.
    }

    /// <summary>
    /// Refreshes the acrylic controller's backdrop configuration and theme parameters.
    /// </summary>
    public void Refresh()
    {
        try
        {
            if (_acrylicController != null && _target != null)
            {
                var xr = _xamlRoot ?? App.MainWindowContent?.XamlRoot;
                if (xr != null)
                {
                    var config = GetDefaultSystemBackdropConfiguration(_target, xr);
                    if (config != null)
                    {
                        _acrylicController.SetSystemBackdropConfiguration(config);
                        UpdateControllerConfiguration(config);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CustomAcrylicBackdrop.Refresh] Error: {ex.Message}");
        }
    }
}
