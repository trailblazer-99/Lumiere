using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Theme;

/// <summary>
/// Manages system backdrops (Mica, MicaAlt, DesktopAcrylic) and DWM glass surface configuration.
/// Ensures 0x800F0902 safe resource dictionary updates without mutating sealed application dictionaries.
/// </summary>
public static class WindowBackdropManager
{
    private static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);

    #region DWM Glass Surface Configuration

    [DllImport("dwmapi.dll", PreserveSig = true)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38; // 0 = Auto, 1 = None, 2 = MainWindow (Mica), 3 = TransientWindow (Acrylic), 4 = TabbedWindow (MicaAlt)
    public const int DWMWA_MICA_EFFECT = 1029;

    /// <summary>
    /// Configures DWM system backdrop and dark mode attributes for the target window handle.
    /// </summary>
    public static bool ConfigureDwmGlassSurface(IntPtr hwnd, AppThemeBackdrop backdrop, bool isDarkMode)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            int darkModeVal = isDarkMode ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkModeVal, sizeof(int));

            // In WinUI 3, Windows App SDK's SystemBackdrop (MicaBackdrop and DesktopAcrylicBackdrop)
            // handles compositor targets and DWM backdrop integration internally.
            // Explicitly calling DWMWA_SYSTEMBACKDROP_TYPE interferes with the WinUI swapchain,
            // EXCEPT for Solid where we explicitly request DWMSBT_NONE (1) to clear DWM state.
            if (backdrop == AppThemeBackdrop.Solid || (backdrop == AppThemeBackdrop.BackdropStudio && AppServices.Settings?.Current?.StudioWindowBase == AppThemeBackdrop.Solid))
            {
                int none = 1; // DWMSBT_NONE
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    #endregion

    #region System Backdrop Factories

    /// <summary>
    /// Creates a WinUI SystemBackdrop instance corresponding to the specified AppThemeBackdrop option.
    /// </summary>
    public static SystemBackdrop? CreateSystemBackdrop(AppThemeBackdrop backdropType)
    {
        return backdropType switch
        {
            AppThemeBackdrop.Mica => new MicaBackdrop
            {
                Kind = MicaKind.Base
            },
            AppThemeBackdrop.MicaAlt => new MicaBackdrop
            {
                Kind = MicaKind.BaseAlt
            },
            AppThemeBackdrop.Acrylic => new DesktopAcrylicBackdrop(),
            AppThemeBackdrop.Solid => null,
            AppThemeBackdrop.Fluent => new MicaBackdrop
            {
                Kind = MicaKind.BaseAlt
            },
            AppThemeBackdrop.CinematicAdaptive => new MicaBackdrop
            {
                Kind = MicaKind.Base
            },
            AppThemeBackdrop.BackdropStudio => CreateStudioSystemBackdrop(),
            AppThemeBackdrop.LiquidGlass => new MicaBackdrop
            {
                Kind = MicaKind.BaseAlt
            },
            _ => new MicaBackdrop(),
        };
    }

    internal static AppThemeBackdrop ResolveStudioWindowBase()
    {
        var baseBackdrop = (AppServices.Settings?.Current?.StudioWindowBase).GetValueOrDefault();
        return baseBackdrop is AppThemeBackdrop.Mica or AppThemeBackdrop.MicaAlt or AppThemeBackdrop.Acrylic or AppThemeBackdrop.Solid
            ? baseBackdrop
            : AppThemeBackdrop.Mica;
    }

    /// <summary>
    /// Creates a SystemBackdrop tailored for studio window presets.
    /// </summary>
    public static SystemBackdrop? CreateStudioSystemBackdrop()
    {
        return ResolveStudioWindowBase() switch
        {
            AppThemeBackdrop.Mica => (SystemBackdrop?)new MicaBackdrop
            {
                Kind = MicaKind.Base
            },
            AppThemeBackdrop.MicaAlt => new MicaBackdrop
            {
                Kind = MicaKind.BaseAlt
            },
            AppThemeBackdrop.Acrylic => new DesktopAcrylicBackdrop(),
            AppThemeBackdrop.Solid => null,
            _ => new MicaBackdrop(),
        };
    }

    /// <summary>
    /// Creates a SystemBackdrop suitable for flyout presenters.
    /// </summary>
    public static SystemBackdrop? CreateSystemBackdropForFlyout()
    {
        return CreateSystemBackdrop(AppServices.Settings.Current.BackdropType);
    }

    #endregion

    #region Backdrop Theme Application

    /// <summary>
    /// Configures scoped control, card, glass, and flyout brushes matching the selected backdrop and effective element theme.
    /// </summary>
    public static void ApplyBackdropTheme(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)
    {
        try
        {
            if (App.MainWindowContent == null ||
                LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive)
            {
                return;
            }
            bool flag = Helpers.ThemeHelper.ResolveIsLight(effectiveTheme);
            Color color;
            Color color2;
            Color color3;
            Color color4;
            Color color5;
            Color color6;
            Color color7;
            Color color8;
            Color color9;
            Color color10;
            Color color11;
            Color color12;
            switch (backdrop)
            {
                case AppThemeBackdrop.MicaAlt:
                    if (flag)
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(184, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(144, 248, 248, 250);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(128, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(179, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(144, 249, 249, 249);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(100, 245, 245, 245);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(179, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(144, 249, 249, 249);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(240, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                    }
                    else
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(24, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(14, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(26, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(80, 28, 28, 34);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(22, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(14, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(22, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(38, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                    }
                    break;
                case AppThemeBackdrop.Acrylic:
                    if (flag)
                    {
                        // Light Acrylic: Frosted elevated surfaces with 0-alpha layer fill so Desktop Acrylic shines through
                        color = Microsoft.UI.ColorHelper.FromArgb(196, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(156, 246, 246, 250);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(204, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(224, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(150, 240, 240, 246);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(204, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(224, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(236, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(28, 0, 0, 0);
                    }
                    else
                    {
                        // Dark Acrylic: High-contrast translucent charcoal surfaces with 0-alpha layer fill so Desktop Acrylic shines through
                        color = Microsoft.UI.ColorHelper.FromArgb(148, 28, 28, 34);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(118, 22, 22, 28);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(158, 36, 36, 44);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(184, 48, 48, 58);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(112, 20, 20, 26);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(158, 36, 36, 44);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(184, 48, 48, 58);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(204, 26, 26, 34);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(34, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                    }
                    break;
                case AppThemeBackdrop.Solid:
                    if (flag)
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 245, 245, 248);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 220, 220, 226);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 240, 240, 245);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 230, 230, 236);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 218, 218, 224);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 248, 248, 250);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 218, 218, 224);
                    }
                    else
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 42, 42, 46);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 34, 34, 38);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 62, 62, 70);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 42, 42, 46);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 52, 52, 58);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 64, 64, 72);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 40, 40, 46);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 62, 62, 70);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 52, 52, 58);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 60, 60, 68);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 38, 38, 44);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 62, 62, 70);
                    }
                    break;
                case AppThemeBackdrop.Fluent:
                    // Authentic Fluent 2 Layered Design over MicaAlt shell:
                    // Crisp elevated cards & tactile controls over a softly tinted LayerOnMicaBaseAlt canvas
                    if (flag)
                    {
                        // Light: CardBackgroundFillColorDefaultBrush — crisp white card over tinted Layer 1
                        color = Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255);
                        // CardBackgroundFillColorSecondaryBrush
                        color2 = Microsoft.UI.ColorHelper.FromArgb(236, 245, 246, 250);
                        // CardStrokeColorDefaultBrush
                        color3 = Microsoft.UI.ColorHelper.FromArgb(26, 0, 0, 0);
                        // LayerFillColorDefaultBrush — LayerOnMicaBaseAlt tinted canvas so white cards separate clearly
                        color4 = Microsoft.UI.ColorHelper.FromArgb(204, 244, 245, 249);
                        // ControlFillColorDefaultBrush
                        color5 = Microsoft.UI.ColorHelper.FromArgb(255, 248, 249, 252);
                        // ControlFillColorSecondaryBrush — hover
                        color6 = Microsoft.UI.ColorHelper.FromArgb(255, 239, 241, 246);
                        // ControlFillColorTertiaryBrush — pressed
                        color7 = Microsoft.UI.ColorHelper.FromArgb(255, 229, 232, 239);
                        // ControlStrokeColorDefaultBrush
                        color8 = Microsoft.UI.ColorHelper.FromArgb(34, 0, 0, 0);
                        // TextControlBackground
                        color9 = Microsoft.UI.ColorHelper.FromArgb(255, 248, 249, 252);
                        // TextControlBackgroundPointerOver
                        color10 = Microsoft.UI.ColorHelper.FromArgb(255, 252, 252, 255);
                        // TextControlBackgroundFocused
                        color11 = Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255);
                        // TextControlBorderBrush
                        color12 = Microsoft.UI.ColorHelper.FromArgb(38, 0, 0, 0);
                    }
                    else
                    {
                        // Dark: CardBackgroundFillColorDefaultBrush — elevated charcoal tier over Layer 1
                        color = Microsoft.UI.ColorHelper.FromArgb(212, 46, 46, 53);
                        // CardBackgroundFillColorSecondaryBrush — secondary tier
                        color2 = Microsoft.UI.ColorHelper.FromArgb(196, 38, 38, 44);
                        // CardStrokeColorDefaultBrush
                        color3 = Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255);
                        // LayerFillColorDefaultBrush — Dark LayerOnMicaBaseAlt smoky sheet letting MicaAlt warmth glow cleanly
                        color4 = Microsoft.UI.ColorHelper.FromArgb(148, 34, 34, 40);
                        // ControlFillColorDefaultBrush — tactile Dark keycap fill
                        color5 = Microsoft.UI.ColorHelper.FromArgb(220, 56, 56, 64);
                        // ControlFillColorSecondaryBrush — hover
                        color6 = Microsoft.UI.ColorHelper.FromArgb(232, 66, 66, 75);
                        // ControlFillColorTertiaryBrush — pressed
                        color7 = Microsoft.UI.ColorHelper.FromArgb(208, 44, 44, 50);
                        // ControlStrokeColorDefaultBrush
                        color8 = Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255);
                        // TextControlBackground — recessed input well inside Dark card
                        color9 = Microsoft.UI.ColorHelper.FromArgb(204, 32, 32, 38);
                        // TextControlBackgroundPointerOver
                        color10 = Microsoft.UI.ColorHelper.FromArgb(220, 40, 40, 48);
                        // TextControlBackgroundFocused
                        color11 = Microsoft.UI.ColorHelper.FromArgb(245, 30, 30, 36);
                        // TextControlBorderBrush
                        color12 = Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255);
                    }
                    break;
                case AppThemeBackdrop.CinematicAdaptive:
                    {
                        MainWindow? mainWindowInstance = App.MainWindowInstance;
                        if ((object)mainWindowInstance != null && mainWindowInstance.IsVideoPlaybackActive)
                        {
                            // Obsidian Theater tier above #09090B canvas: clear step from layer -> card -> control vs recessed input
                            color = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 21, 21, 27);
                            color2 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 16, 16, 21);
                            color3 = Microsoft.UI.ColorHelper.FromArgb(30, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color4 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 13, 13, 17);
                            color5 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 30, 30, 38);
                            color6 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 40, 40, 50);
                            color7 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 22, 22, 28);
                            color8 = Microsoft.UI.ColorHelper.FromArgb(34, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color9 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 14, 14, 19);
                            color10 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 22, 22, 29);
                            color11 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 18, 18, 24);
                            color12 = Microsoft.UI.ColorHelper.FromArgb(36, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        }
                        else
                        {
                            if (flag)
                            {
                                // Idle Light: Crisp elevated white cards over gentle ambient Mica wash
                                color = Microsoft.UI.ColorHelper.FromArgb(228, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color2 = Microsoft.UI.ColorHelper.FromArgb(204, 246, 246, 250);
                                color3 = Microsoft.UI.ColorHelper.FromArgb(22, 0, 0, 0);
                                color4 = Microsoft.UI.ColorHelper.FromArgb(168, 248, 248, 252);
                                color5 = Microsoft.UI.ColorHelper.FromArgb(236, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color6 = Microsoft.UI.ColorHelper.FromArgb(245, 244, 244, 248);
                                color7 = Microsoft.UI.ColorHelper.FromArgb(236, 232, 232, 238);
                                color8 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                                color9 = Microsoft.UI.ColorHelper.FromArgb(224, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color10 = Microsoft.UI.ColorHelper.FromArgb(240, 250, 250, 252);
                                color11 = Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color12 = Microsoft.UI.ColorHelper.FromArgb(28, 0, 0, 0);
                            }
                            else
                            {
                                // Idle Dark: Elevated slate-charcoal tiers over subtle Mica
                                color = Microsoft.UI.ColorHelper.FromArgb(196, 36, 36, 42);
                                color2 = Microsoft.UI.ColorHelper.FromArgb(180, 28, 28, 34);
                                color3 = Microsoft.UI.ColorHelper.FromArgb(26, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color4 = Microsoft.UI.ColorHelper.FromArgb(128, 20, 20, 25);
                                color5 = Microsoft.UI.ColorHelper.FromArgb(212, 46, 46, 54);
                                color6 = Microsoft.UI.ColorHelper.FromArgb(224, 58, 58, 68);
                                color7 = Microsoft.UI.ColorHelper.FromArgb(196, 36, 36, 44);
                                color8 = Microsoft.UI.ColorHelper.FromArgb(30, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                                color9 = Microsoft.UI.ColorHelper.FromArgb(196, 24, 24, 30);
                                color10 = Microsoft.UI.ColorHelper.FromArgb(212, 34, 34, 42);
                                color11 = Microsoft.UI.ColorHelper.FromArgb(236, 22, 22, 28);
                                color12 = Microsoft.UI.ColorHelper.FromArgb(34, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            }
                        }
                        break;
                    }
                case AppThemeBackdrop.BackdropStudio:
                    ApplyBackdropTheme(ResolveStudioWindowBase(), effectiveTheme);
                    return;
                case AppThemeBackdrop.LiquidGlass:
                    {
                        double pass = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.PassThroughFactor;
                        double sheen = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.SheenFactor;
                        double density = Math.Pow(Math.Clamp(1.0 - pass, 0.0, 1.0), 1.35);
                        if (flag)
                        {
                            color = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(215.0 * density + 10.0), 10, 228), 252, 253, 255);
                            color2 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(152.0 * density + 6.0), 6, 178), 246, 249, 255);
                            color3 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);
                            color4 = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0);
                            color5 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(186.0 * density + 12.0), 12, 212), byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color6 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(226.0 * density + 24.0 * sheen), 20, 242), byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color7 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(144.0 * density + 8.0), 8, 175), 240, 244, 252);
                            color8 = Microsoft.UI.ColorHelper.FromArgb(22, 0, 0, 0);
                            color9 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(192.0 * density + 12.0), 12, 222), byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color10 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(228.0 * density + 20.0 * sheen), 20, 242), byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color11 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(238.0 * density + 18.0), 24, 248), byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color12 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                        }
                        else
                        {
                            color = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(164.0 * density + 8.0), 8, 182), 32, 36, 48);
                            color2 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(122.0 * density + 6.0), 6, 140), 24, 28, 38);
                            color3 = Microsoft.UI.ColorHelper.FromArgb(22, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color4 = Microsoft.UI.ColorHelper.FromArgb(0, 0, 0, 0);
                            color5 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(134.0 * density + 10.0), 10, 156), 40, 44, 58);
                            color6 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(176.0 * density + 22.0 * sheen), 18, 196), 52, 58, 76);
                            color7 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(102.0 * density + 8.0), 8, 122), 22, 26, 36);
                            color8 = Microsoft.UI.ColorHelper.FromArgb(24, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                            color9 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(138.0 * density + 10.0), 10, 160), 30, 34, 46);
                            color10 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(174.0 * density + 20.0 * sheen), 18, 196), 42, 48, 64);
                            color11 = Microsoft.UI.ColorHelper.FromArgb((byte)Math.Clamp((int)Math.Round(196.0 * density + 18.0), 20, 214), 28, 32, 44);
                            color12 = Microsoft.UI.ColorHelper.FromArgb(26, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        }
                        break;
                    }
                case AppThemeBackdrop.Mica:
                    // Official Windows 11 Fluent 2 Mica (MicaKind.Base) elevated surface & control tokens
                    if (flag)
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255);    // #B3FFFFFF CardBackgroundFillColorDefault
                        color2 = Microsoft.UI.ColorHelper.FromArgb(128, 246, 246, 246);   // #80F6F6F6 CardBackgroundFillColorSecondary
                        color3 = Microsoft.UI.ColorHelper.FromArgb(16, 0, 0, 0);          // #10000000 CardStrokeColorDefault
                        color4 = Microsoft.UI.ColorHelper.FromArgb(128, 255, 255, 255);   // #80FFFFFF LayerFillColorDefault
                        color5 = Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255);   // #B3FFFFFF ControlFillColorDefault
                        color6 = Microsoft.UI.ColorHelper.FromArgb(128, 249, 249, 249);   // #80F9F9F9 ControlFillColorSecondary
                        color7 = Microsoft.UI.ColorHelper.FromArgb(77, 249, 249, 249);    // #4DF9F9F9 ControlFillColorTertiary
                        color8 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);          // #14000000 ControlStrokeColorDefault
                        color9 = Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255);   // TextControlBackground
                        color10 = Microsoft.UI.ColorHelper.FromArgb(128, 249, 249, 249);  // TextControlBackgroundPointerOver
                        color11 = Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255);  // TextControlBackgroundFocused
                        color12 = Microsoft.UI.ColorHelper.FromArgb(22, 0, 0, 0);         // TextControlBorderBrush
                    }
                    else
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(16, 255, 255, 255);     // #10FFFFFF CardBackgroundFillColorDefault
                        color2 = Microsoft.UI.ColorHelper.FromArgb(10, 255, 255, 255);    // #0AFFFFFF CardBackgroundFillColorSecondary
                        color3 = Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255);    // #14FFFFFF CardStrokeColorDefault
                        color4 = Microsoft.UI.ColorHelper.FromArgb(76, 58, 58, 58);       // #4C3A3A3A LayerFillColorDefault
                        color5 = Microsoft.UI.ColorHelper.FromArgb(16, 255, 255, 255);    // ControlFillColorDefault
                        color6 = Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255);    // ControlFillColorSecondary
                        color7 = Microsoft.UI.ColorHelper.FromArgb(10, 255, 255, 255);    // ControlFillColorTertiary
                        color8 = Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255);    // ControlStrokeColorDefault
                        color9 = Microsoft.UI.ColorHelper.FromArgb(16, 255, 255, 255);    // TextControlBackground
                        color10 = Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255);   // TextControlBackgroundPointerOver
                        color11 = Microsoft.UI.ColorHelper.FromArgb(245, 30, 30, 34);     // TextControlBackgroundFocused
                        color12 = Microsoft.UI.ColorHelper.FromArgb(26, 255, 255, 255);   // TextControlBorderBrush
                    }
                    break;
                default:
                    if (flag)
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(55, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(35, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(80, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(70, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(105, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(45, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(70, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(105, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(135, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
                    }
                    else
                    {
                        color = Microsoft.UI.ColorHelper.FromArgb(14, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color2 = Microsoft.UI.ColorHelper.FromArgb(9, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color3 = Microsoft.UI.ColorHelper.FromArgb(26, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color4 = Microsoft.UI.ColorHelper.FromArgb(76, 32, 32, 32);
                        color5 = Microsoft.UI.ColorHelper.FromArgb(18, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color6 = Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color7 = Microsoft.UI.ColorHelper.FromArgb(10, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color8 = Microsoft.UI.ColorHelper.FromArgb(26, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color9 = Microsoft.UI.ColorHelper.FromArgb(18, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color10 = Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color11 = Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                        color12 = Microsoft.UI.ColorHelper.FromArgb(30, byte.MaxValue, byte.MaxValue, byte.MaxValue);
                    }
                    break;
            }
            string themeKey = (flag ? "Light" : "Dark");
            SetScopedBrush("CardBackgroundFillColorDefaultBrush", color, themeKey);
            SetScopedBrush("CardBackgroundFillColorSecondaryBrush", color2, themeKey);
            SetScopedBrush("CardStrokeColorDefaultBrush", color3, themeKey);
            SetScopedBrush("LayerFillColorDefaultBrush", color4, themeKey);
            SetScopedBrush("ControlFillColorDefaultBrush", color5, themeKey);
            SetScopedBrush("ControlFillColorSecondaryBrush", color6, themeKey);
            SetScopedBrush("ControlFillColorTertiaryBrush", color7, themeKey);
            SetScopedBrush("ControlStrokeColorDefaultBrush", color8, themeKey);
            SetScopedBrush("ComboBoxBackground", color5, themeKey);
            SetScopedBrush("ComboBoxBackgroundPointerOver", color6, themeKey);
            SetScopedBrush("ComboBoxBackgroundPressed", color7, themeKey);
            SetScopedBrush("ComboBoxBorderBrush", color8, themeKey);
            SetScopedBrush("ButtonBackground", color5, themeKey);
            SetScopedBrush("ButtonBackgroundPointerOver", color6, themeKey);
            SetScopedBrush("ButtonBackgroundPressed", color7, themeKey);
            SetScopedBrush("ButtonBorderBrush", color8, themeKey);
            SetScopedBrush("TextControlBackground", color9, themeKey);
            SetScopedBrush("TextControlBackgroundPointerOver", color10, themeKey);
            SetScopedBrush("TextControlBackgroundFocused", color11, themeKey);
            SetScopedBrush("TextControlBorderBrush", color12, themeKey);
            SetScopedBrush("LiquidGlassSidebarBrush", color4, themeKey);
            SetScopedBrush("LiquidGlassControlFill", color5, themeKey);
            SetScopedBrush("LiquidGlassControlPointerOverFill", color6, themeKey);
            SetScopedBrush("LiquidGlassControlPressedFill", color7, themeKey);
            Color color13 = (flag ? Microsoft.UI.ColorHelper.FromArgb(18, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(18, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color14 = (flag ? Microsoft.UI.ColorHelper.FromArgb(12, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(12, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            SetScopedBrush("SubtleFillColorSecondaryBrush", color13, themeKey);
            SetScopedBrush("SubtleFillColorTertiaryBrush", color14, themeKey);
            Color comboHover = flag ? Microsoft.UI.ColorHelper.FromArgb(18, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(22, byte.MaxValue, byte.MaxValue, byte.MaxValue);
            Color comboPressed = flag ? Microsoft.UI.ColorHelper.FromArgb(12, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(14, byte.MaxValue, byte.MaxValue, byte.MaxValue);
            Color comboSelectedHover = flag ? Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(28, byte.MaxValue, byte.MaxValue, byte.MaxValue);
            SetScopedBrush("ComboBoxItemBackgroundPointerOver", comboHover, themeKey);
            SetScopedBrush("ComboBoxItemBackgroundPressed", comboPressed, themeKey);
            SetScopedBrush("ComboBoxItemBackgroundSelected", comboHover, themeKey);
            SetScopedBrush("ComboBoxItemBackgroundSelectedUnfocused", comboPressed, themeKey);
            SetScopedBrush("ComboBoxItemBackgroundSelectedPointerOver", comboSelectedHover, themeKey);
            SetScopedBrush("ComboBoxItemBackgroundSelectedPressed", comboPressed, themeKey);
            SetScopedBrush("ExpanderHeaderBackground", color, themeKey);
            SetScopedBrush("ExpanderHeaderBackgroundPointerOver", color6, themeKey);
            SetScopedBrush("ExpanderHeaderBackgroundPressed", color7, themeKey);
            SetScopedBrush("ExpanderHeaderBorderBrush", color3, themeKey);
            SetScopedBrush("ExpanderContentBackground", color2, themeKey);
            SetScopedBrush("ExpanderContentBorderBrush", color3, themeKey);
            Color transparent = Transparent;
            Color color15 = (flag ? Microsoft.UI.ColorHelper.FromArgb(15, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(15, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color16 = (flag ? Microsoft.UI.ColorHelper.FromArgb(30, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(30, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color17 = (flag ? Microsoft.UI.ColorHelper.FromArgb(144, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(144, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color18 = (flag ? Microsoft.UI.ColorHelper.FromArgb(176, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(176, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color19 = (flag ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 93, 93, 93) : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color20 = (flag ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 0, 0, 0));
            SetScopedBrush("ToggleSwitchFillOff", transparent, themeKey);
            SetScopedBrush("ToggleSwitchFillOffPointerOver", color15, themeKey);
            SetScopedBrush("ToggleSwitchFillOffPressed", color16, themeKey);
            SetScopedBrush("ToggleSwitchStrokeOff", color17, themeKey);
            SetScopedBrush("ToggleSwitchStrokeOffPointerOver", color18, themeKey);
            SetScopedBrush("ToggleSwitchThumbFillOff", color19, themeKey);
            SetScopedBrush("ToggleSwitchThumbFillOffPointerOver", color19, themeKey);
            SetScopedBrush("ToggleSwitchThumbFillOn", color20, themeKey);
            SetScopedBrush("ToggleSwitchThumbFillOnPointerOver", color20, themeKey);
            SetScopedBrush("ToggleSwitchKnobFillOn", color20, themeKey);
            SetScopedBrush("ToggleSwitchKnobFillOnPointerOver", color20, themeKey);
            if (backdrop == AppThemeBackdrop.Solid)
            {
                Color color21 = (flag ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 243, 243, 243) : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 32, 32, 32));
                SetScopedBrush("SolidBackgroundFillColorBaseBrush", color21, themeKey);
            }
            SetScopedBrush("SliderContainerBackground", Transparent, themeKey);
            SetScopedBrush("SliderContainerBackgroundPointerOver", Transparent, themeKey);
            SetScopedBrush("SliderContainerBackgroundPressed", Transparent, themeKey);
            SetScopedBrush("SliderContainerBackgroundDisabled", Transparent, themeKey);
            Color color22 = (flag ? Microsoft.UI.ColorHelper.FromArgb(114, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(139, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color23 = (flag ? Microsoft.UI.ColorHelper.FromArgb(138, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(165, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color24 = (flag ? Microsoft.UI.ColorHelper.FromArgb(158, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(192, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            Color color25 = (flag ? Microsoft.UI.ColorHelper.FromArgb(64, 0, 0, 0) : Microsoft.UI.ColorHelper.FromArgb(64, byte.MaxValue, byte.MaxValue, byte.MaxValue));
            SetScopedBrush("ScrollBarThumbBackground", color22, themeKey);
            SetScopedBrush("ScrollBarPanningThumbBackground", color22, themeKey);
            SetScopedBrush("ScrollBarThumbFill", color22, themeKey);
            SetScopedBrush("ScrollBarThumbFillPointerOver", color23, themeKey);
            SetScopedBrush("ScrollBarThumbFillPressed", color24, themeKey);
            SetScopedBrush("ScrollBarThumbFillDisabled", color25, themeKey);
            SetScopedBrush("ScrollBarPanningThumbBackgroundDisabled", color25, themeKey);
            SetScopedBrush("ScrollBarThumbBackgroundThemeBrush", color22, themeKey);
            SetScopedBrush("ScrollBarThumbPointerOverBackgroundThemeBrush", color23, themeKey);
            SetScopedBrush("ScrollBarThumbPressedBackgroundThemeBrush", color24, themeKey);
            SetScopedBrush("ScrollBarPanningBackgroundThemeBrush", color22, themeKey);
            SetScopedBrush("ScrollBarTrackFill", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackFillPointerOver", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackFillDisabled", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackStroke", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackStrokePointerOver", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackStrokeDisabled", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackBackgroundThemeBrush", Transparent, themeKey);
            SetScopedBrush("ScrollBarTrackBorderThemeBrush", Transparent, themeKey);
            SetScopedBrush("ScrollBarBackground", Transparent, themeKey);
            SetScopedBrush("ScrollBarBackgroundPointerOver", Transparent, themeKey);
            SetScopedBrush("ScrollBarBackgroundDisabled", Transparent, themeKey);
            SetScopedBrush("ScrollBarBorderBrush", Transparent, themeKey);
            SetScopedBrush("ScrollBarBorderBrushPointerOver", Transparent, themeKey);
            SetScopedBrush("ScrollBarBorderBrushDisabled", Transparent, themeKey);

            AccentPalette accentPalette = FresnelPaletteGenerator.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault());
            Func<object> resourceFactory = () => ThemeHelper.GetFlyoutPresenterBackground(backdrop, effectiveTheme);
            Func<object> resourceFactory2 = () => ThemeHelper.GetFlyoutBorderBrush(backdrop, effectiveTheme);
            Func<object> resourceFactory3 = () => ThemeHelper.GetVolumeFlyoutBackground(backdrop, effectiveTheme);
            Func<object> resourceFactory4 = () => ThemeHelper.GetVolumeFlyoutBorderBrush(backdrop, effectiveTheme);
            Func<object> cbBgFactory = () => ThemeHelper.GetComboBoxDropDownBackground(backdrop, effectiveTheme);
            Func<object> cbBorderFactory = () => ThemeHelper.GetComboBoxDropDownBorderBrush(backdrop, effectiveTheme);
            SetScopedResource("FlyoutPresenterBackground", resourceFactory, themeKey);
            SetScopedResource("MenuFlyoutPresenterBackground", resourceFactory, themeKey);
            SetScopedResource("VolumeFlyoutPresenterBackground", resourceFactory3, themeKey);
            SetScopedResource("ComboBoxDropDownBackground", cbBgFactory, themeKey);
            SetScopedResource("AutoSuggestBoxSuggestionsListBackground", cbBgFactory, themeKey);
            SetScopedResource("FlyoutPresenterWindowBackground", () => new SolidColorBrush(Transparent), themeKey);
            SetScopedResource("SurfaceStrokeColorFlyoutBrush", resourceFactory2, themeKey);
            SetScopedResource("FlyoutBorderThemeBrush", resourceFactory2, themeKey);
            SetScopedResource("FlyoutPresenterBorderBrush", resourceFactory2, themeKey);
            SetScopedResource("MenuFlyoutPresenterBorderBrush", resourceFactory2, themeKey);
            SetScopedResource("VolumeFlyoutPresenterBorderBrush", resourceFactory4, themeKey);
            SetScopedResource("ComboBoxDropDownBorderBrush", cbBorderFactory, themeKey);
            SetScopedResource("AutoSuggestBoxSuggestionsListBorderBrush", cbBorderFactory, themeKey);
            Color color26;
            if (backdrop != AppThemeBackdrop.Solid)
            {
                color26 = (flag ? Microsoft.UI.ColorHelper.FromArgb(246, byte.MaxValue, byte.MaxValue, byte.MaxValue) : Microsoft.UI.ColorHelper.FromArgb(246, 30, 30, 34));
            }
            else
            {
                color26 = (flag ? Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 245, 245, 248) : Microsoft.UI.ColorHelper.FromArgb(byte.MaxValue, 34, 34, 38));
            }
            Color color27 = color26;
            SetScopedBrush("SelectionRibbonBackground", color27, themeKey);
            FresnelPaletteGenerator.ApplyTextControlFocusedBrushes(accentPalette);
            ThemeHelper.RefreshThemeBindings();
            (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.UpdateNavigationPaneTheming();
            FlyoutHelper.RefreshAllFlyouts();
            ComboBoxHelper.RefreshAllComboBoxes();
            MediaFlyoutHelper.RefreshActiveDialog();
        }
        catch (Exception)
        {
        }
    }

    #endregion

    #region Scoped Resource Manipulation (0x800F0902 Safe)

    /// <summary>
    /// Checks whether a ResourceDictionary is immutable, external, or attached to a live element in the visual tree.
    /// In WinUI 3, modifying live element dictionaries (such as MainWindowContent.Resources,
    /// page resources, or Application.Current.Resources) causes DirectUI to throw native first-chance COMException 0x800F0902.
    /// </summary>
    public static bool IsImmutableDictionary(ResourceDictionary? dict)
    {
        if (dict == null || dict.Source != null) return true;
        try
        {
            if (App.MainWindowContent != null && ReferenceEquals(dict, App.MainWindowContent.Resources))
                return true;
            if (App.MainWindowInstance?.ContentFrame?.Content is FrameworkElement fe && ReferenceEquals(dict, fe.Resources))
                return true;
            if (App.MainWindowInstance != null && ReferenceEquals(dict, App.MainWindowInstance.RootNavigationView?.Resources))
                return true;
            if (Application.Current != null && ReferenceEquals(dict, Application.Current.Resources))
                return true;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    /// <summary>
    /// Sets a SolidColorBrush on unsealed local Window and Content Frame dictionaries.
    /// Never mutates sealed Application.Current.Resources to avoid 0x800F0902 COMExceptions.
    /// </summary>
    public static void SetScopedBrush(string key, Color color, string themeKey)
    {
        HashSet<ResourceDictionary> visited = new HashSet<ResourceDictionary>();
        try
        {
            if (App.MainWindowContent != null)
            {
                ApplyToDictionary(App.MainWindowContent.Resources);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            if (App.MainWindowInstance?.ContentFrame?.Content is FrameworkElement frameworkElement)
            {
                ApplyToDictionary(frameworkElement.Resources);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        void ApplyToDictionary(ResourceDictionary dict)
        {
            if (dict == null || dict.Source != null || !visited.Add(dict)) return;
            if (IsImmutableDictionary(dict)) return;
            try
            {
                SetOrCreateBrush(dict, key, color);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    /// <summary>
    /// Inserts or updates a SolidColorBrush in an unsealed dictionary, skipping any dictionary with a non-null Source.
    /// Never touches ThemeDictionaries or MergedDictionaries to avoid 0x800F0902 COMExceptions.
    /// </summary>
    public static void SetOrCreateBrush(ResourceDictionary dictionary, string key, Color color)
    {
        if (dictionary == null || dictionary.Source != null)
        {
            return;
        }
        if (IsImmutableDictionary(dictionary))
        {
            return;
        }
        try
        {
            dictionary[key] = new SolidColorBrush(color);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Evaluates and sets a factory-produced resource on unsealed local Window and Content Frame dictionaries.
    /// Never mutates sealed Application.Current.Resources or ThemeDictionaries to avoid 0x800F0902 COMExceptions.
    /// </summary>
    public static void SetScopedResource(string key, Func<object> resourceFactory, string themeKey)
    {
        HashSet<ResourceDictionary> visited = new HashSet<ResourceDictionary>();
        try
        {
            if (App.MainWindowContent != null)
            {
                ApplyToDictionary(App.MainWindowContent.Resources);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try
        {
            if (App.MainWindowInstance?.ContentFrame?.Content is FrameworkElement frameworkElement)
            {
                ApplyToDictionary(frameworkElement.Resources);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        void ApplyToDictionary(ResourceDictionary dict)
        {
            if (dict == null || dict.Source != null || !visited.Add(dict)) return;
            if (IsImmutableDictionary(dict)) return;
            try
            {
                SetValue(dict);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        void SetValue(ResourceDictionary target)
        {
            if (target == null || target.Source != null) return;
            if (IsImmutableDictionary(target)) return;
            try
            {
                object obj5 = resourceFactory();
                target[key] = obj5;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    public static void SetScopedResource(string key, object resource, string themeKey)
    {
        SetScopedResource(key, () => resource, themeKey);
    }

    /// <summary>
    /// Configures a scoped AcrylicBrush on unsealed dictionaries for custom glass/translucency styling.
    /// </summary>
    public static void SetScopedAcrylicBrush(string key, Color tintColor, double tintOpacity, double tintLuminosity, Color fallbackColor, string themeKey)
    {
        SetScopedResource(key, () => new AcrylicBrush
        {
            AlwaysUseFallback = false,
            TintColor = tintColor,
            TintOpacity = tintOpacity,
            TintLuminosityOpacity = tintLuminosity,
            FallbackColor = fallbackColor
        }, themeKey);
    }

    private sealed class OriginalGlassSurfaceState
    {
        public object? Background { get; init; }
        public object? BorderBrush { get; init; }
        public object? Foreground { get; init; }
        public object? CornerRadius { get; init; }
        public bool HasApplied { get; set; }
    }

    private sealed class TrackedSurfaceTarget
    {
        public readonly WeakReference<FrameworkElement> Element;
        public readonly DependencyProperty BgProp;
        public readonly DependencyProperty BorderProp;
        public readonly DependencyProperty? FgProp;

        public TrackedSurfaceTarget(FrameworkElement element, DependencyProperty bgProp, DependencyProperty borderProp, DependencyProperty? fgProp)
        {
            Element = new WeakReference<FrameworkElement>(element);
            BgProp = bgProp;
            BorderProp = borderProp;
            FgProp = fgProp;
        }
    }

    private sealed class ActiveRootSurfaceTracker
    {
        public AppThemeBackdrop? ActiveMode;
        public System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState>? ActiveStateTable;
        public readonly List<TrackedSurfaceTarget> Targets = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, ActiveRootSurfaceTracker> _rootSurfaceTrackers = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalGlassStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalMicaStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalMicaAltStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalAcrylicStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalSolidStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalFluentStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalCinematicAdaptiveStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> _originalBackdropStudioStates = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, ThicknessBox> _originalFluentPagePaddings = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.Controls.ScrollViewer, object> _hookedScrollViewers = new();

    private sealed record ThicknessBox(Thickness Value);

    /// <summary>
    /// Restores any previously styled elements for an inactive backdrop mode in O(styled elements)
    /// and applies styling solely for <paramref name="activeBackdrop"/> in a single visual-tree pass.
    /// </summary>
    public static void ApplyActiveSurfaceStyling(DependencyObject? root, AppThemeBackdrop activeBackdrop, ElementTheme theme)
    {
        if (root == null) return;

        var tracker = _rootSurfaceTrackers.GetOrCreateValue(root);
        if (tracker.ActiveMode.HasValue && tracker.ActiveMode.Value != activeBackdrop)
        {
            RestoreTrackedTargets(root, tracker);
        }

        switch (activeBackdrop)
        {
            case AppThemeBackdrop.LiquidGlass:
                ApplyLiquidGlassSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.Mica:
                ApplyMicaSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.MicaAlt:
                ApplyMicaAltSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.Acrylic:
                ApplyAcrylicSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.Solid:
                ApplySolidSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.Fluent:
                ApplyFluentSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.CinematicAdaptive:
                ApplyCinematicAdaptiveSurfaceStylingCore(root, true, theme, tracker);
                break;
            case AppThemeBackdrop.BackdropStudio:
                ApplyBackdropStudioSurfaceStylingCore(root, true, theme, tracker);
                break;
        }
    }

    private static void RestoreTrackedTargets(DependencyObject root, ActiveRootSurfaceTracker tracker)
    {
        if (tracker.ActiveStateTable != null && tracker.Targets.Count > 0)
        {
            var stateTable = tracker.ActiveStateTable;
            for (int i = 0; i < tracker.Targets.Count; i++)
            {
                var target = tracker.Targets[i];
                if (target.Element.TryGetTarget(out var fe) &&
                    stateTable.TryGetValue(fe, out var state) &&
                    state.HasApplied)
                {
                    RestoreProperty(fe, target.BgProp, state.Background);
                    RestoreProperty(fe, target.BorderProp, state.BorderBrush);
                    if (target.FgProp != null)
                    {
                        RestoreProperty(fe, target.FgProp, state.Foreground);
                    }
                    if (fe is Microsoft.UI.Xaml.Controls.SplitButton sb)
                    {
                        sb.Resources.Remove("SplitButtonBackground");
                        sb.Resources.Remove("SplitButtonBorderBrush");
                        sb.Resources.Remove("SplitButtonForeground");
                    }
                    state.HasApplied = false;
                }
            }
            tracker.Targets.Clear();
        }

        if (tracker.ActiveMode is AppThemeBackdrop.Fluent or AppThemeBackdrop.BackdropStudio)
        {
            ApplyFluentPageTopPadding(root, effectiveEnable: false);
        }

        tracker.ActiveMode = null;
        tracker.ActiveStateTable = null;
    }

    private static void HandleLegacySurfaceStylingCall(
        DependencyObject? root,
        AppThemeBackdrop mode,
        bool enable,
        ElementTheme theme,
        Action<DependencyObject, bool, ElementTheme, ActiveRootSurfaceTracker> applyCore)
    {
        if (root == null) return;
        var tracker = _rootSurfaceTrackers.GetOrCreateValue(root);
        if (!enable)
        {
            if (tracker.ActiveMode == mode)
            {
                RestoreTrackedTargets(root, tracker);
            }
            return;
        }

        if (tracker.ActiveMode.HasValue && tracker.ActiveMode.Value != mode)
        {
            RestoreTrackedTargets(root, tracker);
        }
        applyCore(root, true, theme, tracker);
    }

    /// <summary>
    /// Applies or restores glossy Fresnel glass card surfaces across live visual subtrees without mutating
    /// sealed/live ResourceDictionaries (preventing WinUI 3 COMException 0x800F0902).
    /// </summary>
    private static (bool IsLight, double Pass, double Sheen, bool TransparencyEnabled, Brush CardBg, Brush SecondaryBg, Brush ControlBg, Brush RimBrush, Brush ControlFg)? _cachedLiquidGlassBrushSet;

    public static void ApplyLiquidGlassSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.LiquidGlass, enable, theme, ApplyLiquidGlassSurfaceStylingCore);

    private static void ApplyLiquidGlassSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        bool isLight = IsLightElementTheme(theme);
        bool effectiveEnable = enable && !LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive;

        Brush? cardBg = null;
        Brush? secondaryBg = null;
        Brush? controlBg = null;
        Brush? cardRim = null;
        Brush? controlFg = null;

        if (effectiveEnable)
        {
            double pass = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.PassThroughFactor;
            double sheen = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.SheenFactor;
            bool transparencyEnabled = SystemAccentProvider.IsTransparencyEnabled;

            if (_cachedLiquidGlassBrushSet is { } cached &&
                cached.IsLight == isLight &&
                cached.TransparencyEnabled == transparencyEnabled &&
                Math.Abs(cached.Pass - pass) < 0.005 &&
                Math.Abs(cached.Sheen - sheen) < 0.005)
            {
                cardBg = cached.CardBg;
                secondaryBg = cached.SecondaryBg;
                controlBg = cached.ControlBg;
                cardRim = cached.RimBrush;
                controlFg = cached.ControlFg;
            }
            else
            {
                cardBg = CreateLiquidGlassCardBrush(isLight);
                secondaryBg = CreateLiquidGlassSecondaryBrush(isLight);
                controlBg = CreateLiquidGlassControlBrush(isLight);
                cardRim = CreateLiquidGlassRimBrush(isLight);
                controlFg = new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White);
                _cachedLiquidGlassBrushSet = (isLight, pass, sheen, transparencyEnabled, cardBg, secondaryBg, controlBg, cardRim, controlFg);
            }
        }

        ApplyTrackedSurfaceSubtree(
            root,
            tracker,
            AppThemeBackdrop.LiquidGlass,
            _originalGlassStates,
            effectiveEnable,
            cardBg,
            secondaryBg,
            controlBg,
            cardRim,
            accentPalette: null,
            controlFg: controlFg);
    }

    /// <summary>
    /// Applies or restores Fluent 2 Mica card, control, input, and accent surfaces across live subtrees
    /// strictly when <see cref="AppThemeBackdrop.Mica"/> is active, without mutating sealed ResourceDictionaries.
    /// </summary>
    public static void ApplyMicaSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.Mica, enable, theme, ApplyMicaSurfaceStylingCore);

    private static void ApplyMicaSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        ApplyMicaVariantSurfaceStyling(
            root,
            tracker,
            AppThemeBackdrop.Mica,
            _originalMicaStates,
            enable,
            theme,
            lightCardColor: Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255),
            darkCardColor: Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255),
            lightSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(128, 246, 246, 246),
            darkSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(11, 255, 255, 255),
            lightHairlineColor: Microsoft.UI.ColorHelper.FromArgb(18, 0, 0, 0),
            darkHairlineColor: Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255),
            lightControlColor: Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255),
            darkControlColor: Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255));
    }

    /// <summary>
    /// Applies or restores Fluent 2 Mica Alt (<c>LayerOnMicaBaseAltFillColorDefault</c>) card, control, input, and accent surfaces
    /// across live subtrees strictly when <see cref="AppThemeBackdrop.MicaAlt"/> is active, without mutating sealed ResourceDictionaries.
    /// </summary>
    public static void ApplyMicaAltSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.MicaAlt, enable, theme, ApplyMicaAltSurfaceStylingCore);

    private static void ApplyMicaAltSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        ApplyMicaVariantSurfaceStyling(
            root,
            tracker,
            AppThemeBackdrop.MicaAlt,
            _originalMicaAltStates,
            enable,
            theme,
            lightCardColor: Microsoft.UI.ColorHelper.FromArgb(184, 255, 255, 255),
            darkCardColor: Microsoft.UI.ColorHelper.FromArgb(26, 255, 255, 255),
            lightSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(144, 248, 248, 250),
            darkSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(15, 255, 255, 255),
            lightHairlineColor: Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0),
            darkHairlineColor: Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255),
            lightControlColor: Microsoft.UI.ColorHelper.FromArgb(184, 255, 255, 255),
            darkControlColor: Microsoft.UI.ColorHelper.FromArgb(32, 255, 255, 255));
    }

    /// <summary>
    /// Applies or restores Desktop Acrylic elevated card, control, input, and accent surfaces
    /// across live subtrees strictly when <see cref="AppThemeBackdrop.Acrylic"/> is active, without mutating sealed ResourceDictionaries.
    /// </summary>
    public static void ApplyAcrylicSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.Acrylic, enable, theme, ApplyAcrylicSurfaceStylingCore);

    private static void ApplyAcrylicSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        ApplyMicaVariantSurfaceStyling(
            root,
            tracker,
            AppThemeBackdrop.Acrylic,
            _originalAcrylicStates,
            enable,
            theme,
            lightCardColor: Microsoft.UI.ColorHelper.FromArgb(196, 255, 255, 255),
            darkCardColor: Microsoft.UI.ColorHelper.FromArgb(154, 28, 28, 35),
            lightSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(156, 246, 246, 250),
            darkSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(122, 22, 22, 28),
            lightHairlineColor: Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0),
            darkHairlineColor: Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255),
            lightControlColor: Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255),
            darkControlColor: Microsoft.UI.ColorHelper.FromArgb(166, 38, 38, 46));
    }

    /// <summary>
    /// Applies or restores pure 100%-opaque Solid card, control, input, and accent surfaces
    /// across live subtrees strictly when <see cref="AppThemeBackdrop.Solid"/> is active, without mutating sealed ResourceDictionaries.
    /// </summary>
    public static void ApplySolidSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.Solid, enable, theme, ApplySolidSurfaceStylingCore);

    private static void ApplySolidSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        ApplyMicaVariantSurfaceStyling(
            root,
            tracker,
            AppThemeBackdrop.Solid,
            _originalSolidStates,
            enable,
            theme,
            lightCardColor: Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255),
            darkCardColor: Microsoft.UI.ColorHelper.FromArgb(255, 42, 42, 46),
            lightSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(255, 245, 245, 248),
            darkSecondaryColor: Microsoft.UI.ColorHelper.FromArgb(255, 34, 34, 38),
            lightHairlineColor: Microsoft.UI.ColorHelper.FromArgb(255, 218, 218, 224),
            darkHairlineColor: Microsoft.UI.ColorHelper.FromArgb(255, 62, 62, 70),
            lightControlColor: Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255),
            darkControlColor: Microsoft.UI.ColorHelper.FromArgb(255, 52, 52, 58));
    }

    public static Brush GetFluentLayerBackgroundBrush(bool isLight) =>
        new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(204, 244, 245, 249)
            : Microsoft.UI.ColorHelper.FromArgb(148, 34, 34, 40));

    public static Brush GetFluentLayerBorderBrush(bool isLight) =>
        new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(26, 0, 0, 0)
            : Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255));

    public static Brush GetStudioLayerBackgroundBrush(bool isLight, AppThemeBackdrop studioBase) =>
        studioBase == AppThemeBackdrop.Solid
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 250, 250, 252)
                : Microsoft.UI.ColorHelper.FromArgb(255, 36, 36, 42))
            : new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(224, 250, 250, 253)
                : Microsoft.UI.ColorHelper.FromArgb(184, 28, 28, 34));

    public static Brush GetStudioLayerBorderBrush(bool isLight, AppThemeBackdrop studioBase) =>
        studioBase == AppThemeBackdrop.Solid
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 220, 220, 226)
                : Microsoft.UI.ColorHelper.FromArgb(255, 58, 58, 66))
            : new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0)
                : Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255));

    public static LinearGradientBrush CreateFluentCardElevationBorderBrush(bool isLight)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0.0),
            EndPoint = new Windows.Foundation.Point(0.5, 1.0)
        };
        if (isLight)
        {
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(26, 0, 0, 0) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.94, Color = Microsoft.UI.ColorHelper.FromArgb(26, 0, 0, 0) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(44, 0, 0, 0) });
        }
        else
        {
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.16, Color = Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255) });
        }
        return brush;
    }

    public static LinearGradientBrush CreateFluentControlElevationBorderBrush(bool isLight)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0.0),
            EndPoint = new Windows.Foundation.Point(0.5, 1.0)
        };
        if (isLight)
        {
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(30, 0, 0, 0) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.90, Color = Microsoft.UI.ColorHelper.FromArgb(36, 0, 0, 0) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(60, 0, 0, 0) });
        }
        else
        {
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(36, 255, 255, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.16, Color = Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(20, 255, 255, 255) });
        }
        return brush;
    }

    /// <summary>
    /// Applies or restores Fluent 2 layered card, directional elevation stroke, recessed input, and control styling
    /// across live subtrees when <see cref="AppThemeBackdrop.Fluent"/> is active, without mutating sealed dictionaries.
    /// </summary>
    public static void ApplyFluentSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.Fluent, enable, theme, ApplyFluentSurfaceStylingCore);

    private static void ApplyFluentSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        bool isLight = IsLightElementTheme(theme);
        bool effectiveEnable = enable && !LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive;

        var palette = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault());
        Brush? cardBg = effectiveEnable
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255)
                : Microsoft.UI.ColorHelper.FromArgb(212, 46, 46, 53))
            : null;
        Brush? secondaryBg = effectiveEnable
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(224, 246, 246, 250)
                : Microsoft.UI.ColorHelper.FromArgb(196, 38, 38, 44))
            : null;
        Brush? controlBg = effectiveEnable
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 248, 249, 252)
                : Microsoft.UI.ColorHelper.FromArgb(220, 56, 56, 64))
            : null;
        Brush? inputBg = effectiveEnable
            ? new SolidColorBrush(isLight
                ? Microsoft.UI.ColorHelper.FromArgb(255, 248, 249, 252)
                : Microsoft.UI.ColorHelper.FromArgb(204, 32, 32, 38))
            : null;
        Brush? cardBorder = effectiveEnable ? CreateFluentCardElevationBorderBrush(isLight) : null;
        Brush? controlBorder = effectiveEnable ? CreateFluentControlElevationBorderBrush(isLight) : null;
        Brush? controlFg = effectiveEnable
            ? new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White)
            : null;

        ApplyTrackedSurfaceSubtree(
            root,
            tracker,
            AppThemeBackdrop.Fluent,
            _originalFluentStates,
            effectiveEnable,
            cardBg,
            secondaryBg,
            controlBg,
            cardBorder,
            accentPalette: effectiveEnable ? palette : null,
            controlFg: controlFg,
            controlBorderBrush: controlBorder,
            inputBg: inputBg);

        ApplyFluentPageTopPadding(root, effectiveEnable);
    }

    /// <summary>
    /// Applies or restores dual-state Cinematic Adaptive card, control, recessed input, and theater styling
    /// across live visual subtrees without mutating sealed dictionaries.
    /// </summary>
    public static void ApplyCinematicAdaptiveSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.CinematicAdaptive, enable, theme, ApplyCinematicAdaptiveSurfaceStylingCore);

    private static void ApplyCinematicAdaptiveSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        bool isCinemaVideo = (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive == true;
        bool isLight = !isCinemaVideo && IsLightElementTheme(theme);
        bool effectiveEnable = enable && !LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive;

        var palette = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault());
        Brush? cardBg = effectiveEnable
            ? new SolidColorBrush(isCinemaVideo
                ? Microsoft.UI.ColorHelper.FromArgb(255, 21, 21, 27)
                : (isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(228, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(196, 36, 36, 42)))
            : null;
        Brush? secondaryBg = effectiveEnable
            ? new SolidColorBrush(isCinemaVideo
                ? Microsoft.UI.ColorHelper.FromArgb(255, 16, 16, 21)
                : (isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(204, 246, 246, 250)
                    : Microsoft.UI.ColorHelper.FromArgb(180, 28, 28, 34)))
            : null;
        Brush? controlBg = effectiveEnable
            ? new SolidColorBrush(isCinemaVideo
                ? Microsoft.UI.ColorHelper.FromArgb(255, 30, 30, 38)
                : (isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(212, 46, 46, 54)))
            : null;
        Brush? inputBg = effectiveEnable
            ? new SolidColorBrush(isCinemaVideo
                ? Microsoft.UI.ColorHelper.FromArgb(255, 14, 14, 19)
                : (isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(224, 255, 255, 255)
                    : Microsoft.UI.ColorHelper.FromArgb(196, 24, 24, 30)))
            : null;
        Brush? hairlineBorder = effectiveEnable
            ? new SolidColorBrush(isCinemaVideo
                ? Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255)
                : (isLight
                    ? Microsoft.UI.ColorHelper.FromArgb(22, 0, 0, 0)
                    : Microsoft.UI.ColorHelper.FromArgb(26, 255, 255, 255)))
            : null;
        Brush? controlFg = effectiveEnable
            ? new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White)
            : null;

        ApplyTrackedSurfaceSubtree(
            root,
            tracker,
            AppThemeBackdrop.CinematicAdaptive,
            _originalCinematicAdaptiveStates,
            effectiveEnable,
            cardBg,
            secondaryBg,
            controlBg,
            hairlineBorder,
            accentPalette: effectiveEnable ? palette : null,
            controlFg: controlFg,
            controlBorderBrush: hairlineBorder,
            inputBg: inputBg);
    }

    /// <summary>
    /// Applies or restores Backdrop Studio card, expander, control, and accent surfaces across live subtrees
    /// synchronized with the active Studio window base and content surface canvas mode.
    /// </summary>
    public static void ApplyBackdropStudioSurfaceStyling(DependencyObject? root, bool enable, ElementTheme theme) =>
        HandleLegacySurfaceStylingCall(root, AppThemeBackdrop.BackdropStudio, enable, theme, ApplyBackdropStudioSurfaceStylingCore);

    private static void ApplyBackdropStudioSurfaceStylingCore(DependencyObject root, bool enable, ElementTheme theme, ActiveRootSurfaceTracker tracker)
    {
        bool hasSolidLayer = (AppServices.Settings?.Current?.StudioCanvas ?? StudioCanvasStyle.SolidLayer) == StudioCanvasStyle.SolidLayer;
        AppThemeBackdrop studioBase = ResolveStudioWindowBase();

        var (lightCard, darkCard, lightSec, darkSec, lightLine, darkLine, lightCtrl, darkCtrl) = studioBase switch
        {
            AppThemeBackdrop.Solid => (
                Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(255, 42, 42, 46),
                Microsoft.UI.ColorHelper.FromArgb(255, 245, 245, 248),
                Microsoft.UI.ColorHelper.FromArgb(255, 34, 34, 38),
                Microsoft.UI.ColorHelper.FromArgb(255, 218, 218, 224),
                Microsoft.UI.ColorHelper.FromArgb(255, 62, 62, 70),
                Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(255, 52, 52, 58)),
            AppThemeBackdrop.Acrylic => (
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(196, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(184, 34, 34, 42) : Microsoft.UI.ColorHelper.FromArgb(154, 28, 28, 35),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(212, 246, 246, 250) : Microsoft.UI.ColorHelper.FromArgb(156, 246, 246, 250),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(156, 26, 26, 33) : Microsoft.UI.ColorHelper.FromArgb(122, 22, 22, 28),
                Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0),
                Microsoft.UI.ColorHelper.FromArgb(30, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(240, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(204, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(192, 42, 42, 50) : Microsoft.UI.ColorHelper.FromArgb(166, 38, 38, 46)),
            AppThemeBackdrop.MicaAlt => (
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(184, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(26, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(204, 248, 248, 250) : Microsoft.UI.ColorHelper.FromArgb(144, 248, 248, 250),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(15, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(20, 0, 0, 0),
                Microsoft.UI.ColorHelper.FromArgb(28, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(184, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(32, 255, 255, 255)),
            _ => (
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(18, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(204, 246, 246, 246) : Microsoft.UI.ColorHelper.FromArgb(128, 246, 246, 246),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(14, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(11, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(18, 0, 0, 0),
                Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255),
                hasSolidLayer ? Microsoft.UI.ColorHelper.FromArgb(236, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255),
                Microsoft.UI.ColorHelper.FromArgb(24, 255, 255, 255))
        };

        ApplyMicaVariantSurfaceStyling(
            root,
            tracker,
            AppThemeBackdrop.BackdropStudio,
            _originalBackdropStudioStates,
            enable,
            theme,
            lightCardColor: lightCard,
            darkCardColor: darkCard,
            lightSecondaryColor: lightSec,
            darkSecondaryColor: darkSec,
            lightHairlineColor: lightLine,
            darkHairlineColor: darkLine,
            lightControlColor: lightCtrl,
            darkControlColor: darkCtrl);

        bool effectivePaddingEnable = enable
            && hasSolidLayer
            && !LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive;
        if (enable || AppServices.Settings?.Current?.BackdropType != AppThemeBackdrop.Fluent)
        {
            ApplyFluentPageTopPadding(root, effectivePaddingEnable);
        }
    }

    internal static bool ShouldSkipFluentPageTopPadding(Type? pageType)
    {
        if (pageType == null)
        {
            return false;
        }

        return typeof(IStreamingWebViewPage).IsAssignableFrom(pageType) ||
            string.Equals(pageType.Name, "VideoPage", StringComparison.Ordinal);
    }

    private static void ApplyFluentPageTopPadding(DependencyObject root, bool effectiveEnable)
    {
        if (root is not Microsoft.UI.Xaml.Controls.Page page ||
            ShouldSkipFluentPageTopPadding(page.GetType()))
        {
            return;
        }

        try
        {
            FrameworkElement? contentHost =
                page.FindName("DetailsScrollContent") as FrameworkElement
                ?? page.FindName("SportsContentContainer") as FrameworkElement
                ?? page.FindName("PageContent") as FrameworkElement
                ?? page.FindName("ContentGrid") as FrameworkElement;

            if (contentHost is Microsoft.UI.Xaml.Controls.StackPanel sp)
            {
                Thickness orig = _originalFluentPagePaddings.GetValue(sp, _ => new ThicknessBox(sp.Padding)).Value;
                Thickness target = effectiveEnable
                    ? new Thickness(orig.Left, orig.Top + 16.0, orig.Right, orig.Bottom)
                    : orig;
                if (sp.Padding != target)
                {
                    sp.Padding = target;
                }
            }
            else if (contentHost is Microsoft.UI.Xaml.Controls.Grid g)
            {
                Thickness orig = _originalFluentPagePaddings.GetValue(g, _ => new ThicknessBox(g.Padding)).Value;
                Thickness target = effectiveEnable
                    ? new Thickness(orig.Left, orig.Top + 16.0, orig.Right, orig.Bottom)
                    : orig;
                if (g.Padding != target)
                {
                    g.Padding = target;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyMicaVariantSurfaceStyling(
        DependencyObject root,
        ActiveRootSurfaceTracker tracker,
        AppThemeBackdrop mode,
        System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> stateTable,
        bool enable,
        ElementTheme theme,
        Color lightCardColor,
        Color darkCardColor,
        Color lightSecondaryColor,
        Color darkSecondaryColor,
        Color lightHairlineColor,
        Color darkHairlineColor,
        Color? lightControlColor = null,
        Color? darkControlColor = null)
    {
        bool isLight = IsLightElementTheme(theme);
        bool effectiveEnable = enable && !LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.IsHighContrastActive;
        if (!effectiveEnable)
        {
            RestoreTrackedTargets(root, tracker);
            return;
        }

        var palette = ThemeHelper.GetAccentPalette((AppServices.Settings?.Current?.AccentColor).GetValueOrDefault());
        Brush cardBg = new SolidColorBrush(isLight ? lightCardColor : darkCardColor);
        Brush secondaryBg = new SolidColorBrush(isLight ? lightSecondaryColor : darkSecondaryColor);
        Brush controlBg = new SolidColorBrush(isLight ? (lightControlColor ?? lightCardColor) : (darkControlColor ?? darkCardColor));
        Brush hairlineBorder = new SolidColorBrush(isLight ? lightHairlineColor : darkHairlineColor);
        Brush controlFg = new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White);

        ApplyTrackedSurfaceSubtree(
            root,
            tracker,
            mode,
            stateTable,
            effectiveEnable: true,
            cardBg,
            secondaryBg,
            controlBg,
            hairlineBorder,
            accentPalette: palette,
            controlFg: controlFg);
    }

    private static bool IsLightElementTheme(ElementTheme theme) => Helpers.ThemeHelper.ResolveIsLight(theme);

    private static Color GetContrastForegroundColor(Color background)
    {
        double luminance = (0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B) / 255.0;
        return luminance > 0.58 ? Colors.Black : Colors.White;
    }

    private static void ApplyTrackedSurfaceSubtree(
        DependencyObject root,
        ActiveRootSurfaceTracker tracker,
        AppThemeBackdrop mode,
        System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, OriginalGlassSurfaceState> stateTable,
        bool effectiveEnable,
        Brush? cardBg,
        Brush? secondaryBg,
        Brush? controlBg,
        Brush? borderBrush,
        ThemeHelper.AccentPalette? accentPalette,
        Brush? controlFg = null,
        Brush? controlBorderBrush = null,
        Brush? inputBg = null)
    {
        if (!effectiveEnable)
        {
            RestoreTrackedTargets(root, tracker);
            return;
        }

        tracker.Targets.Clear();
        tracker.ActiveMode = mode;
        tracker.ActiveStateTable = stateTable;

        var appResources = Application.Current?.Resources;
        // Reserve card surface overrides for Settings UI surfaces; keep MediaCard content thumbnails crisp.
        Style? settingsCard = TryGetAppStyle(appResources, "SettingsCardStyle");
        Style? settingsTop = TryGetAppStyle(appResources, "SettingsCardTopStyle");
        Style? settingsMid = TryGetAppStyle(appResources, "SettingsCardMiddleStyle");
        Style? settingsBot = TryGetAppStyle(appResources, "SettingsCardBottomStyle");
        Style? settingsExpander = TryGetAppStyle(appResources, "SettingsExpanderStyle");

        bool isContentPage = root is Microsoft.UI.Xaml.Controls.Page &&
                             !string.Equals(root.GetType().Name, "SettingsPage", StringComparison.Ordinal) &&
                             !string.Equals(root.GetType().Name, "LumexSettingsPage", StringComparison.Ordinal);

        bool stylePageControls = root is Microsoft.UI.Xaml.Controls.Page;
        Style? accentBtnStyle = stylePageControls ? TryGetAppStyle(appResources, "AccentButtonStyle") : null;
        Style? settingsAccentBtnStyle = stylePageControls ? TryGetAppStyle(appResources, "SettingsAccentActionButtonStyle") : null;
        Style? accentPlayBtnStyle = stylePageControls ? TryGetAppStyle(appResources, "AccentPlayButtonStyle") : null;

        bool allocateAccent = stylePageControls && accentPalette.HasValue;
        Brush? accentBg = allocateAccent ? new SolidColorBrush(accentPalette!.Value.Default) : null;
        Brush? accentBorder = allocateAccent ? new SolidColorBrush(accentPalette!.Value.Light1) : null;
        Brush? accentFg = allocateAccent ? new SolidColorBrush(GetContrastForegroundColor(accentPalette!.Value.Default)) : null;
        Brush? effectiveControlBorder = controlBorderBrush ?? borderBrush;
        Brush? effectiveInputBg = inputBg ?? controlBg;

        WalkAndStyle(root);

        void WalkAndStyle(DependencyObject node)
        {
            if (node is LumiereMediaPlayer.Controls.TransportBar or
                LumiereMediaPlayer.Controls.VideoHoverPreviewHost)
            {
                return;
            }

            if (node is FrameworkElement namedFe &&
                (namedFe.Name == "AppTitleBar" || namedFe.Name == "PaneRoot"))
            {
                return;
            }

            if (!isContentPage && node is Microsoft.UI.Xaml.Controls.Border b && IsSettingsGlassTargetBorder(b, settingsCard, settingsTop, settingsMid, settingsBot))
            {
                ApplyOrRestoreElement(
                    b,
                    Microsoft.UI.Xaml.Controls.Border.BackgroundProperty,
                    Microsoft.UI.Xaml.Controls.Border.BorderBrushProperty,
                    cardBg,
                    borderBrush);
            }
            else if (!isContentPage && node is Microsoft.UI.Xaml.Controls.Expander exp && (settingsExpander == null || ReferenceEquals(exp.Style, settingsExpander)))
            {
                ApplyOrRestoreElement(
                    exp,
                    Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                    Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                    cardBg,
                    borderBrush);

                // Style internal ExpanderHeader ToggleButton & ExpanderContent Border without mutating sealed ResourceDictionaries
                StyleExpanderInnerParts(exp);
            }
            else if (stylePageControls && node is Microsoft.UI.Xaml.Controls.ComboBox cb)
            {
                ApplyOrRestoreElement(
                    cb,
                    Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                    Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                    controlBg,
                    effectiveControlBorder);
            }
            else if (stylePageControls && (node is Microsoft.UI.Xaml.Controls.TextBox or Microsoft.UI.Xaml.Controls.PasswordBox))
            {
                if (node is Microsoft.UI.Xaml.Controls.Control txtCtrl)
                {
                    ApplyOrRestoreElement(
                        txtCtrl,
                        Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                        Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                        effectiveInputBg,
                        effectiveControlBorder);
                }
            }
            else if (stylePageControls && node is Microsoft.UI.Xaml.Controls.SplitButton sb)
            {
                ApplyOrRestoreElement(
                    sb,
                    Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                    Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                    controlBg,
                    effectiveControlBorder,
                    Microsoft.UI.Xaml.Controls.Control.ForegroundProperty,
                    controlFg);
                if (effectiveEnable)
                {
                    if (controlBg != null) sb.Resources["SplitButtonBackground"] = controlBg;
                    if (effectiveControlBorder != null) sb.Resources["SplitButtonBorderBrush"] = effectiveControlBorder;
                    if (controlFg != null) sb.Resources["SplitButtonForeground"] = controlFg;
                }
                else
                {
                    sb.Resources.Remove("SplitButtonBackground");
                    sb.Resources.Remove("SplitButtonBorderBrush");
                    sb.Resources.Remove("SplitButtonForeground");
                }
                return;
            }
            else if (stylePageControls && node is Microsoft.UI.Xaml.Controls.Button btn && btn.Name != "ExpanderHeader")
            {
                bool isAccentBtn =
                    (accentBtnStyle != null && ReferenceEquals(btn.Style, accentBtnStyle)) ||
                    (settingsAccentBtnStyle != null && ReferenceEquals(btn.Style, settingsAccentBtnStyle)) ||
                    (accentPlayBtnStyle != null && ReferenceEquals(btn.Style, accentPlayBtnStyle));

                if (isAccentBtn)
                {
                    if (accentPalette.HasValue || !effectiveEnable)
                    {
                        ApplyOrRestoreElement(
                            btn,
                            Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                            Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                            accentBg,
                            accentBorder,
                            Microsoft.UI.Xaml.Controls.Control.ForegroundProperty,
                            accentFg);
                    }
                }
                else if (!(btn.Background is SolidColorBrush scb && scb.Color.A == 0) &&
                         (btn.ReadLocalValue(Microsoft.UI.Xaml.Controls.Control.BackgroundProperty) == DependencyProperty.UnsetValue ||
                          stateTable.TryGetValue(btn, out _)))
                {
                    ApplyOrRestoreElement(
                        btn,
                        Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                        Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                        controlBg,
                        effectiveControlBorder);
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child != null)
                {
                    WalkAndStyle(child);
                }
            }
        }

        void StyleExpanderInnerParts(DependencyObject parent)
        {
            int cCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < cCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton tb && tb.Name == "ExpanderHeader")
                {
                    ApplyOrRestoreElement(
                        tb,
                        Microsoft.UI.Xaml.Controls.Control.BackgroundProperty,
                        Microsoft.UI.Xaml.Controls.Control.BorderBrushProperty,
                        cardBg,
                        borderBrush);
                }
                else if (child is Microsoft.UI.Xaml.Controls.Border innerBorder && innerBorder.Name == "ExpanderContent")
                {
                    ApplyOrRestoreElement(
                        innerBorder,
                        Microsoft.UI.Xaml.Controls.Border.BackgroundProperty,
                        Microsoft.UI.Xaml.Controls.Border.BorderBrushProperty,
                        secondaryBg,
                        borderBrush);
                }
                if (child != null && !(child is Microsoft.UI.Xaml.Controls.ContentPresenter))
                {
                    StyleExpanderInnerParts(child);
                }
            }
        }

        void ApplyOrRestoreElement(
            FrameworkElement fe,
            DependencyProperty bgProp,
            DependencyProperty borderProp,
            Brush? bgBrush,
            Brush? strokeBrush,
            DependencyProperty? fgProp = null,
            Brush? fgBrush = null)
        {
            try
            {
                var state = stateTable.GetValue(fe, e => new OriginalGlassSurfaceState
                {
                    Background = e.ReadLocalValue(bgProp),
                    BorderBrush = e.ReadLocalValue(borderProp),
                    Foreground = fgProp != null ? e.ReadLocalValue(fgProp) : DependencyProperty.UnsetValue,
                    CornerRadius = DependencyProperty.UnsetValue
                });
                state.HasApplied = true;
                tracker.Targets.Add(new TrackedSurfaceTarget(fe, bgProp, borderProp, fgProp));
                fe.SetValue(bgProp, bgBrush);
                fe.SetValue(borderProp, strokeBrush);
                if (fgProp != null && fgBrush != null)
                {
                    fe.SetValue(fgProp, fgBrush);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    /// <summary>
    /// Attaches ViewChanged capture triggers to ScrollViewers inside a page so scrolling UI content
    /// behind TransportBar or open popups keeps LiquidGlassUiBackdropService snapshots current.
    /// </summary>
    public static void RegisterScrollViewerCapture(DependencyObject? root, Action onScrolled)
    {
        if (root == null || onScrolled == null) return;
        try
        {
            Walk(root);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        void Walk(DependencyObject node)
        {
            if (node is Microsoft.UI.Xaml.Controls.ScrollViewer sv && !_hookedScrollViewers.TryGetValue(sv, out _))
            {
                bool isPrimaryVertical = sv.VerticalScrollMode != Microsoft.UI.Xaml.Controls.ScrollMode.Disabled;
                if (isPrimaryVertical)
                {
                    _hookedScrollViewers.Add(sv, new object());
                    sv.ViewChanging += (_, _) =>
                    {
                        if (LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.IsThemeActive)
                        {
                            LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.NotifyInteractionMoving(isPrimaryVertical ? sv : null);
                        }
                    };
                    sv.ViewChanged += (_, args) =>
                    {
                        if (!args.IsIntermediate &&
                            LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.IsThemeActive)
                        {
                            LumiereMediaPlayer.Services.Display.LiquidGlassUiBackdropService.Instance.NotifyScrollSettled(isPrimaryVertical ? sv : null);
                            onScrolled();
                        }
                    };
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child != null)
                {
                    Walk(child);
                }
            }
        }
    }

    private static bool IsSettingsGlassTargetBorder(Microsoft.UI.Xaml.Controls.Border b, Style? s1, Style? s2, Style? s3, Style? s4)
    {
        var style = b.Style;
        if (style == null) return false;
        return ReferenceEquals(style, s1)
            || ReferenceEquals(style, s2)
            || ReferenceEquals(style, s3)
            || ReferenceEquals(style, s4);
    }

    private static Style? TryGetAppStyle(ResourceDictionary? dict, string key)
    {
        try
        {
            if (dict != null && dict.TryGetValue(key, out var val) && val is Style style)
            {
                return style;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }

    private static void RestoreProperty(FrameworkElement fe, DependencyProperty prop, object? originalLocalValue)
    {
        if (originalLocalValue == null || ReferenceEquals(originalLocalValue, DependencyProperty.UnsetValue))
        {
            fe.ClearValue(prop);
        }
        else
        {
            fe.SetValue(prop, originalLocalValue);
        }
    }

    private static Brush CreateLiquidGlassCardBrush(bool isLight)
    {
        double pass = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.PassThroughFactor;
        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            pass = Math.Min(pass, 0.25);
        }
        double sheen = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.SheenFactor;
        double density = Math.Pow(Math.Clamp(1.0 - pass, 0.0, 1.0), 1.35);

        var brush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0.0),
            EndPoint = new Windows.Foundation.Point(0.5, 1.0)
        };
        if (isLight)
        {
            byte s0 = (byte)Math.Clamp((int)Math.Round(210.0 * density + 48.0 * sheen), 26, 232);
            byte s1 = (byte)Math.Clamp((int)Math.Round(155.0 * density + 18.0 * sheen), 16, 180);
            byte s2 = (byte)Math.Clamp((int)Math.Round(125.0 * density), 12, 150);
            byte s3 = (byte)Math.Clamp((int)Math.Round(175.0 * density + 26.0 * sheen), 20, 200);
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(s0, 255, 255, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.25, Color = Microsoft.UI.ColorHelper.FromArgb(s1, 252, 253, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.85, Color = Microsoft.UI.ColorHelper.FromArgb(s2, 245, 248, 255) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(s3, 255, 255, 255) });
        }
        else
        {
            byte s0 = (byte)Math.Clamp((int)Math.Round(96.0 * density + 38.0 * sheen), 26, 128);
            byte s1 = (byte)Math.Clamp((int)Math.Round(68.0 * density + 12.0 * sheen), 18, 96);
            byte s2 = (byte)Math.Clamp((int)Math.Round(52.0 * density), 14, 76);
            byte s3 = (byte)Math.Clamp((int)Math.Round(76.0 * density + 20.0 * sheen), 22, 108);
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Microsoft.UI.ColorHelper.FromArgb(s0, 42, 46, 62) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.22, Color = Microsoft.UI.ColorHelper.FromArgb(s1, 28, 32, 46) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.85, Color = Microsoft.UI.ColorHelper.FromArgb(s2, 22, 26, 38) });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Microsoft.UI.ColorHelper.FromArgb(s3, 38, 42, 58) });
        }
        return brush;
    }

    private static Brush CreateLiquidGlassRimBrush(bool isLight) =>
        ThemeHelper.CreateLiquidGlassFresnelRimBrush(isLight);

    private static Brush CreateLiquidGlassSecondaryBrush(bool isLight)
    {
        double pass = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.PassThroughFactor;
        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            pass = Math.Min(pass, 0.25);
        }
        double density = Math.Pow(Math.Clamp(1.0 - pass, 0.0, 1.0), 1.35);
        byte alpha = isLight
            ? (byte)Math.Clamp((int)Math.Round(156.0 * density), 14, 170)
            : (byte)Math.Clamp((int)Math.Round(112.0 * density), 16, 132);
        return new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(alpha, 246, 249, 255)
            : Microsoft.UI.ColorHelper.FromArgb(alpha, 24, 28, 38));
    }

    private static Brush CreateLiquidGlassControlBrush(bool isLight)
    {
        double pass = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.PassThroughFactor;
        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            pass = Math.Min(pass, 0.25);
        }
        double sheen = LumiereMediaPlayer.Services.Display.LiquidGlassVideoFrameService.Instance.SheenFactor;
        double density = Math.Pow(Math.Clamp(1.0 - pass, 0.0, 1.0), 1.35);
        byte alpha = isLight
            ? (byte)Math.Clamp((int)Math.Round(186.0 * density + 24.0 * sheen), 22, 212)
            : (byte)Math.Clamp((int)Math.Round(124.0 * density + 18.0 * sheen), 24, 152);
        return new SolidColorBrush(isLight
            ? Microsoft.UI.ColorHelper.FromArgb(alpha, 255, 255, 255)
            : Microsoft.UI.ColorHelper.FromArgb(alpha, 40, 44, 58));
    }

    #endregion
}
