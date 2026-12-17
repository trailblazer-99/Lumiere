using System;
using System.Collections.Generic;
using System.Linq;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Helpers;

public sealed record LumexEpisodeEntry(
    PooledMediaEntry Entry,
    string SeriesTitle,
    int SeasonNumber,
    int EpisodeNumber,
    string EpisodeTitle);

public sealed record LumexLibraryCardEntry(
    string CardKey,
    bool IsSeries,
    string Title,
    string SeasonSubtitle,
    PooledMediaEntry PrimaryEntry,
    IReadOnlyList<LumexEpisodeEntry> Episodes,
    bool IsAnyOnline,
    int SeasonCount,
    long TotalFileSizeBytes);

/// <summary>
/// Groups pooled Lumex TV show episodes into consolidated series cards and sorts episodes and library items
/// using the same rules as <see cref="TvShowHelper"/> in the main app.
/// </summary>
public static class LumexLibraryConsolidator
{
    public static LumexEpisodeEntry? ExtractEpisodeInfo(PooledMediaEntry entry)
    {
        if (entry == null)
        {
            return null;
        }

        VirtualMediaItem item = entry.PrimaryItem;

        if (!string.IsNullOrWhiteSpace(item.SeriesTitle) &&
            (item.SeasonNumber.GetValueOrDefault() > 0 || item.EpisodeNumber.GetValueOrDefault() > 0))
        {
            string series = item.SeriesTitle.Trim();
            int season = Math.Max(1, item.SeasonNumber.GetValueOrDefault(1));
            int episode = Math.Max(1, item.EpisodeNumber.GetValueOrDefault(1));

            TvEpisodeInfo? parsed = TvShowHelper.ExtractTvEpisodeInfo(new MediaItem
            {
                Title = item.Title,
                Kind = MediaKind.Video
            });

            string epTitle = !string.IsNullOrWhiteSpace(parsed?.EpisodeTitle)
                ? CleanTrailingEpisodeIndexSuffix(parsed.EpisodeTitle)
                : ExtractEpisodeTitleFallback(item.Title, episode);

            return new LumexEpisodeEntry(entry, series, season, episode, epTitle);
        }

        TvEpisodeInfo? extracted = TvShowHelper.ExtractTvEpisodeInfo(new MediaItem
        {
            Title = item.Title,
            Kind = MediaKind.Video
        });

        if (extracted == null)
        {
            return null;
        }

        return new LumexEpisodeEntry(
            entry,
            extracted.SeriesTitle,
            extracted.SeasonNumber,
            extracted.EpisodeNumber,
            CleanTrailingEpisodeIndexSuffix(extracted.EpisodeTitle));
    }

