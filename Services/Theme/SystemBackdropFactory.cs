using System;
using System.Collections.Generic;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Theme;

/// <summary>
/// Builds backdrop-calibrated acrylic, solid, glass, Fresnel, and presenter styles for flyouts and combos.
/// </summary>
internal static class SystemBackdropFactory
{
    private static readonly Dictionary<string, Style> _cachedThemedMenuStyles = new();
    private static readonly SolidColorBrush s_transparentBrush = new(Colors.Transparent);
    private static readonly SolidColorBrush s_crystalFallbackLightBrush = new(Microsoft.UI.ColorHelper.FromArgb(20, 248, 251, 255));
    private static readonly SolidColorBrush s_crystalFallbackDarkBrush = new(Microsoft.UI.ColorHelper.FromArgb(26, 16, 18, 26));

    private static bool ResolveIsLight(ElementTheme effectiveTheme) => Helpers.ThemeHelper.ResolveIsLight(effectiveTheme);

    public static SolidColorBrush GetFlyoutSolidBackgroundBrush(ElementTheme effectiveElementTheme)
    {
        bool isLight = ResolveIsLight(effectiveElementTheme);
        return new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 245, 245, 248)
            : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 34, 34, 38));
    }

    public static Brush GetVolumeFlyoutBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme, bool isFullscreenVideo = false)
    {
        if (isFullscreenVideo || ThemeHelper.IsFullscreenPresentationActive)
        {
            return ThemeHelper.CreateFullscreenFlyoutBackgroundBrush();
        }

        bool isLight = ResolveIsLight(effectiveTheme);
        if (backdrop == AppThemeBackdrop.Lumen)
        {
            if (!LumenVideoFrameService.IsHighContrastActive &&
                SystemAccentProvider.IsTransparencyEnabled &&
                LumenUiBackdropService.Instance.HasUiSnapshot)
            {
                return s_transparentBrush;
            }
            return CreateLumenAcrylicBrush(isLight);
        }

        return ThemeHelper.GetUnifiedAcrylicSurfaceBrush(
            backdrop,
            isLight,
            forPopupOverDesktopAcrylic: ThemeHelper.ShouldUsePopupDesktopAcrylic(backdrop, isFullscreenVideo: false));
    }

    public static Brush GetVolumeFlyoutBorderBrush(AppThemeBackdrop backdrop, ElementTheme effectiveTheme, bool isFullscreenVideo = false)
    {
        if (isFullscreenVideo || ThemeHelper.IsFullscreenPresentationActive)
        {
            return ThemeHelper.GetFullscreenControlsBorderBrush();
        }
        return ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
    }

    public static Brush CreateLumenAcrylicBrush(bool isLight, double tintWeightBoost = 0.0)
    {
        if (LumenVideoFrameService.IsHighContrastActive)
        {
            return new SolidColorBrush(Colors.Transparent);
        }

        double passFactor = LumenVideoFrameService.Instance.PassThroughFactor;
        double blurFactor = LumenVideoFrameService.Instance.ActiveBlurAmount / 100.0;

        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            byte fallbackAlpha = isLight ? (byte)238 : (byte)232;
            Color frostedSolid = isLight
                ? Microsoft.UI.ColorHelper.FromArgb(fallbackAlpha, 242, 245, 250)
                : Microsoft.UI.ColorHelper.FromArgb(fallbackAlpha, 28, 32, 42);
            return new SolidColorBrush(frostedSolid);
        }

        double density = Math.Pow(Math.Clamp(1.0 - passFactor, 0.0, 1.0), 1.35);

        if (passFactor >= 0.96 || blurFactor <= 0.02)
        {
            byte solidAlpha = passFactor >= 0.98
                ? (byte)0
                : (byte)Math.Clamp((int)Math.Round((isLight ? 140.0 : 110.0) * density + (tintWeightBoost * 180.0)), 0, 180);
            if (solidAlpha == 0)
            {
                return new SolidColorBrush(Colors.Transparent);
            }
            Color solidColor = isLight
                ? Microsoft.UI.ColorHelper.FromArgb(solidAlpha, 244, 248, 255)
                : Microsoft.UI.ColorHelper.FromArgb(solidAlpha, 18, 22, 32);
            return new SolidColorBrush(solidColor);
        }

        double tintOpacity = Math.Clamp((isLight ? 0.54 : 0.44) * density + tintWeightBoost, 0.01, 0.85);
        double luminosityOpacity = Math.Clamp((isLight ? 0.68 : 0.58) * density + (tintWeightBoost * 0.5), 0.02, 0.90);

        Color baseColor = isLight
            ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 240, 244, 252)
            : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 20, 24, 34);
        Color accent = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault()).Default;
        Color tintColor = ThemeHelper.Mix(baseColor, accent, isLight ? 0.04 : 0.07);
        Color fallbackColor = isLight
            ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 238, 242, 250)
            : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 22, 24, 34);

        return new AcrylicBrush
        {
            AlwaysUseFallback = false,
            TintColor = tintColor,
            TintOpacity = tintOpacity,
            TintLuminosityOpacity = luminosityOpacity,
            FallbackColor = fallbackColor
        };
    }

    public static LinearGradientBrush CreateLumenFresnelRimBrush(bool isLight)
    {
        double sheen = LumenVideoFrameService.Instance.SheenFactor;
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.0),
            EndPoint = new Point(1.0, 1.0)
        };

        if (sheen <= 0.01)
        {
            Color structuralHairline = isLight
                ? Microsoft.UI.ColorHelper.FromArgb(26, 0, 0, 0)
                : Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
            brush.GradientStops.Add(new GradientStop { Color = structuralHairline, Offset = 0.0 });
            brush.GradientStops.Add(new GradientStop { Color = structuralHairline, Offset = 1.0 });
            return brush;
        }

        if (isLight)
        {
            byte topAlpha = (byte)Math.Clamp((int)Math.Round(72.0 * Math.Pow(sheen, 0.85)), 0, 84);
            byte midAlpha = (byte)Math.Clamp((int)Math.Round(20.0 * sheen), 0, 26);
            byte botAlpha = (byte)Math.Clamp((int)Math.Round(48.0 * Math.Pow(sheen, 0.90)), 0, 58);
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(topAlpha, byte.MaxValue, byte.MaxValue, byte.MaxValue), Offset = 0.0 });
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(midAlpha, 28, 34, 48), Offset = 0.45 });
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(botAlpha, byte.MaxValue, byte.MaxValue, byte.MaxValue), Offset = 1.0 });
        }
        else
        {
            byte topAlpha = (byte)Math.Clamp((int)Math.Round(64.0 * Math.Pow(sheen, 0.85)), 0, 76);
            byte midAlpha = (byte)Math.Clamp((int)Math.Round(16.0 * sheen), 0, 22);
            byte botAlpha = (byte)Math.Clamp((int)Math.Round(38.0 * Math.Pow(sheen, 0.90)), 0, 48);
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(topAlpha, byte.MaxValue, byte.MaxValue, byte.MaxValue), Offset = 0.0 });
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(midAlpha, 180, 192, 212), Offset = 0.45 });
            brush.GradientStops.Add(new GradientStop { Color = Microsoft.UI.ColorHelper.FromArgb(botAlpha, byte.MaxValue, byte.MaxValue, byte.MaxValue), Offset = 1.0 });
        }

        return brush;
    }

    public static Brush GetMenuFlyoutPresenterBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        if (ThemeHelper.IsFullscreenPresentationActive)
        {
            return ThemeHelper.CreateFullscreenFlyoutBackgroundBrush();
        }

        bool isLight = ResolveIsLight(effectiveTheme);
        if (backdrop == AppThemeBackdrop.Lumen)
        {
            if (!LumenVideoFrameService.IsHighContrastActive &&
                SystemAccentProvider.IsTransparencyEnabled &&
                LumenUiBackdropService.Instance.HasUiSnapshot)
            {
                return s_transparentBrush;
            }
            return CreateLumenAcrylicBrush(isLight);
        }

        return ThemeHelper.GetUnifiedAcrylicSurfaceBrush(
            backdrop,
            isLight,
            forPopupOverDesktopAcrylic: ThemeHelper.ShouldUsePopupDesktopAcrylic(backdrop, isFullscreenVideo: false));
    }

    public static Brush GetComboBoxDropDownBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        if (ThemeHelper.IsFullscreenPresentationActive)
        {
            return ThemeHelper.GetFullscreenControlsBackgroundBrush();
        }

        bool isLight = ResolveIsLight(effectiveTheme);
        if (backdrop == AppThemeBackdrop.Lumen)
        {
            if (!LumenVideoFrameService.IsHighContrastActive &&
                SystemAccentProvider.IsTransparencyEnabled &&
                LumenUiBackdropService.Instance.HasUiSnapshot)
            {
                return s_transparentBrush;
            }
            return CreateLumenAcrylicBrush(isLight);
        }

        return ThemeHelper.GetUnifiedAcrylicSurfaceBrush(backdrop, isLight, forPopupOverDesktopAcrylic: false);
    }

    public static Brush GetComboBoxDropDownBorderBrush(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        if (ThemeHelper.IsFullscreenPresentationActive)
        {
            return ThemeHelper.GetFullscreenControlsBorderBrush();
        }

        return ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
    }

    public static Brush GetPopupGlassUnderlayBrush(bool isLight, bool useSmokedCrystal)
    {
        if (LumenVideoFrameService.IsHighContrastActive)
        {
            return new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 16, 16, 16));
        }

        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            return CreateLumenAcrylicBrush(isLight);
        }

        if (LumenUiBackdropService.Instance.HasUiSnapshot)
        {
            return s_transparentBrush;
        }
        _ = useSmokedCrystal;
        return isLight ? s_crystalFallbackLightBrush : s_crystalFallbackDarkBrush;
    }

    public static Style CreateThemedMenuFlyoutPresenterStyle(
        Brush bgBrush,
        Brush borderBrush,
        Thickness borderThickness,
        ElementTheme effectiveTheme)
    {
        if (bgBrush is SolidColorBrush bgScb && borderBrush is SolidColorBrush borderScb)
        {
            AppThemeBackdrop backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            bool isFs = ThemeHelper.IsFullscreenPresentationActive;
            FullscreenControlsScheme fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
            bool isHighContrast = LumenVideoFrameService.IsHighContrastActive;
            bool isTransparency = SystemAccentProvider.IsTransparencyEnabled;
            string key = $"{backdrop}_{isFs}_{fsScheme}_{isHighContrast}_{isTransparency}_{bgScb.Color}_{bgScb.Opacity:F2}_{borderScb.Color}_{borderScb.Opacity:F2}_{borderThickness.Left:F1}_{effectiveTheme}";
            if (_cachedThemedMenuStyles.TryGetValue(key, out var cached))
            {
                return cached;
            }
            if (_cachedThemedMenuStyles.Count > 16)
            {
                _cachedThemedMenuStyles.Clear();
            }
            Style newStyle = BuildThemedMenuFlyoutPresenterStyle(bgBrush, borderBrush, borderThickness, effectiveTheme);
            _cachedThemedMenuStyles[key] = newStyle;
            return newStyle;
        }

        return BuildThemedMenuFlyoutPresenterStyle(bgBrush, borderBrush, borderThickness, effectiveTheme);
    }

    internal static string ResolveMenuFlyoutBaseStyleKey(
        AppThemeBackdrop activeBackdrop,
        bool isFullscreenPresentationActive,
        FullscreenControlsScheme fullscreenScheme) =>
        (activeBackdrop == AppThemeBackdrop.Lumen ||
         (isFullscreenPresentationActive && fullscreenScheme != FullscreenControlsScheme.Transparent))
            ? "LumenMenuFlyoutPresenterStyle"
            : "BaseThemedMenuFlyoutPresenterStyle";

    private static Style BuildThemedMenuFlyoutPresenterStyle(
        Brush bgBrush,
        Brush borderBrush,
        Thickness borderThickness,
        ElementTheme effectiveTheme)
    {
        Style style = new Style(typeof(MenuFlyoutPresenter));
        try
        {
            AppThemeBackdrop activeBackdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            string baseStyleKey = ResolveMenuFlyoutBaseStyleKey(
                activeBackdrop,
                ThemeHelper.IsFullscreenPresentationActive,
                ThemeHelper.GetEffectiveFullscreenScheme());
            if (Application.Current?.Resources.TryGetValue(baseStyleKey, out var baseObj) == true && baseObj is Style baseStyle)
            {
                style.BasedOn = baseStyle;
            }
            else if (Application.Current?.Resources.TryGetValue("BaseThemedMenuFlyoutPresenterStyle", out var fallbackBaseObj) == true && fallbackBaseObj is Style fallbackBaseStyle)
            {
                style.BasedOn = fallbackBaseStyle;
            }
            else if (Application.Current?.Resources.TryGetValue("DefaultMenuFlyoutPresenterStyle", out var defObj) == true && defObj is Style defStyle)
            {
                style.BasedOn = defStyle;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, effectiveTheme));
        style.Setters.Add(new Setter(Control.BackgroundProperty, bgBrush));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, borderBrush));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, borderThickness));
        double menuRadius = (ThemeHelper.IsFullscreenPresentationActive &&
                             ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen)
            ? ThemeHelper.FullscreenLumenMenuCornerRadius
            : 8.0;
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(menuRadius)));
        if (ThemeHelper.ShouldUsePopupDesktopAcrylic((AppServices.Settings?.Current?.BackdropType).GetValueOrDefault(), ThemeHelper.IsFullscreenPresentationActive))
        {
            style.Setters.Add(new Setter(FlyoutHelper.MicaAutoBackdropProperty, true));
        }
        return style;
    }
}
