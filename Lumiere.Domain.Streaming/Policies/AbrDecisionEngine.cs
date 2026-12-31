using System;
using System.Collections.Generic;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Domain.Streaming.Policies;

public sealed record AbrEvaluationInput(
    ActivePlaybackTier CurrentTier,
    AbrProfile? CurrentVariableProfile,
    StreamQualityPreference UserPreference,
    TransportLinkType LinkType,
    long SourceBitrateBps,
    long InstantThroughputBps,
    double BufferHealthSeconds,
    bool HostAllowsLiveTranscoding,
    bool UserOverrideDirectOverRelay,
    DateTimeOffset NowUtc,
    bool IsTransferIdle = false,
    bool IsVariablePacingHealthy = false,
    bool IsInStartupRamp = false);

public sealed record AbrDecision(
    ActivePlaybackTier TargetTier,
    AbrProfile? TargetVariableProfile,
    long SmoothedEwmaThroughputBps,
    bool ShouldSwitch,
    bool ShowLowThroughputWarning,
    bool ShowRelayWarning,
    bool DirectQualityAvailableHint,
    string? StatusReason);

/// <summary>
/// Asymmetric Wi-Fi Adaptive Bitrate (ABR) decision engine with fast step-down and conservative step-up hysteresis.
/// </summary>
public sealed class AbrDecisionEngine
{
    public const double EwmaAlpha = 0.25;
    public const double DirectLowBufferThresholdSeconds = 4.0;
    public const double DirectThroughputMargin = 0.85;
    public const double VariableStepDownBufferSeconds = 5.0;
    public const double VariableStepDownMargin = 0.90;
    public const double VariableStepUpBufferSeconds = 18.0;
    public const double VariableStepUpMargin = 1.45;
    public const double StartupStepUpMargin = 1.25;
    public static readonly TimeSpan StartupRampWindow = TimeSpan.FromSeconds(30.0);

    private static readonly TimeSpan DirectLowDurationRequired = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan LanDirectLowDurationRequired = TimeSpan.FromSeconds(6.0);
    private static readonly TimeSpan VariableStepDownDurationRequired = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan VariableStepUpDurationRequired = TimeSpan.FromSeconds(15.0);
    private static readonly TimeSpan StepUpCooldownAfterDrop = TimeSpan.FromSeconds(30.0);
    private static readonly TimeSpan StartupStepUpDurationRequired = TimeSpan.FromSeconds(4.0);
    private static readonly TimeSpan StartupDropGuard = TimeSpan.FromSeconds(8.0);

    private readonly IReadOnlyList<AbrProfile> _ladder;
    private long _ewmaBps;
    private DateTimeOffset? _lowConditionStartedUtc;
    private DateTimeOffset? _highConditionStartedUtc;
    private DateTimeOffset _lastStepDownUtc = DateTimeOffset.MinValue;

    public AbrDecisionEngine(IReadOnlyList<AbrProfile>? ladder = null)
    {
        _ladder = ladder ?? AbrProfile.StandardLadder;
        if (_ladder.Count == 0)
        {
            throw new ArgumentException("ABR ladder must contain at least one profile.", nameof(ladder));
        }
    }

    public long SmoothedEwmaThroughputBps => _ewmaBps;

    public void Reset(long initialThroughputBps = 0, DateTimeOffset? lastStepDownUtc = null)
    {
        _ewmaBps = Math.Max(0, initialThroughputBps);
        _lowConditionStartedUtc = null;
        _highConditionStartedUtc = null;
        _lastStepDownUtc = lastStepDownUtc ?? DateTimeOffset.MinValue;
    }

