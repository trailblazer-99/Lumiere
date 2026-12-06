using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumiere.Application.Streaming.Host;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Domain.Streaming.Models;
using Lumiere.Domain.Streaming.Policies;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Lumex;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer.ViewModels.Lumex;

public sealed record PooledItemCardModel(
    PooledMediaEntry Entry,
    string Title,
    string Subtitle,
    string ResolutionBadge,
    string HdrBadge,
    string LinkBadge,
    string FileSizeText,
    bool IsOnline,
    bool IsLocalOnly);

public sealed record ShareRootDisplayModel(
    Guid ShareId,
    string DisplayName,
    string KindLabel,
    int ItemCount);

public sealed record TrustedPeerDisplayModel(
    PeerId PeerId,
    string DisplayName,
    string ShortId,
    bool IsOnline,
    string LinkBadge,
    int SharedItemCount,
    bool AllowLiveTranscode,
    TrustedPeerRecord RawRecord);

public sealed record ActiveViewerDisplayModel(
    Guid SessionId,
    PeerId ViewerPeerId,
    string ViewerDisplayName,
    string MediaTitle,
    string TierLabel,
    string LinkBadge,
    string ServedText);

public partial class LumexViewModel : ObservableObject, IDisposable
{
    private readonly LumexMeshCoordinator _mesh;
    private readonly LumexLocalShareProvider _localShares;
    private readonly IPeerPlaybackAdapter _playbackAdapter;
    private readonly IHardwareTranscoder _transcoder;
    private readonly IFilePickerService _filePickers;
    private readonly ISettingsService _settings;
    private readonly IUiDispatcherQueue _dispatcher;

    private readonly EventHandler _meshChangedHandler;
    private readonly EventHandler _sharesChangedHandler;
    private readonly EventHandler _viewersChangedHandler;

    private List<PooledMediaEntry> _allPooled = new();
    private CancellationTokenSource? _pairPollCts;
    private bool _isInitializing;
    private bool _disposed;

    public ObservableCollection<PooledItemCardModel> FilteredPooledItems { get; } = new();
    public ObservableCollection<ShareRootDisplayModel> ShareRoots { get; } = new();
    public ObservableCollection<TrustedPeerDisplayModel> TrustedPeers { get; } = new();
    public ObservableCollection<ActiveViewerDisplayModel> ActiveViewers { get; } = new();

    [ObservableProperty] public partial int SelectedSectionIndex { get; set; }
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    partial void OnSearchQueryChanged(string value) => ApplyPoolFilters();

    [ObservableProperty] public partial bool ShowOnlineOnly { get; set; }
    partial void OnShowOnlineOnlyChanged(bool value) => ApplyPoolFilters();

    [ObservableProperty] public partial bool ShowHdrOnly { get; set; }
    partial void OnShowHdrOnlyChanged(bool value) => ApplyPoolFilters();

    [ObservableProperty] public partial string LocalDeviceName { get; set; } = Environment.MachineName;
    [ObservableProperty] public partial string LocalPeerShortId { get; set; } = "Initializing...";
    [ObservableProperty] public partial string HardwareEncoderLabel { get; set; } = "Probing Windows Media Foundation...";
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsBusy { get; set; }

    // Host guardrails
    [ObservableProperty] public partial bool IsSharingEnabled { get; set; } = true;
    partial void OnIsSharingEnabledChanged(bool value) => PersistAndApplyHostPolicy();

    [ObservableProperty] public partial int MaxConcurrentPeers { get; set; } = 3;
    partial void OnMaxConcurrentPeersChanged(int value) => PersistAndApplyHostPolicy();

    [ObservableProperty] public partial int MaxUploadMbps { get; set; }
    partial void OnMaxUploadMbpsChanged(int value) => PersistAndApplyHostPolicy();

    [ObservableProperty] public partial bool AllowLiveTranscoding { get; set; } = true;
    partial void OnAllowLiveTranscodingChanged(bool value) => PersistAndApplyHostPolicy();

