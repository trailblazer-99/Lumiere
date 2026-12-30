using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Attached helper to enable ComboBox dropdown popups across the entire application
/// to dynamically follow the active BackdropType (Mica, MicaAlt, Acrylic, Solid)
/// with elevated high-contrast backgrounds, 8px rounded corners, and backdrop-tailored borders.
///
/// In WinUI 3, ComboBox popups resolve their popup border via ThemeResource lookups:
///   - ComboBoxDropDownBackground
///   - ComboBoxDropDownBorderBrush
///   - ComboBoxDropdownBorderThickness
///   - OverlayCornerRadius
///
/// ComboBoxHelper injects these backdrop-tailored resources directly into the ComboBox.Resources
/// dictionary (which overrides parent dictionaries and generic.xaml) and also applies them
/// directly to the realized PopupBorder both immediately and across dispatcher frames.
/// </summary>
public static class ComboBoxHelper
{
    private sealed record BoxedDouble(double Value);

    private static SolidColorBrush? s_twitchDropDownBg;
    private static SolidColorBrush? s_twitchDropDownBorder;
    private static SolidColorBrush? s_twitchItemHoverBg;
    private static SolidColorBrush? s_twitchItemSelectedBg;
    private static SolidColorBrush? s_twitchItemWhiteFg;
    private static readonly Windows.UI.Color TwitchGlassTintColor = Windows.UI.Color.FromArgb(179, 145, 70, 255); // #B39146FF
    private static readonly Windows.UI.Color YouTubeGlassTintColor = Windows.UI.Color.FromArgb(179, 255, 0, 0); // #B3FF0000

    private static SolidColorBrush? s_youtubeDropDownBg;
    private static SolidColorBrush? s_youtubeDropDownBorder;
    private static SolidColorBrush? s_youtubeItemHoverBg;
    private static SolidColorBrush? s_youtubeItemSelectedBg;

