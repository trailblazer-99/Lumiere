using System;
using System.Collections.Generic;

namespace LumiereMediaPlayer.Helpers;

public enum LumenScenePrimitiveKind
{
    RoundedCard,
    RoundedButton,
    TextLine
}

/// <summary>
/// Pure, XAML-free scene primitive rendered directly by Win2D into the Lumen backdrop surface
/// so scrolling pages refract at display refresh rate with zero RenderTargetBitmap rasterization.
/// Coordinates are relative to the scroll content root before scroll offset translation.
/// </summary>
public readonly record struct LumenSceneItem(
    LumenScenePrimitiveKind Kind,
    double X,
    double Y,
    double Width,
    double Height,
    double CornerRadius,
    string? ImageKey,
    string? ImageUriOrPath,
    string? Text,
    float FontSize,
    bool IsSemiBold,
    byte FillR,
    byte FillG,
    byte FillB,
    byte FillA,
    byte StrokeR,
    byte StrokeG,
    byte StrokeB,
    byte StrokeA,
    double ImageHeight = 0.0);

public readonly record struct LumenSceneFrame(
    double HostOriginX,
    double HostOriginY,
    double HostWidth,
    double HostHeight,
    double ContentOriginX,
    double ContentOriginY,
    double ScrollOffsetX,
    double ScrollOffsetY,
    byte BgR,
    byte BgG,
    byte BgB,
    byte BgA,
    IReadOnlyList<LumenSceneItem> Items,
    long ContentRevision);

public interface ILumenScrollSceneSource
{
    bool TryBuildLumenSceneFrame(out LumenSceneFrame frame);
    void MarkLayoutDirty() { }
}

public readonly record struct LumenCropRect(double X, double Y, double Width, double Height);

/// <summary>
/// Pure geometry and cache-eviction helpers shared by LumenUiSceneCompositor and unit tests.
/// </summary>
public static class LumenSceneBudgetHelper
{
    public const long DefaultMaxVramBytes = 64L * 1024L * 1024L;

    public static bool IntersectsViewport(
        double itemX,
        double itemY,
        double itemW,
        double itemH,
        double viewW,
        double viewH,
        double margin = 24.0)
    {
        if (itemW <= 0.5 || itemH <= 0.5 || viewW <= 0.5 || viewH <= 0.5)
        {
            return false;
        }
        return itemX + itemW >= -margin &&
               itemX <= viewW + margin &&
               itemY + itemH >= -margin &&
               itemY <= viewH + margin;
    }

    public static LumenCropRect ComputeUniformToFillCrop(
        double srcWidth,
        double srcHeight,
        double dstWidth,
        double dstHeight)
    {
        if (srcWidth <= 0.5 || srcHeight <= 0.5 || dstWidth <= 0.5 || dstHeight <= 0.5)
        {
            return new LumenCropRect(0, 0, Math.Max(1.0, srcWidth), Math.Max(1.0, srcHeight));
        }

        double srcAspect = srcWidth / srcHeight;
        double dstAspect = dstWidth / dstHeight;
        if (Math.Abs(srcAspect - dstAspect) < 0.001)
        {
            return new LumenCropRect(0, 0, srcWidth, srcHeight);
        }

        if (srcAspect > dstAspect)
        {
            double cropW = srcHeight * dstAspect;
            double cropX = (srcWidth - cropW) * 0.5;
            return new LumenCropRect(cropX, 0, cropW, srcHeight);
        }

        double cropH = srcWidth / dstAspect;
        double cropY = (srcHeight - cropH) * 0.5;
        return new LumenCropRect(0, cropY, srcWidth, cropH);
    }

    /// <summary>
    /// Returns keys to evict in oldest-first order until totalBytes is within maxBytes.
    /// Entries passed in must be ordered by last-use timestamp ascending (or will be sorted).
    /// </summary>
    public static List<string> SelectEvictionKeys(
        IReadOnlyList<(string Key, long Bytes, long LastUsedTick)> entries,
        long maxBytes)
    {
        var evict = new List<string>();
        long safeMax = Math.Max(0L, maxBytes);
        long total = 0L;
        for (int i = 0; i < entries.Count; i++)
        {
            total += Math.Max(0L, entries[i].Bytes);
        }

        if (total <= safeMax)
        {
            return evict;
        }

        var ordered = new List<(string Key, long Bytes, long LastUsedTick)>(entries);
        ordered.Sort((a, b) => a.LastUsedTick.CompareTo(b.LastUsedTick));

        for (int i = 0; i < ordered.Count && total > safeMax; i++)
        {
            evict.Add(ordered[i].Key);
            total -= Math.Max(0L, ordered[i].Bytes);
        }

        return evict;
    }

    public static bool IsSafeImageSource(string? uriOrPath)
    {
        if (string.IsNullOrWhiteSpace(uriOrPath))
        {
            return false;
        }

        if (System.IO.Path.IsPathRooted(uriOrPath))
        {
            return true;
        }

        if (!Uri.TryCreate(uriOrPath, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals(Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase) ||
               uri.Scheme.Equals("ms-appx", StringComparison.OrdinalIgnoreCase);
    }
}