    // Pairing
    [ObservableProperty] public partial string ActiveInviteCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string JoinInviteCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string PairingStatusText { get; set; } = "Generate a one-time pairing code or enter a friend's code to link libraries.";

    // Zero-cost network settings
    [ObservableProperty] public partial string StunServersText { get; set; } = "stun.l.google.com:19302, stun.cloudflare.com:3478";
    [ObservableProperty] public partial string CustomTurnUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string CustomTurnUsername { get; set; } = string.Empty;
    [ObservableProperty] public partial string CustomTurnCredential { get; set; } = string.Empty;

    [ObservableProperty] public partial int SelectedQualityIndex { get; set; }

    public LumexViewModel(
        LumexMeshCoordinator mesh,
        LumexLocalShareProvider localShares,
        IPeerPlaybackAdapter playbackAdapter,
        IHardwareTranscoder transcoder,
        IFilePickerService filePickers,
        ISettingsService settings,
        IUiDispatcherQueue dispatcher)
    {
        _mesh = mesh;
        _localShares = localShares;
        _playbackAdapter = playbackAdapter;
        _transcoder = transcoder;
        _filePickers = filePickers;
        _settings = settings;
        _dispatcher = dispatcher;

        LoadSettingsIntoFields();

        _meshChangedHandler = (_, _) => DispatchRefresh();
        _sharesChangedHandler = (_, _) => _ = SyncSharesAndBroadcastAsync();
        _viewersChangedHandler = (_, _) => DispatchRefresh();

        _mesh.MeshStateChanged += _meshChangedHandler;
        _localShares.SharesUpdated += _sharesChangedHandler;
        _mesh.Host.ActiveViewersChanged += _viewersChangedHandler;
    }

