using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Opt-in local disk cache storing pre-optimized fMP4 init/segment files created via IHardwareTranscoder
/// (100% native Windows Media Foundation; zero external binaries or cloud egress).
/// </summary>
public sealed class LocalAdaptiveSegmentCache : IAdaptiveSegmentCache
{
    private const string ManifestFileName = "manifest.json";
    private const string InitFileName = "init.mp4";
    private static readonly TimeSpan LastModifiedTolerance = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly HashSet<string> AllowedProfileIds = new(
        AbrProfile.StandardLadder.Select(p => p.Id),
        StringComparer.OrdinalIgnoreCase);

    private readonly IHardwareTranscoder _transcoder;
    private readonly object _configLock = new();
    private string _cacheRoot;
    private long _capBytes;

    public LocalAdaptiveSegmentCache(IHardwareTranscoder transcoder, string? defaultCacheRoot = null, long defaultCapBytes = 25L * 1024 * 1024 * 1024)
    {
        _transcoder = transcoder ?? throw new ArgumentNullException(nameof(transcoder));
        _cacheRoot = ResolveCacheRoot(defaultCacheRoot);
        _capBytes = Math.Max(0, defaultCapBytes);
    }

    public string CacheRoot
    {
        get { lock (_configLock) { return _cacheRoot; } }
    }

    public long CapBytes
    {
        get { lock (_configLock) { return _capBytes; } }
    }

    public void UpdateSettings(string? cacheRoot, long capBytes)
    {
        lock (_configLock)
        {
            _cacheRoot = ResolveCacheRoot(cacheRoot);
            _capBytes = Math.Max(0, capBytes);
        }
    }

