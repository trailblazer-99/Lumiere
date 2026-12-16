using System;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Shared formatting and glyph helpers for skip forward/backward intervals across the transport bar and PiP mini player.
/// </summary>
internal static class SkipIntervalHelper
{
    public const int DefaultBackwardSeconds = 10;
    public const int DefaultForwardSeconds = 30;

    public static int NormalizeInterval(int configuredSeconds, int fallbackSeconds) =>
        configuredSeconds > 0 ? configuredSeconds : fallbackSeconds;

    public static int GetConfiguredBackwardSeconds(AppSettings? settings = null) =>
        NormalizeInterval((settings ?? AppServices.Settings?.Current)?.SkipBackwardInterval ?? DefaultBackwardSeconds, DefaultBackwardSeconds);

    public static int GetConfiguredForwardSeconds(AppSettings? settings = null) =>
        NormalizeInterval((settings ?? AppServices.Settings?.Current)?.SkipForwardInterval ?? DefaultForwardSeconds, DefaultForwardSeconds);

    public static string GetSkipBackGlyph(int seconds) =>
        NormalizeInterval(seconds, DefaultBackwardSeconds) == 10 ? "\uED3C" : "\uE7A7";

    public static string GetSkipForwardGlyph(int seconds) =>
        NormalizeInterval(seconds, DefaultForwardSeconds) == 30 ? "\uED3D" : "\uE7A6";

    public static string? GetSkipBadgeText(int seconds, bool isForward)
    {
        int normalized = NormalizeInterval(seconds, isForward ? DefaultForwardSeconds : DefaultBackwardSeconds);
        bool matchesBuiltinGlyph = isForward ? normalized == 30 : normalized == 10;
        return matchesBuiltinGlyph ? null : normalized.ToString();
    }

    public static string FormatSkipBackToolTip(int seconds) =>
        $"Skip back {NormalizeInterval(seconds, DefaultBackwardSeconds)} seconds (Ctrl+Left)";

    public static string FormatSkipForwardToolTip(int seconds) =>
        $"Skip forward {NormalizeInterval(seconds, DefaultForwardSeconds)} seconds (Ctrl+Right)";

    public static string FormatSkipBackAutomationName(int seconds) =>
        $"Skip back {NormalizeInterval(seconds, DefaultBackwardSeconds)} seconds";

    public static string FormatSkipForwardAutomationName(int seconds) =>
        $"Skip forward {NormalizeInterval(seconds, DefaultForwardSeconds)} seconds";

    public static string FormatMiniBackToolTip(int seconds) =>
        $"Seek {NormalizeInterval(seconds, DefaultBackwardSeconds)}s backward";

    public static string FormatMiniForwardToolTip(int seconds) =>
        $"Seek {NormalizeInterval(seconds, DefaultForwardSeconds)}s forward";

    public static string FormatMiniBackAutomationName(int seconds) =>
        $"Seek {NormalizeInterval(seconds, DefaultBackwardSeconds)} seconds back";

    public static string FormatMiniForwardAutomationName(int seconds) =>
        $"Seek {NormalizeInterval(seconds, DefaultForwardSeconds)} seconds forward";
}
