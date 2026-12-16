using System;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace LumiereMediaPlayer.Helpers;

public readonly record struct VideoStageBounds(double Width, double Height, bool UseFillStretch);

public readonly record struct VideoStagePlacement(double Width, double Height, Stretch Stretch);

/// <summary>
/// Computes uniform stage sizing and render rectangles across Windowed, Fullscreen, and Frame-Server video pipelines.
/// </summary>
public static class VideoAspectLayoutHelper
{
    public static double ResolveTargetAspectRatio(AspectRatioOption option) => option switch
    {
        AspectRatioOption.Ratio16x9 => 16.0 / 9.0,
        AspectRatioOption.Ratio4x3 => 4.0 / 3.0,
        AspectRatioOption.Ratio21x9 => 21.0 / 9.0,
        _ => 16.0 / 9.0
    };

    public static VideoStageBounds ComputeStageBounds(
        double hostWidth,
        double hostHeight,
        AspectRatioOption aspectRatio,
        bool fillByDefault = false)
    {
        if (aspectRatio == AspectRatioOption.Auto || aspectRatio == AspectRatioOption.Fill)
        {
            return new VideoStageBounds(
                double.NaN,
                double.NaN,
                aspectRatio == AspectRatioOption.Fill || fillByDefault);
        }

        if (!double.IsFinite(hostWidth) || !double.IsFinite(hostHeight) || hostWidth <= 1.0 || hostHeight <= 1.0)
        {
            return new VideoStageBounds(double.NaN, double.NaN, true);
        }

        double ratio = ResolveTargetAspectRatio(aspectRatio);
        double width = hostWidth;
        double height = hostWidth / ratio;
        if (height > hostHeight)
        {
            height = hostHeight;
            width = hostHeight * ratio;
        }

        return new VideoStageBounds(width, height, true);
    }

    public static VideoStagePlacement ComputeStagePlacement(
        double hostWidth,
        double hostHeight,
        AspectRatioOption aspectRatio,
        Stretch defaultStretch)
    {
        var bounds = ComputeStageBounds(hostWidth, hostHeight, aspectRatio, defaultStretch == Stretch.Fill);
        if (aspectRatio == AspectRatioOption.Auto)
        {
            return new VideoStagePlacement(bounds.Width, bounds.Height, defaultStretch);
        }
        return new VideoStagePlacement(
            bounds.Width,
            bounds.Height,
            bounds.UseFillStretch ? Stretch.Fill : defaultStretch);
    }

    public static Rect ComputeForcedAspectRect(double hostWidth, double hostHeight, AspectRatioOption aspectRatio)
    {
        if (!double.IsFinite(hostWidth) || !double.IsFinite(hostHeight) || hostWidth <= 0.0 || hostHeight <= 0.0)
        {
            return default;
        }

        double ratio = ResolveTargetAspectRatio(aspectRatio);
        double width = hostWidth;
        double height = hostWidth / ratio;
        if (height > hostHeight)
        {
            height = hostHeight;
            width = hostHeight * ratio;
        }

        double x = Math.Max(0.0, (hostWidth - width) * 0.5);
        double y = Math.Max(0.0, (hostHeight - height) * 0.5);
        return new Rect(x, y, width, height);
    }
}
