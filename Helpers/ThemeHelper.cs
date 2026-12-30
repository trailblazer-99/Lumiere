using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System.Power;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LumiereMediaPlayer.Helpers;

internal interface ILumenOverlayRefreshable
{
    void RefreshLumenOverlays();
}

public static class ThemeHelper
{
    [ThreadStatic]
    private static bool _isBatchApplyingPreset;

    public readonly record struct AccentPalette(Color Default, Color Light1, Color Light2, Color Light3, Color Dark1, Color Dark2, Color Dark3)
    {
        public static AccentPalette FromBase(Color accent)
        {
            var p = FresnelPaletteGenerator.FromBase(accent);
            return new AccentPalette(p.Default, p.Light1, p.Light2, p.Light3, p.Dark1, p.Dark2, p.Dark3);
        }

        public static implicit operator Services.Theme.AccentPalette(AccentPalette p) =>
            new(p.Default, p.Light1, p.Light2, p.Light3, p.Dark1, p.Dark2, p.Dark3);

        public static implicit operator AccentPalette(Services.Theme.AccentPalette p) =>
            new(p.Default, p.Light1, p.Light2, p.Light3, p.Dark1, p.Dark2, p.Dark3);
    }

    static ThemeHelper()
    {
        FullscreenPopupTracker.RegisterPendingShiftClearCallback(() =>
        {
            _pendingPopupShifts.Clear();
            _pendingSizeHookPresenters.Clear();
        });
    }

    private static Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> _cachedParentMap => FullscreenPopupTracker.CachedParentMap;
    private static HashSet<MenuFlyoutPresenter> _settledSubMenuPresenters => FullscreenPopupTracker.SettledSubMenuPresenters;
    private static Dictionary<MenuFlyoutPresenter, Rect> _settledMenuRects => FullscreenPopupTracker.SettledMenuRects;
    private static HashSet<Control> _styledFullscreenPresenters => FullscreenPopupTracker.StyledFullscreenPresenters;
    private static Dictionary<Popup, int> _popupShiftCounts => FullscreenPopupTracker.PopupShiftCounts;
    private static HashSet<Popup> _openPopups => FullscreenPopupTracker.OpenPopups;
    private static bool _isProcessingPopups
    {
        get => FullscreenPopupTracker.IsProcessingPopups;
        set => FullscreenPopupTracker.IsProcessingPopups = value;
    }

    private static Brush? _cachedFullscreenBgBrush;
    private static int _cachedFullscreenTranslucency = -1;
    private static readonly Dictionary<int, Brush> _cachedTranslucencyBrushes = new Dictionary<int, Brush>();
    private static readonly object _translucencyLock = new object();

    private static SolidColorBrush? _cachedFullscreenWhiteBrush;
    [ThreadStatic]
    private static SolidColorBrush? _cachedTransparentOverlayBrush;

    private static readonly ConditionalWeakTable<Control, object> _whiteResourcesApplied = new ConditionalWeakTable<Control, object>();

    private static readonly ConditionalWeakTable<Border, object> _shadowConnectedRoots = new ConditionalWeakTable<Border, object>();

    private static readonly ConditionalWeakTable<Border, object> _shadowLoadHooked = new ConditionalWeakTable<Border, object>();

    private static readonly ConditionalWeakTable<Popup, object> _hookedPopups = new();
    private static readonly object _hookedPopupMarker = new();

    public static bool IsBatterySaverActive => SystemAccentProvider.IsBatterySaverActive;

    public static bool IsAnimationEnabled
    {
        get
        {
            try
            {
                SettingsService settings = AppServices.Settings;
                if (settings != null && settings.Current?.ReduceMotion == true)
                {
                    return false;
                }
                // Delegated to SystemAccentProvider.IsAnimationEnabled (checking AnimationsEnabled)
                return SystemAccentProvider.IsAnimationEnabled;
            }
            catch
            {
                return true;
            }
        }
    }

    public static Microsoft.UI.Xaml.Media.Animation.NavigationTransitionInfo GetDetailNavigationTransition()
        => IsAnimationEnabled
            ? new Microsoft.UI.Xaml.Media.Animation.DrillInNavigationTransitionInfo()
            : new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo();

    public static Microsoft.UI.Xaml.Media.Animation.NavigationTransitionInfo GetEntranceNavigationTransition()
        => IsAnimationEnabled
            ? new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo()
            : new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo();

