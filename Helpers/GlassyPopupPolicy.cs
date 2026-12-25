using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure, UI-independent policy resolver for windowed Glassy pop-up chrome
/// (<c>Crystal</c>, <c>Balanced</c>, and <c>Frosted</c> presets across Light/Dark themes).
/// </summary>
public static class GlassyPopupPolicy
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

    public static PopupChromeDecision Resolve(
        AppThemeBackdrop backdrop,
        GlassyStylePreset preset,
        bool isFullscreenPresentationActive,
        bool isHighContrastActive,
        bool isTransparencyEnabled,
        bool appIsLight,
        PopupBackdropMode probeMode)
    {
        if (backdrop != AppThemeBackdrop.LiquidGlass ||
            isFullscreenPresentationActive ||
            isHighContrastActive ||
            !isTransparencyEnabled)
        {
            return new PopupChromeDecision(
                UseDarkTheme: isFullscreenPresentationActive || !appIsLight,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.0,
                MinimumBlurRadiusDip: 0.0,
                IsAdaptiveOverride: false);
        }

        if (preset == GlassyStylePreset.Crystal)
        {
            return new PopupChromeDecision(
                UseDarkTheme: !appIsLight,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.0,
                MinimumBlurRadiusDip: 0.0,
                IsAdaptiveOverride: false);
        }

        if (preset == GlassyStylePreset.Frosted)
        {
            return new PopupChromeDecision(
                UseDarkTheme: !appIsLight,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: appIsLight ? 0.55 : 0.45,
                MinimumBlurRadiusDip: 16.0,
                IsAdaptiveOverride: false);
        }

        // Balanced: smart adaptive legibility
        if (appIsLight)
        {
            if (probeMode == PopupBackdropMode.SmokedObsidian)
            {
                return new PopupChromeDecision(
                    UseDarkTheme: true,
                    ForceDarkSmokedGlass: true,
                    ReadabilityLift: 0.90,
                    MinimumBlurRadiusDip: 8.0,
                    IsAdaptiveOverride: true);
            }

            if (probeMode == PopupBackdropMode.TextFrost)
            {
                return new PopupChromeDecision(
                    UseDarkTheme: false,
                    ForceDarkSmokedGlass: false,
                    ReadabilityLift: 0.45,
                    MinimumBlurRadiusDip: 7.5,
                    IsAdaptiveOverride: false);
            }

            return new PopupChromeDecision(
                UseDarkTheme: false,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.0,
                MinimumBlurRadiusDip: 0.0,
                IsAdaptiveOverride: false);
        }

        if (probeMode == PopupBackdropMode.SmokedObsidian)
        {
            return new PopupChromeDecision(
                UseDarkTheme: true,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.65,
                MinimumBlurRadiusDip: 7.5,
                IsAdaptiveOverride: true);
        }

        if (probeMode == PopupBackdropMode.TextFrost)
        {
            return new PopupChromeDecision(
                UseDarkTheme: true,
                ForceDarkSmokedGlass: false,
                ReadabilityLift: 0.38,
                MinimumBlurRadiusDip: 7.5,
                IsAdaptiveOverride: false);
        }

        return new PopupChromeDecision(
            UseDarkTheme: true,
            ForceDarkSmokedGlass: false,
            ReadabilityLift: 0.0,
            MinimumBlurRadiusDip: 0.0,
            IsAdaptiveOverride: false);
    }
}