    private static SolidColorBrush TwitchDropDownBg => s_twitchDropDownBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(196, 76, 29, 149)); // #C44C1D95
    private static SolidColorBrush TwitchDropDownBorder => s_twitchDropDownBorder ??= new SolidColorBrush(Windows.UI.Color.FromArgb(153, 191, 148, 255)); // #99BF94FF
    private static SolidColorBrush TwitchItemHoverBg => s_twitchItemHoverBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(110, 145, 70, 255));
    private static SolidColorBrush TwitchItemSelectedBg => s_twitchItemSelectedBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(148, 145, 70, 255));
    private static SolidColorBrush TwitchItemWhiteFg => s_twitchItemWhiteFg ??= new SolidColorBrush(Microsoft.UI.Colors.White);

    private static SolidColorBrush YouTubeDropDownBg => s_youtubeDropDownBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(216, 198, 16, 16)); // #D8C61010
    private static SolidColorBrush YouTubeDropDownBorder => s_youtubeDropDownBorder ??= new SolidColorBrush(Windows.UI.Color.FromArgb(153, 255, 148, 148)); // #99FF9494
    private static SolidColorBrush YouTubeItemHoverBg => s_youtubeItemHoverBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(128, 255, 42, 42));
    private static SolidColorBrush YouTubeItemSelectedBg => s_youtubeItemSelectedBg ??= new SolidColorBrush(Windows.UI.Color.FromArgb(172, 230, 0, 0));

    private static bool TryResolveProviderTintedPalette(
        DependencyObject? node,
        out Windows.UI.Color glassTint,
        out SolidColorBrush dropDownBg,
        out SolidColorBrush dropDownBorder,
        out SolidColorBrush itemHoverBg,
        out SolidColorBrush itemSelectedBg)
    {
        if (node != null && ThemeChromePolicy.IsInsideYouTubeTintedSection(node))
        {
            glassTint = YouTubeGlassTintColor;
            dropDownBg = YouTubeDropDownBg;
            dropDownBorder = YouTubeDropDownBorder;
            itemHoverBg = YouTubeItemHoverBg;
            itemSelectedBg = YouTubeItemSelectedBg;
            return true;
        }
        if (node != null && ThemeChromePolicy.IsInsideTwitchTintedSection(node))
        {
            glassTint = TwitchGlassTintColor;
            dropDownBg = TwitchDropDownBg;
            dropDownBorder = TwitchDropDownBorder;
            itemHoverBg = TwitchItemHoverBg;
            itemSelectedBg = TwitchItemSelectedBg;
            return true;
        }
        glassTint = Microsoft.UI.Colors.Transparent;
        dropDownBg = TwitchDropDownBg;
        dropDownBorder = TwitchDropDownBorder;
        itemHoverBg = TwitchItemHoverBg;
        itemSelectedBg = TwitchItemSelectedBg;
        return false;
    }

    private static readonly List<WeakReference<ComboBox>> _activeComboBoxes = new();
    private static readonly List<WeakReference<AutoSuggestBox>> _activeAutoSuggestBoxes = new();
    private static readonly ConditionalWeakTable<Border, WeakReference<FrameworkElement>> _popupAnchorMap = new();
    private static readonly ConditionalWeakTable<ComboBox, BoxedDouble> _closedWidths = new();
    private static readonly ConditionalWeakTable<ComboBox, BoxedDouble> _savedMinWidths = new();
    private static readonly object _comboBoxLock = new();

    private static bool TryTrackControl<T>(List<WeakReference<T>> list, T control) where T : class
    {
        lock (_comboBoxLock)
        {
            list.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in list)
            {
                if (wr.TryGetTarget(out var existing) && ReferenceEquals(existing, control))
                {
                    return false;
                }
            }
            list.Add(new WeakReference<T>(control));
            return true;
        }
    }

    private static (Models.AppThemeBackdrop Backdrop, ElementTheme Theme, Brush BgBrush, Brush BorderBrush) ResolveActivePopupTheme()
    {
        var backdrop = AppServices.Settings.Current.BackdropType;
        var theme = ThemeHelper.IsFullscreenPresentationActive ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
        var bgBrush = ThemeHelper.GetComboBoxDropDownBackground(backdrop, theme);
        var borderBrush = ThemeHelper.GetComboBoxDropDownBorderBrush(backdrop, theme);
        return (backdrop, theme, bgBrush, borderBrush);
    }

    public static readonly DependencyProperty FollowBackdropProperty =
        DependencyProperty.RegisterAttached(
            "FollowBackdrop",
            typeof(bool),
            typeof(ComboBoxHelper),
            new PropertyMetadata(false, OnFollowBackdropChanged));

    public static bool GetFollowBackdrop(DependencyObject obj) =>
        (bool)obj.GetValue(FollowBackdropProperty);

    public static void SetFollowBackdrop(DependencyObject obj, bool value) =>
        obj.SetValue(FollowBackdropProperty, value);

    /// <summary>
    /// Registers a ComboBox with the helper, attaching opening lifecycle events
    /// and immediately applying the active backdrop theme to its resources.
    /// </summary>
    public static void RegisterComboBox(ComboBox comboBox)
    {
        if (comboBox == null) return;
        bool added = TryTrackControl(_activeComboBoxes, comboBox);

        if (added)
        {
            comboBox.DropDownOpened -= OnComboBoxDropDownOpened;
            comboBox.DropDownOpened += OnComboBoxDropDownOpened;

            comboBox.DropDownClosed -= OnComboBoxDropDownClosed;
            comboBox.DropDownClosed += OnComboBoxDropDownClosed;

            comboBox.SizeChanged -= OnComboBoxSizeChanged;
            comboBox.SizeChanged += OnComboBoxSizeChanged;

            comboBox.Loaded -= OnComboBoxLoaded;
            comboBox.Loaded += OnComboBoxLoaded;
        }

        ApplyBackdropThemeToComboBox(comboBox);
    }

    /// <summary>
    /// Registers an AutoSuggestBox so its suggestion dropdown popup dynamically follows the active backdrop theme.
    /// </summary>
    public static void RegisterAutoSuggestBox(AutoSuggestBox autoSuggestBox)
    {
        if (autoSuggestBox == null) return;
        bool added = TryTrackControl(_activeAutoSuggestBoxes, autoSuggestBox);

        if (added)
        {
            autoSuggestBox.Loaded -= OnAutoSuggestBoxLoaded;
            autoSuggestBox.Loaded += OnAutoSuggestBoxLoaded;

            autoSuggestBox.GotFocus -= OnAutoSuggestBoxGotFocus;
            autoSuggestBox.GotFocus += OnAutoSuggestBoxGotFocus;

            autoSuggestBox.TextChanged -= OnAutoSuggestBoxTextChanged;
            autoSuggestBox.TextChanged += OnAutoSuggestBoxTextChanged;
        }

        ApplyBackdropThemeToAutoSuggestBox(autoSuggestBox);
    }

    /// <summary>
    /// Refreshes all ComboBoxes, AutoSuggestBoxes, and open popups across the application to reflect the active backdrop.
    /// </summary>
    public static void RefreshAllComboBoxes()
    {
        // 1. Walk main window content to register/update all ComboBoxes & AutoSuggestBoxes in visual tree
        if (App.MainWindowContent != null)
        {
            ApplyBackdropToVisualTree(App.MainWindowContent);
        }

        // 2. Also walk active page content if hosted in ContentFrame
        if (App.MainWindowInstance?.ContentFrame?.Content is DependencyObject activePage)
        {
            ApplyBackdropToVisualTree(activePage);
        }

        // 3. Update all registered active controls
        List<ComboBox> comboSnapshot = new();
        List<AutoSuggestBox> suggestSnapshot = new();
        lock (_comboBoxLock)
        {
            _activeComboBoxes.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in _activeComboBoxes)
            {
                if (wr.TryGetTarget(out var cb)) comboSnapshot.Add(cb);
            }

            _activeAutoSuggestBoxes.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var wr in _activeAutoSuggestBoxes)
            {
                if (wr.TryGetTarget(out var asb)) suggestSnapshot.Add(asb);
            }
        }

        foreach (var cb in comboSnapshot)
        {
            try { ApplyBackdropThemeToComboBox(cb); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        foreach (var asb in suggestSnapshot)
        {
            try { ApplyBackdropThemeToAutoSuggestBox(asb); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        // 4. Directly update any currently open popups across the window
        try
        {
            var xamlRoot = App.MainWindowContent?.XamlRoot;
            if (xamlRoot != null)
            {
                var (_, theme, bgBrush, borderBrush) = ResolveActivePopupTheme();

                var openPopups = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xamlRoot);
                foreach (var p in openPopups)
                {
                    ThemeHelper.ApplySystemBackdropToPopup(p);
                    if (p.Child != null)
                    {
                        var borders = FindAllBordersRecursively(p.Child);
                        foreach (var b in borders)
                        {
                            if (IsComboBoxPopupBorder(b))
                            {
                                ApplyThemeToBorder(b, bgBrush, borderBrush, theme);
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Recursively walks a visual tree to register all ComboBox and AutoSuggestBox controls with active backdrop styling.
    /// </summary>
    public static void ApplyBackdropToVisualTree(DependencyObject? root)
    {
        if (root == null) return;
        try
        {
            if (root is ComboBox cb)
            {
                SetFollowBackdrop(cb, true);
                RegisterComboBox(cb);
                ApplyBackdropThemeToComboBox(cb);
            }
            else if (root is AutoSuggestBox asb)
            {
                RegisterAutoSuggestBox(asb);
                ApplyBackdropThemeToAutoSuggestBox(asb);
            }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                ApplyBackdropToVisualTree(child);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void OnFollowBackdropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ComboBox comboBox && (bool)e.NewValue)
        {
            RegisterComboBox(comboBox);
        }
    }

    private static void OnComboBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox cb)
        {
            RegisterComboBox(cb);
            if (!cb.IsDropDownOpen && cb.ActualWidth > 0)
            {
                _closedWidths.AddOrUpdate(cb, new BoxedDouble(cb.ActualWidth));
            }
            TryHookPopupOpened(cb);
            ApplyBackdropThemeToComboBox(cb);
        }
    }

    private static void OnComboBoxSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is ComboBox cb && !cb.IsDropDownOpen && cb.ActualWidth > 0)
        {
            _closedWidths.AddOrUpdate(cb, new BoxedDouble(cb.ActualWidth));
        }
    }

    private static void LockComboBoxWidthWhileOpen(ComboBox cb)
    {
        // Auto-sized ComboBoxes collapse to MinWidth in WinUI 3 once their selected item moves into the popup;
        // pin MinWidth to the measured closed width while open so neither the row nor parent layout shifts.
        if (!double.IsNaN(cb.Width) || cb.HorizontalAlignment == HorizontalAlignment.Stretch)
        {
            return;
        }

        double targetWidth = _closedWidths.TryGetValue(cb, out var cached) && cached.Value > 0
            ? cached.Value
            : cb.ActualWidth;
        if (targetWidth <= 0)
        {
            return;
        }

        if (!_savedMinWidths.TryGetValue(cb, out _))
        {
            _savedMinWidths.AddOrUpdate(cb, new BoxedDouble(cb.MinWidth));
        }
        double lockedMinWidth = Math.Max(cb.MinWidth, targetWidth);
        if (!double.IsNaN(cb.MaxWidth) && !double.IsInfinity(cb.MaxWidth))
        {
            lockedMinWidth = Math.Min(lockedMinWidth, cb.MaxWidth);
        }
        if (cb.MinWidth < lockedMinWidth)
        {
            cb.MinWidth = lockedMinWidth;
        }
    }

    private static void RestoreComboBoxWidthOnClose(ComboBox cb)
    {
        if (_savedMinWidths.TryGetValue(cb, out var saved))
        {
            _savedMinWidths.Remove(cb);
            cb.MinWidth = saved.Value;
        }
    }

    private static void OnAutoSuggestBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox asb)
        {
            RegisterAutoSuggestBox(asb);
            TryHookPopupOpened(asb);
            ApplyBackdropThemeToAutoSuggestBox(asb);
        }
    }

    private static void OnAutoSuggestBoxGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is AutoSuggestBox asb)
        {
            ScheduleAutoSuggestPopupPass(asb);
        }
    }

    private static void OnAutoSuggestBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ScheduleAutoSuggestPopupPass(sender);
    }

    private static void ScheduleAutoSuggestPopupPass(AutoSuggestBox asb)
    {
        TryHookPopupOpened(asb);
        ApplyBackdropThemeToAutoSuggestBox(asb);
        asb.DispatcherQueue?.TryEnqueue(() =>
        {
            try
            {
                TryHookPopupOpened(asb);
                ApplyBackdropThemeToAutoSuggestBox(asb);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    /// <summary>
    /// Hooks template Popup Opened events so we can theme dropdowns the instant they materialize.
    /// </summary>
    private static void TryHookPopupOpened(DependencyObject control)
    {
        try
        {
            var popups = FindAllVisualChildren<Popup>(control);
            foreach (var popup in popups)
            {
                ThemeHelper.ApplySystemBackdropToPopup(popup);
                popup.Opened -= OnPopupOpened;
                popup.Opened += OnPopupOpened;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void OnPopupOpened(object? sender, object e)
    {
        if (sender is Popup popup)
        {
            if (AppServices.Settings.Current.BackdropType == Models.AppThemeBackdrop.Lumen &&
                App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
            {
                Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
            }
            ThemeHelper.ApplySystemBackdropToPopup(popup);
            ApplyThemeToPopupChild(popup);
            popup.DispatcherQueue?.TryEnqueue(() =>
            {
                try
                {
                    ThemeHelper.ApplySystemBackdropToPopup(popup);
                    ApplyThemeToPopupChild(popup);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        }
    }

    private static void OnComboBoxDropDownOpened(object? sender, object e)
    {
        if (sender is ComboBox cb)
        {
            LockComboBoxWidthWhileOpen(cb);
            if (AppServices.Settings.Current.BackdropType == Models.AppThemeBackdrop.Lumen &&
                App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
            {
                Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
            }
            TryHookPopupOpened(cb);

            // Immediate pass
            ApplyBackdropThemeToComboBox(cb);

            // Deferred pass 1: Enqueue on dispatcher so it runs after WinUI 3 creates the popup island
            cb.DispatcherQueue?.TryEnqueue(() =>
            {
                try
                {
                    TryHookPopupOpened(cb);
                    ApplyBackdropThemeToComboBox(cb);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });

            // Deferred pass 2: Low-priority queue to run after layout animations and storyboard initialization
            cb.DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    TryHookPopupOpened(cb);
                    ApplyBackdropThemeToComboBox(cb);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        }
    }

    private static void OnComboBoxDropDownClosed(object? sender, object e)
    {
        if (sender is ComboBox cb)
        {
            RestoreComboBoxWidthOnClose(cb);
        }
    }

    /// <summary>
    /// Applies backdrop-specific theming to a ComboBox by setting its lightweight styling resources
    /// and styling any realized popup borders.
    /// </summary>
    public static void ApplyBackdropThemeToComboBox(ComboBox comboBox)
    {
        if (comboBox == null) return;
        try
        {
            var (_, theme, bgBrush, borderBrush) = ResolveActivePopupTheme();
            bool isHighContrast = Services.Display.LumenVideoFrameService.IsHighContrastActive ||
                                  AppServices.Settings?.Current?.HighContrastMode == true;
            bool inProviderTinted = TryResolveProviderTintedPalette(comboBox, out _, out var provBg, out var provBorder, out _, out _) && !isHighContrast;
            if (inProviderTinted)
            {
                theme = ElementTheme.Dark;
                bgBrush = provBg;
                borderBrush = provBorder;
            }

            // Inject Brush instances (not value-type structs) so frame-0 SplitOpenThemeAnimation already sees
            // the active backdrop surface/border before realized PopupBorder styling runs.
            // Do NOT inject boxed structs (Thickness, CornerRadius) into comboBox.Resources, as C#/WinRT
            // boxes them into IReference<T>, which causes native WinUI 3 ThemeResource lookups to fail
            // with E_INVALIDARG (0x80070057) when the ComboBox template inflates.
            comboBox.Resources["ComboBoxDropDownBackground"] = bgBrush;
            comboBox.Resources["ComboBoxDropDownBorderBrush"] = borderBrush;

            bool isFullscreenCombo = false;
            bool isLumenCombo = !inProviderTinted && ThemeChromePolicy.ShouldStyleComboBoxWithLumen(comboBox, out isFullscreenCombo);
            LumenAppTextStyler.ApplyLumenControlChrome(comboBox, isLumenCombo, isFullscreenCombo);

            // Direct style any currently open or realized popup borders on the Border control directly.
            StyleAllPopupBordersForControl(comboBox, comboBox.XamlRoot, bgBrush, borderBrush, theme);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ComboBoxHelper.ApplyBackdropThemeToComboBox] Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Applies backdrop-specific theming to an AutoSuggestBox's suggestion dropdown popup.
    /// </summary>
    public static void ApplyBackdropThemeToAutoSuggestBox(AutoSuggestBox autoSuggestBox)
    {
        if (autoSuggestBox == null) return;
        try
        {
            var (_, theme, bgBrush, borderBrush) = ResolveActivePopupTheme();
            autoSuggestBox.Resources["AutoSuggestBoxSuggestionsListBackground"] = bgBrush;
            autoSuggestBox.Resources["AutoSuggestBoxSuggestionsListBorderBrush"] = borderBrush;
            StyleAllPopupBordersForControl(autoSuggestBox, autoSuggestBox.XamlRoot, bgBrush, borderBrush, theme);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ComboBoxHelper.ApplyBackdropThemeToAutoSuggestBox] Error: {ex.Message}");
        }
    }

    /// <summary>
    /// Locates and themes all PopupBorder / SuggestionsContainer elements associated with a control.
    /// </summary>
    private static void StyleAllPopupBordersForControl(DependencyObject control, XamlRoot? controlXamlRoot, Brush bgBrush, Brush borderBrush, ElementTheme theme)
    {
        var anchor = control as FrameworkElement;
        // Strategy 1: Check open popups for this XamlRoot
        var xamlRoot = controlXamlRoot ?? App.MainWindowContent?.XamlRoot;
        if (xamlRoot != null)
        {
            try
            {
                var openPopups = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xamlRoot);
                foreach (var p in openPopups)
                {
                    if (p.Child != null)
                    {
                        var borders = FindAllBordersRecursively(p.Child);
                        bool matchedAny = false;
                        foreach (var b in borders)
                        {
                            if (IsComboBoxPopupBorder(b))
                            {
                                matchedAny = true;
                                ApplyThemeToBorder(b, bgBrush, borderBrush, theme, anchor);
                            }
                        }
                        if (matchedAny)
                        {
                            ThemeHelper.ApplySystemBackdropToPopup(p);
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        // Strategy 2: Control visual tree
        try
        {
            var borders = FindAllBordersRecursively(control);
            foreach (var b in borders)
            {
                if (IsComboBoxPopupBorder(b))
                {
                    ApplyThemeToBorder(b, bgBrush, borderBrush, theme, anchor);
                }
            }

            // Strategy 3: Template Popups
            var popups = FindAllVisualChildren<Popup>(control);
            foreach (var popup in popups)
            {
                ThemeHelper.ApplySystemBackdropToPopup(popup);
                popup.Opened -= OnPopupOpened;
                popup.Opened += OnPopupOpened;

                if (popup.Child != null)
                {
                    var popupBorders = FindAllBordersRecursively(popup.Child);
                    foreach (var b in popupBorders)
                    {
                        if (IsComboBoxPopupBorder(b))
                        {
                            ApplyThemeToBorder(b, bgBrush, borderBrush, theme, anchor);
                        }
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    /// <summary>
    /// Applies theming directly to a Popup's child element.
    /// </summary>
    private static void ApplyThemeToPopupChild(Popup popup)
    {
        ThemeHelper.ApplySystemBackdropToPopup(popup);
        var backdrop = AppServices.Settings.Current.BackdropType;
        var theme = ThemeHelper.IsFullscreenPresentationActive ? ElementTheme.Dark : ThemeHelper.GetEffectiveElementTheme();
        var bgBrush = ThemeHelper.GetComboBoxDropDownBackground(backdrop, theme);
        var borderBrush = ThemeHelper.GetComboBoxDropDownBorderBrush(backdrop, theme);
        var anchor = FindPopupAnchorControl(popup);
        bool isHighContrast = Services.Display.LumenVideoFrameService.IsHighContrastActive ||
                              AppServices.Settings?.Current?.HighContrastMode == true;
        if (!isHighContrast && anchor != null &&
            TryResolveProviderTintedPalette(anchor, out _, out var pBg, out var pBorder, out _, out _))
        {
            theme = ElementTheme.Dark;
            bgBrush = pBg;
            borderBrush = pBorder;
        }

        if (popup.Child != null)
        {
            var borders = FindAllBordersRecursively(popup.Child);
            foreach (var b in borders)
            {
                if (IsComboBoxPopupBorder(b))
                {
                    ApplyThemeToBorder(b, bgBrush, borderBrush, theme, anchor);
                }
            }
        }
    }

    private static FrameworkElement? FindPopupAnchorControl(Popup popup)
    {
        DependencyObject? cur = popup;
        while (cur != null)
        {
            if (cur is ComboBox cb) return cb;
            if (cur is AutoSuggestBox asb) return asb;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static void OnPopupBorderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Border border && border.IsLoaded && border.ActualWidth > 1 && border.ActualHeight > 1)
        {
            _popupAnchorMap.TryGetValue(border, out var anchorRef);
            FrameworkElement? anchor = anchorRef != null && anchorRef.TryGetTarget(out var a) ? a : null;
            var (_, theme, bgBrush, borderBrush) = ResolveActivePopupTheme();
            ApplyThemeToBorder(border, bgBrush, borderBrush, theme, anchor);
        }
    }

    /// <summary>
    /// Determines if a Border is a ComboBox dropdown popup border.
    /// </summary>
    private static bool IsComboBoxPopupBorder(Border border)
    {
        // Never theme borders that are inside a FlyoutPresenter or MenuFlyoutPresenter
        DependencyObject? parent = border;
        while (parent != null)
        {
            if (parent is FlyoutPresenter || parent is MenuFlyoutPresenter) return false;
            parent = VisualTreeHelper.GetParent(parent);
        }

        if (border.Name == "PopupBorder" || border.Name == "SuggestionsContainer") return true;
        return false;
    }

    /// <summary>
    /// Recursively collects all Border elements under a DependencyObject.
    /// </summary>
    private static List<Border> FindAllBordersRecursively(DependencyObject parent)
    {
        var list = new List<Border>();
        if (parent == null) return list;
        if (parent is Border directBorder) list.Add(directBorder);

        try
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                list.AddRange(FindAllBordersRecursively(child));
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return list;
    }

    /// <summary>
    /// Recursively collects all visual descendants of type T.
    /// </summary>
    private static List<T> FindAllVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        var list = new List<T>();
        if (parent == null) return list;

        try
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) list.Add(typedChild);
                list.AddRange(FindAllVisualChildren<T>(child));
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return list;
    }

    /// <summary>
    /// Applies the backdrop-themed background, border, corner radius, and elevation shadow to a Border element.
    /// </summary>
    private static void ApplyThemeToBorder(Border border, Brush bgBrush, Brush borderBrush, ElementTheme theme, FrameworkElement? anchor = null)
    {
        var backdrop = AppServices.Settings.Current.BackdropType;
        bool isFullscreen = ThemeHelper.IsFullscreenPresentationActive;
        bool enableLumen = isFullscreen
            ? Services.Display.LumenVideoFrameService.EffectiveFullscreenScheme != Models.FullscreenControlsScheme.Transparent
            : backdrop == Models.AppThemeBackdrop.Lumen;

        if (anchor != null)
        {
            _popupAnchorMap.AddOrUpdate(border, new WeakReference<FrameworkElement>(anchor));
        }
        else if (_popupAnchorMap.TryGetValue(border, out var mappedAnchorRef) && mappedAnchorRef.TryGetTarget(out var mappedAnchor))
        {
            anchor = mappedAnchor;
        }

        bool isHighContrast = Services.Display.LumenVideoFrameService.IsHighContrastActive ||
                              AppServices.Settings?.Current?.HighContrastMode == true;
        bool inProviderTinted = TryResolveProviderTintedPalette(anchor, out var provTint, out var provBg, out var provBorder, out var provHover, out var provSelected) && !isHighContrast;
        Windows.UI.Color lumenTintColor = inProviderTinted ? provTint : Microsoft.UI.Colors.Transparent;
        ElementTheme effectiveTheme = inProviderTinted ? ElementTheme.Dark : theme;
        Brush effectiveBgBrush = inProviderTinted ? provBg : bgBrush;
        Brush effectiveBorderBrush = inProviderTinted ? provBorder : borderBrush;
        bool forceDarkSmokedGlass = false;
        double readabilityLift = 0.0;
        double minBlurDip = 0.0;

        if (!isFullscreen && backdrop == Models.AppThemeBackdrop.Lumen)
        {
            border.SizeChanged -= OnPopupBorderSizeChanged;
            border.SizeChanged += OnPopupBorderSizeChanged;

            if (App.MainWindowInstance is { IsVideoPlaybackActive: false } mainWindow &&
                !Services.Display.LumenVideoFrameService.IsHighContrastActive)
            {
                Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mainWindow.LumenCaptureHost);
            }

            if (inProviderTinted)
            {
                effectiveTheme = ElementTheme.Dark;
                effectiveBgBrush = provBg;
                effectiveBorderBrush = provBorder;
            }
            else
            {
                ThemeHelper.ResolveWindowedLumenPopupState(
                    border,
                    anchor,
                    out effectiveTheme,
                    out forceDarkSmokedGlass,
                    out readabilityLift,
                    out minBlurDip);
                effectiveBgBrush = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                    effectiveTheme == ElementTheme.Light,
                    forceDarkSmokedGlass || (effectiveTheme == ElementTheme.Dark && readabilityLift > 0.01));
                effectiveBorderBrush = ThemeHelper.GetComboBoxDropDownBorderBrush(backdrop, effectiveTheme);
            }
        }
        else
        {
            border.SizeChanged -= OnPopupBorderSizeChanged;
        }

        if (border.RequestedTheme != effectiveTheme)
        {
            border.RequestedTheme = effectiveTheme;
        }
        if (!ReferenceEquals(border.Background, effectiveBgBrush))
        {
            border.Background = effectiveBgBrush;
        }
        if (!ReferenceEquals(border.BorderBrush, effectiveBorderBrush))
        {
            border.BorderBrush = effectiveBorderBrush;
        }
        border.BorderThickness = isFullscreen
            ? ThemeHelper.GetFullscreenControlsBorderThickness()
            : (backdrop == Models.AppThemeBackdrop.Lumen ? ThemeHelper.GetLumenBorderThickness() : new Thickness(1));
        border.CornerRadius = new CornerRadius(8);

        if (!isFullscreen && backdrop == Models.AppThemeBackdrop.Lumen)
        {
            try
            {
                foreach (var cbItem in FindAllVisualChildren<ComboBoxItem>(border))
                {
                    if (cbItem.ActualTheme != effectiveTheme || cbItem.RequestedTheme != effectiveTheme)
                    {
                        cbItem.RequestedTheme = effectiveTheme;
                    }
                    if (inProviderTinted)
                    {
                        cbItem.Foreground = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemForeground"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemForegroundPointerOver"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemForegroundSelected"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemForegroundSelectedPointerOver"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemForegroundPressed"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemPillFillBrush"] = TwitchItemWhiteFg;
                        cbItem.Resources["ComboBoxItemBackgroundPointerOver"] = provHover;
                        cbItem.Resources["ComboBoxItemBackgroundSelected"] = provSelected;
                        cbItem.Resources["ComboBoxItemBackgroundSelectedPointerOver"] = provSelected;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        StyleComboBoxPopupItems(border, isFullscreen && ThemeHelper.IsFullscreenLumenActive);
        if (enableLumen && !inProviderTinted)
        {
            LumenAppTextStyler.ApplyOrRestore(border, enable: true);
        }
        else
        {
            LumenAppTextStyler.ApplyOrRestore(border, enable: false);
        }

        try
        {
            UpdateComboBoxPopupLumenHost(border, enableLumen, forceDarkSmokedGlass, readabilityLift, minBlurDip, lumenTintColor, inProviderTinted ? provBg : null);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            var sv = FindVisualChild<ScrollViewer>(border);
            if (sv != null)
            {
                sv.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            if (isFullscreen || backdrop != Models.AppThemeBackdrop.Lumen)
            {
                border.Shadow ??= new ThemeShadow();
                border.Translation = new System.Numerics.Vector3(0, 0, 16);
            }
            else
            {
                border.Shadow = null;
                border.Translation = System.Numerics.Vector3.Zero;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void UpdateComboBoxPopupLumenHost(Border popupBorder, bool enable, bool forceDarkSmokedGlass = false, double readabilityLift = 0.0, double minBlurDip = 0.0, Windows.UI.Color lumenTintColor = default, Brush? providerDropDownBg = null)
    {
        if (popupBorder.Child is Grid existingGrid && existingGrid.Tag as string == "ComboBoxLumenGrid")
        {
            if (existingGrid.Children.Count > 0 &&
                existingGrid.Children[0] is Border existingHost &&
                existingHost.Child is Controls.LumenRefractionLens existingLens)
            {
                if (enable && AppServices.Settings.Current.BackdropType == Models.AppThemeBackdrop.Lumen &&
                    App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
                {
                    Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
                }
                LumenVariant comboVariant = (ThemeHelper.IsFullscreenPresentationActive &&
                    Services.Display.LumenVideoFrameService.EffectiveFullscreenScheme == Models.FullscreenControlsScheme.Acrylic)
                    ? LumenVariant.Acrylic
                    : LumenVariant.Clear;
                bool existingFsLumen = ThemeHelper.IsFullscreenLumenActive;
                double existingOuterRadius = existingFsLumen ? ThemeHelper.FullscreenLumenMenuCornerRadius : 8.0;
                double existingBorderInset = existingFsLumen
                    ? ThemeHelper.GetFullscreenControlsBorderThickness().Left
                    : ThemeHelper.GetLumenBorderThickness().Left;
                double comboInnerRadius = LumenGeometry.ComputeConcentricRadius(existingOuterRadius, existingBorderInset);
                popupBorder.CornerRadius = new CornerRadius(existingOuterRadius);
                existingGrid.CornerRadius = new CornerRadius(comboInnerRadius);
                existingHost.CornerRadius = new CornerRadius(comboInnerRadius);
                existingLens.LensCornerRadius = comboInnerRadius;
                existingLens.Variant = comboVariant;
                existingLens.RefractionScale = comboVariant == LumenVariant.Acrylic ? 0.0 : 1.0;
                existingLens.MaterializeOnActivate = comboVariant != LumenVariant.Acrylic && !ThemeHelper.IsFullscreenPresentationActive;
                existingLens.ForceDarkSmokedGlass = false;
                existingLens.ReadabilityLift = 0.0;
                existingLens.MinimumBlurRadiusDip = 0.0;
                existingLens.SemanticTintColor = lumenTintColor;
                existingHost.Visibility = enable ? Visibility.Visible : Visibility.Collapsed;
                existingLens.SetActive(enable);
                if (existingGrid.Children.Count > 1 && existingGrid.Children[1] is Border existingClip)
                {
                    existingClip.CornerRadius = new CornerRadius(comboInnerRadius);
                    existingClip.Padding = existingFsLumen ? new Thickness(6, 4, 6, 4) : new Thickness(0);
                    existingClip.Background = providerDropDownBg
                        ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                }
                StyleComboBoxPopupItems(popupBorder, existingFsLumen);
            }
            return;
        }

        if (!enable || popupBorder.Child == null)
        {
            return;
        }

        if (AppServices.Settings.Current.BackdropType == Models.AppThemeBackdrop.Lumen &&
            App.MainWindowInstance is { IsVideoPlaybackActive: false } mainWin)
        {
            Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mainWin.LumenCaptureHost);
        }

        var originalContent = popupBorder.Child;
        popupBorder.Child = null;

        bool isFsComboLumen = ThemeHelper.IsFullscreenLumenActive;
        double comboOuterRadius = isFsComboLumen ? ThemeHelper.FullscreenLumenMenuCornerRadius : 8.0;
        double comboBorderInset = isFsComboLumen
            ? ThemeHelper.GetFullscreenControlsBorderThickness().Left
            : ThemeHelper.GetLumenBorderThickness().Left;
        double concentricRadius = LumenGeometry.ComputeConcentricRadius(comboOuterRadius, comboBorderInset);
        popupBorder.CornerRadius = new CornerRadius(comboOuterRadius);
        LumenVariant initialComboVariant = (ThemeHelper.IsFullscreenPresentationActive &&
            Services.Display.LumenVideoFrameService.EffectiveFullscreenScheme == Models.FullscreenControlsScheme.Acrylic)
            ? LumenVariant.Acrylic
            : LumenVariant.Clear;
        var lens = new Controls.LumenRefractionLens
        {
            AutoActivateFullscreen = true,
            MaterializeOnActivate = initialComboVariant != LumenVariant.Acrylic && !ThemeHelper.IsFullscreenPresentationActive,
            Variant = initialComboVariant,
            LensCornerRadius = concentricRadius,
            BlurScale = 1.0,
            RefractionScale = initialComboVariant == LumenVariant.Acrylic ? 0.0 : 1.0,
            ForceDarkSmokedGlass = false,
            ReadabilityLift = 0.0,
            MinimumBlurRadiusDip = 0.0,
            SemanticTintColor = lumenTintColor
        };
        var glassHost = new Border
        {
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(concentricRadius),
            Child = lens
        };
        var contentClip = new Border
        {
            CornerRadius = new CornerRadius(concentricRadius),
            Padding = isFsComboLumen ? new Thickness(6, 4, 6, 4) : new Thickness(0),
            Background = providerDropDownBg
                ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = originalContent
        };
        var wrapperGrid = new Grid
        {
            Tag = "ComboBoxLumenGrid",
            CornerRadius = new CornerRadius(concentricRadius)
        };
        wrapperGrid.Children.Add(glassHost);
        wrapperGrid.Children.Add(contentClip);
        popupBorder.Child = wrapperGrid;
        lens.SetActive(true);
        StyleComboBoxPopupItems(popupBorder, isFsComboLumen);
    }

    private static SolidColorBrush? s_fsComboItemHoverBg;
    private static SolidColorBrush? s_fsComboItemSelectedBg;
    private static SolidColorBrush? s_fsComboItemSelectedHoverBg;
    private static SolidColorBrush? s_fsComboItemTransparent;

    private static void StyleComboBoxPopupItems(Border popupBorder, bool isFullscreenLumen)
    {
        try
        {
            var items = FindAllVisualChildren<ComboBoxItem>(popupBorder);
            if (items.Count == 0) return;

            var transparent = s_fsComboItemTransparent ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var hoverBg = s_fsComboItemHoverBg ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(46, 255, 255, 255));
            var selectedBg = s_fsComboItemSelectedBg ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(34, 255, 255, 255));
            var selectedHoverBg = s_fsComboItemSelectedHoverBg ??= new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(56, 255, 255, 255));
            var concentricPill = new CornerRadius(13.0);

            foreach (var cbItem in items)
            {
                if (isFullscreenLumen)
                {
                    cbItem.CornerRadius = concentricPill;
                    cbItem.Padding = new Thickness(14, 6, 14, 6);
                    cbItem.Margin = new Thickness(0, 1, 0, 1);
                    cbItem.Resources["ComboBoxItemBackgroundPointerOver"] = hoverBg;
                    cbItem.Resources["ComboBoxItemBackgroundPressed"] = selectedHoverBg;
                    cbItem.Resources["ComboBoxItemBackgroundSelected"] = selectedBg;
                    cbItem.Resources["ComboBoxItemBackgroundSelectedUnfocused"] = selectedBg;
                    cbItem.Resources["ComboBoxItemBackgroundSelectedPointerOver"] = selectedHoverBg;
                    cbItem.Resources["ComboBoxItemBackgroundSelectedPressed"] = selectedHoverBg;
                    cbItem.Resources["ComboBoxItemPillFillBrush"] = transparent;
                    if (FindVisualChild<Border>(cbItem) is { } rootBorder &&
                        string.Equals(rootBorder.Name, "LayoutRoot", StringComparison.Ordinal))
                    {
                        rootBorder.CornerRadius = concentricPill;
                    }
                    // Hide default left vertical pill indicator that crowds curved stadium-oval corners.
                    foreach (var rect in FindAllVisualChildren<Microsoft.UI.Xaml.Shapes.Rectangle>(cbItem))
                    {
                        if (string.Equals(rect.Name, "Pill", StringComparison.Ordinal))
                        {
                            rect.Visibility = Visibility.Collapsed;
                        }
                    }
                }
                else
                {
                    cbItem.ClearValue(Control.CornerRadiusProperty);
                    cbItem.ClearValue(Control.PaddingProperty);
                    cbItem.ClearValue(FrameworkElement.MarginProperty);
                    cbItem.Resources.Remove("ComboBoxItemBackgroundPointerOver");
                    cbItem.Resources.Remove("ComboBoxItemBackgroundPressed");
                    cbItem.Resources.Remove("ComboBoxItemBackgroundSelected");
                    cbItem.Resources.Remove("ComboBoxItemBackgroundSelectedUnfocused");
                    cbItem.Resources.Remove("ComboBoxItemBackgroundSelectedPointerOver");
                    cbItem.Resources.Remove("ComboBoxItemBackgroundSelectedPressed");
                    cbItem.Resources.Remove("ComboBoxItemPillFillBrush");
                    foreach (var rect in FindAllVisualChildren<Microsoft.UI.Xaml.Shapes.Rectangle>(cbItem))
                    {
                        if (string.Equals(rect.Name, "Pill", StringComparison.Ordinal))
                        {
                            rect.Visibility = Visibility.Visible;
                        }
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null) return null;
        try
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild) return typedChild;
                var desc = FindVisualChild<T>(child);
                if (desc != null) return desc;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }
}