    private static Color White => Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);

    private static Color Black => Color.FromArgb(byte.MaxValue, 0, 0, 0);

    private static Color Gray => Color.FromArgb(byte.MaxValue, 128, 128, 128);

    private static Color Transparent => Color.FromArgb(0, 0, 0, 0);

    private static volatile bool _cachedFullscreenPresentationActive;

    internal static bool RefreshFullscreenPresentationActiveCache() => IsFullscreenPresentationActive;

    public static bool IsFullscreenPresentationActive
    {
        get
        {
            // Worker and Media Foundation threads must never dereference STA WinRT window or control proxies.
            if (!App.IsOnMainUiThread)
            {
                return _cachedFullscreenPresentationActive;
            }

            var dispatcher = App.MainDispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                return _cachedFullscreenPresentationActive;
            }

            MainWindow? mainWindowInstance = App.MainWindowInstance;
            if ((object)mainWindowInstance == null)
            {
                _cachedFullscreenPresentationActive = false;
                return false;
            }

            try
            {
                bool active = mainWindowInstance.IsFullscreenVideoActive
                    || mainWindowInstance.TransportBarElement?.IsFullscreenPresentation == true;
                _cachedFullscreenPresentationActive = active;
                return active;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException)
            {
                return _cachedFullscreenPresentationActive;
            }
        }
    }

    public static event Action? BatterySaverStatusChanged
    {
        add => SystemAccentProvider.BatterySaverStatusChanged += value;
        remove => SystemAccentProvider.BatterySaverStatusChanged -= value;
    }

    public static void InitializeOsListeners()
    {
        SystemAccentProvider.InitializeOsListeners(OnSystemColorValuesChanged);
        SystemAccentProvider.TransparencyEffectsChanged -= OnTransparencyEffectsChanged;
        SystemAccentProvider.TransparencyEffectsChanged += OnTransparencyEffectsChanged;
    }

    private static void OnTransparencyEffectsChanged()
    {
        (App.MainWindowInstance?.DispatcherQueue ?? App.MainWindowContent?.DispatcherQueue)?.TryEnqueue(() =>
        {
            try
            {
                AppSettings? appSettings = AppServices.Settings?.Current;
                if (appSettings != null && appSettings.BackdropType == AppThemeBackdrop.Lumen)
                {
                    App.MainWindowInstance?.ApplyBackdrop(AppThemeBackdrop.Lumen);
                    App.MainWindowInstance?.TransportBarElement?.RefreshTheme();
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    public static void InvalidateSystemAccentCache()
    {
        SystemAccentProvider.InvalidateSystemAccentCache();
    }

    private static void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        InvalidateSystemAccentCache();
        (App.MainWindowInstance?.DispatcherQueue ?? App.MainWindowContent?.DispatcherQueue)?.TryEnqueue(() =>
        {
            try
            {
                InvalidateSystemAccentCache();
                AppSettings appSettings = AppServices.Settings?.Current;
                if (appSettings != null)
                {
                    if (appSettings.AccentColor == AccentColorOption.SystemDefault)
                    {
                        ApplyAccentColor(AccentColorOption.SystemDefault);
                    }
                    if (appSettings.Theme == AppThemeOption.Default)
                    {
                        ElementTheme effectiveElementTheme = GetEffectiveElementTheme();
                        ApplyTheme(AppThemeOption.Default);
                        ApplyBackdropTheme(appSettings.BackdropType, effectiveElementTheme);
                        App.MainWindowInstance?.UpdateTheme();
                        App.MainWindowInstance?.RefreshFlyoutTheming();
                    }
                    AppIconHelper.UpdateAppIcon();
                }
            }
            catch (Exception)
            {
            }
        });
    }

    public static ElementTheme ToElementTheme(AppThemeOption option)
    {
        return option switch
        {
            AppThemeOption.Light => ElementTheme.Light,
            AppThemeOption.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
    }

    internal static bool IsCinematicVideoActive()
    {
        try
        {
            return App.Services != null
                && AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.CinematicAdaptive
                && App.MainWindowInstance?.IsVideoPlaybackActive == true;
        }
        catch
        {
            return false;
        }
    }

    public static ElementTheme GetEffectiveElementTheme()
    {
        if (IsCinematicVideoActive())
        {
            return ElementTheme.Dark;
        }
        try
        {
            if (App.Services != null)
            {
                switch (AppServices.Settings.Current.Theme)
                {
                    case AppThemeOption.Light:
                        return ElementTheme.Light;
                    case AppThemeOption.Dark:
                        return ElementTheme.Dark;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return ResolveIsLight(ElementTheme.Default) ? ElementTheme.Light : ElementTheme.Dark;
    }

    public static void ApplyTheme(FrameworkElement root, AppThemeOption option)
    {
        root.RequestedTheme = option == AppThemeOption.Default ? GetEffectiveElementTheme() : ToElementTheme(option);
        if (_isBatchApplyingPreset)
        {
            return;
        }
        try
        {
            ElementTheme effectiveElementTheme = GetEffectiveElementTheme();
            if (App.Services != null)
            {
                ApplyBackdropTheme(AppServices.Settings.Current.BackdropType, effectiveElementTheme);
                RefreshMicaLiveSurfaces(effectiveElementTheme);
            }
            AppIconHelper.UpdateAppIcon();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ApplyTheme(AppThemeOption option)
    {
        if (App.MainWindowContent != null)
        {
            ApplyTheme(App.MainWindowContent, option);
        }
    }

    public static void ApplyThemePreset(ThemePreset preset)
    {
        if (preset == null)
        {
            return;
        }
        try
        {
            AppSettings appSettings = AppServices.Settings?.Current;
            if (appSettings != null)
            {
                appSettings.Theme = preset.Theme;
                appSettings.BackdropType = preset.BackdropType;
                appSettings.AccentColor = preset.AccentColor;
                if (preset.AccentColor == AccentColorOption.Custom && !string.IsNullOrEmpty(preset.CustomAccentColorHex))
                {
                    appSettings.CustomAccentColorHex = preset.CustomAccentColorHex;
                }
                appSettings.ActiveThemePresetId = preset.Id;
                if (preset.BackdropType == AppThemeBackdrop.BackdropStudio)
                {
                    if (preset.StudioWindowBase.HasValue) appSettings.StudioWindowBase = preset.StudioWindowBase.Value;
                    if (preset.StudioNavRail.HasValue) appSettings.StudioNavRail = preset.StudioNavRail.Value;
                    if (preset.StudioCanvas.HasValue) appSettings.StudioCanvas = preset.StudioCanvas.Value;
                    if (preset.StudioTransportBar.HasValue) appSettings.StudioTransportBar = preset.StudioTransportBar.Value;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        bool previousBatch = _isBatchApplyingPreset;
        _isBatchApplyingPreset = true;
        try
        {
            try
            {
                ApplyTheme(preset.Theme);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try
            {
                if (preset.AccentColor == AccentColorOption.Custom && !string.IsNullOrEmpty(preset.CustomAccentColorHex))
                {
                    try
                    {
                        ApplyAccentColor(ColorHelper.FromHex(preset.CustomAccentColorHex));
                    }
                    catch
                    {
                        ApplyAccentColor(preset.AccentColor);
                    }
                }
                else
                {
                    ApplyAccentColor(preset.AccentColor);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        finally
        {
            _isBatchApplyingPreset = previousBatch;
        }

        if (_isBatchApplyingPreset)
        {
            return;
        }

        // Single coalesced visual pass: backdrop, theme subtree, flyouts, accessibility, and shell icon
        try
        {
            RefreshThemeBindings();
            ElementTheme effectiveTheme = GetEffectiveElementTheme();
            ApplyBackdropTheme(preset.BackdropType, effectiveTheme);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            MainWindow mainWindowInstance = App.MainWindowInstance;
            if ((object)mainWindowInstance != null)
            {
                mainWindowInstance.ApplyBackdrop(preset.BackdropType);
                mainWindowInstance.UpdateTheme();
                mainWindowInstance.RefreshFlyoutTheming();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppIconHelper.UpdateAppIcon();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            AppSettings appSettings2 = AppServices.Settings?.Current;
            if (appSettings2 != null)
            {
                AccessibilityHelper.Apply(appSettings2);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ApplyAccentColor(AccentColorOption option)
    {
        InitializeOsListeners();
        if (option == AccentColorOption.SystemDefault)
        {
            InvalidateSystemAccentCache();
        }
        string text = null;
        try
        {
            if (App.Services != null)
            {
                text = AppServices.Settings.Current.CustomAccentColorHex;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (option == AccentColorOption.Custom && !string.IsNullOrEmpty(text))
        {
            try
            {
                ApplyAccentPalette(AccentPalette.FromBase(ColorHelper.FromHex(text)));
                return;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        ApplyAccentPalette(GetAccentPalette(option));
    }

    internal static void ApplyAccentResourcesOnly(AccentColorOption option)
    {
        InitializeOsListeners();
        if (option == AccentColorOption.SystemDefault)
        {
            InvalidateSystemAccentCache();
        }
        string? customHex = null;
        try
        {
            if (App.Services != null)
            {
                customHex = AppServices.Settings.Current.CustomAccentColorHex;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (option == AccentColorOption.Custom && !string.IsNullOrEmpty(customHex))
        {
            try
            {
                ApplyAccentPalette(AccentPalette.FromBase(ColorHelper.FromHex(customHex)), forceThemeRefresh: false);
                return;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        ApplyAccentPalette(GetAccentPalette(option), forceThemeRefresh: false);
    }

    public static void ApplyAccentColor(Color customColor)
    {
        InitializeOsListeners();
        ApplyAccentPalette(AccentPalette.FromBase(customColor), forceThemeRefresh: false);
    }

    private static void ApplyAccentPalette(AccentPalette palette, bool forceThemeRefresh = true)
    {
        try
        {
            if (App.MainWindowContent != null)
            {
                InjectAccentResources(App.MainWindowContent.Resources, palette);
                UpdateBrushResource(App.MainWindowContent.Resources, "SliderContainerBackground", Transparent, addIfMissing: true);
                UpdateBrushResource(App.MainWindowContent.Resources, "SliderContainerBackgroundPointerOver", Transparent, addIfMissing: true);
                UpdateBrushResource(App.MainWindowContent.Resources, "SliderContainerBackgroundPressed", Transparent, addIfMissing: true);
                UpdateBrushResource(App.MainWindowContent.Resources, "SliderContainerBackgroundDisabled", Transparent, addIfMissing: true);
            }
            if (App.MainWindowInstance?.ContentFrame?.Content is FrameworkElement frameworkElement)
            {
                InjectAccentResources(frameworkElement.Resources, palette);
            }
            ApplyTextControlFocusedBrushes(palette);
            if (_isBatchApplyingPreset)
            {
                return;
            }
            if (forceThemeRefresh)
            {
                RefreshThemeBindings();
                ElementTheme effTheme = GetEffectiveElementTheme();
                ApplyBackdropTheme(AppServices.Settings.Current.BackdropType, effTheme);
                RefreshMicaLiveSurfaces(effTheme);
                App.MainWindowInstance?.RefreshFlyoutTheming();
            }
            AppIconHelper.UpdateAppIcon();
        }
        catch (Exception)
        {
        }
    }

    private static void RefreshMicaLiveSurfaces(ElementTheme effectiveTheme)
    {
        var activeBackdrop = AppServices.Settings?.Current?.BackdropType;
        if ((activeBackdrop != AppThemeBackdrop.Mica &&
             activeBackdrop != AppThemeBackdrop.MicaAlt &&
             activeBackdrop != AppThemeBackdrop.Acrylic &&
             activeBackdrop != AppThemeBackdrop.Solid &&
             activeBackdrop != AppThemeBackdrop.Fluent &&
             activeBackdrop != AppThemeBackdrop.CinematicAdaptive &&
             activeBackdrop != AppThemeBackdrop.BackdropStudio) ||
            App.MainWindowInstance == null)
        {
            return;
        }

        var resolvedBackdrop = activeBackdrop.Value;
        LumenAppTextStyler.RestoreAll();
        WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop, effectiveTheme);
        if (App.MainWindowInstance.ContentFrame?.Content is DependencyObject pageDep)
        {
            WindowBackdropManager.ApplyActiveSurfaceStyling(pageDep, resolvedBackdrop, effectiveTheme);
        }
        App.MainWindowInstance.RefreshMicaThemeAccentSurfaces();
    }

    private static void InjectAccentResources(ResourceDictionary rootDict, AccentPalette palette) =>
        AccentPaletteHelper.InjectAccentResources(rootDict, palette, static (dict, p) =>
        {
            bool isLumenNav = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen;
            SetOrCreateBrush(dict, "NavigationViewSelectionIndicatorForeground", isLumenNav ? Colors.Transparent : p.Default);
            SetOrCreateBrush(dict, "NavigationViewItemForegroundSelected", p.Default);
            SetOrCreateBrush(dict, "NavigationViewItemForegroundSelectedPointerOver", p.Light1);
            SetOrCreateBrush(dict, "PivotHeaderItemForegroundSelected", p.Default);
            SetOrCreateBrush(dict, "PivotHeaderItemSelectedPipeBrush", p.Default);
        });

    public static void RefreshThemeBindings()
    {
        try
        {
            ElementTheme effectiveElementTheme = GetEffectiveElementTheme();
            FrameworkElement mainWindowContent = App.MainWindowContent;
            if ((object)mainWindowContent != null && mainWindowContent.RequestedTheme != effectiveElementTheme)
            {
                mainWindowContent.RequestedTheme = effectiveElementTheme;
            }
            XamlRoot? xamlRoot = App.MainWindowContent?.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;
            if ((object?)xamlRoot != null)
            {
                ElementTheme popupTheme = IsFullscreenPresentationActive ? ElementTheme.Dark : effectiveElementTheme;
                try
                {
                    foreach (Popup item in FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xamlRoot))
                    {
                        if (item.RequestedTheme != popupTheme)
                        {
                            item.RequestedTheme = popupTheme;
                        }
                        if (item.Child is FrameworkElement frameworkElement && frameworkElement.RequestedTheme != popupTheme)
                        {
                            frameworkElement.RequestedTheme = popupTheme;
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            App.MainWindowInstance?.TransportBarElement?.RefreshTheme();
            App.MainWindowInstance?.VideoHoverPreviewControl?.RefreshBackdropTheming();
            Controls.SelectionRibbon.RefreshAllSelectionRibbons();
        }
        catch (Exception)
        {
        }
    }

    public static void ApplyBackdropTheme(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        WindowBackdropManager.ApplyBackdropTheme(backdrop, effectiveTheme);
    }

    private static void SetScopedBrush(string key, Color color, string themeKey)
    {
        HashSet<ResourceDictionary> visited = new HashSet<ResourceDictionary>();
        if (App.MainWindowContent != null) ApplyToDictionary(App.MainWindowContent.Resources);
        WindowBackdropManager.SetScopedBrush(key, color, themeKey);

        void ApplyToDictionary(ResourceDictionary dict)
        {
            if (dict == null || dict.Source != null || !visited.Add(dict)) return;
            WindowBackdropManager.SetScopedBrush(key, color, themeKey);
        }
    }

    private static void SetOrCreateBrush(ResourceDictionary dictionary, string key, Color color)
    {
        if (dictionary == null) return;
        if (dictionary.Source != null) return;
        if (WindowBackdropManager.IsImmutableDictionary(dictionary)) return;
        WindowBackdropManager.SetOrCreateBrush(dictionary, key, color);
    }

    private static void SetScopedResource(string key, Func<object> resourceFactory, string themeKey)
    {
        HashSet<ResourceDictionary> visited = new HashSet<ResourceDictionary>();
        if (App.MainWindowContent != null) ApplyToDictionary(App.MainWindowContent.Resources);
        WindowBackdropManager.SetScopedResource(key, resourceFactory, themeKey);

        void ApplyToDictionary(ResourceDictionary dict)
        {
            if (dict == null || dict.Source != null || !visited.Add(dict)) return;
            WindowBackdropManager.SetScopedResource(key, resourceFactory, themeKey);
        }
    }

    private static void SetScopedResource(string key, object resource, string themeKey)
    {
        SetScopedResource(key, () => resource, themeKey);
    }

    private static void SetScopedAcrylicBrush(string key, Color tintColor, double tintOpacity, double tintLuminosity, Color fallbackColor, string themeKey)
    {
        WindowBackdropManager.SetScopedAcrylicBrush(key, tintColor, tintOpacity, tintLuminosity, fallbackColor, themeKey);
    }

    public static LinearGradientBrush CreateTextControlElevationBorderFocusedBrush(Color accentColor, Color strokeColor)
    {
        // BrushMappingMode.Absolute with ScaleY = -1 delegated to FresnelPaletteGenerator
        return FresnelPaletteGenerator.CreateTextControlElevationBorderFocusedBrush(accentColor, strokeColor);
    }

    public static void ApplyTextControlFocusedBrushes(AccentPalette palette) =>
        FresnelPaletteGenerator.ApplyTextControlFocusedBrushes(palette);

    public static Color GetAccentColor(AccentColorOption option) =>
        FresnelPaletteGenerator.GetAccentColor(option);

    public static AccentPalette GetAccentPalette(AccentColorOption option) =>
        FresnelPaletteGenerator.GetAccentPalette(option);

    private static AccentPalette ReadSystemAccentPalette() =>
        SystemAccentProvider.ReadSystemAccentPalette();

    private static Color TryGetColorResource(string key, Color fallback) =>
        AccentPaletteHelper.TryGetColorResource(key, fallback);

    private static bool TryGetColorResource(ResourceDictionary dictionary, string key, out Color color) =>
        AccentPaletteHelper.TryGetColorResource(dictionary, key, out color);

    private static void UpdateBrushResource(string key, Color color)
    {
        if (App.MainWindowContent?.Resources != null)
        {
            AccentPaletteHelper.UpdateBrushResource(App.MainWindowContent.Resources, key, color, addIfMissing: true);
        }
    }

    private static void UpdateResource(string key, object value)
    {
        try
        {
            if (App.MainWindowContent?.Resources != null)
            {
                AccentPaletteHelper.UpdateResourceIfPresent(App.MainWindowContent.Resources, key, value);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void UpdateResourceIfPresent(ResourceDictionary dictionary, string key, object value) =>
        AccentPaletteHelper.UpdateResourceIfPresent(dictionary, key, value);

    // Intentionally a no-op to prevent COMException 0x800F0902:
    // Application.Current.Resources is sealed in WinUI 3; avoid mutation to prevent 0x800F0902.
    private static void SafeSetAppResource(string key, object value) { }

    private static void UpdateBrushResource(ResourceDictionary dictionary, string key, Color color, bool addIfMissing) =>
        AccentPaletteHelper.UpdateBrushResource(dictionary, key, color, addIfMissing);

    public static Color Mix(Color from, Color to, double amount) =>
        FresnelPaletteGenerator.Mix(from, to, amount);

    public static bool ShouldConstrainFlyoutToRootBounds()
    {
        // Keep all flyouts & context menus inside MainWindow's visual tree so in-app AcrylicBrush
        // applies hardware Gaussian blur reliably over UI cards, seekbars, and playing video.
        return true;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FlyoutBase, object> _configuredFlyouts = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Popup, object> _configuredPopups = new();

    public static void InitializeFlyoutRootBoundsOnce(FlyoutBase? flyout)
    {
        if (flyout == null || flyout.IsOpen || _configuredFlyouts.TryGetValue(flyout, out _))
        {
            return;
        }

        try
        {
            flyout.ShouldConstrainToRootBounds = ShouldConstrainFlyoutToRootBounds();
            _configuredFlyouts.AddOrUpdate(flyout, flyout);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[InitializeFlyoutRootBoundsOnce] Ignored: {ex.Message}");
        }
    }

    public static void InitializePopupRootBoundsOnce(Popup? popup)
    {
        if (popup == null || popup.IsOpen || _configuredPopups.TryGetValue(popup, out _))
        {
            return;
        }

        try
        {
            popup.ShouldConstrainToRootBounds = ShouldConstrainFlyoutToRootBounds();
            _configuredPopups.AddOrUpdate(popup, popup);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[InitializePopupRootBoundsOnce] Ignored: {ex.Message}");
        }
    }

    public static SolidColorBrush GetFullscreenWhiteBrush()
    {
        return _cachedFullscreenWhiteBrush ??= new SolidColorBrush(Colors.White);
    }

    internal static T? FindVisualChildByName<T>(DependencyObject? parent, string name) where T : FrameworkElement
    {
        if (parent == null || string.IsNullOrEmpty(name))
        {
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
            {
                return match;
            }
            T? nested = FindVisualChildByName<T>(child, name);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private static bool IsDescendantOrSelf(DependencyObject? potentialDescendant, DependencyObject? ancestor)
    {
        if (potentialDescendant == null || ancestor == null)
        {
            return false;
        }
        DependencyObject? current = potentialDescendant;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static readonly string[] FullscreenWhiteResourceKeys = new string[]
    {
        "MenuFlyoutItemForeground",
        "MenuFlyoutItemForegroundPointerOver",
        "MenuFlyoutItemForegroundPressed",
        "MenuFlyoutSubItemForeground",
        "MenuFlyoutSubItemForegroundPointerOver",
        "MenuFlyoutSubItemForegroundPressed",
        "ToggleMenuFlyoutItemForeground",
        "ToggleMenuFlyoutItemForegroundPointerOver",
        "ToggleMenuFlyoutItemForegroundPressed",
        "RadioMenuFlyoutItemForeground",
        "RadioMenuFlyoutItemForegroundPointerOver",
        "RadioMenuFlyoutItemForegroundPressed",
        "MenuFlyoutItemKeyboardAcceleratorTextForeground",
        "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver",
        "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed",
        "MenuFlyoutSubItemChevron",
        "MenuFlyoutSubItemChevronPointerOver",
        "MenuFlyoutSubItemChevronPressed",
        "MenuFlyoutSubItemChevronForeground",
        "MenuFlyoutSubItemChevronForegroundPointerOver",
        "MenuFlyoutSubItemChevronForegroundPressed",
        "ToggleMenuFlyoutItemCheckGlyphForeground",
        "ToggleMenuFlyoutItemCheckGlyphForegroundPointerOver",
        "ToggleMenuFlyoutItemCheckGlyphForegroundPressed",
        "RadioMenuFlyoutItemCheckGlyphForeground",
        "RadioMenuFlyoutItemCheckGlyphForegroundPointerOver",
        "RadioMenuFlyoutItemCheckGlyphForegroundPressed",
        "FlyoutPresenterForeground",
        "TextFillColorPrimaryBrush",
        "TextFillColorSecondaryBrush",
        "TextControlForeground",
        "TextControlForegroundPointerOver",
        "TextControlForegroundFocused",
        "ButtonForeground",
        "ButtonForegroundPointerOver",
        "ButtonForegroundPressed",
        "ComboBoxForeground",
        "ComboBoxForegroundPointerOver",
        "ComboBoxForegroundPressed",
        "ComboBoxItemForeground",
        "ComboBoxItemForegroundPointerOver",
        "ComboBoxItemForegroundPressed",
        "ComboBoxItemForegroundSelected",
        "ComboBoxItemForegroundSelectedPointerOver",
        "CheckBoxForeground",
        "ToggleSwitchHeaderForeground",
        "ToggleSwitchContentForeground"
    };

    private sealed class SavedSubItemHighlight
    {
        public Brush? Background;
        public Brush? BorderBrush;
        public Thickness BorderThickness;
        public CornerRadius CornerRadius;
    }

    private static readonly ConditionalWeakTable<MenuFlyoutSubItem, SavedSubItemHighlight> _savedSubItemHighlights = new();
    private static readonly HashSet<MenuFlyoutSubItem> _activeParentSubItems = new();
    private static SolidColorBrush? _lumenActiveSubItemBg;
    private static SolidColorBrush? _lumenActiveSubItemBorder;
    private static SolidColorBrush? _lumenMenuHoverBg;
    private static SolidColorBrush? _lumenMenuPressedBg;
    private static readonly ConditionalWeakTable<Control, object> _lumenMenuChromeApplied = new();

    private static void SyncActiveParentSubItemHighlights(Dictionary<MenuFlyoutPresenter, MenuFlyoutSubItem> subItemMap)
    {
        bool lumenActive = IsFullscreenLumenActive;
        var currentActive = lumenActive && subItemMap.Count > 0
            ? new HashSet<MenuFlyoutSubItem>(subItemMap.Values)
            : null;

        if (_activeParentSubItems.Count > 0)
        {
            List<MenuFlyoutSubItem>? toRestore = null;
            foreach (var prev in _activeParentSubItems)
            {
                if (currentActive == null || !currentActive.Contains(prev))
                {
                    (toRestore ??= new List<MenuFlyoutSubItem>()).Add(prev);
                }
            }
            if (toRestore != null)
            {
                foreach (var item in toRestore)
                {
                    RestoreSubItemHighlight(item);
                    _activeParentSubItems.Remove(item);
                }
            }
        }

        if (currentActive == null) return;

        var activeBg = _lumenActiveSubItemBg ??= new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
        var activeBorder = _lumenActiveSubItemBorder ??= new SolidColorBrush(Color.FromArgb(66, 255, 255, 255));
        foreach (var sub in currentActive)
        {
            if (sub == null) continue;
            if (!_savedSubItemHighlights.TryGetValue(sub, out _))
            {
                _savedSubItemHighlights.Add(sub, new SavedSubItemHighlight
                {
                    Background = sub.Background,
                    BorderBrush = sub.BorderBrush,
                    BorderThickness = sub.BorderThickness,
                    CornerRadius = sub.CornerRadius
                });
            }
            if (!ReferenceEquals(sub.Background, activeBg)) sub.Background = activeBg;
            if (!ReferenceEquals(sub.BorderBrush, activeBorder)) sub.BorderBrush = activeBorder;
            if (sub.BorderThickness != new Thickness(1.0)) sub.BorderThickness = new Thickness(1.0);
            if (sub.CornerRadius != new CornerRadius(13.0)) sub.CornerRadius = new CornerRadius(13.0);
            _activeParentSubItems.Add(sub);
        }
    }

    private static void RestoreSubItemHighlight(MenuFlyoutSubItem sub)
    {
        if (!_savedSubItemHighlights.TryGetValue(sub, out var saved)) return;
        _savedSubItemHighlights.Remove(sub);
        try
        {
            if (saved.Background != null) sub.Background = saved.Background;
            else sub.ClearValue(Control.BackgroundProperty);
            if (saved.BorderBrush != null) sub.BorderBrush = saved.BorderBrush;
            else sub.ClearValue(Control.BorderBrushProperty);
            sub.BorderThickness = saved.BorderThickness;
            sub.CornerRadius = saved.CornerRadius;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private static void ClearAllActiveParentSubItemHighlights()
    {
        if (_activeParentSubItems.Count == 0) return;
        foreach (var sub in _activeParentSubItems)
        {
            RestoreSubItemHighlight(sub);
        }
        _activeParentSubItems.Clear();
    }

    private static void ApplyFullscreenLumenMenuChromeResources(Control presenter)
    {
        if (!IsFullscreenLumenActive || presenter is not MenuFlyoutPresenter mfp)
        {
            return;
        }
        if (_lumenMenuChromeApplied.TryGetValue(mfp, out _))
        {
            return;
        }
        _lumenMenuChromeApplied.AddOrUpdate(mfp, _hookedPopupMarker);
        try
        {
            var hoverBg = _lumenMenuHoverBg ??= new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
            var pressedBg = _lumenMenuPressedBg ??= new SolidColorBrush(Color.FromArgb(74, 255, 255, 255));
            var pillRadius = new CornerRadius(13.0);
            ResourceDictionary res = mfp.Resources;
            res["MenuFlyoutItemCornerRadius"] = pillRadius;
            res["MenuFlyoutItemBackgroundPointerOver"] = hoverBg;
            res["MenuFlyoutItemBackgroundPressed"] = pressedBg;
            res["MenuFlyoutSubItemBackgroundPointerOver"] = hoverBg;
            res["MenuFlyoutSubItemBackgroundPressed"] = pressedBg;
            res["ToggleMenuFlyoutItemBackgroundPointerOver"] = hoverBg;
            res["ToggleMenuFlyoutItemBackgroundPressed"] = pressedBg;
            res["RadioMenuFlyoutItemBackgroundPointerOver"] = hoverBg;
            res["RadioMenuFlyoutItemBackgroundPressed"] = pressedBg;
            mfp.Padding = new Thickness(6, 6, 6, 6);
            foreach (var item in FindVisualChildren<MenuFlyoutItemBase>(mfp))
            {
                ApplyMenuItemIconAndCornerTheme(item, ElementTheme.Dark, isFullscreen: true);
                if (FindVisualChildByName<Border>(item, "LayoutRoot") is { } rowRoot)
                {
                    rowRoot.CornerRadius = pillRadius;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ApplyFullscreenWhiteForegroundResources(Control? presenter)
    {
        if (presenter == null)
        {
            return;
        }
        SolidColorBrush whiteBrush = GetFullscreenWhiteBrush();
        if (!ReferenceEquals(presenter.Foreground, whiteBrush))
        {
            presenter.Foreground = whiteBrush;
        }
        ApplyFullscreenLumenMenuChromeResources(presenter);
        if (_whiteResourcesApplied.TryGetValue(presenter, out _))
        {
            return;
        }
        _whiteResourcesApplied.AddOrUpdate(presenter, whiteBrush);
        try
        {
            ResourceDictionary res = presenter.Resources;
            foreach (string key in FullscreenWhiteResourceKeys)
            {
                res[key] = whiteBrush;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static readonly string[] LumenMenuChromeKeys = new string[]
    {
        "MenuFlyoutItemCornerRadius",
        "MenuFlyoutItemBackgroundPointerOver",
        "MenuFlyoutItemBackgroundPressed",
        "MenuFlyoutSubItemBackgroundPointerOver",
        "MenuFlyoutSubItemBackgroundPressed",
        "ToggleMenuFlyoutItemBackgroundPointerOver",
        "ToggleMenuFlyoutItemBackgroundPressed",
        "RadioMenuFlyoutItemBackgroundPointerOver",
        "RadioMenuFlyoutItemBackgroundPressed"
    };

    public static void ClearFullscreenWhiteForegroundResources(Control? presenter)
    {
        if (presenter == null)
        {
            return;
        }
        if (_lumenMenuChromeApplied.TryGetValue(presenter, out _))
        {
            _lumenMenuChromeApplied.Remove(presenter);
            try
            {
                ResourceDictionary mfpRes = presenter.Resources;
                foreach (string key in LumenMenuChromeKeys)
                {
                    if (mfpRes.ContainsKey(key)) mfpRes.Remove(key);
                }
                if (presenter is MenuFlyoutPresenter mfp)
                {
                    mfp.ClearValue(Control.PaddingProperty);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (_cachedFullscreenWhiteBrush != null && ReferenceEquals(presenter.Foreground, _cachedFullscreenWhiteBrush))
        {
            presenter.ClearValue(Control.ForegroundProperty);
        }
        bool hadApplied = _whiteResourcesApplied.TryGetValue(presenter, out _);
        _whiteResourcesApplied.Remove(presenter);
        if (!hadApplied)
        {
            return;
        }
        try
        {
            ResourceDictionary res = presenter.Resources;
            foreach (string key in FullscreenWhiteResourceKeys)
            {
                if (res.ContainsKey(key))
                {
                    res.Remove(key);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ApplyDarkThemeToMenuFlyout(MenuFlyout? mf)
    {
        if (mf == null)
        {
            return;
        }
        ElementTheme theme;
        if (IsFullscreenPresentationActive)
        {
            theme = ElementTheme.Dark;
        }
        else if ((AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen)
        {
            ResolveWindowedLumenPopupState(null, mf.Target as FrameworkElement, out theme, out _, out _);
        }
        else
        {
            theme = GetEffectiveElementTheme();
        }
        foreach (MenuFlyoutItemBase item in mf.Items)
        {
            ApplyThemeToMenuItem(item, theme);
        }
    }

    public static void ApplyDarkThemeToMenuItem(MenuFlyoutItemBase? item)
    {
        ElementTheme theme = (IsFullscreenPresentationActive ? ElementTheme.Dark : GetEffectiveElementTheme());
        ApplyThemeToMenuItem(item, theme);
    }

    private static readonly ConditionalWeakTable<MenuFlyoutItemBase, BoxedCornerRadius> _savedMenuItemRadii = new();
    private sealed record BoxedCornerRadius(CornerRadius Value);

    private static void ApplyMenuItemIconAndCornerTheme(MenuFlyoutItemBase item, ElementTheme theme, bool isFullscreen)
    {
        bool isFullscreenLumen = isFullscreen && GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen;

        if (isFullscreenLumen)
        {
            if (!_savedMenuItemRadii.TryGetValue(item, out _))
            {
                _savedMenuItemRadii.Add(item, new BoxedCornerRadius(item.CornerRadius));
            }
            var pill = new CornerRadius(13.0);
            if (item.CornerRadius != pill)
            {
                item.CornerRadius = pill;
            }
            if (FindVisualChildByName<Border>(item, "LayoutRoot") is { } rowRoot && rowRoot.CornerRadius != pill)
            {
                rowRoot.CornerRadius = pill;
            }
        }
        else if (_savedMenuItemRadii.TryGetValue(item, out var savedRadius))
        {
            _savedMenuItemRadii.Remove(item);
            item.CornerRadius = savedRadius.Value;
            if (FindVisualChildByName<Border>(item, "LayoutRoot") is { } rowRoot)
            {
                rowRoot.ClearValue(Border.CornerRadiusProperty);
            }
        }

        // Keep white IconElement foreground strictly for fullscreen video menus;
        // clear local value in windowed modes (including Lumen) so theme foreground applies automatically.
        IconElement? icon = item switch
        {
            MenuFlyoutItem mfi => mfi.Icon,
            MenuFlyoutSubItem mfs => mfs.Icon,
            _ => null
        };
        if (icon == null) return;

        if (isFullscreen)
        {
            var whiteBrush = GetFullscreenWhiteBrush();
            if (!ReferenceEquals(icon.Foreground, whiteBrush))
            {
                icon.Foreground = whiteBrush;
            }
        }
        else
        {
            icon.ClearValue(IconElement.ForegroundProperty);
        }
    }

    public static void ApplyThemeToMenuItem(MenuFlyoutItemBase? item, ElementTheme theme)
    {
        if (item == null)
        {
            return;
        }
        if (item.ActualTheme != theme && item.RequestedTheme != theme)
        {
            item.RequestedTheme = theme;
        }
        bool isFullscreen = IsFullscreenPresentationActive;
        SolidColorBrush whiteBrush = GetFullscreenWhiteBrush();
        if (isFullscreen)
        {
            if (!ReferenceEquals(item.Foreground, whiteBrush))
            {
                item.Foreground = whiteBrush;
            }
            ApplyFullscreenWhiteForegroundResources(item);
        }
        else
        {
            ClearFullscreenWhiteForegroundResources(item);
        }
        ApplyMenuItemIconAndCornerTheme(item, theme, isFullscreen);
        if (!(item is MenuFlyoutSubItem menuFlyoutSubItem))
        {
            return;
        }
        foreach (MenuFlyoutItemBase item2 in menuFlyoutSubItem.Items)
        {
            ApplyThemeToMenuItem(item2, theme);
        }
    }

    public static SystemBackdrop? CreateSystemBackdrop(AppThemeBackdrop backdropType) =>
        WindowBackdropManager.CreateSystemBackdrop(backdropType);

    public static SystemBackdrop? CreateStudioSystemBackdrop() =>
        WindowBackdropManager.CreateStudioSystemBackdrop();

    public static SystemBackdrop? CreateSystemBackdropForFlyout() =>
        WindowBackdropManager.CreateSystemBackdropForFlyout();

    public static SolidColorBrush GetFlyoutSolidBackgroundBrush() =>
        SystemBackdropFactory.GetFlyoutSolidBackgroundBrush(GetEffectiveElementTheme());

    public static FullscreenControlsScheme GetEffectiveFullscreenScheme() =>
        (App.Services != null ? AppServices.Settings?.Current?.FullscreenControlsScheme : null) ?? FullscreenControlsScheme.Acrylic;

    public static bool ShouldUsePopupDesktopAcrylic(AppThemeBackdrop backdrop, bool isFullscreenVideo)
    {
        // Always use in-tree AcrylicBrush rather than attaching CustomAcrylicBackdrop to Popups,
        // avoiding WinAppSDK Popup SystemBackdrop blur failures and matching TransportBar/Drawer uniformity.
        return false;
    }

    public static bool ResolveIsLight(ElementTheme effectiveTheme)
    {
        if (effectiveTheme == ElementTheme.Light)
        {
            return true;
        }
        if (effectiveTheme == ElementTheme.Dark)
        {
            return false;
        }

        if (SystemAccentProvider.TryGetAppsUseLightTheme(out bool isLight))
        {
            return isLight;
        }

        try
        {
            return Application.Current?.RequestedTheme == ApplicationTheme.Light;
        }
        catch
        {
            return false;
        }
    }

    public static Brush GetUnifiedAcrylicSurfaceBrush(bool isLight, bool forPopupOverDesktopAcrylic = false) =>
        GetUnifiedAcrylicSurfaceBrush(AppThemeBackdrop.Acrylic, isLight, forPopupOverDesktopAcrylic);

    public static Brush GetUnifiedAcrylicSurfaceBrush(AppThemeBackdrop backdrop, bool isLight, bool forPopupOverDesktopAcrylic = false)
    {
        if (backdrop == AppThemeBackdrop.BackdropStudio)
        {
            backdrop = WindowBackdropManager.ResolveStudioWindowBase();
        }

        if (backdrop == AppThemeBackdrop.Solid)
        {
            // Pure opaque elevated Solid flyout/menu/ribbon surface matching Solid Dark (#28282E) & Light (#F9F9FB)
            return new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 249, 249, 251)
                : Microsoft.UI.ColorHelper.FromArgb(255, 40, 40, 46));
        }

        if (backdrop == AppThemeBackdrop.CinematicAdaptive)
        {
            bool cinemaVideo = App.MainWindowInstance?.IsVideoPlaybackActive == true;
            if (!SystemAccentProvider.IsTransparencyEnabled)
            {
                if (cinemaVideo)
                {
                    return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(248, 14, 14, 18));
                }
                return new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(246, 248, 248, 252)
                    : Microsoft.UI.ColorHelper.FromArgb(242, 28, 28, 34));
            }
            if (cinemaVideo)
            {
                return new AcrylicBrush
                {
                    AlwaysUseFallback = false,
                    TintColor = Microsoft.UI.ColorHelper.FromArgb(255, 16, 16, 22),
                    TintOpacity = 0.78,
                    TintLuminosityOpacity = 0.84,
                    FallbackColor = Microsoft.UI.ColorHelper.FromArgb(242, 12, 12, 16)
                };
            }
            return new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 249, 250, 253)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 28, 28, 34),
                TintOpacity = isLight ? 0.80 : 0.44,
                TintLuminosityOpacity = isLight ? 0.88 : 0.68,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(248, 246, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(234, 24, 24, 30)
            };
        }

        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            return backdrop switch
            {
                AppThemeBackdrop.Mica => new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(242, 248, 248, 252)
                    : Microsoft.UI.ColorHelper.FromArgb(236, 36, 36, 42)),
                AppThemeBackdrop.MicaAlt => new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(242, 243, 243, 248)
                    : Microsoft.UI.ColorHelper.FromArgb(238, 28, 28, 34)),
                AppThemeBackdrop.Acrylic => new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(242, 246, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(238, 28, 28, 34)),
                AppThemeBackdrop.Fluent => new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(248, 250, 250, 252)
                    : Microsoft.UI.ColorHelper.FromArgb(248, 42, 42, 48)),
                _ => new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(242, 244, 244, 248)
                    : Microsoft.UI.ColorHelper.FromArgb(238, 36, 36, 40)),
            };
        }

        // Calibrated frosted Gaussian Acrylic per backdrop: airy neutral on Mica (Base), deeper contrast on Mica Alt (BaseAlt), luminous glass frost on Desktop Acrylic, neutral Fluent 2 In-App Acrylic on Fluent
        return backdrop switch
        {
            AppThemeBackdrop.Mica => new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 249, 250, 253)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 30, 30, 36),
                TintOpacity = isLight ? 0.78 : 0.28,
                TintLuminosityOpacity = isLight ? 0.88 : 0.74,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(248, 247, 248, 252)
                    : Microsoft.UI.ColorHelper.FromArgb(214, 32, 32, 38)
            },
            AppThemeBackdrop.MicaAlt => new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 245, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 22, 22, 28),
                TintOpacity = isLight ? 0.80 : 0.26,
                TintLuminosityOpacity = isLight ? 0.88 : 0.68,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(248, 244, 245, 249)
                    : Microsoft.UI.ColorHelper.FromArgb(220, 22, 22, 28)
            },
            AppThemeBackdrop.Acrylic => new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 247, 248, 252)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 22, 22, 28),
                TintOpacity = isLight ? 0.72 : 0.28,
                TintLuminosityOpacity = isLight ? 0.82 : 0.68,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(244, 245, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(214, 22, 22, 28)
            },
            AppThemeBackdrop.Fluent => new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 249, 250, 253)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 44, 44, 50),
                TintOpacity = isLight ? 0.90 : 0.72,
                TintLuminosityOpacity = isLight ? 0.95 : 0.68,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(252, 247, 248, 251)
                    : Microsoft.UI.ColorHelper.FromArgb(240, 40, 40, 46)
            },
            _ => new AcrylicBrush
            {
                AlwaysUseFallback = false,
                TintColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(255, 246, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(255, 18, 18, 22),
                TintOpacity = isLight ? 0.42 : 0.22,
                TintLuminosityOpacity = isLight ? 0.62 : 0.72,
                FallbackColor = isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(230, 244, 244, 248)
                    : Microsoft.UI.ColorHelper.FromArgb(210, 18, 18, 22)
            },
        };
    }

    public static Brush GetUnifiedAcrylicBorderBrush(bool isLight, bool elevatedOverVideo = false) =>
        GetUnifiedAcrylicBorderBrush(AppThemeBackdrop.Acrylic, isLight, elevatedOverVideo);

    public static Brush GetUnifiedAcrylicBorderBrush(AppThemeBackdrop backdrop, bool isLight, bool elevatedOverVideo = false)
    {
        if (backdrop == AppThemeBackdrop.BackdropStudio)
        {
            backdrop = WindowBackdropManager.ResolveStudioWindowBase();
        }

        if (!elevatedOverVideo && backdrop == AppThemeBackdrop.Solid)
        {
            return new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 218, 218, 224)
                : Microsoft.UI.ColorHelper.FromArgb(255, 62, 62, 70));
        }

        byte alpha = elevatedOverVideo
            ? (byte)(isLight ? 28 : 36)
            : backdrop switch
            {
                AppThemeBackdrop.Mica => (byte)(isLight ? 34 : 26),
                AppThemeBackdrop.MicaAlt => (byte)(isLight ? 36 : 30),
                AppThemeBackdrop.Acrylic => (byte)(isLight ? 38 : 32),
                AppThemeBackdrop.Fluent => (byte)(isLight ? 46 : 32),
                AppThemeBackdrop.CinematicAdaptive => (byte)((App.MainWindowInstance?.IsVideoPlaybackActive == true) ? 32 : (isLight ? 36 : 28)),
                _ => (byte)(isLight ? 36 : 30),
            };
        Color stroke = isLight ? Colors.Black : Colors.White;
        return new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(alpha, stroke.R, stroke.G, stroke.B));
    }

    public static Brush CreateFullscreenFlyoutBackgroundBrush() => GetFullscreenControlsBackgroundBrush();

    public static Brush GetFullscreenControlsBackgroundBrush()
    {
        var scheme = GetEffectiveFullscreenScheme();
        if (scheme == FullscreenControlsScheme.Acrylic)
        {
            bool hasVideo = App.MainWindowInstance?.IsVideoPlaybackActive == true
                || AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true;
            // When video playback is active, LumenRefractionHost draws GPU-blurred Windows 11 Dark Acrylic
            // directly from decoded frames (bypassing WinUI 3 bug #9648 over MediaPlayerElement).
            return hasVideo
                ? CreateFullscreenTransparentSpecularBackgroundBrush()
                : GetUnifiedAcrylicSurfaceBrush(isLight: false, forPopupOverDesktopAcrylic: false);
        }
        return CreateFullscreenTransparentSpecularBackgroundBrush();
    }

    public static Brush GetFullscreenControlsBorderBrush() => GetEffectiveFullscreenScheme() switch
    {
        FullscreenControlsScheme.Acrylic => GetUnifiedAcrylicBorderBrush(isLight: false, elevatedOverVideo: true),
        FullscreenControlsScheme.Lumen => CreateFullscreenTransparentSpecularBackgroundBrush(),
        _ => CreateFullscreenSpecularBorderBrush()
    };

    public static Thickness GetFullscreenControlsBorderThickness() => GetEffectiveFullscreenScheme() switch
    {
        FullscreenControlsScheme.Acrylic => new Thickness(1.0),
        FullscreenControlsScheme.Lumen => new Thickness(0.0),
        _ => new Thickness(1.5)
    };

    internal static Thickness GetLumenBorderThickness() =>
        (!Services.Display.LumenVideoFrameService.IsHighContrastActive &&
         Services.Theme.SystemAccentProvider.IsTransparencyEnabled)
            ? new Thickness(0.0)
            : new Thickness(1.0);

    internal const double FullscreenLumenMenuCornerRadius = 20.0;
    internal const double FullscreenLumenVolumeCornerRadius = 24.0;
    internal const double FullscreenLumenOverlayCornerRadius = 24.0;

    internal static bool IsFullscreenLumenActive =>
        IsFullscreenPresentationActive &&
        GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen;

    internal static double ResolveFullscreenPresenterCornerRadius(Control? presenter, out bool isSingleRowPill)
    {
        isSingleRowPill = false;
        if (!IsFullscreenLumenActive)
        {
            return 8.0;
        }
        if (presenter is FlyoutPresenter && FindVisualChildByName<Grid>(presenter, "VolumeFlyoutContentGrid") != null)
        {
            isSingleRowPill = true;
            return FullscreenLumenVolumeCornerRadius;
        }
        return FullscreenLumenMenuCornerRadius;
    }

    public static void ApplyMetadataOverlayTheming(Border? overlay, Border? refractionHost, bool isFullscreenVideo, bool hostHasSystemBackdrop = false)
    {
        if (overlay == null) return;

        if (isFullscreenVideo)
        {
            var scheme = GetEffectiveFullscreenScheme();
            bool hasVideo = App.MainWindowInstance?.IsVideoPlaybackActive == true
                || AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true;
            Thickness fsBorderThickness = GetFullscreenControlsBorderThickness();
            double overlayOuterRadius = scheme == FullscreenControlsScheme.Lumen ? FullscreenLumenOverlayCornerRadius : 12.0;
            overlay.RequestedTheme = ElementTheme.Dark;
            overlay.CornerRadius = new CornerRadius(overlayOuterRadius);
            overlay.BorderThickness = fsBorderThickness;
            overlay.Background = scheme switch
            {
                FullscreenControlsScheme.Acrylic => hasVideo
                    ? CreateFullscreenTransparentSpecularBackgroundBrush()
                    : GetUnifiedAcrylicSurfaceBrush(isLight: false, forPopupOverDesktopAcrylic: hostHasSystemBackdrop),
                _ => CreateFullscreenTransparentSpecularBackgroundBrush()
            };
            overlay.BorderBrush = scheme switch
            {
                FullscreenControlsScheme.Acrylic => GetUnifiedAcrylicBorderBrush(isLight: false, elevatedOverVideo: true),
                FullscreenControlsScheme.Lumen => CreateFullscreenTransparentSpecularBackgroundBrush(),
                _ => CreateFullscreenSpecularBorderBrush()
            };
            if (refractionHost != null)
            {
                bool enableLens = hasVideo && scheme != FullscreenControlsScheme.Transparent && overlay.Visibility == Visibility.Visible;
                LumenVariant lensVariant = scheme == FullscreenControlsScheme.Acrylic
                    ? LumenVariant.Acrylic
                    : LumenVariant.Clear;
                UpdateMetadataOverlayRefractionHost(
                    refractionHost,
                    enableLens,
                    lensVariant,
                    LumenGeometry.ComputeConcentricRadius(overlayOuterRadius, fsBorderThickness.Left));
            }
            return;
        }

        AppThemeBackdrop backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
        ElementTheme effectiveTheme = GetEffectiveElementTheme();
        bool isWindowedGlass = backdrop == AppThemeBackdrop.Lumen;
        bool hasActiveVideo = App.MainWindowInstance?.IsVideoPlaybackActive == true;
        bool forceSmoked = false;
        double readabilityLift = 0.0;
        double minBlurDip = 0.0;

        if (isWindowedGlass && !hasActiveVideo && refractionHost != null && overlay.Visibility == Visibility.Visible)
        {
            ResolveWindowedLumenPopupState(overlay, null, out effectiveTheme, out forceSmoked, out readabilityLift, out minBlurDip);
        }

        bool isLight = effectiveTheme == ElementTheme.Light;
        Thickness overlayBorderThickness = isWindowedGlass ? GetLumenBorderThickness() : new Thickness(1.0);
        overlay.RequestedTheme = effectiveTheme;
        overlay.CornerRadius = new CornerRadius(12.0);
        overlay.BorderThickness = overlayBorderThickness;
        bool lensWillCover = refractionHost != null &&
            isWindowedGlass &&
            !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
            Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
            overlay.Visibility == Visibility.Visible &&
            ((hasActiveVideo && Services.Display.LumenVideoFrameService.Instance.HasReadyUiFrame) ||
             Services.Display.LumenUiBackdropService.Instance.HasUiSnapshot);

        overlay.Background = lensWillCover
            ? (_cachedTransparentOverlayBrush ??= new SolidColorBrush(Colors.Transparent))
            : (isWindowedGlass
                ? Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(isLight, forceSmoked || (!isLight && readabilityLift > 0.01))
                : GetUnifiedAcrylicSurfaceBrush(backdrop, isLight, forPopupOverDesktopAcrylic: hostHasSystemBackdrop));
        overlay.BorderBrush = isWindowedGlass
            ? GetFlyoutBorderBrush(backdrop, effectiveTheme)
            : GetUnifiedAcrylicBorderBrush(backdrop, isLight, elevatedOverVideo: false);

        if (refractionHost != null)
        {
            UpdateHostLumenLens(
                refractionHost,
                isWindowedGlass && overlay.Visibility == Visibility.Visible,
                cornerRadius: LumenGeometry.ComputeConcentricRadius(12.0, overlayBorderThickness.Left),
                explicitVariant: LumenVariant.Clear,
                blurScale: 1.0,
                refractionScale: 1.0,
                forceDarkSmokedGlass: false,
                readabilityLift: 0.0,
                minimumBlurRadiusDip: 0.0);
        }
    }

    internal static Controls.LumenRefractionLens? UpdateHostLumenLens(
        Border? host,
        bool enable,
        double cornerRadius = 8.0,
        CornerRadius? customCornerRadius = null,
        LensBevelEdges bevelEdges = LensBevelEdges.All,
        LumenVariant? explicitVariant = null,
        double blurScale = 1.0,
        double refractionScale = 1.0,
        bool forceDarkSmokedGlass = false,
        double readabilityLift = 0.0,
        bool materializeOnActivate = false,
        bool isNestedInGlassSurface = false,
        bool useSharedFrostedBackdrop = true,
        double minimumBlurRadiusDip = 0.0,
        bool isCapsuleShape = false)
    {
        if (host == null) return null;

        if (!enable)
        {
            if (host.Child is Controls.LumenRefractionLens existingLens)
            {
                existingLens.SetActive(false);
            }
            host.Visibility = Visibility.Collapsed;
            return null;
        }

        if (App.MainWindowInstance is { IsVideoPlaybackActive: false } mw &&
            AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen &&
            useSharedFrostedBackdrop)
        {
            Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
        }

        LumenVariant targetVariant = explicitVariant ?? LumenVariant.Clear;
        double effectiveRefraction = targetVariant == LumenVariant.Acrylic ? 0.0 : refractionScale;
        bool effectiveSmoked = false;
        double effectiveLift = 0.0;

        host.CornerRadius = customCornerRadius ?? new CornerRadius(cornerRadius);
        if (host.Child is not Controls.LumenRefractionLens lens)
        {
            lens = new Controls.LumenRefractionLens
            {
                AutoActivateFullscreen = true,
                MaterializeOnActivate = materializeOnActivate && targetVariant != LumenVariant.Acrylic,
                LensCornerRadius = cornerRadius,
                CustomCornerRadius = customCornerRadius,
                BevelEdges = bevelEdges,
                IsTopEdgeStrip = false,
                IsCapsuleShape = isCapsuleShape,
                Variant = targetVariant,
                BlurScale = blurScale,
                RefractionScale = effectiveRefraction,
                ForceDarkSmokedGlass = effectiveSmoked,
                ReadabilityLift = effectiveLift,
                MinimumBlurRadiusDip = targetVariant == LumenVariant.Regular ? minimumBlurRadiusDip : 0.0,
                IsNestedInGlassSurface = isNestedInGlassSurface,
                UseSharedFrostedBackdrop = useSharedFrostedBackdrop
            };
            host.Child = lens;
        }
        else
        {
            lens.MaterializeOnActivate = materializeOnActivate && targetVariant != LumenVariant.Acrylic;
            lens.LensCornerRadius = cornerRadius;
            lens.CustomCornerRadius = customCornerRadius;
            lens.BevelEdges = bevelEdges;
            lens.IsCapsuleShape = isCapsuleShape;
            lens.Variant = targetVariant;
            lens.BlurScale = blurScale;
            lens.RefractionScale = effectiveRefraction;
            lens.ForceDarkSmokedGlass = effectiveSmoked;
            lens.ReadabilityLift = effectiveLift;
            lens.MinimumBlurRadiusDip = targetVariant == LumenVariant.Regular ? minimumBlurRadiusDip : 0.0;
            lens.IsNestedInGlassSurface = isNestedInGlassSurface;
            lens.UseSharedFrostedBackdrop = useSharedFrostedBackdrop;
        }

        host.Visibility = Visibility.Visible;
        lens.SetActive(true);
        return lens;
    }

    internal static void ApplyWindowedFloatingSurfaceLumenChrome(
        FrameworkElement? surface,
        Border? glassHost,
        bool isVisible,
        double cornerRadius = 8.0,
        CornerRadius? customCornerRadius = null,
        LensBevelEdges bevelEdges = LensBevelEdges.All,
        bool overVideo = false,
        LumenVariant? explicitVariant = null,
        double readabilityLiftOverride = 0.0,
        bool materializeOnActivate = true,
        Brush? fallbackBackground = null,
        Brush? fallbackBorder = null)
    {
        if (surface == null) return;

        bool isLumen = AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;
        if (!isVisible || !isLumen || glassHost == null)
        {
            UpdateHostLumenLens(glassHost, false);
            ElementTheme normalTheme = GetEffectiveElementTheme();
            if (surface.RequestedTheme != normalTheme)
            {
                surface.RequestedTheme = normalTheme;
            }
            if (surface is Border border)
            {
                if (fallbackBackground != null) border.Background = fallbackBackground;
                else border.ClearValue(Border.BackgroundProperty);
                if (fallbackBorder != null) border.BorderBrush = fallbackBorder;
                else border.ClearValue(Border.BorderBrushProperty);
            }
            else if (surface is Control control)
            {
                if (fallbackBackground != null) control.Background = fallbackBackground;
                else control.ClearValue(Control.BackgroundProperty);
                if (fallbackBorder != null) control.BorderBrush = fallbackBorder;
                else control.ClearValue(Control.BorderBrushProperty);
            }
            return;
        }

        ElementTheme effectiveTheme;
        bool forceSmoked;
        double lift;
        double minBlurDip = 0.0;
        if (overVideo)
        {
            effectiveTheme = ElementTheme.Dark;
            forceSmoked = true;
            lift = Math.Max(0.25, readabilityLiftOverride);
        }
        else
        {
            ResolveWindowedLumenPopupState(surface, null, out effectiveTheme, out forceSmoked, out lift, out minBlurDip);
            if (readabilityLiftOverride > lift)
            {
                lift = readabilityLiftOverride;
            }
        }

        if (surface.RequestedTheme != effectiveTheme)
        {
            surface.RequestedTheme = effectiveTheme;
        }

        bool isLight = effectiveTheme == ElementTheme.Light;
        if (!overVideo)
        {
            Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
        }
        bool lensWillCover =
            !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
            Services.Theme.SystemAccentProvider.IsTransparencyEnabled &&
            (overVideo
                ? Services.Display.LumenVideoFrameService.Instance.HasReadyUiFrame
                : Services.Display.LumenUiBackdropService.Instance.HasUiSnapshot);

        Brush bg = lensWillCover
            ? (_cachedTransparentOverlayBrush ??= new SolidColorBrush(Colors.Transparent))
            : Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(isLight, forceSmoked || (!isLight && lift > 0.01));
        Brush borderBrush = GetFlyoutBorderBrush(AppThemeBackdrop.Lumen, effectiveTheme);

        if (surface is Border surfaceBorder)
        {
            surfaceBorder.Background = bg;
            surfaceBorder.BorderBrush = borderBrush;
            surfaceBorder.BorderThickness = GetLumenBorderThickness();
        }
        else if (surface is Control surfaceControl)
        {
            surfaceControl.Background = bg;
            surfaceControl.BorderBrush = borderBrush;
            surfaceControl.BorderThickness = GetLumenBorderThickness();
        }

        UpdateHostLumenLens(
            glassHost,
            true,
            cornerRadius: cornerRadius,
            customCornerRadius: customCornerRadius,
            bevelEdges: bevelEdges,
            explicitVariant: explicitVariant ?? LumenVariant.Clear,
            forceDarkSmokedGlass: false,
            readabilityLift: 0.0,
            materializeOnActivate: materializeOnActivate,
            minimumBlurRadiusDip: 0.0);
    }

    private static void UpdateMetadataOverlayRefractionHost(Border host, bool active, LumenVariant variant, double cornerRadius = 11.0)
    {
        UpdateHostLumenLens(
            host,
            active,
            cornerRadius: cornerRadius,
            explicitVariant: variant,
            blurScale: 1.0,
            refractionScale: variant == LumenVariant.Acrylic ? 0.0 : 1.0);
    }

    public static void ClearTranslucencyBrushCache()
    {
        lock (_translucencyLock)
        {
            _cachedTranslucencyBrushes.Clear();
        }
    }

    private const int MaxCachedTranslucencyBrushes = 32;
    private static readonly IDisposable _translucencyTrimToken = MemoryTrimHelper.RegisterTrimAction(
        "ThemeHelper.TranslucencyBrushes",
        tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                ClearTranslucencyBrushCache();
            }
        });

    public static Brush GetTranslucencyBrush(int translucencyPercent)
    {
        int clamped = Math.Clamp(translucencyPercent, 0, 100);
        if (clamped <= 0)
        {
            return CreateFullscreenTransparentSpecularBackgroundBrush();
        }

        lock (_translucencyLock)
        {
            _ = _translucencyTrimToken;
            if (_cachedTranslucencyBrushes.TryGetValue(clamped, out var cachedBrush))
            {
                return cachedBrush;
            }

            if (_cachedTranslucencyBrushes.Count >= MaxCachedTranslucencyBrushes)
            {
                _cachedTranslucencyBrushes.Clear();
            }

            try
            {
                double t = (clamped - 1.0) / 99.0;
                double tintOpacity = Math.Clamp(0.02 + (t * (0.82 - 0.02)), 0.02, 0.82);
                double luminosityOpacity = Math.Clamp(0.20 + (t * (0.85 - 0.20)), 0.20, 0.85);
                byte fallbackAlpha = (byte)Math.Clamp((int)Math.Round(10.0 + (t * (225.0 - 10.0))), 10, 225);

                var brush = new AcrylicBrush
                {
                    AlwaysUseFallback = true,
                    TintColor = Microsoft.UI.ColorHelper.FromArgb(255, 18, 18, 24),
                    TintOpacity = tintOpacity,
                    TintLuminosityOpacity = luminosityOpacity,
                    FallbackColor = Microsoft.UI.ColorHelper.FromArgb(fallbackAlpha, 18, 18, 24)
                };
                _cachedTranslucencyBrushes[clamped] = brush;
                _cachedFullscreenTranslucency = clamped;
                return brush;
            }
            catch
            {
                return CreateFullscreenTransparentSpecularBackgroundBrush();
            }
        }
    }

    public static Brush CreateFullscreenTransparentSpecularBackgroundBrush()
    {
        if (_cachedFullscreenBgBrush == null)
        {
            try
            {
                _cachedFullscreenBgBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            catch
            {
                return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
        }
        return _cachedFullscreenBgBrush;
    }

    public static Windows.UI.Color GetLiveSceneSpecularColor() =>
        FresnelPaletteGenerator.GetLiveSceneSpecularColor();

    public static void ApplyLiveSceneColorToSpecularBorder(Windows.UI.Color sceneColor) =>
        FresnelPaletteGenerator.ApplyLiveSceneColorToSpecularBorder(sceneColor);

    public static Windows.UI.Color ExtractDominantChromaFromBgra(byte[] bgra, int width, int height) =>
        FresnelPaletteGenerator.ExtractDominantChromaFromBgra(bgra, width, height);

    public static Task UpdateLiveSceneSpecularColorAsync(bool force = false) =>
        FresnelPaletteGenerator.UpdateLiveSceneSpecularColorAsync(force);

    public static Windows.UI.Color? ExtractDominantChromaFromWriteableBitmap(Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap wb) =>
        FresnelPaletteGenerator.ExtractDominantChromaFromWriteableBitmap(wb);

    public static LinearGradientBrush CreateFullscreenSpecularBorderBrush(Windows.UI.Color? customColor = null, bool forceRefresh = false) =>
        FresnelPaletteGenerator.CreateFullscreenSpecularBorderBrush(customColor, forceRefresh);

    public static Brush CreateFullscreenSpecularTopHighlightBrush() =>
        FresnelPaletteGenerator.CreateFullscreenSpecularTopHighlightBrush();

    public static void ApplyFullscreenSpecularTheming(bool isFullscreenVideo, bool force = false)
    {
        try
        {
            ElementTheme effectiveElementTheme = GetEffectiveElementTheme();
            string text = ((effectiveElementTheme == ElementTheme.Light) ? "Light" : "Dark");
            if (isFullscreenVideo)
            {
                Func<object> resourceFactory = () => CreateFullscreenFlyoutBackgroundBrush();
                Func<object> resourceFactory2 = () => GetFullscreenControlsBorderBrush();
                SetScopedResource("FlyoutPresenterBackground", resourceFactory, "Dark");
                SetScopedResource("MenuFlyoutPresenterBackground", resourceFactory, "Dark");
                SetScopedResource("VolumeFlyoutPresenterBackground", resourceFactory, "Dark");
                SetScopedResource("ComboBoxDropDownBackground", resourceFactory, "Dark");
                SetScopedResource("AutoSuggestBoxSuggestionsListBackground", resourceFactory, "Dark");
                SetScopedResource("SurfaceStrokeColorFlyoutBrush", resourceFactory2, "Dark");
                SetScopedResource("FlyoutBorderThemeBrush", resourceFactory2, "Dark");
                SetScopedResource("FlyoutPresenterBorderBrush", resourceFactory2, "Dark");
                SetScopedResource("MenuFlyoutPresenterBorderBrush", resourceFactory2, "Dark");
                SetScopedResource("VolumeFlyoutPresenterBorderBrush", resourceFactory2, "Dark");
                SetScopedResource("ComboBoxDropDownBorderBrush", resourceFactory2, "Dark");
                SetScopedResource("AutoSuggestBoxSuggestionsListBorderBrush", resourceFactory2, "Dark");
                if (text != "Dark")
                {
                    SetScopedResource("FlyoutPresenterBackground", resourceFactory, text);
                    SetScopedResource("MenuFlyoutPresenterBackground", resourceFactory, text);
                    SetScopedResource("VolumeFlyoutPresenterBackground", resourceFactory, text);
                    SetScopedResource("ComboBoxDropDownBackground", resourceFactory, text);
                    SetScopedResource("SurfaceStrokeColorFlyoutBrush", resourceFactory2, text);
                    SetScopedResource("FlyoutBorderThemeBrush", resourceFactory2, text);
                    SetScopedResource("FlyoutPresenterBorderBrush", resourceFactory2, text);
                    SetScopedResource("MenuFlyoutPresenterBorderBrush", resourceFactory2, text);
                    SetScopedResource("VolumeFlyoutPresenterBorderBrush", resourceFactory2, text);
                }
                try
                {
                    if (Application.Current != null)
                    {
                        Brush fsBg = CreateFullscreenFlyoutBackgroundBrush();
                        Brush fsBorder = GetFullscreenControlsBorderBrush();
                        SafeSetAppResource("MenuFlyoutPresenterBackground", fsBg);
                        SafeSetAppResource("FlyoutPresenterBackground", fsBg);
                        SafeSetAppResource("VolumeFlyoutPresenterBackground", fsBg);
                        SafeSetAppResource("SurfaceStrokeColorFlyoutBrush", fsBorder);
                        SafeSetAppResource("FlyoutBorderThemeBrush", fsBorder);
                        SafeSetAppResource("FlyoutPresenterBorderBrush", fsBorder);
                        SafeSetAppResource("MenuFlyoutPresenterBorderBrush", fsBorder);
                        SafeSetAppResource("VolumeFlyoutPresenterBorderBrush", fsBorder);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                RefreshThemeBindings();
                StartFullscreenPopupWatcherIfPopupsOpen();
                if (GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Transparent)
                {
                    _ = UpdateLiveSceneSpecularColorAsync(force: true);
                }
            }
            else
            {
                StopFullscreenPopupWatcher();
                _styledFullscreenPresenters.Clear();
                _settledSubMenuPresenters.Clear();
                _settledMenuRects.Clear();
                _cachedParentMap.Clear();
                AppThemeBackdrop valueOrDefault = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
                ApplyBackdropTheme(valueOrDefault, effectiveElementTheme);
                try
                {
                    if (Application.Current != null)
                    {
                        Brush flyoutPresenterBackground = GetFlyoutPresenterBackground(valueOrDefault, effectiveElementTheme);
                        Brush flyoutBorderBrush = GetFlyoutBorderBrush(valueOrDefault, effectiveElementTheme);
                        Brush volumeFlyoutBackground = GetVolumeFlyoutBackground(valueOrDefault, effectiveElementTheme);
                        Brush volumeFlyoutBorderBrush = GetVolumeFlyoutBorderBrush(valueOrDefault, effectiveElementTheme);
                        SafeSetAppResource("MenuFlyoutPresenterBackground", flyoutPresenterBackground);
                        SafeSetAppResource("FlyoutPresenterBackground", flyoutPresenterBackground);
                        SafeSetAppResource("VolumeFlyoutPresenterBackground", volumeFlyoutBackground);
                        SafeSetAppResource("SurfaceStrokeColorFlyoutBrush", flyoutBorderBrush);
                        SafeSetAppResource("FlyoutBorderThemeBrush", flyoutBorderBrush);
                        SafeSetAppResource("FlyoutPresenterBorderBrush", flyoutBorderBrush);
                        SafeSetAppResource("MenuFlyoutPresenterBorderBrush", flyoutBorderBrush);
                        SafeSetAppResource("VolumeFlyoutPresenterBorderBrush", volumeFlyoutBorderBrush);
                        Brush cbDropDownBg = GetComboBoxDropDownBackground(valueOrDefault, effectiveElementTheme);
                        Brush cbDropDownBorder = GetComboBoxDropDownBorderBrush(valueOrDefault, effectiveElementTheme);
                        SafeSetAppResource("ComboBoxDropDownBackground", cbDropDownBg);
                        SafeSetAppResource("ComboBoxDropDownBorderBrush", cbDropDownBorder);
                        SafeSetAppResource("AutoSuggestBoxSuggestionsListBackground", cbDropDownBg);
                        SafeSetAppResource("AutoSuggestBoxSuggestionsListBorderBrush", cbDropDownBorder);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.UpdateTheming();
            FlyoutHelper.RefreshAllFlyouts();
            ComboBoxHelper.RefreshAllComboBoxes();
        }
        catch (Exception)
        {
        }
    }

    internal static void StartFullscreenPopupWatcherIfPopupsOpen() =>
        FullscreenPopupTracker.StartFullscreenPopupWatcherIfPopupsOpen();

    public static void StartFullscreenPopupWatcher() =>
        FullscreenPopupTracker.StartFullscreenPopupWatcher();

    private static void HookRenderingWatcher() =>
        FullscreenPopupTracker.HookRenderingWatcher();

    private static void TrackPopupRoot(XamlRoot? xamlRoot, Popup popup) =>
        FullscreenPopupTracker.TrackPopupRoot(xamlRoot, popup);

    private static void ClearTrackedPopupRoots() =>
        FullscreenPopupTracker.ClearTrackedPopupRoots();

    private static void EnsureWatcherTimerRunning() =>
        FullscreenPopupTracker.EnsureWatcherTimerRunning();

    public static void StopFullscreenPopupWatcher() =>
        FullscreenPopupTracker.StopFullscreenPopupWatcher();

    public static bool ProcessFullscreenPopups()
    {
        return ProcessPopups(IsFullscreenPresentationActive);
    }

    private static bool ProcessPopups(bool isFullscreenVideo)
    {
        bool wasProcessing = _isProcessingPopups;
        _isProcessingPopups = true;
        try
        {
            HashSet<XamlRoot> hashSet = new HashSet<XamlRoot>();
            XamlRoot? xamlRoot = App.MainWindowContent?.XamlRoot;
            if (xamlRoot != null)
            {
                hashSet.Add(xamlRoot);
            }
            XamlRoot? xamlRoot2 = App.MainWindowInstance?.Content?.XamlRoot;
            if (xamlRoot2 != null)
            {
                hashSet.Add(xamlRoot2);
            }
            XamlRoot? xamlRoot3 = App.MainWindowInstance?.TransportBarElement?.XamlRoot;
            if (xamlRoot3 != null)
            {
                hashSet.Add(xamlRoot3);
            }
            FlyoutHelper.CollectActiveXamlRoots(hashSet);
            if (hashSet.Count == 0)
            {
                return false;
            }
            Brush brush = CreateFullscreenFlyoutBackgroundBrush();
            Brush brush2 = GetFullscreenControlsBorderBrush();
            Thickness fsBorderThickness = GetFullscreenControlsBorderThickness();
            AppThemeBackdrop valueOrDefault = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            ElementTheme effectiveElementTheme = GetEffectiveElementTheme();
            Brush bgBrush = GetMenuFlyoutPresenterBackground(valueOrDefault, effectiveElementTheme);
            Brush borderBrush = GetFlyoutBorderBrush(valueOrDefault, effectiveElementTheme);
            bool flag = false;
            bool anyNewPresenterStyled = false;
            bool anyNewlyOpenedPopup = false;
            foreach (XamlRoot item3 in hashSet)
            {
                IReadOnlyList<Popup> openPopupsForXamlRoot = FlyoutHelper.SafeGetOpenPopupsForXamlRoot(item3);
                if (openPopupsForXamlRoot == null || openPopupsForXamlRoot.Count == 0)
                {
                    continue;
                }
                List<MenuFlyoutPresenter> list = new List<MenuFlyoutPresenter>();
                Dictionary<MenuFlyoutPresenter, Popup> popupMap = new Dictionary<MenuFlyoutPresenter, Popup>();
                foreach (Popup item4 in openPopupsForXamlRoot)
                {
                    if (item4 == null || !item4.IsOpen)
                    {
                        continue;
                    }
                    flag = true;
                    TrackPopupRoot(item3, item4);
                    if (_openPopups.Add(item4))
                    {
                        anyNewlyOpenedPopup = true;
                    }
                    if (!_hookedPopups.TryGetValue(item4, out _))
                    {
                        _hookedPopups.Add(item4, _hookedPopupMarker);
                        item4.Closed += (object? s, object e) =>
                        {
                            if (s is Popup popup)
                            {
                                _openPopups.Remove(popup);
                                _popupShiftCounts.Remove(popup);
                                _pendingPopupShifts.Remove(popup);
                                MenuFlyoutPresenter? mfp = null;
                                if (popup.Child is MenuFlyoutPresenter child)
                                {
                                    mfp = child;
                                }
                                else if (popup.Child is FlyoutPresenter fpDirect)
                                {
                                    _styledFullscreenPresenters.Remove(fpDirect);
                                }
                                else if (popup.Child != null)
                                {
                                    mfp = FindVisualChild<MenuFlyoutPresenter>(popup.Child);
                                    if (mfp == null)
                                    {
                                        var fpInner = FindVisualChild<FlyoutPresenter>(popup.Child);
                                        if (fpInner != null)
                                        {
                                            _styledFullscreenPresenters.Remove(fpInner);
                                        }
                                    }
                                }
                                if (mfp != null)
                                {
                                    _settledSubMenuPresenters.Remove(mfp);
                                    _settledMenuRects.Remove(mfp);
                                    _pendingSizeHookPresenters.Remove(mfp);
                                    _cachedParentMap.Remove(mfp);
                                    _styledFullscreenPresenters.Remove(mfp);
                                    if (!Controls.TransportBar.IsRootMenuPresenter(mfp))
                                    {
                                        popup.HorizontalOffset = 0.0;
                                        popup.VerticalOffset = 0.0;
                                    }
                                }
                                if (IsFullscreenPresentationActive && _openPopups.Count == 0)
                                {
                                    App.MainWindowInstance?.RefreshFullscreenOverlayGlassActivity();
                                }
                            }
                        };
                    }
                    if (isFullscreenVideo)
                    {
                        if (item4.ChildTransitions != null && item4.ChildTransitions.Count > 0)
                        {
                            item4.ChildTransitions.Clear();
                        }
                        if (item4.ActualTheme != ElementTheme.Dark && item4.RequestedTheme != ElementTheme.Dark)
                        {
                            item4.RequestedTheme = ElementTheme.Dark;
                        }
                        if (item4.Child is FrameworkElement frameworkElement)
                        {
                            if (frameworkElement.Transitions != null && frameworkElement.Transitions.Count > 0)
                            {
                                frameworkElement.Transitions.Clear();
                            }
                            if (frameworkElement.ActualTheme != ElementTheme.Dark &&
                                frameworkElement.RequestedTheme != ElementTheme.Dark)
                            {
                                frameworkElement.RequestedTheme = ElementTheme.Dark;
                            }
                        }
                        if (item4.Child is FlyoutPresenter flyoutPresenter)
                        {
                            if (!_styledFullscreenPresenters.Contains(flyoutPresenter) ||
                                !ReferenceEquals(flyoutPresenter.Background, brush))
                            {
                                _styledFullscreenPresenters.Add(flyoutPresenter);
                                anyNewPresenterStyled = true;
                                StyleFullscreenPresenter(flyoutPresenter, brush, brush2);
                            }
                        }
                        else if (item4.Child is MenuFlyoutPresenter menuFlyoutPresenter)
                        {
                            if (!_styledFullscreenPresenters.Contains(menuFlyoutPresenter))
                            {
                                _styledFullscreenPresenters.Add(menuFlyoutPresenter);
                                anyNewPresenterStyled = true;
                                StyleFullscreenPresenter(menuFlyoutPresenter, brush, brush2);
                            }
                            list.Add(menuFlyoutPresenter);
                            popupMap[menuFlyoutPresenter] = item4;
                        }
                        else if (item4.Child is Border border)
                        {
                            Control? control = FindVisualChild<Control>(border);
                            if (control is FlyoutPresenter || control is MenuFlyoutPresenter)
                            {
                                if (border.RequestedTheme != ElementTheme.Dark)
                                {
                                    border.RequestedTheme = ElementTheme.Dark;
                                }
                                if (border.Background != null) border.Background = null;
                                if (border.BorderThickness.Left != 0.0) border.BorderThickness = new Thickness(0.0);
                                if (border.BorderBrush != null) border.BorderBrush = null;
                                if (!_styledFullscreenPresenters.Contains(control))
                                {
                                    _styledFullscreenPresenters.Add(control);
                                    anyNewPresenterStyled = true;
                                    StyleFullscreenPresenter(control, brush, brush2);
                                }
                                if (control is MenuFlyoutPresenter item)
                                {
                                    if (item.Opacity != 1.0 &&
                                        !_pendingPopupShifts.ContainsKey(item4) &&
                                        (Controls.TransportBar.IsRootMenuPresenter(item) || _settledSubMenuPresenters.Contains(item)))
                                    {
                                        item.Opacity = 1.0;
                                    }
                                    if (!item.IsHitTestVisible)
                                    {
                                        item.IsHitTestVisible = true;
                                    }
                                    list.Add(item);
                                    popupMap[item] = item4;
                                }
                            }
                            else
                            {
                                if (border.RequestedTheme != ElementTheme.Dark)
                                {
                                    border.RequestedTheme = ElementTheme.Dark;
                                }
                                if (!ReferenceEquals(border.Background, brush)) border.Background = brush;
                                if (!ReferenceEquals(border.BorderBrush, brush2)) border.BorderBrush = brush2;
                                if (border.BorderThickness.Left != 1.5) border.BorderThickness = new Thickness(1.5);
                                if (border.CornerRadius.TopLeft != 8.0) border.CornerRadius = new CornerRadius(8.0);
                                if (control != null)
                                {
                                    ApplyFullscreenWhiteForegroundResources(control);
                                }
                                ApplyFullscreenThemeShadow(border);
                            }
                        }
                        else if (item4.Child != null)
                        {
                            if (item4.Child is Control childControl)
                            {
                                ApplyFullscreenWhiteForegroundResources(childControl);
                            }
                            foreach (Control item5 in FindVisualChildren<Control>(item4.Child))
                            {
                                if (item5 is FlyoutPresenter || item5 is MenuFlyoutPresenter)
                                {
                                    if (!_styledFullscreenPresenters.Contains(item5))
                                    {
                                        _styledFullscreenPresenters.Add(item5);
                                        anyNewPresenterStyled = true;
                                        StyleFullscreenPresenter(item5, brush, brush2);
                                    }
                                    if (item5 is MenuFlyoutPresenter item2)
                                    {
                                        if (item2.Opacity != 1.0 &&
                                            !_pendingPopupShifts.ContainsKey(item4) &&
                                            (Controls.TransportBar.IsRootMenuPresenter(item2) || _settledSubMenuPresenters.Contains(item2)))
                                        {
                                            item2.Opacity = 1.0;
                                        }
                                        if (!item2.IsHitTestVisible)
                                        {
                                            item2.IsHitTestVisible = true;
                                        }
                                        list.Add(item2);
                                        popupMap[item2] = item4;
                                    }
                                }
                            }
                        }
                    }
                    else if (item4.Child is MenuFlyoutPresenter menuFlyoutPresenter2)
                    {
                        if (menuFlyoutPresenter2.Opacity != 1.0 &&
                            !_pendingPopupShifts.ContainsKey(item4) &&
                            (Controls.TransportBar.IsRootMenuPresenter(menuFlyoutPresenter2) || _settledSubMenuPresenters.Contains(menuFlyoutPresenter2)))
                        {
                            menuFlyoutPresenter2.Opacity = 1.0;
                        }
                        if (!menuFlyoutPresenter2.IsHitTestVisible)
                        {
                            menuFlyoutPresenter2.IsHitTestVisible = true;
                        }
                        ApplyPresenterInstanceTheme(menuFlyoutPresenter2, effectiveElementTheme, bgBrush, borderBrush, new Thickness(1.0));
                        ApplyFlyoutDropShadow(menuFlyoutPresenter2);
                        list.Add(menuFlyoutPresenter2);
                        popupMap[menuFlyoutPresenter2] = item4;
                    }
                    else if (item4.Child is FlyoutPresenter presenter)
                    {
                        Brush volumeFlyoutBackground = valueOrDefault == AppThemeBackdrop.Lumen
                            ? bgBrush
                            : GetVolumeFlyoutBackground(valueOrDefault, effectiveElementTheme);
                        Brush volumeFlyoutBorderBrush = valueOrDefault == AppThemeBackdrop.Lumen
                            ? borderBrush
                            : GetVolumeFlyoutBorderBrush(valueOrDefault, effectiveElementTheme);
                        ApplyPresenterInstanceTheme(presenter, effectiveElementTheme, volumeFlyoutBackground, volumeFlyoutBorderBrush, new Thickness(1.0));
                        ApplyFlyoutDropShadow(presenter);
                    }
                    else if (item4.Child != null)
                    {
                        foreach (Control item6 in FindVisualChildren<Control>(item4.Child))
                        {
                            if (item6 is MenuFlyoutPresenter menuFlyoutPresenter3)
                            {
                                if (menuFlyoutPresenter3.Opacity != 1.0 &&
                                    !_pendingPopupShifts.ContainsKey(item4) &&
                                    (Controls.TransportBar.IsRootMenuPresenter(menuFlyoutPresenter3) || _settledSubMenuPresenters.Contains(menuFlyoutPresenter3)))
                                {
                                    menuFlyoutPresenter3.Opacity = 1.0;
                                }
                                if (!menuFlyoutPresenter3.IsHitTestVisible)
                                {
                                    menuFlyoutPresenter3.IsHitTestVisible = true;
                                }
                                ApplyPresenterInstanceTheme(menuFlyoutPresenter3, effectiveElementTheme, bgBrush, borderBrush, new Thickness(1.0));
                                ApplyFlyoutDropShadow(menuFlyoutPresenter3);
                                list.Add(menuFlyoutPresenter3);
                                popupMap[menuFlyoutPresenter3] = item4;
                            }
                            else if (item6 is FlyoutPresenter presenter2)
                            {
                                Brush volumeFlyoutBackground2 = valueOrDefault == AppThemeBackdrop.Lumen
                                    ? bgBrush
                                    : GetVolumeFlyoutBackground(valueOrDefault, effectiveElementTheme);
                                Brush volumeFlyoutBorderBrush2 = valueOrDefault == AppThemeBackdrop.Lumen
                                    ? borderBrush
                                    : GetVolumeFlyoutBorderBrush(valueOrDefault, effectiveElementTheme);
                                ApplyPresenterInstanceTheme(presenter2, effectiveElementTheme, volumeFlyoutBackground2, volumeFlyoutBorderBrush2, new Thickness(1.0));
                                ApplyFlyoutDropShadow(presenter2);
                            }
                        }
                    }
                }
                if (list.Count > 0)
                {
                    bool needsGapPass = anyNewPresenterStyled || anyNewlyOpenedPopup;
                    if (!needsGapPass)
                    {
                        for (int idx = 0; idx < list.Count; idx++)
                        {
                            var mfp = list[idx];
                            if (!_settledSubMenuPresenters.Contains(mfp))
                            {
                                needsGapPass = true;
                                break;
                            }

                        }
                    }
                    if (needsGapPass)
                    {
                        // GetOpenPopupsForXamlRoot returns newest/topmost popups first; reverse so oldest root precedes children.
                        list.Reverse();
                        AdjustCascadingSubMenuGaps(list, item3, popupMap);
                    }
                }
            }
            if (isFullscreenVideo && anyNewPresenterStyled)
            {
                FlyoutHelper.StyleAllActiveFlyoutPresenters(brush, brush2);
            }
            if (isFullscreenVideo && anyNewlyOpenedPopup)
            {
                Services.Display.LumenVideoFrameService.Instance.SetFullscreenOverlaysVisible(true, hasCenterOverlay: true);
            }
            if (anyNewlyOpenedPopup && !wasProcessing && !FullscreenPopupTracker.IsWatcherRunning)
            {
                EnsureWatcherTimerRunning();
            }
            if (!flag)
            {
                ClearAllActiveParentSubItemHighlights();
                InvalidateSubMenuGeometryCache();
            }
            else if (isFullscreenVideo && GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Transparent)
            {
                _ = UpdateLiveSceneSpecularColorAsync();
            }
            return flag;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            _isProcessingPopups = wasProcessing;
        }
    }

    public static double CalculateSubMenuPlacementX(Rect parentRect, double childWidth, double untransformedLeft, double untransformedTop, double childHeight, IReadOnlyList<Rect> existingMenuRects, double rootWidth, double margin = 8.0, double gap = 8.0, bool parentCascadedLeft = false) =>
        FullscreenPopupTracker.CalculateSubMenuPlacementX(parentRect, childWidth, untransformedLeft, untransformedTop, childHeight, existingMenuRects, rootWidth, margin, gap, parentCascadedLeft);

    public static double CalculateSubMenuPlacementY(double preferredTop, double childHeight, double rootHeight, double margin = 8.0) =>
        FullscreenPopupTracker.CalculateSubMenuPlacementY(preferredTop, childHeight, rootHeight, margin);

    public static void InvalidateChildSubMenuGeometryCache() =>
        FullscreenPopupTracker.InvalidateChildSubMenuGeometryCache();

    public static void InvalidateSubMenuGeometryCache()
    {
        ClearAllActiveParentSubItemHighlights();
        FullscreenPopupTracker.InvalidateSubMenuGeometryCache();
    }

    public static bool IsPresenterStyled(Control? presenter) =>
        FullscreenPopupTracker.IsPresenterStyled(presenter);

    internal static bool HasOpenFullscreenPopups =>
        FullscreenPopupTracker.HasOpenFullscreenPopups;

    public static bool AreAllActivePresentersSettled() =>
        FullscreenPopupTracker.AreAllActivePresentersSettled();

    public static bool IsSubMenuGeometrySettled(MenuFlyoutPresenter? presenter) =>
        FullscreenPopupTracker.IsSubMenuGeometrySettled(presenter);

    public static List<MenuFlyoutPresenter> SortPresentersHierarchically(List<MenuFlyoutPresenter> presenters, out Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> parentMap)
    {
        return SortPresentersHierarchically(presenters, out parentMap, out _);
    }

    private static List<MenuFlyoutPresenter> SortPresentersHierarchically(List<MenuFlyoutPresenter> presenters, out Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> parentMap, out Dictionary<MenuFlyoutPresenter, MenuFlyoutSubItem> subItemMap)
    {
        Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> map = new Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter>();
        parentMap = map;
        subItemMap = new Dictionary<MenuFlyoutPresenter, MenuFlyoutSubItem>();
        if (presenters == null || presenters.Count == 0)
        {
            return new List<MenuFlyoutPresenter>();
        }
        if (presenters.Count == 1)
        {
            return new List<MenuFlyoutPresenter>(presenters);
        }
        Dictionary<MenuFlyoutPresenter, HashSet<MenuFlyoutItemBase>> dictionary = new Dictionary<MenuFlyoutPresenter, HashSet<MenuFlyoutItemBase>>();
        Dictionary<MenuFlyoutPresenter, List<MenuFlyoutSubItem>> dictionary2 = new Dictionary<MenuFlyoutPresenter, List<MenuFlyoutSubItem>>();
        foreach (MenuFlyoutPresenter presenter in presenters)
        {
            HashSet<MenuFlyoutItemBase> hashSet = new HashSet<MenuFlyoutItemBase>();
            try
            {
                foreach (object item3 in presenter.Items)
                {
                    if (item3 is MenuFlyoutItemBase item)
                    {
                        hashSet.Add(item);
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            foreach (MenuFlyoutItemBase item4 in FindVisualChildren<MenuFlyoutItemBase>(presenter))
            {
                hashSet.Add(item4);
            }
            dictionary[presenter] = hashSet;
            List<MenuFlyoutSubItem> list = new List<MenuFlyoutSubItem>();
            foreach (MenuFlyoutItemBase item5 in hashSet)
            {
                if (item5 is MenuFlyoutSubItem item2)
                {
                    list.Add(item2);
                }
            }
            dictionary2[presenter] = list;
        }
        foreach (MenuFlyoutPresenter presenter2 in presenters)
        {
            foreach (MenuFlyoutSubItem item6 in dictionary2[presenter2])
            {
                foreach (MenuFlyoutPresenter presenter3 in presenters)
                {
                    if ((object)presenter2 == presenter3)
                    {
                        continue;
                    }
                    HashSet<MenuFlyoutItemBase> hashSet2 = dictionary[presenter3];
                    foreach (MenuFlyoutItemBase item7 in item6.Items)
                    {
                        if (hashSet2.Contains(item7))
                        {
                            map[presenter3] = presenter2;
                            subItemMap[presenter3] = item6;
                            break;
                        }
                    }
                }
            }
        }
        if (FlyoutHelper.LastExpandingSubItem != null)
        {
            var expSub = FlyoutHelper.LastExpandingSubItem;
            MenuFlyoutPresenter? expParent = (expSub.Parent as MenuFlyoutPresenter) ?? FlyoutHelper.FindVisualParent<MenuFlyoutPresenter>(expSub);
            if (expParent == null)
            {
                foreach (var p in presenters)
                {
                    if (dictionary2.TryGetValue(p, out var subList) && subList.Contains(expSub))
                    {
                        expParent = p;
                        break;
                    }
                }
            }
            if (expParent != null)
            {
                foreach (var p in presenters)
                {
                    if (!map.ContainsKey(p) && !ReferenceEquals(p, expParent) && !TransportBar.IsRootMenuPresenter(p))
                    {
                        map[p] = expParent;
                        subItemMap[p] = expSub;
                        break;
                    }
                }
            }
        }

        Dictionary<MenuFlyoutPresenter, int> inputOrder = new Dictionary<MenuFlyoutPresenter, int>(presenters.Count);
        for (int i = 0; i < presenters.Count; i++)
        {
            inputOrder[presenters[i]] = i;
        }
        Dictionary<MenuFlyoutPresenter, int> depths = new Dictionary<MenuFlyoutPresenter, int>();
        foreach (MenuFlyoutPresenter presenter4 in presenters)
        {
            depths[presenter4] = GetDepth(presenter4, new HashSet<MenuFlyoutPresenter>());
        }
        List<MenuFlyoutPresenter> list2 = new List<MenuFlyoutPresenter>(presenters);
        list2.Sort((MenuFlyoutPresenter a, MenuFlyoutPresenter b) =>
        {
            int num2 = depths[a];
            int num3 = depths[b];
            if (num2 != num3)
            {
                return num2.CompareTo(num3);
            }
            bool flag = TransportBar.IsRootMenuPresenter(a);
            bool flag2 = TransportBar.IsRootMenuPresenter(b);
            if (flag && !flag2)
            {
                return -1;
            }
            if (!flag && flag2)
            {
                return 1;
            }
            return inputOrder[a].CompareTo(inputOrder[b]);
        });
        MenuFlyoutPresenter rootPresenter = list2.FirstOrDefault(TransportBar.IsRootMenuPresenter) ?? list2[0];
        for (int num = 1; num < list2.Count; num++)
        {
            MenuFlyoutPresenter key = list2[num];
            if (!map.ContainsKey(key))
            {
                map[key] = rootPresenter;
            }
        }
        return list2;
        int GetDepth(MenuFlyoutPresenter p, HashSet<MenuFlyoutPresenter> visited)
        {
            if (!visited.Add(p))
            {
                return 0;
            }
            if (map.TryGetValue(p, out MenuFlyoutPresenter value))
            {
                return 1 + GetDepth(value, visited);
            }
            if (TransportBar.IsRootMenuPresenter(p))
            {
                return 0;
            }
            return 1;
        }
    }

    private sealed class PendingPopupOffsetAdjustment
    {
        public double PreShiftX;
        public double PreShiftY;
        public double TargetX;
        public double TargetY;
        public double ExpectedHOff;
        public double ExpectedVOff;
        public double ExpectedWidth;
        public double ExpectedHeight;
        public int WaitTicks;
    }

    private static readonly HashSet<MenuFlyoutPresenter> _pendingSizeHookPresenters = new HashSet<MenuFlyoutPresenter>();
    private static readonly ConditionalWeakTable<MenuFlyoutPresenter, object> _childSizeMonitorPresenters = new ConditionalWeakTable<MenuFlyoutPresenter, object>();
    private static readonly Dictionary<Popup, PendingPopupOffsetAdjustment> _pendingPopupShifts = new();

    private static void RevealChildPresenterSmoothly(MenuFlyoutPresenter presenter, bool cascadeLeft, bool animate)
    {
        if (presenter == null) return;
        ApplyFlyoutDropShadow(presenter);

        if (animate && IsAnimationEnabled)
        {
            try
            {
                VisualDiagnosticsHelper.EnableTranslation(presenter);
                var visual = ElementCompositionPreview.GetElementVisual(presenter);
                if (visual != null)
                {
                    var compositor = visual.Compositor;
                    VisualDiagnosticsHelper.SafeStopVisualAnimations(visual, presenter, "Opacity", "Scale", "Translation");

                    var easeDecelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.3f, 1.0f));
                    var entranceDuration = TimeSpan.FromMilliseconds(120);

                    float w = (float)presenter.ActualWidth;
                    float h = (float)presenter.ActualHeight;
                    if (w <= 0 || h <= 0)
                    {
                        try
                        {
                            presenter.Measure(new Windows.Foundation.Size(500, 500));
                            w = (float)presenter.DesiredSize.Width;
                            h = (float)presenter.DesiredSize.Height;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                    if (w <= 0) w = 240f;
                    if (h <= 0) h = 200f;
                    visual.CenterPoint = new Vector3(w / 2f, h / 2f, 0f);

                    var opAnim = compositor.CreateScalarKeyFrameAnimation();
                    opAnim.Duration = entranceDuration;
                    opAnim.InsertKeyFrame(0.0f, 0.0f);
                    opAnim.InsertKeyFrame(1.0f, 1.0f, easeDecelerate);

                    var scAnim = compositor.CreateVector3KeyFrameAnimation();
                    scAnim.Duration = entranceDuration;
                    bool isLumen = IsFullscreenLumenActive;
                    float startScale = isLumen ? 1.0f : 0.96f;
                    scAnim.InsertKeyFrame(0.0f, new Vector3(startScale, startScale, 1.0f));
                    scAnim.InsertKeyFrame(1.0f, Vector3.One, easeDecelerate);

                    var transAnim = compositor.CreateVector3KeyFrameAnimation();
                    transAnim.Duration = entranceDuration;
                    float slideDist = isLumen ? 6f : 12f;
                    float startX = cascadeLeft ? slideDist : -slideDist;
                    transAnim.InsertKeyFrame(0.0f, new Vector3(startX, 0f, 0f));
                    transAnim.InsertKeyFrame(1.0f, Vector3.Zero, easeDecelerate);

                    var batch = compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
                    batch.Completed += (s, e) =>
                    {
                        var dq = presenter.DispatcherQueue ?? App.MainDispatcher;
                        dq?.TryEnqueue(() =>
                        {
                            try
                            {
                                VisualDiagnosticsHelper.SetTranslationEnabled(presenter, visual, false);
                                visual.Scale = Vector3.One;
                                visual.Opacity = 1.0f;
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        });
                    };

                    presenter.Opacity = 1.0;
                    presenter.IsHitTestVisible = true;
                    visual.StartAnimation("Opacity", opAnim);
                    visual.StartAnimation("Scale", scAnim);
                    visual.StartAnimation("Translation", transAnim);
                    batch.End();
                    return;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        try
        {
            var v = ElementCompositionPreview.GetElementVisual(presenter);
            if (v != null)
            {
                VisualDiagnosticsHelper.SafeStopVisualAnimations(v, presenter, "Opacity", "Scale", "Translation");
                VisualDiagnosticsHelper.SetTranslationEnabled(presenter, v, false);
                v.Opacity = 1.0f;
                v.Scale = Vector3.One;
            }
            else
            {
                VisualDiagnosticsHelper.SetTranslationEnabled(presenter, null, false);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (presenter.Opacity != 1.0)
        {
            presenter.Opacity = 1.0;
        }
    }

    private static void AdjustCascadingSubMenuGaps(List<MenuFlyoutPresenter> rawPresenters, XamlRoot xamlRoot, Dictionary<MenuFlyoutPresenter, Popup>? popupMap = null)
    {
        if (xamlRoot == null || xamlRoot.Content == null || rawPresenters == null || rawPresenters.Count == 0)
        {
            return;
        }
        try
        {
            double smallSubMenuGap = IsFullscreenLumenActive ? 8.0 : 2.0;
            const double minSubMenuSeparation = 1.0;
            const double screenEdgeMargin = 8.0;
            double rootW = xamlRoot.Size.Width;
            double rootH = xamlRoot.Size.Height;
            double scale = xamlRoot.RasterizationScale > 0.0 ? xamlRoot.RasterizationScale : 1.0;
            double uniformGap = Math.Max(1.0, Math.Round(smallSubMenuGap * scale, MidpointRounding.AwayFromZero)) / scale;
            double pixelTolerance = 0.5 / scale + 0.05;
            static double SnapToPixel(double value, double rasterScale) =>
                Math.Round(value * rasterScale, MidpointRounding.AwayFromZero) / rasterScale;

            List<MenuFlyoutPresenter> list = SortPresentersHierarchically(rawPresenters, out Dictionary<MenuFlyoutPresenter, MenuFlyoutPresenter> parentMap, out Dictionary<MenuFlyoutPresenter, MenuFlyoutSubItem> subItemMap);
            SyncActiveParentSubItemHighlights(subItemMap);
            var resolvedRects = new Dictionary<MenuFlyoutPresenter, Rect>();
            var shiftedPresenters = new List<MenuFlyoutPresenter>();
            bool anyPopupShifted = false;
            for (int i = 0; i < list.Count; i++)
            {
                MenuFlyoutPresenter presenter = list[i];
                FlyoutHelper.ProcessSubMenuItems(presenter.Items);

                int presenterDepth = 0;
                MenuFlyoutPresenter walkPresenter = presenter;
                while (parentMap.TryGetValue(walkPresenter, out var parentNode) && parentNode != null)
                {
                    presenterDepth++;
                    walkPresenter = parentNode;
                }

                bool isFullscreen = IsFullscreenPresentationActive;
                parentMap.TryGetValue(presenter, out var directParentPresenter);
                if (isFullscreen)
                {
                    ApplyFullscreenThemeShadow(presenter, directParentPresenter);
                }

                // Clear any legacy RenderTransform; reposition colliding or gapped child menus using Popup offsets so hit-testing moves cleanly.
                if (presenter.RenderTransform != null)
                {
                    presenter.RenderTransform = null;
                }
                if (isFullscreen && presenter.Translation != Vector3.Zero)
                {
                    presenter.Translation = Vector3.Zero;
                }
                if (!presenter.IsHitTestVisible)
                {
                    presenter.IsHitTestVisible = true;
                }

                Popup? ownerPopup = null;
                popupMap?.TryGetValue(presenter, out ownerPopup);
                if (isFullscreen && ownerPopup != null && ownerPopup.ChildTransitions != null && ownerPopup.ChildTransitions.Count > 0)
                {
                    ownerPopup.ChildTransitions.Clear();
                }
                bool canRepositionInTree = isFullscreen;
                if (!canRepositionInTree)
                {
                    bool isChildSubMenu = presenterDepth >= 1 && directParentPresenter != null;
                    if (presenter.IsLoaded && presenter.ActualWidth > 1.0 && presenter.ActualHeight > 1.0)
                    {
                        try
                        {
                            Point rootOrigin = presenter.TransformToVisual(null).TransformPoint(new Point(0, 0));
                            Rect rootRect = new Rect(rootOrigin.X, rootOrigin.Y, presenter.ActualWidth, presenter.ActualHeight);
                            resolvedRects[presenter] = rootRect;
                            _settledMenuRects[presenter] = rootRect;
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                        if (isChildSubMenu && !_settledSubMenuPresenters.Contains(presenter))
                        {
                            bool cascadeLeft = false;
                            if (directParentPresenter != null)
                            {
                                try
                                {
                                    Point childPt = presenter.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                    Point parentPt = directParentPresenter.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                    cascadeLeft = childPt.X < parentPt.X;
                                }
                                catch
                                {
                                    cascadeLeft = FlyoutHelper.LastExpandingParentCascadedLeft;
                                }
                            }
                            RevealChildPresenterSmoothly(presenter, cascadeLeft: cascadeLeft, animate: true);
                        }
                        else if (presenter.Opacity != 1.0)
                        {
                            presenter.Opacity = 1.0;
                            presenter.IsHitTestVisible = true;
                        }

                        _settledSubMenuPresenters.Add(presenter);
                        if (ownerPopup != null)
                        {
                            _popupShiftCounts.Remove(ownerPopup);
                        }
                        _pendingSizeHookPresenters.Remove(presenter);
                    }
                    else
                    {
                        if (isChildSubMenu && !_settledSubMenuPresenters.Contains(presenter))
                        {
                            if (presenter.Opacity != 0.0)
                            {
                                presenter.Opacity = 0.0;
                            }
                        }
                        else if (presenter.Opacity != 1.0)
                        {
                            presenter.Opacity = 1.0;
                            presenter.IsHitTestVisible = true;
                        }

                        if (_pendingSizeHookPresenters.Add(presenter))
                        {
                            RoutedEventHandler? rootLoadedHandler = null;
                            rootLoadedHandler = (_, _) =>
                            {
                                presenter.Loaded -= rootLoadedHandler;
                                _pendingSizeHookPresenters.Remove(presenter);
                                ProcessFullscreenPopups();
                            };
                            presenter.Loaded += rootLoadedHandler;
                        }
                    }
                    continue;
                }

                bool isChildMenu = presenterDepth >= 1 && directParentPresenter != null;
                if (isChildMenu && !_childSizeMonitorPresenters.TryGetValue(presenter, out _))
                {
                    _childSizeMonitorPresenters.Add(presenter, true);
                    presenter.SizeChanged += (s, args) =>
                    {
                        if (args.NewSize.Width > 1.0 && args.NewSize.Height > 1.0)
                        {
                            _settledSubMenuPresenters.Remove(presenter);
                            _pendingSizeHookPresenters.Remove(presenter);
                            ProcessFullscreenPopups();
                        }
                    };
                }

                double w = presenter.ActualWidth;
                double h = presenter.ActualHeight;
                bool canMeasurePopupPreLoad = isChildMenu &&
                                              directParentPresenter != null &&
                                              ownerPopup != null &&
                                              ownerPopup.ShouldConstrainToRootBounds;
                if (w <= 1.0 || h <= 1.0 || (!presenter.IsLoaded && !canMeasurePopupPreLoad))
                {
                    if (isChildMenu && !_settledSubMenuPresenters.Contains(presenter))
                    {
                        if (presenter.Opacity != 0.0)
                        {
                            presenter.Opacity = 0.0;
                        }
                        if (_pendingSizeHookPresenters.Add(presenter))
                        {
                            RoutedEventHandler? loadedHandler = null;
                            loadedHandler = (s, args) =>
                            {
                                presenter.Loaded -= loadedHandler;
                                _pendingSizeHookPresenters.Remove(presenter);
                                ProcessFullscreenPopups();
                            };
                            presenter.Loaded += loadedHandler;

                            SizeChangedEventHandler? sizeHandler = null;
                            sizeHandler = (s, args) =>
                            {
                                if (args.NewSize.Width > 1.0 && args.NewSize.Height > 1.0)
                                {
                                    presenter.SizeChanged -= sizeHandler;
                                    _pendingSizeHookPresenters.Remove(presenter);
                                    ProcessFullscreenPopups();
                                }
                            };
                            presenter.SizeChanged += sizeHandler;
                        }
                    }
                    else if (!isChildMenu && presenter.Opacity != 1.0)
                    {
                        presenter.Opacity = 1.0;
                        presenter.IsHitTestVisible = true;
                        presenter.IsHitTestVisible = true;
                    }
                    continue;
                }

                if (!presenter.IsLoaded)
                {
                    if (_pendingSizeHookPresenters.Add(presenter))
                    {
                        RoutedEventHandler? preLoadHandler = null;
                        preLoadHandler = (_, _) =>
                        {
                            presenter.Loaded -= preLoadHandler;
                            _pendingSizeHookPresenters.Remove(presenter);
                            ProcessFullscreenPopups();
                        };
                        presenter.Loaded += preLoadHandler;
                    }
                }
                else
                {
                    _pendingSizeHookPresenters.Remove(presenter);
                }

                double localOffsetX = 0.0;
                double localOffsetY = 0.0;
                if (ownerPopup != null && ownerPopup.Child is UIElement popupChildEl && !ReferenceEquals(popupChildEl, presenter))
                {
                    try
                    {
                        Point rel = presenter.TransformToVisual(popupChildEl).TransformPoint(new Point(0, 0));
                        localOffsetX = rel.X;
                        localOffsetY = rel.Y;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                Point? committedOrigin = null;
                if (presenter.IsLoaded)
                {
                    try
                    {
                        var pt = presenter.TransformToVisual(null).TransformPoint(new Point(0, 0));
                        if (pt.X > 2.0 || pt.Y > 2.0)
                        {
                            committedOrigin = pt;
                        }
                    }
                    catch
                    {
                        if (presenter.Opacity != 1.0)
                        {
                            presenter.Opacity = 1.0;
                            presenter.IsHitTestVisible = true;
                        }
                        _settledSubMenuPresenters.Add(presenter);
                        if (ownerPopup != null)
                        {
                            _popupShiftCounts.Remove(ownerPopup);
                        }
                        continue;
                    }
                }

                if (isChildMenu && ownerPopup != null && (ownerPopup.HorizontalOffset > rootW || ownerPopup.VerticalOffset > rootH))
                {
                    ownerPopup.HorizontalOffset = 0.0;
                    ownerPopup.VerticalOffset = 0.0;
                }

                bool wasHiddenBeforePass = presenter.Opacity < 0.99;
                bool presenterShiftedThisPass = false;
                Rect curRect;
                bool isCommittedOriginValid = committedOrigin.HasValue && (!isChildMenu || committedOrigin.Value.X > screenEdgeMargin + 2.0);
                if (isCommittedOriginValid)
                {
                    curRect = new Rect(committedOrigin!.Value.X, committedOrigin.Value.Y, w, h);
                }
                else if (ownerPopup != null && (ownerPopup.HorizontalOffset > screenEdgeMargin + 2.0 || ownerPopup.VerticalOffset > screenEdgeMargin + 2.0))
                {
                    double popupCurX = ownerPopup.HorizontalOffset + localOffsetX;
                    double popupCurY = ownerPopup.VerticalOffset + localOffsetY;
                    curRect = new Rect(popupCurX, popupCurY, w, h);
                }
                else if (!isChildMenu && ownerPopup != null && isFullscreen &&
                         TransportBar.TryGetRootMenuPlacement(presenter, w, h, rootW, screenEdgeMargin, out double rLeft, out double rTop))
                {
                    if (presenter.Opacity != 0.0)
                    {
                        presenter.Opacity = 0.0;
                    }
                    ownerPopup.HorizontalOffset = rLeft;
                    ownerPopup.VerticalOffset = rTop;
                    curRect = new Rect(rLeft, rTop, w, h);
                    _popupShiftCounts[ownerPopup] = 1;
                    _pendingPopupShifts[ownerPopup] = new PendingPopupOffsetAdjustment
                    {
                        PreShiftX = 0,
                        PreShiftY = 0,
                        TargetX = rLeft,
                        TargetY = rTop,
                        ExpectedHOff = rLeft,
                        ExpectedVOff = rTop,
                        ExpectedWidth = w,
                        ExpectedHeight = h,
                        WaitTicks = 0
                    };
                    anyPopupShifted = true;
                    presenterShiftedThisPass = true;
                    shiftedPresenters.Add(presenter);
                }
                else if (isChildMenu && directParentPresenter != null)
                {
                    double curPopupX = committedOrigin?.X ?? (ownerPopup?.HorizontalOffset ?? 0.0);
                    double curPopupY = committedOrigin?.Y ?? (ownerPopup?.VerticalOffset ?? 0.0);
                    curRect = new Rect(curPopupX, curPopupY, w, h);
                }
                else
                {
                    curRect = new Rect(rootW - w - screenEdgeMargin, screenEdgeMargin, w, h);
                }

                bool childCascadedLeft = false;
                if (isChildMenu && directParentPresenter != null && ownerPopup != null)
                {
                    bool waitingPendingLayout = false;
                    if (_pendingPopupShifts.TryGetValue(ownerPopup, out var pending))
                    {
                        bool offsetsStillMatch = Math.Abs(ownerPopup.HorizontalOffset - pending.ExpectedHOff) < 0.5 &&
                                                 Math.Abs(ownerPopup.VerticalOffset - pending.ExpectedVOff) < 0.5;
                        bool sizeMatches = Math.Abs(w - pending.ExpectedWidth) <= 0.5 &&
                                           Math.Abs(h - pending.ExpectedHeight) <= 0.5;
                        bool layoutCommitted = committedOrigin.HasValue &&
                                               Math.Abs(committedOrigin.Value.X - pending.TargetX) <= 1.0 &&
                                               Math.Abs(committedOrigin.Value.Y - pending.TargetY) <= 1.0;

                        if (offsetsStillMatch && sizeMatches && (!presenter.IsLoaded || !layoutCommitted) && pending.WaitTicks < 6)
                        {
                            // Popup.HorizontalOffset/VerticalOffset was just mutated; project target rect and wait for layout pass
                            // instead of re-shifting before TransformToVisual commits.
                            pending.WaitTicks++;
                            curRect = new Rect(pending.TargetX, pending.TargetY, w, h);
                            waitingPendingLayout = true;
                            anyPopupShifted = true;
                            presenterShiftedThisPass = true;
                            shiftedPresenters.Add(presenter);
                        }
                        else
                        {
                            _pendingPopupShifts.Remove(ownerPopup);
                        }
                    }

                    if (!waitingPendingLayout)
                    {
                        Rect parentRect = curRect;
                        bool hasParentRect = resolvedRects.TryGetValue(directParentPresenter, out parentRect) ||
                                             _settledMenuRects.TryGetValue(directParentPresenter, out parentRect);
                        if (!hasParentRect && directParentPresenter.IsLoaded)
                        {
                            try
                            {
                                Point pOrigin = directParentPresenter.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                if (directParentPresenter.ActualWidth > 1.0 && directParentPresenter.ActualHeight > 1.0 && (pOrigin.X > 2.0 || pOrigin.Y > 2.0))
                                {
                                    parentRect = new Rect(pOrigin.X, pOrigin.Y, directParentPresenter.ActualWidth, directParentPresenter.ActualHeight);
                                    hasParentRect = true;
                                }
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }

                        if (!hasParentRect || parentRect.Width <= 10.0 || parentRect.Height <= 10.0 || (parentRect.Left <= 2.0 && parentRect.Top <= 2.0))
                        {
                            // Parent rectangle is not yet laid out with valid non-zero origin; skip shifting child relative to it.
                            resolvedRects[presenter] = curRect;
                            _settledMenuRects[presenter] = curRect;
                            continue;
                        }

                        if (hasParentRect)
                        {
                            var existingRects = new List<Rect>();
                            var visitedAncestors = new HashSet<MenuFlyoutPresenter>();
                            MenuFlyoutPresenter? ancestor = directParentPresenter;
                            while (ancestor != null && visitedAncestors.Add(ancestor))
                            {
                                if (resolvedRects.TryGetValue(ancestor, out var ancestorRect) ||
                                    _settledMenuRects.TryGetValue(ancestor, out ancestorRect))
                                {
                                    existingRects.Add(ancestorRect);
                                }
                                parentMap.TryGetValue(ancestor, out ancestor);
                            }

                            double preferredY = (curRect.Top > screenEdgeMargin + 2.0) ? curRect.Top : parentRect.Top;
                            MenuFlyoutSubItem? triggerItem = null;
                            if (subItemMap != null && subItemMap.TryGetValue(presenter, out triggerItem) && triggerItem != null)
                            {
                            }
                            else if (FlyoutHelper.LastExpandingSubItem != null)
                            {
                                triggerItem = FlyoutHelper.LastExpandingSubItem;
                            }

                            if (triggerItem != null && triggerItem.IsLoaded)
                            {
                                try
                                {
                                    Point ptItem = triggerItem.TransformToVisual(null).TransformPoint(new Point(0, 0));
                                    if (ptItem.Y > 2.0)
                                    {
                                        preferredY = ptItem.Y;
                                    }
                                }
                                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            }

                            childCascadedLeft = curRect.Left > screenEdgeMargin + 2.0
                                ? (curRect.Left < parentRect.Left - 2.0)
                                : FlyoutHelper.LastExpandingParentCascadedLeft;
                            if (parentMap.TryGetValue(directParentPresenter, out var grandParent) && grandParent != null &&
                                (resolvedRects.TryGetValue(grandParent, out var gpRect) || _settledMenuRects.TryGetValue(grandParent, out gpRect)))
                            {
                                childCascadedLeft = parentRect.Left < gpRect.Left - 2.0;
                            }

                            double targetY = SnapToPixel(CalculateSubMenuPlacementY(preferredY, h, rootH, screenEdgeMargin), scale);
                            double candidateLeft = curRect.Left > screenEdgeMargin + 2.0 ? curRect.Left : (parentRect.Right + uniformGap);
                            double targetX = SnapToPixel(CalculateSubMenuPlacementX(parentRect, w, candidateLeft, targetY, h, existingRects, rootW, screenEdgeMargin, uniformGap, childCascadedLeft), scale);

                            bool collides = false;
                            for (int rIdx = 0; rIdx < existingRects.Count; rIdx++)
                            {
                                Rect er = existingRects[rIdx];
                                bool xOverlap = !(curRect.Right <= er.Left - minSubMenuSeparation || curRect.Left >= er.Right + minSubMenuSeparation);
                                bool yOverlap = !(curRect.Bottom <= er.Top || curRect.Top >= er.Bottom);
                                if (xOverlap && yOverlap)
                                {
                                    collides = true;
                                    break;
                                }
                            }

                            bool outOfBounds = (rootW > 16.0 && (curRect.Left < screenEdgeMargin || curRect.Right > rootW - screenEdgeMargin)) ||
                                               (rootH > 16.0 && (curRect.Top < screenEdgeMargin || curRect.Bottom > rootH - screenEdgeMargin));

                            double curPopupX = (ownerPopup != null && ownerPopup.HorizontalOffset > screenEdgeMargin + 2.0)
                                ? (ownerPopup.HorizontalOffset + localOffsetX)
                                : curRect.Left;
                            double curPopupY = (ownerPopup != null && ownerPopup.VerticalOffset > screenEdgeMargin + 2.0)
                                ? (ownerPopup.VerticalOffset + localOffsetY)
                                : curRect.Top;
                            double deltaX = targetX - curPopupX;
                            double deltaY = targetY - curPopupY;
                            bool needsAdjacentTightening = Math.Abs(deltaX) > pixelTolerance || Math.Abs(deltaY) > pixelTolerance;

                            int shiftCount = 0;
                            if (ownerPopup != null)
                            {
                                _popupShiftCounts.TryGetValue(ownerPopup, out shiftCount);
                            }
                            if (ownerPopup != null && (collides || outOfBounds || needsAdjacentTightening) && shiftCount < 4)
                            {
                                if (Math.Abs(deltaX) > pixelTolerance || Math.Abs(deltaY) > pixelTolerance)
                                {
                                    // Keep freshly positioned child menu hidden until Popup offsets commit in layout.
                                    if (presenter.Opacity != 0.0)
                                    {
                                        presenter.Opacity = 0.0;
                                    }
                                    double nextHOff = ownerPopup.HorizontalOffset + deltaX;
                                    double nextVOff = ownerPopup.VerticalOffset + deltaY;
                                    _pendingPopupShifts[ownerPopup] = new PendingPopupOffsetAdjustment
                                    {
                                        PreShiftX = curRect.Left,
                                        PreShiftY = curRect.Top,
                                        TargetX = targetX,
                                        TargetY = targetY,
                                        ExpectedHOff = nextHOff,
                                        ExpectedVOff = nextVOff,
                                        ExpectedWidth = w,
                                        ExpectedHeight = h,
                                        WaitTicks = 0
                                    };
                                    if (Math.Abs(deltaX) > pixelTolerance)
                                    {
                                        ownerPopup.HorizontalOffset += deltaX;
                                    }
                                    if (Math.Abs(deltaY) > pixelTolerance)
                                    {
                                        ownerPopup.VerticalOffset += deltaY;
                                    }
                                    _popupShiftCounts[ownerPopup] = shiftCount + 1;
                                    curRect = new Rect(targetX, targetY, w, h);
                                    anyPopupShifted = true;
                                    presenterShiftedThisPass = true;
                                    shiftedPresenters.Add(presenter);
                                    EventHandler<object>? settleLayoutHandler = null;
                                    settleLayoutHandler = (_, _) =>
                                      {
                                          presenter.LayoutUpdated -= settleLayoutHandler;
                                          ProcessFullscreenPopups();
                                      };
                                    presenter.LayoutUpdated += settleLayoutHandler;
                                }
                            }
                        }
                    }
                }

                resolvedRects[presenter] = curRect;
                _settledMenuRects[presenter] = curRect;

                if (!presenter.IsLoaded)
                {
                    continue;
                }

                if (!presenterShiftedThisPass)
                {
                    ApplyFlyoutDropShadow(presenter);
                    if (isChildMenu)
                    {
                        RevealChildPresenterSmoothly(presenter, cascadeLeft: childCascadedLeft, animate: wasHiddenBeforePass && !_settledSubMenuPresenters.Contains(presenter));
                    }
                    else
                    {
                        if (presenter.Opacity != 1.0)
                        {
                            presenter.Opacity = 1.0;
                            presenter.IsHitTestVisible = true;
                        }
                        presenter.IsHitTestVisible = true;
                    }
                    _settledSubMenuPresenters.Add(presenter);
                    if (ownerPopup != null)
                    {
                        _popupShiftCounts.Remove(ownerPopup);
                    }
                }
            }
            if (anyPopupShifted)
            {
                HookRenderingWatcher();
                App.MainWindowInstance?.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    ProcessFullscreenPopups();
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AdjustCascadingSubMenuGaps] Error: {ex.Message}");
        }
    }

    private sealed class FlyoutBorderShadowHost
    {
        public Microsoft.UI.Composition.ContainerVisual Container { get; }
        public Microsoft.UI.Composition.SpriteVisual Top { get; }
        public Microsoft.UI.Composition.SpriteVisual Bottom { get; }
        public Microsoft.UI.Composition.SpriteVisual Left { get; }
        public Microsoft.UI.Composition.SpriteVisual Right { get; }

        public FlyoutBorderShadowHost(
            Microsoft.UI.Composition.ContainerVisual container,
            Microsoft.UI.Composition.SpriteVisual top,
            Microsoft.UI.Composition.SpriteVisual bottom,
            Microsoft.UI.Composition.SpriteVisual left,
            Microsoft.UI.Composition.SpriteVisual right)
        {
            Container = container;
            Top = top;
            Bottom = bottom;
            Left = left;
            Right = right;
        }

        public void UpdateSizes(float width, float height)
        {
            if (width <= 0 || height <= 0) return;
            Top.Size = new Vector2(width, 2f);
            Bottom.Size = new Vector2(width, 2f);
            Bottom.Offset = new Vector3(0f, Math.Max(0f, height - 2f), 0f);
            Left.Size = new Vector2(2f, height);
            Right.Size = new Vector2(2f, height);
            Right.Offset = new Vector3(Math.Max(0f, width - 2f), 0f, 0f);
        }
    }

    private static readonly ConditionalWeakTable<UIElement, FlyoutBorderShadowHost> _presenterDropShadows = new();

    public static void ApplyFlyoutDropShadow(UIElement? element)
    {
        if (element == null) return;
        try
        {
            if (!ShouldConstrainFlyoutToRootBounds())
            {
                ElementCompositionPreview.SetElementChildVisual(element, null);
                if (element is Border b)
                {
                    b.Shadow = null;
                    b.Translation = Vector3.Zero;
                }
                else if (element is FrameworkElement fe)
                {
                    var layoutRoot = FindVisualChildByName<Border>(fe, "LayoutRoot");
                    if (layoutRoot != null)
                    {
                        layoutRoot.Shadow = null;
                        layoutRoot.Translation = Vector3.Zero;
                    }
                }
                return;
            }

            bool isLightWindowed = !IsFullscreenPresentationActive && GetEffectiveElementTheme() == ElementTheme.Light;
            byte topAlpha = (byte)(isLightWindowed ? 48 : 120);
            byte bottomAlpha = (byte)(isLightWindowed ? 88 : 184);
            byte sideAlpha = (byte)(isLightWindowed ? 64 : 136);

            var hostVisual = ElementCompositionPreview.GetElementVisual(element);
            if (hostVisual == null) return;
            var compositor = hostVisual.Compositor;
            if (compositor == null) return;

            if (!_presenterDropShadows.TryGetValue(element, out var shadowHost))
            {
                var shadowContainer = compositor.CreateContainerVisual();

                var topVisual = compositor.CreateSpriteVisual();
                var bottomVisual = compositor.CreateSpriteVisual();
                var leftVisual = compositor.CreateSpriteVisual();
                var rightVisual = compositor.CreateSpriteVisual();

                // Top border shadow (subtle upward glow)
                var dropTop = compositor.CreateDropShadow();
                dropTop.BlurRadius = 20f;
                dropTop.Offset = new Vector3(0, -4f, 0);
                dropTop.Color = Windows.UI.Color.FromArgb(topAlpha, 0, 0, 0);
                topVisual.Shadow = dropTop;

                // Bottom border shadow (primary elevation drop)
                var dropBottom = compositor.CreateDropShadow();
                dropBottom.BlurRadius = 32f;
                dropBottom.Offset = new Vector3(0, 10f, 0);
                dropBottom.Color = Windows.UI.Color.FromArgb(bottomAlpha, 0, 0, 0);
                bottomVisual.Shadow = dropBottom;

                // Left border shadow
                var dropLeft = compositor.CreateDropShadow();
                dropLeft.BlurRadius = 24f;
                dropLeft.Offset = new Vector3(-6f, 4f, 0);
                dropLeft.Color = Windows.UI.Color.FromArgb(sideAlpha, 0, 0, 0);
                leftVisual.Shadow = dropLeft;

                // Right border shadow
                var dropRight = compositor.CreateDropShadow();
                dropRight.BlurRadius = 24f;
                dropRight.Offset = new Vector3(6f, 4f, 0);
                dropRight.Color = Windows.UI.Color.FromArgb(sideAlpha, 0, 0, 0);
                rightVisual.Shadow = dropRight;

                shadowContainer.Children.InsertAtTop(topVisual);
                shadowContainer.Children.InsertAtTop(bottomVisual);
                shadowContainer.Children.InsertAtTop(leftVisual);
                shadowContainer.Children.InsertAtTop(rightVisual);

                // Dynamic GPU Expression Animations binding border casters to host bounds
                var bindSize = compositor.CreateExpressionAnimation("hostVisual.Size");
                bindSize.SetReferenceParameter("hostVisual", hostVisual);
                shadowContainer.StartAnimation("Size", bindSize);

                var bindSizeX = compositor.CreateExpressionAnimation("Vector2(hostVisual.Size.X, 2f)");
                bindSizeX.SetReferenceParameter("hostVisual", hostVisual);
                topVisual.StartAnimation("Size", bindSizeX);
                bottomVisual.StartAnimation("Size", bindSizeX);

                var bindBottomOffset = compositor.CreateExpressionAnimation("Vector3(0f, Max(0f, hostVisual.Size.Y - 2f), 0f)");
                bindBottomOffset.SetReferenceParameter("hostVisual", hostVisual);
                bottomVisual.StartAnimation("Offset", bindBottomOffset);

                var bindSizeY = compositor.CreateExpressionAnimation("Vector2(2f, hostVisual.Size.Y)");
                bindSizeY.SetReferenceParameter("hostVisual", hostVisual);
                leftVisual.StartAnimation("Size", bindSizeY);
                rightVisual.StartAnimation("Size", bindSizeY);

                var bindRightOffset = compositor.CreateExpressionAnimation("Vector3(Max(0f, hostVisual.Size.X - 2f), 0f, 0f)");
                bindRightOffset.SetReferenceParameter("hostVisual", hostVisual);
                rightVisual.StartAnimation("Offset", bindRightOffset);

                shadowHost = new FlyoutBorderShadowHost(shadowContainer, topVisual, bottomVisual, leftVisual, rightVisual);

                if (element is FrameworkElement fe)
                {
                    void SyncSize()
                    {
                        float w = (float)fe.ActualWidth;
                        float h = (float)fe.ActualHeight;
                        if (w <= 0f && fe.DesiredSize.Width > 0) w = (float)fe.DesiredSize.Width;
                        if (h <= 0f && fe.DesiredSize.Height > 0) h = (float)fe.DesiredSize.Height;
                        if (w > 0f && h > 0f)
                        {
                            hostVisual.Size = new Vector2(w, h);
                            shadowHost.UpdateSizes(w, h);
                        }
                    }

                    SyncSize();

                    fe.SizeChanged += (s, e) =>
                    {
                        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
                        {
                            float nw = (float)e.NewSize.Width;
                            float nh = (float)e.NewSize.Height;
                            hostVisual.Size = new Vector2(nw, nh);
                            shadowHost.UpdateSizes(nw, nh);
                        }
                    };

                    if (!fe.IsLoaded)
                    {
                        fe.Loaded += (s, e) => SyncSize();
                    }
                }

                ElementCompositionPreview.SetElementChildVisual(element, shadowContainer);
                _presenterDropShadows.Add(element, shadowHost);
            }
            else if (element is FrameworkElement fe && fe.ActualWidth > 0 && fe.ActualHeight > 0)
            {
                float w = (float)fe.ActualWidth;
                float h = (float)fe.ActualHeight;
                hostVisual.Size = new Vector2(w, h);
                shadowHost.UpdateSizes(w, h);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApplyFlyoutDropShadow] Error: {ex.Message}");
        }
    }

    public static void ApplyFullscreenThemeShadow(UIElement? element, UIElement? parentPresenter = null)
    {
        if (element == null) return;
        try
        {
            ApplyFlyoutDropShadow(element);
            if (IsFullscreenLumenActive)
            {
                // Avoid stacking a second full-perimeter ThemeShadow on top of ApplyFlyoutDropShadow over live video
                if (element.Translation != Vector3.Zero)
                {
                    element.Translation = Vector3.Zero;
                }
                return;
            }

            Border? layoutRoot = (element as Border)
                ?? (element is FrameworkElement fe ? FindVisualChildByName<Border>(fe, "LayoutRoot") : null);
            if (layoutRoot == null)
            {
                if (element is Control)
                {
                    if (element.Translation != Vector3.Zero)
                    {
                        element.Translation = Vector3.Zero;
                    }
                    return;
                }
                if (element.Translation != Vector3.Zero)
                {
                    element.Translation = Vector3.Zero;
                }
                return;
            }

            if (layoutRoot.Translation != Vector3.Zero)
            {
                layoutRoot.Translation = Vector3.Zero;
            }

            if (_shadowConnectedRoots.TryGetValue(layoutRoot, out _))
            {
                return;
            }

            Grid? shadowCastGrid = (element is FrameworkElement fe2 ? FindVisualChildByName<Grid>(fe2, "ShadowCastGrid") : null)
                ?? (VisualTreeHelper.GetParent(layoutRoot) is DependencyObject parentObj ? FindVisualChildByName<Grid>(parentObj, "ShadowCastGrid") : null);

            if (shadowCastGrid == null ||
                ReferenceEquals(shadowCastGrid, layoutRoot) ||
                IsDescendantOrSelf(shadowCastGrid, layoutRoot) ||
                IsDescendantOrSelf(layoutRoot, shadowCastGrid))
            {
                return;
            }

            var shadow = layoutRoot.Shadow as ThemeShadow ?? new ThemeShadow();
            if (!ReferenceEquals(layoutRoot.Shadow, shadow))
            {
                layoutRoot.Shadow = shadow;
            }

            void TryConnectShadowReceiver()
            {
                try
                {
                    if (_shadowConnectedRoots.TryGetValue(layoutRoot, out _))
                    {
                        return;
                    }
                    if (!layoutRoot.IsLoaded || !shadowCastGrid.IsLoaded ||
                        layoutRoot.XamlRoot == null || shadowCastGrid.XamlRoot != layoutRoot.XamlRoot ||
                        IsDescendantOrSelf(shadowCastGrid, layoutRoot) ||
                        IsDescendantOrSelf(layoutRoot, shadowCastGrid))
                    {
                        return;
                    }

                    bool alreadyAdded = false;
                    foreach (var r in shadow.Receivers)
                    {
                        if (ReferenceEquals(r, shadowCastGrid))
                        {
                            alreadyAdded = true;
                            break;
                        }
                    }
                    if (!alreadyAdded)
                    {
                        shadow.Receivers.Add(shadowCastGrid);
                    }
                    _shadowConnectedRoots.AddOrUpdate(layoutRoot, shadow);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[ApplyFullscreenThemeShadow] Receiver connect error: {ex.Message}");
                }
            }

            if (layoutRoot.IsLoaded && shadowCastGrid.IsLoaded)
            {
                TryConnectShadowReceiver();
            }
            else if (!_shadowLoadHooked.TryGetValue(layoutRoot, out _))
            {
                _shadowLoadHooked.AddOrUpdate(layoutRoot, shadow);
                void OnElementLoaded(object s, RoutedEventArgs e)
                {
                    layoutRoot.Loaded -= OnElementLoaded;
                    shadowCastGrid.Loaded -= OnElementLoaded;
                    TryConnectShadowReceiver();
                }
                if (!layoutRoot.IsLoaded)
                {
                    layoutRoot.Loaded += OnElementLoaded;
                }
                if (!shadowCastGrid.IsLoaded)
                {
                    shadowCastGrid.Loaded += OnElementLoaded;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApplyFullscreenThemeShadow] Error: {ex.Message}");
        }
    }

    public static void StyleFullscreenPresenter(Control presenter, Brush? bgBrush = null, Brush? borderBrush = null)
    {
        if (presenter == null)
        {
            return;
        }

        ApplyFlyoutDropShadow(presenter);

        borderBrush ??= GetFullscreenControlsBorderBrush();
        Brush transparentBg = bgBrush ?? CreateFullscreenFlyoutBackgroundBrush();
        Thickness fsBorderThickness = GetFullscreenControlsBorderThickness();
        bool useFsDesktopAcrylic = ShouldUsePopupDesktopAcrylic((AppServices.Settings?.Current?.BackdropType).GetValueOrDefault(), isFullscreenVideo: true);
        FlyoutHelper.SyncPopupAcrylicBackdrop(presenter, useFsDesktopAcrylic);

        Border? layoutRoot = FindVisualChildByName<Border>(presenter, "LayoutRoot");
        if (layoutRoot == null)
        {
            var borders = FindVisualChildren<Border>(presenter);
            if (borders.Count == 0)
            {
                try
                {
                    presenter.ApplyTemplate();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                layoutRoot = FindVisualChildByName<Border>(presenter, "LayoutRoot");
                if (layoutRoot == null)
                {
                    borders = FindVisualChildren<Border>(presenter);
                }
            }
            if (layoutRoot == null && borders.Count > 0)
            {
                layoutRoot = borders[0];
            }
        }

        if (presenter.ActualTheme != ElementTheme.Dark && presenter.RequestedTheme != ElementTheme.Dark)
        {
            presenter.RequestedTheme = ElementTheme.Dark;
        }
        ApplyFullscreenWhiteForegroundResources(presenter);

        if (!ReferenceEquals(presenter.BorderBrush, borderBrush))
        {
            presenter.BorderBrush = borderBrush;
        }
        if (presenter.BorderThickness != fsBorderThickness)
        {
            presenter.BorderThickness = fsBorderThickness;
        }
        if (presenter.Translation != Vector3.Zero)
        {
            presenter.Translation = Vector3.Zero;
        }
        presenter.IsHitTestVisible = true;
        double targetCornerRadius = ResolveFullscreenPresenterCornerRadius(presenter, out _);
        if (presenter is FlyoutPresenter { CornerRadius: var cornerRadius } flyoutPresenter)
        {
            if (cornerRadius.TopLeft != targetCornerRadius)
            {
                flyoutPresenter.CornerRadius = new CornerRadius(targetCornerRadius);
            }
        }
        else if (presenter is MenuFlyoutPresenter { CornerRadius: var cornerRadius2 } menuFlyoutPresenter)
        {
            if (cornerRadius2.TopLeft != targetCornerRadius)
            {
                menuFlyoutPresenter.CornerRadius = new CornerRadius(targetCornerRadius);
            }
        }

        if (!ReferenceEquals(presenter.Background, transparentBg))
        {
            presenter.Background = transparentBg;
        }

        ApplyFullscreenThemeShadow(presenter);
        UpdatePresenterLumenRefraction(
            presenter,
            GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent
                && IsFullscreenPresentationActive
                && ((App.MainWindowInstance?.IsVideoPlaybackActive == true) || AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true));

        if (layoutRoot != null)
        {
            if (!ReferenceEquals(layoutRoot.Background, transparentBg))
            {
                layoutRoot.Background = transparentBg;
            }
            if (!ReferenceEquals(layoutRoot.BorderBrush, borderBrush))
            {
                layoutRoot.BorderBrush = borderBrush;
            }
            if (layoutRoot.BorderThickness != fsBorderThickness)
            {
                layoutRoot.BorderThickness = fsBorderThickness;
            }
            if (layoutRoot.CornerRadius.TopLeft != targetCornerRadius)
            {
                layoutRoot.CornerRadius = new CornerRadius(targetCornerRadius);
            }
            if (layoutRoot.Translation != Vector3.Zero)
            {
                layoutRoot.Translation = Vector3.Zero;
            }
            layoutRoot.IsHitTestVisible = true;
        }
        else
        {
            presenter.LayoutUpdated -= OnPresenterLayoutUpdated;
            presenter.LayoutUpdated += OnPresenterLayoutUpdated;
        }
        _styledFullscreenPresenters.Add(presenter);

        void OnPresenterLayoutUpdated(object? s, object e)
        {
            presenter.LayoutUpdated -= OnPresenterLayoutUpdated;
            ApplyFlyoutDropShadow(presenter);
            Brush effPresenterBg = CreateFullscreenFlyoutBackgroundBrush();
            Brush effectiveBorder = borderBrush ?? GetFullscreenControlsBorderBrush();
            Thickness effectiveThickness = GetFullscreenControlsBorderThickness();
            FlyoutHelper.SyncPopupAcrylicBackdrop(
                presenter,
                ShouldUsePopupDesktopAcrylic((AppServices.Settings?.Current?.BackdropType).GetValueOrDefault(), isFullscreenVideo: true));

            ApplyFullscreenWhiteForegroundResources(presenter);
            if (!ReferenceEquals(presenter.Background, effPresenterBg))
            {
                presenter.Background = effPresenterBg;
            }
            if (!ReferenceEquals(presenter.BorderBrush, effectiveBorder))
            {
                presenter.BorderBrush = effectiveBorder;
            }
            if (presenter.BorderThickness != effectiveThickness)
            {
                presenter.BorderThickness = effectiveThickness;
            }
            presenter.IsHitTestVisible = true;

            Border? root = FindVisualChildByName<Border>(presenter, "LayoutRoot");
            if (root == null)
            {
                var borders = FindVisualChildren<Border>(presenter);
                if (borders.Count > 0)
                {
                    root = borders[0];
                }
            }

            ApplyFullscreenThemeShadow(presenter);
            UpdatePresenterLumenRefraction(
                presenter,
                GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent
                    && IsFullscreenPresentationActive
                    && ((App.MainWindowInstance?.IsVideoPlaybackActive == true) || AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true));
            if (root != null)
            {
                if (!ReferenceEquals(root.Background, effPresenterBg))
                {
                    root.Background = effPresenterBg;
                }
                if (!ReferenceEquals(root.BorderBrush, effectiveBorder))
                {
                    root.BorderBrush = effectiveBorder;
                }
                if (root.BorderThickness != effectiveThickness)
                {
                    root.BorderThickness = effectiveThickness;
                }
                double updatedCornerRadius = ResolveFullscreenPresenterCornerRadius(presenter, out _);
                if (root.CornerRadius.TopLeft != updatedCornerRadius)
                {
                    root.CornerRadius = new CornerRadius(updatedCornerRadius);
                }
                if (root.Translation != Vector3.Zero)
                {
                    root.Translation = Vector3.Zero;
                }
                root.IsHitTestVisible = true;
            }
        }
    }

    internal static bool ResolveWindowedLumenPopupState(
        FrameworkElement? realizedPopupElement,
        FrameworkElement? anchorTarget,
        out ElementTheme effectiveTheme,
        out bool forceDarkSmokedGlass,
        out double readabilityLift) =>
        ResolveWindowedLumenPopupState(
            realizedPopupElement,
            anchorTarget,
            out effectiveTheme,
            out forceDarkSmokedGlass,
            out readabilityLift,
            out _);

    internal static bool ResolveWindowedLumenPopupState(
        FrameworkElement? realizedPopupElement,
        FrameworkElement? anchorTarget,
        out ElementTheme effectiveTheme,
        out bool forceDarkSmokedGlass,
        out double readabilityLift,
        out double minBlurRadiusDip)
    {
        AppThemeBackdrop backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
        bool isHighContrast = Services.Display.LumenVideoFrameService.IsHighContrastActive;
        bool isTransparencyEnabled = Services.Theme.SystemAccentProvider.IsTransparencyEnabled;
        bool isFullscreen = IsFullscreenPresentationActive;
        bool appIsLight = GetEffectiveElementTheme() == ElementTheme.Light;
        var preset = Services.Display.LumenVideoFrameService.Instance.ActiveLumenPreset;

        var probeMode = LumenPopupPolicy.PopupBackdropMode.ClearCrystal;
        _ = realizedPopupElement;
        _ = anchorTarget;

        var decision = LumenPopupPolicy.Resolve(
            backdrop,
            preset,
            isFullscreen,
            isHighContrast,
            isTransparencyEnabled,
            appIsLight,
            probeMode);
        effectiveTheme = decision.UseDarkTheme ? ElementTheme.Dark : ElementTheme.Light;
        forceDarkSmokedGlass = decision.ForceDarkSmokedGlass;
        readabilityLift = decision.ReadabilityLift;
        minBlurRadiusDip = decision.MinimumBlurRadiusDip;
        return decision.IsAdaptiveOverride;
    }

    internal static void OnWindowedPopupPresenterSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Control presenter &&
            !IsFullscreenPresentationActive &&
            (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen &&
            presenter.IsLoaded && presenter.ActualWidth > 1 && presenter.ActualHeight > 1)
        {
            ApplyPresenterInstanceTheme(
                presenter,
                GetEffectiveElementTheme(),
                presenter.Background,
                presenter.BorderBrush,
                presenter.BorderThickness);
        }
    }

    internal static void UpdatePresenterLumenRefraction(
        Control presenter,
        bool enable,
        bool forceDarkSmokedGlass = false,
        double readabilityLift = 0.0,
        double minimumBlurRadiusDip = 0.0)
    {
        if (presenter == null) return;
        try
        {
            Border? refractionHost = FindVisualChildByName<Border>(presenter, "LumenRefractionHost");
            if (refractionHost == null) return;

            if (enable)
            {
                LumenVariant targetVariant = IsFullscreenPresentationActive
                    ? (GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Acrylic ? LumenVariant.Acrylic : LumenVariant.Clear)
                    : LumenVariant.Clear;
                double targetRefractionScale = targetVariant == LumenVariant.Acrylic ? 0.0 : 1.0;
                bool targetSmoked = false;
                double targetLift = 0.0;
                double targetMinBlur = 0.0;

                double outerRadius = IsFullscreenLumenActive
                    ? ResolveFullscreenPresenterCornerRadius(presenter, out _)
                    : 8.0;
                bool useCapsule = IsFullscreenLumenActive &&
                    presenter is FlyoutPresenter &&
                    FindVisualChildByName<Grid>(presenter, "VolumeFlyoutContentGrid") != null;
                double borderInset = IsFullscreenPresentationActive
                    ? GetFullscreenControlsBorderThickness().Left
                    : GetLumenBorderThickness().Left;
                double lensCornerRadius = LumenGeometry.ComputeConcentricRadius(outerRadius, borderInset);
                refractionHost.CornerRadius = new CornerRadius(lensCornerRadius);
                if (refractionHost.Parent is Grid hostParentGrid)
                {
                    hostParentGrid.CornerRadius = new CornerRadius(lensCornerRadius);
                }

                Color tintColor = FlyoutHelper.GetLumenTintColor(presenter);
                if (refractionHost.Child is not Controls.LumenRefractionLens lens)
                {
                    lens = new Controls.LumenRefractionLens
                    {
                        LensCornerRadius = lensCornerRadius,
                        IsCapsuleShape = useCapsule,
                        MaterializeOnActivate = !IsFullscreenPresentationActive && targetVariant != LumenVariant.Acrylic,
                        Variant = targetVariant,
                        BlurScale = 1.0f,
                        RefractionScale = targetRefractionScale,
                        ForceDarkSmokedGlass = targetSmoked,
                        ReadabilityLift = targetLift,
                        MinimumBlurRadiusDip = targetMinBlur,
                        SemanticTintColor = tintColor
                    };
                    refractionHost.Child = lens;
                }
                else
                {
                    lens.LensCornerRadius = lensCornerRadius;
                    lens.IsCapsuleShape = useCapsule;
                    lens.MaterializeOnActivate = !IsFullscreenPresentationActive && targetVariant != LumenVariant.Acrylic;
                    lens.Variant = targetVariant;
                    lens.RefractionScale = targetRefractionScale;
                    lens.ForceDarkSmokedGlass = targetSmoked;
                    lens.ReadabilityLift = targetLift;
                    lens.MinimumBlurRadiusDip = targetMinBlur;
                    lens.SemanticTintColor = tintColor;
                }
                refractionHost.Visibility = Visibility.Visible;
                lens.InvalidateOriginCache();
                lens.SetActive(true);
                bool enablePresenterLegibility = !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                    IsFullscreenLumenActive;
                if (enablePresenterLegibility)
                {
                    ApplySampledPresenterLegibility(presenter);
                    ScheduleDeferredPresenterLegibility(presenter);
                }
                else
                {
                    LumenLegibilityHelper.ApplyPresenterTextLegibility(presenter, enable: false, darkInkOnBright: false);
                    bool keepChrome = ThemeChromePolicy.IsWindowedLumenChromeActive;
                    LumenAppTextStyler.ApplyOrRestore(presenter, enable: keepChrome, isFullscreenSurface: false);
                }
            }
            else
            {
                if (refractionHost.Child is Controls.LumenRefractionLens existingLens)
                {
                    existingLens.SetActive(false);
                }
                refractionHost.Visibility = Visibility.Collapsed;
                LumenLegibilityHelper.ApplyPresenterTextLegibility(presenter, enable: false, darkInkOnBright: false);
                LumenAppTextStyler.ApplyOrRestore(presenter, enable: false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[UpdatePresenterLumenRefraction] Handled: {ex.Message}");
        }
    }

    private static void ApplySampledPresenterLegibility(Control presenter, byte[]? bgra = null, Rect videoRect = default)
    {
        // Fullscreen Lumen uses static pure white ink + calibrated dual-layer black micro-halo
        // (zero jarring black↔white flipping, zero GPU GetPixelBytes() readbacks).
        if (presenter is MenuFlyoutPresenter)
        {
            LumenLegibilityHelper.ApplyMenuPresenterStaticWhiteLegibility(presenter);
            return;
        }
        LumenLegibilityHelper.ApplyPresenterTextLegibility(presenter, enable: true, darkInkOnBright: false);
    }

    private static void ScheduleDeferredPresenterLegibility(Control presenter)
    {
        int remainingLayoutPasses = 2;
        void OnRealized(object? s, object e)
        {
            remainingLayoutPasses--;
            if (remainingLayoutPasses <= 0)
            {
                presenter.LayoutUpdated -= OnRealized;
            }
            bool fsActive = !Services.Display.LumenVideoFrameService.IsHighContrastActive && IsFullscreenLumenActive;
            bool windowedLumen = !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                !IsFullscreenPresentationActive &&
                (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen;
            if (!fsActive)
            {
                presenter.LayoutUpdated -= OnRealized;
                LumenLegibilityHelper.ApplyPresenterTextLegibility(presenter, enable: false, darkInkOnBright: false);
                LumenAppTextStyler.ApplyOrRestore(presenter, enable: windowedLumen, isFullscreenSurface: false);
                return;
            }
            ApplySampledPresenterLegibility(presenter);
            LumenAppTextStyler.ApplyOrRestore(presenter, enable: true, isFullscreenSurface: true);
        }
        presenter.LayoutUpdated -= OnRealized;
        presenter.LayoutUpdated += OnRealized;
        presenter.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            bool fsActive = !Services.Display.LumenVideoFrameService.IsHighContrastActive && IsFullscreenLumenActive;
            bool windowedLumen = !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
                !IsFullscreenPresentationActive &&
                (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen;
            if (presenter.IsLoaded)
            {
                if (fsActive)
                {
                    ApplySampledPresenterLegibility(presenter);
                    LumenAppTextStyler.ApplyOrRestore(presenter, enable: true, isFullscreenSurface: true);
                }
                else
                {
                    LumenLegibilityHelper.ApplyPresenterTextLegibility(presenter, enable: false, darkInkOnBright: false);
                    LumenAppTextStyler.ApplyOrRestore(presenter, enable: windowedLumen, isFullscreenSurface: false);
                }
            }
        });
    }

    internal static void RefreshOpenFullscreenPopupLegibility(byte[] bgra, Rect videoRect)
    {
        if (!IsFullscreenLumenActive) return;
        try
        {
            foreach (var popup in _openPopups)
            {
                if (popup?.IsOpen != true || popup.Child == null) continue;
                if (popup.Child is Control directPresenter and (MenuFlyoutPresenter or FlyoutPresenter))
                {
                    ApplySampledPresenterLegibility(directPresenter, bgra, videoRect);
                }
                else
                {
                    var inner = FindVisualChild<MenuFlyoutPresenter>(popup.Child) as Control
                        ?? FindVisualChild<FlyoutPresenter>(popup.Child);
                    if (inner != null)
                    {
                        ApplySampledPresenterLegibility(inner, bgra, videoRect);
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private static bool IsInsideNonChromeControl(DependencyObject element, DependencyObject rootPresenter)
    {
        DependencyObject parent = VisualTreeHelper.GetParent(element);
        while (parent != null && (object)parent != rootPresenter)
        {
            if ((parent is MenuFlyoutItemBase || parent is Slider || parent is Button || parent is TextBox || parent is ComboBox || parent is ProgressBar) ? true : false)
            {
                return true;
            }
            parent = VisualTreeHelper.GetParent(parent);
        }
        return false;
    }

    public static Brush GetVolumeFlyoutBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme, bool isFullscreenVideo = false) =>
        SystemBackdropFactory.GetVolumeFlyoutBackground(backdrop, effectiveTheme, isFullscreenVideo);

    public static Brush GetVolumeFlyoutBorderBrush(AppThemeBackdrop backdrop, ElementTheme effectiveTheme, bool isFullscreenVideo = false) =>
        SystemBackdropFactory.GetVolumeFlyoutBorderBrush(backdrop, effectiveTheme, isFullscreenVideo);

    public static Brush CreateLumenAcrylicBrush(bool isLight, double tintWeightBoost = 0.0) =>
        SystemBackdropFactory.CreateLumenAcrylicBrush(isLight, tintWeightBoost);

    public static LinearGradientBrush CreateLumenFresnelRimBrush(bool isLight) =>
        SystemBackdropFactory.CreateLumenFresnelRimBrush(isLight);

    public static Brush GetMenuFlyoutPresenterBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme) =>
        SystemBackdropFactory.GetMenuFlyoutPresenterBackground(backdrop, effectiveTheme);

    public static Brush GetFlyoutPresenterBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme, bool hasSystemBackdrop = true)
    {
        if (IsFullscreenPresentationActive)
        {
            return GetFullscreenControlsBackgroundBrush();
        }

        bool isLight = ResolveIsLight(effectiveTheme);
        if (backdrop == AppThemeBackdrop.Lumen)
        {
            if (!hasSystemBackdrop)
            {
                return new SolidColorBrush(isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 238, 242, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 22, 24, 34));
            }
            return CreateLumenAcrylicBrush(isLight);
        }

        return GetUnifiedAcrylicSurfaceBrush(
            backdrop,
            isLight,
            forPopupOverDesktopAcrylic: hasSystemBackdrop && ShouldUsePopupDesktopAcrylic(backdrop, isFullscreenVideo: false));
    }

    public static Brush GetFlyoutBorderBrush(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        if (IsFullscreenPresentationActive)
        {
            return GetFullscreenControlsBorderBrush();
        }

        if (backdrop == AppThemeBackdrop.Lumen &&
            !Services.Display.LumenVideoFrameService.IsHighContrastActive &&
            Services.Theme.SystemAccentProvider.IsTransparencyEnabled)
        {
            return CreateFullscreenTransparentSpecularBackgroundBrush();
        }

        bool isLight = ResolveIsLight(effectiveTheme);
        return GetUnifiedAcrylicBorderBrush(backdrop, isLight, elevatedOverVideo: false);
    }

    public static Brush GetComboBoxDropDownBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme) =>
        SystemBackdropFactory.GetComboBoxDropDownBackground(backdrop, effectiveTheme);

    public static Brush GetComboBoxDropDownBorderBrush(AppThemeBackdrop backdrop, ElementTheme effectiveTheme) =>
        SystemBackdropFactory.GetComboBoxDropDownBorderBrush(backdrop, effectiveTheme);

    public static Style CreateThemedMenuFlyoutPresenterStyle(Brush bgBrush, Brush borderBrush, Thickness borderThickness, ElementTheme effectiveTheme) =>
        SystemBackdropFactory.CreateThemedMenuFlyoutPresenterStyle(bgBrush, borderBrush, borderThickness, effectiveTheme);

    public static void ApplySystemBackdropToFlyout(FlyoutBase? flyout)
    {
        if (flyout == null)
        {
            return;
        }
        MainWindow? mainWindowInstance = App.MainWindowInstance;
        int num;
        if ((object)mainWindowInstance == null || !mainWindowInstance.IsFullscreenVideoActive)
        {
            MainWindow? mainWindowInstance2 = App.MainWindowInstance;
            if ((object)mainWindowInstance2 == null || mainWindowInstance2.TransportBarElement?.IsFullscreenPresentation != true)
            {
                num = (IsFullscreenPresentationActive ? 1 : 0);
                goto IL_0059;
            }
        }
        num = 1;
        goto IL_0059;
    IL_0059:
        bool flag = (byte)num != 0;
        try
        {
            // NOTE: Never modify flyout.ShouldConstrainToRootBounds at runtime after creation.
            // In WinUI 3, changing ShouldConstrainToRootBounds after a flyout has ever been opened throws
            // COMException 0x80004005 and corrupts internal popup state, causing __fastfail(0xA) 0xC0000409.
            if (!(flyout is MenuFlyout menuFlyout) || menuFlyout.IsOpen)
            {
                return;
            }
            if (flag)
            {
                if (GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)
                {
                    Style themedFsStyle = CreateThemedMenuFlyoutPresenterStyle(
                        CreateFullscreenFlyoutBackgroundBrush(),
                        GetFullscreenControlsBorderBrush(),
                        GetFullscreenControlsBorderThickness(),
                        ElementTheme.Dark);
                    if (!ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, themedFsStyle))
                    {
                        menuFlyout.MenuFlyoutPresenterStyle = themedFsStyle;
                    }
                }
                else
                {
                    Application current = Application.Current;
                    if ((object)current != null && current.Resources.TryGetValue("FullscreenCinematicMenuFlyoutPresenterStyle", out var value) && value is Style menuFlyoutPresenterStyle && !ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, menuFlyoutPresenterStyle))
                    {
                        menuFlyout.MenuFlyoutPresenterStyle = menuFlyoutPresenterStyle;
                    }
                }
            }
            else
            {
                AppThemeBackdrop backdropType = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
                ElementTheme effectiveTheme;
                Brush bgBrush;
                if (backdropType == AppThemeBackdrop.Lumen)
                {
                    if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
                    {
                        Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
                    }
                    ResolveWindowedLumenPopupState(null, menuFlyout.Target as FrameworkElement, out effectiveTheme, out bool useSmoked, out double lift);
                    bgBrush = SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                        effectiveTheme == ElementTheme.Light,
                        useSmoked || (effectiveTheme == ElementTheme.Dark && lift > 0.01));
                }
                else
                {
                    effectiveTheme = GetEffectiveElementTheme();
                    bgBrush = GetMenuFlyoutPresenterBackground(backdropType, effectiveTheme);
                }
                Brush borderBrush = GetFlyoutBorderBrush(backdropType, effectiveTheme);
                Thickness menuBorderThickness = backdropType == AppThemeBackdrop.Lumen ? GetLumenBorderThickness() : new Thickness(1.0);
                Style themedStyle = ApplyOptionalMenuLumenTint(
                    CreateThemedMenuFlyoutPresenterStyle(
                        bgBrush,
                        borderBrush,
                        menuBorderThickness,
                        effectiveTheme),
                    menuFlyout,
                    backdropType);
                if (!ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, themedStyle))
                {
                    menuFlyout.MenuFlyoutPresenterStyle = themedStyle;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static Style ApplyOptionalMenuLumenTint(Style baseStyle, MenuFlyout menuFlyout, AppThemeBackdrop backdropType)
    {
        if (backdropType != AppThemeBackdrop.Lumen) return baseStyle;
        Color tint = FlyoutHelper.GetLumenTintColor(menuFlyout);
        if (tint.A == 0) return baseStyle;
        var tinted = new Style(typeof(MenuFlyoutPresenter)) { BasedOn = baseStyle };
        tinted.Setters.Add(new Setter(FlyoutHelper.LumenTintColorProperty, tint));
        return tinted;
    }

    public static void ApplySystemBackdropToPopup(Popup? popup)
    {
        if (popup == null)
        {
            return;
        }
        try
        {
            bool isFullscreen = IsFullscreenPresentationActive;
            ElementTheme requestedTheme = isFullscreen ? ElementTheme.Dark : GetEffectiveElementTheme();
            bool deferThemeAssignment = false;
            if (!isFullscreen && (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen)
            {
                FrameworkElement? realizedTarget = popup.Child as Control ?? popup.Child as FrameworkElement;
                if (realizedTarget != null && realizedTarget.IsLoaded && realizedTarget.ActualWidth > 1 && realizedTarget.ActualHeight > 1)
                {
                    ResolveWindowedLumenPopupState(realizedTarget, null, out requestedTheme, out _, out _);
                }
                else if (popup.IsOpen)
                {
                    deferThemeAssignment = true;
                }
            }
            if (!popup.IsOpen && popup.RequestedTheme != requestedTheme)
            {
                popup.RequestedTheme = requestedTheme;
            }
            if (!deferThemeAssignment &&
                popup.Child is FrameworkElement frameworkElement &&
                frameworkElement.ActualTheme != requestedTheme &&
                frameworkElement.RequestedTheme != requestedTheme)
            {
                frameworkElement.RequestedTheme = requestedTheme;
            }
            if (isFullscreen && popup.Child is Control childControl)
            {
                ApplyFullscreenWhiteForegroundResources(childControl);
            }
            if (!popup.IsOpen)
            {
                InitializePopupRootBoundsOnce(popup);
            }
        }
        catch (Exception)
        {
        }
    }

    public static void UpdateFlyoutPresenterInstance(FlyoutBase? flyout)
    {
        if (flyout == null)
        {
            return;
        }
        try
        {
            MainWindow? mainWindowInstance = App.MainWindowInstance;
            int num;
            if ((object)mainWindowInstance == null || !mainWindowInstance.IsFullscreenVideoActive)
            {
                MainWindow? mainWindowInstance2 = App.MainWindowInstance;
                num = (((object)mainWindowInstance2 != null && mainWindowInstance2.TransportBarElement?.IsFullscreenPresentation == true) ? 1 : 0);
            }
            else
            {
                num = 1;
            }
            bool flag = (byte)num != 0;
            AppThemeBackdrop backdropType = AppServices.Settings.Current.BackdropType;
            ElementTheme theme = (flag ? ElementTheme.Dark : GetEffectiveElementTheme());
            Brush bgBrush = (flag ? CreateFullscreenFlyoutBackgroundBrush() : GetFlyoutPresenterBackground(backdropType, theme));
            Brush borderBrush = (flag ? GetFullscreenControlsBorderBrush() : GetFlyoutBorderBrush(backdropType, theme));
            Thickness borderThickness = flag
                ? GetFullscreenControlsBorderThickness()
                : (backdropType == AppThemeBackdrop.Lumen ? GetLumenBorderThickness() : new Thickness(1.0));
            ApplySystemBackdropToFlyout(flyout);
            if (flyout is Flyout flyout2)
            {
                if (TransportBar.IsVolumeFlyout(flyout2))
                {
                    App.MainWindowInstance?.TransportBarElement?.ApplyVolumeFlyoutPresenterInstanceTheming();
                }
                else if (!flyout2.IsOpen)
                {
                    ElementTheme flyoutTheme = theme;
                    Brush flyoutBgBrush = GetVolumeFlyoutBackground(backdropType, theme, false);
                    Brush flyoutBorderBrush = borderBrush;
                    if (backdropType == AppThemeBackdrop.Lumen)
                    {
                        if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
                        {
                            Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
                        }
                        ResolveWindowedLumenPopupState(null, flyout2.Target as FrameworkElement, out flyoutTheme, out bool useSmoked, out double lift);
                        flyoutBgBrush = SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                            flyoutTheme == ElementTheme.Light,
                            useSmoked || (flyoutTheme == ElementTheme.Dark && lift > 0.01));
                        flyoutBorderBrush = GetFlyoutBorderBrush(backdropType, flyoutTheme);
                    }
                    Style style = new Style(typeof(FlyoutPresenter));
                    Application current = Application.Current;
                    if (flag && (object)current != null && current.Resources.TryGetValue("FullscreenFlyoutPresenterStyle", out var fsVal) && fsVal is Style fsBasedOn)
                    {
                        style.BasedOn = fsBasedOn;
                    }
                    else if ((object)current != null && current.Resources.TryGetValue(backdropType == AppThemeBackdrop.Lumen ? "LumenFlyoutPresenterStyle" : "CinematicFlyoutPresenterStyle", out var lgVal) && lgVal is Style lgBasedOn)
                    {
                        style.BasedOn = lgBasedOn;
                    }
                    else if ((object)current != null && current.Resources.TryGetValue("DefaultFlyoutPresenterStyle", out var value) && value is Style basedOn)
                    {
                        style.BasedOn = basedOn;
                    }
                    style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, flyoutTheme));
                    style.Setters.Add(new Setter(Control.BackgroundProperty, flag ? bgBrush : flyoutBgBrush));
                    style.Setters.Add(new Setter(Control.BorderBrushProperty, flyoutBorderBrush));
                    style.Setters.Add(new Setter(Control.BorderThicknessProperty, borderThickness));
                    double flyoutRadius = (flag && GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen)
                        ? ((flyout2.Content is FrameworkElement fContent && fContent.Name == "VolumeFlyoutContentGrid")
                            ? FullscreenLumenVolumeCornerRadius
                            : FullscreenLumenMenuCornerRadius)
                        : 8.0;
                    style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(flyoutRadius)));
                    if (ShouldUsePopupDesktopAcrylic(backdropType, flag))
                    {
                        style.Setters.Add(new Setter(FlyoutHelper.MicaAutoBackdropProperty, true));
                    }
                    Color flyoutTint = FlyoutHelper.GetLumenTintColor(flyout2);
                    if (backdropType == AppThemeBackdrop.Lumen && flyoutTint.A > 0)
                    {
                        style.Setters.Add(new Setter(FlyoutHelper.LumenTintColorProperty, flyoutTint));
                    }
                    flyout2.FlyoutPresenterStyle = style;
                }
            }
            else if (flyout is MenuFlyout menuFlyout && !menuFlyout.IsOpen)
            {
                if (flag)
                {
                    if (GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)
                    {
                        Style themedFsStyle = CreateThemedMenuFlyoutPresenterStyle(
                            CreateFullscreenFlyoutBackgroundBrush(),
                            GetFullscreenControlsBorderBrush(),
                            GetFullscreenControlsBorderThickness(),
                            ElementTheme.Dark);
                        if (!ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, themedFsStyle))
                        {
                            menuFlyout.MenuFlyoutPresenterStyle = themedFsStyle;
                        }
                    }
                    else
                    {
                        Application current2 = Application.Current;
                        if ((object)current2 != null && current2.Resources.TryGetValue("FullscreenCinematicMenuFlyoutPresenterStyle", out var value2) && value2 is Style menuFlyoutPresenterStyle && !ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, menuFlyoutPresenterStyle))
                        {
                            menuFlyout.MenuFlyoutPresenterStyle = menuFlyoutPresenterStyle;
                        }
                    }
                }
                else
                {
                    ElementTheme menuTheme = theme;
                    Brush menuBgBrush = GetMenuFlyoutPresenterBackground(backdropType, theme);
                    Brush menuBorderBrush = borderBrush;
                    if (backdropType == AppThemeBackdrop.Lumen)
                    {
                        if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
                        {
                            Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
                        }
                        ResolveWindowedLumenPopupState(null, menuFlyout.Target as FrameworkElement, out menuTheme, out bool useSmoked, out double lift);
                        menuBgBrush = SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                            menuTheme == ElementTheme.Light,
                            useSmoked || (menuTheme == ElementTheme.Dark && lift > 0.01));
                        menuBorderBrush = GetFlyoutBorderBrush(backdropType, menuTheme);
                    }
                    Style themedStyle = ApplyOptionalMenuLumenTint(
                        CreateThemedMenuFlyoutPresenterStyle(
                            menuBgBrush,
                            menuBorderBrush,
                            borderThickness,
                            menuTheme),
                        menuFlyout,
                        backdropType);
                    if (!ReferenceEquals(menuFlyout.MenuFlyoutPresenterStyle, themedStyle))
                    {
                        menuFlyout.MenuFlyoutPresenterStyle = themedStyle;
                    }
                }
            }
            HashSet<XamlRoot> xamlRoots = new HashSet<XamlRoot>();
            XamlRoot xamlRoot = App.MainWindowContent?.XamlRoot;
            if ((object)xamlRoot != null)
            {
                xamlRoots.Add(xamlRoot);
            }
            XamlRoot xamlRoot2 = App.MainWindowInstance?.Content?.XamlRoot;
            if ((object)xamlRoot2 != null)
            {
                xamlRoots.Add(xamlRoot2);
            }
            XamlRoot xamlRoot3 = App.MainWindowInstance?.TransportBarElement?.XamlRoot;
            if ((object)xamlRoot3 != null)
            {
                xamlRoots.Add(xamlRoot3);
            }
            FlyoutHelper.CollectActiveXamlRoots(xamlRoots);
            if (flyout is Flyout flyout3)
            {
                if (flyout3.Content is FrameworkElement frameworkElement)
                {
                    if (frameworkElement.ActualTheme != theme && frameworkElement.RequestedTheme != theme)
                    {
                        frameworkElement.RequestedTheme = theme;
                    }
                    XamlRoot xamlRoot4 = frameworkElement.XamlRoot;
                    if ((object)xamlRoot4 != null)
                    {
                        xamlRoots.Add(xamlRoot4);
                    }
                    FlyoutPresenter flyoutPresenter = frameworkElement.Parent as FlyoutPresenter;
                    if (flyoutPresenter == null)
                    {
                        DependencyObject dependencyObject = frameworkElement;
                        while (dependencyObject != null)
                        {
                            dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
                            if (dependencyObject is FlyoutPresenter flyoutPresenter2)
                            {
                                flyoutPresenter = flyoutPresenter2;
                                break;
                            }
                        }
                    }
                    if (flyoutPresenter != null)
                    {
                        ApplyPresenterInstanceTheme(flyoutPresenter, theme, bgBrush, borderBrush, borderThickness);
                    }
                }
            }
            else if (flyout is MenuFlyout menuFlyout2)
            {
                ApplyDarkThemeToMenuFlyout(menuFlyout2);
                ProcessItems(menuFlyout2.Items);
            }
            foreach (XamlRoot item in xamlRoots)
            {
                try
                {
                    foreach (Popup item2 in FlyoutHelper.SafeGetOpenPopupsForXamlRoot(item))
                    {
                        ApplySystemBackdropToPopup(item2);
                        if (item2.Child is MenuFlyoutPresenter presenter)
                        {
                            ApplyPresenterInstanceTheme(presenter, theme, bgBrush, borderBrush, borderThickness);
                        }
                        else if (item2.Child is FlyoutPresenter presenter2)
                        {
                            ApplyPresenterInstanceTheme(presenter2, theme, bgBrush, borderBrush, borderThickness);
                        }
                        else
                        {
                            if (!(item2.Child != null))
                            {
                                continue;
                            }
                            foreach (Control item3 in FindVisualChildren<Control>(item2.Child))
                            {
                                if ((item3 is MenuFlyoutPresenter || item3 is FlyoutPresenter) ? true : false)
                                {
                                    ApplyPresenterInstanceTheme(item3, theme, bgBrush, borderBrush, borderThickness);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            void ProcessItems(IList<MenuFlyoutItemBase> items)
            {
                foreach (MenuFlyoutItemBase item4 in items)
                {
                    FrameworkElement frameworkElement2 = item4;
                    if ((object)frameworkElement2 != null)
                    {
                        XamlRoot xamlRoot5 = frameworkElement2.XamlRoot;
                        if ((object)xamlRoot5 != null)
                        {
                            xamlRoots.Add(xamlRoot5);
                        }
                        DependencyObject dependencyObject2 = frameworkElement2;
                        while (dependencyObject2 != null)
                        {
                            if (dependencyObject2 is MenuFlyoutPresenter presenter3)
                            {
                                ApplyPresenterInstanceTheme(presenter3, theme, bgBrush, borderBrush, borderThickness);
                                break;
                            }
                            dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
                        }
                    }
                    if (item4 is MenuFlyoutSubItem menuFlyoutSubItem)
                    {
                        ProcessItems(menuFlyoutSubItem.Items);
                    }
                }
            }
        }
        catch (Exception)
        {
        }
    }

    private static void ApplyPresenterInstanceTheme(Control presenter, ElementTheme theme, Brush bgBrush, Brush borderBrush, Thickness borderThickness)
    {
        MainWindow? mainWindowInstance = App.MainWindowInstance;
        if ((object)mainWindowInstance == null || !mainWindowInstance.IsFullscreenVideoActive)
        {
            MainWindow? mainWindowInstance2 = App.MainWindowInstance;
            if ((object)mainWindowInstance2 == null || mainWindowInstance2.TransportBarElement?.IsFullscreenPresentation != true)
            {
                AppThemeBackdrop valueOrDefault = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
                ClearFullscreenWhiteForegroundResources(presenter);
                bool enableWindowedLumen = valueOrDefault == AppThemeBackdrop.Lumen;
                bool forceSmoked = false;
                double readabilityLift = 0.0;
                double minBlurDip = 0.0;

                if (enableWindowedLumen)
                {
                    if (App.MainWindowInstance is { IsVideoPlaybackActive: false } mw)
                    {
                        Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(mw.LumenCaptureHost);
                    }
                    presenter.SizeChanged -= OnWindowedPopupPresenterSizeChanged;
                    presenter.SizeChanged += OnWindowedPopupPresenterSizeChanged;
                    ResolveWindowedLumenPopupState(presenter, null, out theme, out forceSmoked, out readabilityLift, out minBlurDip);
                    bgBrush = SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                        theme == ElementTheme.Light,
                        forceSmoked || (theme == ElementTheme.Dark && readabilityLift > 0.01));
                    borderBrush = GetFlyoutBorderBrush(valueOrDefault, theme);
                }
                else
                {
                    presenter.SizeChanged -= OnWindowedPopupPresenterSizeChanged;
                    if (presenter is FlyoutPresenter)
                    {
                        bgBrush = GetVolumeFlyoutBackground(valueOrDefault, theme);
                        borderBrush = GetVolumeFlyoutBorderBrush(valueOrDefault, theme);
                    }
                    else if (presenter is MenuFlyoutPresenter)
                    {
                        bgBrush = GetMenuFlyoutPresenterBackground(valueOrDefault, theme);
                    }
                }

                UpdatePresenterLumenRefraction(presenter, enableWindowedLumen, forceSmoked, readabilityLift, minBlurDip);
                if (presenter.ActualTheme != theme && presenter.RequestedTheme != theme)
                {
                    presenter.RequestedTheme = theme;
                }
                if (enableWindowedLumen && presenter is MenuFlyoutPresenter adaptiveMfp)
                {
                    foreach (var menuItem in FindVisualChildren<MenuFlyoutItemBase>(adaptiveMfp))
                    {
                        if (menuItem.ActualTheme != theme || menuItem.RequestedTheme != theme)
                        {
                            menuItem.RequestedTheme = theme;
                        }
                    }
                }
                if (!ReferenceEquals(presenter.Background, bgBrush))
                {
                    presenter.Background = bgBrush;
                }
                if (!ReferenceEquals(presenter.BorderBrush, borderBrush))
                {
                    presenter.BorderBrush = borderBrush;
                }
                if (presenter.BorderThickness != borderThickness)
                {
                    presenter.BorderThickness = borderThickness;
                }
                bool useDesktopAcrylic = ShouldUsePopupDesktopAcrylic(valueOrDefault, isFullscreenVideo: false);
                if (presenter is FlyoutPresenter flyoutPresenter)
                {
                    if (flyoutPresenter.CornerRadius.TopLeft != 8.0)
                    {
                        flyoutPresenter.CornerRadius = new CornerRadius(8.0);
                    }
                    FlyoutHelper.SyncPopupAcrylicBackdrop(flyoutPresenter, useDesktopAcrylic);
                    ApplyFlyoutDropShadow(flyoutPresenter);
                }
                else if (presenter is MenuFlyoutPresenter menuFlyoutPresenter)
                {
                    if (menuFlyoutPresenter.CornerRadius.TopLeft != 8.0)
                    {
                        menuFlyoutPresenter.CornerRadius = new CornerRadius(8.0);
                    }
                    FlyoutHelper.SyncPopupAcrylicBackdrop(menuFlyoutPresenter, useDesktopAcrylic);
                    ApplyFlyoutDropShadow(menuFlyoutPresenter);
                }
                try
                {
                    if (presenter is FlyoutPresenter fpTarget)
                    {
                        var borders = FindVisualChildren<Border>(fpTarget);
                        if (borders.Count > 0)
                        {
                            var rootBorder = borders[0];
                            if (!ReferenceEquals(rootBorder.Background, bgBrush)) rootBorder.Background = bgBrush;
                            if (!ReferenceEquals(rootBorder.BorderBrush, borderBrush)) rootBorder.BorderBrush = borderBrush;
                            if (rootBorder.BorderThickness != borderThickness) rootBorder.BorderThickness = borderThickness;
                            if (rootBorder.CornerRadius.TopLeft != 8.0) rootBorder.CornerRadius = new CornerRadius(8.0);
                        }
                        else
                        {
                            RoutedEventHandler? onFpLoaded = null;
                            onFpLoaded = (s, args) =>
                            {
                                fpTarget.Loaded -= onFpLoaded;
                                if (IsFullscreenPresentationActive) return;
                                var loadedBorders = FindVisualChildren<Border>(fpTarget);
                                if (loadedBorders.Count > 0)
                                {
                                    var lr = loadedBorders[0];
                                    lr.Background = bgBrush;
                                    lr.BorderBrush = borderBrush;
                                    lr.BorderThickness = borderThickness;
                                    lr.CornerRadius = new CornerRadius(8.0);
                                }
                            };
                            fpTarget.Loaded += onFpLoaded;
                        }
                    }
                    else if (presenter is MenuFlyoutPresenter menuPresenter)
                    {
                        Border? layoutRoot = FindVisualChildByName<Border>(menuPresenter, "LayoutRoot");
                        if (layoutRoot == null)
                        {
                            var borders = FindVisualChildren<Border>(menuPresenter);
                            if (borders.Count > 0) layoutRoot = borders[0];
                        }
                        if (layoutRoot != null)
                        {
                            if (!ReferenceEquals(layoutRoot.Background, bgBrush)) layoutRoot.Background = bgBrush;
                            if (!ReferenceEquals(layoutRoot.BorderBrush, borderBrush)) layoutRoot.BorderBrush = borderBrush;
                            if (layoutRoot.BorderThickness != borderThickness) layoutRoot.BorderThickness = borderThickness;
                            if (layoutRoot.CornerRadius.TopLeft != 8.0) layoutRoot.CornerRadius = new CornerRadius(8.0);
                        }
                        else
                        {
                            RoutedEventHandler? onMenuLoaded = null;
                            onMenuLoaded = (s, args) =>
                            {
                                menuPresenter.Loaded -= onMenuLoaded;
                                if (IsFullscreenPresentationActive) return;
                                var lr = FindVisualChildByName<Border>(menuPresenter, "LayoutRoot");
                                if (lr == null)
                                {
                                    var loadedBorders = FindVisualChildren<Border>(menuPresenter);
                                    if (loadedBorders.Count > 0) lr = loadedBorders[0];
                                }
                                if (lr != null)
                                {
                                    lr.Background = bgBrush;
                                    lr.BorderBrush = borderBrush;
                                    lr.BorderThickness = borderThickness;
                                    lr.CornerRadius = new CornerRadius(8.0);
                                }
                            };
                            menuPresenter.Loaded += onMenuLoaded;
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                try
                {
                    if (presenter.Translation != Vector3.Zero)
                    {
                        presenter.Translation = Vector3.Zero;
                    }
                    return;
                }
                catch
                {
                    return;
                }
            }
        }
        StyleFullscreenPresenter(presenter, bgBrush, borderBrush);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ContentDialog, object> _hookedContentDialogs = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Grid, ContentDialog> _hookedDialogSpaces = new();

    private static void ResolveContentDialogGlassState(
        ContentDialog dialog,
        Grid? dialogSpace,
        AppThemeBackdrop backdrop,
        bool isFullscreenVideo,
        out ElementTheme effectiveTheme,
        out Brush bgBrush,
        out Brush borderBrush,
        out bool forceSmoked,
        out double readabilityLift)
    {
        if (!isFullscreenVideo && backdrop == AppThemeBackdrop.Lumen)
        {
            if (App.MainWindowInstance?.IsVideoPlaybackActive != true)
            {
                Services.Display.LumenUiBackdropService.Instance.EnsureFreshCapture(App.MainWindowInstance?.LumenCaptureHost);
            }

            FrameworkElement? probeTarget = dialogSpace is { ActualWidth: > 1, ActualHeight: > 1 }
                ? dialogSpace
                : (dialog.ActualWidth > 1 && dialog.ActualHeight > 1 ? dialog : null);
            ResolveWindowedLumenPopupState(probeTarget, null, out effectiveTheme, out forceSmoked, out readabilityLift);
            bgBrush = Services.Theme.SystemBackdropFactory.GetPopupGlassUnderlayBrush(
                effectiveTheme == ElementTheme.Light,
                forceSmoked || (effectiveTheme == ElementTheme.Dark && readabilityLift > 0.01));
            borderBrush = GetFlyoutBorderBrush(AppThemeBackdrop.Lumen, effectiveTheme);
            return;
        }

        effectiveTheme = isFullscreenVideo ? ElementTheme.Dark : GetEffectiveElementTheme();
        bgBrush = GetFlyoutPresenterBackground(backdrop, effectiveTheme);
        borderBrush = GetFlyoutBorderBrush(backdrop, effectiveTheme);
        forceSmoked = false;
        readabilityLift = 0.0;
    }

    private static void ApplyDialogChromeState(
        ContentDialog dialog,
        ElementTheme effectiveTheme,
        Brush bgBrush,
        Brush borderBrush,
        bool isFullscreenVideo)
    {
        if (dialog.RequestedTheme != effectiveTheme)
        {
            dialog.RequestedTheme = effectiveTheme;
        }
        if (!ReferenceEquals(dialog.Background, bgBrush))
        {
            dialog.Background = bgBrush;
        }
        if (!ReferenceEquals(dialog.BorderBrush, borderBrush))
        {
            dialog.BorderBrush = borderBrush;
        }
        dialog.BorderThickness = isFullscreenVideo
            ? GetFullscreenControlsBorderThickness()
            : ((AppServices.Settings?.Current?.BackdropType).GetValueOrDefault() == AppThemeBackdrop.Lumen
                ? GetLumenBorderThickness()
                : new Thickness(1));
        dialog.CornerRadius = new CornerRadius(12);

        if (dialog.Content is FrameworkElement fe && fe.RequestedTheme != effectiveTheme)
        {
            fe.RequestedTheme = effectiveTheme;
        }
    }

    public static void ApplyThemeToContentDialog(ContentDialog? dialog)
    {
        if (dialog == null) return;
        try
        {
            bool isFullscreenVideo = App.MainWindowInstance?.IsFullscreenVideoActive == true ||
                                     App.MainWindowInstance?.TransportBarElement?.IsFullscreenPresentation == true;
            var backdrop = AppServices.Settings.Current.BackdropType;

            ResolveContentDialogGlassState(
                dialog,
                null,
                backdrop,
                isFullscreenVideo,
                out var effectiveTheme,
                out var bgBrush,
                out var borderBrush,
                out _,
                out _);
            ApplyDialogChromeState(dialog, effectiveTheme, bgBrush, borderBrush, isFullscreenVideo);

            if (!_hookedContentDialogs.TryGetValue(dialog, out _))
            {
                _hookedContentDialogs.Add(dialog, new object());
                dialog.Opened += (s, _) =>
                {
                    if (s is ContentDialog d)
                    {
                        UpdateContentDialogLumenHost(d);
                    }
                };
                dialog.Closed += (s, _) =>
                {
                    if (s is ContentDialog d)
                    {
                        UpdateContentDialogLumenHost(d, forceDisable: true);
                    }
                };
            }

            UpdateContentDialogLumenHost(dialog);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ThemeHelper.ApplyThemeToContentDialog] Error: {ex.Message}");
        }
    }

    private static void UpdateContentDialogLumenHost(ContentDialog dialog, bool forceDisable = false)
    {
        try
        {
            bool isFullscreenPresentation = App.MainWindowInstance?.IsFullscreenVideoActive == true ||
                                            App.MainWindowInstance?.TransportBarElement?.IsFullscreenPresentation == true;
            bool isFullscreenGlass = isFullscreenPresentation &&
                                     Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo;
            var backdrop = (AppServices.Settings?.Current?.BackdropType).GetValueOrDefault();
            bool isWindowedGlass = !isFullscreenPresentation && backdrop == AppThemeBackdrop.Lumen;
            bool enableGlass = !forceDisable && (isFullscreenGlass || isWindowedGlass);

            Grid? dialogSpace = FindVisualChildByName<Grid>(dialog, "DialogSpace");
            if (dialogSpace == null)
            {
                return;
            }

            if (!_hookedDialogSpaces.TryGetValue(dialogSpace, out _))
            {
                _hookedDialogSpaces.Add(dialogSpace, dialog);
                dialogSpace.SizeChanged += (s, _) =>
                {
                    if (s is Grid space && _hookedDialogSpaces.TryGetValue(space, out var ownerDialog))
                    {
                        UpdateContentDialogLumenHost(ownerDialog);
                    }
                };
            }

            bool forceSmoked = false;
            double readabilityLift = 0.0;
            if (!forceDisable)
            {
                ResolveContentDialogGlassState(
                    dialog,
                    dialogSpace,
                    backdrop,
                    isFullscreenPresentation,
                    out var effectiveTheme,
                    out var bgBrush,
                    out var borderBrush,
                    out forceSmoked,
                    out readabilityLift);
                ApplyDialogChromeState(dialog, effectiveTheme, bgBrush, borderBrush, isFullscreenPresentation);
            }

            Border? glassHost = FindVisualChildByName<Border>(dialogSpace, "ContentDialogLumenHost");
            if (enableGlass)
            {
                LumenVariant dialogVariant = isFullscreenGlass
                    ? (GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Acrylic ? LumenVariant.Acrylic : LumenVariant.Clear)
                    : LumenVariant.Clear;
                double dialogRefraction = dialogVariant == LumenVariant.Acrylic ? 0.0 : 1.0;
                double dialogOuterRadius = isFullscreenGlass && GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen
                    ? FullscreenLumenOverlayCornerRadius
                    : 12.0;
                double dialogBorderInset = isFullscreenPresentation
                    ? GetFullscreenControlsBorderThickness().Left
                    : GetLumenBorderThickness().Left;
                double concentricRadius = LumenGeometry.ComputeConcentricRadius(dialogOuterRadius, dialogBorderInset);
                if (isFullscreenGlass && GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Lumen)
                {
                    dialog.CornerRadius = new CornerRadius(dialogOuterRadius);
                }

                if (glassHost == null)
                {
                    glassHost = new Border
                    {
                        Name = "ContentDialogLumenHost",
                        CornerRadius = new CornerRadius(concentricRadius),
                        IsHitTestVisible = false
                    };
                    Grid.SetRowSpan(glassHost, 12);
                    Grid.SetColumnSpan(glassHost, 12);
                    Canvas.SetZIndex(glassHost, -1);
                    dialogSpace.Children.Insert(0, glassHost);
                }

                Canvas.SetZIndex(glassHost, -1);
                UpdateHostLumenLens(
                    glassHost,
                    enable: true,
                    cornerRadius: concentricRadius,
                    explicitVariant: dialogVariant,
                    blurScale: 1.0,
                    refractionScale: dialogRefraction,
                    forceDarkSmokedGlass: dialogVariant == LumenVariant.Regular && forceSmoked,
                    readabilityLift: dialogVariant == LumenVariant.Regular ? readabilityLift : 0.0,
                    materializeOnActivate: dialogVariant != LumenVariant.Acrylic);
            }
            else if (glassHost != null)
            {
                UpdateHostLumenLens(glassHost, enable: false);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var desc = FindVisualChild<T>(child);
            if (desc != null) return desc;
        }
        return null;
    }

    private static System.Collections.Generic.List<T> FindVisualChildren<T>(DependencyObject? parent) where T : DependencyObject
    {
        var results = new System.Collections.Generic.List<T>();
        FindVisualChildrenInternal(parent, results);
        return results;
    }

    private static void FindVisualChildrenInternal<T>(DependencyObject? parent, System.Collections.Generic.List<T> results) where T : DependencyObject
    {
        if (parent == null) return;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                results.Add(match);
            }
            FindVisualChildrenInternal(child, results);
        }
    }
}
