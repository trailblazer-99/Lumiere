using System;
using System.IO;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class YouTubeLocalStoreTests
{
    [TestMethod]
    public void LocalStore_PersistsHistoryResumeSnapshotAndWipesCleanly()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"yt_store_{Guid.NewGuid():N}.json");
        try
        {
            var store = new YouTubeLocalStore(tempPath);
            var video = new YouTubeVideoItem { Id = "dQw4w9WgXcQ", Title = "Demo", DurationSeconds = 200 };

            store.RecordWatchProgress(video, 75);
            Assert.AreEqual(75, store.GetResumeSeconds("dQw4w9WgXcQ"));

            Assert.IsTrue(store.ToggleLocalWatchLater(video));
            Assert.IsTrue(store.IsInLocalWatchLater("dQw4w9WgXcQ"));

            store.SaveHomeSnapshot(new YouTubeHomeSnapshot
            {
                RegionCode = "US",
                SavedAtUtc = DateTimeOffset.UtcNow,
                HomeVideos = [video]
            });
            store.FlushPendingWrites();

            var reloaded = new YouTubeLocalStore(tempPath);
            Assert.IsNotNull(reloaded.GetHomeSnapshot("US", TimeSpan.FromHours(6)));
            Assert.IsNull(reloaded.GetHomeSnapshot("IN", TimeSpan.FromHours(6)));
            Assert.IsNull(reloaded.GetHomeSnapshot("US", TimeSpan.FromMilliseconds(-1)));

            reloaded.WipeAllData();
            Assert.IsFalse(File.Exists(tempPath));
            Assert.AreEqual(0, reloaded.GetHistory().Count);
            Assert.AreEqual(0, reloaded.GetLocalWatchLater().Count);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [TestMethod]
    public void QuotaTracker_TracksIsolatedSearchBucketAndResetsByPacificDate()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"yt_quota_{Guid.NewGuid():N}.json");
        try
        {
            var store = new YouTubeLocalStore(tempPath);
            DateTimeOffset clock = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
            var tracker = new YouTubeQuotaTracker(store, () => clock);

            tracker.RecordDefaultUnits(12);
            tracker.RecordSearchCall();
            var snap1 = tracker.GetSnapshot();
            Assert.AreEqual(12, snap1.DefaultUnitsUsed);
            Assert.AreEqual(1, snap1.SearchCallsUsed);

            // Advance 1 day in PT
            clock = clock.AddDays(1);
            var snap2 = tracker.GetSnapshot();
            Assert.AreEqual(0, snap2.DefaultUnitsUsed);
            Assert.AreEqual(0, snap2.SearchCallsUsed);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
