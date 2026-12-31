using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Lumex;

namespace LumiereMediaPlayer.ViewModels.Lumex;

public sealed record LumexQueueItemModel(
    PooledMediaEntry Entry,
    string Title,
    string PeerSourceLabel,
    string ResolutionLabel,
    string HdrBadge,
    string LinkBadge,
    string FileSizeText,
    bool IsCurrent,
    string? PosterUrl = null);

/// <summary>
/// Throttled UI-thread ViewModel driving the TransportBar Quality Flyout, VideoPage HUD/Queue, and low-throughput InfoBar.
/// </summary>
public partial class LumexTelemetryOverlayViewModel : ObservableObject, IDisposable
{
    private readonly ViewerStreamCoordinator _viewer;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly LumexLocalShareProvider? _localShares;
    private readonly EventHandler<StreamTelemetrySnapshot> _telemetryHandler;
    private readonly EventHandler<PreparedPeerPlayback> _reloadHandler;
    private LumexMeshCoordinator? _mesh;
    private Guid _currentMediaId;
    private Guid _dismissedWarningMediaId;
    private bool _warningDismissedForSession;
    private DateTimeOffset _lastUiUpdate = DateTimeOffset.MinValue;
    private bool _disposed;

    [ObservableProperty] public partial bool IsStreamingRemote { get; set; }
    [ObservableProperty] public partial string PeerDisplayName { get; set; } = string.Empty;
    [ObservableProperty] public partial string StreamTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string LinkBadgeText { get; set; } = "Direct P2P";
    [ObservableProperty] public partial string SourceLinkSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string CompactQualityPillText { get; set; } = "Auto";
    [ObservableProperty] public partial string ActiveTierText { get; set; } = "Full Quality (Direct)";
    [ObservableProperty] public partial string TransferRateText { get; set; } = "0.0 Mbps";
    [ObservableProperty] public partial string SourceBitrateText { get; set; } = "0.0 Mbps";
    [ObservableProperty] public partial string BufferHealthText { get; set; } = "0.0 s";
    [ObservableProperty] public partial double BufferPercent { get; set; }
    [ObservableProperty] public partial string BufferAndSpeedText { get; set; } = string.Empty;
    [ObservableProperty] public partial string RttText { get; set; } = "-- ms";
    [ObservableProperty] public partial string EncoderText { get; set; } = "Untouched Direct";
    [ObservableProperty] public partial string DynamicRangeText { get; set; } = "SDR";
    [ObservableProperty] public partial int HealthState { get; set; } // 0=Healthy, 1=Tight/Relayed, 2=Warning
    [ObservableProperty] public partial string HealthLabelText { get; set; } = "Healthy";
    [ObservableProperty] public partial string HealthSummaryText { get; set; } = string.Empty;
    [ObservableProperty] public partial string HdrBadgeText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsHdrBadgeVisible { get; set; }
    [ObservableProperty] public partial bool IsWarningBannerVisible { get; set; }
    [ObservableProperty] public partial string WarningBannerText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanSwitchToVariableQuality { get; set; } = true;
    [ObservableProperty] public partial bool IsDirectOverrideHintVisible { get; set; }
    [ObservableProperty] public partial bool HasStatusNotice { get; set; }
    [ObservableProperty] public partial string StatusNotice { get; set; } = string.Empty;
    [ObservableProperty] public partial StreamQualityPreference SelectedPreference { get; set; } = StreamQualityPreference.Auto;

    public ObservableCollection<LumexQueueItemModel> PooledQueueItems { get; } = new();

    public LumexTelemetryOverlayViewModel(
        ViewerStreamCoordinator viewer,
        IUiDispatcherQueue dispatcher,
        LumexLocalShareProvider? localShares = null)
    {
        _viewer = viewer;
        _dispatcher = dispatcher;
        _localShares = localShares;

        _telemetryHandler = OnTelemetryUpdated;
        _reloadHandler = (_, prep) => _dispatcher.TryEnqueue(() => ApplyPreparedMetadata(prep));

        _viewer.TelemetryUpdated += _telemetryHandler;
        _viewer.StreamReloadRequested += _reloadHandler;
    }