    public static string GetDefaultCacheRoot() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumiereMediaPlayer",
        "Lumex",
        "adaptive-cache");

    public static long EstimateBytes(TimeSpan duration, IReadOnlyList<AbrProfile> profiles)
    {
        if (duration <= TimeSpan.Zero || profiles.Count == 0)
        {
            return 0;
        }

        double seconds = duration.TotalSeconds;
        long total = 0;
        foreach (var profile in profiles)
        {
            // Add modest container/fMP4 overhead (5%) over nominal target bps.
            total += (long)(profile.TotalBps / 8.0 * seconds * 1.05);
        }

        return total;
    }

    public bool TryGetCachedProfile(
        Guid virtualMediaId,
        string profileId,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc,
        out CachedProfileMetadata metadata)
    {
        metadata = default!;
        string? profileDir = TryGetSafeProfileDirectory(virtualMediaId, profileId);
        if (profileDir == null)
        {
            return false;
        }

        string manifestPath = Path.Combine(profileDir, ManifestFileName);
        if (!File.Exists(manifestPath) || !File.Exists(Path.Combine(profileDir, InitFileName)))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(manifestPath);
            var parsed = JsonSerializer.Deserialize<CachedProfileMetadata>(json, JsonOptions);
            if (parsed == null || parsed.TotalSegments <= 0 || parsed.SegmentDurationSeconds <= 0)
            {
                return false;
            }

            if (parsed.SourceFileSizeBytes != sourceFileSizeBytes ||
                Math.Abs((parsed.SourceLastModifiedUtc - sourceLastModifiedUtc).TotalSeconds) > LastModifiedTolerance.TotalSeconds)
            {
                TryDeleteDirectory(profileDir);
                return false;
            }

            metadata = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryGetCachedInit(
        Guid virtualMediaId,
        string profileId,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc,
        out ReadOnlyMemory<byte> initBytes)
    {
        initBytes = ReadOnlyMemory<byte>.Empty;
        if (!TryGetCachedProfile(virtualMediaId, profileId, sourceFileSizeBytes, sourceLastModifiedUtc, out _))
        {
            return false;
        }

        string? profileDir = TryGetSafeProfileDirectory(virtualMediaId, profileId);
        if (profileDir == null)
        {
            return false;
        }

        try
        {
            string initPath = Path.Combine(profileDir, InitFileName);
            if (!File.Exists(initPath))
            {
                return false;
            }

            initBytes = File.ReadAllBytes(initPath);
            return !initBytes.IsEmpty;
        }
        catch
        {
            initBytes = ReadOnlyMemory<byte>.Empty;
            return false;
        }
    }

    public bool TryGetCachedSegment(
        Guid virtualMediaId,
        string profileId,
        int sequenceNumber,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc,
        out ReadOnlyMemory<byte> segmentBytes)
    {
        segmentBytes = ReadOnlyMemory<byte>.Empty;
        if (sequenceNumber < 0)
        {
            return false;
        }

        if (!TryGetCachedProfile(virtualMediaId, profileId, sourceFileSizeBytes, sourceLastModifiedUtc, out var meta))
        {
            return false;
        }

        if (sequenceNumber >= meta.TotalSegments)
        {
            return false;
        }

        string? profileDir = TryGetSafeProfileDirectory(virtualMediaId, profileId);
        if (profileDir == null)
        {
            return false;
        }

        try
        {
            string segPath = Path.Combine(profileDir, $"seg_{sequenceNumber}.m4s");
            if (!File.Exists(segPath))
            {
                return false;
            }

            segmentBytes = File.ReadAllBytes(segPath);
            return !segmentBytes.IsEmpty;
        }
        catch
        {
            segmentBytes = ReadOnlyMemory<byte>.Empty;
            return false;
        }
    }

    public IReadOnlyList<string> GetCachedProfileIds(
        Guid virtualMediaId,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc)
    {
        string? mediaDir = TryGetSafeMediaDirectory(virtualMediaId);
        if (mediaDir == null || !Directory.Exists(mediaDir))
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        foreach (var profile in AbrProfile.StandardLadder)
        {
            if (TryGetCachedProfile(virtualMediaId, profile.Id, sourceFileSizeBytes, sourceLastModifiedUtc, out _))
            {
                result.Add(profile.Id);
            }
        }

        return result;
    }

    public async Task<PreOptimizeResult> PreOptimizeAsync(
        Guid virtualMediaId,
        string sourceCanonicalPath,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc,
        int sourceHeight,
        IReadOnlyList<AbrProfile> profiles,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (virtualMediaId == Guid.Empty)
        {
            throw new ArgumentException("Media ID must not be empty.", nameof(virtualMediaId));
        }
        if (string.IsNullOrWhiteSpace(sourceCanonicalPath) || !File.Exists(sourceCanonicalPath))
        {
            throw new FileNotFoundException("Source media file was not found.", sourceCanonicalPath);
        }

        var built = new List<string>();
        var skipped = new List<string>();
        var requested = profiles
            .Where(p => AllowedProfileIds.Contains(p.Id))
            .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requested.Count == 0)
        {
            return new PreOptimizeResult(built, ["No valid quality profiles were selected."]);
        }

        string root = CacheRoot;
        Directory.CreateDirectory(root);

        for (int i = 0; i < requested.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var profile = requested[i];

            if (sourceHeight > 0 && profile.MaxHeight > sourceHeight &&
                !(sourceHeight < 480 && string.Equals(profile.Id, "480p", StringComparison.OrdinalIgnoreCase)))
            {
                skipped.Add($"{profile.Label}: skipped (higher than source {sourceHeight}p)");
                progress?.Report((i + 1) / (double)requested.Count);
                continue;
            }

            string? finalDir = TryGetSafeProfileDirectory(virtualMediaId, profile.Id);
            if (finalDir == null)
            {
                skipped.Add($"{profile.Label}: invalid profile path");
                continue;
            }

            string tempDir = $"{finalDir}.tmp-{Guid.NewGuid():N}";
            Directory.CreateDirectory(tempDir);
            bool committed = false;

            try
            {
                await using var session = await _transcoder.OpenSessionAsync(
                    new TranscodeRequest(Guid.NewGuid(), sourceCanonicalPath, 0.0, profile, VideoCopyOnly: false),
                    ct).ConfigureAwait(false);

                var initBytes = await session.GetInitializationSegmentAsync(ct).ConfigureAwait(false);
                if (initBytes.IsEmpty)
                {
                    skipped.Add($"{profile.Label}: encoder failed to initialize ({session.CompatibilityWarning ?? session.EncoderName})");
                    continue;
                }

                long totalBytes = 0;
                string initTmp = Path.Combine(tempDir, $"{InitFileName}.tmp");
                string initFinal = Path.Combine(tempDir, InitFileName);
                await File.WriteAllBytesAsync(initTmp, initBytes.ToArray(), ct).ConfigureAwait(false);
                File.Move(initTmp, initFinal, overwrite: true);
                totalBytes += initBytes.Length;

                int seq = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var segBytes = await session.GetMediaSegmentAsync(seq, ct).ConfigureAwait(false);
                    if (segBytes.IsEmpty)
                    {
                        break;
                    }

                    string segTmp = Path.Combine(tempDir, $"seg_{seq}.m4s.tmp");
                    string segFinal = Path.Combine(tempDir, $"seg_{seq}.m4s");
                    await File.WriteAllBytesAsync(segTmp, segBytes.ToArray(), ct).ConfigureAwait(false);
                    File.Move(segTmp, segFinal, overwrite: true);
                    totalBytes += segBytes.Length;
                    seq++;

                    // Smooth fractional progress per profile (assumes unbounded unknown total segments cleanly).
                    double intra = Math.Min(0.95, 1.0 - (1.0 / (1.0 + (seq / 30.0))));
                    progress?.Report((i + intra) / requested.Count);
                }

                if (seq == 0)
                {
                    skipped.Add($"{profile.Label}: no media segments produced");
                    continue;
                }

                var manifest = new CachedProfileMetadata(
                    profile.Id,
                    session.SegmentDurationSeconds > 0 ? session.SegmentDurationSeconds : 2.0,
                    seq,
                    totalBytes,
                    sourceFileSizeBytes,
                    sourceLastModifiedUtc,
                    session.OutputIsHdr);

                string manifestTmp = Path.Combine(tempDir, $"{ManifestFileName}.tmp");
                string manifestFinal = Path.Combine(tempDir, ManifestFileName);
                string json = JsonSerializer.Serialize(manifest, JsonOptions);
                await File.WriteAllTextAsync(manifestTmp, json, ct).ConfigureAwait(false);
                File.Move(manifestTmp, manifestFinal, overwrite: true);

                // Replace final profile folder atomically after staging completes.
                string? mediaParent = Path.GetDirectoryName(finalDir);
                if (!string.IsNullOrEmpty(mediaParent))
                {
                    Directory.CreateDirectory(mediaParent);
                }

                TryDeleteDirectory(finalDir);
                Directory.Move(tempDir, finalDir);
                committed = true;
                built.Add(profile.Id);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                skipped.Add($"{profile.Label}: {ex.Message}");
            }
            finally
            {
                if (!committed)
                {
                    TryDeleteDirectory(tempDir);
                }
            }

            progress?.Report((i + 1) / (double)requested.Count);
        }

        return new PreOptimizeResult(built, skipped);
    }

    public Task DeleteOptimizedCopyAsync(Guid virtualMediaId, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            string? mediaDir = TryGetSafeMediaDirectory(virtualMediaId);
            if (mediaDir != null)
            {
                TryDeleteDirectory(mediaDir);
            }
        }, ct);
    }

    public Task ClearCacheAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            string root = CacheRoot;
            if (!Directory.Exists(root))
            {
                return;
            }

            foreach (string entry in Directory.EnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                TryDeleteDirectory(entry);
            }
        }, ct);
    }

    public AdaptiveCacheUsage GetUsageSnapshot()
    {
        string root = CacheRoot;
        long cap = CapBytes;
        if (!Directory.Exists(root))
        {
            return new AdaptiveCacheUsage(0, 0, 0, cap);
        }

        long totalBytes = 0;
        int titleCount = 0;
        int profileCount = 0;

        try
        {
            foreach (string mediaDir in Directory.EnumerateDirectories(root))
            {
                string folderName = Path.GetFileName(mediaDir);
                if (!Guid.TryParseExact(folderName, "N", out _))
                {
                    continue;
                }

                bool hasProfile = false;
                foreach (string profileDir in Directory.EnumerateDirectories(mediaDir))
                {
                    string profName = Path.GetFileName(profileDir);
                    if (!AllowedProfileIds.Contains(profName))
                    {
                        continue;
                    }

                    string manifestPath = Path.Combine(profileDir, ManifestFileName);
                    if (!File.Exists(manifestPath))
                    {
                        continue;
                    }

                    try
                    {
                        var meta = JsonSerializer.Deserialize<CachedProfileMetadata>(File.ReadAllText(manifestPath), JsonOptions);
                        if (meta != null && meta.TotalBytes > 0)
                        {
                            totalBytes += meta.TotalBytes;
                            profileCount++;
                            hasProfile = true;
                        }
                    }
                    catch
                    {
                    }
                }

                if (hasProfile)
                {
                    titleCount++;
                }
            }
        }
        catch
        {
        }

        return new AdaptiveCacheUsage(totalBytes, titleCount, profileCount, cap);
    }

    private static string ResolveCacheRoot(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return GetDefaultCacheRoot();
        }

        return Path.GetFullPath(configuredPath.Trim());
    }

    private string? TryGetSafeMediaDirectory(Guid virtualMediaId)
    {
        if (virtualMediaId == Guid.Empty)
        {
            return null;
        }

        string root = Path.GetFullPath(CacheRoot);
        string candidate = Path.GetFullPath(Path.Combine(root, virtualMediaId.ToString("N")));
        return IsUnderRoot(root, candidate) ? candidate : null;
    }

    private string? TryGetSafeProfileDirectory(Guid virtualMediaId, string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || !AllowedProfileIds.Contains(profileId))
        {
            return null;
        }

        string? mediaDir = TryGetSafeMediaDirectory(virtualMediaId);
        if (mediaDir == null)
        {
            return null;
        }

        string normalizedProfile = AbrProfile.StandardLadder
            .First(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)).Id;
        string candidate = Path.GetFullPath(Path.Combine(mediaDir, normalizedProfile));
        return IsUnderRoot(mediaDir, candidate) ? candidate : null;
    }

    private static bool IsUnderRoot(string root, string candidate)
    {
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
    }
}
