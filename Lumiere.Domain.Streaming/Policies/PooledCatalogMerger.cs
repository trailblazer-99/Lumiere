using System;
using System.Collections.Generic;
using System.Linq;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Domain.Streaming.Policies;

public sealed record PooledMediaSource(
    PeerId OwnerPeerId,
    string OwnerDisplayName,
    bool IsLocal,
    bool IsOnline,
    TransportLinkType LinkType,
    VirtualMediaItem Item);

public sealed record PooledMediaEntry(
    string GroupKey,
    VirtualMediaItem PrimaryItem,
    IReadOnlyList<PooledMediaSource> Sources)
{
    public PooledMediaSource BestSource => Sources[0];
    public bool IsAnySourceOnline => Sources.Any(s => s.IsOnline);
    public int OnlineSourceCount => Sources.Count(s => s.IsOnline);
}

/// <summary>
/// Merges local media items and paired peer virtual catalogs into a single ranked library pool.
/// </summary>
public static class PooledCatalogMerger
{
    public static IReadOnlyList<PooledMediaEntry> Merge(
        PeerId localPeerId,
        string localDisplayName,
        IEnumerable<VirtualMediaItem> localSharedOrLibraryItems,
        IEnumerable<(TrustedPeerRecord Peer, bool IsOnline, TransportLinkType LinkType, VirtualCatalogSnapshot? Snapshot)> peerCatalogs)
    {
        var grouped = new Dictionary<string, List<PooledMediaSource>>(StringComparer.OrdinalIgnoreCase);

        foreach (var localItem in localSharedOrLibraryItems)
        {
            if (!localItem.IsVideo)
            {
                continue;
            }

            string key = BuildGroupKey(localItem);
            AddSource(grouped, key, new PooledMediaSource(
                localPeerId,
                localDisplayName,
                IsLocal: true,
                IsOnline: true,
                TransportLinkType.LocalHost,
                localItem));
        }

        foreach (var (peer, isOnline, linkType, snapshot) in peerCatalogs)
        {
            if (peer.IsRevoked || snapshot == null)
            {
                continue;
            }

            foreach (var item in snapshot.Items)
            {
                if (!item.IsVideo)
                {
                    continue;
                }

                string key = BuildGroupKey(item);
                AddSource(grouped, key, new PooledMediaSource(
                    peer.Id,
                    peer.DisplayName,
                    IsLocal: false,
                    IsOnline: isOnline,
                    LinkType: isOnline ? linkType : TransportLinkType.Offline,
                    Item: item));
            }
        }

        var entries = new List<PooledMediaEntry>(grouped.Count);
        foreach (var kvp in grouped)
        {
            var ranked = kvp.Value
                .OrderByDescending(s => s.IsOnline)
                .ThenBy(s => RankLink(s.LinkType))
                .ThenByDescending(s => s.Item.Width)
                .ThenByDescending(s => s.Item.AverageBitrateBps)
                .ToList();

            entries.Add(new PooledMediaEntry(kvp.Key, ranked[0].Item, ranked));
        }

        return entries
            .OrderByDescending(e => e.IsAnySourceOnline)
            .ThenBy(e => e.PrimaryItem.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void AddSource(Dictionary<string, List<PooledMediaSource>> map, string key, PooledMediaSource source)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = new List<PooledMediaSource>(2);
            map[key] = list;
        }
        list.Add(source);
    }

    private static string BuildGroupKey(VirtualMediaItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.ContentHashPrefix))
        {
            return $"hash:{item.ContentHashPrefix.Trim().ToLowerInvariant()}";
        }

        if (!string.IsNullOrWhiteSpace(item.SeriesTitle) && item.SeasonNumber.HasValue && item.EpisodeNumber.HasValue)
        {
            return $"ep:{item.SeriesTitle.Trim().ToLowerInvariant()}|s{item.SeasonNumber.Value:D2}e{item.EpisodeNumber.Value:D2}";
        }

        return $"title:{item.Title.Trim().ToLowerInvariant()}|{item.FileSizeBytes}";
    }

    private static int RankLink(TransportLinkType linkType) => linkType switch
    {
        TransportLinkType.LocalHost => 0,
        TransportLinkType.LanDirect => 1,
        TransportLinkType.VirtualLanDirect => 2,
        TransportLinkType.PortMappedDirectP2P => 3,
        TransportLinkType.WanStunDirectP2P => 4,
        TransportLinkType.TurnRelayed => 5,
        _ => 99
    };
}
