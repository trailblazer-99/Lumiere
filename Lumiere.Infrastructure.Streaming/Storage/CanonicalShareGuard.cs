using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Infrastructure.Streaming.Storage;

/// <summary>
/// Maps opaque VirtualMediaIds to canonical local file paths while enforcing strict share-root containment
/// and symlink/reparse-point traversal guards.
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

    private readonly ConcurrentDictionary<Guid, MediaEntry> _mediaMap = new();
    private readonly ConcurrentDictionary<Guid, SubtitleEntry> _subtitleMap = new();
    private readonly ConcurrentDictionary<PeerId, TrustedPeerRecord> _peerAcls = new();

    public void UpdatePeerAcls(IEnumerable<TrustedPeerRecord> trustedPeers)
    {
        _peerAcls.Clear();
        foreach (var peer in trustedPeers)
        {
            _peerAcls[peer.Id] = peer;
        }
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

        _mediaMap.Clear();
        foreach (var kvp in nextMedia)
        {
            _mediaMap[kvp.Key] = kvp.Value;
        }

        _subtitleMap.Clear();
        foreach (var kvp in nextSubs)
        {
            _subtitleMap[kvp.Key] = kvp.Value;
        }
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

            var info = new FileInfo(fullPath);
            var linkTarget = info.ResolveLinkTarget(returnFinalTarget: true);
            string finalPath = linkTarget != null ? Path.GetFullPath(linkTarget.FullName) : fullPath;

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

    private bool IsPeerAuthorized(PeerId peerId, Guid shareId)
    {
        return _peerAcls.TryGetValue(peerId, out var peer) && peer.CanAccessShare(shareId);
    }

    private static string NormalizeDirectoryRoot(string rootPath)
    {
        string full = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + Path.DirectorySeparatorChar;
    }
}
