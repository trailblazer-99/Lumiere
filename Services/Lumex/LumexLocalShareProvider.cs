using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Infrastructure.Streaming.Storage;
using LumiereMediaPlayer.Helpers;
using Windows.Storage.AccessCache;

namespace LumiereMediaPlayer.Services.Lumex;

public sealed record PersistedShareEntry(
    Guid ShareId,
    string DisplayName,
    ShareKind Kind,
    string? FolderRootPath,
    string? FalToken,
    IReadOnlyList<string> FilePaths,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Manages explicitly user-shared Lumex files and folders, builds opaque virtual catalogs off the UI thread,
/// and populates CanonicalShareGuard without exposing local OS paths over the network.
/// </summary>
public sealed class LumexLocalShareProvider : ILocalShareCatalogProvider
{
    private static readonly HashSet<string> SupportedMediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".ts", ".m2ts",
        ".mp3", ".flac", ".wav", ".aac", ".m4a", ".ogg", ".opus", ".alac"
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
    private readonly string _sharesFilePath;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private List<PersistedShareEntry> _persistedShares = new();
    private List<(VirtualShareRoot Root, string? FolderRootPath, List<(VirtualMediaItem Item, string FilePath, List<(Guid SubId, string SubPath, string Format)> Subs)> Entries)> _builtShares = new();
    private long _catalogRevision = 1;

    public LumexLocalShareProvider(CanonicalShareGuard shareGuard, string? rootDir = null)
    {
        _shareGuard = shareGuard;
        string dir = rootDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer",
            "Lumex");
        _sharesFilePath = Path.Combine(dir, "shares.json");
    }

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
            var validPaths = files.Select(f => f.Path).Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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
            if (_persistedShares.Any(s => string.Equals(s.FolderRootPath, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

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
                try { StorageApplicationPermissions.FutureAccessList.Remove(removed.FalToken); } catch { }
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
                    allowedItems.Add(item);
                }
            }

            return new VirtualCatalogSnapshot(ownerPeerId, _catalogRevision, DateTimeOffset.UtcNow, allowedRoots, allowedItems);
        }
    }

    public IReadOnlyList<VirtualMediaItem> GetLocalPoolableLibraryItems()
    {
        var items = new List<VirtualMediaItem>();
        foreach (var track in MediaLibraryService.VideoTracks)
        {
            if (string.IsNullOrEmpty(track.SourcePath)) continue;

            items.Add(new VirtualMediaItem(
                VirtualMediaId: CreateDeterministicGuid($"local|{track.SourcePath}"),
                ShareId: Guid.Empty,
                Title: track.Title,
                SeriesTitle: track.SeriesTitle,
                SeasonNumber: track.IsSeries ? track.SeasonNumber : null,
                EpisodeNumber: track.IsSeries ? track.EpisodeNumber : null,
                FileSizeBytes: track.FileSize,
                Duration: track.Duration,
                ContainerExtension: track.FileExtension ?? Path.GetExtension(track.SourcePath),
                VideoCodec: track.Codec ?? "Unknown",
                AudioCodec: track.AudioFormat ?? "Unknown",
                AverageBitrateBps: track.Bitrate,
                Width: ParseWidth(track.Resolution),
                Height: ParseHeight(track.Resolution),
                FrameRate: track.FrameRate,
                HdrFormat: track.HdrFormat ?? "SDR",
                ContentHashPrefix: $"{track.Title}|{track.FileSize}",
                SidecarSubtitles: Array.Empty<VirtualSubtitleTrack>(),
                AudioTracks: Array.Empty<VirtualAudioTrack>(),
                LastModifiedUtc: track.LastModifiedUtc == default ? DateTimeOffset.UtcNow : new DateTimeOffset(DateTime.SpecifyKind(track.LastModifiedUtc, DateTimeKind.Utc))));
        }

        return items;
    }

    private Task RebuildCatalogLockedAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var nextBuilt = new List<(VirtualShareRoot, string?, List<(VirtualMediaItem, string, List<(Guid, string, string)>)>)>();

            foreach (var share in _persistedShares)
            {
                ct.ThrowIfCancellationRequested();
                var fileList = new List<string>();
                if (share.Kind == ShareKind.FolderLibrary && !string.IsNullOrWhiteSpace(share.FolderRootPath) && Directory.Exists(share.FolderRootPath))
                {
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(share.FolderRootPath, "*.*", SearchOption.AllDirectories))
                        {
                            if (SupportedMediaExtensions.Contains(Path.GetExtension(file)))
                            {
                                fileList.Add(file);
                            }
                        }
                    }
                    catch { }
                }
                else
                {
                    fileList.AddRange(share.FilePaths.Where(File.Exists));
                }

                var entries = new List<(VirtualMediaItem, string, List<(Guid, string, string)>)>();
                foreach (string path in fileList)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!CanonicalShareGuard.TryValidateContainedFile(path, share.FolderRootPath, out string safePath))
                    {
                        continue;
                    }

                    var (vItem, subEntries) = BuildVirtualItem(share.ShareId, safePath);
                    entries.Add((vItem, safePath, subEntries));
                }

                var root = new VirtualShareRoot(share.ShareId, share.DisplayName, share.Kind, entries.Count, DateTimeOffset.UtcNow);
                nextBuilt.Add((root, share.FolderRootPath, entries));
            }

            lock (_builtShares)
            {
                _builtShares = nextBuilt;
                _catalogRevision++;
            }

            _shareGuard.RebuildIndex(nextBuilt.Select(s => (
                s.Item1,
                s.Item2,
                (IReadOnlyList<(VirtualMediaItem, string, IReadOnlyList<(Guid, string, string)>)>)s.Item3
                    .Select(e => (e.Item1, e.Item2, (IReadOnlyList<(Guid, string, string)>)e.Item3))
                    .ToList())));
        }, ct);
    }

    private static (VirtualMediaItem Item, List<(Guid SubId, string SubPath, string Format)> Subs) BuildVirtualItem(Guid shareId, string filePath)
    {
        var fi = new FileInfo(filePath);
        string ext = fi.Extension.ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        Guid virtualId = CreateDeterministicGuid($"{shareId:N}|{filePath.ToLowerInvariant()}");

        var containerTracks = MediaTrackFormatHelper.GetContainerTracks(filePath);
        var vidTrack = containerTracks.FirstOrDefault(t => t.TrackType == 1);
        var audTracks = containerTracks.Where(t => t.TrackType == 2).ToList();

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
        var virtualSubs = new List<VirtualSubtitleTrack>();
        try
        {
            string? dir = fi.DirectoryName;
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (string candidate in Directory.EnumerateFiles(dir, $"{baseName}*"))
                {
                    string subExt = Path.GetExtension(candidate);
                    if (SupportedSubtitleExtensions.Contains(subExt))
                    {
                        Guid subId = CreateDeterministicGuid($"sub|{virtualId:N}|{candidate.ToLowerInvariant()}");
                        string fmt = subExt.TrimStart('.').ToLowerInvariant();
                        sidecarSubs.Add((subId, candidate, fmt));
                        virtualSubs.Add(new VirtualSubtitleTrack(subId, "und", fmt, Path.GetFileName(candidate)));
                    }
                }
            }
        }
        catch { }

        long estimatedBitrate = 25_000_000;
        if (fi.Length > 5L * 1024 * 1024 * 1024)
        {
            estimatedBitrate = 55_000_000;
        }
        else if (fi.Length < 100L * 1024 * 1024)
        {
            estimatedBitrate = 4_000_000;
        }

        var item = new VirtualMediaItem(
            VirtualMediaId: virtualId,
            ShareId: shareId,
            Title: baseName,
            SeriesTitle: null,
            SeasonNumber: null,
            EpisodeNumber: null,
            FileSizeBytes: fi.Length,
            Duration: TimeSpan.Zero,
            ContainerExtension: ext,
            VideoCodec: vidTrack?.CodecId ?? (ext == ".mkv" ? "hevc" : "h264"),
            AudioCodec: audTracks.FirstOrDefault()?.CodecId ?? "aac",
            AverageBitrateBps: estimatedBitrate,
            Width: 3840,
            Height: fi.Length > 4L * 1024 * 1024 * 1024 ? 2160 : 1080,
            FrameRate: vidTrack?.FrameRate ?? 23.976,
            HdrFormat: string.IsNullOrWhiteSpace(vidTrack?.HdrFormat) ? "SDR" : vidTrack.HdrFormat,
            ContentHashPrefix: $"{baseName}|{fi.Length}",
            SidecarSubtitles: virtualSubs,
            AudioTracks: virtualAudios,
            LastModifiedUtc: new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero));

        return (item, sidecarSubs);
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
