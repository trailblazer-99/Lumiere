using System;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Immutable snapshot describing the active combination of windowed theme/backdrop,
/// Lumen background mode, Light/Dark theme, fullscreen controls scheme, presentation mode,
/// and High Contrast. Ensures windowed themes and fullscreen video overlays never bleed into each other.
/// </summary>
public readonly record struct ThemeSurfaceSnapshot(
    AppThemeBackdrop WindowedBackdrop,
    LumenBackgroundMode LumenMode,
    bool IsLightWindowTheme,
    FullscreenControlsScheme FullscreenScheme,
    bool IsFullscreenVideo,
    bool IsHighContrast)
{
    public bool IsWindowedLumenChromeActive =>
        !IsHighContrast && WindowedBackdrop == AppThemeBackdrop.Lumen;

    public bool IsFullscreenLumenActive =>
        !IsHighContrast && IsFullscreenVideo && FullscreenScheme == FullscreenControlsScheme.Lumen;

    public bool IsLumenActiveForSurface(bool isFullscreenSurface) =>
        isFullscreenSurface ? IsFullscreenLumenActive : IsWindowedLumenChromeActive;

    public bool ShouldUseLightTextPalette(bool isFullscreenSurface) =>
        !isFullscreenSurface && IsLightWindowTheme;
}

/// <summary>
/// Canonical theme-isolation and control-chrome eligibility policy shared by
/// WindowBackdropManager, LumenAppTextStyler, ComboBoxHelper, and popup/overlay helpers.
/// Single source of truth preventing chrome-less card/subtle buttons from ever being boxed
/// and preventing fullscreen Lumen state from leaking into non-Lumen windowed themes.
/// </summary>
public static class ThemeChromePolicy
{
    private static readonly string[] AccentButtonStyleKeys =
    {
        "AccentButtonStyle",
        "SettingsAccentActionButtonStyle",
        "AccentPlayButtonStyle"
    };

    private static readonly string[] SkipChromeButtonStyleKeys =
    {
        "CardButtonStyle",
        "FluentCarouselNavButtonStyle",
        "TransportIconButtonStyle",
        "CleanPlayPauseButtonStyle",
        "PlayPauseButtonStyle",
        "DeleteButtonStyle",
        "QueryButtonStyle"
    };

    private static readonly string[] SubtleButtonStyleKeys =
    {
        "SubtleButtonStyle"
    };

    private static Style?[]? s_accentStyles;
    private static Style?[]? s_skipChromeStyles;
    private static Style?[]? s_subtleStyles;
    private static bool s_stylesResolved;

    public static ThemeSurfaceSnapshot CaptureCurrent()
    {
        var settings = AppServices.Settings?.Current;
        var backdrop = settings?.BackdropType ?? AppThemeBackdrop.Mica;
        var lumenMode = settings?.LumenBackgroundMode ?? LumenBackgroundMode.Acrylic;
        bool isLightTheme = ThemeHelper.ResolveIsLight(ThemeHelper.GetEffectiveElementTheme());
        var fsScheme = ThemeHelper.GetEffectiveFullscreenScheme();
        bool isFullscreenVideo = ThemeHelper.IsFullscreenPresentationActive;
        bool isHighContrast = LumenVideoFrameService.IsHighContrastActive;
        return new ThemeSurfaceSnapshot(backdrop, lumenMode, isLightTheme, fsScheme, isFullscreenVideo, isHighContrast);
    }

    public static bool IsSolidWindowBackdrop(
        AppThemeBackdrop backdropType,
        AppThemeBackdrop studioWindowBase,
        LumenBackgroundMode lumenBackgroundMode) =>
        backdropType == AppThemeBackdrop.Solid
        || (backdropType == AppThemeBackdrop.BackdropStudio && studioWindowBase == AppThemeBackdrop.Solid)
        || (backdropType == AppThemeBackdrop.Lumen && lumenBackgroundMode == LumenBackgroundMode.Solid);

    public static bool IsWindowedLumenChromeActive => CaptureCurrent().IsWindowedLumenChromeActive;

    public static bool ShouldSkipButtonChromeCompletely(Control? ctrl)
    {
        if (ctrl == null) return true;
        if (string.Equals(ctrl.Name, "ExpanderHeader", StringComparison.Ordinal)) return true;

        EnsureStylesResolved();
        if (MatchesAnyStyle(ctrl.Style, s_skipChromeStyles))
        {
            return true;
        }
        return false;
    }

    public static bool IsSubtleOrTransparentButton(Control? ctrl)
    {
        if (ctrl == null) return true;
        EnsureStylesResolved();
        if (MatchesAnyStyle(ctrl.Style, s_subtleStyles))
        {
            return true;
        }
        // Inspect effective Background (covers Style Setters like CardButtonStyle/SubtleButtonStyle),
        // not just ReadLocalValue which returns UnsetValue for style-setter Transparent backgrounds.
        return ctrl.Background is SolidColorBrush scb && scb.Color.A == 0;
    }

