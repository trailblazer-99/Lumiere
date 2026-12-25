using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;

namespace LumiereMediaPlayer.Services.Lumex;

public interface IPeerPlaybackAdapter : IDisposable
{
    Task PlayPooledSourceAsync(
        PooledMediaSource source,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default);

    Task PlayPooledSeriesAsync(
        IReadOnlyList<LumexEpisodeEntry> episodes,
        int startIndex = 0,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default);

    Task PlayPooledEntryAsync(
        PooledMediaEntry entry,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool preferRemote = false,
        CancellationToken ct = default);

    Task<bool> PlayFromHoverPreviewAsync(
        MediaItem itemToPlay,
        MediaItem? specificEpisode = null,
        CancellationToken ct = default);

    Task<bool> TryPlayHistoryItemAsync(MediaItem historyItem, CancellationToken ct = default);

    Task StopRemotePlaybackAsync();
}

/// <summary>
/// Connects Lumex ViewerStreamCoordinator output directly into Lumiere's native IPlaybackSession
/// and HdrPipelineService without duplicating player state.
/// </summary>
public sealed class PeerPlaybackAdapter : IPeerPlaybackAdapter
{
    private readonly LumexMeshCoordinator _mesh;
    private readonly LumexLocalShareProvider _localShares;
    private readonly IPlaybackSession _playbackSession;
    private readonly IDisplayManager _displayManager;
    private readonly IUiDispatcherQueue _dispatcher;

    private CancellationTokenSource? _variableSeekCts;
    private IReadOnlyList<MediaItem>? _activeSeriesQueue;
    private bool _disposed;

    public PeerPlaybackAdapter(
        LumexMeshCoordinator mesh,
        LumexLocalShareProvider localShares,
        IPlaybackSession playbackSession,
        IDisplayManager displayManager,
        IUiDispatcherQueue dispatcher)
    {
        _mesh = mesh;
        _localShares = localShares;
        _playbackSession = playbackSession;
        _displayManager = displayManager;
        _dispatcher = dispatcher;

        _mesh.Viewer.AttachPositionProvider(() => Math.Max(0.0, _playbackSession.PositionSeconds - _mesh.Viewer.StreamStartOffsetSeconds));
        _mesh.DiagnosticLogged += OnMeshDiagnosticLogged;
        _mesh.Viewer.StreamReloadRequested += OnStreamReloadRequested;
        _playbackSession.StateChanged += OnPlaybackSessionStateChanged;
        _playbackSession.VariableSeekRequested += OnVariableSeekRequested;
    }

    private static void OnMeshDiagnosticLogged(object? sender, string message) =>
        LumiereDiagnosticsLogger.Log($"[Lumex] {message}");

