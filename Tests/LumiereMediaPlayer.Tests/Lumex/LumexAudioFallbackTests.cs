using System.Collections.Generic;
using LumiereMediaPlayer.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media.Core;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexAudioFallbackTests
{
    [TestMethod]
    public void SelectPreferredDecodableAudioTrack_SkipsDtsOnLumexDirectAndPreservesDolbyEac3()
    {
        var tracks = new List<PlaybackSession.AudioTrackDescriptor>
        {
            new(0, "DTS", MediaDecoderStatus.FullySupported),
            new(1, "EAC3", MediaDecoderStatus.FullySupported)
        };

        Assert.AreEqual(1, PlaybackSession.SelectPreferredDecodableAudioTrack(tracks, currentIndex: 0, isLumexDirect: true));
    }

    [TestMethod]
    public void SelectPreferredDecodableAudioTrack_SkipsTrueHdAndSelectsDolbyAc3()
    {
        var tracks = new List<PlaybackSession.AudioTrackDescriptor>
        {
            new(0, "TRUEHD", MediaDecoderStatus.UnsupportedSubtype),
            new(1, "AC3", MediaDecoderStatus.FullySupported)
        };

        Assert.AreEqual(1, PlaybackSession.SelectPreferredDecodableAudioTrack(tracks, currentIndex: 0, isLumexDirect: false));
    }

    [TestMethod]
    public void SelectPreferredDecodableAudioTrack_KeepsDolbyEac3WhenAlreadySelected()
    {
        var tracks = new List<PlaybackSession.AudioTrackDescriptor>
        {
            new(0, "EAC3", MediaDecoderStatus.FullySupported),
            new(1, "AAC", MediaDecoderStatus.FullySupported)
        };

        Assert.AreEqual(-1, PlaybackSession.SelectPreferredDecodableAudioTrack(tracks, currentIndex: 0, isLumexDirect: true));
    }

    [TestMethod]
    public void SelectPreferredDecodableAudioTrack_KeepsSoleDtsTrackUntouched()
    {
        var tracks = new List<PlaybackSession.AudioTrackDescriptor>
        {
            new(0, "DTS", MediaDecoderStatus.Degraded)
        };

        Assert.AreEqual(-1, PlaybackSession.SelectPreferredDecodableAudioTrack(tracks, currentIndex: 0, isLumexDirect: true));
    }

    [TestMethod]
    public void SelectPreferredDecodableAudioTrack_SkipsDegradedDtsEvenOnLocalPlayback()
    {
        var tracks = new List<PlaybackSession.AudioTrackDescriptor>
        {
            new(0, "DTS", MediaDecoderStatus.Degraded),
            new(1, "AAC", MediaDecoderStatus.FullySupported)
        };

        Assert.AreEqual(1, PlaybackSession.SelectPreferredDecodableAudioTrack(tracks, currentIndex: 0, isLumexDirect: false));
    }
}
