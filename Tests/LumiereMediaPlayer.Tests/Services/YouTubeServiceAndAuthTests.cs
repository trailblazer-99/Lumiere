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

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class YouTubeServiceAndAuthTests
{
    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubConfigService : IConfigService
    {
        public AppConfig Config { get; } = new() { UseProxy = true, ProxyBaseUrl = "https://proxy.example.com/api", ProxyAppToken = "tok" };
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event EventHandler? SettingsChanged { add { } remove { } }
        public void Load() { }
        public void Save() { }
        public void SetTheme(AppThemeOption theme) { }
        public void AddLibraryFolder(string path) { }
        public void RemoveLibraryFolder(string path) { }
        public void ResetSettings() { }
        public Task ResetPlaybackHistoryAndCacheAsync() => Task.CompletedTask;
    }

    private sealed class MemoryTokenStore : IYouTubeTokenStore
    {
        public string Access = string.Empty;
        public string Refresh = string.Empty;
        public string Meta = string.Empty;
        public (string AccessToken, string RefreshToken, string MetadataJson) Load() => (Access, Refresh, Meta);
        public void Save(string accessToken, string refreshToken, string metadataJson) { Access = accessToken; Refresh = refreshToken; Meta = metadataJson; }
        public void Clear() { Access = Refresh = Meta = string.Empty; }
    }

    [TestMethod]
    public void PkceAndClientSecretsParser_WorkAccurately()
    {
        string challenge = YouTubeAuthService.ComputeS256Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk");
        Assert.AreEqual("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", challenge);

        using var auth = new YouTubeAuthService(
            new StubFactory(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            new StubSettingsService(),
            new MemoryTokenStore());

        var cfg = auth.ParseClientSecretsJson("{\"installed\":{\"client_id\":\"abc.apps.googleusercontent.com\",\"client_secret\":\"sec123\"}}");
        Assert.IsNotNull(cfg);
        Assert.AreEqual("abc.apps.googleusercontent.com", cfg.ClientId);
        Assert.AreEqual("sec123", cfg.ClientSecret);
        Assert.IsNull(auth.ParseClientSecretsJson("{\"web\":{\"client_id\":\"x\"}}"));
    }

    [TestMethod]
    public async Task LiveChatParser_ObeysMinimumPollingFloor()
    {
        const string json = """
        {
          "nextPageToken": "tok2",
          "pollingIntervalMillis": 1200,
          "items": [
            {
              "id": "m1",
              "snippet": { "displayMessage": "Hello live!", "publishedAt": "2026-12-28T10:00:00Z" },
              "authorDetails": { "displayName": "Alice", "isChatModerator": true }
            }
          ]
        }
        """;
        var (messages, next, pollMs) = YouTubeLiveChatService.ParseMessages(json);
        Assert.AreEqual("tok2", next);
        Assert.AreEqual(5000, pollMs);
        Assert.AreEqual(1, messages.Count);
        Assert.AreEqual("MOD", messages[0].BadgeText);
        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task GetPlaylistMetadataAsync_ParsesTitleAndItemCount_WithUserApiKey()
    {
        const string payload = """
        {
          "items": [
            {
              "id": "PL1234567890",
              "snippet": {
                "title": "WinUI 3 Deep Dives",
                "description": "Architecture & Fluent polish",
                "channelId": "UCabc",
                "channelTitle": "Lumiere Dev",
                "thumbnails": { "high": { "url": "https://i.ytimg.com/vi/abc/hqdefault.jpg" } }
              },
              "contentDetails": { "itemCount": 14 },
              "status": { "privacyStatus": "public" }
            }
          ]
        }
        """;

        string? capturedUrl = null;
        var handler = new StubHandler(req =>
        {
            capturedUrl = req.RequestUri?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        var auth = new StubApiKeyAuthService("AIzaTestKey123");
        var quota = new YouTubeQuotaTracker(new MemoryLocalStore());
        var svc = new YouTubeService(new StubFactory(handler), auth, new StubConfigService(), quota);

        YouTubePlaylistItem? meta = await svc.GetPlaylistMetadataAsync("PL1234567890");
        Assert.IsNotNull(meta);
        Assert.AreEqual("PL1234567890", meta.Id);
        Assert.AreEqual("WinUI 3 Deep Dives", meta.Title);
        Assert.AreEqual("Lumiere Dev", meta.ChannelTitle);
        Assert.AreEqual(14, meta.ItemCount);
        Assert.AreEqual("14 videos", meta.ItemCountText);
        Assert.AreEqual(1, quota.GetSnapshot().DefaultUnitsUsed);
        Assert.IsTrue(capturedUrl != null && capturedUrl.Contains("playlists?part=snippet,contentDetails,status&id=PL1234567890"));
    }

    private sealed class StubApiKeyAuthService(string apiKey) : IYouTubeAuthService
    {
        public event EventHandler<YouTubeAuthState>? AuthStateChanged { add { } remove { } }
        public YouTubeAuthState AuthState => YouTubeAuthState.SignedOut;
        public YouTubeUserProfile? CurrentUser => null;
        public bool IsSignedIn => false;
        public bool HasOAuthClientConfigured => false;
        public bool HasUserApiKey => !string.IsNullOrWhiteSpace(apiKey);
        public bool HasWriteScope => false;
        public string LastError => string.Empty;
        public IReadOnlyCollection<string> GrantedScopes => Array.Empty<string>();
        public string GetEffectiveClientId() => string.Empty;
        public string GetUserApiKey() => apiKey;
        public void SaveUserApiKey(string key) { }
        public void SaveOAuthCredentials(string clientId, string clientSecret) { }
        public YouTubeOAuthClientConfig? ParseClientSecretsJson(string json) => null;
        public void ClearCredentials() { }
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> SignInWithLoopbackPkceAsync(bool requestWriteScope, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> GetValidAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task RevokeAndSignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MemoryLocalStore : IYouTubeLocalStore
    {
        private YouTubeQuotaLedger _ledger = new();
        public IReadOnlyList<YouTubeWatchHistoryEntry> GetHistory() => Array.Empty<YouTubeWatchHistoryEntry>();
        public void RecordWatchProgress(YouTubeVideoItem video, int positionSeconds) { }
        public int GetResumeSeconds(string? videoId) => 0;
        public void ClearHistory() { }
        public IReadOnlyList<YouTubeVideoItem> GetLocalWatchLater() => Array.Empty<YouTubeVideoItem>();
        public bool IsInLocalWatchLater(string? videoId) => false;
        public bool ToggleLocalWatchLater(YouTubeVideoItem video) => false;
        public IReadOnlyCollection<string> GetHiddenVideoIds() => Array.Empty<string>();
        public void HideVideo(string videoId) { }
        public void ClearHiddenVideos() { }
        public IReadOnlyCollection<string> GetPinnedChannelIds() => Array.Empty<string>();
        public bool IsChannelPinned(string? channelId) => false;
        public bool ToggleChannelPin(string channelId) => false;
        public IReadOnlyList<string> GetRecentSearches() => Array.Empty<string>();
        public void AddRecentSearch(string query) { }
        public void ClearRecentSearches() { }
        public YouTubeQuotaLedger GetQuotaLedger() => _ledger;
        public void SaveQuotaLedger(YouTubeQuotaLedger ledger) => _ledger = ledger;
        public YouTubeHomeSnapshot? GetHomeSnapshot(string regionCode, TimeSpan maxAge) => null;
        public void SaveHomeSnapshot(YouTubeHomeSnapshot snapshot) { }
        public void ClearHomeSnapshot() { }
        public DateTimeOffset? GetEmbedUnavailableUntil(string baseUrl) => null;
        public void SetEmbedUnavailableUntil(string baseUrl, DateTimeOffset? untilUtc) { }
        public void WipeAllData() => _ledger = new();
    }

    [TestMethod]
    public void YouTubeService_CachePruning_RemovesExpiredAndOldestTo192_InsteadOfWipingAll()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var auth = new StubApiKeyAuthService("AIzaTestKey123");
        var quota = new YouTubeQuotaTracker(new MemoryLocalStore());
        var svc = new YouTubeService(new StubFactory(handler), auth, new StubConfigService(), quota);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        svc.SeedCacheForTest("expired_1", "v", now.AddMinutes(-5));
        for (int i = 0; i < 256; i++)
        {
            svc.SeedCacheForTest($"live_{i}", "v", now.AddMinutes(i + 10));
        }
        // Phase 1: expired entry evicted, all 256 live entries preserved.
        Assert.AreEqual(256, svc.CacheCount);
        Assert.IsFalse(svc.HasCacheKeyForTest("expired_1"));
        Assert.IsTrue(svc.HasCacheKeyForTest("live_0"));

        // Phase 2: 257th live entry prunes oldest down to 192 instead of wiping all.
        svc.SeedCacheForTest("live_256", "v", now.AddMinutes(300));
        Assert.AreEqual(192, svc.CacheCount);
        Assert.IsFalse(svc.HasCacheKeyForTest("live_0"));
        Assert.IsTrue(svc.HasCacheKeyForTest("live_256"));
    }

    [TestMethod]
    public void YouTubeLocalStore_EmbedUnavailableUntilUtc_PersistsExpiresAndClearsOnWipe()
    {
        string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"yt_cd_{Guid.NewGuid():N}.json");
        try
        {
            const string url = "https://trailblazer-99.github.io/Lumiere/embed/youtube.html";
            var store = new YouTubeLocalStore(tempPath);
            DateTimeOffset future = DateTimeOffset.UtcNow.AddHours(24);
            store.SetEmbedUnavailableUntil(url, future);
            store.FlushPendingWrites();

            var reloaded = new YouTubeLocalStore(tempPath);
            DateTimeOffset? loaded = reloaded.GetEmbedUnavailableUntil(url);
            Assert.IsNotNull(loaded);
            Assert.IsTrue(loaded.Value > DateTimeOffset.UtcNow.AddHours(23));

            reloaded.SetEmbedUnavailableUntil(url, null);
            reloaded.FlushPendingWrites();
            Assert.IsNull(new YouTubeLocalStore(tempPath).GetEmbedUnavailableUntil(url));

            reloaded.SetEmbedUnavailableUntil(url, future);
            reloaded.WipeAllData();
            Assert.IsNull(reloaded.GetEmbedUnavailableUntil(url));
        }
        finally
        {
            if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
        }
    }
}
