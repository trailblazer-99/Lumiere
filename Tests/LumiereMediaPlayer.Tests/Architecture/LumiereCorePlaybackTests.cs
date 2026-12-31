using System;
using Lumiere.Core.Playback;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Architecture;

[TestClass]
public class LumiereCorePlaybackTests
{
    [TestMethod]
    public void AudioTrackSelectionPolicy_SwitchesUnsupportedOrDtsLumexToFullySupportedNativeTrack()
    {
        var tracks = new[]
        {
            new AudioTrackCandidate(0, "TRUEHD", AudioDecoderSupport.UnsupportedSubtype),
            new AudioTrackCandidate(1, "AAC", AudioDecoderSupport.Degraded),
            new AudioTrackCandidate(2, "EAC3", AudioDecoderSupport.FullySupported)
        };

        Assert.AreEqual(2, AudioTrackSelectionPolicy.SelectPreferredDecodableAudioTrack(tracks, 0, isLumexDirect: false));

        var dtsTracks = new[]
        {
            new AudioTrackCandidate(0, "DTS", AudioDecoderSupport.FullySupported),
            new AudioTrackCandidate(1, "AC3", AudioDecoderSupport.FullySupported)
        };
        Assert.AreEqual(-1, AudioTrackSelectionPolicy.SelectPreferredDecodableAudioTrack(dtsTracks, 0, isLumexDirect: false),
            "FullySupported local DTS should not switch.");
        Assert.AreEqual(1, AudioTrackSelectionPolicy.SelectPreferredDecodableAudioTrack(dtsTracks, 0, isLumexDirect: true),
            "Lumex direct DTS should switch to native AC3.");
    }

    [TestMethod]
    public void AudioTrackSelectionPolicy_FallsBackToDegradedWhenNoFullySupportedTrackExists()
    {
        var tracks = new[]
        {
            new AudioTrackCandidate(0, "MLP", AudioDecoderSupport.Degraded),
            new AudioTrackCandidate(1, "AAC", AudioDecoderSupport.Degraded)
        };

        Assert.AreEqual(1, AudioTrackSelectionPolicy.SelectPreferredDecodableAudioTrack(tracks, 0, isLumexDirect: false));
    }

    [TestMethod]
    [DataRow(double.NaN, 120.0, 0.0)]
    [DataRow(double.PositiveInfinity, 120.0, 0.0)]
    [DataRow(-5.0, 120.0, 0.0)]
    [DataRow(115.0, 120.0, 0.0)]
    [DataRow(118.0, 120.0, 0.0)]
    [DataRow(42.5, 120.0, 42.5)]
    [DataRow(15.0, 0.0, 15.0)]
    public void ResumePositionPolicy_HandlesBoundaries(double saved, double duration, double expected)
    {
        Assert.AreEqual(expected, ResumePositionPolicy.ResolveEffectiveResumePosition(saved, duration), 1e-6);
    }

    [TestMethod]
    [DataRow("movie.MKV", "video/x-matroska")]
    [DataRow("clip.mp4", "video/mp4")]
    [DataRow("stream.m3u8", "application/vnd.apple.mpegurl")]
    [DataRow("song.flac", "audio/flac")]
    [DataRow("voice.opus", "audio/opus")]
    [DataRow("unknown.bin", "video/mp4")]
    public void MediaContentTypeResolver_MapsExpectedMimeTypes(string fileName, string expectedMime)
    {
        Assert.AreEqual(expectedMime, MediaContentTypeResolver.Resolve(fileName));
    }

    [TestMethod]
    public void PlaybackQueuePolicy_WrapsForwardAndBackwardCleanly()
    {
        Assert.AreEqual(-1, PlaybackQueuePolicy.GetNextWrapIndex(0, 0));
        Assert.AreEqual(1, PlaybackQueuePolicy.GetNextWrapIndex(0, 3));
        Assert.AreEqual(0, PlaybackQueuePolicy.GetNextWrapIndex(2, 3));

        Assert.AreEqual(-1, PlaybackQueuePolicy.GetPreviousWrapIndex(0, 0));
        Assert.AreEqual(2, PlaybackQueuePolicy.GetPreviousWrapIndex(0, 3));
        Assert.AreEqual(1, PlaybackQueuePolicy.GetPreviousWrapIndex(2, 3));
    }
}