    private void OnPlaybackSessionStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || _mesh.Viewer.ActiveSessionId == Guid.Empty) return;

        var track = _playbackSession.CurrentTrack;
        if (track == null || !string.Equals(track.Album, "Lumex P2P", StringComparison.Ordinal))
        {
            _ = StopRemotePlaybackAsync();
        }
    }

    public Task PlayPooledSourceAsync(
        PooledMediaSource source,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default)
    {
        _activeSeriesQueue = null;
        return PlayPooledSourceInternalAsync(source, preference, overrideDirectOverRelay, seriesQueue: null, seriesEpisodeInfo: null, ct);
    }

    public async Task<bool> PlayFromHoverPreviewAsync(
        MediaItem itemToPlay,
        MediaItem? specificEpisode = null,
        CancellationToken ct = default)
    {
        if (itemToPlay == null)
        {
            return false;
        }

        await AppServices.LumexViewModel.EnsureInitializedAsync().ConfigureAwait(false);

        var catalog = _mesh.BuildPooledCatalog();
        var consolidated = LumexLibraryConsolidator.ConsolidateAndSort(catalog);
        Guid? targetMediaId = specificEpisode?.LumexVirtualMediaId ?? itemToPlay.LumexVirtualMediaId;

        if (targetMediaId.HasValue)
        {
            var matchedSeries = consolidated.FirstOrDefault(g =>
                g.IsSeries &&
                g.Episodes.Any(ep => ep.Entry.Sources.Any(s => s.Item.VirtualMediaId == targetMediaId.Value)));

            if (matchedSeries != null)
            {
                int idx = -1;
                for (int i = 0; i < matchedSeries.Episodes.Count; i++)
                {
                    if (matchedSeries.Episodes[i].Entry.Sources.Any(s => s.Item.VirtualMediaId == targetMediaId.Value))
                    {
                        idx = i;
                        break;
                    }
                }

                if (idx >= 0)
                {
                    if (!matchedSeries.Episodes[idx].Entry.BestSource.IsOnline)
                    {
                        NotifyPeerOfflineForHoverPlay(matchedSeries.Episodes[idx].Entry.BestSource);
                        return false;
                    }

                    await PlayPooledSeriesAsync(matchedSeries.Episodes, idx, StreamQualityPreference.Auto, overrideDirectOverRelay: false, ct).ConfigureAwait(false);
                    return true;
                }
            }

            var matchedEntry = catalog.FirstOrDefault(e => e.Sources.Any(s => s.Item.VirtualMediaId == targetMediaId.Value));
            if (matchedEntry != null)
            {
                if (!matchedEntry.BestSource.IsOnline)
                {
                    NotifyPeerOfflineForHoverPlay(matchedEntry.BestSource);
                    return false;
                }

                await PlayPooledEntryAsync(matchedEntry, StreamQualityPreference.Auto, preferRemote: false, ct).ConfigureAwait(false);
                return true;
            }
        }

        return await TryPlayHistoryItemAsync(specificEpisode ?? itemToPlay, ct).ConfigureAwait(false);
    }

    private void NotifyPeerOfflineForHoverPlay(PooledMediaSource source)
    {
        if (!source.OwnerPeerId.IsEmpty)
        {
            _ = _mesh.ConnectToPeerAsync(source.OwnerPeerId, CancellationToken.None);
        }

        _ = _dispatcher.EnqueueAsync(() =>
        {
            AppServices.LumexViewModel.StatusMessage = $"Host peer '{source.OwnerDisplayName}' is offline. Click Connect on {source.OwnerDisplayName} first.";
        });
    }

    public Task PlayPooledEntryAsync(
        PooledMediaEntry entry,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool preferRemote = false,
        CancellationToken ct = default)
    {
        if (entry == null)
        {
            return Task.CompletedTask;
        }

        var consolidated = LumexLibraryConsolidator.ConsolidateAndSort(_mesh.BuildPooledCatalog());
        var parentSeries = consolidated.FirstOrDefault(g =>
            g.IsSeries &&
            g.Episodes.Any(ep => string.Equals(ep.Entry.GroupKey, entry.GroupKey, StringComparison.OrdinalIgnoreCase)));

        if (parentSeries != null)
        {
            int idx = -1;
            for (int i = 0; i < parentSeries.Episodes.Count; i++)
            {
                if (string.Equals(parentSeries.Episodes[i].Entry.GroupKey, entry.GroupKey, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                return PlayPooledSeriesAsync(parentSeries.Episodes, idx, preference, overrideDirectOverRelay: false, ct: ct);
            }
        }

        var source = preferRemote
            ? (entry.Sources.FirstOrDefault(s => !s.IsLocal && s.IsOnline) ?? entry.BestSource)
            : entry.BestSource;
        return PlayPooledSourceAsync(source, preference, overrideDirectOverRelay: false, ct: ct);
    }

    public Task PlayPooledSeriesAsync(
        IReadOnlyList<LumexEpisodeEntry> episodes,
        int startIndex = 0,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default)
    {
        if (episodes == null || episodes.Count == 0)
        {
            return Task.CompletedTask;
        }

        int clampedIndex = Math.Clamp(startIndex, 0, episodes.Count - 1);
        LumexEpisodeEntry targetEp = episodes[clampedIndex];
        PooledMediaSource targetSource = targetEp.Entry.BestSource;

        var queue = new List<MediaItem>(episodes.Count);
        foreach (var ep in episodes)
        {
            MediaItem qItem = LumexLibraryConsolidator.ToQueueEpisodeMediaItem(
                ep,
                ResolvePosterForPlayback(ep.Entry.BestSource.Item),
                ResolveBackdropForPlayback(ep.Entry.BestSource.Item, null),
                !string.IsNullOrWhiteSpace(ep.Entry.BestSource.Item.LogoUrl) ? ep.Entry.BestSource.Item.LogoUrl : _localShares.TryGetLocalLogoUrl(ep.Entry.BestSource.Item.VirtualMediaId));
            queue.Add(qItem);
        }

        _activeSeriesQueue = queue;
        return PlayPooledSourceInternalAsync(targetSource, preference, overrideDirectOverRelay, queue, targetEp, ct);
    }

    private async Task PlayPooledSourceInternalAsync(
        PooledMediaSource source,
        StreamQualityPreference preference,
        bool overrideDirectOverRelay,
        IReadOnlyList<MediaItem>? seriesQueue,
        LumexEpisodeEntry? seriesEpisodeInfo,
        CancellationToken ct)
    {
        if (source.IsLocal)
        {
            await _mesh.Viewer.StopAsync().ConfigureAwait(false);
            var localMatch = FindLocalMediaItem(source.Item, seriesEpisodeInfo);
            if (localMatch != null)
            {
                await _dispatcher.EnqueueAsync(() =>
                {
                    _playbackSession.PlayTrack(localMatch);
                    if (seriesQueue is { Count: > 1 })
                    {
                        var updatedQueue = ReplaceMatchingQueueItem(seriesQueue, localMatch, source.Item.VirtualMediaId);
                        _playbackSession.ReorderQueue(updatedQueue);
                    }
                    if (localMatch.IsVideo)
                    {
                        (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.NavigateToPage(typeof(Pages.VideoPage));
                    }
                }).ConfigureAwait(false);
            }
            return;
        }

        var caps = DetectLocalViewerCapabilities();
        AppServices.LumexTelemetryViewModel.SyncRequestedPreference(preference);
        var prepared = await _mesh.StartPooledStreamAsync(
            source,
            caps,
            preference,
            overrideDirectOverRelay,
            ct).ConfigureAwait(false);

        await DispatchPlayPreparedAsync(prepared, seekSeconds: 0, seriesQueue, seriesEpisodeInfo).ConfigureAwait(false);
    }

    public async Task<bool> TryPlayHistoryItemAsync(MediaItem historyItem, CancellationToken ct = default)
    {
        if (historyItem == null || !historyItem.IsLumexStream)
        {
            return false;
        }

        await AppServices.LumexViewModel.EnsureInitializedAsync().ConfigureAwait(false);

        var pooled = _mesh.BuildPooledCatalog();
        var sources = pooled.SelectMany(e => e.Sources).ToList();

        PooledMediaSource? onlineMatch = null;
        if (historyItem.LumexVirtualMediaId.HasValue)
        {
            onlineMatch = sources.FirstOrDefault(s =>
                !s.IsLocal &&
                s.IsOnline &&
                s.Item.VirtualMediaId == historyItem.LumexVirtualMediaId.Value &&
                (string.IsNullOrEmpty(historyItem.LumexPeerId) ||
                 string.Equals(s.OwnerPeerId.Value, historyItem.LumexPeerId, StringComparison.OrdinalIgnoreCase)));
        }

        onlineMatch ??= sources.FirstOrDefault(s =>
            !s.IsLocal &&
            s.IsOnline &&
            string.Equals(s.Item.Title.Trim(), historyItem.Title?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (historyItem.FileSize <= 0 || s.Item.FileSizeBytes == historyItem.FileSize));

        if (onlineMatch != null)
        {
            IReadOnlyList<MediaItem>? preservedQueue = _activeSeriesQueue;
            if (preservedQueue == null || preservedQueue.Count <= 1)
            {
                var currentQueue = _playbackSession.Queue;
                if (currentQueue.Count > 1 &&
                    !string.IsNullOrWhiteSpace(historyItem.SeriesTitle) &&
                    currentQueue.Any(q => string.Equals(q.SeriesTitle, historyItem.SeriesTitle, StringComparison.OrdinalIgnoreCase)))
                {
                    preservedQueue = currentQueue.ToList();
                    _activeSeriesQueue = preservedQueue;
                }
                else
                {
                    preservedQueue = null;
                }
            }

            var matchEntry = pooled.FirstOrDefault(e => e.Sources.Any(s => s.Item.VirtualMediaId == onlineMatch.Item.VirtualMediaId))
                ?? new PooledMediaEntry(onlineMatch.Item.VirtualMediaId.ToString("N"), onlineMatch.Item, new[] { onlineMatch });
            LumexEpisodeEntry? epInfo = LumexLibraryConsolidator.ExtractEpisodeInfo(matchEntry);

            await PlayPooledSourceInternalAsync(
                onlineMatch,
                StreamQualityPreference.Auto,
                overrideDirectOverRelay: false,
                seriesQueue: preservedQueue,
                seriesEpisodeInfo: epInfo,
                ct: ct).ConfigureAwait(false);
            return true;
        }

        // If peer is known in trusted peers, nudge reconnect and direct the user to the Lumex page.
        if (!string.IsNullOrEmpty(historyItem.LumexPeerId))
        {
            var peerId = new PeerId(historyItem.LumexPeerId);
            _ = _mesh.ConnectToPeerAsync(peerId, ct);
        }

        await _dispatcher.EnqueueAsync(() =>
        {
            AppServices.LumexViewModel.StatusMessage = $"Host peer is offline for '{historyItem.Title}'. Connect the host PC to resume streaming.";
            AppServices.Navigation.NavigateTo(PageKeys.Lumex);
        }).ConfigureAwait(false);

        return false;
    }

    public async Task StopRemotePlaybackAsync()
    {
        _activeSeriesQueue = null;
        await _mesh.Viewer.StopAsync().ConfigureAwait(false);
        AppServices.LumexTelemetryViewModel.NotifyStreamCleared();
    }

    private void OnStreamReloadRequested(object? sender, PreparedPeerPlayback prepared)
    {
        // Variable/Hybrid streams already begin at prepared.StartPositionSeconds on the host transcoder;
        // only Direct byte-range streams start at byte 0 and need an explicit player seek.
        double targetSeconds = prepared.InitialTier == ActivePlaybackTier.DirectByteRange
            ? (prepared.StartPositionSeconds > 0 ? prepared.StartPositionSeconds : _playbackSession.PositionSeconds)
            : 0.0;
        _ = DispatchPlayPreparedAsync(prepared, targetSeconds, _activeSeriesQueue, null);
    }

    private void OnVariableSeekRequested(object? sender, double targetMovieSeconds)
    {
        if (_disposed) return;

        CancellationTokenSource nextCts = new();
        CancellationTokenSource? prevCts = Interlocked.Exchange(ref _variableSeekCts, nextCts);
        try { prevCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { prevCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, nextCts.Token).ConfigureAwait(false);
                await _mesh.Viewer.SeekVariableStreamAsync(targetMovieSeconds, nextCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LumiereDiagnosticsLogger.Log($"[Lumex] Variable stream seek failed (target={targetMovieSeconds:F1}s): {ex.Message}");
            }
        });
    }

    private async Task DispatchPlayPreparedAsync(
        PreparedPeerPlayback prepared,
        double seekSeconds,
        IReadOnlyList<MediaItem>? seriesQueue,
        LumexEpisodeEntry? seriesEpisodeInfo)
    {
        await _dispatcher.EnqueueAsync(() =>
        {
            AppServices.LumexTelemetryViewModel.NotifyStreamStarted(prepared, _mesh);

            string? resolvedPoster = ResolvePosterForPlayback(prepared.Media);
            string? resolvedBackdrop = ResolveBackdropForPlayback(prepared.Media, resolvedPoster);
            string? resolvedLogo = !string.IsNullOrWhiteSpace(prepared.Media.LogoUrl) && prepared.Media.LogoUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? prepared.Media.LogoUrl
                : _localShares.TryGetLocalLogoUrl(prepared.Media.VirtualMediaId);

            LumexEpisodeEntry? epInfo = seriesEpisodeInfo ?? LumexLibraryConsolidator.ExtractEpisodeInfo(
                new PooledMediaEntry(
                    prepared.Media.VirtualMediaId.ToString("N"),
                    prepared.Media,
                    new[] { new PooledMediaSource(prepared.OwnerPeerId, prepared.PeerDisplayName, false, true, TransportLinkType.WanStunDirectP2P, prepared.Media) }));

            var (cleanedMovieTitle, extractedYear, _) = VideoMetadataHelper.CleanTitleAndExtractYear(prepared.Media.Title, null);
            string displayTitle = epInfo != null
                ? LumexLibraryConsolidator.FormatEpisodeDisplayTitle(epInfo)
                : (!string.IsNullOrWhiteSpace(cleanedMovieTitle) ? cleanedMovieTitle : prepared.Media.Title);

            string? resolvedYear = !string.IsNullOrWhiteSpace(prepared.Media.ReleaseYear) &&
                                   prepared.Media.ReleaseYear.Length == 4
                ? prepared.Media.ReleaseYear
                : extractedYear?.ToString();

            string effectiveHdrFormat = prepared.InitialTier == ActivePlaybackTier.DirectByteRange || prepared.OutputPreservesHdr
                ? prepared.Media.HdrFormat
                : "SDR";
            string effectiveCodec = prepared.InitialTier == ActivePlaybackTier.VariableSegmented
                ? (prepared.OutputPreservesHdr ? "HEVC (H.265)" : "H.264")
                : FormatCodecLabel(prepared.Media.VideoCodec);

            double? resumeOverride = prepared.InitialTier == ActivePlaybackTier.DirectByteRange
                ? (seekSeconds > 0 ? seekSeconds : (double?)null)
                : 0.0;
            double streamStartOffset = prepared.InitialTier == ActivePlaybackTier.DirectByteRange
                ? 0.0
                : Math.Max(0.0, prepared.StartPositionSeconds);

            _playbackSession.PlayPeerStream(
                prepared.PlaybackUri,
                displayTitle,
                peerSubtitle: $"Lumex • {prepared.PeerDisplayName}",
                codec: effectiveCodec,
                resolution: prepared.Media.ResolutionLabel,
                hdrFormat: effectiveHdrFormat,
                fileSizeBytes: prepared.Media.FileSizeBytes,
                bitrate: (uint)Math.Clamp(prepared.Media.AverageBitrateBps, 0, uint.MaxValue),
                duration: prepared.Media.Duration,
                sidecarSubtitles: prepared.SubtitleUris,
                posterUrl: resolvedPoster,
                backdropUrl: resolvedBackdrop,
                logoUrl: resolvedLogo,
                releaseYear: resolvedYear,
                lumexPeerId: !prepared.OwnerPeerId.IsEmpty ? prepared.OwnerPeerId.Value : null,
                lumexVirtualMediaId: prepared.Media.VirtualMediaId,
                seriesTitle: epInfo?.SeriesTitle,
                seasonNumber: epInfo?.SeasonNumber ?? 0,
                episodeNumber: epInfo?.EpisodeNumber ?? 0,
                episodeTitle: epInfo?.EpisodeTitle,
                resumePositionOverrideSeconds: resumeOverride,
                streamStartOffsetSeconds: streamStartOffset);

            var activeTrack = _playbackSession.CurrentTrack;
            if (activeTrack != null && activeTrack.IsLumexStream)
            {
                var mostRecent = AppServices.History.RecentlyPlayed.FirstOrDefault();
                bool alreadyAtTop = mostRecent != null &&
                                    mostRecent.IsLumexStream &&
                                    ((activeTrack.LumexVirtualMediaId.HasValue && mostRecent.LumexVirtualMediaId == activeTrack.LumexVirtualMediaId) ||
                                     string.Equals(mostRecent.Id, activeTrack.Id, StringComparison.OrdinalIgnoreCase));
                if (!alreadyAtTop)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await AppServices.History.AddToHistoryAsync(activeTrack).ConfigureAwait(false); }
                        catch (Exception ex) { LumiereDiagnosticsLogger.Log($"[Lumex] AddToHistoryAsync failed: {ex.Message}"); }
                    });
                }

                if (string.IsNullOrWhiteSpace(activeTrack.PosterUrl) || string.IsNullOrWhiteSpace(activeTrack.BackdropUrl) || string.IsNullOrWhiteSpace(activeTrack.Description))
                {
                    _ = EnrichActivePeerTrackAsync(activeTrack, prepared.OwnerPeerId, prepared.Media.VirtualMediaId);
                }
            }

            if (seriesQueue is { Count: > 1 } && _playbackSession.CurrentTrack != null)
            {
                var updatedQueue = ReplaceMatchingQueueItem(seriesQueue, _playbackSession.CurrentTrack, prepared.Media.VirtualMediaId);
                _activeSeriesQueue = updatedQueue;
                _playbackSession.ReorderQueue(updatedQueue);
            }

            if (prepared.Media.IsVideo)
            {
                (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.NavigateToPage(typeof(Pages.VideoPage));
            }
        }).ConfigureAwait(false);
    }

    private static List<MediaItem> ReplaceMatchingQueueItem(IReadOnlyList<MediaItem> queue, MediaItem activeItem, Guid virtualMediaId)
    {
        var updated = new List<MediaItem>(queue.Count);
        for (int i = 0; i < queue.Count; i++)
        {
            MediaItem candidate = queue[i];
            if (candidate.LumexVirtualMediaId == virtualMediaId || string.Equals(candidate.Id, activeItem.Id, StringComparison.Ordinal))
            {
                updated.Add(activeItem);
            }
            else
            {
                updated.Add(candidate);
            }
        }
        return updated;
    }

    private PeerCapabilities DetectLocalViewerCapabilities()
    {
        bool hdr = _displayManager.IsHdrActive || _displayManager.CanStreamHdr || _displayManager.SupportsHdr10;
        return new PeerCapabilities
        {
            SupportsHdr10 = hdr,
            SupportsDolbyVision = false,
            MaxDecodeWidth = 3840,
            MaxDecodeHeight = 2160
        };
    }

    public static string FormatCodecLabel(string? rawCodec)
    {
        if (string.IsNullOrWhiteSpace(rawCodec)) return "Unknown";
        string lower = rawCodec.Trim().ToLowerInvariant();
        if (lower.Contains("hevc") || lower.Contains("h265") || lower.Contains("h.265") || lower.Contains("hev1") || lower.Contains("hvc1")) return "HEVC (H.265)";
        if (lower.Contains("avc") || lower.Contains("h264") || lower.Contains("h.264")) return "H.264 (AVC)";
        if (lower.Contains("av1") || lower.Contains("av01")) return "AV1";
        if (lower.Contains("vp9")) return "VP9";
        if (lower.Contains("vp8")) return "VP8";
        return rawCodec.Trim();
    }

    private async Task EnrichActivePeerTrackAsync(MediaItem activeTrack, PeerId ownerPeerId, Guid virtualMediaId)
    {
        try
        {
            string cachedPoster = System.IO.Path.Combine(_localShares.PeerPostersCacheDirectory, $"{virtualMediaId:N}.jpg");
            if (!System.IO.File.Exists(cachedPoster) && !ownerPeerId.IsEmpty)
            {
                byte[]? bytes = await _mesh.FetchPeerPosterAsync(ownerPeerId, virtualMediaId).ConfigureAwait(false);
                if (bytes is { Length: > 0 and <= 512 * 1024 })
                {
                    System.IO.Directory.CreateDirectory(_localShares.PeerPostersCacheDirectory);
                    await System.IO.File.WriteAllBytesAsync(cachedPoster, bytes).ConfigureAwait(false);
                }
            }

            if (System.IO.File.Exists(cachedPoster))
            {
                _dispatcher.TryEnqueue(() =>
                {
                    if (string.IsNullOrWhiteSpace(activeTrack.PosterUrl)) activeTrack.PosterUrl = cachedPoster;
                    if (string.IsNullOrWhiteSpace(activeTrack.BackdropUrl)) activeTrack.BackdropUrl = cachedPoster;
                });
            }

            bool enriched = await VideoMetadataHelper.PopulateTmdbDataAsync(activeTrack).ConfigureAwait(false);
            if (enriched || System.IO.File.Exists(cachedPoster))
            {
                BackfillHistoryItemFromTrack(activeTrack);
                await AppServices.History.SaveHistoryAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void BackfillHistoryItemFromTrack(MediaItem track)
    {
        _dispatcher.TryEnqueue(() =>
        {
            foreach (var h in AppServices.History.RecentlyPlayed)
            {
                if (!h.IsLumexStream) continue;
                bool match = (track.LumexVirtualMediaId.HasValue && h.LumexVirtualMediaId == track.LumexVirtualMediaId) ||
                             (!string.IsNullOrEmpty(track.Id) && string.Equals(h.Id, track.Id, StringComparison.OrdinalIgnoreCase));
                if (!match) continue;
                if (!string.IsNullOrWhiteSpace(track.PosterUrl)) h.PosterUrl = track.PosterUrl;
                if (!string.IsNullOrWhiteSpace(track.BackdropUrl)) h.BackdropUrl = track.BackdropUrl;
                if (!string.IsNullOrWhiteSpace(track.LogoUrl)) h.LogoUrl = track.LogoUrl;
                if (!string.IsNullOrWhiteSpace(track.ReleaseYear) && track.ReleaseYear.Length == 4) h.ReleaseYear = track.ReleaseYear;
                if (!string.IsNullOrWhiteSpace(track.OfficialTitle)) h.OfficialTitle = track.OfficialTitle;
                if (!string.IsNullOrWhiteSpace(track.Description)) h.Description = track.Description;
                if (!string.IsNullOrWhiteSpace(track.Director)) h.Director = track.Director;
                if (!string.IsNullOrWhiteSpace(track.Genre)) h.Genre = track.Genre;
                if (!string.IsNullOrWhiteSpace(track.Codec)) h.Codec = track.Codec;
            }
        });
    }

    private string? ResolvePosterForPlayback(VirtualMediaItem media)
    {
        if (!string.IsNullOrWhiteSpace(media.PosterUrl) && ViewModels.Lumex.LumexViewModel.IsSafeRemoteArtworkUrl(media.PosterUrl))
        {
            return media.PosterUrl;
        }

        string cachedPeerPoster = System.IO.Path.Combine(_localShares.PeerPostersCacheDirectory, $"{media.VirtualMediaId:N}.jpg");
        return System.IO.File.Exists(cachedPeerPoster) ? cachedPeerPoster : _localShares.TryGetLocalPosterPathOrUrl(media.VirtualMediaId);
    }

    private string? ResolveBackdropForPlayback(VirtualMediaItem media, string? fallbackPoster)
    {
        if (!string.IsNullOrWhiteSpace(media.BackdropUrl) && ViewModels.Lumex.LumexViewModel.IsSafeRemoteArtworkUrl(media.BackdropUrl))
        {
            return media.BackdropUrl;
        }

        return _localShares.TryGetLocalBackdropUrl(media.VirtualMediaId) ?? fallbackPoster;
    }

    private MediaItem? FindLocalMediaItem(VirtualMediaItem item, LumexEpisodeEntry? seriesEpisodeInfo)
    {
        string? directPath = _localShares.TryGetLocalFilePath(item.VirtualMediaId);
        foreach (var track in MediaLibraryService.AllTracks)
        {
            if ((!string.IsNullOrWhiteSpace(directPath) && string.Equals(track.SourcePath, directPath, StringComparison.OrdinalIgnoreCase)) ||
                (string.Equals(track.Title, item.Title, StringComparison.OrdinalIgnoreCase) && track.FileSize == item.FileSizeBytes))
            {
                return track;
            }
        }

        if (!string.IsNullOrWhiteSpace(directPath))
        {
            string? poster = _localShares.TryGetLocalPosterPathOrUrl(item.VirtualMediaId);
            string? backdrop = _localShares.TryGetLocalBackdropUrl(item.VirtualMediaId) ?? poster;
            string? logo = _localShares.TryGetLocalLogoUrl(item.VirtualMediaId);
            return new MediaItem
            {
                Id = item.VirtualMediaId.ToString("N"),
                Title = seriesEpisodeInfo != null
                    ? LumexLibraryConsolidator.FormatEpisodeDisplayTitle(seriesEpisodeInfo)
                    : item.Title,
                SeriesTitle = seriesEpisodeInfo?.SeriesTitle ?? item.SeriesTitle,
                SeasonNumber = seriesEpisodeInfo?.SeasonNumber ?? (item.SeasonNumber ?? 0),
                EpisodeNumber = seriesEpisodeInfo?.EpisodeNumber ?? (item.EpisodeNumber ?? 0),
                EpisodeTitle = seriesEpisodeInfo?.EpisodeTitle,
                Artist = "Local Video",
                Album = "Lumex Local Share",
                SourcePath = directPath,
                Kind = MediaKind.Video,
                Codec = item.VideoCodec,
                Resolution = item.ResolutionLabel,
                HdrFormat = item.HdrFormat,
                FileSize = item.FileSizeBytes,
                Bitrate = (uint)Math.Clamp(item.AverageBitrateBps, 0, uint.MaxValue),
                Duration = item.Duration,
                PosterUrl = poster,
                BackdropUrl = backdrop,
                LogoUrl = logo,
                ReleaseYear = item.ReleaseYear
            };
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _variableSeekCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _variableSeekCts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _mesh.DiagnosticLogged -= OnMeshDiagnosticLogged;
        _mesh.Viewer.StreamReloadRequested -= OnStreamReloadRequested;
        _playbackSession.StateChanged -= OnPlaybackSessionStateChanged;
        _playbackSession.VariableSeekRequested -= OnVariableSeekRequested;
    }
}