    public async Task EnsureInitializedAsync()
    {
        if (_isInitializing) return;
        _isInitializing = true;

        try
        {
            await _localShares.LoadAndIndexSharesAsync().ConfigureAwait(false);
            await _mesh.InitializeAsync(LocalDeviceName).ConfigureAwait(false);
            var caps = await _transcoder.ProbeCapabilitiesAsync(CancellationToken.None).ConfigureAwait(false);

            await _dispatcher.EnqueueAsync(() =>
            {
                if (_mesh.LocalIdentity != null)
                {
                    LocalPeerShortId = _mesh.LocalIdentity.Id.ShortLabel;
                    LocalDeviceName = _mesh.LocalIdentity.DisplayName;
                }

                HardwareEncoderLabel = caps.HasHardwareEncoder
                    ? $"Native MF Hardware: {caps.PreferredEncoderName}"
                    : $"Native MF: {caps.PreferredEncoderName}";

                RefreshCollectionsOnUiThread();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => StatusMessage = $"Lumex startup notice: {ex.Message}").ConfigureAwait(false);
        }
        finally
        {
            _isInitializing = false;
        }
    }

    [RelayCommand]
    private async Task PickShareFilesAsync()
    {
        var files = await _filePickers.PickMultipleMediaFilesAsync(
            PickerLocationId.VideosLibrary,
            PickerViewMode.List,
            ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".ts", ".m2ts", ".flac", ".mp3", ".wav", ".aac", ".m4a").ConfigureAwait(false);

        if (files.Count == 0) return;

        IsBusy = true;
        try
        {
            await _localShares.AddSharedFilesAsync(files).ConfigureAwait(false);
            StatusMessage = $"Added {files.Count} file(s) to Lumex shares.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PickShareFolderAsync()
    {
        string? folder = await _filePickers.PickSingleFolderPathAsync(PickerLocationId.VideosLibrary).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(folder)) return;

        IsBusy = true;
        try
        {
            await _localShares.AddSharedFolderAsync(folder).ConfigureAwait(false);
            StatusMessage = $"Shared folder added to Lumex pool.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveShareAsync(Guid shareId)
    {
        await _localShares.RemoveShareAsync(shareId).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task CreatePairingCodeAsync()
    {
        try
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            var invite = await _mesh.CreatePairingInviteAsync().ConfigureAwait(false);

            await _dispatcher.EnqueueAsync(() =>
            {
                ActiveInviteCode = invite.InviteCode;
                PairingStatusText = $"Share code {invite.InviteCode} with your friend (expires in 10 min). Waiting for peer...";
            }).ConfigureAwait(false);

            _pairPollCts?.Cancel();
            _pairPollCts?.Dispose();
            _pairPollCts = new CancellationTokenSource();
            _ = PollPairingWaitAsync(invite.InviteCode, _pairPollCts.Token);
        }
        catch (Exception ex)
        {
            PairingStatusText = $"Could not publish pairing code: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task AcceptPairingCodeAsync()
    {
        if (string.IsNullOrWhiteSpace(JoinInviteCode))
        {
            PairingStatusText = "Enter a valid invite code first.";
            return;
        }

        try
        {
            await EnsureInitializedAsync().ConfigureAwait(false);
            var result = await _mesh.AcceptPairingInviteAsync(JoinInviteCode).ConfigureAwait(false);
            if (result == null)
            {
                PairingStatusText = "Invite code not found, expired, or signaling proxy unreachable.";
                return;
            }

            PairingStatusText = $"Paired with {result.Value.Peer.DisplayName} (Verify code: {result.Value.ShortAuthString}). Connecting...";
            JoinInviteCode = string.Empty;
        }
        catch (Exception ex)
        {
            PairingStatusText = $"Pairing error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ConnectPeerAsync(PeerId peerId)
    {
        try
        {
            await _mesh.ConnectToPeerAsync(peerId).ConfigureAwait(false);
            StatusMessage = $"Sent encrypted P2P connection offer to peer {peerId.ShortLabel}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Connection attempt failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task RevokePeerAsync(PeerId peerId)
    {
        await _mesh.RevokeAndUnpairPeerAsync(peerId).ConfigureAwait(false);
        StatusMessage = $"Unpaired and disconnected peer {peerId.ShortLabel}.";
    }

    [RelayCommand]
    private async Task KickViewerAsync(PeerId viewerPeerId)
    {
        await _mesh.Host.RevokePeerAsync(viewerPeerId).ConfigureAwait(false);
        StatusMessage = $"Disconnected active viewer {viewerPeerId.ShortLabel}.";
    }

    [RelayCommand]
    private async Task TogglePeerTranscodeAsync(TrustedPeerDisplayModel model)
    {
        var updated = model.RawRecord with { AllowLiveTranscode = !model.AllowLiveTranscode };
        await _mesh.UpdatePeerPermissionsAsync(updated).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SaveNetworkSettingsAsync()
    {
        var cur = _settings.Current;
        cur.LumexDisplayName = LocalDeviceName.Trim();
        cur.LumexStunServers = StunServersText.Trim();
        cur.LumexCustomTurnUrl = CustomTurnUrl.Trim();
        cur.LumexCustomTurnUsername = CustomTurnUsername.Trim();
        cur.LumexTurnCredential = CustomTurnCredential;
        _settings.Save();

        var stunList = StunServersText
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        _mesh.UpdateNetworkEndpoints(new PeerLinkEndpoints(
            string.Empty,
            stunList,
            string.IsNullOrWhiteSpace(CustomTurnUrl) ? null : CustomTurnUrl.Trim(),
            string.IsNullOrWhiteSpace(CustomTurnUsername) ? null : CustomTurnUsername.Trim(),
            string.IsNullOrWhiteSpace(CustomTurnCredential) ? null : CustomTurnCredential,
            null));

        StatusMessage = "Saved Lumex network & zero-cost NAT settings.";
        await Task.CompletedTask.ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task PlayPooledCardAsync(PooledItemCardModel card)
    {
        var pref = SelectedQualityIndex switch
        {
            1 => StreamQualityPreference.FullQualityDirect,
            2 => StreamQualityPreference.Locked1080pHigh,
            3 => StreamQualityPreference.Locked1080pBalanced,
            4 => StreamQualityPreference.Locked720p,
            5 => StreamQualityPreference.Locked480p,
            _ => StreamQualityPreference.Auto
        };

        await PlayEntryWithPreferenceAsync(card.Entry, pref).ConfigureAwait(false);
    }

    public async Task PlayEntryWithPreferenceAsync(PooledMediaEntry entry, StreamQualityPreference preference, bool overrideRelay = false)
    {
        var source = entry.BestSource;
        if (!source.IsOnline)
        {
            StatusMessage = $"'{entry.PrimaryItem.Title}' is offline ({source.OwnerDisplayName} is not connected).";
            return;
        }

        IsBusy = true;
        try
        {
            await _playbackAdapter.PlayPooledSourceAsync(source, preference, overrideRelay).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Unable to start stream: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshPoolAsync()
    {
        await _localShares.LoadAndIndexSharesAsync().ConfigureAwait(false);
        await _mesh.BroadcastCatalogToOnlinePeersAsync().ConfigureAwait(false);
        DispatchRefresh();
    }

    private async Task PollPairingWaitAsync(string inviteCode, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var deadline = DateTimeOffset.UtcNow.AddMinutes(10);

        while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) break;
                var paired = await _mesh.PollPairingCompletionAsync(inviteCode, ct).ConfigureAwait(false);
                if (paired != null)
                {
                    await _dispatcher.EnqueueAsync(() =>
                    {
                        PairingStatusText = $"Connected trust established with {paired.DisplayName}!";
                        ActiveInviteCode = string.Empty;
                    }).ConfigureAwait(false);
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch { }
        }
    }

    private async Task SyncSharesAndBroadcastAsync()
    {
        await _mesh.BroadcastCatalogToOnlinePeersAsync().ConfigureAwait(false);
        DispatchRefresh();
    }

    private void LoadSettingsIntoFields()
    {
        var cur = _settings.Current;
        LocalDeviceName = string.IsNullOrWhiteSpace(cur.LumexDisplayName) ? Environment.MachineName : cur.LumexDisplayName;
        IsSharingEnabled = cur.LumexSharingEnabled;
        MaxConcurrentPeers = Math.Clamp(cur.LumexMaxConcurrentPeers, 1, 8);
        MaxUploadMbps = Math.Max(0, cur.LumexMaxUploadMbps);
        AllowLiveTranscoding = cur.LumexAllowLiveTranscoding;
        StunServersText = cur.LumexStunServers;
        CustomTurnUrl = cur.LumexCustomTurnUrl;
        CustomTurnUsername = cur.LumexCustomTurnUsername;
        CustomTurnCredential = cur.LumexTurnCredential;

        PersistAndApplyHostPolicy(saveSettings: false);
    }

    private void PersistAndApplyHostPolicy() => PersistAndApplyHostPolicy(saveSettings: true);

    private void PersistAndApplyHostPolicy(bool saveSettings)
    {
        long bpsCap = MaxUploadMbps <= 0 ? 0L : (long)MaxUploadMbps * 1_000_000L;
        _mesh.Host.UpdatePolicy(
            new ShareSessionPolicy
            {
                MaxConcurrentPeers = Math.Clamp(MaxConcurrentPeers, 1, 8),
                MaxConcurrentTranscodes = 1,
                GlobalMaxUploadBitsPerSecond = bpsCap,
                AllowLiveTranscoding = AllowLiveTranscoding,
                AllowDirectOverRelayByDefault = false
            },
            IsSharingEnabled);

        if (!saveSettings) return;

        var cur = _settings.Current;
        cur.LumexSharingEnabled = IsSharingEnabled;
        cur.LumexMaxConcurrentPeers = MaxConcurrentPeers;
        cur.LumexMaxUploadMbps = MaxUploadMbps;
        cur.LumexAllowLiveTranscoding = AllowLiveTranscoding;
        _settings.Save();
    }

    private void DispatchRefresh()
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(RefreshCollectionsOnUiThread);
    }

    private void RefreshCollectionsOnUiThread()
    {
        _allPooled = _mesh.BuildPooledCatalog().ToList();
        ApplyPoolFilters();

        ShareRoots.Clear();
        foreach (var root in _localShares.GetShareRoots())
        {
            ShareRoots.Add(new ShareRootDisplayModel(
                root.ShareId,
                root.DisplayName,
                root.Kind == ShareKind.FolderLibrary ? "Shared Folder" : "Selected Files",
                root.ItemCount));
        }

        TrustedPeers.Clear();
        foreach (var (peer, isOnline, linkType, count) in _mesh.GetPeerSummaries())
        {
            TrustedPeers.Add(new TrustedPeerDisplayModel(
                peer.Id,
                peer.DisplayName,
                peer.Id.ShortLabel,
                isOnline,
                isOnline ? FormatLinkBadge(linkType) : "Offline",
                count,
                peer.AllowLiveTranscode,
                peer));
        }

        ActiveViewers.Clear();
        foreach (var v in _mesh.Host.GetActiveViewers())
        {
            ActiveViewers.Add(new ActiveViewerDisplayModel(
                v.SessionId,
                v.ViewerPeerId,
                v.ViewerDisplayName,
                v.MediaTitle,
                v.Tier.ToString(),
                FormatLinkBadge(v.LinkType),
                FormatBytes(v.BytesServed)));
        }
    }

    private void ApplyPoolFilters()
    {
        FilteredPooledItems.Clear();
        string q = SearchQuery?.Trim() ?? string.Empty;

        foreach (var entry in _allPooled)
        {
            if (ShowOnlineOnly && !entry.IsAnySourceOnline) continue;
            if (ShowHdrOnly && string.Equals(entry.PrimaryItem.HdrFormat, "SDR", StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(q) &&
                !entry.PrimaryItem.Title.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !entry.Sources.Any(s => s.OwnerDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var best = entry.BestSource;
            string sourceSummary = best.IsLocal
                ? (entry.Sources.Count > 1 ? $"Local + {entry.Sources.Count - 1} peer(s)" : "Local Library")
                : $"From {best.OwnerDisplayName}" + (entry.OnlineSourceCount > 1 ? $" (+{entry.OnlineSourceCount - 1})" : string.Empty);

            FilteredPooledItems.Add(new PooledItemCardModel(
                entry,
                entry.PrimaryItem.Title,
                $"{sourceSummary} • {entry.PrimaryItem.VideoCodec.ToUpperInvariant()}",
                entry.PrimaryItem.ResolutionLabel,
                entry.PrimaryItem.HdrFormat,
                FormatLinkBadge(best.LinkType),
                FormatBytes(entry.PrimaryItem.FileSizeBytes),
                entry.IsAnySourceOnline,
                best.IsLocal && entry.Sources.Count == 1));
        }
    }

    public static string FormatLinkBadge(TransportLinkType link) => link switch
    {
        TransportLinkType.LocalHost => "Local",
        TransportLinkType.LanDirect => "LAN Direct",
        TransportLinkType.VirtualLanDirect => "Mesh LAN",
        TransportLinkType.PortMappedDirectP2P => "UPnP Direct",
        TransportLinkType.WanStunDirectP2P => "WAN Direct P2P",
        TransportLinkType.TurnRelayed => "TURN Relay",
        _ => "Offline"
    };

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1_073_741_824L) return $"{bytes / 1_073_741_824.0:F2} GB";
        if (bytes >= 1_048_576L) return $"{bytes / 1_048_576.0:F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mesh.MeshStateChanged -= _meshChangedHandler;
        _localShares.SharesUpdated -= _sharesChangedHandler;
        _mesh.Host.ActiveViewersChanged -= _viewersChangedHandler;
        try { _pairPollCts?.Cancel(); } catch { }
        _pairPollCts?.Dispose();
    }
}
