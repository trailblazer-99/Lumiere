using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services.Lumex;

public interface IPeerPlaybackAdapter : IDisposable
{
    Task PlayPooledSourceAsync(
        PooledMediaSource source,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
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

        _mesh.Viewer.AttachPositionProvider(() => _playbackSession.PositionSeconds);
        _mesh.Viewer.StreamReloadRequested += OnStreamReloadRequested;
        _playbackSession.StateChanged += OnPlaybackSessionStateChanged;
        _playbackSession.VariableSeekRequested += OnVariableSeekRequested;
    }

    private void OnPlaybackSessionStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || _mesh.Viewer.ActiveSessionId == Guid.Empty) return;

        var track = _playbackSession.CurrentTrack;
        if (track == null || !string.Equals(track.Album, "Lumex P2P", StringComparison.Ordinal))
        {
            _ = StopRemotePlaybackAsync();
        }
    }

    public async Task PlayPooledSourceAsync(
        PooledMediaSource source,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideDirectOverRelay = false,
        CancellationToken ct = default)
    {
        if (source.IsLocal)
        {
            await _mesh.Viewer.StopAsync().ConfigureAwait(false);
            var localMatch = FindLocalMediaItem(source.Item);
            if (localMatch != null)
            {
                await _dispatcher.EnqueueAsync(() =>
                {
                    _playbackSession.PlayTrack(localMatch);
                    if (localMatch.IsVideo && App.MainWindowInstance != null)
                    {
                        App.MainWindowInstance.NavigateTo(typeof(Pages.VideoPage));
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

        await DispatchPlayPreparedAsync(prepared, seekSeconds: 0).ConfigureAwait(false);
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
            await PlayPooledSourceAsync(onlineMatch, StreamQualityPreference.Auto, ct: ct).ConfigureAwait(false);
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
        _ = DispatchPlayPreparedAsync(prepared, targetSeconds);
    }

    private void OnVariableSeekRequested(object? sender, double targetStreamSeconds)
    {
        if (_disposed) return;

        CancellationTokenSource nextCts = new();
        CancellationTokenSource? prevCts = Interlocked.Exchange(ref _variableSeekCts, nextCts);
        try { prevCts?.Cancel(); } catch { }
        try { prevCts?.Dispose(); } catch { }

        double movieTargetSeconds = _mesh.Viewer.StreamStartOffsetSeconds + targetStreamSeconds;
        _ = Task.Run(async () =>
        {
            try
            {
                await _mesh.Viewer.SeekVariableStreamAsync(movieTargetSeconds, nextCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Lumex] Variable stream seek failed: {ex.Message}");
            }
        });
    }

    private async Task DispatchPlayPreparedAsync(PreparedPeerPlayback prepared, double seekSeconds)
    {
        await _dispatcher.EnqueueAsync(() =>
        {
            AppServices.LumexTelemetryViewModel.NotifyStreamStarted(prepared, _mesh);

            string? resolvedPoster = ResolvePosterForPlayback(prepared.Media);
            string? resolvedBackdrop = ResolveBackdropForPlayback(prepared.Media, resolvedPoster);
            string? resolvedLogo = !string.IsNullOrWhiteSpace(prepared.Media.LogoUrl) && prepared.Media.LogoUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? prepared.Media.LogoUrl
                : _localShares.TryGetLocalLogoUrl(prepared.Media.VirtualMediaId);

            _playbackSession.PlayPeerStream(
                prepared.PlaybackUri,
                prepared.Media.Title,
                peerSubtitle: $"Lumex • {prepared.PeerDisplayName}",
                codec: prepared.Media.VideoCodec,
                resolution: prepared.Media.ResolutionLabel,
                hdrFormat: prepared.Media.HdrFormat,
                fileSizeBytes: prepared.Media.FileSizeBytes,
                bitrate: (uint)Math.Clamp(prepared.Media.AverageBitrateBps, 0, uint.MaxValue),
                duration: prepared.Media.Duration,
                sidecarSubtitles: prepared.SubtitleUris,
                posterUrl: resolvedPoster,
                backdropUrl: resolvedBackdrop,
                logoUrl: resolvedLogo,
                releaseYear: prepared.Media.ReleaseYear,
                lumexPeerId: !prepared.OwnerPeerId.IsEmpty ? prepared.OwnerPeerId.Value : null,
                lumexVirtualMediaId: prepared.Media.VirtualMediaId);

            if (seekSeconds > 1.0)
            {
                _playbackSession.Seek(seekSeconds);
            }

            if (prepared.Media.IsVideo && App.MainWindowInstance != null)
            {
                App.MainWindowInstance.NavigateTo(typeof(Pages.VideoPage));
            }
        }).ConfigureAwait(false);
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

    private string? ResolvePosterForPlayback(VirtualMediaItem media)
    {
        if (!string.IsNullOrWhiteSpace(media.PosterUrl) && media.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return media.PosterUrl;
        }

        string cachedPeerPoster = System.IO.Path.Combine(_localShares.PeerPostersCacheDirectory, $"{media.VirtualMediaId:N}.jpg");
        return System.IO.File.Exists(cachedPeerPoster) ? cachedPeerPoster : _localShares.TryGetLocalPosterPathOrUrl(media.VirtualMediaId);
    }

    private string? ResolveBackdropForPlayback(VirtualMediaItem media, string? fallbackPoster)
    {
        if (!string.IsNullOrWhiteSpace(media.BackdropUrl) && media.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return media.BackdropUrl;
        }

        return _localShares.TryGetLocalBackdropUrl(media.VirtualMediaId) ?? fallbackPoster;
    }

    private MediaItem? FindLocalMediaItem(VirtualMediaItem item)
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
                Title = item.Title,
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
        try { _variableSeekCts?.Cancel(); } catch { }
        try { _variableSeekCts?.Dispose(); } catch { }
        _mesh.Viewer.StreamReloadRequested -= OnStreamReloadRequested;
        _playbackSession.StateChanged -= OnPlaybackSessionStateChanged;
        _playbackSession.VariableSeekRequested -= OnVariableSeekRequested;
    }
}