    private static string ExtractEpisodeTitleFallback(string rawTitle, int episodeNumber)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return $"Episode {episodeNumber}";
        }

        string cleaned = VideoMetadataHelper.CleanVideoTitle(rawTitle, stripYear: false);
        var match = System.Text.RegularExpressions.Regex.Match(
            cleaned,
            @"^(?:Episode|Ep)\s*\d{1,3}\s+(?<epTitle>.+)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success && !string.IsNullOrWhiteSpace(match.Groups["epTitle"].Value))
        {
            return CleanTrailingEpisodeIndexSuffix(match.Groups["epTitle"].Value.Trim());
        }

        return CleanTrailingEpisodeIndexSuffix(cleaned);
    }

    private static string CleanTrailingEpisodeIndexSuffix(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return title;
        }

        string trimmed = System.Text.RegularExpressions.Regex.Replace(
            title.Trim(),
            @"(?<=[A-Za-z])[\s._-]*\d{3}$|(?<=\S)\s+\d{3}$",
            string.Empty).Trim();

        return string.IsNullOrWhiteSpace(trimmed) ? title.Trim() : trimmed;
    }

    public static IReadOnlyList<LumexLibraryCardEntry> ConsolidateAndSort(IReadOnlyList<PooledMediaEntry> entries)
    {
        if (entries == null || entries.Count == 0)
        {
            return Array.Empty<LumexLibraryCardEntry>();
        }

        var seriesGroups = new Dictionary<string, (string DisplayTitle, List<LumexEpisodeEntry> Episodes)>(StringComparer.OrdinalIgnoreCase);
        var result = new List<LumexLibraryCardEntry>();

        foreach (var entry in entries)
        {
            var ep = ExtractEpisodeInfo(entry);
            if (ep == null)
            {
                result.Add(new LumexLibraryCardEntry(
                    entry.GroupKey,
                    IsSeries: false,
                    entry.PrimaryItem.Title,
                    SeasonSubtitle: string.Empty,
                    entry,
                    Array.Empty<LumexEpisodeEntry>(),
                    entry.IsAnySourceOnline,
                    SeasonCount: 0,
                    entry.PrimaryItem.FileSizeBytes));
                continue;
            }

            string normKey = LocalMediaMatcher.CleanTitleForComparison(ep.SeriesTitle);
            if (string.IsNullOrWhiteSpace(normKey))
            {
                normKey = ep.SeriesTitle.Trim().ToLowerInvariant();
            }

            string key = $"series:{normKey}";
            if (!seriesGroups.TryGetValue(key, out var group))
            {
                group = (ep.SeriesTitle, new List<LumexEpisodeEntry>());
                seriesGroups[key] = group;
            }

            group.Episodes.Add(ep);
        }

        foreach (var (key, (displayTitle, episodes)) in seriesGroups)
        {
            if (episodes.Count == 0)
            {
                continue;
            }

            List<LumexEpisodeEntry> sortedEpisodes = episodes
                .OrderBy(e => e.SeasonNumber)
                .ThenBy(e => e.EpisodeNumber)
                .ThenBy(e => e.Entry.PrimaryItem.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();

            PooledMediaEntry primaryEntry = sortedEpisodes.FirstOrDefault(e => e.Entry.IsAnySourceOnline)?.Entry
                ?? sortedEpisodes[0].Entry;

            int seasonCount = sortedEpisodes.Select(e => e.SeasonNumber).Distinct().Count();
            string seasonSubtitle = FormatSeriesSubtitle(seasonCount, sortedEpisodes.Count);

            bool isOnline = sortedEpisodes.Any(e => e.Entry.IsAnySourceOnline);
            long totalBytes = sortedEpisodes.Sum(e => e.Entry.PrimaryItem.FileSizeBytes);

            result.Add(new LumexLibraryCardEntry(
                key,
                IsSeries: true,
                displayTitle,
                seasonSubtitle,
                primaryEntry,
                sortedEpisodes,
                isOnline,
                seasonCount,
                totalBytes));
        }

        return result
            .OrderByDescending(c => c.IsAnyOnline)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string BuildStableLumexItemId(string? peerId, Guid? virtualMediaId, string? fallbackTitle = null, long fileSizeBytes = 0)
    {
        if (!string.IsNullOrWhiteSpace(peerId) && virtualMediaId.HasValue)
        {
            return $"lumex:{peerId}:{virtualMediaId.Value:N}";
        }

        if (virtualMediaId.HasValue)
        {
            return $"lumex:{virtualMediaId.Value:N}";
        }

        return $"lumex:{(fallbackTitle ?? "stream").Trim().ToLowerInvariant()}:{fileSizeBytes}";
    }

    public static string FormatSeriesSubtitle(int seasonCount, int episodeCount, bool isOnline = true)
    {
        string countLabel = seasonCount > 1
            ? $"{seasonCount} Seasons • {episodeCount} Episodes"
            : (episodeCount == 1 ? "1 Episode" : $"{episodeCount} Episodes");
        return isOnline ? countLabel : $"Offline • {countLabel}";
    }

    public static string FormatEpisodeDisplayTitle(LumexEpisodeEntry ep) =>
        $"S{ep.SeasonNumber:D2}E{ep.EpisodeNumber:D2} · {ep.EpisodeTitle}";

    public static MediaItem ToQueueEpisodeMediaItem(
        LumexEpisodeEntry ep,
        string? resolvedPosterUrl = null,
        string? resolvedBackdropUrl = null,
        string? resolvedLogoUrl = null,
        string? episodeTitleOverride = null,
        string? episodeStillUrl = null,
        string? localSourcePath = null)
    {
        PooledMediaSource best = ep.Entry.BestSource;
        VirtualMediaItem vItem = ep.Entry.PrimaryItem;
        string? peerId = !best.OwnerPeerId.IsEmpty ? best.OwnerPeerId.Value : null;
        string effectiveEpTitle = !string.IsNullOrWhiteSpace(episodeTitleOverride)
            ? episodeTitleOverride.Trim()
            : ep.EpisodeTitle;
        LumexEpisodeEntry effectiveEntry = string.Equals(effectiveEpTitle, ep.EpisodeTitle, StringComparison.Ordinal)
            ? ep
            : ep with { EpisodeTitle = effectiveEpTitle };

        return new MediaItem
        {
            Id = BuildStableLumexItemId(peerId, best.Item.VirtualMediaId, vItem.Title, vItem.FileSizeBytes),
            Title = FormatEpisodeDisplayTitle(effectiveEntry),
            SeriesTitle = ep.SeriesTitle,
            SeasonNumber = ep.SeasonNumber,
            EpisodeNumber = ep.EpisodeNumber,
            EpisodeTitle = effectiveEpTitle,
            EpisodeStillUrl = episodeStillUrl,
            Artist = best.IsLocal ? "Your Share" : $"Lumex • {best.OwnerDisplayName}",
            Album = best.IsLocal ? "Lumex Local Share" : "Lumex P2P",
            SourcePath = localSourcePath ?? string.Empty,
            Kind = MediaKind.Video,
            Codec = vItem.VideoCodec,
            Resolution = vItem.ResolutionLabel,
            HdrFormat = vItem.HdrFormat,
            FileSize = vItem.FileSizeBytes,
            Bitrate = (uint)Math.Clamp(vItem.AverageBitrateBps, 0, uint.MaxValue),
            Duration = vItem.Duration,
            PosterUrl = resolvedPosterUrl ?? best.Item.PosterUrl,
            BackdropUrl = resolvedBackdropUrl ?? best.Item.BackdropUrl ?? resolvedPosterUrl ?? best.Item.PosterUrl,
            LogoUrl = resolvedLogoUrl ?? best.Item.LogoUrl,
            ReleaseYear = vItem.ReleaseYear,
            LumexPeerId = peerId,
            LumexVirtualMediaId = best.Item.VirtualMediaId
        };
    }
}
