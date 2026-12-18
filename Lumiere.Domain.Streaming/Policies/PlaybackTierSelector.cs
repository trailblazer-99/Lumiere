using System;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Domain.Streaming.Policies;

public sealed record TierSelectionResult(
    bool CanStream,
    ActivePlaybackTier SelectedTier,
    AbrProfile? InitialVariableProfile,
    bool IsRelayDowngradeWarning,
    string? WarningMessage,
    string? DenialReason);

/// <summary>
/// Pure policy deciding between Full Direct, Hybrid Direct, and Variable Quality before playback starts.
/// </summary>
public static class PlaybackTierSelector
{
    public const long DefaultRelayMaxDirectBps = 8_000_000;

    public static TierSelectionResult SelectInitialTier(
        VirtualMediaItem media,
        PeerCapabilities viewerCaps,
        StreamQualityPreference preference,
        TransportLinkType linkType,
        long? probedThroughputBps,
        bool hostAllowsLiveTranscode,
        bool viewerSupportsDirectOverRelayOverride)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(viewerCaps);

        // 1. User explicitly locked a Variable resolution profile.
        var lockedProfile = AbrProfile.FindByPreference(preference);
        if (lockedProfile != null)
        {
            if (!hostAllowsLiveTranscode)
            {
                return new TierSelectionResult(
                    CanStream: false,
                    SelectedTier: ActivePlaybackTier.VariableSegmented,
                    InitialVariableProfile: lockedProfile,
                    IsRelayDowngradeWarning: false,
                    WarningMessage: null,
                    DenialReason: "The host peer has disabled live transcoding for this session.");
            }

            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.VariableSegmented,
                InitialVariableProfile: lockedProfile,
                IsRelayDowngradeWarning: false,
                WarningMessage: null,
                DenialReason: null);
        }

        // 2. TURN relay protection: block high-bitrate Direct by default unless user explicitly overrides.
        if (linkType == TransportLinkType.TurnRelayed &&
            !viewerSupportsDirectOverRelayOverride &&
            media.AverageBitrateBps > DefaultRelayMaxDirectBps)
        {
            if (hostAllowsLiveTranscode)
            {
                var safeRelayProfile = PickBestVariableProfile(probedThroughputBps ?? 6_000_000L, maxCeiling: AbrProfile.StandardLadder[2]);
                return new TierSelectionResult(
                    CanStream: true,
                    SelectedTier: ActivePlaybackTier.VariableSegmented,
                    InitialVariableProfile: safeRelayProfile,
                    IsRelayDowngradeWarning: true,
                    WarningMessage: "Relayed connection (TURN) detected — automatically using Variable Quality to prevent buffering.",
                    DenialReason: null);
            }

            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.DirectByteRange,
                InitialVariableProfile: null,
                IsRelayDowngradeWarning: true,
                WarningMessage: "Relayed connection detected and host transcoding is off; Direct stream may buffer heavily.",
                DenialReason: null);
        }

        // 2b. Explicit user Full Quality (Direct) preference bypasses automatic transcoding tiers.
        if (preference == StreamQualityPreference.FullQualityDirect)
        {
            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.DirectByteRange,
                InitialVariableProfile: null,
                IsRelayDowngradeWarning: linkType == TransportLinkType.TurnRelayed,
                WarningMessage: linkType == TransportLinkType.TurnRelayed
                    ? "Streaming Full Quality Direct over TURN relay."
                    : null,
                DenialReason: null);
        }

        // 3. Check native video decoder compatibility.
        bool videoSupported = viewerCaps.SupportsVideoCodec(media.VideoCodec) &&
                              (viewerCaps.MaxDecodeWidth <= 0 || media.Width <= viewerCaps.MaxDecodeWidth);
        bool audioSupported = viewerCaps.SupportsAudioCodec(media.AudioCodec) ||
                              HasSupportedAudioTrack(media.AudioTracks, viewerCaps);

        if (!videoSupported)
        {
            if (!hostAllowsLiveTranscode)
            {
                return new TierSelectionResult(
                    CanStream: true,
                    SelectedTier: ActivePlaybackTier.DirectByteRange,
                    InitialVariableProfile: null,
                    IsRelayDowngradeWarning: false,
                    WarningMessage: $"Viewer may lack '{media.VideoCodec}' decoder and host live transcoding is disabled; attempting Direct Stream.",
                    DenialReason: null);
            }

            var profile = PickBestVariableProfile(probedThroughputBps ?? 10_000_000L);
            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.VariableSegmented,
                InitialVariableProfile: profile,
                IsRelayDowngradeWarning: false,
                WarningMessage: $"Viewer lacks native '{media.VideoCodec}' decode; streaming via Variable Quality.",
                DenialReason: null);
        }

        // 4. Throughput gate when Auto mode is active.
        if (preference == StreamQualityPreference.Auto &&
            probedThroughputBps.HasValue &&
            media.AverageBitrateBps > 0 &&
            probedThroughputBps.Value < (long)(media.AverageBitrateBps * 1.15) &&
            hostAllowsLiveTranscode)
        {
            var profile = PickBestVariableProfile(probedThroughputBps.Value);
            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.VariableSegmented,
                InitialVariableProfile: profile,
                IsRelayDowngradeWarning: false,
                WarningMessage: "Available Wi-Fi throughput is below source bitrate; starting in Variable Quality.",
                DenialReason: null);
        }

        // 5. Video is decodable and throughput is healthy: check lossless/exotic audio compatibility.
        if (!audioSupported && hostAllowsLiveTranscode)
        {
            return new TierSelectionResult(
                CanStream: true,
                SelectedTier: ActivePlaybackTier.HybridVideoCopyAudioTranscode,
                InitialVariableProfile: null,
                IsRelayDowngradeWarning: false,
                WarningMessage: $"Preserving untouched {media.HdrFormat} video; converting '{media.AudioCodec}' audio via Windows Media Foundation.",
                DenialReason: null);
        }

        // 6. Default to Full Direct Stream to protect host thermals and GPU load.
        return new TierSelectionResult(
            CanStream: true,
            SelectedTier: ActivePlaybackTier.DirectByteRange,
            InitialVariableProfile: null,
            IsRelayDowngradeWarning: false,
            WarningMessage: null,
            DenialReason: null);
    }

    public static AbrProfile PickBestVariableProfile(long availableBps, AbrProfile? maxCeiling = null)
    {
        AbrProfile chosen = AbrProfile.StandardLadder[0];
        for (int i = 0; i < AbrProfile.StandardLadder.Count; i++)
        {
            var candidate = AbrProfile.StandardLadder[i];
            if (maxCeiling != null && candidate.TotalBps > maxCeiling.TotalBps)
            {
                break;
            }

            if (availableBps >= (long)(candidate.TotalBps * 1.25))
            {
                chosen = candidate;
            }
        }

        return chosen;
    }

    private static bool HasSupportedAudioTrack(System.Collections.Generic.IReadOnlyList<VirtualAudioTrack>? tracks, PeerCapabilities viewerCaps)
    {
        if (tracks == null || tracks.Count == 0)
        {
            return false;
        }

        for (int i = 0; i < tracks.Count; i++)
        {
            if (viewerCaps.SupportsAudioCodec(tracks[i].Codec))
            {
                return true;
            }
        }

        return false;
    }
}
