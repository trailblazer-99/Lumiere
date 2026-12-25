using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Infrastructure.Streaming.Storage;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Streaming;
using Windows.Graphics.Imaging;
using Windows.Storage.AccessCache;
using Windows.Storage.Streams;

namespace LumiereMediaPlayer.Services.Lumex;

public sealed record PersistedShareEntry(
    Guid ShareId,
    string DisplayName,
    ShareKind Kind,
    string? FolderRootPath,
    string? FalToken,
    IReadOnlyList<string> FilePaths,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<string>? ExcludedFilePaths = null);

/// <summary>
/// Manages explicitly user-shared Lumex files and folders, builds opaque virtual catalogs off the UI thread,
/// enriches posters &amp; duration metadata, and populates CanonicalShareGuard without exposing local OS paths over the network.
/// </summary>
public sealed class LumexLocalShareProvider : ILocalShareCatalogProvider, IMediaPosterProvider
{
    private static readonly HashSet<string> SupportedVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".ts", ".m2ts"
    };

    private static readonly HashSet<string> SupportedSubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".ssa"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly CanonicalShareGuard _shareGuard;
    private readonly ITmdbService? _tmdbService;
    private readonly string _sharesFilePath;
    private readonly string _thumbsDir;
    private readonly string _peerPostersDir;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private readonly ConcurrentDictionary<Guid, string> _localFilePaths = new();
    private readonly ConcurrentDictionary<Guid, string> _localPosterPathsOrUrls = new();
    private readonly ConcurrentDictionary<Guid, string> _localBackdropUrls = new();
    private readonly ConcurrentDictionary<Guid, string> _localLogoUrls = new();
    private readonly ConcurrentDictionary<Guid, string> _localReleaseYears = new();
    private readonly ConcurrentDictionary<Guid, string> _localEpisodeTitles = new();
    private readonly ConcurrentDictionary<Guid, string> _localEpisodeStills = new();
    private readonly ConcurrentDictionary<Guid, byte> _enrichedMediaIds = new();

    private List<PersistedShareEntry> _persistedShares = new();
    private List<(VirtualShareRoot Root, string? FolderRootPath, List<(VirtualMediaItem Item, string FilePath, List<(Guid SubId, string SubPath, string Format)> Subs)> Entries)> _builtShares = new();
    private List<(Guid SubtitleVirtualId, Guid ShareId, Guid VirtualMediaId, string? FolderRootPath, string MediaFilePath, int TrackNumber, string Format, long FileSizeBytes, DateTimeOffset LastModifiedUtc)> _builtEmbeddedSubs = new();
    private long _catalogRevision = 1;

    public LumexLocalShareProvider(CanonicalShareGuard shareGuard, string? rootDir = null, ITmdbService? tmdbService = null)
    {
        _shareGuard = shareGuard;
        _tmdbService = tmdbService;
        string dir = rootDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer",
            "Lumex");
        _sharesFilePath = Path.Combine(dir, "shares.json");
        _thumbsDir = Path.Combine(dir, "thumbnails");
        _peerPostersDir = Path.Combine(dir, "posters");
    }

    public string PeerPostersCacheDirectory => _peerPostersDir;

    public string? TryGetLocalFilePath(Guid virtualMediaId) =>
        _localFilePaths.TryGetValue(virtualMediaId, out string? path) && File.Exists(path) ? path : null;

    public string? TryGetLocalPosterPathOrUrl(Guid virtualMediaId)
    {
        if (_localPosterPathsOrUrls.TryGetValue(virtualMediaId, out string? poster))
        {
            if (poster.StartsWith("http", StringComparison.OrdinalIgnoreCase) || File.Exists(poster))
            {
                return poster;
            }
        }

        string cachedThumb = Path.Combine(_thumbsDir, $"{virtualMediaId:N}.jpg");
        return File.Exists(cachedThumb) ? cachedThumb : null;
    }

    public string? TryGetLocalBackdropUrl(Guid virtualMediaId) =>
        _localBackdropUrls.TryGetValue(virtualMediaId, out string? backdrop) ? backdrop : TryGetLocalPosterPathOrUrl(virtualMediaId);

    public string? TryGetLocalLogoUrl(Guid virtualMediaId) =>
        _localLogoUrls.TryGetValue(virtualMediaId, out string? logo) ? logo : null;

    public string? TryGetLocalReleaseYear(Guid virtualMediaId) =>
        _localReleaseYears.TryGetValue(virtualMediaId, out string? year) ? year : null;

    public string? TryGetLocalEpisodeTitle(Guid virtualMediaId) =>
        _localEpisodeTitles.TryGetValue(virtualMediaId, out string? epTitle) ? epTitle : null;

    public string? TryGetLocalEpisodeStillUrl(Guid virtualMediaId) =>
        _localEpisodeStills.TryGetValue(virtualMediaId, out string? stillUrl) ? stillUrl : null;

    public event EventHandler? SharesUpdated;

    public IReadOnlyList<VirtualShareRoot> GetShareRoots()
    {
        lock (_builtShares)
        {
            return _builtShares.Select(s => s.Root).ToList();
        }
    }

    public async Task LoadAndIndexSharesAsync(CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (File.Exists(_sharesFilePath))
            {
                string json = await File.ReadAllTextAsync(_sharesFilePath, ct).ConfigureAwait(false);
                _persistedShares = JsonSerializer.Deserialize<List<PersistedShareEntry>>(json, JsonOptions) ?? new();
            }

            await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _syncLock.Release();
        }

        SharesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task AddSharedFilesAsync(IReadOnlyList<PickedMediaFile> files, CancellationToken ct = default)
    {
        if (files.Count == 0) return;

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var validPaths = files
                .Select(f => f.Path)
                .Where(p => !string.IsNullOrWhiteSpace(p) &&
                            File.Exists(p) &&
                            SupportedVideoExtensions.Contains(Path.GetExtension(p)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (validPaths.Count == 0) return;

            string displayName = validPaths.Count == 1 ? Path.GetFileNameWithoutExtension(validPaths[0]) : $"Shared Files ({validPaths.Count})";
            _persistedShares.Add(new PersistedShareEntry(
                Guid.NewGuid(),
                displayName,
                ShareKind.Files,
                FolderRootPath: null,
                FalToken: null,
                FilePaths: validPaths,
                DateTimeOffset.UtcNow));

            await SaveSharesLockedAsync(ct).ConfigureAwait(false);
            await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _syncLock.Release();
        }

        SharesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task AddSharedFolderAsync(string folderPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string normalized = Path.GetFullPath(folderPath);
            int existingIdx = _persistedShares.FindIndex(s => string.Equals(s.FolderRootPath, normalized, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
            {
                var existing = _persistedShares[existingIdx];
                if (existing.ExcludedFilePaths is { Count: > 0 })
                {
                    _persistedShares[existingIdx] = existing with
                    {
                        ExcludedFilePaths = Array.Empty<string>(),
                        UpdatedAtUtc = DateTimeOffset.UtcNow
                    };
                    await SaveSharesLockedAsync(ct).ConfigureAwait(false);
                    await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    return;
                }
            }
            else
            {
                Guid shareId = Guid.NewGuid();
                string falToken = $"lumex_folder_{shareId:N}";
                try
                {
                    var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(normalized);
                    StorageApplicationPermissions.FutureAccessList.AddOrReplace(falToken, folder);
                }
                catch
                {
                    falToken = string.Empty;
                }

                _persistedShares.Add(new PersistedShareEntry(
                    shareId,
                    new DirectoryInfo(normalized).Name,
                    ShareKind.FolderLibrary,
                    normalized,
                    falToken,
                    Array.Empty<string>(),
                    DateTimeOffset.UtcNow));

                await SaveSharesLockedAsync(ct).ConfigureAwait(false);
                await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _syncLock.Release();
        }

        SharesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveShareAsync(Guid shareId, CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var removed = _persistedShares.FirstOrDefault(s => s.ShareId == shareId);
            if (removed == null) return;

            _persistedShares.Remove(removed);
            if (!string.IsNullOrEmpty(removed.FalToken))
            {
                try { StorageApplicationPermissions.FutureAccessList.Remove(removed.FalToken); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            await SaveSharesLockedAsync(ct).ConfigureAwait(false);
            await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _syncLock.Release();
        }

        SharesUpdated?.Invoke(this, EventArgs.Empty);
    }

    public Task<bool> RemoveLocalMediaAsync(Guid virtualMediaId, CancellationToken ct = default) =>
        RemoveLocalMediaRangeAsync(new[] { virtualMediaId }, ct);

    public async Task<bool> RemoveLocalMediaRangeAsync(IEnumerable<Guid> virtualMediaIds, CancellationToken ct = default)
    {
        var requestedIds = virtualMediaIds?.Where(id => id != Guid.Empty).ToHashSet() ?? new HashSet<Guid>();
        if (requestedIds.Count == 0)
        {
            return false;
        }

        var targetsByShare = new Dictionary<Guid, List<string>>();
        var removedIds = new List<Guid>();
        lock (_builtShares)
        {
            foreach (var (root, _, entries) in _builtShares)
            {
                foreach (var entry in entries)
                {
                    if (!requestedIds.Contains(entry.Item.VirtualMediaId))
                    {
                        continue;
                    }

                    if (!targetsByShare.TryGetValue(root.ShareId, out var list))
                    {
                        list = new List<string>();
                        targetsByShare[root.ShareId] = list;
                    }
                    list.Add(entry.FilePath);
                    removedIds.Add(entry.Item.VirtualMediaId);
                }
            }
        }

        if (targetsByShare.Count == 0)
        {
            return false;
        }

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        bool modified = false;
        try
        {
            foreach (var (shareId, filePaths) in targetsByShare)
            {
                int idx = _persistedShares.FindIndex(s => s.ShareId == shareId);
                if (idx < 0)
                {
                    continue;
                }

                var targetSet = filePaths.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var share = _persistedShares[idx];
                if (share.Kind == ShareKind.Files)
                {
                    var remaining = share.FilePaths
                        .Where(p => !targetSet.Contains(Path.GetFullPath(p)))
                        .ToList();

                    if (remaining.Count == 0)
                    {
                        _persistedShares.RemoveAt(idx);
                        if (!string.IsNullOrEmpty(share.FalToken))
                        {
                            try { StorageApplicationPermissions.FutureAccessList.Remove(share.FalToken); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                    }
                    else
                    {
                        string updatedName = remaining.Count == 1
                            ? Path.GetFileNameWithoutExtension(remaining[0])
                            : $"Shared Files ({remaining.Count})";
                        _persistedShares[idx] = share with
                        {
                            DisplayName = updatedName,
                            FilePaths = remaining,
                            UpdatedAtUtc = DateTimeOffset.UtcNow
                        };
                    }
                    modified = true;
                }
                else
                {
                    var excluded = (share.ExcludedFilePaths ?? Array.Empty<string>()).ToList();
                    bool shareChanged = false;
                    foreach (string normPath in targetSet)
                    {
                        if (!excluded.Any(e => string.Equals(e, normPath, StringComparison.OrdinalIgnoreCase)))
                        {
                            excluded.Add(normPath);
                            shareChanged = true;
                        }
                    }

                    if (shareChanged)
                    {
                        _persistedShares[idx] = share with
                        {
                            ExcludedFilePaths = excluded,
                            UpdatedAtUtc = DateTimeOffset.UtcNow
                        };
                        modified = true;
                    }
                }
            }

            if (modified)
            {
                await SaveSharesLockedAsync(ct).ConfigureAwait(false);
                await RebuildCatalogLockedAsync(ct).ConfigureAwait(false);
                foreach (Guid removedId in removedIds)
                {
                    _enrichedMediaIds.TryRemove(removedId, out _);
                    _localPosterPathsOrUrls.TryRemove(removedId, out _);
                }
            }
        }
        finally
        {
            _syncLock.Release();
        }

        if (modified)
        {
            SharesUpdated?.Invoke(this, EventArgs.Empty);
        }

        return modified;
    }

    public VirtualCatalogSnapshot BuildLocalCatalogSnapshot(PeerId ownerPeerId, PeerId? targetPeerId, TrustedPeerRecord? trust)
    {
        lock (_builtShares)
        {
            var allowedRoots = new List<VirtualShareRoot>();
            var allowedItems = new List<VirtualMediaItem>();

            foreach (var (root, _, entries) in _builtShares)
            {
                if (trust != null && !trust.CanAccessShare(root.ShareId))
                {
                    continue;
                }

                allowedRoots.Add(root);
                foreach (var (item, _, _) in entries)
                {
                    // Never send local OS file paths over the wire; only pass safe HTTP/HTTPS artwork URLs.
                    string? safePoster = (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ? item.PosterUrl : null;
                    string? safeBackdrop = (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ? item.BackdropUrl : null;
                    string? safeLogo = (!string.IsNullOrEmpty(item.LogoUrl) && item.LogoUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ? item.LogoUrl : null;
                    var wireItem = (safePoster == item.PosterUrl && safeBackdrop == item.BackdropUrl && safeLogo == item.LogoUrl)
                        ? item
                        : item with { PosterUrl = safePoster, BackdropUrl = safeBackdrop, LogoUrl = safeLogo };
                    allowedItems.Add(wireItem);
                }
            }

            return new VirtualCatalogSnapshot(ownerPeerId, _catalogRevision, DateTimeOffset.UtcNow, allowedRoots, allowedItems);
        }
    }

    public IReadOnlyList<VirtualMediaItem> GetLocalPoolableLibraryItems()
    {
        lock (_builtShares)
        {
            var items = new List<VirtualMediaItem>();
            foreach (var (_, _, entries) in _builtShares)
            {
                foreach (var (item, _, _) in entries)
                {
                    if (item.IsVideo)
                    {
                        items.Add(item);
                    }
                }
            }

            return items;
        }
    }

    private Task RebuildCatalogLockedAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var nextBuilt = new List<(VirtualShareRoot, string?, List<(VirtualMediaItem, string, List<(Guid, string, string)>)>)>();
            var nextEmbeddedSubs = new List<(Guid, Guid, Guid, string?, string, int, string, long, DateTimeOffset)>();

            foreach (var share in _persistedShares)
            {
                ct.ThrowIfCancellationRequested();
                var excludedSet = new HashSet<string>(
                    share.ExcludedFilePaths ?? Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);

                var fileList = new List<string>();
                if (share.Kind == ShareKind.FolderLibrary && !string.IsNullOrWhiteSpace(share.FolderRootPath) && Directory.Exists(share.FolderRootPath))
                {
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(share.FolderRootPath, "*.*", SearchOption.AllDirectories))
                        {
                            if (SupportedVideoExtensions.Contains(Path.GetExtension(file)) && !excludedSet.Contains(Path.GetFullPath(file)))
                            {
                                fileList.Add(file);
                            }
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                else
                {
                    fileList.AddRange(share.FilePaths.Where(p =>
                        File.Exists(p) &&
                        SupportedVideoExtensions.Contains(Path.GetExtension(p)) &&
                        !excludedSet.Contains(Path.GetFullPath(p))));
                }

                var entries = new List<(VirtualMediaItem, string, List<(Guid, string, string)>)>();
                foreach (string path in fileList)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!CanonicalShareGuard.TryValidateContainedFile(path, share.FolderRootPath, out string safePath))
                    {
                        continue;
                    }

                    var (vItem, subEntries, embeddedEntries) = BuildVirtualItem(share.ShareId, safePath);
                    entries.Add((vItem, safePath, subEntries));
                    foreach (var emb in embeddedEntries)
                    {
                        nextEmbeddedSubs.Add((emb.SubtitleVirtualId, share.ShareId, vItem.VirtualMediaId, share.FolderRootPath, safePath, emb.TrackNumber, emb.Format, vItem.FileSizeBytes, vItem.LastModifiedUtc));
                    }
                }

                var root = new VirtualShareRoot(share.ShareId, share.DisplayName, share.Kind, entries.Count, DateTimeOffset.UtcNow);
                nextBuilt.Add((root, share.FolderRootPath, entries));
            }

            _localFilePaths.Clear();
            foreach (var (_, _, shareEntries) in nextBuilt)
            {
                foreach (var (vItem, safePath, _) in shareEntries)
                {
                    _localFilePaths[vItem.VirtualMediaId] = safePath;
                }
            }

            lock (_builtShares)
            {
                _builtShares = nextBuilt;
                _builtEmbeddedSubs = nextEmbeddedSubs;
                _catalogRevision++;
            }

            _shareGuard.RebuildIndex(nextBuilt.Select(s => (
                s.Item1,
                s.Item2,
                (IReadOnlyList<(VirtualMediaItem, string, IReadOnlyList<(Guid, string, string)>)>)s.Item3
                    .Select(e => (e.Item1, e.Item2, (IReadOnlyList<(Guid, string, string)>)e.Item3))
                    .ToList())));
            _shareGuard.UpdateEmbeddedSubtitles(nextEmbeddedSubs);

            var pendingEnrich = nextBuilt
                .SelectMany(s => s.Item3.Select(e => (e.Item1, e.Item2)))
                .Where(pair => pair.Item1.FileSizeBytes >= 16 * 1024 && !_enrichedMediaIds.ContainsKey(pair.Item1.VirtualMediaId))
                .ToList();
            if (pendingEnrich.Count > 0)
            {
                _ = Task.Run(() => EnrichSharesInBackgroundAsync(pendingEnrich), CancellationToken.None);
            }
        }, ct);
    }

    public async Task<ReadOnlyMemory<byte>> GetPosterBytesAsync(Guid virtualMediaId, string canonicalPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(canonicalPath) || !File.Exists(canonicalPath))
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        string cachedThumb = Path.Combine(_thumbsDir, $"{virtualMediaId:N}.jpg");
        if (File.Exists(cachedThumb))
        {
            byte[] cachedBytes = await File.ReadAllBytesAsync(cachedThumb, ct).ConfigureAwait(false);
            if (cachedBytes.Length > 0 && cachedBytes.Length <= 512 * 1024)
            {
                return cachedBytes;
            }
        }

        if (_localPosterPathsOrUrls.TryGetValue(virtualMediaId, out string? existingPoster) &&
            !existingPoster.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(existingPoster))
        {
            byte[] localBytes = await File.ReadAllBytesAsync(existingPoster, ct).ConfigureAwait(false);
            if (localBytes.Length > 0 && localBytes.Length <= 512 * 1024)
            {
                return localBytes;
            }
        }

        string? generated = await ExtractAndCacheFrameThumbnailAsync(virtualMediaId, canonicalPath, 2.0, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(generated) && File.Exists(generated))
        {
            byte[] genBytes = await File.ReadAllBytesAsync(generated, ct).ConfigureAwait(false);
            if (genBytes.Length > 0 && genBytes.Length <= 512 * 1024)
            {
                return genBytes;
            }
        }

        return ReadOnlyMemory<byte>.Empty;
    }

    private (VirtualMediaItem Item, List<(Guid SubId, string SubPath, string Format)> Subs, List<(Guid SubtitleVirtualId, int TrackNumber, string Format)> EmbeddedSubs) BuildVirtualItem(Guid shareId, string filePath)
    {
        var fi = new FileInfo(filePath);
        string ext = fi.Extension.ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        Guid virtualId = CreateDeterministicGuid($"{shareId:N}|{filePath.ToLowerInvariant()}");

        MediaItem? libraryMatch = FindLibraryTrackMatch(filePath, baseName, fi.Length);
        var containerTracks = MediaTrackFormatHelper.GetContainerTracks(filePath);
        var vidTrack = containerTracks.FirstOrDefault(t => t.TrackType == 1);
        var audTracks = containerTracks.Where(t => t.TrackType == 2).ToList();

        TimeSpan duration = libraryMatch != null && libraryMatch.Duration > TimeSpan.Zero ? libraryMatch.Duration : TimeSpan.Zero;
        int width = ParseWidth(libraryMatch?.Resolution);
        int height = ParseHeight(libraryMatch?.Resolution);

        if ((duration <= TimeSpan.Zero || width <= 0) && fi.Length >= 16 * 1024)
        {
            try
            {
                using var tagFile = TagLib.File.Create(filePath);
                if (tagFile?.Properties != null)
                {
                    if (duration <= TimeSpan.Zero && tagFile.Properties.Duration > TimeSpan.Zero)
                    {
                        duration = tagFile.Properties.Duration;
                    }
                    if (width <= 0 && tagFile.Properties.VideoWidth > 0)
                    {
                        width = tagFile.Properties.VideoWidth;
                    }
                    if (height <= 0 && tagFile.Properties.VideoHeight > 0)
                    {
                        height = tagFile.Properties.VideoHeight;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        var virtualAudios = audTracks.Select(a => new VirtualAudioTrack(
            a.Number,
            a.CodecId,
            a.Language,
            a.Channels,
            IsLossless: a.CodecId.Contains("truehd", StringComparison.OrdinalIgnoreCase) ||
                        a.CodecId.Contains("flac", StringComparison.OrdinalIgnoreCase) ||
                        a.CodecId.Contains("dts", StringComparison.OrdinalIgnoreCase) ||
                        a.CodecId.Contains("pcm", StringComparison.OrdinalIgnoreCase),
            Title: a.Name)).ToList();

        var sidecarSubs = new List<(Guid, string, string)>();
        var embeddedSubs = new List<(Guid SubtitleVirtualId, int TrackNumber, string Format)>();
        var virtualSubs = new List<VirtualSubtitleTrack>();
        var seenSubPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? dir = fi.DirectoryName;
            if (!string.IsNullOrEmpty(dir))
            {
                void AddSubtitleCandidate(string candidate)
                {
                    if (!seenSubPaths.Add(candidate)) return;
                    string subExt = Path.GetExtension(candidate);
                    if (!SupportedSubtitleExtensions.Contains(subExt)) return;

                    Guid subId = CreateDeterministicGuid($"sub|{virtualId:N}|{candidate.ToLowerInvariant()}");
                    string fmt = subExt.TrimStart('.').ToLowerInvariant();
                    string subStem = Path.GetFileNameWithoutExtension(candidate);
                    string lang = Playback.PlaybackChapterService.InferSubtitleLanguage(subStem, baseName);
                    string label = string.IsNullOrWhiteSpace(lang) || string.Equals(lang, "und", StringComparison.OrdinalIgnoreCase)
                        ? Path.GetFileName(candidate)
                        : $"{Path.GetFileName(candidate)} ({lang.ToUpperInvariant()})";
                    sidecarSubs.Add((subId, candidate, fmt));
                    virtualSubs.Add(new VirtualSubtitleTrack(subId, lang, fmt, label));
                }

                foreach (string candidate in Directory.EnumerateFiles(dir, $"{baseName}*"))
                {
                    AddSubtitleCandidate(candidate);
                }

                foreach (string subFolderName in new[] { "Subs", "Subtitles" })
                {
                    string subDir = Path.Combine(dir, subFolderName);
                    if (!Directory.Exists(subDir)) continue;

                    // Single-movie folders commonly place "English.srt" inside Subs\; match exact stem first, or include all sidecars when the video folder holds only one video.
                    var candidates = Directory.EnumerateFiles(subDir).Where(p => SupportedSubtitleExtensions.Contains(Path.GetExtension(p))).ToList();
                    var matching = candidates.Where(p => Path.GetFileNameWithoutExtension(p).StartsWith(baseName, StringComparison.OrdinalIgnoreCase)).ToList();
                    var toAdd = matching.Count > 0
                        ? matching
                        : (Directory.EnumerateFiles(dir).Count(p => SupportedVideoExtensions.Contains(Path.GetExtension(p))) <= 1 ? candidates : new List<string>());
                    foreach (string candidate in toAdd)
                    {
                        AddSubtitleCandidate(candidate);
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        // Also expose embedded Matroska text subtitles (S_TEXT/UTF8, S_TEXT/ASS, S_TEXT/SSA) so transcoded
        // fMP4 tiers (480p-4K) carry subtitles even when no sidecar .srt/.vtt file exists on disk.
        if (ext is ".mkv" or ".webm")
        {
            try
            {
                var mkvTextSubs = MatroskaSubtitleExtractor.EnumerateTextSubtitleTracks(filePath);
                foreach (var st in mkvTextSubs)
                {
                    Guid subId = CreateDeterministicGuid($"embsub|{virtualId:N}|{st.TrackNumber}");
                    string lang = string.IsNullOrWhiteSpace(st.Language) ? "und" : st.Language.Trim().ToLowerInvariant();
                    string fmtUpper = st.OutputFormat.ToUpperInvariant();
                    string baseLabel = !string.IsNullOrWhiteSpace(st.Name)
                        ? st.Name.Trim()
                        : (lang != "und" ? lang.ToUpperInvariant() : $"Track {st.TrackNumber}");
                    string label = $"{baseLabel} (Embedded {fmtUpper})";
                    embeddedSubs.Add((subId, st.TrackNumber, st.OutputFormat));
                    virtualSubs.Add(new VirtualSubtitleTrack(subId, lang, st.OutputFormat, label, st.IsDefault, st.IsForced, IsEmbedded: true));
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        long estimatedBitrate = 25_000_000;
        if (duration > TimeSpan.Zero && fi.Length > 0)
        {
            estimatedBitrate = (long)((fi.Length * 8.0) / duration.TotalSeconds);
        }
        else if (fi.Length > 5L * 1024 * 1024 * 1024)
        {
            estimatedBitrate = 55_000_000;
        }
        else if (fi.Length < 100L * 1024 * 1024)
        {
            estimatedBitrate = 4_000_000;
        }

        string? wirePosterUrl = null;
        if (!string.IsNullOrWhiteSpace(libraryMatch?.PosterUrl))
        {
            if (libraryMatch.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                wirePosterUrl = libraryMatch.PosterUrl;
                _localPosterPathsOrUrls[virtualId] = wirePosterUrl;
            }
            else if (File.Exists(libraryMatch.PosterUrl))
            {
                _localPosterPathsOrUrls[virtualId] = libraryMatch.PosterUrl;
            }
        }

        string? wireBackdropUrl = null;
        if (!string.IsNullOrWhiteSpace(libraryMatch?.BackdropUrl))
        {
            if (libraryMatch.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                wireBackdropUrl = libraryMatch.BackdropUrl;
                _localBackdropUrls[virtualId] = wireBackdropUrl;
            }
            else if (File.Exists(libraryMatch.BackdropUrl))
            {
                _localBackdropUrls[virtualId] = libraryMatch.BackdropUrl;
            }
        }

        string? wireLogoUrl = (!string.IsNullOrWhiteSpace(libraryMatch?.LogoUrl) && libraryMatch.LogoUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            ? libraryMatch.LogoUrl
            : null;
        if (!string.IsNullOrWhiteSpace(wireLogoUrl))
        {
            _localLogoUrls[virtualId] = wireLogoUrl;
        }

        if (libraryMatch != null && !string.IsNullOrWhiteSpace(libraryMatch.EpisodeTitle))
        {
            _localEpisodeTitles[virtualId] = libraryMatch.EpisodeTitle.Trim();
        }
        if (libraryMatch != null && !string.IsNullOrWhiteSpace(libraryMatch.EpisodeStillUrl))
        {
            _localEpisodeStills[virtualId] = libraryMatch.EpisodeStillUrl;
        }

        string? releaseYear = !string.IsNullOrWhiteSpace(libraryMatch?.ReleaseYear)
            ? libraryMatch.ReleaseYear
            : ext.TrimStart('.').ToUpperInvariant();
        _localReleaseYears[virtualId] = releaseYear;

        string cachedThumb = Path.Combine(_thumbsDir, $"{virtualId:N}.jpg");
        if (wirePosterUrl == null && File.Exists(cachedThumb))
        {
            _localPosterPathsOrUrls.TryAdd(virtualId, cachedThumb);
        }

        bool isVideo = SupportedVideoExtensions.Contains(ext);
        if (isVideo && width <= 0)
        {
            width = 3840;
            height = fi.Length > 4L * 1024 * 1024 * 1024 ? 2160 : 1080;
        }

        string resolvedHdr = !string.IsNullOrWhiteSpace(vidTrack?.HdrFormat)
            ? vidTrack.HdrFormat
            : (!string.IsNullOrWhiteSpace(libraryMatch?.HdrFormat) ? libraryMatch.HdrFormat : "SDR");

        TvEpisodeInfo? tvInfo = null;
        if (libraryMatch != null &&
            !string.IsNullOrWhiteSpace(libraryMatch.SeriesTitle) &&
            libraryMatch.SeasonNumber > 0 &&
            libraryMatch.EpisodeNumber > 0)
        {
            tvInfo = new TvEpisodeInfo(
                libraryMatch.SeriesTitle.Trim(),
                libraryMatch.SeasonNumber,
                libraryMatch.EpisodeNumber,
                !string.IsNullOrWhiteSpace(libraryMatch.EpisodeTitle)
                    ? libraryMatch.EpisodeTitle.Trim()
                    : $"Episode {libraryMatch.EpisodeNumber}");
        }
        else
        {
            tvInfo = TvShowHelper.ExtractTvEpisodeInfo(new MediaItem
            {
                Title = baseName,
                SourcePath = filePath,
                Kind = MediaKind.Video
            });
        }

        var item = new VirtualMediaItem(
            VirtualMediaId: virtualId,
            ShareId: shareId,
            Title: baseName,
            SeriesTitle: tvInfo?.SeriesTitle,
            SeasonNumber: tvInfo?.SeasonNumber,
            EpisodeNumber: tvInfo?.EpisodeNumber,
            FileSizeBytes: fi.Length,
            Duration: duration,
            ContainerExtension: ext,
            VideoCodec: vidTrack?.CodecId ?? (ext == ".mkv" ? "hevc" : "h264"),
            AudioCodec: audTracks.FirstOrDefault()?.CodecId ?? "aac",
            AverageBitrateBps: Math.Max(500_000, estimatedBitrate),
            Width: width,
            Height: height,
            FrameRate: vidTrack?.FrameRate ?? 23.976,
            HdrFormat: resolvedHdr,
            ContentHashPrefix: $"{baseName}|{fi.Length}",
            SidecarSubtitles: virtualSubs,
            AudioTracks: virtualAudios,
            LastModifiedUtc: new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
            PosterUrl: wirePosterUrl,
            BackdropUrl: wireBackdropUrl,
            LogoUrl: wireLogoUrl,
            ReleaseYear: releaseYear);

        return (item, sidecarSubs, embeddedSubs);
    }

    private async Task EnrichSharesInBackgroundAsync(List<(VirtualMediaItem Item, string FilePath)> targets)
    {
        bool anyChanged = false;

        foreach (var (item, filePath) in targets)
        {
            if (!_enrichedMediaIds.TryAdd(item.VirtualMediaId, 1) || !File.Exists(filePath))
            {
                continue;
            }

            try
            {
                TimeSpan resolvedDuration = item.Duration;
                int resolvedW = item.Width;
                int resolvedH = item.Height;

                if (resolvedDuration <= TimeSpan.Zero)
                {
                    try
                    {
                        var storageFile = await Windows.Storage.StorageFile.GetFileFromPathAsync(filePath).AsTask().ConfigureAwait(false);
                        var vp = await storageFile.Properties.GetVideoPropertiesAsync().AsTask().ConfigureAwait(false);
                        if (vp.Duration > TimeSpan.Zero)
                        {
                            resolvedDuration = vp.Duration;
                        }
                        if (vp.Width > 0 && vp.Height > 0)
                        {
                            resolvedW = (int)vp.Width;
                            resolvedH = (int)vp.Height;
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                string? httpPosterUrl = item.PosterUrl;
                string? httpBackdropUrl = item.BackdropUrl;
                string? httpLogoUrl = item.LogoUrl;
                string? resolvedYear = item.ReleaseYear;
                string? resolvedSeries = item.SeriesTitle;
                int? resolvedSeason = item.SeasonNumber;
                int? resolvedEpisode = item.EpisodeNumber;

                bool needsTmdbLookup = string.IsNullOrWhiteSpace(httpPosterUrl) ||
                    string.IsNullOrWhiteSpace(httpBackdropUrl) ||
                    string.IsNullOrWhiteSpace(httpLogoUrl) ||
                    string.IsNullOrWhiteSpace(resolvedSeries) ||
                    !_localEpisodeStills.ContainsKey(item.VirtualMediaId);

                if (needsTmdbLookup &&
                    _tmdbService != null &&
                    !VideoMetadataHelper.IsLikelyPersonalOrScreenRecording(item.Title, filePath))
                {
                    var tmdbArt = await TryResolveTmdbArtworkAsync(item.Title, filePath, item).ConfigureAwait(false);
                    httpPosterUrl ??= tmdbArt.PosterUrl;
                    httpBackdropUrl ??= tmdbArt.BackdropUrl;
                    httpLogoUrl ??= tmdbArt.LogoUrl;
                    if (!string.IsNullOrWhiteSpace(tmdbArt.ReleaseYear))
                    {
                        resolvedYear = tmdbArt.ReleaseYear;
                    }
                    if (string.IsNullOrWhiteSpace(resolvedSeries) && !string.IsNullOrWhiteSpace(tmdbArt.SeriesTitle))
                    {
                        resolvedSeries = tmdbArt.SeriesTitle;
                        resolvedSeason ??= tmdbArt.SeasonNumber;
                        resolvedEpisode ??= tmdbArt.EpisodeNumber;
                    }
                    if (!string.IsNullOrWhiteSpace(tmdbArt.EpisodeTitle))
                    {
                        _localEpisodeTitles[item.VirtualMediaId] = tmdbArt.EpisodeTitle;
                        anyChanged = true;
                    }
                    if (!string.IsNullOrWhiteSpace(tmdbArt.EpisodeStillUrl))
                    {
                        _localEpisodeStills[item.VirtualMediaId] = tmdbArt.EpisodeStillUrl;
                        anyChanged = true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(httpPosterUrl))
                {
                    _localPosterPathsOrUrls[item.VirtualMediaId] = httpPosterUrl;
                }
                if (!string.IsNullOrWhiteSpace(httpBackdropUrl))
                {
                    _localBackdropUrls[item.VirtualMediaId] = httpBackdropUrl;
                }
                if (!string.IsNullOrWhiteSpace(httpLogoUrl))
                {
                    _localLogoUrls[item.VirtualMediaId] = httpLogoUrl;
                }
                if (!string.IsNullOrWhiteSpace(resolvedYear))
                {
                    _localReleaseYears[item.VirtualMediaId] = resolvedYear;
                }

                if (string.IsNullOrWhiteSpace(httpPosterUrl))
                {
                    double thumbTime = resolvedDuration > TimeSpan.FromSeconds(25)
                        ? Math.Min(60.0, resolvedDuration.TotalSeconds * 0.12)
                        : 1.0;
                    string? thumbPath = await ExtractAndCacheFrameThumbnailAsync(item.VirtualMediaId, filePath, thumbTime, CancellationToken.None).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(thumbPath))
                    {
                        _localPosterPathsOrUrls[item.VirtualMediaId] = thumbPath;
                        _localBackdropUrls.TryAdd(item.VirtualMediaId, thumbPath);
                        anyChanged = true;
                    }
                }

                if (resolvedDuration != item.Duration ||
                    resolvedW != item.Width ||
                    resolvedH != item.Height ||
                    !string.Equals(httpPosterUrl, item.PosterUrl, StringComparison.Ordinal) ||
                    !string.Equals(httpBackdropUrl, item.BackdropUrl, StringComparison.Ordinal) ||
                    !string.Equals(httpLogoUrl, item.LogoUrl, StringComparison.Ordinal) ||
                    !string.Equals(resolvedYear, item.ReleaseYear, StringComparison.Ordinal) ||
                    !string.Equals(resolvedSeries, item.SeriesTitle, StringComparison.Ordinal) ||
                    resolvedSeason != item.SeasonNumber ||
                    resolvedEpisode != item.EpisodeNumber)
                {
                    long updatedBitrate = resolvedDuration > TimeSpan.Zero && item.FileSizeBytes > 0
                        ? Math.Max(500_000, (long)((item.FileSizeBytes * 8.0) / resolvedDuration.TotalSeconds))
                        : item.AverageBitrateBps;

                    var updatedItem = item with
                    {
                        SeriesTitle = resolvedSeries,
                        SeasonNumber = resolvedSeason,
                        EpisodeNumber = resolvedEpisode,
                        Duration = resolvedDuration,
                        Width = resolvedW,
                        Height = resolvedH,
                        AverageBitrateBps = updatedBitrate,
                        PosterUrl = httpPosterUrl,
                        BackdropUrl = httpBackdropUrl,
                        LogoUrl = httpLogoUrl,
                        ReleaseYear = resolvedYear
                    };

                    if (ReplaceBuiltItem(updatedItem))
                    {
                        anyChanged = true;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        if (anyChanged)
        {
            SharesUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool ReplaceBuiltItem(VirtualMediaItem updated)
    {
        bool replaced = false;
        lock (_builtShares)
        {
            foreach (var (_, _, entries) in _builtShares)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Item.VirtualMediaId == updated.VirtualMediaId)
                    {
                        entries[i] = (updated, entries[i].FilePath, entries[i].Subs);
                        replaced = true;
                        break;
                    }
                }
            }

            if (replaced)
            {
                _catalogRevision++;
                _shareGuard.RebuildIndex(_builtShares.Select(s => (
                    s.Item1,
                    s.Item2,
                    (IReadOnlyList<(VirtualMediaItem, string, IReadOnlyList<(Guid, string, string)>)>)s.Item3
                        .Select(e => (e.Item1, e.Item2, (IReadOnlyList<(Guid, string, string)>)e.Item3))
                        .ToList())));
            }
        }

        return replaced;
    }

    private sealed record TmdbResolvedShareMetadata(
        string? PosterUrl,
        string? BackdropUrl,
        string? LogoUrl,
        string? ReleaseYear,
        string? SeriesTitle = null,
        int? SeasonNumber = null,
        int? EpisodeNumber = null,
        string? EpisodeTitle = null,
        string? EpisodeStillUrl = null);

    private async Task<TmdbResolvedShareMetadata> TryResolveTmdbArtworkAsync(string title, string filePath, VirtualMediaItem? existing = null)
    {
        if (_tmdbService == null)
        {
            return new TmdbResolvedShareMetadata(null, null, null, null);
        }

        try
        {
            string? year = null;
            var yearMatch = Regex.Match(Path.GetFileName(filePath), @"\b((?:19|20)\d{2})\b");
            if (yearMatch.Success)
            {
                year = yearMatch.Groups[1].Value;
            }

            var probe = new MediaItem
            {
                Title = title,
                SourcePath = filePath,
                Kind = MediaKind.Video,
                SeriesTitle = existing?.SeriesTitle,
                SeasonNumber = existing?.SeasonNumber ?? 0,
                EpisodeNumber = existing?.EpisodeNumber ?? 0
            };
            var ep = VideoMetadataHelper.TryCreateEpisodeLookup(probe);
            if (ep != null)
            {
                var tvResults = await _tmdbService.SearchTvShowsAsync(ep.SeriesTitle).ConfigureAwait(false);
                var show = VideoMetadataHelper.SelectBestMatch(tvResults, ep.SeriesTitle, year);
                if (show == null)
                {
                    return new TmdbResolvedShareMetadata(null, null, null, null);
                }

                var (cleanBackdrop, showLogo) = await _tmdbService.GetTvShowBackdropAndLogoAsync(show.Id).ConfigureAwait(false);
                string? posterUrl = !string.IsNullOrWhiteSpace(show.PosterPath) ? $"https://image.tmdb.org/t/p/w500{show.PosterPath}" : null;
                string? backdropUrl = cleanBackdrop ?? (!string.IsNullOrWhiteSpace(show.BackdropPath) ? $"https://image.tmdb.org/t/p/w1280{show.BackdropPath}" : null);
                string? releaseYear = !string.IsNullOrWhiteSpace(show.FirstAirDate) && show.FirstAirDate.Length >= 4
                    ? show.FirstAirDate.Substring(0, 4)
                    : year;

                string? episodeTitle = null;
                string? episodeStillUrl = null;
                try
                {
                    var tmdbEp = await _tmdbService.GetTvEpisodeAsync(show.Id, ep.SeasonNumber, ep.EpisodeNumber).ConfigureAwait(false);
                    if (tmdbEp != null)
                    {
                        episodeTitle = !string.IsNullOrWhiteSpace(tmdbEp.Name) ? tmdbEp.Name.Trim() : null;
                        episodeStillUrl = !string.IsNullOrWhiteSpace(tmdbEp.StillPath) ? $"https://image.tmdb.org/t/p/w300{tmdbEp.StillPath}" : null;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                return new TmdbResolvedShareMetadata(
                    posterUrl,
                    backdropUrl,
                    showLogo,
                    releaseYear,
                    !string.IsNullOrWhiteSpace(show.Name) ? show.Name.Trim() : ep.SeriesTitle,
                    ep.SeasonNumber,
                    ep.EpisodeNumber,
                    episodeTitle,
                    episodeStillUrl);
            }

            string cleanTitle = VideoMetadataHelper.CleanVideoTitle(title);
            if (string.IsNullOrWhiteSpace(cleanTitle))
            {
                return new TmdbResolvedShareMetadata(null, null, null, null);
            }

            var movies = await _tmdbService.SearchMoviesAsync(cleanTitle).ConfigureAwait(false);
            var best = VideoMetadataHelper.SelectBestMatch(movies, cleanTitle, year);
            if (best == null)
            {
                return new TmdbResolvedShareMetadata(null, null, null, null);
            }

            var (movieBackdrop, movieLogo) = await _tmdbService.GetMovieBackdropAndLogoAsync(best.Id).ConfigureAwait(false);
            string? mPoster = !string.IsNullOrWhiteSpace(best.PosterPath) ? $"https://image.tmdb.org/t/p/w500{best.PosterPath}" : null;
            string? mBackdrop = movieBackdrop ?? (!string.IsNullOrWhiteSpace(best.BackdropPath) ? $"https://image.tmdb.org/t/p/w1280{best.BackdropPath}" : null);
            string? mYear = !string.IsNullOrWhiteSpace(best.ReleaseDate) && best.ReleaseDate.Length >= 4
                ? best.ReleaseDate.Substring(0, 4)
                : year;
            return new TmdbResolvedShareMetadata(mPoster, mBackdrop, movieLogo, mYear);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return new TmdbResolvedShareMetadata(null, null, null, null);
    }

    private async Task<string?> ExtractAndCacheFrameThumbnailAsync(Guid virtualMediaId, string filePath, double seekSeconds, CancellationToken ct)
    {
        try
        {
            string outPath = Path.Combine(_thumbsDir, $"{virtualMediaId:N}.jpg");
            if (File.Exists(outPath))
            {
                return outPath;
            }

            byte[]? bgra = MediaFoundationThumbnailExtractor.ExtractThumbnailBgra(filePath, seekSeconds, 480, 270);
            if (bgra == null || bgra.Length == 0)
            {
                return null;
            }

            Directory.CreateDirectory(_thumbsDir);
            using var memStream = new MemoryStream();
            using var rasOut = memStream.AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, rasOut).AsTask(ct).ConfigureAwait(false);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                480,
                270,
                96,
                96,
                bgra);
            await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);

            byte[] jpgBytes = memStream.ToArray();
            if (jpgBytes.Length == 0)
            {
                return null;
            }

            await File.WriteAllBytesAsync(outPath, jpgBytes, ct).ConfigureAwait(false);
            return outPath;
        }
        catch
        {
            return null;
        }
    }

    private static MediaItem? FindLibraryTrackMatch(string filePath, string baseName, long fileSize)
    {
        try
        {
            string norm = Path.GetFullPath(filePath);
            var all = MediaLibraryService.AllTracks;
            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (!string.IsNullOrWhiteSpace(t.SourcePath) &&
                    string.Equals(Path.GetFullPath(t.SourcePath), norm, StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }

            for (int i = 0; i < all.Count; i++)
            {
                var t = all[i];
                if (t.FileSize == fileSize &&
                    !string.IsNullOrWhiteSpace(t.SourcePath) &&
                    string.Equals(Path.GetFileNameWithoutExtension(t.SourcePath), baseName, StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return null;
    }

    private async Task SaveSharesLockedAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_sharesFilePath)!);
        string json = JsonSerializer.Serialize(_persistedShares, JsonOptions);
        await File.WriteAllTextAsync(_sharesFilePath, json, ct).ConfigureAwait(false);
    }

    private static Guid CreateDeterministicGuid(string key)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static int ParseWidth(string? resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution)) return 0;
        int x = resolution.IndexOf('x', StringComparison.OrdinalIgnoreCase);
        return x > 0 && int.TryParse(resolution[..x].Trim(), out int w) ? w : 0;
    }

    private static int ParseHeight(string? resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution)) return 0;
        int x = resolution.IndexOf('x', StringComparison.OrdinalIgnoreCase);
        if (x > 0 && int.TryParse(resolution[(x + 1)..].Split(' ')[0].Trim(), out int h)) return h;
        return 0;
    }
}
