using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.Services.Streaming
{
    public class WatchmodeSyncService : IWatchmodeSyncService
    {
        private static readonly TimeSpan SuccessfulSyncCooldown = TimeSpan.FromHours(24);
        private static readonly TimeSpan FailedAttemptCooldown = TimeSpan.FromHours(12);

        private readonly IWatchmodeService _watchmodeService;
        private readonly IStreamingLibraryService? _streamingLibrary;
        private readonly string _syncMetadataPath;
        private readonly Func<DateTime> _utcNowProvider;

        private sealed class SyncMetadata
        {
            public DateTime? LastSuccessfulSyncUtc { get; set; }
            public DateTime? LastAttemptUtc { get; set; }
        }

        [ActivatorUtilitiesConstructor]
        public WatchmodeSyncService(IWatchmodeService? watchmodeService = null)
            : this(watchmodeService, null, GetDefaultMetadataPath(), null)
        {
        }

        internal WatchmodeSyncService(
            IWatchmodeService? watchmodeService,
            IStreamingLibraryService? streamingLibrary,
            string syncMetadataPath,
            Func<DateTime>? utcNowProvider = null)
        {
            _watchmodeService = watchmodeService
                ?? (App.Services?.GetService(typeof(IWatchmodeService)) as IWatchmodeService)
                ?? new WatchmodeService();
            _streamingLibrary = streamingLibrary;
            _syncMetadataPath = syncMetadataPath;
            _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
        }

        private static string GetDefaultMetadataPath()
        {
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appDataPath, "LumiereMediaPlayer", "watchmode_sync_meta.json");
        }

        private IStreamingLibraryService ResolveLibrary()
        {
            if (_streamingLibrary != null) return _streamingLibrary;
            return AppServices.StreamingLibrary;
        }

        private SyncMetadata LoadMetadata()
        {
            try
            {
                if (File.Exists(_syncMetadataPath))
                {
                    string json = File.ReadAllText(_syncMetadataPath);
                    var meta = JsonSerializer.Deserialize<SyncMetadata>(json);
                    if (meta != null) return meta;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WatchmodeSyncService metadata read error: {ex.Message}");
            }
            return new SyncMetadata();
        }

        private void SaveMetadata(SyncMetadata metadata)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_syncMetadataPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(_syncMetadataPath, JsonSerializer.Serialize(metadata));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WatchmodeSyncService metadata write error: {ex.Message}");
            }
        }

        public async Task SyncLibraryAsync()
        {
            try
            {
                var library = ResolveLibrary();
                var savedItems = library.SavedItems;
                var watchmodeItems = savedItems.Where(i => i.Type == StreamingItemType.Movie || i.Type == StreamingItemType.TvShow).ToList();

                if (watchmodeItems.Count == 0) return;

                DateTime nowUtc = _utcNowProvider();
                var metadata = LoadMetadata();
                if (metadata.LastSuccessfulSyncUtc.HasValue &&
                    (nowUtc - metadata.LastSuccessfulSyncUtc.Value) < SuccessfulSyncCooldown)
                {
                    System.Diagnostics.Debug.WriteLine("WatchmodeSyncService: Synced within last 24 hours. Skipping startup sync.");
                    return;
                }

                if (metadata.LastAttemptUtc.HasValue &&
                    (nowUtc - metadata.LastAttemptUtc.Value) < FailedAttemptCooldown)
                {
                    System.Diagnostics.Debug.WriteLine("WatchmodeSyncService: Recent sync attempt cooldown active. Skipping.");
                    return;
                }

                if (HttpHelper.IsRateLimited)
                {
                    System.Diagnostics.Debug.WriteLine("WatchmodeSyncService: Proxy rate limited. Skipping sync.");
                    return;
                }

                // 1. Query the /changes/ endpoint for updates since the last sync window (bounded to 2-7 days)
                DateTime windowStart = metadata.LastSuccessfulSyncUtc.HasValue
                    ? DateTime.SpecifyKind(metadata.LastSuccessfulSyncUtc.Value, DateTimeKind.Utc).ToLocalTime().Date
                    : DateTime.Today.AddDays(-2);
                if ((DateTime.Today - windowStart).TotalDays > 7)
                {
                    windowStart = DateTime.Today.AddDays(-7);
                }

                string startDate = windowStart.ToString("yyyyMMdd");
                string endDate = DateTime.Today.ToString("yyyyMMdd");

                metadata.LastAttemptUtc = nowUtc;
                var changesResponse = await _watchmodeService.GetChangesAsync(startDate, endDate);

                if (changesResponse == null)
                {
                    SaveMetadata(metadata);
                    // When /changes/ returns null (e.g. HTTP 400 on basic API plan), suppress sequential sync loop
                    System.Diagnostics.Debug.WriteLine("WatchmodeSyncService: /changes/ endpoint returned null. Suppressing sequential sync to prevent quota exhaustion.");
                    return;
                }

                metadata.LastSuccessfulSyncUtc = nowUtc;
                SaveMetadata(metadata);

                // Changes endpoint was queried successfully
                if (changesResponse.Changes != null && changesResponse.Changes.Count > 0)
                {
                    bool libraryModified = false;
                    foreach (var item in watchmodeItems)
                    {
                        var matchedChange = FindMatchingChange(item, changesResponse);
                        if (matchedChange != null && matchedChange.Id > 0)
                        {
                            if (HttpHelper.IsRateLimited) break;
                            var details = await _watchmodeService.GetDetailsAsync(matchedChange.Id);
                            if (details != null)
                            {
                                ApplyWatchmodeDetails(item, details, ref libraryModified);
                            }
                        }
                    }

                    if (libraryModified)
                    {
                        library.Save();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WatchmodeSyncService Sync Error: {ex.Message}");
            }
        }

        private static WatchmodeChangeItem? FindMatchingChange(SavedStreamingItem item, WatchmodeChangesResponse changesResponse)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) return null;

            if (int.TryParse(item.Id, out int watchmodeId))
            {
                return changesResponse.Changes.FirstOrDefault(c => c.Id == watchmodeId);
            }

            if (TryParseTmdbLibraryId(item.Id, out int tmdbId, out bool? expectedIsTv))
            {
                return changesResponse.Changes.FirstOrDefault(c =>
                    c.TmdbId == tmdbId &&
                    IsCompatibleChangeType(c.Type, expectedIsTv ?? (item.Type == StreamingItemType.TvShow)));
            }

            return null;
        }

        private static bool TryParseTmdbLibraryId(string id, out int tmdbId, out bool? isTv)
        {
            if (id.StartsWith("tmdb_tv-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(id.AsSpan(8), out tmdbId))
            {
                isTv = true;
                return tmdbId > 0;
            }

            if (id.StartsWith("tmdb_movie-", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(id.AsSpan(11), out tmdbId))
            {
                isTv = false;
                return tmdbId > 0;
            }

            if (id.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(id.AsSpan(5), out tmdbId))
            {
                isTv = null;
                return tmdbId > 0;
            }

            tmdbId = 0;
            isTv = null;
            return false;
        }

        private static bool IsCompatibleChangeType(string? changeType, bool expectedIsTv)
        {
            if (string.IsNullOrWhiteSpace(changeType)) return true;
            bool isChangeTv = string.Equals(changeType, "tv", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(changeType, "tv_series", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(changeType, "tv_miniseries", StringComparison.OrdinalIgnoreCase);
            return isChangeTv == expectedIsTv;
        }

        private static bool ShouldUpdatePoster(string? currentPoster, string? newPoster)
        {
            if (string.IsNullOrEmpty(newPoster))
                return false;
            if (string.IsNullOrEmpty(currentPoster))
                return true;
            if (string.Equals(currentPoster, newPoster, StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                if (Uri.TryCreate(currentPoster, UriKind.Absolute, out var currentUri) &&
                    Uri.TryCreate(newPoster, UriKind.Absolute, out var newUri))
                {
                    var currentFile = System.IO.Path.GetFileName(currentUri.AbsolutePath);
                    var newFile = System.IO.Path.GetFileName(newUri.AbsolutePath);
                    if (!string.IsNullOrEmpty(currentFile) && string.Equals(currentFile, newFile, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            catch
            {
                // Ignore URI parse failures
            }

            return true;
        }

        private static void ApplyWatchmodeDetails(SavedStreamingItem item, WatchmodeDetails details, ref bool libraryModified)
        {
            string? newTitle = null;
            if (!string.IsNullOrEmpty(details.Title) && item.Title != details.Title)
            {
                newTitle = details.Title;
            }

            string? newPoster = null;
            var displayPoster = details.DisplayPoster;
            if (ShouldUpdatePoster(item.PosterUrl, displayPoster))
            {
                newPoster = displayPoster;
            }

            string? newSubtitle = null;
            var displayYear = details.Year?.ToString();
            if (!string.IsNullOrEmpty(displayYear) && item.Subtitle != displayYear)
            {
                newSubtitle = displayYear;
            }

            if (newTitle == null && newPoster == null && newSubtitle == null)
            {
                return;
            }

            libraryModified = true;

            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (newTitle != null) item.Title = newTitle;
                    if (newPoster != null) item.PosterUrl = newPoster;
                    if (newSubtitle != null) item.Subtitle = newSubtitle;
                });
            }
            else
            {
                if (newTitle != null) item.Title = newTitle;
                if (newPoster != null) item.PosterUrl = newPoster;
                if (newSubtitle != null) item.Subtitle = newSubtitle;
            }
        }
    }
}
