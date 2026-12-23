using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;
using Microsoft.Win32.SafeHandles;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Maps opaque VirtualMediaIds to canonical local file paths while enforcing strict share-root containment
/// and symlink/reparse-point traversal guards (including intermediate directory junctions via kernel handle resolution).
/// </summary>
public sealed class CanonicalShareGuard : ICanonicalShareResolver
{
    private readonly record struct MediaEntry(
        Guid ShareId,
        string CanonicalRootPath,
        string CanonicalFilePath,
        VirtualMediaItem Metadata);

    private readonly record struct SubtitleEntry(
        Guid ShareId,
        string CanonicalRootPath,
        string CanonicalFilePath,
        string Format);

    private readonly record struct EmbeddedSubtitleEntry(
        Guid ShareId,
        Guid VirtualMediaId,
        string CanonicalRootPath,
        string CanonicalMediaPath,
        int TrackNumber,
        string Format,
        long FileSizeBytes,
        DateTimeOffset LastModifiedUtc);

    private volatile Dictionary<Guid, MediaEntry> _mediaMap = new();
    private volatile Dictionary<Guid, SubtitleEntry> _subtitleMap = new();
    private volatile Dictionary<Guid, EmbeddedSubtitleEntry> _embeddedSubtitleMap = new();
    private volatile Dictionary<PeerId, TrustedPeerRecord> _peerAcls = new();

    public void UpdatePeerAcls(IEnumerable<TrustedPeerRecord> trustedPeers)
    {
        var next = new Dictionary<PeerId, TrustedPeerRecord>();
        foreach (var peer in trustedPeers)
        {
            next[peer.Id] = peer;
        }

        _peerAcls = next;
    }

    public void RebuildIndex(IEnumerable<(VirtualShareRoot Root, string? FolderRootPath, IReadOnlyList<(VirtualMediaItem Item, string FilePath, IReadOnlyList<(Guid SubId, string SubPath, string Format)> Subs)> Entries)> shares)
    {
        var nextMedia = new Dictionary<Guid, MediaEntry>();
        var nextSubs = new Dictionary<Guid, SubtitleEntry>();

        foreach (var (root, folderRoot, entries) in shares)
        {
            string normalizedRoot = string.IsNullOrWhiteSpace(folderRoot)
                ? string.Empty
                : NormalizeDirectoryRoot(folderRoot);

            foreach (var (item, filePath, subs) in entries)
            {
                if (!TryValidateContainedFile(filePath, normalizedRoot, out string safePath))
                {
                    continue;
                }

                nextMedia[item.VirtualMediaId] = new MediaEntry(root.ShareId, normalizedRoot, safePath, item);

                foreach (var (subId, subPath, format) in subs)
                {
                    if (TryValidateContainedFile(subPath, normalizedRoot, out string safeSub))
                    {
                        nextSubs[subId] = new SubtitleEntry(root.ShareId, normalizedRoot, safeSub, format);
                    }
                }
            }
        }

        _mediaMap = nextMedia;
        _subtitleMap = nextSubs;
    }

    public void UpdateEmbeddedSubtitles(IEnumerable<(Guid SubtitleVirtualId, Guid ShareId, Guid VirtualMediaId, string? FolderRootPath, string MediaFilePath, int TrackNumber, string Format, long FileSizeBytes, DateTimeOffset LastModifiedUtc)> entries)
    {
        var nextEmbedded = new Dictionary<Guid, EmbeddedSubtitleEntry>();
        foreach (var e in entries)
        {
            string normalizedRoot = string.IsNullOrWhiteSpace(e.FolderRootPath)
                ? string.Empty
                : NormalizeDirectoryRoot(e.FolderRootPath);
            if (TryValidateContainedFile(e.MediaFilePath, normalizedRoot, out string safePath))
            {
                nextEmbedded[e.SubtitleVirtualId] = new EmbeddedSubtitleEntry(
                    e.ShareId,
                    e.VirtualMediaId,
                    normalizedRoot,
                    safePath,
                    e.TrackNumber,
                    e.Format,
                    e.FileSizeBytes,
                    e.LastModifiedUtc);
            }
        }

        _embeddedSubtitleMap = nextEmbedded;
    }

