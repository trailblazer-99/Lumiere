using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Lumen-only control-chrome coordinator: keeps ComboBox, Button, unchecked ToggleButton, and
/// PopupRoot-hosted FlyoutPresenter controls translucent crystal glass with native theme-colored
/// foreground text (dark in Light theme, white in Dark theme) instead of opaque #FFF8F9FC white boxes.
/// Delegates all eligibility rules to <see cref="ThemeChromePolicy"/> so chrome-less card/subtle
/// buttons are never boxed, fullscreen Lumen never leaks onto windowed non-Lumen pages, and
/// <see cref="RestoreAll"/> cleanly tears down every override before another theme applies.
/// </summary>
public static class LumenAppTextStyler
{
    private sealed class SavedControlChrome
    {
        public object OriginalBackground = DependencyProperty.UnsetValue;
        public object OriginalBorderBrush = DependencyProperty.UnsetValue;
        public object OriginalForeground = DependencyProperty.UnsetValue;
        public Dictionary<string, object?>? SavedResources;
        public bool HasApplied;
        public bool IsFullscreenContext;
    }

    private static readonly string[] ComboBoxResourceKeys =
    {
        "ComboBoxBackground",
        "ComboBoxBackgroundPointerOver",
        "ComboBoxBackgroundPressed",
        "ComboBoxBorderBrush",
        "ComboBoxForeground",
        "ComboBoxForegroundPointerOver",
        "ComboBoxForegroundPressed",
        "ComboBoxHeaderForeground",
        "ComboBoxPlaceHolderForeground",
        "ComboBoxDropDownGlyphForeground",
        "ComboBoxDropDownGlyphForegroundPointerOver",
        "ComboBoxDropDownGlyphForegroundPressed"
    };

    private static readonly string[] ButtonResourceKeys =
    {
        "ButtonBackground",
        "ButtonBackgroundPointerOver",
        "ButtonBackgroundPressed",
        "ButtonBorderBrush",
        "ButtonForeground",
        "ButtonForegroundPointerOver",
        "ButtonForegroundPressed"
    };

    private static readonly string[] ToggleButtonResourceKeys =
    {
        "ToggleButtonBackground",
        "ToggleButtonBackgroundPointerOver",
        "ToggleButtonBackgroundPressed",
        "ToggleButtonBorderBrush",
        "ToggleButtonForeground",
        "ToggleButtonForegroundPointerOver",
        "ToggleButtonForegroundPressed"
    };

    private static readonly ConditionalWeakTable<ScrollViewer, object> s_hookedScrollViewers = new();
    private static readonly ConditionalWeakTable<Pivot, object> s_hookedPivots = new();
    private static readonly ConditionalWeakTable<ToggleButton, object> s_hookedToggleButtons = new();
    private static readonly ConditionalWeakTable<Control, SavedControlChrome> s_savedChromes = new();
    private static readonly List<WeakReference<Control>> s_activeChromeRefs = new();
    private static readonly object s_marker = new();

    private static (bool IsLight, SolidColorBrush Bg, SolidColorBrush HoverBg, SolidColorBrush PressedBg, Brush Border, SolidColorBrush ThemeFg)? s_cachedChromeBrushes;

    public static bool IsLumenTypographyActive => ThemeChromePolicy.IsWindowedLumenChromeActive;