    public void SyncRequestedPreference(StreamQualityPreference preference)
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(() =>
        {
            SelectedPreference = preference;
            CompactQualityPillText = FormatCompactQualityPill(preference);
        });
    }

    public void NotifyStreamStarted(PreparedPeerPlayback prepared, LumexMeshCoordinator? mesh)
    {
        if (_disposed) return;

        if (_mesh != mesh)
        {
            if (_mesh != null)
            {
                _mesh.MeshStateChanged -= OnMeshStateChanged;
            }
            _mesh = mesh;
            if (_mesh != null)
            {
                _mesh.MeshStateChanged += OnMeshStateChanged;
            }
        }

        if (_currentMediaId != prepared.Media.VirtualMediaId)
        {
            _warningDismissedForSession = false;
            _dismissedWarningMediaId = Guid.Empty;
        }
        _currentMediaId = prepared.Media.VirtualMediaId;

        _dispatcher.TryEnqueue(() =>
        {
            ApplyPreparedMetadata(prepared);
            RefreshPooledQueueOnUiThread();
        });
    }

    public void RefreshPooledQueue()
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(RefreshPooledQueueOnUiThread);
    }

    private void OnMeshStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || !IsStreamingRemote) return;
        _dispatcher.TryEnqueue(RefreshPooledQueueOnUiThread);
    }

    private void ApplyPreparedMetadata(PreparedPeerPlayback prep)
    {
        _currentMediaId = prep.Media.VirtualMediaId;
        IsStreamingRemote = true;
        PeerDisplayName = prep.PeerDisplayName;
        StreamTitle = prep.Media.Title;
        LinkBadgeText = LumexViewModel.FormatLinkBadge(prep.LinkType);
        SourceLinkSummary = $"Streaming from {prep.PeerDisplayName} · {LinkBadgeText}";
        ActiveTierText = prep.InitialTier switch
        {
            ActivePlaybackTier.DirectByteRange => "Full Quality (Direct)",
            ActivePlaybackTier.HybridVideoCopyAudioTranscode => "Hybrid Direct (Audio Converted)",
            _ => prep.InitialProfile?.Label ?? "Variable Quality"
        };
        SourceBitrateText = $"{prep.Media.AverageBitrateBps / 1_000_000.0:F1} Mbps";
        CompactQualityPillText = FormatCompactQualityPill(SelectedPreference, prep.InitialTier, prep.InitialProfile?.Label);

        string hdr = prep.Media.HdrFormat?.Trim() ?? string.Empty;
        bool outputHdr = prep.InitialTier == ActivePlaybackTier.DirectByteRange || prep.OutputPreservesHdr;
        bool showBadgeSetting = (App.Services?.GetService(typeof(ISettingsService)) as ISettingsService)?.Current?.ShowHdrBadge ?? true;
        IsHdrBadgeVisible = showBadgeSetting &&
                            outputHdr &&
                            !string.IsNullOrEmpty(hdr) &&
                            !string.Equals(hdr, "SDR", StringComparison.OrdinalIgnoreCase);
        HdrBadgeText = IsHdrBadgeVisible ? hdr.ToUpperInvariant() : string.Empty;
        bool isSourceHdr = !string.IsNullOrEmpty(hdr) && !string.Equals(hdr, "SDR", StringComparison.OrdinalIgnoreCase);
        DynamicRangeText = !isSourceHdr
            ? "SDR"
            : prep.InitialTier == ActivePlaybackTier.DirectByteRange
                ? $"{hdr} (Direct)"
                : prep.OutputPreservesHdr
                    ? (hdr.Contains("Dolby", StringComparison.OrdinalIgnoreCase)
                        ? "Dolby Vision (Direct)"
                        : $"{hdr} (HEVC Main10)")
                    : "SDR (tone-mapped)";
        BufferAndSpeedText = $"{SourceBitrateText} source";
        bool isVariable = prep.InitialTier == ActivePlaybackTier.VariableSegmented;
        CanSwitchToVariableQuality = !isVariable && SelectedPreference != StreamQualityPreference.Auto;
        bool isDismissedForThisVideo = _warningDismissedForSession && _dismissedWarningMediaId == _currentMediaId;
        bool isActionableWarning = !isDismissedForThisVideo &&
                                   !isVariable &&
                                   prep.LinkType == TransportLinkType.TurnRelayed &&
                                   !string.IsNullOrWhiteSpace(prep.WarningMessage);
        if (isActionableWarning)
        {
            StatusNotice = string.Empty;
            HasStatusNotice = false;
            IsWarningBannerVisible = true;
            WarningBannerText = prep.WarningMessage!;
            HealthState = 1;
            HealthLabelText = "Relayed";
            HealthSummaryText = $"Relayed • {SourceBitrateText} source";
        }
        else
        {
            IsWarningBannerVisible = false;
            WarningBannerText = string.Empty;
            HealthState = prep.LinkType == TransportLinkType.TurnRelayed ? 1 : 0;
            HealthLabelText = prep.LinkType == TransportLinkType.TurnRelayed ? "Relayed" : "Healthy";
            HealthSummaryText = $"{HealthLabelText} • {SourceBitrateText} source";
            if (!string.IsNullOrWhiteSpace(prep.WarningMessage))
            {
                StatusNotice = prep.WarningMessage;
                HasStatusNotice = true;
            }
            else if (SelectedPreference == StreamQualityPreference.Auto && isVariable && prep.InitialProfile != null)
            {
                StatusNotice = $"Auto selected {prep.InitialProfile.Label} for smooth playback.";
                HasStatusNotice = true;
            }
            else
            {
                StatusNotice = string.Empty;
                HasStatusNotice = false;
            }
        }
    }

    private void RefreshPooledQueueOnUiThread()
    {
        PooledQueueItems.Clear();
        if (_mesh == null || !IsStreamingRemote) return;

        var pooled = _mesh.BuildPooledCatalog();
        var consolidated = LumexLibraryConsolidator.ConsolidateAndSort(pooled);

        var currentSeries = consolidated.FirstOrDefault(g =>
            g.IsSeries &&
            g.Episodes.Any(ep => ep.Entry.Sources.Any(s => s.Item.VirtualMediaId == _currentMediaId)));

        var orderedEntries = new System.Collections.Generic.List<(PooledMediaEntry Entry, string Title)>();

        if (currentSeries != null)
        {
            foreach (var ep in currentSeries.Episodes)
            {
                orderedEntries.Add((ep.Entry, LumexLibraryConsolidator.FormatEpisodeDisplayTitle(ep)));
            }
        }

        foreach (var group in consolidated)
        {
            if (ReferenceEquals(group, currentSeries))
            {
                continue;
            }

            if (group.IsSeries)
            {
                foreach (var ep in group.Episodes)
                {
                    orderedEntries.Add((ep.Entry, $"{group.Title} · {LumexLibraryConsolidator.FormatEpisodeDisplayTitle(ep)}"));
                }
            }
            else
            {
                orderedEntries.Add((group.PrimaryEntry, group.Title));
            }
        }

        foreach (var (entry, displayTitle) in orderedEntries)
        {
            // Surface online remote videos from paired peers so Up Next feels like a live streaming queue.
            var remoteSource = entry.Sources.FirstOrDefault(s => !s.IsLocal && s.IsOnline);
            if (remoteSource == null) continue;

            bool isCurrent = entry.Sources.Any(s => s.Item.VirtualMediaId == _currentMediaId);
            string hdr = entry.PrimaryItem.HdrFormat?.Trim() ?? string.Empty;
            string hdrBadge = !string.IsNullOrEmpty(hdr) && !string.Equals(hdr, "SDR", StringComparison.OrdinalIgnoreCase)
                ? hdr.ToUpperInvariant()
                : string.Empty;

            string? posterUrl = null;
            if (LumexViewModel.IsSafeRemoteArtworkUrl(remoteSource.Item.PosterUrl))
            {
                posterUrl = remoteSource.Item.PosterUrl;
            }
            else if (_localShares != null)
            {
                string cached = Path.Combine(_localShares.PeerPostersCacheDirectory, $"{remoteSource.Item.VirtualMediaId:N}.jpg");
                if (File.Exists(cached))
                {
                    posterUrl = cached;
                }
            }

            PooledQueueItems.Add(new LumexQueueItemModel(
                entry,
                displayTitle,
                remoteSource.OwnerDisplayName,
                entry.PrimaryItem.ResolutionLabel,
                hdrBadge,
                LumexViewModel.FormatLinkBadge(remoteSource.LinkType),
                LumexViewModel.FormatBytes(entry.PrimaryItem.FileSizeBytes),
                isCurrent,
                posterUrl));
        }
    }

    public void RefreshHdrBadgeVisibility()
    {
        bool showSetting = (App.Services?.GetService(typeof(ISettingsService)) as ISettingsService)?.Current?.ShowHdrBadge ?? true;
        IsHdrBadgeVisible = showSetting && !string.IsNullOrEmpty(HdrBadgeText);
    }

    public void NotifyStreamCleared()
    {
        _currentMediaId = Guid.Empty;
        _dismissedWarningMediaId = Guid.Empty;
        _warningDismissedForSession = false;
        _dispatcher.TryEnqueue(() =>
        {
            IsStreamingRemote = false;
            SelectedPreference = StreamQualityPreference.Auto;
            PeerDisplayName = string.Empty;
            StreamTitle = string.Empty;
            SourceLinkSummary = string.Empty;
            CompactQualityPillText = "Auto";
            HdrBadgeText = string.Empty;
            IsHdrBadgeVisible = false;
            DynamicRangeText = "SDR";
            BufferPercent = 0;
            BufferAndSpeedText = string.Empty;
            HealthState = 0;
            HealthLabelText = "Healthy";
            HealthSummaryText = string.Empty;
            StatusNotice = string.Empty;
            HasStatusNotice = false;
            IsWarningBannerVisible = false;
            WarningBannerText = string.Empty;
            CanSwitchToVariableQuality = true;
            IsDirectOverrideHintVisible = false;
            PooledQueueItems.Clear();
        });
    }

    [RelayCommand]
    public void DismissWarning()
    {
        _warningDismissedForSession = true;
        _dismissedWarningMediaId = _currentMediaId;
        IsWarningBannerVisible = false;
        WarningBannerText = string.Empty;
    }

    [RelayCommand]
    public async Task SetQualityPreferenceAsync(StreamQualityPreference preference)
    {
        _dispatcher.TryEnqueue(() =>
        {
            SelectedPreference = preference;
            CompactQualityPillText = FormatCompactQualityPill(preference);
            StatusNotice = $"Switching to {CompactQualityPillText}…";
            HasStatusNotice = true;
        });

        try
        {
            bool overrideRelay = preference == StreamQualityPreference.FullQualityDirect;
            await _viewer.SwitchQualityPreferenceAsync(preference, overrideRelay).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatcher.TryEnqueue(() =>
            {
                StatusNotice = $"Quality switch issue: {ex.Message}";
                HasStatusNotice = true;
            });
        }
    }

    [RelayCommand]
    public async Task SwitchToVariableFallbackAsync()
    {
        _dispatcher.TryEnqueue(() =>
        {
            SelectedPreference = StreamQualityPreference.Auto;
            CompactQualityPillText = FormatCompactQualityPill(StreamQualityPreference.Auto);
            StatusNotice = "Adapting automatically for smooth playback…";
            HasStatusNotice = true;
        });

        try
        {
            await _viewer.SwitchToVariableQualityFallbackAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatcher.TryEnqueue(() =>
            {
                StatusNotice = $"Quality switch issue: {ex.Message}";
                HasStatusNotice = true;
            });
        }
    }

    private void OnTelemetryUpdated(object? sender, StreamTelemetrySnapshot snapshot)
    {
        if (_disposed) return;

        // Hard UI throttle (~3 Hz max) to preserve 60fps WinUI playback smoothness.
        var now = DateTimeOffset.UtcNow;
        if (now - _lastUiUpdate < TimeSpan.FromMilliseconds(330))
        {
            return;
        }
        _lastUiUpdate = now;

        _dispatcher.TryEnqueue(() =>
        {
            bool active = _viewer.ActiveSessionId != Guid.Empty;
            IsStreamingRemote = active;
            PeerDisplayName = snapshot.PeerDisplayName;
            LinkBadgeText = LumexViewModel.FormatLinkBadge(snapshot.LinkType);
            SourceLinkSummary = $"Streaming from {snapshot.PeerDisplayName} · {LinkBadgeText}";
            ActiveTierText = snapshot.ActiveProfileLabel;
            CompactQualityPillText = FormatCompactQualityPill(SelectedPreference, snapshot.ActiveTier, snapshot.ActiveProfileLabel);
            TransferRateText = $"{snapshot.EwmaThroughputBps / 1_000_000.0:F1} Mbps";
            SourceBitrateText = $"{snapshot.SourceBitrateBps / 1_000_000.0:F1} Mbps";
            BufferHealthText = $"{snapshot.BufferHealthSeconds:F1} s";
            BufferPercent = Math.Clamp(snapshot.BufferHealthSeconds / 15.0 * 100.0, 0, 100);
            BufferAndSpeedText = $"{TransferRateText} • {BufferHealthText} buf";
            RttText = $"{snapshot.RoundTripTimeMs} ms";
            EncoderText = snapshot.EncoderName;
            IsDirectOverrideHintVisible = snapshot.DirectQualityAvailableHint;

            bool isVariable = snapshot.ActiveTier == ActivePlaybackTier.VariableSegmented;
            long targetBps = isVariable && AbrProfile.FindByPreference(SelectedPreference) is { } lp
                ? lp.TotalBps
                : snapshot.SourceBitrateBps;
            bool lowBuffer = snapshot.BufferHealthSeconds > 0 && snapshot.BufferHealthSeconds < 4.0;
            bool tightBuffer = snapshot.BufferHealthSeconds > 0 && snapshot.BufferHealthSeconds < 7.0;
            bool tightThroughput = targetBps > 0 && snapshot.EwmaThroughputBps > 0 &&
                                   snapshot.EwmaThroughputBps < (long)(targetBps * 1.15);

            if (snapshot.IsLowThroughputWarningActive || lowBuffer)
            {
                HealthState = 2;
                HealthLabelText = "Low bandwidth";
            }
            else if (snapshot.IsRelayWarningActive || (snapshot.LinkType == TransportLinkType.TurnRelayed && !isVariable) || tightBuffer || tightThroughput)
            {
                HealthState = 1;
                HealthLabelText = snapshot.LinkType == TransportLinkType.TurnRelayed && !isVariable ? "Relayed" : "Tight headroom";
            }
            else
            {
                HealthState = 0;
                HealthLabelText = "Healthy";
            }
            HealthSummaryText = $"{HealthLabelText} • {BufferAndSpeedText} • {RttText}";

            bool isDismissedForThisVideo = _warningDismissedForSession && _dismissedWarningMediaId == _currentMediaId;
            bool showWarning = !isDismissedForThisVideo &&
                               (snapshot.IsLowThroughputWarningActive || snapshot.IsRelayWarningActive);
            CanSwitchToVariableQuality = !isVariable && SelectedPreference != StreamQualityPreference.Auto;
            IsWarningBannerVisible = showWarning;
            WarningBannerText = showWarning
                ? (!string.IsNullOrWhiteSpace(snapshot.WarningMessage)
                    ? snapshot.WarningMessage
                    : "Network throughput may not keep up with the selected video quality.")
                : string.Empty;
            if (HasStatusNotice)
            {
                StatusNotice = string.Empty;
                HasStatusNotice = false;
            }
        });
    }

    public static string FormatCompactQualityPill(StreamQualityPreference pref, ActivePlaybackTier? activeTier = null, string? activeProfileLabel = null) => pref switch
    {
        StreamQualityPreference.Auto => activeTier switch
        {
            ActivePlaybackTier.DirectByteRange => "Auto • Direct",
            ActivePlaybackTier.HybridVideoCopyAudioTranscode => "Auto • Hybrid",
            ActivePlaybackTier.VariableSegmented when !string.IsNullOrWhiteSpace(activeProfileLabel) =>
                activeProfileLabel.StartsWith("4K", StringComparison.OrdinalIgnoreCase) ? "Auto • 4K"
                : activeProfileLabel.StartsWith("1440p High", StringComparison.OrdinalIgnoreCase) ? "Auto • 1440p+"
                : activeProfileLabel.StartsWith("1440p", StringComparison.OrdinalIgnoreCase) ? "Auto • 1440p"
                : activeProfileLabel.StartsWith("1080p High", StringComparison.OrdinalIgnoreCase) ? "Auto • 1080p+"
                : activeProfileLabel.StartsWith("1080p", StringComparison.OrdinalIgnoreCase) ? "Auto • 1080p"
                : activeProfileLabel.StartsWith("720p", StringComparison.OrdinalIgnoreCase) ? "Auto • 720p"
                : activeProfileLabel.StartsWith("480p", StringComparison.OrdinalIgnoreCase) ? "Auto • 480p"
                : "Auto",
            _ => "Auto"
        },
        StreamQualityPreference.FullQualityDirect => "Direct",
        StreamQualityPreference.Locked4K => "4K",
        StreamQualityPreference.Locked1440pHigh => "1440p High",
        StreamQualityPreference.Locked1440pBalanced => "1440p",
        StreamQualityPreference.Locked1080pHigh => "1080p High",
        StreamQualityPreference.Locked1080pBalanced => "1080p",
        StreamQualityPreference.Locked720p => "720p",
        StreamQualityPreference.Locked480p => "480p",
        _ => "Auto"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewer.TelemetryUpdated -= _telemetryHandler;
        _viewer.StreamReloadRequested -= _reloadHandler;
        if (_mesh != null)
        {
            _mesh.MeshStateChanged -= OnMeshStateChanged;
        }
    }
}
