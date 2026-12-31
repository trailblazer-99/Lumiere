using System;
using System.Collections.Generic;

namespace Lumiere.Domain.Streaming.Models;

public enum ShareKind
{
    Files = 0,
    FolderLibrary = 1
}

/// <summary>
/// Opaque share root exposed to peers without leaking any local OS filesystem paths.
/// </summary>
public sealed record VirtualShareRoot(
    Guid ShareId,
    string DisplayName,
    ShareKind Kind,
    int ItemCount,
    DateTimeOffset UpdatedAtUtc);

public sealed record VirtualSubtitleTrack(
    Guid SubtitleVirtualId,
    string Language,
    string Format,
    string Title,
    bool IsDefault = false,
    bool IsForced = false,
    bool IsEmbedded = false);

public sealed record VirtualAudioTrack(
    int StreamIndex,
    string Codec,
    string Language,
    int Channels,
    bool IsLossless,
    string Title = "");

/// <summary>
/// Virtual media descriptor shared across peers. Strictly uses opaque IDs and 64-bit byte lengths.
/// </summary>
public sealed record VirtualMediaItem(
    Guid VirtualMediaId,
    Guid ShareId,
    string Title,
    string? SeriesTitle,
    int? SeasonNumber,
    int? EpisodeNumber,
    long FileSizeBytes,
    TimeSpan Duration,
    string ContainerExtension,
    string VideoCodec,
    string AudioCodec,
    long AverageBitrateBps,
    int Width,
    int Height,
    double FrameRate,
    string HdrFormat,
    string? ContentHashPrefix,
    IReadOnlyList<VirtualSubtitleTrack> SidecarSubtitles,
    IReadOnlyList<VirtualAudioTrack> AudioTracks,
    DateTimeOffset LastModifiedUtc,
    string? PosterUrl = null,
    string? BackdropUrl = null,
    string? LogoUrl = null,
    string? ReleaseYear = null)
{
    public bool IsVideo => Width > 0 || Height > 0 || IsKnownVideoExtension(ContainerExtension);

    public string ResolutionLabel => Height switch
    {
        >= 2100 => "4K UHD",
        >= 1400 => "1440p",
        >= 1000 => "1080p",
        >= 700 => "720p",
        > 0 => $"{Height}p",
        _ => IsVideo ? "Video" : "Audio"
    };

    private static bool IsKnownVideoExtension(string ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
        {
            return false;
        }

        return ext.ToLowerInvariant() switch
        {
            ".mkv" or ".mp4" or ".m4v" or ".mov" or ".avi" or ".wmv" or ".webm" or ".ts" or ".m2ts" => true,
            _ => false
        };
    }
}

public sealed record VirtualCatalogSnapshot(
    PeerId OwnerPeerId,
    long Revision,
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<VirtualShareRoot> Shares,
    IReadOnlyList<VirtualMediaItem> Items);

public sealed record VirtualCatalogDelta(
    PeerId OwnerPeerId,
    long FromRevision,
    long ToRevision,
    IReadOnlyList<VirtualShareRoot> Shares,
    IReadOnlyList<VirtualMediaItem> AddedOrUpdated,
    IReadOnlyList<Guid> RemovedItemIds);
