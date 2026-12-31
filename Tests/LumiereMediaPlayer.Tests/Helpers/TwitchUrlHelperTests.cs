using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public sealed class TwitchUrlHelperTests
{
    [TestMethod]
    public void ParseUrl_LiveChannel_ReturnsChannelRoute()
    {
        TwitchRoute route = TwitchUrlHelper.ParseUrl("https://www.twitch.tv/Shroud");
        Assert.AreEqual(TwitchRouteKind.Channel, route.Kind);
        Assert.AreEqual("shroud", route.ChannelLogin);
    }

    [TestMethod]
    public void ParseUrl_VodWithTimestamp_ParsesSeconds()
    {
        TwitchRoute route = TwitchUrlHelper.ParseUrl("https://www.twitch.tv/videos/2123456789?t=1h2m34s");
        Assert.AreEqual(TwitchRouteKind.Video, route.Kind);
        Assert.AreEqual("2123456789", route.VideoId);
        Assert.AreEqual(3754, route.TimestampSeconds);
    }

    [TestMethod]
    public void ParseUrl_ClipVariants_ReturnClipRoute()
    {
        TwitchRoute r1 = TwitchUrlHelper.ParseUrl("https://www.twitch.tv/shroud/clip/CoolSlugHere");
        Assert.AreEqual(TwitchRouteKind.Clip, r1.Kind);
        Assert.AreEqual("shroud", r1.ChannelLogin);
        Assert.AreEqual("CoolSlugHere", r1.ClipSlug);

        TwitchRoute r2 = TwitchUrlHelper.ParseUrl("https://clips.twitch.tv/AnotherClipSlug");
        Assert.AreEqual(TwitchRouteKind.Clip, r2.Kind);
        Assert.AreEqual("AnotherClipSlug", r2.ClipSlug);
    }

    [TestMethod]
    public void ParseUrl_CategoryAndSearch_ReturnExpectedRoutes()
    {
        TwitchRoute cat = TwitchUrlHelper.ParseUrl("https://www.twitch.tv/directory/category/just-chatting");
        Assert.AreEqual(TwitchRouteKind.Category, cat.Kind);
        Assert.AreEqual("just-chatting", cat.CategorySlugOrId);
        Assert.AreEqual("Just Chatting", cat.CategoryDisplayName);

        TwitchRoute search = TwitchUrlHelper.ParseUrl("https://www.twitch.tv/search?term=valorant+finals");
        Assert.AreEqual(TwitchRouteKind.Search, search.Kind);
        Assert.AreEqual("valorant finals", search.SearchQuery);
    }

    [TestMethod]
    [DataRow("https://www.twitch.tv/drops/inventory")]
    [DataRow("https://www.twitch.tv/subscriptions")]
    [DataRow("https://www.twitch.tv/wallet")]
    [DataRow("https://www.twitch.tv/settings/profile")]
    [DataRow("https://www.twitch.tv/predictions")]
    public void ParseUrl_ReservedWebOnlyPaths_ReturnUnsupportedWebOnly(string url)
    {
        TwitchRoute route = TwitchUrlHelper.ParseUrl(url);
        Assert.AreEqual(TwitchRouteKind.UnsupportedWebOnly, route.Kind);
        Assert.IsFalse(string.IsNullOrWhiteSpace(route.UnsupportedReason));
    }

    [TestMethod]
    public void ToWebUrl_VodWithTimestamp_PreservesFormattedTime()
    {
        var route = new TwitchRoute(TwitchRouteKind.Video, VideoId: "998877", TimestampSeconds: 3665);
        Assert.AreEqual("https://www.twitch.tv/videos/998877?t=1h1m5s", TwitchUrlHelper.ToWebUrl(route));
    }

    [TestMethod]
    public void BuildEmbedShimUrl_IncludesParentThemeAndTarget()
    {
        var route = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: "shroud");
        string url = TwitchUrlHelper.BuildEmbedShimUrl(
            TwitchUrlHelper.HostedEmbedBaseUrl,
            route,
            TwitchUrlHelper.HostedEmbedParentDomain,
            isDark: true);

        StringAssert.StartsWith(url, TwitchUrlHelper.HostedEmbedBaseUrl);
        StringAssert.Contains(url, "parent=trailblazer-99.github.io");
        StringAssert.Contains(url, "theme=dark");
        StringAssert.Contains(url, "channel=shroud");
    }

    [TestMethod]
    public void FormattingHelpers_WorkCorrectly()
    {
        Assert.AreEqual("12.4K", TwitchUrlHelper.FormatViewerCount(12400));
        Assert.AreEqual("1.5M", TwitchUrlHelper.FormatViewerCount(1500000));
        Assert.AreEqual("1:02:03", TwitchUrlHelper.FormatDuration("1h2m3s"));
        Assert.AreEqual("5:09", TwitchUrlHelper.FormatDuration("5m9s"));
        Assert.AreEqual(
            "https://static-cdn.jtvnw.net/previews-ttv/live_user_foo-640x360.jpg",
            TwitchUrlHelper.ResolveThumbnailUrl("https://static-cdn.jtvnw.net/previews-ttv/live_user_foo-{width}x{height}.jpg", 640, 360));
    }

    [TestMethod]
    public void FormatUptime_FormatsMinutesHoursAndJustLive()
    {
        var now = new System.DateTimeOffset(2026, 12, 27, 12, 0, 0, System.TimeSpan.Zero);
        Assert.AreEqual("Just live", TwitchUrlHelper.FormatUptime(now.AddSeconds(-20), now));
        Assert.AreEqual("42m", TwitchUrlHelper.FormatUptime(now.AddMinutes(-42), now));
        Assert.AreEqual("2h 05m", TwitchUrlHelper.FormatUptime(now.AddMinutes(-125), now));
        Assert.AreEqual(string.Empty, TwitchUrlHelper.FormatUptime(null, now));
    }

    [TestMethod]
    public void AdjustUsernameColorForTheme_KeepsContrastSafeInBothModes()
    {
        var darkAdjusted = TwitchUrlHelper.AdjustUsernameColorForTheme("#111111", isDarkTheme: true);
        Assert.IsTrue(darkAdjusted.R > 100 && darkAdjusted.G > 100 && darkAdjusted.B > 100);

        var lightAdjusted = TwitchUrlHelper.AdjustUsernameColorForTheme("#F8F8F8", isDarkTheme: false);
        Assert.IsTrue(lightAdjusted.R < 180 && lightAdjusted.G < 180 && lightAdjusted.B < 180);
    }

    [TestMethod]
    public void StreamingRouter_RecognizesTwitchUrls()
    {
        bool resolved = StreamingRouter.TryResolveInAppWebViewRoute(
            null,
            "https://www.twitch.tv/shroud",
            out string pageKey,
            out string webUrl);
        Assert.IsTrue(resolved);
        Assert.AreEqual(LumiereMediaPlayer.Models.PageKeys.StreamTwitch, pageKey);
        Assert.AreEqual("https://www.twitch.tv/shroud", webUrl);
    }

    [TestMethod]
    public void SplitTextWithHttpsLinks_AllowsHttpsOnly()
    {
        var parts = TwitchUrlHelper.SplitTextWithHttpsLinks("Check https://twitch.tv/shroud, not http://insecure.test or javascript:alert(1)");
        Assert.IsTrue(parts.Count >= 3);
        Assert.AreEqual("https://twitch.tv/shroud", parts[1].Text);
        Assert.IsTrue(parts[1].IsLink);
        foreach (var (text, isLink) in parts)
        {
            if (isLink)
            {
                StringAssert.StartsWith(text, "https://");
            }
        }
    }

    [TestMethod]
    public void MultiStreamLayoutMath_Enforces400x300PerTileMinimum()
    {
        Assert.IsFalse(TwitchMultiStreamLayoutMath.CanUseTwoUp(790, 500));
        Assert.IsTrue(TwitchMultiStreamLayoutMath.CanUseTwoUp(806, 330));
        Assert.IsFalse(TwitchMultiStreamLayoutMath.CanUseFourUp(820, 620));
        Assert.IsTrue(TwitchMultiStreamLayoutMath.CanUseFourUp(820, 666));
    }

    [TestMethod]
    public void TwitchStyles_DefinesCustomTwitchThemeBrushes_ForInitialXamlParse()
    {
        string? dir = System.AppContext.BaseDirectory;
        string? repoRoot = null;
        while (!string.IsNullOrEmpty(dir))
        {
            if (System.IO.File.Exists(System.IO.Path.Combine(dir, "LumiereMediaPlayer.csproj")))
            {
                repoRoot = dir;
                break;
            }
            dir = System.IO.Path.GetDirectoryName(dir);
        }

        Assert.IsNotNull(repoRoot);
        string stylesXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "Styles", "TwitchStyles.xaml"));
        StringAssert.Contains(stylesXaml, "ResourceDictionary.ThemeDictionaries");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchBorderTintBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchSoftBadgeFillBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchLiveBadgeBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchFilterIconBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchSearchPopupBackgroundBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchTintedSectionBgBrush\"");
        StringAssert.Contains(stylesXaml, "x:Key=\"TwitchTintedSectionBorderBrush\"");

        string chatXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "Controls", "TwitchChatPanel.xaml"));
        StringAssert.Contains(chatXaml, "ms-appx:///Styles/TwitchStyles.xaml");

        string embedXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "Controls", "TwitchEmbedPlayerControl.xaml"));
        StringAssert.Contains(embedXaml, "ms-appx:///Styles/TwitchStyles.xaml");

        string pipXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "Windows", "TwitchPipWindow.xaml"));
        StringAssert.Contains(pipXaml, "ms-appx:///Styles/TwitchStyles.xaml");

        string tintedXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(repoRoot, "Styles", "TwitchTintedControls.xaml"));
        StringAssert.Contains(tintedXaml, "ResourceDictionary.ThemeDictionaries");
        StringAssert.Contains(tintedXaml, "x:Key=\"HighContrast\"");
    }

    [TestMethod]
    public void FormatFollowDuration_FormatsDaysMonthsAndYears()
    {
        var now = new System.DateTimeOffset(2026, 12, 28, 12, 0, 0, System.TimeSpan.Zero);
        Assert.AreEqual(string.Empty, TwitchUrlHelper.FormatFollowDuration(null, now));
        Assert.AreEqual("Following · today", TwitchUrlHelper.FormatFollowDuration(now.AddHours(-4), now));
        Assert.AreEqual("Following · 12d", TwitchUrlHelper.FormatFollowDuration(now.AddDays(-12), now));
        Assert.AreEqual("Following · 3m", TwitchUrlHelper.FormatFollowDuration(now.AddDays(-95), now));
        Assert.AreEqual("Following · 2y 1m", TwitchUrlHelper.FormatFollowDuration(now.AddDays(-765), now));
    }
}
