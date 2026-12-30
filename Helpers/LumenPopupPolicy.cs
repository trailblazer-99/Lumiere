using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent policy resolver for windowed Lumen pop-up chrome
/// (<c>Crystal</c>, <c>Balanced</c>, and <c>Frosted</c> presets across Light/Dark themes).
/// </summary>
public static class LumenPopupPolicy
{
    public enum PopupBackdropMode
    {
        ClearCrystal = 0,
        TextFrost = 1,
        SmokedObsidian = 2
    }

    public readonly record struct PopupChromeDecision(
        bool UseDarkTheme,
        bool ForceDarkSmokedGlass,
        double ReadabilityLift,
        double MinimumBlurRadiusDip,
        bool IsAdaptiveOverride);

    /// <summary>
    /// Pure-zero Clear Lumen policy: always zero blur, zero wash, zero frosted/smoked lift across
    /// Light and Dark modes (existing signature preserved cleanly for unit test compatibility).
    /// </summary>
    public static PopupChromeDecision Resolve(
        AppThemeBackdrop backdrop,
        LumenStylePreset preset,
        bool isFullscreenPresentationActive,
        bool isHighContrastActive,
        bool isTransparencyEnabled,
        bool appIsLight,
        PopupBackdropMode probeMode)
    {
        if (isHighContrastActive || !isTransparencyEnabled)
        {
            return new PopupChromeDecision(
                UseDarkTheme: isFullscreenPresentationActive || !appIsLight,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.0,
                MinimumBlurRadiusDip: 0.0,
                IsAdaptiveOverride: false);
        }

        return new PopupChromeDecision(
            UseDarkTheme: isFullscreenPresentationActive || !appIsLight,
            ForceDarkSmokedGlass: false,
            ReadabilityLift: 0.0,
            MinimumBlurRadiusDip: 0.0,
            IsAdaptiveOverride: false);
    }
}
