using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public sealed class TwitchServiceAndAuthTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    private sealed class InMemoryTokenStore : ITwitchTokenStore
    {
        public string Access { get; set; } = string.Empty;
        public string Refresh { get; set; } = string.Empty;
        public string Meta { get; set; } = string.Empty;

        public (string AccessToken, string RefreshToken, string MetadataJson) Load() => (Access, Refresh, Meta);
        public void Save(string accessToken, string refreshToken, string metadataJson)
        {
            Access = accessToken;
            Refresh = refreshToken;
            Meta = metadataJson;
        }
        public void Clear()
        {
            Access = string.Empty;
            Refresh = string.Empty;
            Meta = string.Empty;
        }
    }

    private static IHttpClientFactory CreateFactory(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        var mock = new Mock<IHttpClientFactory>();
        mock.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new StubHttpMessageHandler(handler)));
        return mock.Object;
    }

    private static (IConfigService Config, ISettingsService Settings) CreateConfigAndSettings(string clientId = "pub-client-id")
    {
        var cfg = new Mock<IConfigService>();
        cfg.SetupGet(c => c.Config).Returns(new AppConfig { TwitchClientId = clientId });

        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Current).Returns(new AppSettings());
        return (cfg.Object, settings.Object);
    }

    [TestMethod]
    public async Task AuthService_StartDeviceCodeFlow_ParsesResponse()
    {
        var factory = CreateFactory(req =>
        {
            Assert.AreEqual("https://id.twitch.tv/oauth2/device", req.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"device_code":"dev123","expires_in":1800,"interval":5,"user_code":"ABCD-1234","verification_uri":"https://www.twitch.tv/activate"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var (cfg, settings) = CreateConfigAndSettings();
        using var auth = new TwitchAuthService(factory, cfg, settings, new InMemoryTokenStore());

        TwitchDeviceCodeResponse resp = await auth.StartDeviceCodeFlowAsync();
        Assert.AreEqual("ABCD-1234", resp.UserCode);
        Assert.AreEqual("dev123", resp.DeviceCode);
        Assert.AreEqual(TwitchAuthState.AwaitingActivation, auth.AuthState);
    }

    [TestMethod]
    public async Task AuthService_InitializeWithExpiredToken_RefreshesAndPersists()
    {
        int refreshCalls = 0;
        var store = new InMemoryTokenStore
        {
            Access = "expired-access",
            Refresh = "old-refresh",
            Meta = """{"ClientId":"pub-client-id","UserId":"42","Login":"alice","DisplayName":"Alice"}"""
        };

        var factory = CreateFactory(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/oauth2/validate"))
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }
            if (url.Contains("/oauth2/token"))
            {
                refreshCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":14400}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
            if (url.Contains("/helix/users"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"data":[{"id":"42","login":"alice","display_name":"Alice"}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var (cfg, settings) = CreateConfigAndSettings();
        using var auth = new TwitchAuthService(factory, cfg, settings, store);

        await auth.InitializeAsync();
        Assert.AreEqual(1, refreshCalls);
        Assert.IsTrue(auth.IsSignedIn);
        Assert.AreEqual("new-access", store.Access);
        Assert.AreEqual("new-refresh", store.Refresh);
        Assert.AreEqual("Alice", auth.CurrentUser?.DisplayName);
    }

    [TestMethod]
    public async Task TwitchService_GetTopLiveStreams_CachesAndRetriesOn401()
    {
        int callCount = 0;
        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok1");
        auth.Setup(a => a.GetValidAccessTokenAsync(true, It.IsAny<CancellationToken>())).ReturnsAsync("tok2");

        var factory = CreateFactory(req =>
        {
            callCount++;
            if (callCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }
            Assert.AreEqual("Bearer tok2", req.Headers.Authorization!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":[{"id":"s1","user_id":"u1","user_login":"streamer","user_name":"Streamer","title":"Live Test","viewer_count":4200,"game_name":"Science & Technology"}],"pagination":{"cursor":"cur1"}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var service = new TwitchService(factory, auth.Object);
        var first = await service.GetTopLiveStreamsAsync();
        var second = await service.GetTopLiveStreamsAsync();

        Assert.AreEqual(2, callCount); // 401 + retry, second call served from cache
        Assert.HasCount(1, first.Data);
        Assert.AreEqual("streamer", first.Data[0].UserLogin);
        Assert.AreEqual("cur1", first.Pagination?.Cursor);
        Assert.HasCount(1, second.Data);
    }

    [TestMethod]
    public void TwitchChatService_ParseNotificationMessage_ExtractsEmotesAndBadges()
    {
        const string json = """
        {
          "metadata": { "message_type": "notification" },
          "payload": {
            "event": {
              "message_id": "m-1",
              "chatter_user_id": "99",
              "chatter_user_login": "bob",
              "chatter_user_name": "Bob",
              "color": "#1E90FF",
              "badges": [{ "set_id": "subscriber", "id": "12" }],
              "message": {
                "text": "Hello Kappa",
                "fragments": [
                  { "type": "text", "text": "Hello " },
                  { "type": "emote", "text": "Kappa", "emote": { "id": "25" } }
                ]
              }
            }
          }
        }
        """;

        var badges = new Dictionary<string, TwitchBadgeInfo>
        {
            ["subscriber/12"] = new("https://static-cdn.jtvnw.net/badges/sub12.png", "Subscriber (12 months)")
        };
        var emotes = new Dictionary<string, string> { ["25"] = "https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0" };

        TwitchChatMessage? msg = TwitchChatService.ParseNotificationMessage(json, badges, emotes, isDarkTheme: true);
        Assert.IsNotNull(msg);
        Assert.AreEqual("Bob", msg.ChatterUserName);
        Assert.HasCount(1, msg.Badges);
        Assert.AreEqual("https://static-cdn.jtvnw.net/badges/sub12.png", msg.Badges[0].ImageUrl);
        Assert.AreEqual("Subscriber (12 months)", msg.Badges[0].Title);
        Assert.HasCount(2, msg.Fragments);
        Assert.AreEqual(TwitchChatFragmentKind.Emote, msg.Fragments[1].Kind);
        Assert.AreEqual("25", msg.Fragments[1].EmoteId);
    }

    [TestMethod]
    public void TwitchChatService_InspectEnvelope_ReadsReconnectAndKeepalive()
    {
        const string json = """
        {
          "metadata": { "message_type": "session_reconnect" },
          "payload": {
            "session": {
              "keepalive_timeout_seconds": 15,
              "reconnect_url": "wss://eventsub.wss.twitch.tv/ws?session_id=abc"
            }
          }
        }
        """;

        var (type, reconnect, keepalive) = TwitchChatService.InspectEnvelope(json);
        Assert.AreEqual("session_reconnect", type);
        Assert.AreEqual(15, keepalive);
        Assert.AreEqual("wss://eventsub.wss.twitch.tv/ws?session_id=abc", reconnect);
    }

    [TestMethod]
    public async Task TwitchService_LanguageAndUsersBatchAndMetrics_WorkCleanly()
    {
        string? capturedStreamsUrl = null;
        string? capturedUsersUrl = null;

        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok");

        var factory = CreateFactory(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/helix/streams"))
            {
                capturedStreamsUrl = url;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[]}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/helix/users"))
            {
                capturedUsersUrl = url;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"id":"1","login":"a","display_name":"A","profile_image_url":"https://img/a.png"}]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var svc = new TwitchService(factory, auth.Object);
        await svc.GetTopLiveStreamsAsync(language: "en");
        await svc.GetTopLiveStreamsAsync(language: "en"); // cache hit
        var users = await svc.GetUsersByIdsAsync(["1", "1", "2"]);

        StringAssert.Contains(capturedStreamsUrl!, "language=en");
        StringAssert.Contains(capturedUsersUrl!, "id=1");
        StringAssert.Contains(capturedUsersUrl!, "id=2");
        Assert.HasCount(1, users);
        TwitchServiceMetrics metrics = svc.GetMetrics();
        Assert.AreEqual(2, metrics.CacheEntryCount);
        Assert.AreEqual(1, metrics.CacheHits);
        Assert.AreEqual(2, metrics.CacheMisses);
    }

    [TestMethod]
    public void TwitchChatService_IsValidReconnectUrl_AllowsOnlyWssTwitchHosts()
    {
        Assert.IsTrue(TwitchChatService.IsValidReconnectUrl("wss://eventsub.wss.twitch.tv/ws?session_id=123"));
        Assert.IsFalse(TwitchChatService.IsValidReconnectUrl("ws://eventsub.wss.twitch.tv/ws"));
        Assert.IsFalse(TwitchChatService.IsValidReconnectUrl("wss://evil.example.com/ws"));
        Assert.IsFalse(TwitchChatService.IsValidReconnectUrl("https://www.twitch.tv"));
    }

    [TestMethod]
    public void TwitchChatService_ParseNotificationMessage_UsesAnimatedFormatWhenSupported()
    {
        const string json = """
        {
          "metadata": { "message_type": "notification" },
          "payload": {
            "event": {
              "message_id": "m-anim",
              "chatter_user_id": "1",
              "chatter_user_login": "user",
              "chatter_user_name": "User",
              "message": {
                "text": "CatJam",
                "fragments": [
                  { "type": "emote", "text": "CatJam", "emote": { "id": "999", "format": ["static", "animated"] } }
                ]
              }
            }
          }
        }
        """;

        TwitchChatMessage? msg = TwitchChatService.ParseNotificationMessage(json, isDarkTheme: true);
        Assert.IsNotNull(msg);
        StringAssert.Contains(msg.Fragments[0].EmoteImageUrl!, "/animated/dark/2.0");
    }

    [TestMethod]
    public async Task TwitchService_InFlightCancellationIsolation_DoesNotAbortOtherCaller()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok");

        var mock = new Mock<IHttpClientFactory>();
        mock.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new AsyncStubHandler(_ => gate.Task)));

        var svc = new TwitchService(mock.Object, auth.Object);
        using var ctsA = new CancellationTokenSource();
        Task<TwitchHelixResponse<TwitchStreamItem>> taskA = svc.GetTopLiveStreamsAsync(cancellationToken: ctsA.Token);
        Task<TwitchHelixResponse<TwitchStreamItem>> taskB = svc.GetTopLiveStreamsAsync(cancellationToken: CancellationToken.None);

        ctsA.Cancel();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(async () => await taskA);

        gate.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":[{"id":"1","user_id":"2","user_login":"live","user_name":"Live"}]}""", Encoding.UTF8, "application/json")
        });

        var resultB = await taskB;
        Assert.HasCount(1, resultB.Data);
    }

    [TestMethod]
    public async Task TwitchService_RateLimitLowHeader_RaisesNotice()
    {
        string? notice = null;
        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok");

        var factory = CreateFactory(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[]}""", Encoding.UTF8, "application/json")
            };
            resp.Headers.TryAddWithoutValidation("Ratelimit-Remaining", "5");
            return resp;
        });

        var svc = new TwitchService(factory, auth.Object);
        svc.RateLimitNotice += (_, m) => notice = m;
        await svc.GetTopLiveStreamsAsync();

        Assert.IsNotNull(notice);
        Assert.AreEqual(5, svc.GetMetrics().RateLimitRemaining);
    }

    [TestMethod]
    public void TwitchChatService_ParseModerationAndNotificationEvents_WorkCorrectly()
    {
        const string delJson = """{"payload":{"event":{"message_id":"m-del-1"}}}""";
        var del = TwitchChatService.ParseModerationEvent("channel.chat.message_delete", delJson);
        Assert.IsNotNull(del);
        Assert.AreEqual(TwitchChatModerationKind.MessageDeleted, del.Kind);
        Assert.AreEqual("m-del-1", del.MessageId);

        const string clearUserJson = """{"payload":{"event":{"target_user_id":"u-99"}}}""";
        var cu = TwitchChatService.ParseModerationEvent("channel.chat.clear_user_messages", clearUserJson);
        Assert.AreEqual(TwitchChatModerationKind.UserMessagesCleared, cu?.Kind);
        Assert.AreEqual("u-99", cu?.TargetUserId);

        const string annJson = """
        {
          "metadata": { "subscription_type": "channel.chat.notification" },
          "payload": {
            "event": {
              "message_id": "n-1",
              "notice_type": "announcement",
              "system_message": "Welcome!",
              "chatter_user_name": "Mod",
              "announcement": { "color": "blue" },
              "message": { "text": "Read rules https://twitch.tv", "fragments": [{ "type": "text", "text": "Read rules https://twitch.tv" }] }
            }
          }
        }
        """;
        TwitchChatMessage? notif = TwitchChatService.ParseChatNotificationEvent(annJson);
        Assert.IsNotNull(notif);
        Assert.IsTrue(notif.IsNotification);
        Assert.AreEqual("#3B82F6", notif.AccentColorHex);
        Assert.AreEqual("Welcome!", notif.SystemTitle);
        Assert.IsTrue(notif.Fragments.Count >= 2 && notif.Fragments[1].Kind == TwitchChatFragmentKind.Link);
    }

    [TestMethod]
    public async Task TwitchService_GetUserEmotes_On403_ReturnsRequiresReauthWithGlobalFallback()
    {
        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok");

        var factory = CreateFactory(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/chat/emotes/user"))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"25","name":"Kappa","format":["static"],"scale":["2.0"],"theme_mode":["dark"]}]}""", Encoding.UTF8, "application/json")
            };
        });

        var svc = new TwitchService(factory, auth.Object);
        var result = await svc.GetUserEmotesAsync("1", null, isDarkTheme: true);
        Assert.IsTrue(result.RequiresReauth);
        Assert.HasCount(1, result.Items);
        Assert.AreEqual("Kappa", result.Items[0].Name);
    }

    [TestMethod]
    public async Task TwitchService_SubModAndBlockEndpoints_HandleOk404And403Gracefully()
    {
        var auth = new Mock<ITwitchAuthService>();
        auth.Setup(a => a.GetEffectiveClientId()).Returns("cid");
        auth.Setup(a => a.GetValidAccessTokenAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync("tok");

        var factory = CreateFactory(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("broadcaster_id=sub_ok"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"broadcaster_id":"sub_ok","tier":"2000","is_gift":true,"gifter_name":"pal"}]}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("broadcaster_id=sub_none"))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("/subscriptions/user"))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (url.Contains("/moderation/channels"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"broadcaster_id":"b42","broadcaster_login":"modded","broadcaster_name":"Modded"}]}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/users/blocks"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"user_id":"bad1","user_login":"spam","user_name":"Spam"}]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var svc = new TwitchService(factory, auth.Object);
        var (sub, subReauth) = await svc.GetUserSubscriptionStatusAsync("sub_ok", "me");
        Assert.IsFalse(subReauth);
        Assert.IsNotNull(sub);
        Assert.AreEqual("Gift Sub · T2", sub.BadgeLabel);

        var (notSub, notSubReauth) = await svc.GetUserSubscriptionStatusAsync("sub_none", "me");
        Assert.IsFalse(notSubReauth);
        Assert.IsNotNull(notSub);
        Assert.IsFalse(notSub.IsSubscribed);

        var (_, forbidReauth) = await svc.GetUserSubscriptionStatusAsync("sub_forbid", "me");
        Assert.IsTrue(forbidReauth);

        var (mods, modReauth) = await svc.GetModeratedChannelsAsync("me");
        Assert.IsFalse(modReauth);
        Assert.IsTrue(mods.Contains("b42"));

        var (blocked, blockReauth) = await svc.GetBlockedUsersAsync("me");
        Assert.IsFalse(blockReauth);
        Assert.IsTrue(blocked.Contains("bad1"));
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request);
    }
}