    public AbrDecision Evaluate(AbrEvaluationInput input)
    {
        UpdateEwma(input.InstantThroughputBps);

        bool isDirectLike = input.CurrentTier is ActivePlaybackTier.DirectByteRange or ActivePlaybackTier.HybridVideoCopyAudioTranscode;
        bool isRelayGuarded = input.LinkType == TransportLinkType.TurnRelayed &&
                              !input.UserOverrideDirectOverRelay &&
                              input.SourceBitrateBps > PlaybackTierSelector.DefaultRelayMaxDirectBps;

        // Manual locked Full Quality or manual locked resolution disables automatic profile switches.
        if (input.UserPreference == StreamQualityPreference.FullQualityDirect)
        {
            bool warnLow = isDirectLike && IsDirectStarved(input.BufferHealthSeconds, input.SourceBitrateBps);
            return new AbrDecision(
                input.CurrentTier,
                input.CurrentVariableProfile,
                _ewmaBps,
                ShouldSwitch: false,
                ShowLowThroughputWarning: warnLow,
                ShowRelayWarning: isRelayGuarded && isDirectLike,
                DirectQualityAvailableHint: false,
                StatusReason: warnLow ? "Network throughput is lower than Full Quality bitrate." : null);
        }

        var lockedProfile = AbrProfile.FindByPreference(input.UserPreference);
        if (lockedProfile != null)
        {
            bool switchProfile = input.CurrentTier != ActivePlaybackTier.VariableSegmented ||
                                 input.CurrentVariableProfile?.Id != lockedProfile.Id;
            bool warnLow = false;
            string? reason = switchProfile ? $"Locked quality to {lockedProfile.Label}." : null;

            if (!switchProfile && !input.IsTransferIdle)
            {
                bool lockedStarved = input.BufferHealthSeconds < VariableStepDownBufferSeconds ||
                                     (_ewmaBps > 0 && _ewmaBps < (long)(lockedProfile.TotalBps * VariableStepDownMargin));
                if (lockedStarved)
                {
                    _lowConditionStartedUtc ??= input.NowUtc;
                    if (input.NowUtc - _lowConditionStartedUtc.Value >= VariableStepDownDurationRequired)
                    {
                        warnLow = true;
                        reason = $"Network ({_ewmaBps / 1_000_000.0:F1} Mbps) can't keep up with {lockedProfile.Label}.";
                    }
                }
                else
                {
                    _lowConditionStartedUtc = null;
                }
            }
            else
            {
                _lowConditionStartedUtc = null;
            }

            return new AbrDecision(
                ActivePlaybackTier.VariableSegmented,
                lockedProfile,
                _ewmaBps,
                ShouldSwitch: switchProfile && input.HostAllowsLiveTranscoding,
                ShowLowThroughputWarning: warnLow,
                ShowRelayWarning: false,
                DirectQualityAvailableHint: false,
                StatusReason: reason);
        }

        // Auto mode evaluation
        if (isDirectLike)
        {
            if (isRelayGuarded && input.HostAllowsLiveTranscoding)
            {
                _lastStepDownUtc = input.NowUtc;
                return new AbrDecision(
                    ActivePlaybackTier.VariableSegmented,
                    PlaybackTierSelector.PickBestVariableProfile(_ewmaBps > 0 ? _ewmaBps : 6_000_000, _ladder[Math.Min(2, _ladder.Count - 1)]),
                    _ewmaBps,
                    ShouldSwitch: true,
                    ShowLowThroughputWarning: false,
                    ShowRelayWarning: true,
                    DirectQualityAvailableHint: false,
                    StatusReason: "Switched to Variable Quality because connection is routed through a TURN relay.");
            }

            bool isLocalOrLan = input.LinkType is TransportLinkType.LocalHost or TransportLinkType.LanDirect or TransportLinkType.VirtualLanDirect;
            if (input.IsTransferIdle)
            {
                // Player has paused HTTP reads because its own internal buffer is satisfied; do not treat as starvation.
                _lowConditionStartedUtc = null;
            }
            else if (IsDirectStarved(input.BufferHealthSeconds, input.SourceBitrateBps, isLocalOrLan))
            {
                TimeSpan requiredHold = isLocalOrLan ? LanDirectLowDurationRequired : DirectLowDurationRequired;
                _lowConditionStartedUtc ??= input.NowUtc;
                if (input.NowUtc - _lowConditionStartedUtc.Value >= requiredHold)
                {
                    if (input.HostAllowsLiveTranscoding)
                    {
                        _lowConditionStartedUtc = null;
                        _lastStepDownUtc = input.NowUtc;
                        // Never pick a Variable fallback rung whose bitrate exceeds the source bitrate we just starved on.
                        long cappedBps = input.SourceBitrateBps > 0
                            ? Math.Max(1L, Math.Min(_ewmaBps, (long)(input.SourceBitrateBps * 0.90)))
                            : _ewmaBps;
                        var fallbackProfile = PlaybackTierSelector.PickBestVariableProfile(cappedBps);
                        return new AbrDecision(
                            ActivePlaybackTier.VariableSegmented,
                            fallbackProfile,
                            _ewmaBps,
                            ShouldSwitch: true,
                            ShowLowThroughputWarning: false,
                            ShowRelayWarning: false,
                            DirectQualityAvailableHint: false,
                            StatusReason: $"Low throughput ({_ewmaBps / 1_000_000.0:F1} Mbps); stepping down to {fallbackProfile.Label}.");
                    }

                    return new AbrDecision(
                        input.CurrentTier,
                        null,
                        _ewmaBps,
                        ShouldSwitch: false,
                        ShowLowThroughputWarning: true,
                        ShowRelayWarning: isRelayGuarded,
                        DirectQualityAvailableHint: false,
                        StatusReason: "Throughput below source bitrate (host live transcoding is disabled).");
                }
            }
            else
            {
                _lowConditionStartedUtc = null;
            }

            return new AbrDecision(
                input.CurrentTier,
                null,
                _ewmaBps,
                ShouldSwitch: false,
                ShowLowThroughputWarning: false,
                ShowRelayWarning: isRelayGuarded,
                DirectQualityAvailableHint: false,
                StatusReason: null);
        }

        // Variable Quality segment ladder adaptation
        int currentIndex = FindProfileIndex(input.CurrentVariableProfile);
        var currentProfile = _ladder[currentIndex];
        bool variableLow = input.BufferHealthSeconds < VariableStepDownBufferSeconds ||
                           (_ewmaBps > 0 && _ewmaBps < (long)(currentProfile.TotalBps * VariableStepDownMargin));

        if (variableLow)
        {
            _highConditionStartedUtc = null;
            _lowConditionStartedUtc ??= input.NowUtc;

            if (currentIndex > 0 && input.NowUtc - _lowConditionStartedUtc.Value >= VariableStepDownDurationRequired)
            {
                int nextIndex = currentIndex >= 2 && input.BufferHealthSeconds < 2.5 ? currentIndex - 2 : currentIndex - 1;
                nextIndex = Math.Max(0, nextIndex);
                _lowConditionStartedUtc = null;
                _lastStepDownUtc = input.NowUtc;

                var target = _ladder[nextIndex];
                return new AbrDecision(
                    ActivePlaybackTier.VariableSegmented,
                    target,
                    _ewmaBps,
                    ShouldSwitch: true,
                    ShowLowThroughputWarning: nextIndex == 0,
                    ShowRelayWarning: false,
                    DirectQualityAvailableHint: false,
                    StatusReason: $"Stepped down to {target.Label} to protect playback buffer.");
            }

            bool floorStruggling = currentIndex == 0 &&
                                   !input.IsTransferIdle &&
                                   (input.BufferHealthSeconds < 3.0 ||
                                    (_ewmaBps > 0 && _ewmaBps < (long)(currentProfile.TotalBps * VariableStepDownMargin)));
            return new AbrDecision(
                ActivePlaybackTier.VariableSegmented,
                currentProfile,
                _ewmaBps,
                ShouldSwitch: false,
                ShowLowThroughputWarning: floorStruggling,
                ShowRelayWarning: false,
                DirectQualityAvailableHint: false,
                StatusReason: floorStruggling
                    ? $"Network ({_ewmaBps / 1_000_000.0:F1} Mbps) is struggling even at {currentProfile.Label}."
                    : null);
        }

        _lowConditionStartedUtc = null;

        // Step-up hysteresis: faster ramp during the initial startup window, conservative mid-playback.
        bool useStartupRamp = input.IsInStartupRamp;
        TimeSpan requiredCooldown = useStartupRamp ? StartupDropGuard : StepUpCooldownAfterDrop;
        TimeSpan requiredStepUpHold = useStartupRamp ? StartupStepUpDurationRequired : VariableStepUpDurationRequired;
        double requiredMargin = useStartupRamp ? StartupStepUpMargin : VariableStepUpMargin;

        if (currentIndex < _ladder.Count - 1 &&
            !input.IsTransferIdle &&
            input.NowUtc - _lastStepDownUtc >= requiredCooldown)
        {
            var nextProfile = _ladder[currentIndex + 1];
            bool canStepUp = (input.BufferHealthSeconds > VariableStepUpBufferSeconds || input.IsVariablePacingHealthy) &&
                             _ewmaBps > (long)(nextProfile.TotalBps * requiredMargin);

            if (canStepUp)
            {
                _highConditionStartedUtc ??= input.NowUtc;
                if (input.NowUtc - _highConditionStartedUtc.Value >= requiredStepUpHold)
                {
                    _highConditionStartedUtc = null;
                    return new AbrDecision(
                        ActivePlaybackTier.VariableSegmented,
                        nextProfile,
                        _ewmaBps,
                        ShouldSwitch: true,
                        ShowLowThroughputWarning: false,
                        ShowRelayWarning: false,
                        DirectQualityAvailableHint: false,
                        StatusReason: useStartupRamp
                            ? $"Ramped up to {nextProfile.Label} during startup."
                            : $"Stepped up to {nextProfile.Label} after sustained headroom.");
                }
            }
            else
            {
                _highConditionStartedUtc = null;
            }
        }
        else
        {
            _highConditionStartedUtc = null;
        }

        // Never auto-upgrade from Variable back to Direct mid-playback (would force a container reload).
        // Expose a passive hint instead so the user can manually opt back into Full Quality.
        bool directHint = !isRelayGuarded &&
                          input.SourceBitrateBps > 0 &&
                          (input.BufferHealthSeconds > VariableStepUpBufferSeconds || input.IsVariablePacingHealthy) &&
                          _ewmaBps > (long)(input.SourceBitrateBps * 1.45);

        return new AbrDecision(
            ActivePlaybackTier.VariableSegmented,
            currentProfile,
            _ewmaBps,
            ShouldSwitch: false,
            ShowLowThroughputWarning: false,
            ShowRelayWarning: false,
            DirectQualityAvailableHint: directHint,
            StatusReason: null);
    }

    private void UpdateEwma(long sampleBps)
    {
        if (sampleBps <= 0)
        {
            return;
        }

        if (_ewmaBps <= 0)
        {
            _ewmaBps = sampleBps;
            return;
        }

        _ewmaBps = (long)((EwmaAlpha * sampleBps) + ((1.0 - EwmaAlpha) * _ewmaBps));
    }

    private bool IsDirectStarved(double bufferSeconds, long sourceBitrateBps, bool isLocalOrLan = false)
    {
        if (bufferSeconds < DirectLowBufferThresholdSeconds)
        {
            return true;
        }

        double margin = isLocalOrLan ? 0.65 : DirectThroughputMargin;
        return sourceBitrateBps > 0 &&
               _ewmaBps > 0 &&
               _ewmaBps < (long)(sourceBitrateBps * margin);
    }

    private int FindProfileIndex(AbrProfile? current)
    {
        if (current != null)
        {
            for (int i = 0; i < _ladder.Count; i++)
            {
                if (string.Equals(_ladder[i].Id, current.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return Math.Min(2, _ladder.Count - 1);
    }
}
