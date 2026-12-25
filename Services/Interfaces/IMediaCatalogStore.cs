using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Persistence seam for the local media catalog cache.
/// Defaults to atomic JSON storage (<c>library_cache.json</c>); designed as the drop-in
/// boundary for a future <c>Microsoft.Data.Sqlite</c> (WAL + FTS5) adapter at 10k–50k+ items.
/// </summary>
public interface IMediaCatalogStore
{
    Task<List<MediaItem>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken = default);
}