    public bool TryResolveMedia(Guid virtualMediaId, PeerId requestingPeerId, out ResolvedShareFile resolved)
    {
        if (_mediaMap.TryGetValue(virtualMediaId, out var entry) &&
            IsPeerAuthorized(requestingPeerId, entry.ShareId) &&
            TryValidateContainedFile(entry.CanonicalFilePath, entry.CanonicalRootPath, out string verified))
        {
            resolved = new ResolvedShareFile(virtualMediaId, entry.ShareId, verified, entry.Metadata);
            return true;
        }

        resolved = null!;
        return false;
    }

    public bool TryResolveSubtitle(Guid subtitleVirtualId, PeerId requestingPeerId, out string canonicalPath, out string format)
    {
        if (_subtitleMap.TryGetValue(subtitleVirtualId, out var entry) &&
            IsPeerAuthorized(requestingPeerId, entry.ShareId) &&
            TryValidateContainedFile(entry.CanonicalFilePath, entry.CanonicalRootPath, out string verified))
        {
            canonicalPath = verified;
            format = entry.Format;
            return true;
        }

        canonicalPath = string.Empty;
        format = string.Empty;
        return false;
    }

    public bool TryResolveEmbeddedSubtitle(Guid subtitleVirtualId, PeerId requestingPeerId, out EmbeddedSubtitleDescriptor descriptor)
    {
        if (_embeddedSubtitleMap.TryGetValue(subtitleVirtualId, out var entry) &&
            IsPeerAuthorized(requestingPeerId, entry.ShareId) &&
            TryValidateContainedFile(entry.CanonicalMediaPath, entry.CanonicalRootPath, out string verified))
        {
            descriptor = new EmbeddedSubtitleDescriptor(
                entry.VirtualMediaId,
                verified,
                entry.TrackNumber,
                entry.Format,
                entry.FileSizeBytes,
                entry.LastModifiedUtc);
            return true;
        }

        descriptor = null!;
        return false;
    }

    public static bool TryValidateContainedFile(string candidatePath, string? canonicalRootDirectory, out string resolvedCanonicalPath)
    {
        resolvedCanonicalPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(candidatePath);
            if (!File.Exists(fullPath))
            {
                return false;
            }

            string finalPath;
            if (OperatingSystem.IsWindows())
            {
                using SafeFileHandle handle = File.OpenHandle(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                if (!TryGetFinalPathFromHandle(handle, out finalPath))
                {
                    return false;
                }
            }
            else
            {
                var info = new FileInfo(fullPath);
                var linkTarget = info.ResolveLinkTarget(returnFinalTarget: true);
                finalPath = linkTarget != null ? Path.GetFullPath(linkTarget.FullName) : fullPath;
            }

            if (!string.IsNullOrWhiteSpace(canonicalRootDirectory))
            {
                string rootWithSep = NormalizeDirectoryRoot(canonicalRootDirectory);
                if (!finalPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            resolvedCanonicalPath = finalPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryGetFinalPathFromHandle(SafeFileHandle handle, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed)
        {
            return false;
        }

        char[] buffer = new char[512];
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length == 0)
        {
            return false;
        }

        if (length >= buffer.Length)
        {
            buffer = new char[length + 1];
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0 || length >= buffer.Length)
            {
                return false;
            }
        }

        normalizedPath = NormalizeExtendedPath(new string(buffer, 0, (int)length));
        return true;
    }

    internal static string NormalizeExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(@"\\" + path[8..]);
        }

        if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(path[4..]);
        }

        return Path.GetFullPath(path);
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char[] lpszFilePath, uint cchFilePath, uint dwFlags);

    private bool IsPeerAuthorized(PeerId peerId, Guid shareId)
    {
        var acls = _peerAcls;
        return acls.TryGetValue(peerId, out var peer) && peer.CanAccessShare(shareId);
    }

    private static string NormalizeDirectoryRoot(string rootPath)
    {
        string full = NormalizeExtendedPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows() && Directory.Exists(full))
        {
            try
            {
                var info = new DirectoryInfo(full);
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target != null)
                {
                    full = NormalizeExtendedPath(target.FullName).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
            }
            catch { }
        }
        return full + Path.DirectorySeparatorChar;
    }
}