    public static bool IsChromeLessButton(Control? ctrl) =>
        ShouldSkipButtonChromeCompletely(ctrl) || IsSubtleOrTransparentButton(ctrl);

    public static bool IsSolidAccentButton(DependencyObject? node)
    {
        if (node is ToggleButton tb && tb.IsChecked == true)
        {
            return true;
        }
        if (node is Button btn && btn.Style != null)
        {
            EnsureStylesResolved();
            return MatchesAnyStyle(btn.Style, s_accentStyles);
        }
        return false;
    }

    public static bool IsExcludedFromThemeChrome(DependencyObject node) =>
        node is ToolTip ||
        node is RichEditBox ||
        node is PasswordBox ||
        node is Controls.TransportBar ||
        node is Controls.VideoHoverPreviewHost ||
        node is Pages.StreamingTwitchPage ||
        node is Pages.StreamingYouTubePage ||
        (node is TextBox && string.Equals((node as FrameworkElement)?.Name, "ContentElement", StringComparison.Ordinal)) ||
        (node is FrameworkElement fe && string.Equals(fe.Name, "AppTitleBar", StringComparison.Ordinal)) ||
        (node is FrameworkElement fe2 && (fe2.Name.StartsWith("TwitchTintedSection", StringComparison.Ordinal) ||
                                          fe2.Name.StartsWith("YouTubeTintedSection", StringComparison.Ordinal)));

    /// <summary>
    /// Determines whether a ComboBox belongs to a windowed Lumen theme or to a fullscreen Lumen overlay,
    /// preventing fullscreen video Lumen chrome from bleeding onto background windowed non-Lumen pages.
    /// </summary>
    public static bool IsInsideTwitchTintedSection(DependencyObject? node) =>
        IsInsideProviderTintedSection(node);

    public static bool IsInsideYouTubeTintedSection(DependencyObject? node)
    {
        if (CaptureCurrent().IsHighContrast || AppServices.Settings?.Current?.HighContrastMode == true)
        {
            return false;
        }

        DependencyObject? current = node;
        int depth = 0;
        while (current != null && depth < 32)
        {
            if (current is FrameworkElement fe &&
                fe.Name.StartsWith("YouTubeTintedSection", StringComparison.Ordinal))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
            depth++;
        }
        return false;
    }

    public static bool IsInsideProviderTintedSection(DependencyObject? node)
    {
        if (CaptureCurrent().IsHighContrast || AppServices.Settings?.Current?.HighContrastMode == true)
        {
            return false;
        }

        DependencyObject? current = node;
        int depth = 0;
        while (current != null && depth < 32)
        {
            if (current is FrameworkElement fe &&
                (fe.Name.StartsWith("TwitchTintedSection", StringComparison.Ordinal) ||
                 fe.Name.StartsWith("YouTubeTintedSection", StringComparison.Ordinal)))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
            depth++;
        }
        return false;
    }

    public static bool ShouldStyleComboBoxWithLumen(ComboBox? comboBox, out bool isFullscreenSurface)
    {
        var snap = CaptureCurrent();
        if (snap.IsHighContrast || (comboBox != null && IsInsideTwitchTintedSection(comboBox)))
        {
            isFullscreenSurface = false;
            return false;
        }

        isFullscreenSurface = comboBox != null && IsInsideFullscreenOverlay(comboBox) && snap.IsFullscreenVideo;
        return snap.IsLumenActiveForSurface(isFullscreenSurface);
    }

    private static bool IsInsideFullscreenOverlay(DependencyObject node)
    {
        DependencyObject? current = node;
        int depth = 0;
        while (current != null && depth < 32)
        {
            if (current is Controls.TvEpisodeQueueOverlay or
                Controls.TransportBar or
                FlyoutPresenter or
                MenuFlyoutPresenter)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
            depth++;
        }
        return false;
    }

    private static void EnsureStylesResolved()
    {
        if (s_stylesResolved) return;
        s_stylesResolved = true;
        try
        {
            var res = Application.Current?.Resources;
            if (res == null) return;
            s_accentStyles = ResolveStyleArray(res, AccentButtonStyleKeys);
            s_skipChromeStyles = ResolveStyleArray(res, SkipChromeButtonStyleKeys);
            s_subtleStyles = ResolveStyleArray(res, SubtleButtonStyleKeys);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static Style?[] ResolveStyleArray(ResourceDictionary res, string[] keys)
    {
        var result = new Style?[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            if (res.TryGetValue(keys[i], out var value) && value is Style st)
            {
                result[i] = st;
            }
        }
        return result;
    }

    private static bool MatchesAnyStyle(Style? style, Style?[]? candidates)
    {
        if (style == null || candidates == null) return false;
        for (int i = 0; i < candidates.Length; i++)
        {
            if (ReferenceEquals(style, candidates[i]))
            {
                return true;
            }
        }
        return false;
    }
}
