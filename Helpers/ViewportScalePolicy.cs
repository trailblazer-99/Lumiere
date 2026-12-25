using System;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure DPI-scaling and fallback viewport calculation policy extracted from
/// <c>MainWindow</c> so display-scale normalization can be unit-tested without WinUI visual trees.
/// </summary>
public static class ViewportScalePolicy
{
    public static double NormalizeScale(double rasterizationScale)
        => (rasterizationScale <= 0.0 || !double.IsFinite(rasterizationScale)) ? 1.0 : rasterizationScale;

    public static (double Width, double Height) ResolveScaledViewport(
        double displayBoundsWidthPx,
        double displayBoundsHeightPx,
        double fallbackActualWidth,
        double fallbackActualHeight,
        double rasterizationScale,
        double defaultWidth = 1920.0,
        double defaultHeight = 1080.0)
    {
        double scale = NormalizeScale(rasterizationScale);
        double w = displayBoundsWidthPx > 0.0
            ? displayBoundsWidthPx / scale
            : (fallbackActualWidth > 0.0 ? fallbackActualWidth : defaultWidth);
        double h = displayBoundsHeightPx > 0.0
            ? displayBoundsHeightPx / scale
            : (fallbackActualHeight > 0.0 ? fallbackActualHeight : defaultHeight);
        return (Math.Max(1.0, w), Math.Max(1.0, h));
    }
}
