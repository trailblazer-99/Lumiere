using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;
using WinRT.Interop;

namespace LumiereMediaPlayer.Services.Shell;

/// <summary>
/// Thread-safe adapter bridging <see cref="IShellChromeService"/>,
/// <see cref="IShellNotificationService"/>, and <see cref="IPreviewOverlayController"/>
/// onto <see cref="MainWindow"/> with graceful headless no-op behavior when no window is attached.
/// </summary>
public sealed class MainWindowShellAdapter :
    IShellChromeService,
    IShellNotificationService,
    IPreviewOverlayController
{
    private readonly object _sync = new();
    private WeakReference<MainWindow>? _windowRef;

    public void Attach(MainWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        lock (_sync)
        {
            _windowRef = new WeakReference<MainWindow>(window);
        }
    }

    public void Detach(MainWindow? window = null)
    {
        lock (_sync)
        {
            if (window == null)
            {
                _windowRef = null;
                return;
            }

            if (_windowRef != null && _windowRef.TryGetTarget(out var current) && ReferenceEquals(current, window))
            {
                _windowRef = null;
            }
        }
    }

    private MainWindow? GetWindow()
    {
        lock (_sync)
        {
            return _windowRef != null && _windowRef.TryGetTarget(out var w) ? w : null;
        }
    }

    public bool IsWindowAttached => GetWindow() != null;

    public IntPtr WindowHandle
    {
        get
        {
            var mw = GetWindow();
            if (mw == null) return IntPtr.Zero;
            try
            {
                return WindowNative.GetWindowHandle(mw);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                return IntPtr.Zero;
            }
        }
    }

    public bool IsFullscreenVideoActive => GetWindow()?.IsFullscreenVideoActive == true;

    public bool IsFullscreenTransitioning => GetWindow()?.IsFullscreenTransitioning == true;

    public bool IsVideoPlaybackActive => GetWindow()?.IsVideoPlaybackActive == true;

    public bool IsFullscreenPresenter => GetWindow()?.AppWindow?.Presenter?.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen;

    public bool IsAppLocked => GetWindow()?.IsAppLocked == true;

    public PresentationMode CurrentPresentationMode => GetWindow()?.CurrentPresentationMode ?? PresentationMode.Windowed;

    public void UpdateTheme() => GetWindow()?.UpdateTheme();

    public void RefreshTransportBarTheme() => GetWindow()?.TransportBarElement?.RefreshTheme();

    public void RefreshMiniArtworkAndDimensions() => GetWindow()?.TransportBarElement?.RefreshMiniArtworkAndDimensions();

    public void UpdateTransportBarVisibility() => GetWindow()?.UpdateTransportBarVisibility();

    public void UpdateTransportBarHeightSpacing() => GetWindow()?.UpdateTransportBarHeightSpacing();

    public void RefreshMicaThemeAccentSurfaces() => GetWindow()?.RefreshMicaThemeAccentSurfaces();

    public void UpdateNavigationPaneTheming() => GetWindow()?.UpdateNavigationPaneTheming();

    public void ApplyBackdrop(AppThemeBackdrop backdrop) => GetWindow()?.ApplyBackdrop(backdrop);

    public Task ApplyLumenRefractionPreferenceAsync(bool enable)
    {
        var mw = GetWindow();
        return mw != null ? mw.ApplyLumenRefractionPreferenceAsync(enable) : Task.CompletedTask;
    }

    public Task SetVideoFrameServerModeAsync(bool enable)
    {
        var mw = GetWindow();
        return mw != null ? mw.ApplyLumenRefractionPreferenceAsync(enable, refreshUiTheming: false) : Task.CompletedTask;
    }

    public void ApplyFullscreenSpecularTheming(bool isFullscreenVideo, bool force = false)
    {
        if (GetWindow() == null) return;
        ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreenVideo, force);
    }

    public void ApplyFullscreenSchemeVisuals()
    {
        var mw = GetWindow();
        if (mw == null) return;

        try
        {
            if (mw.IsFullscreenVideoActive)
            {
                _ = mw.ApplyLumenRefractionPreferenceAsync(LumenVideoFrameService.IsVideoFrameServerNeededForVideo);
            }
            else
            {
                ThemeHelper.ApplyFullscreenSpecularTheming(false, force: true);
                mw.ApplyFullscreenSpecularOverlays(false);
                mw.TransportBarElement?.RefreshTheme();
                mw.TvShowQueueOverlay?.UpdateTheming();
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ApplyLumenPresetVisuals()
    {
        var mw = GetWindow();
        if (mw == null) return;

        try
        {
            ThemeHelper.ApplyBackdropTheme(AppThemeBackdrop.Lumen, ThemeHelper.GetEffectiveElementTheme());
            mw.TransportBarElement?.RefreshTheme();
            mw.TvShowQueueOverlay?.UpdateTheming();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void RefreshLumenBackgroundMode() => GetWindow()?.RefreshLumenBackgroundMode();
    public void InvalidateLumenBackgroundSoftness() => GetWindow()?.InvalidateLumenBackgroundSoftness();

    public void ApplyFactoryResetChrome(AppSettings settings)
    {
        var mw = GetWindow();
        if (mw == null || settings == null) return;

        try
        {
            mw.ApplyFactoryResetChrome(settings);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void SetSoundEffectsEnabled(bool enabled)
    {
        var mw = GetWindow();
        if (mw == null) return;

        try
        {
            mw.SetSoundEffectsEnabled(enabled);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    public void ToggleFullscreen() => GetWindow()?.ToggleFullscreen();

    public void SetFullScreenMode(bool isFullScreen) => GetWindow()?.SetFullScreenMode(isFullScreen);

    public void NavigateToPage(Type pageType)
    {
        ArgumentNullException.ThrowIfNull(pageType);
        GetWindow()?.NavigateTo(pageType);
    }

    public void NotifyPlaybackStopped() => GetWindow()?.SyncFrameServerVideoSurface();

    public void ShowBottomToast(string title, string? subtitle = null, string glyph = "\ue73e")
        => GetWindow()?.ShowBottomToast(title, subtitle, glyph);

    public void ShowUpdateNotification(AppUpdateInfo info)
        => GetWindow()?.ShowUpdateNotification(info);

    public void ClearUpdateNotification()
        => GetWindow()?.ClearUpdateNotification();

    public void ClosePreview()
        => GetWindow()?.VideoHoverPreviewControl?.ClosePreview();

    public void DisableAndReleasePreview()
    {
        if (App.MainWindowContent == null) return;
        try
        {
            GetWindow()?.VideoHoverPreviewControl?.DisableAndReleasePreview();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }
}