    public static void ApplyOrRestore(DependencyObject? root, bool enable, bool isFullscreenSurface = false)
    {
        if (root == null) return;
        try
        {
            var snap = ThemeChromePolicy.CaptureCurrent();
            if (!enable || !snap.IsLumenActiveForSurface(isFullscreenSurface))
            {
                RestoreSubtree(root);
                return;
            }

            if (root is FlyoutPresenter or MenuFlyoutPresenter)
            {
                InjectPresenterControlBrushes((Control)root, enable: true, isFullscreenSurface);
            }
            WalkAndApplyChrome(root, insideAccentSurface: false, insideExcludedControl: false, isFullscreenSurface);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public static void RestoreAll()
    {
        try
        {
            for (int i = s_activeChromeRefs.Count - 1; i >= 0; i--)
            {
                if (s_activeChromeRefs[i].TryGetTarget(out var ctrl))
                {
                    RestoreControlChrome(ctrl);
                }
                s_activeChromeRefs.RemoveAt(i);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public static void HookScrollViewerRefresh(DependencyObject? root)
    {
        if (root == null || !ThemeChromePolicy.IsWindowedLumenChromeActive) return;
        try
        {
            WalkRefreshHosts(root);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    /// <summary>
    /// Applies or restores translucent Lumen chrome and native theme-colored foreground brush tokens
    /// directly on a ComboBox, Button, or unchecked ToggleButton.
    /// </summary>
    public static void ApplyLumenControlChrome(Control? control, bool enable, bool isFullscreenSurface = false)
    {
        if (control == null) return;
        try
        {
            var snap = ThemeChromePolicy.CaptureCurrent();
            if (!enable || !snap.IsLumenActiveForSurface(isFullscreenSurface))
            {
                RestoreControlChrome(control);
                return;
            }

            if (ThemeChromePolicy.IsSolidAccentButton(control) ||
                ThemeChromePolicy.ShouldSkipButtonChromeCompletely(control))
            {
                RestoreControlChrome(control);
                return;
            }

            if (control is ComboBox cb)
            {
                ApplyComboBoxChrome(cb, isFullscreenSurface);
            }
            else if (control is ToggleButton toggle)
            {
                HookToggleButton(toggle);
                if (toggle.IsChecked == true)
                {
                    RestoreControlChrome(toggle);
                    return;
                }
                ApplyButtonLikeChrome(toggle, ToggleButtonResourceKeys, isToggle: true, isFullscreenSurface);
            }
            else if (control is Button btn)
            {
                ApplyButtonLikeChrome(btn, ButtonResourceKeys, isToggle: false, isFullscreenSurface);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static void InjectPresenterControlBrushes(Control presenter, bool enable, bool isFullscreenSurface)
    {
        var saved = s_savedChromes.GetOrCreateValue(presenter);
        if (!enable)
        {
            RestoreResourceKeys(presenter, saved);
            return;
        }

        var (bg, hoverBg, pressedBg, border, themeFg) = GetChromeBrushes(isFullscreenSurface);
        SaveResourceKeysIfNeeded(presenter, saved, ComboBoxResourceKeys);
        SaveResourceKeysIfNeeded(presenter, saved, ButtonResourceKeys);
        SaveResourceKeysIfNeeded(presenter, saved, ToggleButtonResourceKeys);
        ApplyResourceSet(presenter.Resources, ComboBoxResourceKeys, bg, hoverBg, pressedBg, border, themeFg, isComboBox: true);
        ApplyResourceSet(presenter.Resources, ButtonResourceKeys, bg, hoverBg, pressedBg, border, themeFg, isComboBox: false);
        ApplyResourceSet(presenter.Resources, ToggleButtonResourceKeys, bg, hoverBg, pressedBg, border, themeFg, isComboBox: false);
        saved.IsFullscreenContext = isFullscreenSurface;
        TrackActiveChrome(presenter, saved);
    }

    private static void ApplyComboBoxChrome(ComboBox cb, bool isFullscreenSurface)
    {
        var saved = EnsureSavedChrome(cb);
        var (bg, hoverBg, pressedBg, border, themeFg) = GetChromeBrushes(isFullscreenSurface);

        SaveResourceKeysIfNeeded(cb, saved, ComboBoxResourceKeys);
        ApplyResourceSet(cb.Resources, ComboBoxResourceKeys, bg, hoverBg, pressedBg, border, themeFg, isComboBox: true);

        if (!ReferenceEquals(cb.Background, bg)) cb.Background = bg;
        if (!ReferenceEquals(cb.BorderBrush, border)) cb.BorderBrush = border;
        if (!ReferenceEquals(cb.Foreground, themeFg)) cb.Foreground = themeFg;
        saved.IsFullscreenContext = isFullscreenSurface;
        TrackActiveChrome(cb, saved);
    }

    private static void ApplyButtonLikeChrome(Control ctrl, string[] keys, bool isToggle, bool isFullscreenSurface)
    {
        // Check saved original state if already styled by us; otherwise check effective Background
        // so Style-setter Transparent buttons (e.g. CardButtonStyle, SubtleButtonStyle) never get boxed.
        bool alreadyApplied = s_savedChromes.TryGetValue(ctrl, out var existing) && existing.HasApplied;
        bool isTransparentBg = alreadyApplied
            ? (existing!.OriginalBackground is SolidColorBrush origScb && origScb.Color.A == 0) ||
              ThemeChromePolicy.IsSubtleOrTransparentButton(ctrl)
            : ThemeChromePolicy.IsSubtleOrTransparentButton(ctrl);

        var saved = EnsureSavedChrome(ctrl);
        var (bg, hoverBg, pressedBg, border, themeFg) = GetChromeBrushes(isFullscreenSurface);

        if (!isTransparentBg)
        {
            SaveResourceKeysIfNeeded(ctrl, saved, keys);
            ApplyResourceSet(ctrl.Resources, keys, bg, hoverBg, pressedBg, border, themeFg, isComboBox: false);
            if (!ReferenceEquals(ctrl.Background, bg)) ctrl.Background = bg;
            if (!ReferenceEquals(ctrl.BorderBrush, border)) ctrl.BorderBrush = border;
        }
        else
        {
            string fgKey = isToggle ? "ToggleButtonForeground" : "ButtonForeground";
            string fgOverKey = isToggle ? "ToggleButtonForegroundPointerOver" : "ButtonForegroundPointerOver";
            string fgPressKey = isToggle ? "ToggleButtonForegroundPressed" : "ButtonForegroundPressed";
            SaveResourceKeysIfNeeded(ctrl, saved, new[] { fgKey, fgOverKey, fgPressKey });
            ctrl.Resources[fgKey] = themeFg;
            ctrl.Resources[fgOverKey] = themeFg;
            ctrl.Resources[fgPressKey] = themeFg;
        }

        if (!ReferenceEquals(ctrl.Foreground, themeFg)) ctrl.Foreground = themeFg;
        saved.IsFullscreenContext = isFullscreenSurface;
        TrackActiveChrome(ctrl, saved);
    }

    private static SavedControlChrome EnsureSavedChrome(Control ctrl)
    {
        var saved = s_savedChromes.GetOrCreateValue(ctrl);
        if (!saved.HasApplied)
        {
            saved.OriginalBackground = ctrl.ReadLocalValue(Control.BackgroundProperty);
            saved.OriginalBorderBrush = ctrl.ReadLocalValue(Control.BorderBrushProperty);
            saved.OriginalForeground = ctrl.ReadLocalValue(Control.ForegroundProperty);
        }
        return saved;
    }

    private static void TrackActiveChrome(Control ctrl, SavedControlChrome saved)
    {
        if (!saved.HasApplied)
        {
            saved.HasApplied = true;
            s_activeChromeRefs.Add(new WeakReference<Control>(ctrl));
        }
        if (s_activeChromeRefs.Count > 256)
        {
            s_activeChromeRefs.RemoveAll(r => !r.TryGetTarget(out _));
        }
    }

    private static void SaveResourceKeysIfNeeded(Control ctrl, SavedControlChrome saved, string[] keys)
    {
        saved.SavedResources ??= new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            if (saved.SavedResources.ContainsKey(key)) continue;
            saved.SavedResources[key] = ctrl.Resources.TryGetValue(key, out var existing) ? existing : null;
        }
    }

    private static void ApplyResourceSet(
        ResourceDictionary dict,
        string[] keys,
        Brush bg,
        Brush hoverBg,
        Brush pressedBg,
        Brush border,
        Brush themeFg,
        bool isComboBox)
    {
        if (isComboBox)
        {
            dict["ComboBoxBackground"] = bg;
            dict["ComboBoxBackgroundPointerOver"] = hoverBg;
            dict["ComboBoxBackgroundPressed"] = pressedBg;
            dict["ComboBoxBorderBrush"] = border;
            dict["ComboBoxForeground"] = themeFg;
            dict["ComboBoxForegroundPointerOver"] = themeFg;
            dict["ComboBoxForegroundPressed"] = themeFg;
            dict["ComboBoxHeaderForeground"] = themeFg;
            dict["ComboBoxPlaceHolderForeground"] = themeFg;
            dict["ComboBoxDropDownGlyphForeground"] = themeFg;
            dict["ComboBoxDropDownGlyphForegroundPointerOver"] = themeFg;
            dict["ComboBoxDropDownGlyphForegroundPressed"] = themeFg;
            return;
        }

        dict[keys[0]] = bg;
        dict[keys[1]] = hoverBg;
        dict[keys[2]] = pressedBg;
        dict[keys[3]] = border;
        dict[keys[4]] = themeFg;
        dict[keys[5]] = themeFg;
        dict[keys[6]] = themeFg;
    }

    private static void RestoreResourceKeys(Control ctrl, SavedControlChrome saved)
    {
        if (saved.SavedResources == null) return;
        foreach (var kvp in saved.SavedResources)
        {
            if (kvp.Value != null)
            {
                ctrl.Resources[kvp.Key] = kvp.Value;
            }
            else
            {
                ctrl.Resources.Remove(kvp.Key);
            }
        }
        saved.SavedResources.Clear();
    }

    private static void RestoreControlChrome(Control ctrl)
    {
        if (!s_savedChromes.TryGetValue(ctrl, out var saved) || !saved.HasApplied) return;
        RestoreResourceKeys(ctrl, saved);
        if (ctrl is not FlyoutPresenter && ctrl is not MenuFlyoutPresenter)
        {
            RestoreProperty(ctrl, Control.BackgroundProperty, saved.OriginalBackground);
            RestoreProperty(ctrl, Control.BorderBrushProperty, saved.OriginalBorderBrush);
            RestoreProperty(ctrl, Control.ForegroundProperty, saved.OriginalForeground);
        }
        saved.HasApplied = false;
        saved.IsFullscreenContext = false;
    }

    private static void RestoreProperty(FrameworkElement fe, DependencyProperty prop, object original)
    {
        if (original == DependencyProperty.UnsetValue)
        {
            fe.ClearValue(prop);
        }
        else
        {
            fe.SetValue(prop, original);
        }
    }

    private static (SolidColorBrush Bg, SolidColorBrush HoverBg, SolidColorBrush PressedBg, Brush Border, SolidColorBrush ThemeFg) GetChromeBrushes(bool isFullscreenSurface)
    {
        bool isLight = ThemeChromePolicy.CaptureCurrent().ShouldUseLightTextPalette(isFullscreenSurface);
        if (s_cachedChromeBrushes is { } cached && cached.IsLight == isLight)
        {
            return (cached.Bg, cached.HoverBg, cached.PressedBg, cached.Border, cached.ThemeFg);
        }

        // Pure-zero Clear Lumen translucent neutral fills with native theme-colored text.
        var bg = new SolidColorBrush(isLight ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255));
        var hoverBg = new SolidColorBrush(isLight ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(30, 255, 255, 255));
        var pressedBg = new SolidColorBrush(isLight ? Color.FromArgb(12, 240, 244, 252) : Color.FromArgb(10, 255, 255, 255));
        var border = ThemeHelper.CreateLumenFresnelRimBrush(isLight);
        var themeFg = new SolidColorBrush(isLight ? Color.FromArgb(228, 0, 0, 0) : Colors.White);
        s_cachedChromeBrushes = (isLight, bg, hoverBg, pressedBg, border, themeFg);
        return (bg, hoverBg, pressedBg, border, themeFg);
    }

    private static void WalkRefreshHosts(DependencyObject node)
    {
        if (node is ScrollViewer sv && !s_hookedScrollViewers.TryGetValue(sv, out _))
        {
            s_hookedScrollViewers.Add(sv, s_marker);
            sv.ViewChanged += OnScrollViewerViewChanged;
        }
        else if (node is Pivot pivot && !s_hookedPivots.TryGetValue(pivot, out _))
        {
            s_hookedPivots.Add(pivot, s_marker);
            pivot.SelectionChanged += OnPivotSelectionChanged;
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child != null && !LumenLegibilityHelper.IsHaloElement(child))
            {
                WalkRefreshHosts(child);
            }
        }
    }

    private static void HookToggleButton(ToggleButton toggle)
    {
        if (s_hookedToggleButtons.TryGetValue(toggle, out _)) return;
        s_hookedToggleButtons.Add(toggle, s_marker);
        toggle.Checked += OnToggleStateChanged;
        toggle.Unchecked += OnToggleStateChanged;
    }

    private static void OnToggleStateChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle) return;
        bool isFs = s_savedChromes.TryGetValue(toggle, out var saved) && saved.IsFullscreenContext;
        if (!ThemeChromePolicy.CaptureCurrent().IsLumenActiveForSurface(isFs)) return;
        ApplyLumenControlChrome(toggle, enable: true, isFs);
    }

    private static void OnPivotSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not Pivot pivot || !ThemeChromePolicy.IsWindowedLumenChromeActive) return;
        pivot.DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (ThemeChromePolicy.IsWindowedLumenChromeActive && pivot.IsLoaded)
            {
                ApplyOrRestore(pivot, enable: true, isFullscreenSurface: false);
                HookScrollViewerRefresh(pivot);
            }
        });
    }

    private static void OnScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate || sender is not ScrollViewer sv) return;
        if (!ThemeChromePolicy.IsWindowedLumenChromeActive) return;
        ApplyOrRestore(sv, enable: true, isFullscreenSurface: false);
    }

    private static void WalkAndApplyChrome(DependencyObject node, bool insideAccentSurface, bool insideExcludedControl, bool isFullscreenSurface)
    {
        if (LumenLegibilityHelper.IsHaloElement(node)) return;
        if (node is FrameworkElement fe && (fe.Visibility != Visibility.Visible || fe.Opacity <= 0.01)) return;
        if (ThemeChromePolicy.IsExcludedFromThemeChrome(node)) return;

        bool nextExcluded = insideExcludedControl || node is TextBox;
        bool nextAccent = insideAccentSurface || ThemeChromePolicy.IsSolidAccentButton(node);

        if (!nextExcluded)
        {
            if (node is ComboBox cb)
            {
                ApplyLumenControlChrome(cb, enable: true, isFullscreenSurface);
            }
            else if (node is ToggleButton toggle)
            {
                ApplyLumenControlChrome(toggle, enable: true, isFullscreenSurface);
            }
            else if (node is Button btn)
            {
                ApplyLumenControlChrome(btn, enable: true, isFullscreenSurface);
            }
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child != null)
            {
                WalkAndApplyChrome(child, nextAccent, nextExcluded, isFullscreenSurface);
            }
        }
    }

    private static void RestoreSubtree(DependencyObject node)
    {
        if (LumenLegibilityHelper.IsHaloElement(node)) return;

        if (node is FlyoutPresenter or MenuFlyoutPresenter)
        {
            InjectPresenterControlBrushes((Control)node, enable: false, isFullscreenSurface: false);
        }
        else if (node is ComboBox or Button or ToggleButton)
        {
            RestoreControlChrome((Control)node);
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child != null)
            {
                RestoreSubtree(child);
            }
        }
    }
}
