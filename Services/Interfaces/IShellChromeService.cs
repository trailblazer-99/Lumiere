using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Shell chrome operations decoupled from <c>MainWindow</c> so ViewModels can trigger theme,
/// backdrop, and transport-bar refreshes without referencing WinUI window instances directly.
/// </summary>
public interface IShellChromeService
{
    IntPtr WindowHandle { get; }
    bool IsWindowAttached { get; }
    bool IsFullscreenVideoActive { get; }
    bool IsFullscreenTransitioning { get; }
    bool IsVideoPlaybackActive { get; }
    bool IsFullscreenPresenter { get; }
    bool IsAppLocked { get; }
    PresentationMode CurrentPresentationMode { get; }

    void UpdateTheme();
    void RefreshTransportBarTheme();
    void RefreshMiniArtworkAndDimensions();
    void UpdateTransportBarVisibility();
    void UpdateTransportBarHeightSpacing();
    void RefreshMicaThemeAccentSurfaces();
    void UpdateNavigationPaneTheming();
    void ApplyBackdrop(AppThemeBackdrop backdrop);
    Task ApplyLumenRefractionPreferenceAsync(bool enable);
    Task SetVideoFrameServerModeAsync(bool enable);
    void ApplyFullscreenSpecularTheming(bool isFullscreenVideo, bool force = false);
    void ApplyFullscreenSchemeVisuals();
    void ApplyLumenPresetVisuals();
    void RefreshLumenBackgroundMode();
    void InvalidateLumenBackgroundSoftness();
    void ApplyFactoryResetChrome(AppSettings settings);
    void SetSoundEffectsEnabled(bool enabled);
    void ToggleFullscreen();
    void SetFullScreenMode(bool isFullScreen);
    void NavigateToPage(Type pageType);
    void NotifyPlaybackStopped() { }
}
