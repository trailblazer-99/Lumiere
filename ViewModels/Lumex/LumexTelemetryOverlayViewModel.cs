using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Domain.Streaming.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels.Lumex;

/// <summary>
/// Throttled UI-thread ViewModel driving the TransportBar Quality Flyout and low-throughput / relay warning InfoBar.
/// </summary>
public partial class LumexTelemetryOverlayViewModel : ObservableObject, IDisposable
{
    private readonly ViewerStreamCoordinator _viewer;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly EventHandler<StreamTelemetrySnapshot> _telemetryHandler;
    private readonly EventHandler<PreparedPeerPlayback> _reloadHandler;
    private DateTimeOffset _lastUiUpdate = DateTimeOffset.MinValue;
    private bool _disposed;

    [ObservableProperty] public partial bool IsStreamingRemote { get; set; }
    [ObservableProperty] public partial string PeerDisplayName { get; set; } = string.Empty;
    [ObservableProperty] public partial string LinkBadgeText { get; set; } = "Direct P2P";
    [ObservableProperty] public partial string ActiveTierText { get; set; } = "Full Quality (Direct)";
    [ObservableProperty] public partial string TransferRateText { get; set; } = "0.0 Mbps";
    [ObservableProperty] public partial string SourceBitrateText { get; set; } = "0.0 Mbps";
    [ObservableProperty] public partial string BufferHealthText { get; set; } = "0.0 s";
    [ObservableProperty] public partial string RttText { get; set; } = "-- ms";
    [ObservableProperty] public partial string EncoderText { get; set; } = "Untouched Direct";
    [ObservableProperty] public partial bool IsWarningBannerVisible { get; set; }
    [ObservableProperty] public partial string WarningBannerText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsDirectOverrideHintVisible { get; set; }
    [ObservableProperty] public partial StreamQualityPreference SelectedPreference { get; set; } = StreamQualityPreference.Auto;

    public LumexTelemetryOverlayViewModel(ViewerStreamCoordinator viewer, IUiDispatcherQueue dispatcher)
    {
        _viewer = viewer;
        _dispatcher = dispatcher;

        _telemetryHandler = OnTelemetryUpdated;
        _reloadHandler = (_, prep) => _dispatcher.TryEnqueue(() =>
        {
            IsStreamingRemote = true;
            PeerDisplayName = prep.PeerDisplayName;
            LinkBadgeText = LumexViewModel.FormatLinkBadge(prep.LinkType);
            IsWarningBannerVisible = !string.IsNullOrWhiteSpace(prep.WarningMessage);
            WarningBannerText = prep.WarningMessage ?? string.Empty;
        });

        _viewer.TelemetryUpdated += _telemetryHandler;
        _viewer.StreamReloadRequested += _reloadHandler;
    }

    public void NotifyStreamCleared()
    {
        _dispatcher.TryEnqueue(() =>
        {
            IsStreamingRemote = false;
            IsWarningBannerVisible = false;
            IsDirectOverrideHintVisible = false;
        });
    }

    [RelayCommand]
    public async Task SetQualityPreferenceAsync(StreamQualityPreference preference)
    {
        SelectedPreference = preference;
        bool overrideRelay = preference == StreamQualityPreference.FullQualityDirect;
        await _viewer.SwitchQualityPreferenceAsync(preference, overrideRelay).ConfigureAwait(false);
    }

    [RelayCommand]
    public async Task SwitchToVariableFallbackAsync()
    {
        SelectedPreference = StreamQualityPreference.Auto;
        await _viewer.SwitchToVariableQualityFallbackAsync().ConfigureAwait(false);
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
            IsStreamingRemote = _viewer.ActiveSessionId != Guid.Empty;
            PeerDisplayName = snapshot.PeerDisplayName;
            LinkBadgeText = LumexViewModel.FormatLinkBadge(snapshot.LinkType);
            ActiveTierText = snapshot.ActiveProfileLabel;
            TransferRateText = $"{snapshot.EwmaThroughputBps / 1_000_000.0:F1} Mbps";
            SourceBitrateText = $"{snapshot.SourceBitrateBps / 1_000_000.0:F1} Mbps";
            BufferHealthText = $"{snapshot.BufferHealthSeconds:F1} s";
            RttText = $"{snapshot.RoundTripTimeMs} ms";
            EncoderText = snapshot.EncoderName;
            IsDirectOverrideHintVisible = snapshot.DirectQualityAvailableHint;
            IsWarningBannerVisible = snapshot.IsLowThroughputWarningActive || snapshot.IsRelayWarningActive;
            WarningBannerText = snapshot.WarningMessage ?? string.Empty;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewer.TelemetryUpdated -= _telemetryHandler;
        _viewer.StreamReloadRequested -= _reloadHandler;
    }
}
