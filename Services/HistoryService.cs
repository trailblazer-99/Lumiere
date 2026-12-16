using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services
{
    public class HistoryService : IHistoryService
    {
        private const int MaxHistoryItems = 50;
        private static readonly string DefaultHistoryFilePath = GetHistoryFilePath();
        private readonly string _historyFilePath;
        private readonly object _collectionLock = new();
        private readonly System.Threading.SemaphoreSlim _fileLock = new(1, 1);

        public HistoryService() : this(null)
        {
        }

        internal HistoryService(string? historyFilePath)
        {
            _historyFilePath = string.IsNullOrWhiteSpace(historyFilePath)
                ? DefaultHistoryFilePath
                : historyFilePath;
        }

        private static string GetHistoryFilePath()
        {
            if (PackageIdentityHelper.IsPackaged)
            {
                try
                {
                    return Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "playback_history.json");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] LocalFolder access failed, using fallback: {ex.Message}");
                }
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "LumiereMediaPlayer");
            try { Directory.CreateDirectory(dir); } catch (Exception dirEx) { System.Diagnostics.Debug.WriteLine($"[HistoryService] CreateDirectory failed: {dirEx.Message}"); }
            return Path.Combine(dir, "playback_history.json");
        }

        public ObservableCollection<MediaItem> RecentlyPlayed { get; } = new();
        public bool IsLoaded { get; private set; }
        public event EventHandler? HistoryLoaded;

        public async Task LoadHistoryAsync()
        {
            string? json = null;
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (File.Exists(_historyFilePath))
                {
                    json = await File.ReadAllTextAsync(_historyFilePath).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] Read HistoryFilePath error: {ex.Message}");
            }
            finally
            {
                _fileLock.Release();
            }

            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<MediaItem[]>(json);
                    if (loaded != null)
                    {
                        var validItems = DeduplicateLoadedItems(loaded
                            .Where(item =>
                            {
                                if (!string.IsNullOrEmpty(item.SourcePath) && Path.IsPathRooted(item.SourcePath))
                                {
                                    return File.Exists(item.SourcePath);
                                }
                                return true;
                            }))
                            .Take(MaxHistoryItems)
                            .ToArray();

                        foreach (var item in validItems)
                        {
                            item.IsSelected = false;
                        }

                        var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
                        var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

                        void Populate()
                        {
                            try
                            {
                                lock (_collectionLock)
                                {
                                    RecentlyPlayed.UpdateInPlace(validItems);
                                }
                                IsLoaded = true;
                                HistoryLoaded?.Invoke(this, EventArgs.Empty);
                                tcs.TrySetResult(true);
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[HistoryService] Populate error: {ex.Message}");
                                tcs.TrySetResult(false);
                            }
                        }

                        if (dispatcher?.HasThreadAccess == true)
                        {
                            Populate();
                        }
                        else if (dispatcher != null)
                        {
                            if (!dispatcher.TryEnqueue(Populate))
                            {
                                tcs.TrySetResult(false);
                            }
                        }
                        else
                        {
                            Populate();
                        }

                        try { await tcs.Task; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Populate await error: {ex.Message}"); }

                        if (validItems.Length != loaded.Length)
                        {
                            await SaveHistoryAsync();
                        }
                        return;
                    }
                    else
                    {
                        MarkLoaded();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] LoadHistoryAsync error: {ex.Message}");
                    MarkLoaded();
                    return;
                }
            }

            MarkLoaded();
        }

        private void MarkLoaded()
        {
            void SetLoaded()
            {
                IsLoaded = true;
                HistoryLoaded?.Invoke(this, EventArgs.Empty);
            }

            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                dispatcher.TryEnqueue(SetLoaded);
            }
            else
            {
                SetLoaded();
            }
        }

        public async Task RemoveMissingItemsAsync()
        {
            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

            void Action()
            {
                try
                {
                    List<MediaItem> toRemove;
                    lock (_collectionLock)
                    {
                        toRemove = RecentlyPlayed
                            .Where(item => !string.IsNullOrEmpty(item.SourcePath) && Path.IsPathRooted(item.SourcePath) && !File.Exists(item.SourcePath))
                            .ToList();

                        if (toRemove.Count > 0)
                        {
                            foreach (var item in toRemove)
                            {
                                try { RecentlyPlayed.Remove(item); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove missing item failed: {ex.Message}"); }
                            }
                        }
                    }

                    tcs.TrySetResult(toRemove.Count > 0);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveMissingItemsAsync error: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            }

            if (dispatcher?.HasThreadAccess == true)
            {
                Action();
            }
            else if (dispatcher != null)
            {
                if (!dispatcher.TryEnqueue(Action))
                {
                    tcs.TrySetResult(false);
                }
            }
            else
            {
                Action();
            }

            try
            {
                bool removed = await tcs.Task;
                if (removed)
                {
                    await SaveHistoryAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveMissingItemsAsync await error: {ex.Message}");
            }
        }

        public async Task SaveHistoryAsync()
        {
            try
            {
                MediaItem[] items;
                lock (_collectionLock)
                {
                    items = RecentlyPlayed.ToArray();
                }

                await _fileLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    var json = JsonSerializer.Serialize(items);
                    var dir = Path.GetDirectoryName(_historyFilePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var tmpPath = _historyFilePath + ".tmp";
                    await File.WriteAllTextAsync(tmpPath, json).ConfigureAwait(false);
                    File.Move(tmpPath, _historyFilePath, overwrite: true);
                }
                finally
                {
                    _fileLock.Release();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] SaveHistoryAsync error: {ex.Message}");
            }
        }

        public async Task AddToHistoryAsync(MediaItem item)
        {
            if (item == null) return;
            item.IsSelected = false;

            // Await UI thread update before serializing to ensure data consistency
            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

            void Mutation()
            {
                try
                {
                    lock (_collectionLock)
                    {
                        var matches = RecentlyPlayed.Where(x => IsSameHistoryItem(x, item)).ToList();
                        foreach (var existing in matches)
                        {
                            PreserveEnrichedMetadata(existing, item);
                            try { RecentlyPlayed.Remove(existing); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove existing failed: {ex.Message}"); }
                        }

                        try { RecentlyPlayed.Insert(0, item); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Insert item failed: {ex.Message}"); }

                        while (RecentlyPlayed.Count > MaxHistoryItems)
                        {
                            try { RecentlyPlayed.RemoveAt(RecentlyPlayed.Count - 1); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Trim item failed: {ex.Message}"); break; }
                        }
                    }
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] AddToHistoryAsync mutation error: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            }

            if (dispatcher?.HasThreadAccess == true)
            {
                Mutation();
            }
            else if (dispatcher != null)
            {
                if (!dispatcher.TryEnqueue(Mutation))
                {
                    tcs.TrySetResult(false);
                }
            }
            else
            {
                Mutation();
            }

            try { await tcs.Task; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] AddToHistoryAsync await error: {ex.Message}"); }
            await SaveHistoryAsync();
        }

        private static IEnumerable<MediaItem> DeduplicateLoadedItems(IEnumerable<MediaItem> items)
        {
            var unique = new List<MediaItem>();
            foreach (var item in items)
            {
                var existing = unique.FirstOrDefault(x => IsSameHistoryItem(x, item));
                if (existing != null)
                {
                    PreserveEnrichedMetadata(item, existing);
                    continue;
                }

                unique.Add(item);
            }

            return unique;
        }

        private static bool IsSameHistoryItem(MediaItem existing, MediaItem candidate)
        {
            if (ReferenceEquals(existing, candidate))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(existing.Id) &&
                !string.IsNullOrEmpty(candidate.Id) &&
                string.Equals(existing.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (existing.IsLumexStream && candidate.IsLumexStream)
            {
                if (existing.LumexVirtualMediaId.HasValue && candidate.LumexVirtualMediaId.HasValue)
                {
                    return existing.LumexVirtualMediaId.Value == candidate.LumexVirtualMediaId.Value &&
                           (string.IsNullOrEmpty(existing.LumexPeerId) ||
                            string.IsNullOrEmpty(candidate.LumexPeerId) ||
                            string.Equals(existing.LumexPeerId, candidate.LumexPeerId, StringComparison.OrdinalIgnoreCase));
                }

                if (!string.IsNullOrWhiteSpace(existing.Title) &&
                    !string.IsNullOrWhiteSpace(candidate.Title) &&
                    string.Equals(existing.Title.Trim(), candidate.Title.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.FileSize <= 0 || candidate.FileSize <= 0 || existing.FileSize == candidate.FileSize)
                    {
                        return true;
                    }
                }
            }

            return !string.IsNullOrEmpty(existing.SourcePath) &&
                   !string.IsNullOrEmpty(candidate.SourcePath) &&
                   string.Equals(existing.SourcePath, candidate.SourcePath, StringComparison.OrdinalIgnoreCase);
        }

        private static void PreserveEnrichedMetadata(MediaItem source, MediaItem target)
        {
            if (source.IsFavorite) target.IsFavorite = true;
            if (target.Duration == TimeSpan.Zero && source.Duration > TimeSpan.Zero) target.Duration = source.Duration;
            if (string.IsNullOrEmpty(target.PosterUrl) && !string.IsNullOrEmpty(source.PosterUrl)) target.PosterUrl = source.PosterUrl;
            if (string.IsNullOrEmpty(target.BackdropUrl) && !string.IsNullOrEmpty(source.BackdropUrl)) target.BackdropUrl = source.BackdropUrl;
            if (string.IsNullOrEmpty(target.LogoUrl) && !string.IsNullOrEmpty(source.LogoUrl)) target.LogoUrl = source.LogoUrl;
            if (string.IsNullOrEmpty(target.Director) && !string.IsNullOrEmpty(source.Director)) target.Director = source.Director;
            if (string.IsNullOrEmpty(target.ReleaseYear) && !string.IsNullOrEmpty(source.ReleaseYear)) target.ReleaseYear = source.ReleaseYear;
            if (string.IsNullOrEmpty(target.Genre) && !string.IsNullOrEmpty(source.Genre)) target.Genre = source.Genre;
            if (string.IsNullOrEmpty(target.Description) && !string.IsNullOrEmpty(source.Description)) target.Description = source.Description;
            if (string.IsNullOrEmpty(target.Resolution) && !string.IsNullOrEmpty(source.Resolution)) target.Resolution = source.Resolution;
            if (string.IsNullOrEmpty(target.LumexPeerId) && !string.IsNullOrEmpty(source.LumexPeerId)) target.LumexPeerId = source.LumexPeerId;
            if (!target.LumexVirtualMediaId.HasValue && source.LumexVirtualMediaId.HasValue) target.LumexVirtualMediaId = source.LumexVirtualMediaId;
        }

        public async Task RemoveFromHistoryAsync(MediaItem item)
        {
            if (item == null) return;

            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

            void Mutation()
            {
                try
                {
                    bool removed = false;
                    lock (_collectionLock)
                    {
                        var matches = RecentlyPlayed.Where(x =>
                            (!string.IsNullOrEmpty(item.Id) && x.Id == item.Id) ||
                            (!string.IsNullOrEmpty(item.SourcePath) && !string.IsNullOrEmpty(x.SourcePath) && string.Equals(x.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrEmpty(item.Title) && !string.IsNullOrEmpty(x.Title) && string.Equals(x.Title, item.Title, StringComparison.OrdinalIgnoreCase) &&
                             (string.IsNullOrEmpty(item.Artist) || string.IsNullOrEmpty(x.Artist) || string.Equals(x.Artist, item.Artist, StringComparison.OrdinalIgnoreCase))))
                            .ToList();

                        foreach (var m in matches)
                        {
                            try { if (RecentlyPlayed.Remove(m)) removed = true; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove match failed: {ex.Message}"); }
                        }

                        if (!removed)
                        {
                            try { removed = RecentlyPlayed.Remove(item); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove item fallback failed: {ex.Message}"); }
                        }
                    }

                    tcs.TrySetResult(removed);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveFromHistoryAsync mutation error: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            }

            if (dispatcher?.HasThreadAccess == true)
            {
                Mutation();
            }
            else if (dispatcher != null)
            {
                if (!dispatcher.TryEnqueue(Mutation))
                {
                    tcs.TrySetResult(false);
                }
            }
            else
            {
                Mutation();
            }

            try
            {
                bool removed = await tcs.Task;
                if (removed)
                {
                    await SaveHistoryAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveFromHistoryAsync await error: {ex.Message}");
            }
        }

        public async Task RemoveRangeFromHistoryAsync(IEnumerable<MediaItem> items)
        {
            if (items == null) return;
            var list = items.ToList();
            if (list.Count == 0) return;

            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

            void Mutation()
            {
                try
                {
                    bool anyRemoved = false;
                    lock (_collectionLock)
                    {
                        foreach (var it in list)
                        {
                            var matches = RecentlyPlayed.Where(x =>
                                (!string.IsNullOrEmpty(it.Id) && x.Id == it.Id) ||
                                (!string.IsNullOrEmpty(it.SourcePath) && !string.IsNullOrEmpty(x.SourcePath) && string.Equals(x.SourcePath, it.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(it.Title) && !string.IsNullOrEmpty(x.Title) && string.Equals(x.Title, it.Title, StringComparison.OrdinalIgnoreCase) &&
                                 (string.IsNullOrEmpty(it.Artist) || string.IsNullOrEmpty(x.Artist) || string.Equals(x.Artist, it.Artist, StringComparison.OrdinalIgnoreCase))))
                                .ToList();

                            foreach (var m in matches)
                            {
                                try { if (RecentlyPlayed.Remove(m)) anyRemoved = true; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove range match failed: {ex.Message}"); }
                            }

                            if (matches.Count == 0)
                            {
                                try { if (RecentlyPlayed.Remove(it)) anyRemoved = true; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] Remove range item fallback failed: {ex.Message}"); }
                            }
                        }
                    }

                    tcs.TrySetResult(anyRemoved);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveRangeFromHistoryAsync mutation error: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            }

            if (dispatcher?.HasThreadAccess == true)
            {
                Mutation();
            }
            else if (dispatcher != null)
            {
                if (!dispatcher.TryEnqueue(Mutation))
                {
                    tcs.TrySetResult(false);
                }
            }
            else
            {
                Mutation();
            }

            try
            {
                bool removed = await tcs.Task;
                if (removed)
                {
                    await SaveHistoryAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] RemoveRangeFromHistoryAsync await error: {ex.Message}");
            }
        }

        public async Task ClearHistoryAsync()
        {
            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
            var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;

            void Mutation()
            {
                try
                {
                    lock (_collectionLock)
                    {
                        RecentlyPlayed.Clear();
                    }
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HistoryService] ClearHistoryAsync mutation error: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            }

            if (dispatcher?.HasThreadAccess == true)
            {
                Mutation();
            }
            else if (dispatcher != null)
            {
                if (!dispatcher.TryEnqueue(Mutation))
                {
                    tcs.TrySetResult(false);
                }
            }
            else
            {
                Mutation();
            }

            try { await tcs.Task; } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[HistoryService] ClearHistoryAsync await error: {ex.Message}"); }
            await SaveHistoryAsync();
        }
    }
}
