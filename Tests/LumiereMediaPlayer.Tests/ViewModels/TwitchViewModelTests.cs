using System;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.ViewModels;

[TestClass]
public sealed class TwitchViewModelTests
{
    private sealed class SyncDispatcherQueue : IUiDispatcherQueue
    {
        public bool HasThreadAccess => true;
        public bool TryEnqueue(Action callback)
        {
            callback();
            return true;
        }
        public Task EnqueueAsync(Action callback)
        {
            callback();
            return Task.CompletedTask;
        }
        public Task<T> EnqueueAsync<T>(Func<T> callback) => Task.FromResult(callback());
        public Task<T> EnqueueAsync<T>(Func<Task<T>> callback) => callback();
    }

    private static (TwitchViewModel Vm, Mock<ITwitchAuthService> Auth, Mock<ITwitchService> Api, Mock<ITwitchChatService> Chat, Mock<ISettingsService> Settings) CreateVm(bool signedIn = true)
    {
        var appSettings = new AppSettings { TwitchPreferredMode = TwitchViewMode.Native };
        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Current).Returns(appSettings);

        var auth = new Mock<ITwitchAuthService>();
        auth.SetupGet(a => a.HasClientId).Returns(true);
        auth.SetupGet(a => a.IsSignedIn).Returns(signedIn);
        auth.SetupGet(a => a.AuthState).Returns(signedIn ? TwitchAuthState.SignedIn : TwitchAuthState.SignedOut);
        auth.SetupGet(a => a.CurrentUser).Returns(signedIn ? new TwitchUserProfile { Id = "1", Login = "tester", DisplayName = "Tester" } : null);
        auth.Setup(a => a.InitializeAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var api = new Mock<ITwitchService>();
        api.Setup(a => a.GetTopLiveStreamsAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchStreamItem>
            {
                Data = [new TwitchStreamItem { Id = "10", UserId = "20", UserLogin = "shroud", UserName = "shroud", Title = "Live!" }]
            });
        api.Setup(a => a.GetUsersByIdsAsync(It.IsAny<System.Collections.Generic.IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new TwitchUserProfile { Id = "20", Login = "shroud", DisplayName = "shroud", ProfileImageUrl = "https://img/shroud.png" }]);
        api.Setup(a => a.GetVideosAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchVideoItem>());
        api.Setup(a => a.GetClipsAsync(It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<DateTimeOffset?>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchClipItem>());
        api.Setup(a => a.GetMetrics()).Returns(new TwitchServiceMetrics(0, 0, 0, null));

        var chat = new Mock<ITwitchChatService>();
        chat.Setup(c => c.DisconnectAsync()).Returns(Task.CompletedTask);
        chat.Setup(c => c.ConnectToChannelAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var vm = new TwitchViewModel(auth.Object, api.Object, chat.Object, settings.Object, new SyncDispatcherQueue());
        return (vm, auth, api, chat, settings);
    }

    [TestMethod]
    public void RequestAndCommitModeSwitch_PersistsPreferredMode()
    {
        var (vm, _, _, _, settings) = CreateVm();
        TwitchViewMode? requested = null;
        vm.ModeSwitchRequested += (_, m) => requested = m;

        vm.RequestModeSwitch(TwitchViewMode.Web);
        Assert.AreEqual(TwitchViewMode.Web, requested);

        vm.CommitMode(TwitchViewMode.Web);
        Assert.IsTrue(vm.IsWebMode);
        Assert.AreEqual(TwitchViewMode.Web, settings.Object.Current.TwitchPreferredMode);
        settings.Verify(s => s.Save(), Times.Once);

        vm.Dispose();
    }

    [TestMethod]
    public async Task NavigateToUnsupportedRoute_SetsHandoffNoticeAndFallsBackToLive()
    {
        var (vm, _, _, _, _) = CreateVm();
        await vm.NavigateToRouteAsync(new TwitchRoute(
            TwitchRouteKind.UnsupportedWebOnly,
            UnsupportedReason: "Drops inventory is Web only."));

        Assert.IsTrue(vm.HasHandoffNotice);
        Assert.AreEqual("Drops inventory is Web only.", vm.HandoffNotice);
        Assert.AreEqual(TwitchNativeViewKind.Live, vm.ActiveNativeView);
        vm.Dispose();
    }

    [TestMethod]
    public async Task OpenChannelAndPopBack_RestoresPreviousView()
    {
        var (vm, _, _, _, _) = CreateVm();
        await vm.InitializeAsync();
        await vm.OpenChannelAsync("shroud", "shroud");
        Assert.IsTrue(vm.IsWatchChannelView);
        Assert.IsTrue(vm.CanNativeGoBack);

        bool popped = await vm.PopNativeBackStackAsync();
        Assert.IsTrue(popped);
        Assert.IsTrue(vm.IsLiveView);
        vm.Dispose();
    }

    [TestMethod]
    public void ChatMessages_BoundedAtMaxChatMessages()
    {
        var (vm, _, _, chat, _) = CreateVm();
        for (int i = 0; i < TwitchViewModel.MaxChatMessages + 25; i++)
        {
            chat.Raise(c => c.MessageReceived += null, chat.Object, new TwitchChatMessage
            {
                MessageId = i.ToString(),
                ChatterUserName = "user",
                RawText = $"msg {i}"
            });
        }

        Assert.HasCount(TwitchViewModel.MaxChatMessages, vm.ChatMessages);
        Assert.AreEqual("msg 25", vm.ChatMessages[0].RawText);
        vm.Dispose();
    }

    [TestMethod]
    public void Dispose_DetachesServiceEvents()
    {
        var (vm, _, _, chat, _) = CreateVm();
        vm.Dispose();

        chat.Raise(c => c.MessageReceived += null, chat.Object, new TwitchChatMessage
        {
            MessageId = "after",
            ChatterUserName = "user",
            RawText = "should not append"
        });

        Assert.HasCount(0, vm.ChatMessages);
    }

    [TestMethod]
    public async Task FiltersAndResetFilters_UpdateActiveFilterCount()
    {
        var (vm, _, _, _, _) = CreateVm();
        Assert.AreEqual(0, vm.ActiveFilterCount);

        vm.SetLanguageFilter("en");
        vm.SetSearchLiveOnly(true);
        vm.SetCompactCards(true);
        Assert.AreEqual(3, vm.ActiveFilterCount);
        Assert.IsTrue(vm.HasActiveFilters);

        await vm.ResetFiltersAsync();
        Assert.AreEqual(0, vm.ActiveFilterCount);
        Assert.IsFalse(vm.HasActiveFilters);
        vm.Dispose();
    }

    [TestMethod]
    public void RecordRecentSearch_DeduplicatesAndCapsAtMax()
    {
        var (vm, _, _, _, settings) = CreateVm();
        for (int i = 0; i < TwitchViewModel.MaxRecentSearches + 4; i++)
        {
            vm.RecordRecentSearch($"query-{i}");
        }
        vm.RecordRecentSearch("QUERY-5");

        var list = settings.Object.Current.TwitchRecentSearches;
        Assert.HasCount(TwitchViewModel.MaxRecentSearches, list);
        Assert.AreEqual("QUERY-5", list[0]);

        vm.RemoveRecentSearch("query-5");
        Assert.HasCount(TwitchViewModel.MaxRecentSearches - 1, list);
        vm.Dispose();
    }

    [TestMethod]
    public async Task LoadFollowedStreams_PaginatesBeyond100Channels()
    {
        var (vm, _, api, _, _) = CreateVm();
        api.Setup(a => a.GetFollowedLiveStreamsAsync("1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchStreamItem>());
        api.Setup(a => a.GetFollowedChannelsAsync("1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchFollowedChannel>
            {
                Data = [new TwitchFollowedChannel { BroadcasterId = "10", BroadcasterLogin = "chan10", BroadcasterName = "Chan10" }],
                Pagination = new TwitchPagination { Cursor = "page2" }
            });
        api.Setup(a => a.GetFollowedChannelsAsync("1", "page2", 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchFollowedChannel>
            {
                Data = [new TwitchFollowedChannel { BroadcasterId = "20", BroadcasterLogin = "chan20", BroadcasterName = "Chan20" }]
            });
        api.Setup(a => a.GetUsersByIdsAsync(It.IsAny<System.Collections.Generic.IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        await vm.SelectNavSectionAsync(TwitchNativeViewKind.Following);
        Assert.HasCount(2, vm.OfflineFollowedChannels);
        vm.Dispose();
    }

    [TestMethod]
    public async Task ModerationAndReply_UpdateChatMessagesAndSendReplyId()
    {
        var (vm, _, _, chat, _) = CreateVm();
        await vm.OpenChannelAsync("shroud", "shroud", broadcasterId: "20");

        var incoming = new TwitchChatMessage { MessageId = "m1", ChatterUserId = "u1", ChatterUserLogin = "alice", ChatterUserName = "Alice", RawText = "hi" };
        chat.Raise(c => c.MessageReceived += null, chat.Object, incoming);
        Assert.HasCount(1, vm.ActiveChatterLogins);

        vm.SetReplyTarget(incoming);
        chat.Setup(c => c.SendMessageAsync("20", "hey", "m1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, string.Empty));
        await vm.SendChatMessageAsync("hey");
        chat.Verify(c => c.SendMessageAsync("20", "hey", "m1", It.IsAny<CancellationToken>()), Times.Once);
        Assert.IsNull(vm.ReplyTargetMessage);

        TwitchChatMessage? updated = null;
        vm.ChatMessageUpdated += (_, m) => updated = m;
        chat.Raise(c => c.ModerationReceived += null, chat.Object, new TwitchChatModerationEvent(TwitchChatModerationKind.MessageDeleted, MessageId: "m1"));
        Assert.IsTrue(incoming.IsDeleted);
        Assert.AreSame(incoming, updated);
        vm.Dispose();
    }

    [TestMethod]
    public async Task OpenChannelAsync_ClearsStaleChannelMediaBeforeHydration()
    {
        var (vm, _, api, _, _) = CreateVm();
        vm.ChannelVideos.Add(new TwitchVideoItem { Id = "v1", Title = "Old VOD" });
        vm.ChannelClips.Add(new TwitchClipItem { Id = "c1", Title = "Old Clip" });
        vm.ChatRoomModeBadges.Add("Slow 30s");
        api.Setup(a => a.GetUserByLoginAsync("missing", It.IsAny<CancellationToken>()))
            .ReturnsAsync((TwitchUserProfile?)null);

        await vm.OpenChannelAsync("missing", "Missing");

        Assert.HasCount(0, vm.ChannelVideos);
        Assert.HasCount(0, vm.ChannelClips);
        Assert.HasCount(0, vm.ChatRoomModeBadges);
        vm.Dispose();
    }

    [TestMethod]
    public async Task OpenVideoAndClip_ClearStaleChannelMetadata()
    {
        var (vm, _, _, _, _) = CreateVm();
        vm.WatchBroadcasterAvatarUrl = "https://img/old.png";
        vm.WatchDescription = "Old bio";
        vm.WatchTags.Add("FPS");
        vm.ChannelVideos.Add(new TwitchVideoItem { Id = "v0", Title = "Old VOD" });
        vm.ChannelClips.Add(new TwitchClipItem { Id = "c0", Title = "Old Clip" });

        await vm.OpenVideoAsync(new TwitchVideoItem { Id = "v1", UserId = "20", UserLogin = "shroud", UserName = "shroud", Title = "VOD 1" });
        Assert.AreEqual(string.Empty, vm.WatchBroadcasterAvatarUrl);
        Assert.AreEqual(string.Empty, vm.WatchDescription);
        Assert.HasCount(0, vm.WatchTags);
        Assert.HasCount(0, vm.ChannelVideos);
        Assert.HasCount(0, vm.ChannelClips);

        vm.WatchBroadcasterAvatarUrl = "https://img/old2.png";
        vm.WatchDescription = "Old bio 2";
        vm.WatchTags.Add("RPG");
        await vm.OpenClipAsync(new TwitchClipItem { Id = "c1", BroadcasterId = "20", BroadcasterName = "shroud", Title = "Clip 1" });
        Assert.AreEqual(string.Empty, vm.WatchBroadcasterAvatarUrl);
        Assert.AreEqual(string.Empty, vm.WatchDescription);
        Assert.HasCount(0, vm.WatchTags);
        vm.Dispose();
    }

    [TestMethod]
    public async Task NavigateToCategoryRoute_UpdatesCurrentRoute()
    {
        var (vm, _, api, _, _) = CreateVm();
        api.Setup(a => a.GetCategoryByNameAsync("Valorant", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchCategoryItem { Id = "516575", Name = "VALORANT" });

        await vm.NavigateToRouteAsync(new TwitchRoute(TwitchRouteKind.Category, CategoryDisplayName: "Valorant"));

        Assert.IsNotNull(vm.CurrentRoute);
        Assert.AreEqual(TwitchRouteKind.Category, vm.CurrentRoute.Kind);
        Assert.AreEqual("516575", vm.CurrentRoute.CategorySlugOrId);
        Assert.AreEqual("VALORANT", vm.CurrentRoute.CategoryDisplayName);
        vm.Dispose();
    }

    [TestMethod]
    public async Task SwitchVodTypeAndClipRange_DiscardOutOfOrderResponses()
    {
        var (vm, _, api, _, _) = CreateVm();
        vm.WatchBroadcasterId = "20";

        var oldVodTcs = new TaskCompletionSource<TwitchHelixResponse<TwitchVideoItem>>();
        var newVodTcs = new TaskCompletionSource<TwitchHelixResponse<TwitchVideoItem>>();
        api.Setup(a => a.GetVideosAsync("20", "archive", null, 16, It.IsAny<CancellationToken>())).Returns(oldVodTcs.Task);
        api.Setup(a => a.GetVideosAsync("20", "highlight", null, 16, It.IsAny<CancellationToken>())).Returns(newVodTcs.Task);

        Task firstVod = vm.SwitchVodTypeAsync("archive");
        Task secondVod = vm.SwitchVodTypeAsync("highlight");
        newVodTcs.SetResult(new TwitchHelixResponse<TwitchVideoItem> { Data = [new TwitchVideoItem { Id = "new", Title = "New Highlight" }] });
        await secondVod;
        oldVodTcs.SetResult(new TwitchHelixResponse<TwitchVideoItem> { Data = [new TwitchVideoItem { Id = "old", Title = "Old Archive" }] });
        await firstVod;

        Assert.HasCount(1, vm.ChannelVideos);
        Assert.AreEqual("new", vm.ChannelVideos[0].Id);

        var oldClipTcs = new TaskCompletionSource<TwitchHelixResponse<TwitchClipItem>>();
        var newClipTcs = new TaskCompletionSource<TwitchHelixResponse<TwitchClipItem>>();
        int clipCall = 0;
        api.Setup(a => a.GetClipsAsync("20", null, null, 16, It.IsAny<DateTimeOffset?>(), It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Interlocked.Increment(ref clipCall) == 1 ? oldClipTcs.Task : newClipTcs.Task);

        Task firstClip = vm.SwitchClipRangeAsync(TwitchClipTimeRange.Last24Hours);
        Task secondClip = vm.SwitchClipRangeAsync(TwitchClipTimeRange.All);
        newClipTcs.SetResult(new TwitchHelixResponse<TwitchClipItem> { Data = [new TwitchClipItem { Id = "clip-new", Title = "New Clip" }] });
        await secondClip;
        oldClipTcs.SetResult(new TwitchHelixResponse<TwitchClipItem> { Data = [new TwitchClipItem { Id = "clip-old", Title = "Old Clip" }] });
        await firstClip;

        Assert.HasCount(1, vm.ChannelClips);
        Assert.AreEqual("clip-new", vm.ChannelClips[0].Id);
        vm.Dispose();
    }

    [TestMethod]
    public async Task SignOutAsync_ClearsSessionEmotesChatRoomAndMultiStreamState()
    {
        var (vm, _, _, _, _) = CreateVm();
        vm.EmotePickerItems.Add(new TwitchEmotePickerItem("25", "Kappa", "https://img/kappa.png", "Global"));
        vm.EmotePickerRequiresReauth = true;
        vm.ChatRoomModeBadges.Add("Sub-only");
        vm.ActiveChatterLogins.Add("alice");
        vm.SetReplyTarget(new TwitchChatMessage { MessageId = "m1", ChatterUserName = "Alice", RawText = "hi" });
        vm.AddToMultiStream(new TwitchStreamItem { UserId = "1", UserLogin = "a", UserName = "A" });
        vm.AddToMultiStream(new TwitchStreamItem { UserId = "2", UserLogin = "b", UserName = "B" });

        await vm.SignOutAsync();

        Assert.HasCount(0, vm.EmotePickerItems);
        Assert.IsFalse(vm.EmotePickerRequiresReauth);
        Assert.HasCount(0, vm.ChatRoomModeBadges);
        Assert.HasCount(0, vm.ActiveChatterLogins);
        Assert.IsNull(vm.ReplyTargetMessage);
        Assert.HasCount(0, vm.MultiStreamSlots);
        Assert.AreEqual(TwitchMultiStreamMode.Single, vm.MultiStreamMode);
        vm.Dispose();
    }

    [TestMethod]
    public async Task Personalization_BlockedChatEmoteSortAndTheaterPersistence_Work()
    {
        var (vm, auth, api, chat, settings) = CreateVm();
        auth.Setup(a => a.HasScope("user:read:blocked_users")).Returns(true);
        auth.Setup(a => a.HasScope("user:read:moderated_channels")).Returns(true);
        api.Setup(a => a.GetBlockedUsersAsync("1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((new System.Collections.Generic.HashSet<string> { "blocked-u" }, false));
        api.Setup(a => a.GetModeratedChannelsAsync("1", It.IsAny<CancellationToken>()))
            .ReturnsAsync((new System.Collections.Generic.HashSet<string> { "20" }, false));
        api.Setup(a => a.GetFollowedLiveStreamsAsync("1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchStreamItem>
            {
                Data = [new TwitchStreamItem { Id = "s1", UserId = "20", UserLogin = "shroud", UserName = "shroud", GameId = "g1", GameName = "Valorant", Language = "en" }]
            });
        api.Setup(a => a.GetFollowedChannelsAsync("1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchFollowedChannel>
            {
                Data = [new TwitchFollowedChannel { BroadcasterId = "20", BroadcasterLogin = "shroud", BroadcasterName = "shroud", FollowedAt = DateTimeOffset.UtcNow.AddDays(-400) }]
            });
        api.Setup(a => a.GetTopLiveStreamsAsync("g1", null, 8, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchHelixResponse<TwitchStreamItem>
            {
                Data =
                [
                    new TwitchStreamItem { Id = "s1", UserId = "20", UserLogin = "shroud", UserName = "shroud", GameId = "g1", GameName = "Valorant", ViewerCount = 5000 },
                    new TwitchStreamItem { Id = "s2", UserId = "30", UserLogin = "other", UserName = "Other", GameId = "g1", GameName = "Valorant", ViewerCount = 2000 }
                ]
            });

        var localStore = new Mock<ITwitchLocalStore>();
        localStore.Setup(s => s.GetBookmarks()).Returns([]);
        localStore.Setup(s => s.GetRecentWatches()).Returns([]);
        localStore.Setup(s => s.GetEmoteUsageCounts()).Returns(new System.Collections.Generic.Dictionary<string, int> { ["Kappa"] = 5 });
        bool savedTheater = false;
        localStore.Setup(s => s.TryGetChannelTheaterPreference("shroud", out savedTheater)).Returns(false);
        api.Setup(a => a.GetUserEmotesAsync("1", "20", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TwitchEmoteListResult(
            [
                new TwitchEmotePickerItem("1", "Zebra", "https://img/z.png", "Global"),
                new TwitchEmotePickerItem("2", "SubEmote", "https://img/s.png", "Your Emotes"),
                new TwitchEmotePickerItem("3", "Kappa", "https://img/k.png", "Global")
            ], false));

        var vm2 = new TwitchViewModel(auth.Object, api.Object, chat.Object, settings.Object, new SyncDispatcherQueue(), localStore.Object);
        await vm2.InitializeAsync();
        await vm2.SelectNavSectionAsync(TwitchNativeViewKind.Following);
        await vm2.OpenChannelAsync("shroud", "shroud", broadcasterId: "20");
        Assert.IsTrue(vm2.WatchIsModerator);
        Assert.IsTrue(vm2.WatchFollowRelationshipText.StartsWith("Following ·", StringComparison.Ordinal));

        chat.Raise(c => c.MessageReceived += null, chat.Object, new TwitchChatMessage { MessageId = "b1", ChatterUserId = "blocked-u", ChatterUserName = "Bad", RawText = "spam" });
        chat.Raise(c => c.MessageReceived += null, chat.Object, new TwitchChatMessage { MessageId = "g1", ChatterUserId = "good-u", ChatterUserName = "Good", RawText = "hello" });
        Assert.HasCount(1, vm2.ChatMessages);
        Assert.AreEqual("g1", vm2.ChatMessages[0].MessageId);

        vm2.ToggleTheaterMode();
        localStore.Verify(s => s.SetChannelTheaterPreference("shroud", true), Times.Once);

        await vm2.LoadEmotePickerAsync(forceRefresh: true);
        Assert.AreEqual("Kappa", vm2.EmotePickerItems[0].Name);
        Assert.AreEqual("SubEmote", vm2.EmotePickerItems[1].Name);

        vm2.Dispose();
        vm.Dispose();
    }
}
