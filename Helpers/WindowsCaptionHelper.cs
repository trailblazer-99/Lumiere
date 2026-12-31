using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Helpers
{
    public class CaptionThemeInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool IsSelected { get; set; }
        public bool IsCustom { get; set; }
    }

    public sealed record CaptionStyleSettings(
        int CaptionColorCode,
        int CaptionOpacityCode,
        int CaptionSizeCode,
        int CaptionFontStyleCode,
        int CaptionEdgeEffectCode,
        int BackgroundColorCode,
        int BackgroundOpacityCode,
        int RegionColorCode,
        int RegionOpacityCode);

    public static class WindowsCaptionHelper
    {
        private const string HKLM_THEMES_PATH = @"SOFTWARE\Microsoft\Windows\CurrentVersion\ClosedCaptioning\Theme";
        private const string HKCU_THEMES_PATH = @"Software\Microsoft\Windows\CurrentVersion\ClosedCaptioning\Theme";
        private const string HKCU_CC_PATH = @"Software\Microsoft\Windows\CurrentVersion\ClosedCaptioning";

        public static readonly (string Id, string Name)[] StandardThemes = new[]
        {
            ("{642F4BD2-475F-4802-9B13-95261896CB1C}", "Default"),
            ("{ADDF2B19-ED5E-4778-AFB2-3AE1C8EC8DB8}", "White on black"),
            ("{BA209C4E-1A6C-49A2-8AE2-A02476F598BF}", "Small caps"),
            ("{C9FC6A2C-D04B-41BB-BC5A-B764515C29FD}", "Large text"),
            ("{DF834234-A0EF-4E2A-BB87-C40E5D1CFC8C}", "Yellow on blue")
        };

        public static List<CaptionThemeInfo> GetWindowsCaptionThemes()
        {
            var list = new List<CaptionThemeInfo>();
            string currentSelectedId = GetCurrentSelectedThemeId();

            // 1. Standard Built-in Windows Themes
            foreach (var (id, name) in StandardThemes)
            {
                bool isSelected = string.Equals(id, currentSelectedId, StringComparison.OrdinalIgnoreCase);
                list.Add(new CaptionThemeInfo
                {
                    Id = id,
                    Name = name,
                    IsSelected = isSelected,
                    IsCustom = false
                });
            }

            // 2. Custom User-Created Themes from Windows Settings
            try
            {
                using var customKey = Registry.CurrentUser.OpenSubKey(HKCU_THEMES_PATH);
                if (customKey != null)
                {
                    foreach (var subKeyName in customKey.GetSubKeyNames())
                    {
                        using var themeSubKey = customKey.OpenSubKey(subKeyName);
                        if (themeSubKey != null)
                        {
                            string themeName = themeSubKey.GetValue("ThemeName")?.ToString() ?? "";
                            if (!string.IsNullOrWhiteSpace(themeName))
                            {
                                bool isSelected = string.Equals(subKeyName, currentSelectedId, StringComparison.OrdinalIgnoreCase);
                                list.Add(new CaptionThemeInfo
                                {
                                    Id = subKeyName,
                                    Name = themeName,
                                    IsSelected = isSelected,
                                    IsCustom = true
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WindowsCaptionHelper] Error enumerating custom themes: {ex.Message}");
            }

            // If nothing is selected, default to the first one
            if (!list.Exists(t => t.IsSelected) && list.Count > 0)
            {
                list[0].IsSelected = true;
            }

            return list;
        }

        public static string GetCurrentSelectedThemeId()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(HKCU_CC_PATH);
                if (key != null)
                {
                    var val = key.GetValue("CurrentSelectedTheme")?.ToString();
                    if (!string.IsNullOrEmpty(val))
                    {
                        return val;
                    }
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

            return StandardThemes[0].Id;
        }

        public static bool SetWindowsCaptionTheme(string themeId)
        {
            if (string.IsNullOrWhiteSpace(themeId)) return false;

            try
            {
                using var ccKey = Registry.CurrentUser.OpenSubKey(HKCU_CC_PATH, true);
                if (ccKey == null) return false;

                // Look up the source theme BEFORE mutating CurrentSelectedTheme so an invalid ID
                // never clears all 9 OS caption keys.
                RegistryKey? sourceKey = null;
                try
                {
                    sourceKey = Registry.CurrentUser.OpenSubKey($@"{HKCU_THEMES_PATH}\{themeId}");
                    if (sourceKey == null)
                    {
                        sourceKey = Registry.LocalMachine.OpenSubKey($@"{HKLM_THEMES_PATH}\{themeId}");
                    }
                    if (sourceKey == null)
                    {
                        return false;
                    }

                    // Set CurrentSelectedTheme
                    ccKey.SetValue("CurrentSelectedTheme", themeId, RegistryValueKind.String);

                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "CaptionColor", "CaptionColor");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "CaptionTransparency", "CaptionOpacity");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "CaptionSize", "CaptionSize");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "CaptionStyle", "CaptionFontStyle");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "CaptionEffects", "CaptionEdgeEffect");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "BackgroundColor", "BackgroundColor");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "BackgroundTransparency", "BackgroundOpacity");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "WindowColor", "RegionColor");
                    ApplyOrClearCaptionProperty(sourceKey, ccKey, "WindowTransparency", "RegionOpacity");
                }
                finally
                {
                    sourceKey?.Dispose();
                }

                // Broadcast setting change off the UI thread so Windows OS and MediaPlayerElement reload caption styling
                _ = Task.Run(BroadcastCaptionSettingChange);

                // Refresh active subtitles presentation without destroying the track selection
                RefreshCurrentSubtitlesPresentation();
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WindowsCaptionHelper] SetWindowsCaptionTheme failed: {ex.Message}");
                return false;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            UIntPtr wParam,
            string? lParam,
            uint fuFlags,
            uint uTimeout,
            out UIntPtr lpdwResult);

        private const int HWND_BROADCAST = 0xffff;
        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        public static void BroadcastCaptionSettingChange()
        {
            try
            {
                SendMessageTimeout(
                    (IntPtr)HWND_BROADCAST,
                    WM_SETTINGCHANGE,
                    UIntPtr.Zero,
                    "ClosedCaptioning",
                    SMTO_ABORTIFHUNG,
                    1000,
                    out _);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WindowsCaptionHelper] BroadcastCaptionSettingChange error: {ex.Message}");
            }
        }

        private static void ApplyOrClearCaptionProperty(RegistryKey? src, RegistryKey dst, string srcProp, string dstProp)
        {
            var val = src?.GetValue(srcProp);
            if (ShouldDeleteCaptionPropertyValue(val))
            {
                dst.DeleteValue(dstProp, throwOnMissingValue: false);
            }
            else
            {
                dst.SetValue(dstProp, val!);
            }
        }

        public static bool ShouldDeleteCaptionPropertyValue(object? sourceValue) => sourceValue == null;

        public static CaptionStyleSettings GetCurrentCaptionStyle()
        {
            int capColor = 1, capOpacity = 1, capSize = 2, capStyle = 4, capEffect = 1;
            int bgColor = 2, bgOpacity = 2, regColor = 2, regOpacity = 4;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(HKCU_CC_PATH);
                if (key != null)
                {
                    capColor = ReadInt(key, "CaptionColor", 1);
                    capOpacity = ReadInt(key, "CaptionOpacity", 1);
                    capSize = ReadInt(key, "CaptionSize", 2);
                    capStyle = ReadInt(key, "CaptionFontStyle", 4);
                    capEffect = ReadInt(key, "CaptionEdgeEffect", 1);
                    bgColor = ReadInt(key, "BackgroundColor", 2);
                    bgOpacity = ReadInt(key, "BackgroundOpacity", 2);
                    regColor = ReadInt(key, "RegionColor", 2);
                    regOpacity = ReadInt(key, "RegionOpacity", 4);
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx, isExpected: true); }

            return new CaptionStyleSettings(capColor, capOpacity, capSize, capStyle, capEffect, bgColor, bgOpacity, regColor, regOpacity);
        }

        private static int ReadInt(RegistryKey key, string name, int fallback)
        {
            object? raw = key.GetValue(name);
            if (raw == null) return fallback;
            try { return Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static (byte R, byte G, byte B) ResolveCaptionColor(int code, bool isForeground) => code switch
        {
            1 => (255, 255, 255), // White
            2 => (0, 0, 0),       // Black
            3 => (255, 0, 0),     // Red
            4 => (0, 255, 0),     // Green
            5 => (0, 0, 255),     // Blue
            6 => (255, 255, 0),   // Yellow
            7 => (255, 0, 255),   // Magenta
            8 => (0, 255, 255),   // Cyan
            _ => isForeground ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0)
        };

        public static double ResolveCaptionOpacity(int code, double defaultAlpha) => code switch
        {
            1 => 1.0,  // Opaque
            2 => 0.75, // Translucent
            3 => 0.25, // Semitransparent
            4 => 0.0,  // Transparent
            _ => defaultAlpha
        };

        public static double ResolveCaptionSizeScale(int code) => code switch
        {
            1 => 0.5,  // 50%
            2 => 1.0,  // 100%
            3 => 1.5,  // 150%
            4 => 2.0,  // 200%
            _ => 1.0
        };

        public static string ResolveCaptionFontFamily(int code) => code switch
        {
            1 => "Courier New",     // Mono Serif
            2 => "Times New Roman", // Proportional Serif
            3 => "Consolas",        // Mono Sans Serif
            4 => "Segoe UI",        // Proportional Sans Serif
            5 => "Comic Sans MS",   // Casual
            6 => "Segoe Script",    // Cursive
            7 => "Segoe UI",        // Small Caps (paired with FontCapitals.SmallCaps)
            _ => "Segoe UI"
        };

        public static bool IsSmallCapsFontStyle(int code) => code == 7;

        public static void RefreshCurrentSubtitlesPresentation()
        {
            try
            {
                Services.Display.FrameServerPresenterController.NotifyCaptionStyleChanged();
                var playback = AppServices.PlaybackViewModel?.Session;
                if (playback != null)
                {
                    int activeIndex = playback.GetActiveSubtitleTrackIndex();
                    if (activeIndex >= 0)
                    {
                        playback.SetSubtitleTrack(activeIndex);
                    }
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        public static async Task OpenWindowsCaptionSettings()
        {
            try
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:easeofaccess-closedcaptioning"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WindowsCaptionHelper] Failed to open Windows caption settings: {ex.Message}");
            }
        }
    }
}
