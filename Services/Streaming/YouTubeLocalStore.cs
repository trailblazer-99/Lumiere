using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

/// <summary>
/// Purely local JSON persistence for YouTube resume history, Watch Later fallback, hidden videos,
/// pinned channels, recent searches, quota ledger, and 6-hour ToS-compliant Home snapshot cache.
/// </summary>
public sealed class YouTubeLocalStore : IYouTubeLocalStore
{
    public const int MaxHistoryEntries = 100;
    public const int MaxLocalWatchLater = 100;
    public const int MaxRecentSearches = 20;
    public const int MaxSnapshotHomeVideos = 30;
    public const int MaxSnapshotSubChannels = 24;
    public const int MaxSnapshotSubVideos = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly Lock _sync = new();
    private readonly object _writeLock = new();
    private YouTubeLocalData _data = new();
    private bool _loaded;
    private int _savePending;
    private long _lastFlushTickMs = long.MinValue;
    private const long ProgressFlushIntervalMs = 15_000L;

    public YouTubeLocalStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer",
            "youtube_local_data.json"))
    {
    }

    internal YouTubeLocalStore(string filePath)
    {
        _filePath = filePath;
    }

    public IReadOnlyList<YouTubeWatchHistoryEntry> GetHistory()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.History.OrderByDescending(h => h.WatchedAtUtc).ToList();
        }
    }

    public void RecordWatchProgress(YouTubeVideoItem video, int positionSeconds)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Id)) return;
        int clamped = Math.Max(0, positionSeconds);
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.History.RemoveAll(h => string.Equals(h.VideoId, video.Id, StringComparison.Ordinal));
            _data.History.Insert(0, new YouTubeWatchHistoryEntry
            {
                VideoId = video.Id,
                Title = video.Title,
                ChannelId = video.ChannelId,
                ChannelTitle = video.ChannelTitle,
                ThumbnailUrl = video.ThumbnailUrl,
                ResumeSeconds = video.IsLive ? 0 : clamped,
                DurationSeconds = video.DurationSeconds,
                WatchedAtUtc = DateTimeOffset.UtcNow,
                IsShort = video.IsShort
            });
            if (_data.History.Count > MaxHistoryEntries)
            {
                _data.History.RemoveRange(MaxHistoryEntries, _data.History.Count - MaxHistoryEntries);
            }
            long now = Environment.TickCount64;
            long prev = Volatile.Read(ref _lastFlushTickMs);
            if (prev == long.MinValue || (now - prev) >= ProgressFlushIntervalMs)
            {
                Volatile.Write(ref _lastFlushTickMs, now);
                SchedulePersist(delayMs: 500);
            }
        }
    }

    public void FlushPendingWrites()
    {
        if (Interlocked.Exchange(ref _savePending, 0) != 0)
        {
            byte[]? snapshotBytes;
            lock (_sync)
            {
                snapshotBytes = JsonSerializer.SerializeToUtf8Bytes(_data, JsonOptions);
            }
            WriteBytesAtomically(snapshotBytes);
        }
    }

    public int GetResumeSeconds(string? videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return 0;
        lock (_sync)
        {
            EnsureLoadedLocked();
            YouTubeWatchHistoryEntry? entry = _data.History.FirstOrDefault(h =>
                string.Equals(h.VideoId, videoId.Trim(), StringComparison.Ordinal));
            if (entry == null || entry.ResumeSeconds < 5) return 0;
            if (entry.DurationSeconds > 0 && entry.ResumeSeconds >= entry.DurationSeconds - 5) return 0;
            return entry.ResumeSeconds;
        }
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.History.Clear();
            PersistLocked();
        }
    }

    public IReadOnlyList<YouTubeVideoItem> GetLocalWatchLater()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.LocalWatchLater.ToList();
        }
    }

    public bool IsInLocalWatchLater(string? videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return false;
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.LocalWatchLater.Any(v => string.Equals(v.Id, videoId.Trim(), StringComparison.Ordinal));
        }
    }

    public bool ToggleLocalWatchLater(YouTubeVideoItem video)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Id)) return false;
        bool added;
        lock (_sync)
        {
            EnsureLoadedLocked();
            int idx = _data.LocalWatchLater.FindIndex(v => string.Equals(v.Id, video.Id, StringComparison.Ordinal));
            if (idx >= 0)
            {
                _data.LocalWatchLater.RemoveAt(idx);
                added = false;
            }
            else
            {
                _data.LocalWatchLater.Insert(0, CloneVideo(video, includeDescription: false));
                if (_data.LocalWatchLater.Count > MaxLocalWatchLater)
                {
                    _data.LocalWatchLater.RemoveRange(MaxLocalWatchLater, _data.LocalWatchLater.Count - MaxLocalWatchLater);
                }
                added = true;
            }
            PersistLocked();
        }
        return added;
    }

    public IReadOnlyCollection<string> GetHiddenVideoIds()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.HiddenVideoIds.ToArray();
        }
    }

    public void HideVideo(string videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            string trimmed = videoId.Trim();
            if (!_data.HiddenVideoIds.Contains(trimmed, StringComparer.Ordinal))
            {
                _data.HiddenVideoIds.Add(trimmed);
                if (_data.HiddenVideoIds.Count > 500)
                {
                    _data.HiddenVideoIds.RemoveAt(0);
                }
                PersistLocked();
            }
        }
    }

    public void ClearHiddenVideos()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.HiddenVideoIds.Clear();
            PersistLocked();
        }
    }

    public IReadOnlyCollection<string> GetPinnedChannelIds()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.PinnedChannelIds.ToArray();
        }
    }

    public bool IsChannelPinned(string? channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return false;
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.PinnedChannelIds.Contains(channelId.Trim(), StringComparer.Ordinal);
        }
    }

    public bool ToggleChannelPin(string channelId)
    {
        if (string.IsNullOrWhiteSpace(channelId)) return false;
        string trimmed = channelId.Trim();
        bool pinned;
        lock (_sync)
        {
            EnsureLoadedLocked();
            int idx = _data.PinnedChannelIds.FindIndex(c => string.Equals(c, trimmed, StringComparison.Ordinal));
            if (idx >= 0)
            {
                _data.PinnedChannelIds.RemoveAt(idx);
                pinned = false;
            }
            else
            {
                _data.PinnedChannelIds.Add(trimmed);
                pinned = true;
            }
            PersistLocked();
        }
        return pinned;
    }

    public IReadOnlyList<string> GetRecentSearches()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _data.RecentSearches.ToList();
        }
    }

    public void AddRecentSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return;
        string trimmed = query.Trim();
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.RecentSearches.RemoveAll(q => string.Equals(q, trimmed, StringComparison.OrdinalIgnoreCase));
            _data.RecentSearches.Insert(0, trimmed);
            if (_data.RecentSearches.Count > MaxRecentSearches)
            {
                _data.RecentSearches.RemoveRange(MaxRecentSearches, _data.RecentSearches.Count - MaxRecentSearches);
            }
            PersistLocked();
        }
    }

    public void ClearRecentSearches()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.RecentSearches.Clear();
            PersistLocked();
        }
    }

    public YouTubeQuotaLedger GetQuotaLedger()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return new YouTubeQuotaLedger
            {
                PacificDateKey = _data.Quota.PacificDateKey,
                DefaultUnitsUsed = _data.Quota.DefaultUnitsUsed,
                SearchCallsUsed = _data.Quota.SearchCallsUsed
            };
        }
    }

    public void SaveQuotaLedger(YouTubeQuotaLedger ledger)
    {
        if (ledger == null) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.Quota = new YouTubeQuotaLedger
            {
                PacificDateKey = ledger.PacificDateKey,
                DefaultUnitsUsed = ledger.DefaultUnitsUsed,
                SearchCallsUsed = ledger.SearchCallsUsed
            };
            PersistLocked();
        }
    }

    public YouTubeHomeSnapshot? GetHomeSnapshot(string regionCode, TimeSpan maxAge)
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            YouTubeHomeSnapshot? snap = _data.HomeSnapshot;
            if (snap == null) return null;
            if (!string.Equals(snap.RegionCode, regionCode, StringComparison.OrdinalIgnoreCase)) return null;
            if ((DateTimeOffset.UtcNow - snap.SavedAtUtc) > maxAge)
            {
                // Enforce ToS data freshness / expiry automatically.
                _data.HomeSnapshot = null;
                PersistLocked();
                return null;
            }
            return snap;
        }
    }

    public void SaveHomeSnapshot(YouTubeHomeSnapshot snapshot)
    {
        if (snapshot == null) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.HomeSnapshot = new YouTubeHomeSnapshot
            {
                RegionCode = string.IsNullOrWhiteSpace(snapshot.RegionCode) ? "US" : snapshot.RegionCode.Trim().ToUpperInvariant(),
                SavedAtUtc = DateTimeOffset.UtcNow,
                HomeVideos = snapshot.HomeVideos.Take(MaxSnapshotHomeVideos).Select(v => CloneVideo(v, includeDescription: false)).ToList(),
                SubscribedChannels = snapshot.SubscribedChannels.Take(MaxSnapshotSubChannels).ToList(),
                SubscriptionVideos = snapshot.SubscriptionVideos.Take(MaxSnapshotSubVideos).Select(v => CloneVideo(v, includeDescription: false)).ToList()
            };
            PersistLocked();
        }
    }

    public void ClearHomeSnapshot()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            _data.HomeSnapshot = null;
            PersistLocked();
        }
    }

    public DateTimeOffset? GetEmbedUnavailableUntil(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        lock (_sync)
        {
            EnsureLoadedLocked();
            string key = baseUrl.Trim();
            if (_data.EmbedUnavailableUntilUtc.TryGetValue(key, out DateTimeOffset until))
            {
                if (until > DateTimeOffset.UtcNow)
                {
                    return until;
                }
                _data.EmbedUnavailableUntilUtc.Remove(key);
                PersistLocked();
            }
            return null;
        }
    }

    public void SetEmbedUnavailableUntil(string baseUrl, DateTimeOffset? untilUtc)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            string key = baseUrl.Trim();
            bool changed = false;
            if (untilUtc.HasValue && untilUtc.Value > DateTimeOffset.UtcNow)
            {
                _data.EmbedUnavailableUntilUtc[key] = untilUtc.Value;
                changed = true;
            }
            else
            {
                changed = _data.EmbedUnavailableUntilUtc.Remove(key);
            }
            if (changed) PersistLocked();
        }
    }

    public void WipeAllData()
    {
        lock (_sync)
        {
            _data = new YouTubeLocalData();
            _loaded = true;
            try
            {
                if (File.Exists(_filePath))
                {
                    File.Delete(_filePath);
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(_filePath))
            {
                _data = new YouTubeLocalData();
                return;
            }

            using FileStream fs = File.OpenRead(_filePath);
            _data = JsonSerializer.Deserialize<YouTubeLocalData>(fs, JsonOptions) ?? new YouTubeLocalData();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            _data = new YouTubeLocalData();
        }
    }

    private void PersistLocked() => SchedulePersist(delayMs: 250);

    private void SchedulePersist(int delayMs)
    {
        if (Interlocked.Exchange(ref _savePending, 1) != 0) return;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await System.Threading.Tasks.Task.Delay(delayMs).ConfigureAwait(false);
                }
                Interlocked.Exchange(ref _savePending, 0);
                byte[] bytes;
                lock (_sync)
                {
                    bytes = JsonSerializer.SerializeToUtf8Bytes(_data, JsonOptions);
                }
                WriteBytesAtomically(bytes);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _savePending, 0);
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        });
    }

    private void WriteBytesAtomically(byte[] bytes)
    {
        lock (_writeLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmp = _filePath + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    private static YouTubeVideoItem CloneVideo(YouTubeVideoItem v, bool includeDescription = true) => new()
    {
        Id = v.Id,
        Title = v.Title,
        Description = includeDescription ? v.Description : string.Empty,
        ChannelId = v.ChannelId,
        ChannelTitle = v.ChannelTitle,
        ChannelAvatarUrl = v.ChannelAvatarUrl,
        ThumbnailUrl = v.ThumbnailUrl,
        CategoryId = v.CategoryId,
        DurationIso = v.DurationIso,
        DurationSeconds = v.DurationSeconds,
        DurationText = v.DurationText,
        PublishedAtUtc = v.PublishedAtUtc,
        PublishedRelativeText = v.PublishedRelativeText,
        ViewCount = v.ViewCount,
        LikeCount = v.LikeCount,
        CommentCount = v.CommentCount,
        ViewsText = v.ViewsText,
        MetaLine = v.MetaLine,
        IsLive = v.IsLive,
        IsUpcoming = v.IsUpcoming,
        IsShort = v.IsShort,
        IsEmbeddable = v.IsEmbeddable,
        ActiveLiveChatId = v.ActiveLiveChatId,
        ResumeProgress = v.ResumeProgress,
        ResumeSeconds = v.ResumeSeconds,
        PlaylistItemId = v.PlaylistItemId,
        PlaylistId = v.PlaylistId
    };
}
