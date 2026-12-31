using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Persistence seam for recently-played history items.
/// Defaults to atomic JSON storage (<c>playback_history.json</c>); can be swapped for
/// SQLite without altering <c>HistoryService</c> or ViewModels.
/// </summary>
public interface IPlaybackHistoryStore
{
    Task<MediaItem[]> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default);
}
