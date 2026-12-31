using System;
using System.Text;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexSubtitleShifterTests
{
    [TestMethod]
    public void ShiftIfNeeded_Srt_DropsPastCuesClampsOverlapAndRenumbers()
    {
        string srt =
            "1\r\n00:00:02,000 --> 00:00:05,000\r\nGone\r\n\r\n" +
            "2\r\n00:00:08,500 --> 00:00:12,250\r\nOverlap\r\n\r\n" +
            "3\r\n00:01:10,000 --> 00:01:13,500\r\nFuture\r\n\r\n";

        byte[] output = SubtitleTimestampShifter.ShiftIfNeeded(Encoding.UTF8.GetBytes(srt), "srt", 10.0);
        string result = Encoding.UTF8.GetString(output);

        Assert.IsFalse(result.Contains("Gone"));
        StringAssert.Contains(result, "1\r\n00:00:00,000 --> 00:00:02,250\r\nOverlap");
        StringAssert.Contains(result, "2\r\n00:01:00,000 --> 00:01:03,500\r\nFuture");
    }

    [TestMethod]
    public void ShiftIfNeeded_Vtt_PreservesHeaderAndCueSettings()
    {
        string vtt =
            "WEBVTT\r\n\r\n" +
            "00:00:01.000 --> 00:00:03.000\r\nOld\r\n\r\n" +
            "00:00:15.500 --> 00:00:18.000 align:start line:90%\r\nKept\r\n\r\n";

        byte[] output = SubtitleTimestampShifter.ShiftIfNeeded(Encoding.UTF8.GetBytes(vtt), "vtt", 10.0);
        string result = Encoding.UTF8.GetString(output);

        Assert.IsTrue(result.StartsWith("WEBVTT\r\n\r\n"));
        Assert.IsFalse(result.Contains("Old"));
        StringAssert.Contains(result, "00:00:05.500 --> 00:00:08.000 align:start line:90%\r\nKept");
    }

    [TestMethod]
    public void ShiftIfNeeded_Ass_PreservesHeadersAndShiftsDialogue()
    {
        string ass =
            "[Script Info]\r\nScriptType: v4.00+\r\n\r\n[Events]\r\n" +
            "Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\r\n" +
            "Dialogue: 0,0:00:02.00,0:00:04.00,Default,,0,0,0,,Past\r\n" +
            "Dialogue: 0,0:00:09.00,0:00:12.50,Default,,0,0,0,,Span\r\n" +
            "Dialogue: 0,0:01:00.00,0:01:03.25,Default,,0,0,0,,Later\r\n";

        byte[] output = SubtitleTimestampShifter.ShiftIfNeeded(Encoding.UTF8.GetBytes(ass), "ass", 10.0);
        string result = Encoding.UTF8.GetString(output);

        StringAssert.Contains(result, "[Script Info]");
        Assert.IsFalse(result.Contains("Past"));
        StringAssert.Contains(result, "Dialogue: 0,0:00:00.00,0:00:02.50,Default,,0,0,0,,Span");
        StringAssert.Contains(result, "Dialogue: 0,0:00:50.00,0:00:53.25,Default,,0,0,0,,Later");
    }

    [TestMethod]
    public void ShiftIfNeeded_ZeroOffset_ReturnsOriginalBytesUnchanged()
    {
        byte[] raw = Encoding.UTF8.GetBytes("1\r\n00:00:01,000 --> 00:00:02,000\r\nSame\r\n");
        byte[] result = SubtitleTimestampShifter.ShiftIfNeeded(raw, "srt", 0.0);
        Assert.AreSame(raw, result);
    }

    [TestMethod]
    public void FilterSubtitlesForTier_SkipsEmbeddedOnlyOnDirectMkvAndKeepsOnVariable()
    {
        var sidecar = new VirtualSubtitleTrack(Guid.NewGuid(), "eng", "srt", "movie.en.srt", IsEmbedded: false);
        var embedded = new VirtualSubtitleTrack(Guid.NewGuid(), "eng", "srt", "English (Embedded SRT)", IsEmbedded: true);
        var mkv = new VirtualMediaItem(
            Guid.NewGuid(), Guid.NewGuid(), "Test", null, null, null,
            10_000_000, TimeSpan.FromMinutes(10), ".mkv", "hevc", "eac3",
            20_000_000, 3840, 2160, 24.0, "HDR10", null,
            [sidecar, embedded], [], DateTimeOffset.UtcNow);

        var directSubs = ViewerStreamCoordinator.FilterSubtitlesForTier(mkv, ActivePlaybackTier.DirectByteRange);
        Assert.AreEqual(1, directSubs.Count);
        Assert.AreEqual(sidecar.SubtitleVirtualId, directSubs[0].SubtitleVirtualId);

        var variableSubs = ViewerStreamCoordinator.FilterSubtitlesForTier(mkv, ActivePlaybackTier.VariableSegmented);
        Assert.AreEqual(2, variableSubs.Count);

        var hybridSubs = ViewerStreamCoordinator.FilterSubtitlesForTier(mkv, ActivePlaybackTier.HybridVideoCopyAudioTranscode);
        Assert.AreEqual(2, hybridSubs.Count);
    }
}
