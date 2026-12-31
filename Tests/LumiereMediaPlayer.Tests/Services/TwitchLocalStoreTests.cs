using System;
using System.IO;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public sealed class TwitchLocalStoreTests
{
    [TestMethod]
    public void TogglePin_PersistsCaseInsensitively()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumiere_twitch_store_{Guid.NewGuid():N}.json");
        try
        {
            var store = new TwitchLocalStore(path);
            Assert.IsFalse(store.IsPinned("shroud"));
            Assert.IsTrue(store.TogglePin("Shroud"));
            Assert.IsTrue(store.IsPinned("shroud"));
            store.FlushPendingWrites();

            // Reload from disk to verify atomic persistence
            var reloaded = new TwitchLocalStore(path);
            Assert.IsTrue(reloaded.IsPinned("SHROUD"));
            Assert.IsFalse(reloaded.TogglePin("shroud"));
            Assert.IsFalse(reloaded.IsPinned("shroud"));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void Bookmarks_DeduplicateCapAt50AndDelete()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumiere_twitch_bm_{Guid.NewGuid():N}.json");
        try
        {
            var store = new TwitchLocalStore(path);
            for (int i = 0; i < TwitchLocalStore.MaxBookmarks + 6; i++)
            {
                store.SaveBookmark(new TwitchVodBookmark(
                    VideoId: $"v{i}",
                    ChannelLogin: "chan",
                    Title: $"VOD {i}",
                    ThumbnailUrl: "",
                    TimestampSeconds: i * 10,
                    SavedAtUtc: DateTimeOffset.UtcNow));
            }

            Assert.HasCount(TwitchLocalStore.MaxBookmarks, store.GetBookmarks());
            Assert.AreEqual($"v{TwitchLocalStore.MaxBookmarks + 5}", store.GetBookmarks()[0].VideoId);

            // Deduplicate existing video ID and move to top
            store.SaveBookmark(new TwitchVodBookmark("v20", "chan", "Updated", "", 999, DateTimeOffset.UtcNow));
            Assert.HasCount(TwitchLocalStore.MaxBookmarks, store.GetBookmarks());
            Assert.AreEqual("v20", store.GetBookmarks()[0].VideoId);
            Assert.AreEqual(999, store.GetBookmarks()[0].TimestampSeconds);

            store.RemoveBookmark("v20");
            Assert.HasCount(TwitchLocalStore.MaxBookmarks - 1, store.GetBookmarks());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void PersonalizationData_RecentWatchesMuteTheaterAndEmotes_PersistAndCap()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumiere_twitch_pers_{Guid.NewGuid():N}.json");
        try
        {
            var store = new TwitchLocalStore(path);
            for (int i = 0; i < TwitchLocalStore.MaxRecentWatches + 4; i++)
            {
                store.RecordRecentWatch(new TwitchRecentWatchEntry(
                    nameof(TwitchRouteKind.Channel),
                    $"chan{i}",
                    $"chan{i}",
                    $"Chan {i}",
                    $"Title {i}",
                    "Valorant",
                    "",
                    DateTimeOffset.UtcNow));
            }
            Assert.HasCount(TwitchLocalStore.MaxRecentWatches, store.GetRecentWatches());
            Assert.AreEqual($"chan{TwitchLocalStore.MaxRecentWatches + 3}", store.GetRecentWatches()[0].TargetId);

            Assert.IsTrue(store.ToggleNotificationMute("Shroud"));
            store.SetChannelTheaterPreference("Shroud", true);
            store.RecordEmoteUsage("Kappa");
            store.RecordEmoteUsage("Kappa");
            store.RecordEmoteUsage("PogChamp");
            store.FlushPendingWrites();

            var reloaded = new TwitchLocalStore(path);
            Assert.IsTrue(reloaded.IsNotificationMuted("shroud"));
            Assert.IsTrue(reloaded.TryGetChannelTheaterPreference("SHROUD", out bool isTheater) && isTheater);
            Assert.AreEqual(2, reloaded.GetEmoteUsageCounts()["Kappa"]);
            Assert.AreEqual(1, reloaded.GetEmoteUsageCounts()["PogChamp"]);

            reloaded.RemoveRecentWatch($"chan{TwitchLocalStore.MaxRecentWatches + 3}");
            Assert.HasCount(TwitchLocalStore.MaxRecentWatches - 1, reloaded.GetRecentWatches());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void EmbedUnavailableCooldown_PersistsAndIgnoresExpired()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumiere_twitch_cd_{Guid.NewGuid():N}.json");
        try
        {
            const string baseUrl = "https://trailblazer-99.github.io/Lumiere/embed/twitch.html";
            var store = new TwitchLocalStore(path);
            DateTimeOffset future = DateTimeOffset.UtcNow.AddHours(12);
            store.SetEmbedUnavailableUntil(baseUrl, future);
            store.FlushPendingWrites();

            var reloaded = new TwitchLocalStore(path);
            DateTimeOffset? loaded = reloaded.GetEmbedUnavailableUntil(baseUrl);
            Assert.IsNotNull(loaded);
            Assert.IsTrue(loaded.Value > DateTimeOffset.UtcNow.AddHours(11));

            reloaded.SetEmbedUnavailableUntil("https://expired.example/embed.html", DateTimeOffset.UtcNow.AddMinutes(-5));
            reloaded.FlushPendingWrites();
            var reloaded2 = new TwitchLocalStore(path);
            Assert.IsNull(reloaded2.GetEmbedUnavailableUntil("https://expired.example/embed.html"));

            reloaded2.SetEmbedUnavailableUntil(baseUrl, null);
            reloaded2.FlushPendingWrites();
            Assert.IsNull(new TwitchLocalStore(path).GetEmbedUnavailableUntil(baseUrl));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
