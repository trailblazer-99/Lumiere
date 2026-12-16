using System;
using System.Collections.Generic;
using System.IO;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Canonical registry of all audio, video, subtitle, and streaming formats supported by Lumiere.
/// </summary>
public static class MediaFormatRegistry
{
    public static readonly IReadOnlyList<string> AudioExtensions = new string[]
    {
        ".mp3", ".wav", ".wma", ".m4a", ".flac", ".ogg", ".aac", ".opus", ".alac"
    };

    public static readonly IReadOnlyList<string> VideoExtensions = new string[]
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".ts"
    };

    public static readonly IReadOnlyList<string> VideoMetadataExtensions = new string[]
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".m2ts", ".vob", ".iso", ".mpg", ".mpeg"
    };

    public static readonly IReadOnlyList<string> SubtitleExtensions = new string[]
    {
        ".srt", ".vtt", ".ass", ".ssa", ".sup", ".sub"
    };

    public static readonly IReadOnlyList<string> SidecarAudioExtensions = new string[]
    {
        ".ac3", ".eac3", ".dts", ".flac", ".aac", ".m4a", ".mp3", ".wav", ".opus", ".ogg"
    };

    public static readonly IReadOnlyList<string> StreamExtensions = new string[]
    {
        ".m3u8"
    };

    private static readonly HashSet<string> AudioSet = new(AudioExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> VideoSet = new(VideoExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> VideoMetadataSet = new(VideoMetadataExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SubtitleSet = new(SubtitleExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SidecarAudioSet = new(SidecarAudioExtensions, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> StreamSet = new(StreamExtensions, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> AllMediaExtensions { get; } = BuildCombinedMediaExtensions();

    public static string AudioDisplaySummary => string.Join(", ", AudioExtensions);
    public static string VideoDisplaySummary => string.Join(", ", VideoExtensions);
    public static string SubtitleDisplaySummary => string.Join(", ", SubtitleExtensions);

    public static bool IsAudioExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && AudioSet.Contains(ext);

    public static bool IsVideoExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && VideoSet.Contains(ext);

    public static bool IsKnownVideoMetadataExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && VideoMetadataSet.Contains(ext);

    public static bool IsSubtitleExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && SubtitleSet.Contains(ext);

    public static bool IsSidecarAudioExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && SidecarAudioSet.Contains(ext);

    public static bool IsStreamExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) && StreamSet.Contains(ext);

    public static bool IsSupportedMediaExtension(string? extOrPath)
        => TryNormalizeExtension(extOrPath, out var ext) &&
           (AudioSet.Contains(ext) || VideoSet.Contains(ext) || StreamSet.Contains(ext));

    private static string[] BuildCombinedMediaExtensions()
    {
        var combined = new string[AudioExtensions.Count + VideoExtensions.Count];
        for (int i = 0; i < AudioExtensions.Count; i++)
        {
            combined[i] = AudioExtensions[i];
        }
        for (int i = 0; i < VideoExtensions.Count; i++)
        {
            combined[AudioExtensions.Count + i] = VideoExtensions[i];
        }
        return combined;
    }

    private static bool TryNormalizeExtension(string? extOrPath, out string extension)
    {
        if (string.IsNullOrWhiteSpace(extOrPath))
        {
            extension = string.Empty;
            return false;
        }

        string trimmed = extOrPath.Trim();
        if (trimmed.StartsWith('.'))
        {
            extension = trimmed;
            return extension.Length > 1;
        }

        extension = Path.GetExtension(trimmed);
        return !string.IsNullOrEmpty(extension);
    }
}
