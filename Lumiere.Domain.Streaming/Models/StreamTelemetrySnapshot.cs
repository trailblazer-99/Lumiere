using System;
using System.Collections.Generic;

namespace Lumiere.Domain.Streaming.Models;

public enum TransportLinkType
{
    Offline = 0,
    LocalHost = 1,
    LanDirect = 2,
    VirtualLanDirect = 3,
    PortMappedDirectP2P = 4,
    WanStunDirectP2P = 5,
    TurnRelayed = 6
}

public enum StreamQualityPreference
{
    Auto = 0,
    FullQualityDirect = 1,
    Locked1080pHigh = 2,
    Locked1080pBalanced = 3,
    Locked720p = 4,
    Locked480p = 5,
    Locked1440pBalanced = 6,
    Locked1440pHigh = 7,
    Locked4K = 8
}

public enum ActivePlaybackTier
{
    DirectByteRange = 0,
    HybridVideoCopyAudioTranscode = 1,
    VariableSegmented = 2
}

public sealed record AbrProfile(
    string Id,
    string Label,
    int MaxWidth,
    int MaxHeight,
    long TargetVideoBps,
    long TargetAudioBps)
{
    public long TotalBps => TargetVideoBps + TargetAudioBps;

    public static readonly IReadOnlyList<AbrProfile> StandardLadder =
    [
        new("480p", "480p (1.5 Mbps)", 854, 480, 1_372_000, 128_000),
        new("720p", "720p (3.5 Mbps)", 1280, 720, 3_340_000, 160_000),
        new("1080p_bal", "1080p Balanced (6 Mbps)", 1920, 1080, 5_808_000, 192_000),
        new("1080p_high", "1080p High (12 Mbps)", 1920, 1080, 11_744_000, 256_000),
        new("1440p_bal", "1440p Balanced (16 Mbps)", 2560, 1440, 15_744_000, 256_000),
        new("1440p_high", "1440p High (24 Mbps)", 2560, 1440, 23_744_000, 256_000),
        new("4k", "4K (35 Mbps)", 3840, 2160, 34_680_000, 320_000)
    ];

    public static AbrProfile? FindByPreference(StreamQualityPreference preference) => preference switch
    {
        StreamQualityPreference.Locked480p => StandardLadder[0],
        StreamQualityPreference.Locked720p => StandardLadder[1],
        StreamQualityPreference.Locked1080pBalanced => StandardLadder[2],
        StreamQualityPreference.Locked1080pHigh => StandardLadder[3],
        StreamQualityPreference.Locked1440pBalanced => StandardLadder[4],
        StreamQualityPreference.Locked1440pHigh => StandardLadder[5],
        StreamQualityPreference.Locked4K => StandardLadder[6],
        _ => null
    };
}

public sealed record PeerCapabilities
{
    public IReadOnlyList<string> SupportedVideoCodecs { get; init; } =
    [
        "h264", "avc", "hevc", "h265", "vp9", "av1"
    ];

    public IReadOnlyList<string> SupportedAudioCodecs { get; init; } =
    [
        "aac", "mp3", "ac3", "eac3", "flac", "pcm", "alac", "opus", "vorbis"
    ];

    public bool SupportsHdr10 { get; init; } = true;
    public bool SupportsDolbyVision { get; init; }
    public int MaxDecodeWidth { get; init; } = 3840;
    public int MaxDecodeHeight { get; init; } = 2160;
    public long MaxReceiveBps { get; init; }

    public bool SupportsVideoCodec(string? codec) => SupportsCodec(codec, SupportedVideoCodecs);

    public bool SupportsAudioCodec(string? codec) => SupportsCodec(codec, SupportedAudioCodecs);

    private static bool SupportsCodec(string? codec, IReadOnlyList<string> supported)
    {
        if (string.IsNullOrWhiteSpace(codec) || string.Equals(codec, "Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalized = NormalizeCodec(codec);
        for (int i = 0; i < supported.Count; i++)
        {
            if (string.Equals(supported[i], normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string NormalizeCodec(string codec)
    {
        string lower = codec.Trim().ToLowerInvariant();
        if (lower.Contains("hevc") || lower.Contains("h265") || lower.Contains("h.265") || lower.Contains("hev1") || lower.Contains("hvc1"))
            return "hevc";
        if (lower.Contains("avc") || lower.Contains("h264") || lower.Contains("h.264"))
            return "h264";
        if (lower.Contains("av1") || lower.Contains("av01"))
            return "av1";
        if (lower.Contains("vp9"))
            return "vp9";
        if (lower.Contains("truehd") || lower.Contains("mlp"))
            return "truehd";
        if (lower.Contains("dts-hd") || lower.Contains("dtshd") || lower.Contains("dts:x") || lower.Contains("dts"))
            return "dts";
        if (lower.Contains("eac3") || lower.Contains("ec-3") || lower.Contains("dd+"))
            return "eac3";
        if (lower.Contains("ac3") || lower.Contains("ac-3"))
            return "ac3";
        if (lower.Contains("aac"))
            return "aac";
        if (lower.Contains("flac"))
            return "flac";
        if (lower.Contains("opus"))
            return "opus";
        if (lower.Contains("vorbis"))
            return "vorbis";
        if (lower.Contains("pcm") || lower.Contains("lpcm"))
            return "pcm";
        return lower;
    }
}

public sealed record StreamTelemetrySnapshot(
    Guid SessionId,
    string PeerDisplayName,
    TransportLinkType LinkType,
    ActivePlaybackTier ActiveTier,
    string ActiveProfileLabel,
    string ActiveResolution,
    long SourceBitrateBps,
    long TransferThroughputBps,
    long EwmaThroughputBps,
    double BufferHealthSeconds,
    int RoundTripTimeMs,
    long BytesTransferred,
    long TotalFileBytes,
    bool IsRelayWarningActive,
    bool IsLowThroughputWarningActive,
    bool DirectQualityAvailableHint,
    string? WarningMessage,
    string EncoderName,
    DateTimeOffset TimestampUtc);
