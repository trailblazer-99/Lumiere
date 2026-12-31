using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.ViewModels;

[TestClass]
public class YouTubeViewModelTests
{
    private sealed class ImmediateDispatcher : IUiDispatcherQueue
    {
        public bool HasThreadAccess => true;
        public bool TryEnqueue(Action action) { action(); return true; }
        public Task EnqueueAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> EnqueueAsync<T>(Func<T> func) => Task.FromResult(func());
        public Task<T> EnqueueAsync<T>(Func<Task<T>> func) => func();
    }

    private sealed class FakeAuth(bool isSignedIn = false) : IYouTubeAuthService
    {
        public event EventHandler<YouTubeAuthState>? AuthStateChanged { add { } remove { } }
        public YouTubeAuthState AuthState => isSignedIn ? YouTubeAuthState.SignedIn : YouTubeAuthState.SignedOut;
        public YouTubeUserProfile? CurrentUser => null;
        public bool IsSignedIn => isSignedIn;
        public bool HasOAuthClientConfigured => false;
        public bool HasUserApiKey => false;
        public bool HasWriteScope => false;
        public string LastError => string.Empty;
        public IReadOnlyCollection<string> GrantedScopes => [];
        public string GetEffectiveClientId() => string.Empty;
        public string GetUserApiKey() => string.Empty;
        public void SaveUserApiKey(string apiKey) { }
        public void SaveOAuthCredentials(string clientId, string clientSecret) { }
        public YouTubeOAuthClientConfig? ParseClientSecretsJson(string json) => null;
        public void ClearCredentials() { }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> SignInWithLoopbackPkceAsync(bool requestWriteScope, CancellationToken ct = default) => Task.FromResult(false);
        public Task<string?> GetValidAccessTokenAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task RevokeAndSignOutAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeQuota : IYouTubeQuotaTracker
    {
        public YouTubeQuotaSnapshot GetSnapshot() => new("2026-12-28", 1, 10000, 0, 100);
        public void RecordDefaultUnits(int units) { }
        public void RecordSearchCall() { }
        public bool CanPerformSearch() => true;
        public void ResetForSignOutOrWipe() { }
    }

