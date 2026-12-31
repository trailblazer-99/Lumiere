using System;
using System.Linq;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Centralizes resource-dictionary accent brush injection and safe color resource lookup.
/// </summary>
internal static class AccentPaletteHelper
{
    private static readonly Color WhiteColor = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
    private static readonly Color GrayColor = Color.FromArgb(byte.MaxValue, 128, 128, 128);

    // WinUI 3 ResourceDictionary Mutation Safety Invariants:
    // - Application.Current.Resources is sealed in WinUI 3; avoid mutation to prevent 0x800F0902
    // - ThemeDictionaries are native read-only scopes in WinUI 3; mutations avoided to prevent 0x800F0902 COMExceptions
    // - MergedDictionaries are frozen/compiled system resources; mutations avoided to prevent 0x800F0902 COMExceptions
    public static void InjectAccentResources(
        ResourceDictionary rootDict,
        ThemeHelper.AccentPalette palette,
        Action<ResourceDictionary, ThemeHelper.AccentPalette>? applyShellKeys = null)
    {
        if (rootDict == null || rootDict.Source != null || WindowBackdropManager.IsImmutableDictionary(rootDict))
        {
            return;
        }

        try
        {
            // DirectUI resolves resources on rootDict hierarchically; never mutate sealed ThemeDictionaries/MergedDictionaries.
            rootDict["SystemAccentColor"] = palette.Default;
            rootDict["SystemAccentColorLight1"] = palette.Light1;
            rootDict["SystemAccentColorLight2"] = palette.Light2;
            rootDict["SystemAccentColorLight3"] = palette.Light3;
            rootDict["SystemAccentColorDark1"] = palette.Dark1;
            rootDict["SystemAccentColorDark2"] = palette.Dark2;
            rootDict["SystemAccentColorDark3"] = palette.Dark3;
            rootDict["TextControlSelectionHighlightColor"] = palette.Default;

            SetOrCreateBrush(rootDict, "SystemAccentColorBrush", palette.Default);
            SetOrCreateBrush(rootDict, "SystemAccentColorLight1Brush", palette.Light1);
            SetOrCreateBrush(rootDict, "SystemAccentColorLight2Brush", palette.Light2);
            SetOrCreateBrush(rootDict, "SystemAccentColorLight3Brush", palette.Light3);
            SetOrCreateBrush(rootDict, "SystemAccentColorDark1Brush", palette.Dark1);
            SetOrCreateBrush(rootDict, "SystemAccentColorDark2Brush", palette.Dark2);
            SetOrCreateBrush(rootDict, "SystemAccentColorDark3Brush", palette.Dark3);
            SetOrCreateBrush(rootDict, "AccentFillColorDefaultBrush", palette.Default);
            SetOrCreateBrush(rootDict, "AccentFillColorSecondaryBrush", palette.Light1);
            SetOrCreateBrush(rootDict, "AccentFillColorTertiaryBrush", palette.Light2);
            SetOrCreateBrush(rootDict, "AccentFillColorDisabledBrush", FresnelPaletteGenerator.Mix(palette.Default, GrayColor, 0.72));
            SetOrCreateBrush(rootDict, "AccentButtonBackground", palette.Default);
            SetOrCreateBrush(rootDict, "AccentButtonBackgroundPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "AccentButtonBackgroundPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "AccentButtonBackgroundDisabled", FresnelPaletteGenerator.Mix(palette.Default, GrayColor, 0.72));
            SetOrCreateBrush(rootDict, "AccentButtonBorderBrush", palette.Default);
            SetOrCreateBrush(rootDict, "AccentButtonBorderBrushPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "AccentButtonBorderBrushPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "SliderTrackValueFill", palette.Default);
            SetOrCreateBrush(rootDict, "SliderTrackValueFillPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "SliderTrackValueFillPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "SliderThumbBackground", palette.Default);
            SetOrCreateBrush(rootDict, "SliderThumbBackgroundPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "SliderThumbBackgroundPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "ToggleSwitchFillOn", palette.Default);
            SetOrCreateBrush(rootDict, "ToggleSwitchFillOnPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "ToggleSwitchFillOnPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "ToggleSwitchStrokeOn", palette.Default);
            SetOrCreateBrush(rootDict, "ToggleSwitchStrokeOnPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "ToggleSwitchStrokeOnPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "ToggleSwitchKnobFillOn", WhiteColor);
            SetOrCreateBrush(rootDict, "ToggleSwitchKnobFillOnPointerOver", WhiteColor);
            SetOrCreateBrush(rootDict, "ToggleSwitchKnobFillOnPressed", WhiteColor);
            SetOrCreateBrush(rootDict, "ProgressBarProgressFill", palette.Default);
            SetOrCreateBrush(rootDict, "ProgressBarIndeterminateBrush", palette.Default);
            SetOrCreateBrush(rootDict, "ProgressRingForeground", palette.Default);
            SetOrCreateBrush(rootDict, "CheckBoxBackgroundSelected", palette.Default);
            SetOrCreateBrush(rootDict, "CheckBoxBorderBrushSelected", palette.Default);
            SetOrCreateBrush(rootDict, "RadioButtonBackgroundSelected", palette.Default);
            SetOrCreateBrush(rootDict, "RadioButtonBorderBrushSelected", palette.Default);

            applyShellKeys?.Invoke(rootDict, palette);

            SetOrCreateBrush(rootDict, "InfoBadgeBackground", palette.Default);
            SetOrCreateBrush(rootDict, "AccentControlElevationBorderBrush", palette.Light1);
            SetOrCreateBrush(rootDict, "HyperlinkButtonForeground", palette.Default);
            SetOrCreateBrush(rootDict, "TextOnAccentFillColorPrimaryBrush", WhiteColor);
            SetOrCreateBrush(rootDict, "AccentTextFillColorPrimaryBrush", palette.Default);
            SetOrCreateBrush(rootDict, "ToggleButtonBackgroundChecked", palette.Default);
            SetOrCreateBrush(rootDict, "ToggleButtonBackgroundCheckedPointerOver", palette.Light1);
            SetOrCreateBrush(rootDict, "ToggleButtonBackgroundCheckedPressed", palette.Dark1);
            SetOrCreateBrush(rootDict, "ToggleButtonForegroundChecked", WhiteColor);
            SetOrCreateBrush(rootDict, "ToggleButtonForegroundCheckedPointerOver", WhiteColor);
            SetOrCreateBrush(rootDict, "ToggleButtonForegroundCheckedPressed", WhiteColor);
            SetOrCreateBrush(rootDict, "ToggleButtonBorderBrushChecked", palette.Light1);
            SetOrCreateBrush(rootDict, "ToggleButtonBorderBrushCheckedPointerOver", palette.Light2);
            SetOrCreateBrush(rootDict, "ToggleButtonBorderBrushCheckedPressed", palette.Default);
            SetOrCreateBrush(rootDict, "ListViewItemSelectionIndicatorFill", palette.Default);
            SetOrCreateBrush(rootDict, "TreeViewItemSelectionIndicatorFill", palette.Default);
            SetOrCreateBrush(rootDict, "ComboBoxItemSelectionIndicatorFill", palette.Default);
            SetOrCreateBrush(rootDict, "ComboBoxItemPillFill", palette.Default);
            SetOrCreateBrush(rootDict, "ComboBoxItemPillFillSelected", palette.Default);
            SetOrCreateBrush(rootDict, "TextControlSelectionHighlightBrush", palette.Default);
            SetOrCreateBrush(rootDict, "FavoriteIconBrush", Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, 59, 92));
            SetOrCreateBrush(rootDict, "YouTubeBrandBrush", Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, 0, 0));
            SetOrCreateBrush(rootDict, "TwitchBrandBrush", Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 145, 70, byte.MaxValue));
            SetOrCreateBrush(rootDict, "HdrStatusGoldBrush", Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 230, 200, 0));
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void SetOrCreateBrush(ResourceDictionary dictionary, string key, Color color)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary))
        {
            return;
        }
        WindowBackdropManager.SetOrCreateBrush(dictionary, key, color);
    }

    public static Color TryGetColorResource(string key, Color fallback)
    {
        try
        {
            return TryGetColorResource(Application.Current.Resources, key, out Color color) ? color : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    public static bool TryGetColorResource(ResourceDictionary dictionary, string key, out Color color)
    {
        if (dictionary.TryGetValue(key, out var value))
        {
            if (value is Color color2)
            {
                color = color2;
                return true;
            }
            if (value is SolidColorBrush solidColorBrush)
            {
                color = solidColorBrush.Color;
                return true;
            }
        }
        foreach (ResourceDictionary item in dictionary.ThemeDictionaries.Values.OfType<ResourceDictionary>())
        {
            if (TryGetColorResource(item, key, out color))
            {
                return true;
            }
        }
        foreach (ResourceDictionary mergedDictionary in dictionary.MergedDictionaries)
        {
            if (TryGetColorResource(mergedDictionary, key, out color))
            {
                return true;
            }
        }
        color = default;
        return false;
    }

    public static void UpdateResourceIfPresent(ResourceDictionary dictionary, string key, object value)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary))
        {
            return;
        }
        try
        {
            if (dictionary.ContainsKey(key))
            {
                dictionary[key] = value;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void UpdateBrushResource(ResourceDictionary dictionary, string key, Color color, bool addIfMissing)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary))
        {
            return;
        }
        try
        {
            if (addIfMissing || dictionary.ContainsKey(key))
            {
                dictionary[key] = new SolidColorBrush(color);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
