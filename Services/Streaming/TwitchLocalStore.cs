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
/// Purely local JSON persistence for pinned Twitch streamers and VOD resume bookmarks.
/// Zero private APIs and zero LocalSettings bloat.
/// </summary>
public sealed class TwitchLocalStore : ITwitchLocalStore
{
    public const int MaxBookmarks = 50;
    public const int MaxRecentWatches = 20;
    public const int MaxEmoteUsageEntries = 200;
    public const int MaxTheaterPrefs = 200;
    public const int MaxHomeSnapshotLive = 30;
    public const int MaxHomeSnapshotFollowed = 24;
    public const int MaxHomeSnapshotFavCats = 12;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath;
    private readonly Lock _sync = new();
    private readonly object _writeLock = new();
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TwitchVodBookmark> _bookmarks = [];
    private readonly List<TwitchRecentWatchEntry> _recentWatches = [];
    private readonly HashSet<string> _mutedNotifications = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _theaterPrefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _theaterPrefOrder = new();
    private readonly Dictionary<string, int> _emoteUsage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _embedUnavailableUntilUtc = new(StringComparer.OrdinalIgnoreCase);
    private TwitchHomeSnapshot? _homeSnapshot;
    private bool _loaded;
    private int _savePending;

    public TwitchLocalStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer",
            "twitch_local_data.json"))
    {
    }

    internal TwitchLocalStore(string filePath)
    {
        _filePath = filePath;
    }

    public IReadOnlyCollection<string> GetPinnedLogins()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _pinned.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public bool IsPinned(string? channelLogin)
    {
        if (string.IsNullOrWhiteSpace(channelLogin)) return false;
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _pinned.Contains(channelLogin.Trim());
        }
    }

    public bool TogglePin(string channelLogin)
    {
        string normalized = channelLogin?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized)) return false;

        bool nowPinned;
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (!_pinned.Remove(normalized))
            {
                _pinned.Add(normalized);
                nowPinned = true;
            }
            else
            {
                nowPinned = false;
            }
            SaveLocked();
        }
        return nowPinned;
    }

    public IReadOnlyList<TwitchVodBookmark> GetBookmarks()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _bookmarks.ToList();
        }
    }

    public void SaveBookmark(TwitchVodBookmark bookmark)
    {
        if (bookmark == null || string.IsNullOrWhiteSpace(bookmark.VideoId)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _bookmarks.RemoveAll(b => string.Equals(b.VideoId, bookmark.VideoId, StringComparison.Ordinal));
            _bookmarks.Insert(0, bookmark);
            if (_bookmarks.Count > MaxBookmarks)
            {
                _bookmarks.RemoveRange(MaxBookmarks, _bookmarks.Count - MaxBookmarks);
            }
            SaveLocked();
        }
    }

    public void RemoveBookmark(string videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_bookmarks.RemoveAll(b => string.Equals(b.VideoId, videoId, StringComparison.Ordinal)) > 0)
            {
                SaveLocked();
            }
        }
    }

    public IReadOnlyList<TwitchRecentWatchEntry> GetRecentWatches()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _recentWatches.ToList();
        }
    }

    public void RecordRecentWatch(TwitchRecentWatchEntry entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.TargetId)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _recentWatches.RemoveAll(r =>
                string.Equals(r.RouteKind, entry.RouteKind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.TargetId, entry.TargetId, StringComparison.OrdinalIgnoreCase));
            _recentWatches.Insert(0, entry);
            if (_recentWatches.Count > MaxRecentWatches)
            {
                _recentWatches.RemoveRange(MaxRecentWatches, _recentWatches.Count - MaxRecentWatches);
            }
            SaveLocked();
        }
    }

    public void RemoveRecentWatch(string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_recentWatches.RemoveAll(r => string.Equals(r.TargetId, targetId, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                SaveLocked();
            }
        }
    }

    public IReadOnlyCollection<string> GetMutedNotificationLogins()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _mutedNotifications.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public bool IsNotificationMuted(string? channelLogin)
    {
        if (string.IsNullOrWhiteSpace(channelLogin)) return false;
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _mutedNotifications.Contains(channelLogin.Trim());
        }
    }

    public bool ToggleNotificationMute(string channelLogin)
    {
        string normalized = channelLogin?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized)) return false;

        bool nowMuted;
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (!_mutedNotifications.Remove(normalized))
            {
                _mutedNotifications.Add(normalized);
                nowMuted = true;
            }
            else
            {
                nowMuted = false;
            }
            SaveLocked();
        }
        return nowMuted;
    }

    public bool TryGetChannelTheaterPreference(string? channelLogin, out bool isTheater)
    {
        isTheater = false;
        if (string.IsNullOrWhiteSpace(channelLogin)) return false;
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _theaterPrefs.TryGetValue(channelLogin.Trim().ToLowerInvariant(), out isTheater);
        }
    }

    public void SetChannelTheaterPreference(string channelLogin, bool isTheater)
    {
        string normalized = channelLogin?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_theaterPrefs.ContainsKey(normalized))
            {
                _theaterPrefOrder.Remove(normalized);
            }
            else if (_theaterPrefs.Count >= MaxTheaterPrefs && _theaterPrefOrder.Last != null)
            {
                _theaterPrefs.Remove(_theaterPrefOrder.Last.Value);
                _theaterPrefOrder.RemoveLast();
            }
            _theaterPrefs[normalized] = isTheater;
            _theaterPrefOrder.AddFirst(normalized);
            SaveLocked();
        }
    }

    public DateTimeOffset? GetEmbedUnavailableUntil(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        lock (_sync)
        {
            EnsureLoadedLocked();
            string key = baseUrl.Trim();
            if (_embedUnavailableUntilUtc.TryGetValue(key, out DateTimeOffset until))
            {
                if (until > DateTimeOffset.UtcNow)
                {
                    return until;
                }
                _embedUnavailableUntilUtc.Remove(key);
                ScheduleSave();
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
            bool changed;
            if (untilUtc.HasValue && untilUtc.Value > DateTimeOffset.UtcNow)
            {
                _embedUnavailableUntilUtc[key] = untilUtc.Value;
                changed = true;
            }
            else
            {
                changed = _embedUnavailableUntilUtc.Remove(key);
            }
            if (changed) ScheduleSave();
        }
    }

    public IReadOnlyDictionary<string, int> GetEmoteUsageCounts()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return new Dictionary<string, int>(_emoteUsage, StringComparer.Ordinal);
        }
    }

    public void RecordEmoteUsage(string emoteName)
    {
        string trimmed = emoteName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _emoteUsage[trimmed] = _emoteUsage.TryGetValue(trimmed, out int count) ? count + 1 : 1;
            if (_emoteUsage.Count > MaxEmoteUsageEntries)
            {
                List<string> toDrop = _emoteUsage
                    .OrderBy(kvp => kvp.Value)
                    .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
                    .Take(_emoteUsage.Count - MaxEmoteUsageEntries)
                    .Select(kvp => kvp.Key)
                    .ToList();
                foreach (string key in toDrop)
                {
                    _emoteUsage.Remove(key);
                }
            }
            SaveLocked();
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(_filePath)) return;
            using FileStream fs = File.OpenRead(_filePath);
            TwitchLocalData? data = JsonSerializer.Deserialize<TwitchLocalData>(fs, JsonOptions);
            if (data == null) return;

            foreach (string login in data.PinnedLogins)
            {
                if (!string.IsNullOrWhiteSpace(login))
                {
                    _pinned.Add(login.Trim().ToLowerInvariant());
                }
            }
            _bookmarks.AddRange(data.VodBookmarks.Where(b => !string.IsNullOrWhiteSpace(b.VideoId)).Take(MaxBookmarks));
            if (data.RecentWatches != null)
            {
                _recentWatches.AddRange(data.RecentWatches.Where(r => !string.IsNullOrWhiteSpace(r.TargetId)).Take(MaxRecentWatches));
            }
            if (data.MutedNotificationLogins != null)
            {
                foreach (string login in data.MutedNotificationLogins)
                {
                    if (!string.IsNullOrWhiteSpace(login))
                    {
                        _mutedNotifications.Add(login.Trim().ToLowerInvariant());
                    }
                }
            }
            if (data.ChannelTheaterPreferences != null)
            {
                foreach (var kvp in data.ChannelTheaterPreferences.Take(MaxTheaterPrefs))
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key))
                    {
                        string k = kvp.Key.Trim().ToLowerInvariant();
                        _theaterPrefs[k] = kvp.Value;
                        _theaterPrefOrder.AddLast(k);
                    }
                }
            }
            if (data.EmoteUsageCounts != null)
            {
                foreach (var kvp in data.EmoteUsageCounts)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value > 0)
                    {
                        _emoteUsage[kvp.Key.Trim()] = kvp.Value;
                    }
                }
            }
            if (data.EmbedUnavailableUntilUtc != null)
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                foreach (var kvp in data.EmbedUnavailableUntilUtc)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value > now)
                    {
                        _embedUnavailableUntilUtc[kvp.Key.Trim()] = kvp.Value;
                    }
                }
            }
            _homeSnapshot = data.HomeSnapshot;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public TwitchHomeSnapshot? GetHomeSnapshot()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            return _homeSnapshot;
        }
    }

    public void SaveHomeSnapshot(TwitchHomeSnapshot snapshot)
    {
        if (snapshot == null) return;
        lock (_sync)
        {
            EnsureLoadedLocked();
            _homeSnapshot = new TwitchHomeSnapshot
            {
                UserId = snapshot.UserId ?? string.Empty,
                LanguageCode = snapshot.LanguageCode ?? string.Empty,
                SavedAtUtc = snapshot.SavedAtUtc == default ? DateTimeOffset.UtcNow : snapshot.SavedAtUtc,
                LiveStreams = (snapshot.LiveStreams ?? []).Take(MaxHomeSnapshotLive).ToList(),
                FollowedLiveStreams = (snapshot.FollowedLiveStreams ?? []).Take(MaxHomeSnapshotFollowed).ToList(),
                FavoriteCategoryStreams = (snapshot.FavoriteCategoryStreams ?? []).Take(MaxHomeSnapshotFavCats).ToList(),
                FavoriteCategoriesHeaderText = snapshot.FavoriteCategoriesHeaderText ?? string.Empty
            };
            SaveLocked();
        }
    }

    public void ClearHomeSnapshot()
    {
        lock (_sync)
        {
            EnsureLoadedLocked();
            if (_homeSnapshot == null) return;
            _homeSnapshot = null;
            SaveLocked();
        }
    }

    private void ScheduleSave()
    {
        if (Interlocked.Exchange(ref _savePending, 1) != 0) return;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(250).ConfigureAwait(false);
                Interlocked.Exchange(ref _savePending, 0);
                TwitchLocalData payload;
                lock (_sync)
                {
                    payload = BuildPayloadLocked();
                }
                WritePayloadAtomically(payload);
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _savePending, 0);
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        });
    }

    private TwitchLocalData BuildPayloadLocked() => new()
    {
        PinnedLogins = _pinned.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
        VodBookmarks = _bookmarks.ToList(),
        RecentWatches = _recentWatches.ToList(),
        MutedNotificationLogins = _mutedNotifications.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
        ChannelTheaterPreferences = new Dictionary<string, bool>(_theaterPrefs, StringComparer.OrdinalIgnoreCase),
        EmoteUsageCounts = new Dictionary<string, int>(_emoteUsage, StringComparer.Ordinal),
        EmbedUnavailableUntilUtc = new Dictionary<string, DateTimeOffset>(_embedUnavailableUntilUtc, StringComparer.OrdinalIgnoreCase),
        HomeSnapshot = _homeSnapshot
    };

    private void SaveLocked()
    {
        ScheduleSave();
    }

    public void FlushPendingWrites()
    {
        if (Interlocked.Exchange(ref _savePending, 0) == 0) return;
        TwitchLocalData payload;
        lock (_sync)
        {
            payload = BuildPayloadLocked();
        }
        WritePayloadAtomically(payload);
    }

    private void WritePayloadAtomically(TwitchLocalData payload)
    {
        lock (_writeLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tmpPath = _filePath + ".tmp";
                using (FileStream fs = File.Create(tmpPath))
                {
                    JsonSerializer.Serialize(fs, payload, JsonOptions);
                }
                File.Move(tmpPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }
}
