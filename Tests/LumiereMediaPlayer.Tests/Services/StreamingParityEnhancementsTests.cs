using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public sealed class StreamingParityEnhancementsTests
{
    [TestMethod]
    public void TwitchEmbedShimUrl_AppendsMutedFlagOnlyWhenRequested()
    {
        var route = new TwitchRoute(TwitchRouteKind.Channel, ChannelLogin: "shroud");
        string unmuted = TwitchUrlHelper.BuildEmbedShimUrl("https://example.com/twitch.html", route, "example.com", isDark: true);
        string muted = TwitchUrlHelper.BuildEmbedShimUrl("https://example.com/twitch.html", route, "example.com", isDark: true, initialMuted: true);

        Assert.IsFalse(unmuted.Contains("muted=1", StringComparison.Ordinal));
        Assert.IsTrue(muted.Contains("muted=1", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TwitchIrcParser_ExtractsTagsNativeEmotesRepliesAndThirdPartyEmotes()
    {
        const string line =
            "@color=#00FF7F;display-name=Alice;emotes=25:0-4;id=irc-1;reply-parent-display-name=Bob;reply-parent-msg-body=hi\\sthere;reply-parent-msg-id=r-1;user-id=42 " +
            ":alice!alice@alice.tmi.twitch.tv PRIVMSG #streamer :Kappa KEKW hello";

        var tp = new Dictionary<string, TwitchThirdPartyEmote>(StringComparer.Ordinal)
        {
            ["KEKW"] = new TwitchThirdPartyEmote("KEKW", "https://cdn.7tv.app/emote/abc/2x.webp", "7TV", false)
        };

        TwitchChatMessage? msg = TwitchChatService.ParseIrcLine(line, tp, isDarkTheme: true);
        Assert.IsNotNull(msg);
        Assert.AreEqual("irc-1", msg.MessageId);
        Assert.AreEqual("Alice", msg.ChatterUserName);
        Assert.AreEqual("42", msg.ChatterUserId);
        Assert.AreEqual("#00FF7F", msg.ColorHex);
        Assert.IsTrue(msg.HasReplyParent);
        Assert.AreEqual("Bob", msg.ReplyParentUserName);
        Assert.AreEqual("hi there", msg.ReplyParentText);
        Assert.IsTrue(msg.Fragments.Any(f => f.Kind == TwitchChatFragmentKind.Emote && f.EmoteId == "25"));
        Assert.IsTrue(msg.Fragments.Any(f => f.Kind == TwitchChatFragmentKind.Emote && f.EmoteId == "7TV:KEKW"));
    }

    [TestMethod]
    public void TwitchNotificationParser_SupportsCheerAndSharedChatCategories()
    {
        const string json = """
        {
          "metadata": { "subscription_type": "channel.chat.notification" },
          "payload": {
            "event": {
              "message_id": "n-1",
              "notice_type": "charity_donation",
              "chatter_user_name": "Donor",
              "chatter_user_login": "donor",
              "message": { "text": "For charity!", "fragments": [{ "type": "text", "text": "For charity!" }] }
            }
          }
        }
        """;

        TwitchChatMessage? msg = TwitchChatService.ParseChatNotificationEvent(json);
        Assert.IsNotNull(msg);
        Assert.IsTrue(msg.IsNotification);
        Assert.AreEqual("CHARITY", msg.SystemTitle);
        Assert.AreEqual("charity_donation", msg.NotificationCategory);
    }

    [TestMethod]
    public void ThirdPartyEmoteParsers_HandleBttvFfzAnd7TvPayloads()
    {
        using JsonDocument bttvDoc = JsonDocument.Parse("""[{"id":"5f1","code":"CatJAM"}]""");
        var bttv = TwitchThirdPartyEmoteService.ParseBttvArray(bttvDoc.RootElement);
        Assert.HasCount(1, bttv);
        Assert.AreEqual("BTTV", bttv[0].Provider);
        Assert.AreEqual("https://cdn.betterttv.net/emote/5f1/2x", bttv[0].ImageUrl);

        using JsonDocument ffzDoc = JsonDocument.Parse("""{"sets":{"1":{"emoticons":[{"name":"PepeHands","urls":{"2":"//cdn.frankerfacez.com/emote/1/2"}}]}}}""");
        var ffz = TwitchThirdPartyEmoteService.ParseFfzSets(ffzDoc.RootElement);
        Assert.HasCount(1, ffz);
        Assert.AreEqual("FFZ", ffz[0].Provider);
        Assert.AreEqual("https://cdn.frankerfacez.com/emote/1/2", ffz[0].ImageUrl);

        using JsonDocument stvDoc = JsonDocument.Parse("""{"emotes":[{"id":"xyz","name":"Clap","flags":1}]}""");
        var stv = TwitchThirdPartyEmoteService.Parse7TvEmoteSet(stvDoc.RootElement);
        Assert.HasCount(1, stv);
        Assert.AreEqual("7TV", stv[0].Provider);
        Assert.IsTrue(stv[0].IsZeroWidth);
    }

    [TestMethod]
    public void YouTubeRssAtomParser_ExtractsEntriesWithoutQuota()
    {
        const string xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns:media="http://search.yahoo.com/mrss/" xmlns="http://www.w3.org/2005/Atom">
          <entry>
            <yt:videoId>dQw4w9WgXcQ</yt:videoId>
            <title>Test &amp; Demo</title>
            <author><name>Channel One</name></author>
            <published>2026-12-29T10:00:00+00:00</published>
            <media:group>
              <media:thumbnail url="https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg" />
              <media:description>Desc here</media:description>
              <media:community>
                <media:statistics views="12345" />
              </media:community>
            </media:group>
          </entry>
        </feed>
        """;

        List<YouTubeVideoItem> items = YouTubeService.ParseRssAtomFeed(xml, "UC1234567890", "https://avatar/1.png");
        Assert.HasCount(1, items);
        Assert.AreEqual("dQw4w9WgXcQ", items[0].Id);
        Assert.AreEqual("Test & Demo", items[0].Title);
        Assert.AreEqual("Channel One", items[0].ChannelTitle);
        Assert.AreEqual(12345L, items[0].ViewCount);
        Assert.AreEqual("https://avatar/1.png", items[0].ChannelAvatarUrl);
    }

    [TestMethod]
    public void YouTubeWatchWebUrl_PreservesPlaylistAndTimestamp()
    {
        string url = YouTubeUrlHelper.BuildWatchWebUrl("dQw4w9WgXcQ", startSeconds: 95, playlistId: "PLabc123");
        Assert.IsTrue(url.Contains("v=dQw4w9WgXcQ", StringComparison.Ordinal));
        Assert.IsTrue(url.Contains("list=PLabc123", StringComparison.Ordinal));
        Assert.IsTrue(url.Contains("t=95", StringComparison.Ordinal));
    }

    private sealed class CountingEmoteHandler : HttpMessageHandler
    {
        public int GlobalBttvCalls;
        public int ChannelBttvCalls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.ToString() ?? string.Empty;
            await Task.Delay(40, cancellationToken).ConfigureAwait(false);
            string body = "[]";
            if (url.Contains("cached/emotes/global", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref GlobalBttvCalls);
                body = """[{"id":"g1","code":"GlobalCat"}]""";
            }
            else if (url.Contains("cached/users/twitch/", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref ChannelBttvCalls);
                body = """{"channelEmotes":[{"id":"c1","code":"ChanPog"}],"sharedEmotes":[]}""";
            }
            else if (url.Contains("emote-sets/global", StringComparison.OrdinalIgnoreCase) ||
                     url.Contains("7tv.io/v3/users/twitch/", StringComparison.OrdinalIgnoreCase))
            {
                body = """{"emotes":[]}""";
            }
            else if (url.Contains("frankerfacez", StringComparison.OrdinalIgnoreCase))
            {
                body = """{"sets":{}}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class EmoteHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [TestMethod]
    public async Task ThirdPartyEmoteService_DeduplicatesInFlightAndSharesGlobals()
    {
        using var handler = new CountingEmoteHandler();
        var svc = new TwitchThirdPartyEmoteService(new EmoteHttpFactory(handler));

        var t1 = svc.GetEmotesForChannelAsync("12345");
        var t2 = svc.GetEmotesForChannelAsync("12345");
        var results = await Task.WhenAll(t1, t2);

        Assert.AreEqual(1, handler.GlobalBttvCalls, "Concurrent calls must deduplicate global emote HTTP fetches.");
        Assert.AreEqual(1, handler.ChannelBttvCalls, "Concurrent calls must deduplicate channel emote HTTP fetches.");
        Assert.IsTrue(results[0].ByName.ContainsKey("GlobalCat"));
        Assert.IsTrue(results[0].ByName.ContainsKey("ChanPog"));
        Assert.AreEqual(1, svc.CachedChannelCount);

        svc.ClearCaches();
        Assert.AreEqual(0, svc.CachedChannelCount);
    }
}
