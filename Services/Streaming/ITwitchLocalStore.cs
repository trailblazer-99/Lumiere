using System.Collections.Generic;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming;

public interface ITwitchLocalStore
{
    IReadOnlyCollection<string> GetPinnedLogins();
    bool IsPinned(string? channelLogin);
    bool TogglePin(string channelLogin);

    IReadOnlyList<TwitchVodBookmark> GetBookmarks();
    void SaveBookmark(TwitchVodBookmark bookmark);
    void RemoveBookmark(string videoId);

    IReadOnlyList<TwitchRecentWatchEntry> GetRecentWatches();
    void RecordRecentWatch(TwitchRecentWatchEntry entry);
    void RemoveRecentWatch(string targetId);

    IReadOnlyCollection<string> GetMutedNotificationLogins();
    bool IsNotificationMuted(string? channelLogin);
    bool ToggleNotificationMute(string channelLogin);

    bool TryGetChannelTheaterPreference(string? channelLogin, out bool isTheater);
    void SetChannelTheaterPreference(string channelLogin, bool isTheater);

    IReadOnlyDictionary<string, int> GetEmoteUsageCounts();
    void RecordEmoteUsage(string emoteName);

    TwitchHomeSnapshot? GetHomeSnapshot();
    void SaveHomeSnapshot(TwitchHomeSnapshot snapshot);
    void ClearHomeSnapshot();

    System.DateTimeOffset? GetEmbedUnavailableUntil(string baseUrl) => null;
    void SetEmbedUnavailableUntil(string baseUrl, System.DateTimeOffset? untilUtc) { }
    void FlushPendingWrites() { }
}
