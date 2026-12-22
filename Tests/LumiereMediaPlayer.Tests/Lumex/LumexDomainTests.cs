using System;
using System.Collections.Generic;
using System.Text.Json;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexDomainTests
{
    [TestMethod]
    public void ByteRangeRequest_SupportsOffsetsBeyond100Gb_AndClampsSafely()
    {
        const long size120Gb = 120L * 1024 * 1024 * 1024;
        const long offset119Gb = size120Gb - 512_000;

        var req = new ByteRangeRequest(Guid.NewGuid(), 42UL, 3u, offset119Gb, ByteRangeRequest.DefaultChunkSizeBytes);
        Assert.AreEqual(offset119Gb, req.Offset);
        Assert.AreEqual(512_000, req.ClampLength(size120Gb));
        Assert.AreEqual(0, req.ClampLength(offset119Gb));
    }

    [TestMethod]
    public void PeerId_ShortAuthString_IsSymmetricRegardlessOfOrder()
    {
        var idA = PeerId.FromPublicKey(new byte[] { 1, 2, 3, 4 });
        var idB = PeerId.FromPublicKey(new byte[] { 5, 6, 7, 8 });
        byte[] nonce = [10, 20, 30, 40];

        string sas1 = PeerId.ComputeShortAuthString(idA, idB, nonce);
        string sas2 = PeerId.ComputeShortAuthString(idB, idA, nonce);

        Assert.AreEqual(6, sas1.Length);
        Assert.AreEqual(sas1, sas2);
    }

    [TestMethod]
    public void TrustedPeerRecord_AndScopedToken_EnforceShareAclsAndRevocation()
    {
        Guid share1 = Guid.NewGuid();
        Guid share2 = Guid.NewGuid();
        var peerId = new PeerId("abcdef0123456789");

        var trust = new TrustedPeerRecord
        {
            Id = peerId,
            DisplayName = "Alex",
            PublicKeyBase64 = "AAAA",
            AllowedShareIds = [share1]
        };

        Assert.IsTrue(trust.CanAccessShare(share1));
        Assert.IsFalse(trust.CanAccessShare(share2));

        var revoked = trust with { IsRevoked = true };
        Assert.IsFalse(revoked.CanAccessShare(share1));

        var now = DateTimeOffset.UtcNow;
        var token = new ScopedSessionToken(Guid.NewGuid(), peerId, share1, null, now, now.AddMinutes(10));
        Assert.IsTrue(token.IsValidAt(now.AddMinutes(1), peerId, share1));
        Assert.IsFalse(token.IsValidAt(now.AddMinutes(1), peerId, share2));
        Assert.IsFalse(token.IsValidAt(now.AddMinutes(11), peerId, share1));
    }

    [TestMethod]
    public void PlaybackTierSelector_RespectsRelayGuardrail_AndHybridAudioFallback()
    {
        var remux4k = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "Dune Part Two 4K REMUX", null, null, null,
            85L * 1024 * 1024 * 1024, TimeSpan.FromMinutes(166), ".mkv", "hevc", "truehd",
            65_000_000, 3840, 2160, 23.976, "HDR10", null, [], [], DateTimeOffset.UtcNow);

        var caps = new PeerCapabilities(); // Supports hevc video, lacks truehd audio

        // 1. Over LAN/WAN Direct: should pick Hybrid Direct (video copy + MF audio transcode)
        var hybrid = PlaybackTierSelector.SelectInitialTier(
            remux4k, caps, StreamQualityPreference.Auto, TransportLinkType.WanStunDirectP2P,
            probedThroughputBps: 100_000_000, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);
        Assert.IsTrue(hybrid.CanStream);
        Assert.AreEqual(ActivePlaybackTier.HybridVideoCopyAudioTranscode, hybrid.SelectedTier);

        // 2. Over TURN Relay without override: steps down to Variable Quality with relay warning
        var relayed = PlaybackTierSelector.SelectInitialTier(
            remux4k, caps, StreamQualityPreference.Auto, TransportLinkType.TurnRelayed,
            probedThroughputBps: 50_000_000, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);
        Assert.IsTrue(relayed.CanStream);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, relayed.SelectedTier);
        Assert.IsTrue(relayed.IsRelayDowngradeWarning);

        // 3. Standard AAC + HEVC over LAN: pure Full Direct Stream
        var directReady = remux4k with { AudioCodec = "eac3" };
        var direct = PlaybackTierSelector.SelectInitialTier(
            directReady, caps, StreamQualityPreference.Auto, TransportLinkType.LanDirect,
            probedThroughputBps: 150_000_000, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);
        Assert.AreEqual(ActivePlaybackTier.DirectByteRange, direct.SelectedTier);
    }

    [TestMethod]
    public void AbrDecisionEngine_FastStepDown_AndConservativeHysteresisStepUp()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // Healthy Direct start
        var ok = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 80_000_000, 12.0, true, false, t0));
        Assert.IsFalse(ok.ShouldSwitch);

        // Wi-Fi collapses (< 4s buffer for >= 2.5s) -> fast step-down
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 4_000_000, 3.0, true, false, t0.AddSeconds(1)));
        var dropped = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 4_000_000, 2.5, true, false, t0.AddSeconds(4)));

        Assert.IsTrue(dropped.ShouldSwitch);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, dropped.TargetTier);

        // Immediate throughput spike 10s later must NOT step up due to 30s cooldown
        var blockedCooldown = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[0], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 40_000_000, 25.0, true, false, t0.AddSeconds(14)));
        Assert.IsFalse(blockedCooldown.ShouldSwitch);

        // Sustained high throughput > 30s cooldown + 15s window -> steps up 1 rung cleanly
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[0], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 40_000_000, 25.0, true, false, t0.AddSeconds(36)));
        var steppedUp = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[0], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 50_000_000, 40_000_000, 25.0, true, false, t0.AddSeconds(52)));

        Assert.IsTrue(steppedUp.ShouldSwitch);
        Assert.AreEqual(AbrProfile.StandardLadder[1].Id, steppedUp.TargetVariableProfile?.Id);
    }

    [TestMethod]
    public void PooledCatalogMerger_GroupsDuplicates_AndRanksSourcesByLinkQuality()
    {
        var localId = new PeerId("0000");
        var peerRelay = new TrustedPeerRecord { Id = new PeerId("1111"), DisplayName = "RelayPeer", PublicKeyBase64 = "AA==" };
        var peerLan = new TrustedPeerRecord { Id = new PeerId("2222"), DisplayName = "LanPeer", PublicKeyBase64 = "BB==" };

        var itemRelay = new VirtualMediaItem(Guid.NewGuid(), Guid.NewGuid(), "Interstellar", null, null, null, 70_000_000_000, TimeSpan.FromMinutes(169), ".mkv", "hevc", "eac3", 55_000_000, 3840, 2160, 23.976, "HDR10", "hash-interstellar", [], [], DateTimeOffset.UtcNow);
        var itemLan = itemRelay with { VirtualMediaId = Guid.NewGuid() };

        var snapRelay = new VirtualCatalogSnapshot(peerRelay.Id, 1, DateTimeOffset.UtcNow, [], [itemRelay]);
        var snapLan = new VirtualCatalogSnapshot(peerLan.Id, 1, DateTimeOffset.UtcNow, [], [itemLan]);

        var merged = PooledCatalogMerger.Merge(
            localId,
            "MyPC",
            Array.Empty<VirtualMediaItem>(),
            [
                (peerRelay, true, TransportLinkType.TurnRelayed, snapRelay),
                (peerLan, true, TransportLinkType.LanDirect, snapLan)
            ]);

        Assert.AreEqual(1, merged.Count);
        Assert.AreEqual(2, merged[0].Sources.Count);
        Assert.AreEqual(TransportLinkType.LanDirect, merged[0].BestSource.LinkType);
        Assert.AreEqual("LanPeer", merged[0].BestSource.OwnerDisplayName);
    }

    [TestMethod]
    public void SessionStateMachine_ValidatesLifecycleTransitions()
    {
        var sm = new SessionStateMachine();
        Assert.AreEqual(StreamSessionState.Idle, sm.CurrentState);
        Assert.IsTrue(sm.TryTransition(StreamSessionState.PreflightProbing) == false);
        Assert.IsTrue(sm.TryTransition(StreamSessionState.ResolvingPeer));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.IceNegotiating));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.Handshaking));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.PreflightProbing));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.ActiveDirect));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.ActiveVariable));
        Assert.IsTrue(sm.TryTransition(StreamSessionState.TornDown));
    }

    [TestMethod]
    public void PeerId_SerializesAsFlatString_AndDeserializesStringOrLegacyObject()
    {
        var original = new PeerId("ab12cd34");
        string json = JsonSerializer.Serialize(original);
        Assert.AreEqual("\"ab12cd34\"", json);

        var fromString = JsonSerializer.Deserialize<PeerId>(json);
        Assert.AreEqual(original, fromString);

        var fromLegacyObj = JsonSerializer.Deserialize<PeerId>("{\"value\":\"ab12cd34\"}");
        Assert.AreEqual(original, fromLegacyObj);
    }

    [TestMethod]
    public void PooledCatalogMerger_ExcludesAudioOnlyItemsFromVideoPool()
    {
        var localId = new PeerId("0000");
        var videoItem = new VirtualMediaItem(Guid.NewGuid(), Guid.NewGuid(), "Movie", null, null, null, 1_000_000_000, TimeSpan.FromMinutes(90), ".mp4", "h264", "aac", 5_000_000, 1920, 1080, 24.0, "SDR", "vid1", [], [], DateTimeOffset.UtcNow);
        var audioItem = new VirtualMediaItem(Guid.NewGuid(), Guid.NewGuid(), "Song", null, null, null, 10_000_000, TimeSpan.FromMinutes(3), ".flac", "Unknown", "flac", 1_000_000, 0, 0, 0, "SDR", "aud1", [], [], DateTimeOffset.UtcNow);

        var merged = PooledCatalogMerger.Merge(localId, "MyPC", [videoItem, audioItem], []);
        Assert.AreEqual(1, merged.Count);
        Assert.AreEqual(videoItem.VirtualMediaId, merged[0].PrimaryItem.VirtualMediaId);
    }

    [TestMethod]
    public void AbrDecisionEngine_DoesNotDowngradeLanDirect_WhenTransferIsIdleOrShortDip()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // Idle player (filled OS buffer; read loop paused): low-buffer reading must never force downgrade.
        var idleEval = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 25_000_000, 1_000_000, 0.5, true, false, t0, IsTransferIdle: true));
        Assert.IsFalse(idleEval.ShouldSwitch);

        // Even during active reads, LAN direct requires 6 seconds of sustained congestion, not a 3-second transient.
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 25_000_000, 8_000_000, 2.0, true, false, t0.AddSeconds(1)));
        var briefDip = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 25_000_000, 8_000_000, 2.0, true, false, t0.AddSeconds(4)));
        Assert.IsFalse(briefDip.ShouldSwitch);

        // Once low-buffer persists >= 6 seconds while actively reading on LAN, Auto steps down cleanly.
        var sustainedCongestion = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 25_000_000, 8_000_000, 2.0, true, false, t0.AddSeconds(8)));
        Assert.IsTrue(sustainedCongestion.ShouldSwitch);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, sustainedCongestion.TargetTier);
    }

    [TestMethod]
    public void PlaybackTierSelector_RespectsExplicitFullQualityDirect_EvenWhenAudioRequiresFallback()
    {
        var item = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "4K TrueHD Movie", null, null, null,
            19_000_000_000L, TimeSpan.FromMinutes(120), ".mkv", "V_MPEGH/ISO/HEVC", "A_TRUEHD",
            19_280_000, 3840, 2160, 23.976, "Dolby Vision / HDR10", null, [], [], DateTimeOffset.UtcNow);

        var caps = new PeerCapabilities();
        var result = PlaybackTierSelector.SelectInitialTier(
            item, caps, StreamQualityPreference.FullQualityDirect, TransportLinkType.LanDirect,
            probedThroughputBps: null, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);

        Assert.IsTrue(result.CanStream);
        Assert.AreEqual(ActivePlaybackTier.DirectByteRange, result.SelectedTier);
    }

    [TestMethod]
    public void PlaybackTierSelector_SelectsDirectByteRange_WhenPrimaryDtsHasSecondarySupportedAudioTrack()
    {
        var odysseyLike = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "The Odyssey", null, null, null,
            30_765_780_646L, TimeSpan.FromMinutes(172), ".mkv", "V_MPEGH/ISO/HEVC", "A_DTS",
            23_770_000, 3840, 2160, 23.976, "HDR10", null,
            [],
            [
                new VirtualAudioTrack(0, "A_DTS", "eng", 6, true, "DTS Surround"),
                new VirtualAudioTrack(1, "A_EAC3", "eng", 6, false, "Dolby Digital Plus")
            ],
            DateTimeOffset.UtcNow);

        var caps = new PeerCapabilities();
        var result = PlaybackTierSelector.SelectInitialTier(
            odysseyLike, caps, StreamQualityPreference.Auto, TransportLinkType.LanDirect,
            probedThroughputBps: 80_000_000, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);

        Assert.IsTrue(result.CanStream);
        Assert.AreEqual(ActivePlaybackTier.DirectByteRange, result.SelectedTier);
    }

    [TestMethod]
    public void PlaybackTierSelector_SelectsHybrid_WhenPrimaryDtsHasNoSupportedSecondaryAudioTrack()
    {
        var dtsOnly = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "DTS Only Movie", null, null, null,
            30_765_780_646L, TimeSpan.FromMinutes(172), ".mkv", "V_MPEGH/ISO/HEVC", "A_DTS",
            23_770_000, 3840, 2160, 23.976, "HDR10", null,
            [],
            [
                new VirtualAudioTrack(0, "A_DTS", "eng", 6, true, "DTS Surround")
            ],
            DateTimeOffset.UtcNow);

        var caps = new PeerCapabilities();
        var result = PlaybackTierSelector.SelectInitialTier(
            dtsOnly, caps, StreamQualityPreference.Auto, TransportLinkType.LanDirect,
            probedThroughputBps: 80_000_000, hostAllowsLiveTranscode: true, viewerSupportsDirectOverRelayOverride: false);

        Assert.IsTrue(result.CanStream);
        Assert.AreEqual(ActivePlaybackTier.HybridVideoCopyAudioTranscode, result.SelectedTier);
    }

    [TestMethod]
    public void AbrDecisionEngine_SuppressesRelayAndSwitchWarnings_WhenAutoSteppingDownOrAlreadyVariable()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // 1. Sustained congestion on Direct in Auto steps down silently without popping a "switch to variable" warning.
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 24_000_000, 6_000_000, 2.0, true, false, t0));
        var autoStepDown = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 24_000_000, 6_000_000, 2.0, true, false, t0.AddSeconds(7)));

        Assert.IsTrue(autoStepDown.ShouldSwitch);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, autoStepDown.TargetTier);
        Assert.IsFalse(autoStepDown.ShowLowThroughputWarning);
        Assert.IsFalse(autoStepDown.ShowRelayWarning);

        // 2. Once on VariableSegmented over a TURN relay for a high-bitrate movie, ShowRelayWarning must stay false.
        var onRelayVariable = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[2], StreamQualityPreference.Auto,
            TransportLinkType.TurnRelayed, 24_000_000, 8_000_000, 12.0, true, false, t0.AddSeconds(10)));
        Assert.IsFalse(onRelayVariable.ShowRelayWarning);
        Assert.IsFalse(onRelayVariable.ShowLowThroughputWarning);

        // 3. Direct over TURN without override still surfaces the relay warning when transcoding is unavailable.
        var onRelayDirectNoTranscode = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.TurnRelayed, 24_000_000, 8_000_000, 12.0, false, false, t0.AddSeconds(12)));
        Assert.IsTrue(onRelayDirectNoTranscode.ShowRelayWarning);
    }

    [TestMethod]
    public void PlaybackTierSelector_PickBestVariableProfile_LeavesHeadroomForVbrSpikes()
    {
        // On ~8.5 Mbps WAN/hotspot, pick 720p (3.5 Mbps) with real headroom instead of tight 1080p Balanced (6.0 Mbps).
        var profileAt85 = PlaybackTierSelector.PickBestVariableProfile(8_500_000L);
        Assert.AreEqual("720p", profileAt85.Id);

        // Once sustained >= 9.0 Mbps (~1.45x 6.0 Mbps), pick 1080p Balanced cleanly.
        var profileAt95 = PlaybackTierSelector.PickBestVariableProfile(9_500_000L);
        Assert.AreEqual("1080p_bal", profileAt95.Id);
    }

    [TestMethod]
    public void AbrDecisionEngine_StepsUpAfterInitialLoad_WhenVariablePacingIsHealthy()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // Initial load in 720p with ~8.5 s estimated buffer (below 18 s legacy threshold),
        // healthy look-ahead pacing, and sustained 14 Mbps (> 1.45x 6.0 Mbps = 8.7 Mbps).
        var start = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 14_000_000, 8.5, true, false, t0,
            IsVariablePacingHealthy: true));
        Assert.IsFalse(start.ShouldSwitch);

        // Pausing mid-playback must not trigger a step-up reload.
        var paused = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 0, 8.5, true, false, t0.AddSeconds(20),
            IsTransferIdle: true, IsVariablePacingHealthy: false));
        Assert.IsFalse(paused.ShouldSwitch);

        // Resume active healthy pacing: requires full 15s sustained window, then climbs 720p -> 1080p Balanced.
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 14_000_000, 8.5, true, false, t0.AddSeconds(25),
            IsVariablePacingHealthy: true));
        var climbed = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 14_000_000, 8.5, true, false, t0.AddSeconds(41),
            IsVariablePacingHealthy: true));

        Assert.IsTrue(climbed.ShouldSwitch);
        Assert.AreEqual(AbrProfile.StandardLadder[2].Id, climbed.TargetVariableProfile?.Id);
    }

    [TestMethod]
    public void PeerId_And_ScopedSessionToken_RejectTraversalAndFailClosed()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new PeerId("../secret"));
        Assert.ThrowsExactly<ArgumentException>(() => new PeerId("peer\\escape"));
        Assert.ThrowsExactly<ArgumentException>(() => new PeerId("not-hex!"));
        Assert.ThrowsExactly<ArgumentException>(() => new PeerId(new string('a', 65)));

        var peerId = new PeerId("aabbccdd");
        var shareId = Guid.NewGuid();
        var mediaId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var scoped = new ScopedSessionToken(Guid.NewGuid(), peerId, shareId, mediaId, now, now.AddMinutes(5));
        Assert.IsTrue(scoped.IsValidAt(now.AddMinutes(1), peerId, shareId, mediaId));
        Assert.IsFalse(scoped.IsValidAt(now.AddMinutes(1), peerId, requestedShareId: null, requestedMediaId: mediaId));
        Assert.IsFalse(scoped.IsValidAt(now.AddMinutes(1), peerId, requestedShareId: shareId, requestedMediaId: null));
    }

    [TestMethod]
    public void AbrProfile_ExpandedLadder_MapsAllSevenTranscodeRungsAndKeepsLegacyIndices()
    {
        Assert.AreEqual(7, AbrProfile.StandardLadder.Count);
        Assert.AreEqual("480p", AbrProfile.StandardLadder[0].Id);
        Assert.AreEqual("720p", AbrProfile.StandardLadder[1].Id);
        Assert.AreEqual("1080p_bal", AbrProfile.StandardLadder[2].Id);
        Assert.AreEqual("1080p_high", AbrProfile.StandardLadder[3].Id);
        Assert.AreEqual("1440p_bal", AbrProfile.StandardLadder[4].Id);
        Assert.AreEqual("1440p_high", AbrProfile.StandardLadder[5].Id);
        Assert.AreEqual("4k", AbrProfile.StandardLadder[6].Id);

        Assert.AreEqual("1440p_bal", AbrProfile.FindByPreference(StreamQualityPreference.Locked1440pBalanced)?.Id);
        Assert.AreEqual("1440p_high", AbrProfile.FindByPreference(StreamQualityPreference.Locked1440pHigh)?.Id);
        Assert.AreEqual("4k", AbrProfile.FindByPreference(StreamQualityPreference.Locked4K)?.Id);
        Assert.IsNull(AbrProfile.FindByPreference(StreamQualityPreference.Auto));
        Assert.IsNull(AbrProfile.FindByPreference(StreamQualityPreference.FullQualityDirect));
    }

    [TestMethod]
    public void AbrDecisionEngine_StartupRamp_ClimbsFasterWithLowerMargin_ThenRevertsAfterWindow()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // During startup ramp (<= 30s), 720p -> 1080p Balanced (6 Mbps) needs 1.25x (7.5 Mbps) and 4s hold.
        var start = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 8_000_000, 20.0, true, false, t0,
            IsInStartupRamp: true));
        Assert.IsFalse(start.ShouldSwitch);

        var ramped = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 8_000_000, 20.0, true, false, t0.AddSeconds(4.5),
            IsInStartupRamp: true));
        Assert.IsTrue(ramped.ShouldSwitch);
        Assert.AreEqual(AbrProfile.StandardLadder[2].Id, ramped.TargetVariableProfile?.Id);

        // After startup ramp window ends, 8 Mbps (< 1.45x 6 Mbps = 8.7 Mbps) must NOT step up.
        engine.Reset(8_000_000);
        var midStart = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 8_000_000, 20.0, true, false, t0.AddSeconds(35),
            IsInStartupRamp: false));
        Assert.IsFalse(midStart.ShouldSwitch);
        var midLater = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 8_000_000, 20.0, true, false, t0.AddSeconds(55),
            IsInStartupRamp: false));
        Assert.IsFalse(midLater.ShouldSwitch);

        // Startup drop guard: drop at t+5s blocks ramp at t+11s (6s < 8s), allows ramp start after t+13s.
        engine.Reset(8_000_000, lastStepDownUtc: t0.AddSeconds(5));
        var guarded = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[1], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 8_000_000, 20.0, true, false, t0.AddSeconds(11),
            IsInStartupRamp: true));
        Assert.IsFalse(guarded.ShouldSwitch);

        // FullQualityDirect never switches even during startup ramp.
        var direct = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.FullQualityDirect,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 3_000_000, 2.0, true, false, t0.AddSeconds(15),
            IsInStartupRamp: true));
        Assert.IsFalse(direct.ShouldSwitch);
    }

    [TestMethod]
    public void AbrDecisionEngine_WarnsOnStarvedLockedProfile_AndOnAuto480pFloor()
    {
        var engine = new AbrDecisionEngine();
        var t0 = DateTimeOffset.UtcNow;

        // Locked 4K on a 5 Mbps WAN link: brief dip doesn't flash, sustained >= 1.5s warns without switching.
        var brief = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[6], StreamQualityPreference.Locked4K,
            TransportLinkType.WanStunDirectP2P, 40_000_000, 5_000_000, 3.0, true, false, t0));
        Assert.IsFalse(brief.ShowLowThroughputWarning);
        Assert.IsFalse(brief.ShouldSwitch);

        var sustained = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[6], StreamQualityPreference.Locked4K,
            TransportLinkType.WanStunDirectP2P, 40_000_000, 5_000_000, 3.0, true, false, t0.AddSeconds(2.0)));
        Assert.IsTrue(sustained.ShowLowThroughputWarning);
        Assert.IsFalse(sustained.ShouldSwitch);

        // Sustained recovered throughput lifts EWMA above 4K * 0.90 (31.5 Mbps) and clears the warning cleanly.
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[6], StreamQualityPreference.Locked4K,
            TransportLinkType.WanStunDirectP2P, 40_000_000, 100_000_000, 20.0, true, false, t0.AddSeconds(4.0)));
        var recovered = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[6], StreamQualityPreference.Locked4K,
            TransportLinkType.WanStunDirectP2P, 40_000_000, 100_000_000, 20.0, true, false, t0.AddSeconds(6.0)));
        Assert.IsFalse(recovered.ShowLowThroughputWarning);

        // Auto on 480p floor with < 1.35 Mbps warns instead of staying silent.
        engine.Reset(800_000);
        var autoFloor = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.VariableSegmented, AbrProfile.StandardLadder[0], StreamQualityPreference.Auto,
            TransportLinkType.WanStunDirectP2P, 24_000_000, 800_000, 6.0, true, false, t0.AddSeconds(10.0)));
        Assert.IsTrue(autoFloor.ShowLowThroughputWarning);
    }

    [TestMethod]
    public void AbrDecisionEngine_DirectFallback_CapsProfileBelowSourceBitrate()
    {
        var engine = new AbrDecisionEngine();
        engine.Reset(45_000_000L);
        var t0 = DateTimeOffset.UtcNow;

        // Reproduces The Odyssey (23.77 Mbps source) starving on buffer during startup/seek on a fast LAN:
        // fallback must stay strictly below source bitrate (1080p_high @ 12 Mbps), never jump to 1440p_high (24 Mbps).
        _ = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 23_767_170L, 45_000_000L, 2.0, true, false, t0));
        var switchDecision = engine.Evaluate(new AbrEvaluationInput(
            ActivePlaybackTier.DirectByteRange, null, StreamQualityPreference.Auto,
            TransportLinkType.LanDirect, 23_767_170L, 45_000_000L, 2.0, true, false, t0.AddSeconds(7.0)));

        Assert.IsTrue(switchDecision.ShouldSwitch);
        Assert.AreEqual(ActivePlaybackTier.VariableSegmented, switchDecision.TargetTier);
        Assert.IsNotNull(switchDecision.TargetVariableProfile);
        Assert.AreEqual("1080p_high", switchDecision.TargetVariableProfile.Id);
        Assert.IsTrue(switchDecision.TargetVariableProfile.TotalBps < 23_767_170L);
    }
}
