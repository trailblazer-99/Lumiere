using System.Collections.Generic;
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
public sealed class TwitchLiveMonitorServiceTests
{
    [TestMethod]
    public async Task CheckOnce_SilentSeedsFirstPoll_DiffsAndCapsAtMaxThreeToasts()
    {
        var appSettings = new AppSettings { TwitchGoLiveNotificationsEnabled = true };
        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Current).Returns(appSettings);

        var auth = new Mock<ITwitchAuthService>();
        auth.SetupGet(a => a.IsSignedIn).Returns(true);
        auth.SetupGet(a => a.CurrentUser).Returns(new TwitchUserProfile { Id = "u1", Login = "me", DisplayName = "Me" });

        var currentLive = new List<TwitchStreamItem>
        {
            new() { Id = "s1", UserLogin = "a", UserName = "A", GameName = "Chess" }
        };
        var api = new Mock<ITwitchService>();
        api.Setup(a => a.GetFollowedLiveStreamsAsync("u1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new TwitchHelixResponse<TwitchStreamItem> { Data = [.. currentLive] });

        var shell = new Mock<IShellNotificationService>();
        var emitted = new List<string>();
        using var monitor = new TwitchLiveMonitorService(
            auth.Object,
            api.Object,
            settings.Object,
            shell.Object,
            (login, _, _, _) =>
            {
                emitted.Add(login);
                return true;
            });

        // First poll seeds silently
        Assert.AreEqual(0, await monitor.CheckOnceAsync());
        Assert.IsEmpty(emitted);

        // Second poll adds 4 newly-live streams -> emits max 3
        currentLive.Add(new TwitchStreamItem { Id = "s2", UserLogin = "b", UserName = "B" });
        currentLive.Add(new TwitchStreamItem { Id = "s3", UserLogin = "c", UserName = "C" });
        currentLive.Add(new TwitchStreamItem { Id = "s4", UserLogin = "d", UserName = "D" });
        currentLive.Add(new TwitchStreamItem { Id = "s5", UserLogin = "e", UserName = "E" });

        Assert.AreEqual(TwitchLiveMonitorService.MaxToastsPerPoll, await monitor.CheckOnceAsync());
        Assert.HasCount(TwitchLiveMonitorService.MaxToastsPerPoll, emitted);

        // Disabled setting emits nothing
        appSettings.TwitchGoLiveNotificationsEnabled = false;
        Assert.AreEqual(0, await monitor.CheckOnceAsync());
    }

    [TestMethod]
    public async Task CheckOnce_RespectsMutedChannelsAndPinnedOnlySetting()
    {
        var appSettings = new AppSettings
        {
            TwitchGoLiveNotificationsEnabled = true,
            TwitchNotifyPinnedOnly = true
        };
        var settings = new Mock<ISettingsService>();
        settings.SetupGet(s => s.Current).Returns(appSettings);

        var auth = new Mock<ITwitchAuthService>();
        auth.SetupGet(a => a.IsSignedIn).Returns(true);
        auth.SetupGet(a => a.CurrentUser).Returns(new TwitchUserProfile { Id = "u1", Login = "me", DisplayName = "Me" });

        var currentLive = new List<TwitchStreamItem>();
        var api = new Mock<ITwitchService>();
        api.Setup(a => a.GetFollowedLiveStreamsAsync("u1", null, 100, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new TwitchHelixResponse<TwitchStreamItem> { Data = [.. currentLive] });

        var store = new Mock<ITwitchLocalStore>();
        store.Setup(s => s.IsPinned("pinned_ok")).Returns(true);
        store.Setup(s => s.IsPinned("pinned_muted")).Returns(true);
        store.Setup(s => s.IsNotificationMuted("pinned_muted")).Returns(true);

        var shell = new Mock<IShellNotificationService>();
        var emitted = new List<string>();
        using var monitor = new TwitchLiveMonitorService(
            auth.Object,
            api.Object,
            settings.Object,
            shell.Object,
            (login, _, _, _) =>
            {
                emitted.Add(login);
                return true;
            },
            store.Object);

        // Seed empty
        Assert.AreEqual(0, await monitor.CheckOnceAsync());

        currentLive.Add(new TwitchStreamItem { Id = "1", UserLogin = "unpinned", UserName = "Unpinned" });
        currentLive.Add(new TwitchStreamItem { Id = "2", UserLogin = "pinned_muted", UserName = "Muted" });
        currentLive.Add(new TwitchStreamItem { Id = "3", UserLogin = "pinned_ok", UserName = "OK" });

        Assert.AreEqual(1, await monitor.CheckOnceAsync());
        CollectionAssert.AreEqual(new[] { "pinned_ok" }, emitted);
    }
}
