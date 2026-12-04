using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Theme;

/// <summary>
/// Immutable 7-tier accent palette record structure.
/// </summary>
public readonly record struct AccentPalette(Color Default, Color Light1, Color Light2, Color Light3, Color Dark1, Color Dark2, Color Dark3)
{
    public static AccentPalette FromBase(Color accent) => FresnelPaletteGenerator.FromBase(accent);
}

/// <summary>
/// Provides mathematical color space algorithms, KaTeX live colors,
/// Fresnel contrast derivations, dynamic specular border brushes, and palette generators.
/// </summary>
public static class FresnelPaletteGenerator
{
    private static readonly Color White = Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
    private static readonly Color Black = Color.FromArgb(byte.MaxValue, 0, 0, 0);
    private static readonly Color Gray = Color.FromArgb(byte.MaxValue, 128, 128, 128);
    private static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);

    private static LinearGradientBrush? _cachedFullscreenBorderBrush;
    private static Color? _cachedLiveSceneColor;
    private static bool _hasTintedFullscreenBorderBrush;
    private static bool _isExtractingLiveSceneColor;
    private static double _lastExtractedSec = -999.0;
    private static string? _lastExtractedPath;
    private static long _lastExtractionTicks = 0;

    #region Palette Generation & Blending

    /// <summary>
    /// Generates a full 7-tier accent palette derived mathematically from a base accent color.
    /// </summary>
    public static AccentPalette FromBase(Color accent)
    {
        return new AccentPalette(
            accent,
            Mix(accent, White, 0.18),
            Mix(accent, White, 0.32),
            Mix(accent, White, 0.48),
            Mix(accent, Black, 0.16),
            Mix(accent, Black, 0.28),
            Mix(accent, Black, 0.42));
    }

    /// <summary>
    /// Linearly blends between two colors in RGB space with a specified interpolation factor.
    /// </summary>
    public static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromArgb(from.A, Blend(from.R, to.R, amount), Blend(from.G, to.G, amount), Blend(from.B, to.B, amount));

        static byte Blend(byte a, byte b, double num)
        {
            return (byte)Math.Clamp(Math.Round((double)(int)a + (double)(b - a) * num), 0.0, 255.0);
        }
    }

    /// <summary>
    /// Resolves the primary default accent color for a given AccentColorOption.
    /// </summary>
    public static Color GetAccentColor(AccentColorOption option)
    {
        return GetAccentPalette(option).Default;
    }

    /// <summary>
    /// Resolves the full 7-tier accent palette for a given AccentColorOption.
    /// </summary>
    public static AccentPalette GetAccentPalette(AccentColorOption option)
    {
        AccentPalette systemDefault = SystemAccentProvider.GetSystemAccentPalette();
        switch (option)
        {
            case AccentColorOption.SystemDefault:
                return systemDefault;
            case AccentColorOption.Custom:
                if (!string.IsNullOrEmpty(AppServices.Settings?.Current?.CustomAccentColorHex))
                {
                    try
                    {
                        return FromBase(ColorHelper.FromHex(AppServices.Settings.Current.CustomAccentColorHex));
                    }
                    catch
                    {
                    }
                }
                break;
        }

        return FromBase(option switch
        {
            AccentColorOption.Orange => ColorHelper.FromHex("#F7630C"),
            AccentColorOption.Purple => ColorHelper.FromHex("#8E4EC6"),
            AccentColorOption.Blue => ColorHelper.FromHex("#0078D4"),
            AccentColorOption.Teal => ColorHelper.FromHex("#00B7C3"),
            AccentColorOption.Red => ColorHelper.FromHex("#D13438"),
            AccentColorOption.Pink => ColorHelper.FromHex("#E3008C"),
            _ => systemDefault.Default,
        });
    }

    #endregion

    #region Pure Mathematical Color Space Algorithms

    /// <summary>
    /// Converts RGB color space coordinates to Hue, Saturation, Lightness (HSL).
    /// </summary>
    public static (double H, double S, double L) RgbToHsl(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double h = 0.0, s = 0.0, l = (max + min) / 2.0;

        if (Math.Abs(max - min) > 0.00001)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (Math.Abs(max - r) < 0.00001)
                h = (g - b) / d + (g < b ? 6.0 : 0.0);
            else if (Math.Abs(max - g) < 0.00001)
                h = (b - r) / d + 2.0;
            else
                h = (r - g) / d + 4.0;
            h /= 6.0;
        }
        return (h * 360.0, s, l);
    }

    /// <summary>
    /// Converts HSL color space coordinates back to an RGB Color.
    /// </summary>
    public static Color HslToRgb(double h, double s, double l, byte a = 255)
    {
        h = ((h % 360.0) + 360.0) % 360.0 / 360.0;
        if (s <= 0.00001)
        {
            byte grey = (byte)Math.Clamp(Math.Round(l * 255.0), 0.0, 255.0);
            return Color.FromArgb(a, grey, grey, grey);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        byte red = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0), 0.0, 255.0);
        byte green = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h) * 255.0), 0.0, 255.0);
        byte blue = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0), 0.0, 255.0);
        return Color.FromArgb(a, red, green, blue);

        static double HueToRgb(double pVal, double qVal, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return pVal + (qVal - pVal) * 6.0 * t;
            if (t < 1.0 / 2.0) return qVal;
            if (t < 2.0 / 3.0) return pVal + (qVal - pVal) * (2.0 / 3.0 - t) * 6.0;
            return pVal;
        }
    }

    /// <summary>
    /// Converts RGB color space coordinates to Hue, Saturation, Value (HSV).
    /// </summary>
    public static (double H, double S, double V) RgbToHsv(Color color)
    {
        double r = color.R / 255.0;
        double g = color.G / 255.0;
        double b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double h = 0.0;
        if (delta > 0.00001)
        {
            if (Math.Abs(max - r) < 0.00001)
                h = ((g - b) / delta) % 6.0;
            else if (Math.Abs(max - g) < 0.00001)
                h = ((b - r) / delta) + 2.0;
            else
                h = ((r - g) / delta) + 4.0;
            h *= 60.0;
            if (h < 0.0) h += 360.0;
        }
        double s = max <= 0.00001 ? 0.0 : delta / max;
        return (h, s, max);
    }

    /// <summary>
    /// Converts HSV color space coordinates back to an RGB Color.
    /// </summary>
    public static Color HsvToRgb(double h, double s, double v, byte a = 255)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        int hi = (int)Math.Floor(h / 60.0) % 6;
        double f = (h / 60.0) - Math.Floor(h / 60.0);
        double p = v * (1.0 - s);
        double q = v * (1.0 - f * s);
        double t = v * (1.0 - (1.0 - f) * s);

        double r = 0, g = 0, b = 0;
        switch (hi)
        {
            case 0: r = v; g = t; b = p; break;
            case 1: r = q; g = v; b = p; break;
            case 2: r = p; g = v; b = t; break;
            case 3: r = p; g = q; b = v; break;
            case 4: r = t; g = p; b = v; break;
            case 5: r = v; g = p; b = q; break;
        }
        return Color.FromArgb(a, (byte)Math.Clamp(r * 255.0, 0, 255), (byte)Math.Clamp(g * 255.0, 0, 255), (byte)Math.Clamp(b * 255.0, 0, 255));
    }

    /// <summary>
    /// Computes relative luminance according to WCAG 2.1 standard definition.
    /// </summary>
    public static double GetRelativeLuminance(Color color)
    {
        double R = ConvertChannel(color.R / 255.0);
        double G = ConvertChannel(color.G / 255.0);
        double B = ConvertChannel(color.B / 255.0);
        return 0.2126 * R + 0.7152 * G + 0.0722 * B;

        static double ConvertChannel(double c) =>
            c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    /// <summary>
    /// Computes WCAG contrast ratio between two colors (ranging from 1.0 to 21.0).
    /// </summary>
    public static double GetContrastRatio(Color foreground, Color background)
    {
        double l1 = GetRelativeLuminance(foreground);
        double l2 = GetRelativeLuminance(background);
        double brighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (brighter + 0.05) / (darker + 0.05);
    }

    /// <summary>
    /// Computes fast perceptual luminance using standard Rec. 601 luma weights.
    /// </summary>
    public static float GetPerceptualLuma(Color c) => 0.299f * c.R + 0.587f * c.G + 0.114f * c.B;

    /// <summary>
    /// Computes color chroma delta (max(RGB) - min(RGB)).
    /// </summary>
    public static int GetChroma(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));

    #endregion

    #region Fresnel Contrast Derivation

    /// <summary>
    /// Computes Fresnel reflectance using Schlick's approximation:
    /// R(theta) = R0 + (1 - R0) * (1 - cos(theta))^5.
    /// </summary>
    public static double CalculateFresnelReflectance(double n1, double n2, double angleDegrees = 45.0)
    {
        double r0 = Math.Pow((n1 - n2) / (n1 + n2), 2);
        double rad = angleDegrees * Math.PI / 180.0;
        double cosTheta = Math.Cos(rad);
        return r0 + (1.0 - r0) * Math.Pow(1.0 - cosTheta, 5);
    }

    /// <summary>
    /// Derives an optimal specular Fresnel glint contrast color against a background surface.
    /// </summary>
    public static Color DeriveFresnelContrast(Color baseColor, Color surfaceColor, double angleDegrees = 45.0)
    {
        double reflectance = CalculateFresnelReflectance(1.0, 1.5, angleDegrees); // Air-to-glass interface
        double contrastRatio = GetContrastRatio(baseColor, surfaceColor);

        if (contrastRatio < 4.5)
        {
            Color glintTarget = GetRelativeLuminance(surfaceColor) > 0.5 ? Black : White;
            return Mix(baseColor, glintTarget, Math.Clamp(reflectance * 1.5, 0.2, 0.8));
        }
        return Mix(baseColor, White, Math.Clamp(reflectance, 0.1, 0.4));
    }

    #endregion

    #region KaTeX Live Colors

    private static readonly Dictionary<string, (Color Light, Color Dark)> _kaTeXColorDefinitions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MathBlue"] = (ColorHelper.FromHex("#2563EB"), ColorHelper.FromHex("#60A5FA")),
        ["MathGreen"] = (ColorHelper.FromHex("#059669"), ColorHelper.FromHex("#34D399")),
        ["MathAmber"] = (ColorHelper.FromHex("#D97706"), ColorHelper.FromHex("#FBBF24")),
        ["MathPurple"] = (ColorHelper.FromHex("#7C3AED"), ColorHelper.FromHex("#A78BFA")),
        ["MathRose"] = (ColorHelper.FromHex("#E11D48"), ColorHelper.FromHex("#FB7185")),
        ["MathTeal"] = (ColorHelper.FromHex("#0D9488"), ColorHelper.FromHex("#2DD4BF")),
        ["MathCyan"] = (ColorHelper.FromHex("#0284C7"), ColorHelper.FromHex("#38BDF8")),
        ["MathGold"] = (ColorHelper.FromHex("#CA8A04"), ColorHelper.FromHex("#FACC15")),
        ["MathVariable"] = (ColorHelper.FromHex("#1E293B"), ColorHelper.FromHex("#F8FAFC")),
        ["MathOperator"] = (ColorHelper.FromHex("#475569"), ColorHelper.FromHex("#94A3B8")),
        ["MathNumber"] = (ColorHelper.FromHex("#0891B2"), ColorHelper.FromHex("#22D3EE")),
        ["MathKeyword"] = (ColorHelper.FromHex("#9333EA"), ColorHelper.FromHex("#C084FC"))
    };

    /// <summary>
    /// Gets a mathematical syntax/formula token color tuned for high contrast in the specified theme.
    /// </summary>
    public static Color GetKaTeXLiveColor(string tokenName, ElementTheme theme)
    {
        if (_kaTeXColorDefinitions.TryGetValue(tokenName, out var pair))
        {
            return theme == ElementTheme.Light ? pair.Light : pair.Dark;
        }
        return theme == ElementTheme.Light ? Black : White;
    }

    /// <summary>
    /// Gets the complete dictionary of KaTeX formula syntax colors for the specified theme.
    /// </summary>
    public static IReadOnlyDictionary<string, Color> GetKaTeXPalette(ElementTheme theme)
    {
        var result = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in _kaTeXColorDefinitions)
        {
            result[kvp.Key] = theme == ElementTheme.Light ? kvp.Value.Light : kvp.Value.Dark;
        }
        return result;
    }

    #endregion

    #region Specular Brushes & Live Scene Extraction

    public static Color ExtractDominantChromaFromBgra(byte[] bgra, int width, int height)
    {
        if (bgra == null || bgra.Length < width * height * 4)
        {
            return Microsoft.UI.Colors.DeepSkyBlue;
        }

        int totalPixels = width * height;
        float bestScore = -1f;
        Color bestColor = Microsoft.UI.Colors.DeepSkyBlue;

        float avgR = 0f, avgG = 0f, avgB = 0f;
        int validPixels = 0;

        for (int p = 0; p < totalPixels; p++)
        {
            int idx = p * 4;
            byte b = bgra[idx];
            byte g = bgra[idx + 1];
            byte r = bgra[idx + 2];
            byte a = bgra[idx + 3];

            if (a < 128) continue;

            avgR += r;
            avgG += g;
            avgB += b;
            validPixels++;

            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            int delta = max - min;
            float luma = 0.299f * r + 0.587f * g + 0.114f * b;

            // Target saturated hues with healthy midtone luminance
            if (delta >= 18 && luma >= 25f && luma <= 235f)
            {
                float lumaFactor = 1.0f - Math.Abs(luma - 128f) / 128f;
                float score = delta * (1.0f + lumaFactor);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestColor = Color.FromArgb(255, r, g, b);
                }
            }
        }

        // If scene is monochromatic / low chroma (e.g. black & white, dark shadows, snowy fog)
        if (bestScore <= 0f && validPixels > 0)
        {
            byte meanR = (byte)Math.Clamp((int)(avgR / validPixels), 0, 255);
            byte meanG = (byte)Math.Clamp((int)(avgG / validPixels), 0, 255);
            byte meanB = (byte)Math.Clamp((int)(avgB / validPixels), 0, 255);

            int luma = (int)(0.299f * meanR + 0.587f * meanG + 0.114f * meanB);
            byte glint = (byte)Math.Clamp(luma + 80, 180, 245);
            return Color.FromArgb(255, glint, (byte)Math.Clamp(glint + 5, 0, 255), (byte)Math.Clamp(glint + 15, 0, 255));
        }

        return bestColor;
    }

    public static Color? ExtractDominantChromaFromWriteableBitmap(WriteableBitmap wb)
    {
        if (wb == null || wb.PixelWidth <= 0 || wb.PixelHeight <= 0) return null;
        try
        {
            using var stream = wb.PixelBuffer.AsStream();
            int totalBytes = wb.PixelWidth * wb.PixelHeight * 4;
            if (totalBytes <= 0 || totalBytes > 20_000_000) return null;

            byte[] buffer = new byte[totalBytes];
            int read = stream.Read(buffer, 0, totalBytes);
            if (read < totalBytes) return null;

            return ExtractDominantChromaFromBgra(buffer, wb.PixelWidth, wb.PixelHeight);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ExtractDominantChroma] Error: {ex.Message}");
        }
        return null;
    }

    public static Color GetLiveSceneSpecularColor()
    {
        if (_cachedLiveSceneColor.HasValue)
        {
            return _cachedLiveSceneColor.Value;
        }

        try
        {
            var playbackVm = AppServices.PlaybackViewModel;
            var currentTrack = playbackVm?.CurrentTrack;
            if (currentTrack != null)
            {
                // 1. Check track's AccentColor if non-default
                if (!string.IsNullOrWhiteSpace(currentTrack.AccentColor) &&
                    !currentTrack.AccentColor.Equals("#0078D4", StringComparison.OrdinalIgnoreCase) &&
                    !currentTrack.AccentColor.Equals("#FF0078D4", StringComparison.OrdinalIgnoreCase))
                {
                    return ColorHelper.FromHex(currentTrack.AccentColor);
                }
            }

            // 2. Fallback to active app accent
            var opt = AppServices.Settings?.Current?.AccentColor ?? AccentColorOption.SystemDefault;
            return GetAccentPalette(opt).Default;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GetLiveSceneSpecularColor] Fallback due to: {ex.Message}");
            return Microsoft.UI.Colors.DeepSkyBlue;
        }
    }

    public static void ApplyLiveSceneColorToSpecularBorder(Color sceneColor)
    {
        _cachedLiveSceneColor = sceneColor;
        _hasTintedFullscreenBorderBrush = true;

        if (_cachedFullscreenBorderBrush == null)
        {
            CreateFullscreenSpecularBorderBrush(sceneColor, forceRefresh: true);
            return;
        }

        if (_cachedFullscreenBorderBrush.GradientStops.Count >= 4)
        {
            // Stop 0 (Offset 0.0): Diamond glint core: 60% pure white + 40% scene color, Alpha 245
            _cachedFullscreenBorderBrush.GradientStops[0].Color = Color.FromArgb(
                245,
                (byte)Math.Clamp((int)(255 * 0.60f + sceneColor.R * 0.40f), 0, 255),
                (byte)Math.Clamp((int)(255 * 0.60f + sceneColor.G * 0.40f), 0, 255),
                (byte)Math.Clamp((int)(255 * 0.60f + sceneColor.B * 0.40f), 0, 255));

            // Stop 1 (Offset 0.30): Vibrant chromatic live scene refraction body, Alpha 190
            _cachedFullscreenBorderBrush.GradientStops[1].Color = Color.FromArgb(
                190, sceneColor.R, sceneColor.G, sceneColor.B);

            // Stop 2 (Offset 0.70): Soft ambient refraction, Alpha 85
            _cachedFullscreenBorderBrush.GradientStops[2].Color = Color.FromArgb(
                85, sceneColor.R, sceneColor.G, sceneColor.B);

            // Stop 3 (Offset 1.00): Deep ambient edge refraction, Alpha 45
            _cachedFullscreenBorderBrush.GradientStops[3].Color = Color.FromArgb(
                45, sceneColor.R, sceneColor.G, sceneColor.B);
        }
    }

    public static LinearGradientBrush CreateFullscreenSpecularBorderBrush(Color? customColor = null, bool forceRefresh = false)
    {
        if (_cachedFullscreenBorderBrush == null)
        {
            try
            {
                _cachedFullscreenBorderBrush = new LinearGradientBrush
                {
                    StartPoint = new Point(0.0, 0.0),
                    EndPoint = new Point(1.0, 1.0),
                    GradientStops =
                    {
                        new GradientStop { Offset = 0.0 },
                        new GradientStop { Offset = 0.30 },
                        new GradientStop { Offset = 0.70 },
                        new GradientStop { Offset = 1.0 }
                    }
                };
                forceRefresh = true;
            }
            catch
            {
                return new LinearGradientBrush();
            }
        }

        if (forceRefresh || customColor.HasValue || !_hasTintedFullscreenBorderBrush)
        {
            try
            {
                var sceneColor = customColor ?? GetLiveSceneSpecularColor();
                ApplyLiveSceneColorToSpecularBorder(sceneColor);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CreateFullscreenSpecularBorderBrush] Tint error: {ex.Message}");
            }
        }

        return _cachedFullscreenBorderBrush;
    }

    public static Brush CreateFullscreenSpecularTopHighlightBrush()
    {
        return new LinearGradientBrush
        {
            StartPoint = new Point(0f, 0f),
            EndPoint = new Point(1f, 0f),
            GradientStops =
            {
                new GradientStop
                {
                    Color = Microsoft.UI.ColorHelper.FromArgb(35, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                    Offset = 0.0
                },
                new GradientStop
                {
                    Color = Microsoft.UI.ColorHelper.FromArgb(120, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                    Offset = 0.2
                },
                new GradientStop
                {
                    Color = Microsoft.UI.ColorHelper.FromArgb(240, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                    Offset = 0.5
                },
                new GradientStop
                {
                    Color = Microsoft.UI.ColorHelper.FromArgb(120, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                    Offset = 0.8
                },
                new GradientStop
                {
                    Color = Microsoft.UI.ColorHelper.FromArgb(35, byte.MaxValue, byte.MaxValue, byte.MaxValue),
                    Offset = 1.0
                }
            }
        };
    }

    public static LinearGradientBrush CreateTextControlElevationBorderFocusedBrush(Color accentColor, Color strokeColor)
    {
        return new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0f, 0f),
            EndPoint = new Point(0f, 2f),
            RelativeTransform = new ScaleTransform
            {
                ScaleY = -1.0,
                CenterY = 0.5
            },
            GradientStops =
            {
                new GradientStop
                {
                    Offset = 1.0,
                    Color = accentColor
                },
                new GradientStop
                {
                    Offset = 1.0,
                    Color = strokeColor
                }
            }
        };
    }

    public static void ApplyTextControlFocusedBrushes(AccentPalette palette)
    {
        bool flag = ThemeHelper.GetEffectiveElementTheme() switch
        {
            ElementTheme.Default => Application.Current.RequestedTheme == ApplicationTheme.Light,
            ElementTheme.Light => true,
            _ => false,
        };
        Color strokeColor = Microsoft.UI.ColorHelper.FromArgb(32, byte.MaxValue, byte.MaxValue, byte.MaxValue);
        Color strokeColor2 = Microsoft.UI.ColorHelper.FromArgb(24, 0, 0, 0);
        LinearGradientBrush darkBrush = CreateTextControlElevationBorderFocusedBrush(palette.Light2, strokeColor);
        LinearGradientBrush lightBrush = CreateTextControlElevationBorderFocusedBrush(palette.Dark1, strokeColor2);
        LinearGradientBrush currentBrush = (flag ? lightBrush : darkBrush);
        SolidColorBrush selectionHighlight = new SolidColorBrush(palette.Default);
        try
        {
            if (App.MainWindowContent != null)
            {
                ApplyThemeScopes(App.MainWindowContent.Resources);
            }
        }
        catch
        {
        }
        try
        {
            if (App.MainWindowInstance?.ContentFrame?.Content is FrameworkElement frameworkElement)
            {
                ApplyThemeScopes(frameworkElement.Resources);
            }
        }
        catch
        {
        }
        void ApplyThemeScopes(ResourceDictionary rootDict)
        {
            if (rootDict == null || rootDict.Source != null || WindowBackdropManager.IsImmutableDictionary(rootDict)) return;
            ApplyToDict(rootDict, currentBrush);
            string[] array = new string[3] { "Dark", "Light", "Default" };
            for (int i = 0; i < array.Length; i++)
            {
                string key = array[i];
                if (rootDict.ThemeDictionaries.TryGetValue(key, out var value) && value is ResourceDictionary themeDict)
                {
                    ApplyToDict(themeDict, key == "Light" ? lightBrush : darkBrush);
                }
            }
        }
        void ApplyToDict(ResourceDictionary dict, LinearGradientBrush brush)
        {
            if (!(dict == null) && !(dict.Source != null) && !WindowBackdropManager.IsImmutableDictionary(dict))
            {
                dict["TextControlElevationBorderFocusedBrush"] = brush;
                dict["TextControlBorderBrushFocused"] = brush;
                dict["TextControlSelectionHighlightColor"] = palette.Default;
                dict["TextControlSelectionHighlightBrush"] = selectionHighlight;
                dict["AccentFillColorSelectedTextBackgroundBrush"] = selectionHighlight;
            }
        }
    }

    public static async Task UpdateLiveSceneSpecularColorAsync(bool force = false)
    {
        try
        {
            long nowTicks = Environment.TickCount64;
            if (!force && (nowTicks - _lastExtractionTicks < 2500))
            {
                return; // Rate limit to once every 2.5 seconds
            }

            var playbackVm = AppServices.PlaybackViewModel;
            var currentTrack = playbackVm?.CurrentTrack;
            if (currentTrack == null) return;

            if (ThemeHelper.IsFullscreenPresentationActive &&
                ThemeHelper.GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)
            {
                // Fullscreen Acrylic and Glassy do not use scene-tinted XAML specular borders.
                return;
            }

            if (currentTrack.IsVideo && !string.IsNullOrEmpty(currentTrack.SourcePath) && File.Exists(currentTrack.SourcePath))
            {
                double currentSec = 0.0;
                try
                {
                    var player = (playbackVm?.Session as PlaybackSession)?.MediaPlayer;
                    if (player?.PlaybackSession != null)
                    {
                        currentSec = player.PlaybackSession.Position.TotalSeconds;
                    }
                }
                catch { }

                if (!force && _lastExtractedPath == currentTrack.SourcePath && Math.Abs(currentSec - _lastExtractedSec) < 3.0)
                {
                    return;
                }

                if (_isExtractingLiveSceneColor) return;
                _isExtractingLiveSceneColor = true;
                _lastExtractionTicks = nowTicks;

                string path = currentTrack.SourcePath;
                Color? color = null;
                if (Display.LiquidGlassVideoFrameService.Instance.TrySampleLiveSceneChromaPixels(out byte[]? liveBgra) && liveBgra != null)
                {
                    color = ExtractDominantChromaFromBgra(liveBgra, 32, 18);
                }
                else if (playbackVm?.IsPlaying != true)
                {
                    // Avoid spawning a competing hardware IMFSourceReader while 4K/HDR video is actively playing (e.g. Fullscreen Transparent MPO).
                    color = await Task.Run(() =>
                    {
                        try
                        {
                            byte[]? bgra = MediaFoundationThumbnailExtractor.ExtractThumbnailBgra(path, currentSec, 32, 18);
                            if (bgra != null && bgra.Length >= 32 * 18 * 4)
                            {
                                return (Color?)ExtractDominantChromaFromBgra(bgra, 32, 18);
                            }
                        }
                        catch { }
                        return null;
                    });
                }

                _isExtractingLiveSceneColor = false;

                if (color.HasValue)
                {
                    _lastExtractedSec = currentSec;
                    _lastExtractedPath = path;

                    var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;
                    dispatcher?.TryEnqueue(() =>
                    {
                        ApplyLiveSceneColorToSpecularBorder(color.Value);
                    });
                }
            }
            else
            {
                Color fallbackColor = GetLiveSceneSpecularColor();
                ApplyLiveSceneColorToSpecularBorder(fallbackColor);
            }
        }
        catch (Exception ex)
        {
            _isExtractingLiveSceneColor = false;
            System.Diagnostics.Debug.WriteLine($"[UpdateLiveSceneSpecularColorAsync] Error: {ex.Message}");
        }
    }

    #endregion
}