    private sealed class FakeService : IYouTubeService
    {
        public YouTubeDataTier CurrentDataTier => YouTubeDataTier.ProxySignedOut;
        public IYouTubeQuotaTracker QuotaTracker { get; } = new FakeQuota();
        public List<YouTubeVideoItem> PopularItems { get; set; } = [new YouTubeVideoItem { Id = "dQw4w9WgXcQ", Title = "Live Video" }];
        public List<YouTubeChannelItem> Subscriptions { get; set; } = [];
        public Dictionary<string, List<YouTubeVideoItem>> ChannelShorts { get; } = new(StringComparer.Ordinal);
        public Task<IReadOnlyList<YouTubeCategoryItem>> GetVideoCategoriesAsync(string r, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<YouTubeCategoryItem>>(new[] { new YouTubeCategoryItem("0", "All") });
        public Task<YouTubePagedResult<YouTubeVideoItem>> GetPopularVideosAsync(string r, string? c = null, string? p = null, int m = 24, CancellationToken ct = default) =>
            Task.FromResult(new YouTubePagedResult<YouTubeVideoItem>(PopularItems));
        public Task<YouTubePagedResult<YouTubeSearchResultItem>> SearchAsync(string q, YouTubeSearchFilter f, string r, string? p = null, int m = 20, CancellationToken ct = default) =>
            Task.FromResult(new YouTubePagedResult<YouTubeSearchResultItem>([]));
        public Task<IReadOnlyList<YouTubeVideoItem>> GetVideosByIdsAsync(IEnumerable<string> ids, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<YouTubeVideoItem>>([]);
        public Task<YouTubeVideoItem?> GetVideoDetailsAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<YouTubeVideoItem?>(new YouTubeVideoItem { Id = id, Title = "Loaded" });
        public Task<YouTubeChannelItem?> GetChannelAsync(string? cid, string? h = null, CancellationToken ct = default) => Task.FromResult<YouTubeChannelItem?>(null);
        public Task<YouTubePagedResult<YouTubeVideoItem>> GetChannelVideosAsync(string cid, YouTubeChannelTab t, string? p = null, int m = 24, CancellationToken ct = default) =>
            Task.FromResult(new YouTubePagedResult<YouTubeVideoItem>(
                t == YouTubeChannelTab.Shorts && ChannelShorts.TryGetValue(cid, out var list) ? list : []));
        public Task<YouTubePagedResult<YouTubePlaylistItem>> GetChannelPlaylistsAsync(string cid, string? p = null, int m = 24, CancellationToken ct = default) => Task.FromResult(new YouTubePagedResult<YouTubePlaylistItem>([]));
        public Task<YouTubePlaylistItem?> GetPlaylistMetadataAsync(string pid, CancellationToken ct = default) => Task.FromResult<YouTubePlaylistItem?>(null);
        public Task<YouTubePagedResult<YouTubeVideoItem>> GetPlaylistVideosAsync(string pid, string? p = null, int m = 30, CancellationToken ct = default) => Task.FromResult(new YouTubePagedResult<YouTubeVideoItem>([]));
        public Task<YouTubePagedResult<YouTubeChannelItem>> GetMySubscriptionsAsync(string? p = null, int m = 50, CancellationToken ct = default) =>
            Task.FromResult(new YouTubePagedResult<YouTubeChannelItem>(Subscriptions));
        public Task<IReadOnlyList<YouTubeVideoItem>> GetSubscriptionsFeedAsync(IReadOnlyList<YouTubeChannelItem> ch, int cap, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<YouTubeVideoItem>>([]);
        public Task<YouTubePagedResult<YouTubePlaylistItem>> GetMyPlaylistsAsync(string? p = null, int m = 24, CancellationToken ct = default) => Task.FromResult(new YouTubePagedResult<YouTubePlaylistItem>([]));
        public Task<YouTubePagedResult<YouTubeCommentItem>> GetCommentThreadsAsync(string vid, bool nf = false, string? p = null, int m = 20, CancellationToken ct = default) => Task.FromResult(new YouTubePagedResult<YouTubeCommentItem>([]));
        public Task<IReadOnlyList<YouTubeCommentItem>> GetCommentRepliesAsync(string pid, int m = 20, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<YouTubeCommentItem>>([]);
        public Task<string?> GetMyVideoRatingAsync(string vid, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<bool> RateVideoAsync(string vid, string rating, CancellationToken ct = default) => Task.FromResult(false);
        public Task<string?> SubscribeToChannelAsync(string cid, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<bool> UnsubscribeAsync(string sid, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> AddVideoToPlaylistAsync(string pid, string vid, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> RemovePlaylistItemAsync(string piid, CancellationToken ct = default) => Task.FromResult(false);
        public Task<YouTubeCommentItem?> PostCommentAsync(string vid, string text, CancellationToken ct = default) => Task.FromResult<YouTubeCommentItem?>(null);
        public int ClearMemoryCacheCalls { get; private set; }
        public void ClearMemoryCache() => ClearMemoryCacheCalls++;
    }

    private sealed class FakeChat : IYouTubeLiveChatService
    {
        public event EventHandler<IReadOnlyList<YouTubeLiveChatMessage>>? MessagesReceived { add { } remove { } }
        public event EventHandler<string>? StatusChanged { add { } remove { } }
        public bool IsConnected => false;
        public Task StartAsync(string liveChatId, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public Task<bool> SendMessageAsync(string liveChatId, string text, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class StubSettings : ISettingsService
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

    [TestMethod]
    public async Task InitializeAsync_HydratesSnapshotAndLoadsHomeAndTogglesMode()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"yt_vm_{Guid.NewGuid():N}.json");
        try
        {
            var store = new YouTubeLocalStore(tempPath);
            var settings = new StubSettings();
            var svc = new FakeService();
            using var vm = new YouTubeViewModel(new FakeAuth(), svc, new FakeChat(), store, settings, new ImmediateDispatcher());

            await vm.InitializeAsync();
            Assert.AreEqual(1, vm.HomeVideos.Count);
            Assert.AreEqual("Live Video", vm.HomeVideos[0].Title);
            Assert.IsFalse(vm.IsInitializingAuth);

            vm.SetMode(YouTubeViewMode.Web);
            Assert.AreEqual(YouTubeViewMode.Web, settings.Current.YouTubePreferredMode);

            await vm.OpenVideoAsync("dQw4w9WgXcQ");
            Assert.AreEqual(YouTubeNativeViewKind.Watch, vm.ActiveView);
            Assert.IsTrue(vm.CanGoBackInternal);
            vm.NavigateBackInternal();
            Assert.AreEqual(YouTubeNativeViewKind.Home, vm.ActiveView);

            // Wave 1: soft sign-out preserves local Watch Later & history
            var item = new YouTubeVideoItem { Id = "abcdefghijk", Title = "Keep Me", DurationSeconds = 100 };
            vm.ToggleLocalWatchLater(item);
            await vm.SignOutSoftAsync();
            Assert.AreEqual(1, vm.LocalWatchLater.Count);

            // Wave 1: SaveApiKey clears stale Home snapshot
            store.SaveHomeSnapshot(new YouTubeHomeSnapshot { RegionCode = "auto", SavedAtUtc = DateTimeOffset.UtcNow, HomeVideos = [item] });
            vm.SaveApiKey("test-key");
            Assert.IsNull(store.GetHomeSnapshot("auto", TimeSpan.FromHours(6)));

            // Wave 1: AutoAdvanceUpNextAsync advances when AutoplayNext is on
            await vm.OpenVideoAsync("dQw4w9WgXcQ");
            vm.UpNextVideos.Add(item);
            vm.AutoplayNext = true;
            await vm.AutoAdvanceUpNextAsync();
            Assert.AreEqual("abcdefghijk", vm.CurrentWatchVideo?.Id);

            // Wave 1: null-safe YouTubeSearchResultItem helpers
            var chResult = new YouTubeSearchResultItem { Kind = YouTubeSearchType.Channel, Channel = new YouTubeChannelItem { Id = "UC1", Title = "Chan" } };
            Assert.IsTrue(chResult.IsChannel);
            Assert.IsFalse(chResult.IsVideo);
            Assert.AreEqual(string.Empty, chResult.VideoTitle);
            Assert.AreEqual("Chan", chResult.ChannelTitle);

            // Wave 3: HideVideo / HiddenVideosCount / ClearHiddenVideos + CaptionsOnly filter
            Assert.AreEqual(0, vm.HiddenVideosCount);
            vm.HideVideo(item);
            Assert.AreEqual(1, vm.HiddenVideosCount);
            Assert.AreEqual(1, vm.ClearHiddenVideos());
            Assert.AreEqual(0, vm.HiddenVideosCount);
            Assert.AreEqual(0, vm.ClearHiddenVideos());

            vm.SearchFilter = new YouTubeSearchFilter(CaptionsOnly: true);
            Assert.IsTrue(vm.SearchFilter.CaptionsOnly);

            // Optimization pass: ClearMemoryCache preserves local Watch Later while clearing service cache
            int beforeClear = vm.LocalWatchLater.Count;
            int beforeClearCalls = svc.ClearMemoryCacheCalls;
            vm.ClearMemoryCache();
            Assert.AreEqual(beforeClearCalls + 1, svc.ClearMemoryCacheCalls);
            Assert.AreEqual(beforeClear, vm.LocalWatchLater.Count);

            // Optimization pass: MaxPagedItems (200) prevents runaway paging
            Assert.AreEqual(200, YouTubeViewModel.MaxPagedItems);
            while (vm.HomeVideos.Count < YouTubeViewModel.MaxPagedItems)
            {
                vm.HomeVideos.Add(new YouTubeVideoItem { Id = $"vid_{vm.HomeVideos.Count:D4}", Title = "Item" });
            }
            vm.HasMoreHome = true;
            await vm.LoadMoreHomeAsync();
            Assert.AreEqual(YouTubeViewModel.MaxPagedItems, vm.HomeVideos.Count);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [TestMethod]
    public async Task LoadHomeAsync_PersonalizesRankAndPopulatesShelves()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"yt_vm_pers_{Guid.NewGuid():N}.json");
        try
        {
            var store = new YouTubeLocalStore(tempPath);
            store.RecordWatchProgress(new YouTubeVideoItem
            {
                Id = "vid_inprog1",
                Title = "WinUI Shader Deep Dive",
                ChannelId = "UC_SUB_ONE",
                DurationSeconds = 600
            }, positionSeconds: 240);
            store.RecordWatchProgress(new YouTubeVideoItem
            {
                Id = "vid_done001",
                Title = "Already Finished",
                ChannelId = "UC_OTHER",
                DurationSeconds = 200
            }, positionSeconds: 198);

            var svc = new FakeService
            {
                PopularItems =
                [
                    new YouTubeVideoItem { Id = "vid_done001", Title = "Already Finished", ChannelId = "UC_OTHER", DurationSeconds = 200 },
                    new YouTubeVideoItem { Id = "vid_generic", Title = "Random Viral Clip", ChannelId = "UC_RANDOM", DurationSeconds = 180 },
                    new YouTubeVideoItem { Id = "vid_match01", Title = "WinUI Tips and Tricks", ChannelId = "UC_SUB_ONE", DurationSeconds = 300 }
                ]
            };

            using var vm = new YouTubeViewModel(new FakeAuth(), svc, new FakeChat(), store, new StubSettings(), new ImmediateDispatcher());
            vm.SubscriptionChannels.Add(new YouTubeChannelItem { Id = "UC_SUB_ONE", Title = "Sub Creator" });
            vm.SubscriptionVideos.Add(new YouTubeVideoItem { Id = "vid_subfeed", Title = "Fresh Sub Upload", ChannelId = "UC_SUB_ONE", DurationSeconds = 400 });
            vm.RefreshLocalCollections();

            await vm.LoadHomeAsync(forceRefresh: true, categoryId: "0");

            Assert.IsTrue(vm.IsHomePersonalized);
            Assert.AreEqual("Recommended for you", vm.HomeGridHeading);
            Assert.AreEqual("vid_match01", vm.HomeVideos[0].Id);
            Assert.AreEqual("vid_done001", vm.HomeVideos[^1].Id);
            Assert.AreEqual(1, vm.ContinueWatching.Count);
            Assert.AreEqual("vid_inprog1", vm.ContinueWatching[0].VideoId);
            Assert.AreEqual(1, vm.HomeSubscriptionShelf.Count);
            Assert.AreEqual("vid_subfeed", vm.HomeSubscriptionShelf[0].Id);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [TestMethod]
    public async Task OpenShortsAsync_FetchesAndInterleavesUushShortsFromSubscribedChannels()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"yt_vm_shorts_{Guid.NewGuid():N}.json");
        try
        {
            var store = new YouTubeLocalStore(tempPath);
            var svc = new FakeService
            {
                Subscriptions =
                [
                    new YouTubeChannelItem { Id = "UC_CHAN_A", Title = "Creator A" },
                    new YouTubeChannelItem { Id = "UC_CHAN_B", Title = "Creator B" }
                ]
            };
            svc.ChannelShorts["UC_CHAN_A"] =
            [
                new YouTubeVideoItem { Id = "short_a1_01", Title = "A1", ChannelId = "UC_CHAN_A", DurationSeconds = 30, IsShort = true },
                new YouTubeVideoItem { Id = "short_a2_02", Title = "A2", ChannelId = "UC_CHAN_A", DurationSeconds = 45, IsShort = true },
                new YouTubeVideoItem { Id = "long_a_0003", Title = "Not Short", ChannelId = "UC_CHAN_A", DurationSeconds = 600, IsShort = false }
            ];
            svc.ChannelShorts["UC_CHAN_B"] =
            [
                new YouTubeVideoItem { Id = "short_b1_01", Title = "B1", ChannelId = "UC_CHAN_B", DurationSeconds = 25, IsShort = true },
                new YouTubeVideoItem { Id = "short_b2_02", Title = "B2", ChannelId = "UC_CHAN_B", DurationSeconds = 40, IsShort = true }
            ];

            using var vm = new YouTubeViewModel(new FakeAuth(isSignedIn: true), svc, new FakeChat(), store, new StubSettings(), new ImmediateDispatcher());
            await vm.OpenShortsAsync();

            Assert.AreEqual(4, vm.ShortsFeed.Count);
            Assert.AreEqual("short_a1_01", vm.ShortsFeed[0].Id);
            Assert.AreEqual("short_b1_01", vm.ShortsFeed[1].Id);
            Assert.AreEqual("short_a2_02", vm.ShortsFeed[2].Id);
            Assert.AreEqual("short_b2_02", vm.ShortsFeed[3].Id);
            StringAssert.Contains(vm.ShortsSourceLabel, "UUSH");
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
