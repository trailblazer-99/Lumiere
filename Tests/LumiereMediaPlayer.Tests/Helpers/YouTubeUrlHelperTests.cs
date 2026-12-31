using System;
using System.IO;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class YouTubeUrlHelperTests
{
    [TestMethod]
    public void ParseUrl_HandlesWatchShortLivePlaylistChannelHandleAndSearch()
    {
        var watch = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL12345&t=1m30s");
        Assert.AreEqual(YouTubeRouteKind.Watch, watch.Kind);
        Assert.AreEqual("dQw4w9WgXcQ", watch.VideoId);
        Assert.AreEqual("PL12345", watch.PlaylistId);
        Assert.AreEqual(90, watch.StartSeconds);

        var shortUrl = YouTubeUrlHelper.ParseUrl("https://youtu.be/dQw4w9WgXcQ?t=45");
        Assert.AreEqual(YouTubeRouteKind.Watch, shortUrl.Kind);
        Assert.AreEqual(45, shortUrl.StartSeconds);

        var shorts = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/shorts/abcdefghijk");
        Assert.AreEqual(YouTubeRouteKind.Short, shorts.Kind);
        Assert.AreEqual("abcdefghijk", shorts.VideoId);

        var live = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/live/abcdefghijk");
        Assert.AreEqual(YouTubeRouteKind.Watch, live.Kind);
        Assert.AreEqual("abcdefghijk", live.VideoId);

        var handle = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/@mkbhd");
        Assert.AreEqual(YouTubeRouteKind.Handle, handle.Kind);
        Assert.AreEqual("@mkbhd", handle.Handle);

        var channel = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/channel/UCBJycsmduvYEL83R_U4JriQ");
        Assert.AreEqual(YouTubeRouteKind.Channel, channel.Kind);
        Assert.AreEqual("UCBJycsmduvYEL83R_U4JriQ", channel.ChannelId);

        var search = YouTubeUrlHelper.ParseUrl("https://www.youtube.com/results?search_query=winui+3");
        Assert.AreEqual(YouTubeRouteKind.Search, search.Kind);
        Assert.AreEqual("winui 3", search.SearchQuery);

        var studio = YouTubeUrlHelper.ParseUrl("https://studio.youtube.com/channel/UC123");
        Assert.AreEqual(YouTubeRouteKind.ExternalWeb, studio.Kind);
    }

    [TestMethod]
    public void ParseIsoDurationAndChapters_ProduceAccurateValues()
    {
        Assert.AreEqual(3723, YouTubeUrlHelper.ParseIsoDurationSeconds("PT1H2M3S"));
        Assert.AreEqual("1:02:03", YouTubeUrlHelper.FormatSeconds(3723));
        Assert.IsTrue(YouTubeUrlHelper.IsShortCandidate(45, isLive: false));
        Assert.IsFalse(YouTubeUrlHelper.IsShortCandidate(45, isLive: true));

        string desc = "0:00 Intro\n01:15 Architecture\n04:30 - Summary";
        var chapters = YouTubeUrlHelper.ParseChapters(desc, 600);
        Assert.AreEqual(3, chapters.Count);
        Assert.AreEqual(0, chapters[0].StartSeconds);
        Assert.AreEqual("Architecture", chapters[1].Title);
        Assert.AreEqual(270, chapters[2].StartSeconds);
    }

    [TestMethod]
    public void EmbedShimFiles_AreByteIdentical()
    {
        DirectoryInfo? dir = new(AppDomain.CurrentDomain.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate repository root.");

        byte[] website = File.ReadAllBytes(Path.Combine(dir.FullName, "website", "embed", "youtube.html"));
        byte[] asset = File.ReadAllBytes(Path.Combine(dir.FullName, "Assets", "YouTubeEmbed", "youtube.html"));
        Assert.IsTrue(website.SequenceEqual(asset), "website/embed/youtube.html and Assets/YouTubeEmbed/youtube.html must stay byte-identical.");
    }

    [TestMethod]
    public void BuildEmbedShimUrl_AndQualityLabels_IncludeOptionalPrefs()
    {
        string url = YouTubeUrlHelper.BuildEmbedShimUrl(
            "https://trailblazer-99.github.io/lumiere/embed/youtube.html",
            "dQw4w9WgXcQ",
            null,
            30,
            autoplay: true,
            loop: false,
            isDark: true,
            origin: "https://trailblazer-99.github.io",
            ccForce: true,
            ccLang: "en",
            playbackRate: 1.5);
        StringAssert.Contains(url, "cc=1");
        StringAssert.Contains(url, "cclang=en");
        StringAssert.Contains(url, "rate=1.5");

        string autoUrl = YouTubeUrlHelper.BuildEmbedShimUrl(
            "https://trailblazer-99.github.io/lumiere/embed/youtube.html",
            "dQw4w9WgXcQ",
            null,
            0,
            autoplay: true,
            loop: false,
            isDark: true,
            origin: "https://trailblazer-99.github.io",
            ccForce: false,
            ccLang: "auto",
            playbackRate: 1.0);
        Assert.IsFalse(autoUrl.Contains("cc=1", StringComparison.Ordinal));
        Assert.IsFalse(autoUrl.Contains("cclang=", StringComparison.Ordinal));
        Assert.IsFalse(autoUrl.Contains("rate=", StringComparison.Ordinal));

        Assert.AreEqual("2160p (4K)", YouTubeUrlHelper.FormatQualityLabel("hd2160"));
        Assert.AreEqual("1080p", YouTubeUrlHelper.FormatQualityLabel("hd1080"));
        Assert.AreEqual("480p", YouTubeUrlHelper.FormatQualityLabel("large"));
        Assert.AreEqual("Auto", YouTubeUrlHelper.FormatQualityLabel("unknown"));
    }
}
