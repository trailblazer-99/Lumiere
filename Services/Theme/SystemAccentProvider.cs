using System;
using System.Linq;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Windows.System.Power;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LumiereMediaPlayer.Services.Theme;

/// <summary>
/// Provides access to Windows Registry theme preferences, OS accent settings,
/// color change notifications, and system accent caching.
/// </summary>
public static class SystemAccentProvider
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmSubKey = @"Software\Microsoft\Windows\DWM";
    private const uint SPI_GETHIGHCONTRAST = 0x0042;
    private const uint HCF_HIGHCONTRASTON = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct HIGHCONTRAST
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr lpszDefaultScheme;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref HIGHCONTRAST pvParam, uint fWinIni);

    private static bool QueryNativeHighContrast()
    {
        try
        {
            var hc = new HIGHCONTRAST { cbSize = (uint)Marshal.SizeOf<HIGHCONTRAST>() };
            if (SystemParametersInfo(SPI_GETHIGHCONTRAST, hc.cbSize, ref hc, 0))
            {
                return (hc.dwFlags & HCF_HIGHCONTRASTON) != 0;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    private static UISettings? _uiSettings;
    private static volatile bool _cachedHighContrast;
    private static volatile bool _accessibilityInitialized;
    private static volatile bool _cachedTransparencyEnabled = true;
    private static volatile bool _uiSettingsCachedInitialized;
    private static readonly object _policyCacheLock = new object();
    private static bool _osListenersInitialized;
    private static AccentPalette? _systemAccentPalette;
    private static readonly object _accentCacheLock = new object();

    public static event Action? BatterySaverStatusChanged;
    public static event Action? SystemAccentColorValuesChanged;
    public static event Action? TransparencyEffectsChanged;
    public static event Action? HighContrastChanged;

    internal static bool ComputeHighContrastTransition(
        ref bool cachedState,
        ref bool initialized,
        bool newState,
        out bool changed)
    {
        bool prevState = cachedState;
        cachedState = newState;
        changed = initialized && prevState != newState;
        initialized = true;
        return newState;
    }

    internal static bool RefreshCachedHighContrastState(Func<bool> queryHighContrast, out bool changed)
    {
        bool cached = _cachedHighContrast;
        bool init = _accessibilityInitialized;
        bool result = ComputeHighContrastTransition(ref cached, ref init, queryHighContrast(), out changed);
        _cachedHighContrast = cached;
        _accessibilityInitialized = init;
        return result;
    }

    private static void EnsureAccessibilityInitialized()
    {
        if (_accessibilityInitialized)
        {
            return;
        }
        lock (_policyCacheLock)
        {
            if (_accessibilityInitialized)
            {
                return;
            }
            try
            {
                // Desktop WinUI 3 apps (both unpackaged and runFullTrust MSIX) can safely query
                // SPI_GETHIGHCONTRAST directly without WinRT AccessibilitySettings.HighContrastChanged,
                // which throws first-chance COMException 0x80070490 without a CoreWindow.
                _cachedHighContrast = QueryNativeHighContrast();
            }
            catch
            {
                _cachedHighContrast = false;
            }
            finally
            {
                _accessibilityInitialized = true;
            }
        }
    }

    private static UISettings? EnsureUiSettingsCached()
    {
        if (_uiSettingsCachedInitialized)
        {
            return _uiSettings;
        }
        lock (_policyCacheLock)
        {
            if (_uiSettingsCachedInitialized)
            {
                return _uiSettings;
            }
            try
            {
                _uiSettings ??= new UISettings();
                _cachedTransparencyEnabled = _uiSettings.AdvancedEffectsEnabled;
                _uiSettings.AdvancedEffectsEnabledChanged += (s, _) =>
                {
                    try { _cachedTransparencyEnabled = s.AdvancedEffectsEnabled; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    TransparencyEffectsChanged?.Invoke();
                };
            }
            catch
            {
                _cachedTransparencyEnabled = true;
            }
            finally
            {
                _uiSettingsCachedInitialized = true;
            }
            return _uiSettings;
        }
    }

    public static bool IsHighContrastEnabled
    {
        get
        {
            EnsureAccessibilityInitialized();
            return _cachedHighContrast;
        }
    }

    public static bool IsTransparencyEnabled
    {
        get
        {
            try
            {
                EnsureUiSettingsCached();
                return _cachedTransparencyEnabled;
            }
            catch
            {
                return true;
            }
        }
    }

    public static bool IsBatterySaverActive
    {
        get
        {
            try
            {
                return PowerManager.EnergySaverStatus == EnergySaverStatus.On;
            }
            catch
            {
                return false;
            }
        }
    }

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
                return EnsureUiSettingsCached()?.AnimationsEnabled ?? true;
            }
            catch
            {
                return true;
            }
        }
    }

    #region Windows Registry Theme Queries

    /// <summary>
    /// Reads whether Windows apps are configured to use Light Theme from HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize.
    /// </summary>
    public static bool TryGetAppsUseLightTheme(out bool isLight)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key != null && key.GetValue("AppsUseLightTheme") is int val)
            {
                isLight = (val != 0);
                return true;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        isLight = false;
        return false;
    }

    /// <summary>
    /// Reads whether Windows system surfaces (taskbar, start menu) are configured to use Light Theme.
    /// </summary>
    public static bool TryGetSystemUsesLightTheme(out bool isLight)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key != null && key.GetValue("SystemUsesLightTheme") is int val)
            {
                isLight = (val != 0);
                return true;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        isLight = false;
        return false;
    }

    /// <summary>
    /// Reads whether Windows color prevalence (accent color applied to title bars / window borders) is active.
    /// </summary>
    public static bool TryGetColorPrevalence(out bool isPrevalent)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key != null && key.GetValue("ColorPrevalence") is int val)
            {
                isPrevalent = (val != 0);
                return true;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        isPrevalent = false;
        return false;
    }

    /// <summary>
    /// Reads the system accent color from Windows DWM Registry keys (AccentColor ABGR or ColorizationColor ARGB).
    /// </summary>
    public static Color? ReadRegistryAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmSubKey, writable: false);
            if (key != null)
            {
                // AccentColor is stored as 0xAABBGGRR (ABGR)
                if (key.GetValue("AccentColor") is int abgr)
                {
                    byte a = (byte)((abgr >> 24) & 0xFF);
                    byte b = (byte)((abgr >> 16) & 0xFF);
                    byte g = (byte)((abgr >> 8) & 0xFF);
                    byte r = (byte)(abgr & 0xFF);
                    if (a == 0) a = 255;
                    return Color.FromArgb(a, r, g, b);
                }

                // Fallback: ColorizationColor is stored as 0xAARRGGBB (ARGB)
                if (key.GetValue("ColorizationColor") is int argb)
                {
                    byte a = (byte)((argb >> 24) & 0xFF);
                    byte r = (byte)((argb >> 16) & 0xFF);
                    byte g = (byte)((argb >> 8) & 0xFF);
                    byte b = (byte)(argb & 0xFF);
                    if (a == 0) a = 255;
                    return Color.FromArgb(a, r, g, b);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }

    #endregion

    #region OS Accent Change Listeners

    /// <summary>
    /// Initializes UISettings and PowerManager OS event listeners for system color and power state changes.
    /// </summary>
    public static void InitializeOsListeners(Action<UISettings, object>? onColorValuesChanged = null, Action? onSystemColorChangedAction = null)
    {
        if (_osListenersInitialized)
        {
            return;
        }
        _osListenersInitialized = true;
        try
        {
            EnsureAccessibilityInitialized();
            var uiSettings = EnsureUiSettingsCached();
            if (uiSettings != null)
            {
                uiSettings.ColorValuesChanged += (sender, args) =>
                {
                    InvalidateSystemAccentCache();
                    bool hcChanged = false;
                    try
                    {
                        RefreshCachedHighContrastState(QueryNativeHighContrast, out hcChanged);
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    if (hcChanged)
                    {
                        HighContrastChanged?.Invoke();
                    }
                    SystemAccentColorValuesChanged?.Invoke();
                    if (onColorValuesChanged != null)
                    {
                        onColorValuesChanged(sender, args);
                    }
                    else if (onSystemColorChangedAction != null)
                    {
                        onSystemColorChangedAction();
                    }
                    else
                    {
                        OnDefaultSystemColorValuesChanged();
                    }
                };
            }

            try
            {
                PowerManager.EnergySaverStatusChanged += (object? s, object e) =>
                {
                    BatterySaverStatusChanged?.Invoke();
                };
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        catch (Exception)
        {
        }
    }

    private static void OnDefaultSystemColorValuesChanged()
    {
        InvalidateSystemAccentCache();
        (App.MainDispatcher ?? App.MainWindowContent?.DispatcherQueue)?.TryEnqueue(() =>
        {
            try
            {
                InvalidateSystemAccentCache();
                AppSettings appSettings = AppServices.Settings?.Current;
                if (appSettings != null)
                {
                    if (appSettings.AccentColor == AccentColorOption.SystemDefault)
                    {
                        ThemeHelper.ApplyAccentColor(AccentColorOption.SystemDefault);
                    }
                    if (appSettings.Theme == AppThemeOption.Default)
                    {
                        ElementTheme effectiveElementTheme = ThemeHelper.GetEffectiveElementTheme();
                        WindowBackdropManager.ApplyBackdropTheme(appSettings.BackdropType, effectiveElementTheme);
                        (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.RefreshTransportBarTheme();
                    }
                    AppIconHelper.UpdateAppIcon();
                }
            }
            catch (Exception)
            {
            }
        });
    }

    #endregion

    #region Windows Accent Cache & Palette Reading

    /// <summary>
    /// Flushes and invalidates the cached system accent palette.
    /// </summary>
    public static void InvalidateSystemAccentCache()
    {
        lock (_accentCacheLock)
        {
            _systemAccentPalette = ReadSystemAccentPalette();
        }
    }

    /// <summary>
    /// Gets the current system accent palette, reading and caching it if not already loaded.
    /// </summary>
    public static AccentPalette GetSystemAccentPalette()
    {
        lock (_accentCacheLock)
        {
            if (!_systemAccentPalette.HasValue)
            {
                _systemAccentPalette = ReadSystemAccentPalette();
            }
            return _systemAccentPalette.Value;
        }
    }

    /// <summary>
    /// Reads the system accent palette using UISettings, with fallbacks to Windows Registry and Theme dictionaries.
    /// </summary>
    public static AccentPalette ReadSystemAccentPalette()
    {
        try
        {
            UISettings uISettings = _uiSettings ?? new UISettings();
            Color colorValue = uISettings.GetColorValue(UIColorType.Accent);
            Color colorValue2 = uISettings.GetColorValue(UIColorType.AccentLight1);
            Color colorValue3 = uISettings.GetColorValue(UIColorType.AccentLight2);
            Color colorValue4 = uISettings.GetColorValue(UIColorType.AccentLight3);
            Color colorValue5 = uISettings.GetColorValue(UIColorType.AccentDark1);
            Color colorValue6 = uISettings.GetColorValue(UIColorType.AccentDark2);
            Color colorValue7 = uISettings.GetColorValue(UIColorType.AccentDark3);
            return new AccentPalette(colorValue, colorValue2, colorValue3, colorValue4, colorValue5, colorValue6, colorValue7);
        }
        catch
        {
            // 1. Fallback to Windows Registry DWM accent query
            Color? regAccent = ReadRegistryAccentColor();
            if (regAccent.HasValue)
            {
                return FresnelPaletteGenerator.FromBase(regAccent.Value);
            }

            // 2. Fallback to application resource dictionaries
            AccentPalette fallbackPalette = FresnelPaletteGenerator.FromBase(ColorHelper.FromHex("#0078D4"));
            return new AccentPalette(
                TryGetColorResource("SystemAccentColor", fallbackPalette.Default),
                TryGetColorResource("SystemAccentColorLight1", fallbackPalette.Light1),
                TryGetColorResource("SystemAccentColorLight2", fallbackPalette.Light2),
                TryGetColorResource("SystemAccentColorLight3", fallbackPalette.Light3),
                TryGetColorResource("SystemAccentColorDark1", fallbackPalette.Dark1),
                TryGetColorResource("SystemAccentColorDark2", fallbackPalette.Dark2),
                TryGetColorResource("SystemAccentColorDark3", fallbackPalette.Dark3));
        }
    }

    /// <summary>
    /// Safely attempts to extract a color resource from Application.Current.Resources without triggering sealed dictionary mutations.
    /// </summary>
    public static Color TryGetColorResource(string key, Color fallback)
    {
        try
        {
            return TryGetColorResource(Application.Current.Resources, key, out var color) ? color : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// Traverses a ResourceDictionary and its merged/theme dictionaries safely to locate a Color resource.
    /// </summary>
    public static bool TryGetColorResource(ResourceDictionary dictionary, string key, out Color color)
    {
        if (dictionary == null)
        {
            color = default;
            return false;
        }
        if (dictionary.TryGetValue(key, out var value) && value is Color color2)
        {
            color = color2;
            return true;
        }
        if (dictionary.ThemeDictionaries != null)
        {
            foreach (ResourceDictionary item in dictionary.ThemeDictionaries.Values.OfType<ResourceDictionary>())
            {
                if (TryGetColorResource(item, key, out color))
                {
                    return true;
                }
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

    #endregion
}
