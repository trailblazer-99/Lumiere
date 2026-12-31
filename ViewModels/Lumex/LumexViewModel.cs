using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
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
using Lumiere.Infrastructure.Streaming.Storage;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Lumex;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer.ViewModels.Lumex;

public partial class PooledItemCardModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemoteSource))]
    public partial PooledMediaEntry Entry { get; set; }

    [ObservableProperty] public partial string Title { get; set; }
    [ObservableProperty] public partial string Subtitle { get; set; }
    [ObservableProperty] public partial string PeerSourceLabel { get; set; }
    [ObservableProperty] public partial string ResolutionBadge { get; set; }
    [ObservableProperty] public partial string HdrBadge { get; set; }
    [ObservableProperty] public partial string LinkBadge { get; set; }
    [ObservableProperty] public partial string FileSizeText { get; set; }
    [ObservableProperty] public partial bool IsOnline { get; set; }
    [ObservableProperty] public partial bool IsLocalOnly { get; set; }
    [ObservableProperty] public partial bool CanRemoveLocal { get; set; }
    [ObservableProperty] public partial Guid LocalVirtualMediaId { get; set; }

    [ObservableProperty] public partial string? PosterUrl { get; set; }
    [ObservableProperty] public partial string? BackdropUrl { get; set; }
    [ObservableProperty] public partial string? LogoUrl { get; set; }
    [ObservableProperty] public partial string? ReleaseYear { get; set; }
    public MediaItem DisplayMedia { get; }
    public bool HasRemoteSource => Entry.Sources.Any(s => !s.IsLocal);

    /// <summary>
    /// Updates observable card fields in place so <see cref="ItemsRepeater"/> preserves realized containers cleanly.
    /// </summary>
    public void UpdateFrom(
        PooledMediaEntry entry,
        string title,
        string subtitle,
        string peerSourceLabel,
        string resolutionBadge,
        string hdrBadge,
        string linkBadge,
        string fileSizeText,
        bool isOnline,
        bool isLocalOnly,
        bool canRemoveLocal,
        Guid localVirtualMediaId,
        string? posterUrl,
        string? backdropUrl,
        string? logoUrl,
        string? releaseYear)
    {
        Entry = entry;
        Title = title;
        Subtitle = subtitle;
        PeerSourceLabel = peerSourceLabel;
        ResolutionBadge = resolutionBadge;
        HdrBadge = hdrBadge;
        LinkBadge = linkBadge;
        FileSizeText = fileSizeText;
        IsOnline = isOnline;
        IsLocalOnly = isLocalOnly;
        CanRemoveLocal = canRemoveLocal;
        LocalVirtualMediaId = localVirtualMediaId;
        ReleaseYear = releaseYear;

        string targetRes = string.IsNullOrWhiteSpace(resolutionBadge) ? "Video" : resolutionBadge;
        string targetHdr = string.IsNullOrWhiteSpace(hdrBadge) ? "SDR" : hdrBadge;
        string targetCodec = string.IsNullOrWhiteSpace(entry.PrimaryItem.VideoCodec)
            ? "Unknown"
            : entry.PrimaryItem.VideoCodec.ToUpperInvariant();

        if (DisplayMedia != null)
        {
            bool isLocal = entry.BestSource.IsLocal;
            string? peerId = !entry.BestSource.OwnerPeerId.IsEmpty ? entry.BestSource.OwnerPeerId.Value : null;
            string targetAlbum = isLocal ? "Lumex Local Share" : "Lumex P2P";

            if (!string.Equals(DisplayMedia.Title, title, StringComparison.Ordinal)) DisplayMedia.Title = title;
            if (!string.Equals(DisplayMedia.Artist, subtitle, StringComparison.Ordinal)) DisplayMedia.Artist = subtitle;
            if (!string.Equals(DisplayMedia.Album, targetAlbum, StringComparison.Ordinal)) DisplayMedia.Album = targetAlbum;
            if (!string.Equals(DisplayMedia.LocationRep, peerSourceLabel, StringComparison.Ordinal)) DisplayMedia.LocationRep = peerSourceLabel;
            if (!string.Equals(DisplayMedia.ReleaseYear, releaseYear, StringComparison.Ordinal)) DisplayMedia.ReleaseYear = releaseYear;
            if (!string.Equals(DisplayMedia.Resolution, targetRes, StringComparison.Ordinal)) DisplayMedia.Resolution = targetRes;
            if (!string.Equals(DisplayMedia.HdrFormat, targetHdr, StringComparison.Ordinal)) DisplayMedia.HdrFormat = targetHdr;
            if (!string.Equals(DisplayMedia.Codec, targetCodec, StringComparison.Ordinal)) DisplayMedia.Codec = targetCodec;
            if (DisplayMedia.FileSize != entry.PrimaryItem.FileSizeBytes) DisplayMedia.FileSize = entry.PrimaryItem.FileSizeBytes;
            if (DisplayMedia.Duration != entry.PrimaryItem.Duration) DisplayMedia.Duration = entry.PrimaryItem.Duration;
            DisplayMedia.LumexVirtualMediaId = entry.BestSource.Item.VirtualMediaId;
            DisplayMedia.LumexPeerId = peerId;
        }

        PosterUrl = posterUrl;
        BackdropUrl = backdropUrl;
        LogoUrl = logoUrl;
    }

    partial void OnPosterUrlChanged(string? value)
    {
        if (DisplayMedia != null)
        {
            DisplayMedia.PosterUrl = value;
        }
    }

    partial void OnBackdropUrlChanged(string? value)
    {
        if (DisplayMedia != null)
        {
            DisplayMedia.BackdropUrl = value;
        }
    }

    partial void OnLogoUrlChanged(string? value)
    {
        if (DisplayMedia != null)
        {
            DisplayMedia.LogoUrl = value;
        }
    }

    public PooledItemCardModel(
        PooledMediaEntry entry,
        string title,
        string subtitle,
        string peerSourceLabel,
        string resolutionBadge,
        string hdrBadge,
        string linkBadge,
        string fileSizeText,
        bool isOnline,
        bool isLocalOnly,
        bool canRemoveLocal,
        Guid localVirtualMediaId,
        string? posterUrl,
        string? backdropUrl = null,
        string? logoUrl = null,
        string? releaseYear = null,
        string? sourcePath = null)
    {
        Entry = entry;
        Title = title;
        Subtitle = subtitle;
        PeerSourceLabel = peerSourceLabel;
        ResolutionBadge = resolutionBadge;
        HdrBadge = hdrBadge;
        LinkBadge = linkBadge;
        FileSizeText = fileSizeText;
        IsOnline = isOnline;
        IsLocalOnly = isLocalOnly;
        CanRemoveLocal = canRemoveLocal;
        LocalVirtualMediaId = localVirtualMediaId;
        ReleaseYear = releaseYear;

        // Construct DisplayMedia before assigning observable artwork properties whose OnChanged partial hooks sync into DisplayMedia.
        DisplayMedia = new MediaItem
        {
            Id = entry.PrimaryItem.VirtualMediaId.ToString("N"),
            Kind = MediaKind.Video,
            Title = title,
            Artist = subtitle,
            Album = entry.BestSource.IsLocal ? "Lumex Local Share" : "Lumex P2P",
            SourcePath = sourcePath ?? string.Empty,
            LocationRep = peerSourceLabel,
            PosterUrl = posterUrl,
            BackdropUrl = backdropUrl,
            LogoUrl = logoUrl,
            ReleaseYear = releaseYear,
            Resolution = string.IsNullOrWhiteSpace(resolutionBadge) ? "Video" : resolutionBadge,
            HdrFormat = string.IsNullOrWhiteSpace(hdrBadge) ? "SDR" : hdrBadge,
            Codec = string.IsNullOrWhiteSpace(entry.PrimaryItem.VideoCodec) ? "Unknown" : entry.PrimaryItem.VideoCodec.ToUpperInvariant(),
            FileSize = entry.PrimaryItem.FileSizeBytes,
            Duration = entry.PrimaryItem.Duration,
            LumexVirtualMediaId = entry.BestSource.Item.VirtualMediaId,
            LumexPeerId = !entry.BestSource.OwnerPeerId.IsEmpty ? entry.BestSource.OwnerPeerId.Value : null
        };

        PosterUrl = posterUrl;
        BackdropUrl = backdropUrl;
        LogoUrl = logoUrl;
    }
}

public sealed record ShareRootDisplayModel(
    Guid ShareId,
    string DisplayName,
    string KindLabel,
    int ItemCount);

public sealed record TrustedPeerDisplayModel(
    PeerId PeerId,
    string DisplayName,
    string ShortId,
    PeerLinkStatus LinkStatus,
    bool IsOnline,
    bool IsConnecting,
    string StatusText,
    string ActionLabel,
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
    string ServedText,
    string ProfileLabel = "Full Direct",
    string UploadRateText = "0.0 Mbps",
    string RttText = "-- ms");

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

    private readonly object _initSync = new();
    private List<PooledMediaEntry> _allPooled = new();
    private readonly ConcurrentDictionary<Guid, byte> _inFlightPosterFetches = new();
    private readonly SemaphoreSlim _posterFetchGate = new(3, 3);
    private CancellationTokenSource? _pairPollCts;
    private Task? _initializationTask;
    private bool _isRefreshingUi;
    private bool _refreshRequestedWhileRefreshing;
    private bool _suppressAdaptiveCacheSave;
    private CancellationTokenSource? _preOptimizeCts;
    private bool _disposed;

    private static readonly int[] AdaptiveCacheCapGbOptions = [10, 25, 50, 100, 0];

    public ObservableCollection<PooledItemCardModel> FilteredPooledItems { get; } = new();
    public ObservableCollection<ShareRootDisplayModel> ShareRoots { get; } = new();
    public ObservableCollection<TrustedPeerDisplayModel> TrustedPeers { get; } = new();
    public ObservableCollection<ActiveViewerDisplayModel> ActiveViewers { get; } = new();

    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    partial void OnSearchQueryChanged(string value) => ApplyPoolFilters();

    [ObservableProperty] public partial string LocalDeviceName { get; set; } = Environment.MachineName;
    [ObservableProperty] public partial string LocalPeerShortId { get; set; } = "Initializing...";
    [ObservableProperty] public partial string MeshStatusSummary { get; set; } = "Ready to pair or connect";
    [ObservableProperty] public partial bool HasConnectedPeers { get; set; }
    [ObservableProperty] public partial bool HasTrustedPeers { get; set; }
    [ObservableProperty] public partial bool IsPoolEmpty { get; set; } = true;
    [ObservableProperty] public partial string HardwareEncoderLabel { get; set; } = "Hardware MFT Ready";
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsBusy { get; set; }

    private readonly Dictionary<string, LumexLibraryCardEntry> _consolidatedGroupsByCardKey = new(StringComparer.OrdinalIgnoreCase);

    // Live host performance telemetry (surfaced on LumexPage Host Stream Health flyout)
    [ObservableProperty] public partial bool HasActiveViewers { get; set; }
    [ObservableProperty] public partial int ActiveViewerCount { get; set; }
    [ObservableProperty] public partial string HostPerfButtonLabel { get; set; } = "Stream Health";
    [ObservableProperty] public partial string HostUploadSpeedText { get; set; } = "0.0 Mbps";
    [ObservableProperty] public partial string HostTotalServedText { get; set; } = "0 B";
    [ObservableProperty] public partial string HostSharingStateText { get; set; } = "Sharing On";
    [ObservableProperty] public partial string HostUploadCapText { get; set; } = "Unlimited";
    [ObservableProperty] public partial string HostAverageRttText { get; set; } = "-- ms";
    [ObservableProperty] public partial string HostConnectedPeersCountText { get; set; } = "0 / 3";
    [ObservableProperty] public partial string HostStreamSummaryText { get; set; } = "No peers are actively streaming from this PC.";

    // Host guardrails (managed inside +1 LumexSettingsPage)
    [ObservableProperty] public partial bool IsSharingEnabled { get; set; } = true;
    partial void OnIsSharingEnabledChanged(bool value) => PersistAndApplyHostPolicy();

    [ObservableProperty] public partial int MaxConcurrentPeers { get; set; } = 3;
    partial void OnMaxConcurrentPeersChanged(int value)
    {
        OnPropertyChanged(nameof(MaxConcurrentPeersValue));
        PersistAndApplyHostPolicy();
    }

    public double MaxConcurrentPeersValue
    {
        get => MaxConcurrentPeers;
        set
        {
            if (double.IsFinite(value))
            {
                MaxConcurrentPeers = Math.Clamp((int)Math.Round(value), 1, 8);
            }
        }
    }

    [ObservableProperty] public partial int MaxUploadMbps { get; set; }
    partial void OnMaxUploadMbpsChanged(int value)
    {
        OnPropertyChanged(nameof(MaxUploadMbpsValue));
        PersistAndApplyHostPolicy();
    }

    public double MaxUploadMbpsValue
    {
        get => MaxUploadMbps;
        set
        {
            if (double.IsFinite(value))
            {
                MaxUploadMbps = Math.Clamp((int)Math.Round(value), 0, 1000);
            }
        }
    }

    [ObservableProperty] public partial bool AllowLiveTranscoding { get; set; } = true;
    partial void OnAllowLiveTranscodingChanged(bool value) => PersistAndApplyHostPolicy();

    // Optional local adaptive copy cache (managed inside +1 LumexSettingsPage)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AdaptiveCacheDisplayPath))]
    public partial string AdaptiveCachePath { get; set; } = string.Empty;

    public string AdaptiveCacheDisplayPath =>
        string.IsNullOrWhiteSpace(AdaptiveCachePath)
            ? LocalAdaptiveSegmentCache.GetDefaultCacheRoot()
            : AdaptiveCachePath;

    [ObservableProperty] public partial int AdaptiveCacheMaxGbIndex { get; set; } = 1; // 25 GB default
    partial void OnAdaptiveCacheMaxGbIndexChanged(int value)
    {
        if (!_suppressAdaptiveCacheSave)
        {
            ApplyAdaptiveCacheSettings(saveSettings: true);
        }
    }

    [ObservableProperty] public partial string AdaptiveCacheUsageText { get; set; } = "0 B used across 0 titles";
    [ObservableProperty] public partial bool IsPreOptimizing { get; set; }
    [ObservableProperty] public partial double PreOptimizeProgress { get; set; }
    [ObservableProperty] public partial string PreOptimizeStatusText { get; set; } = string.Empty;

    // Pairing
    [ObservableProperty] public partial string ActiveInviteCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string JoinInviteCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string PairingStatusText { get; set; } = "Pair two computers once — they stay paired until either side unpairs.";

    // Network settings (managed inside +1 LumexSettingsPage)
    [ObservableProperty] public partial string StunServersText { get; set; } = "stun.l.google.com:19302, stun.cloudflare.com:3478";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomTurnConfigured))]
    public partial string CustomTurnUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string CustomTurnUsername { get; set; } = string.Empty;
    [ObservableProperty] public partial string CustomTurnCredential { get; set; } = string.Empty;

    public bool HasCustomTurnConfigured => !string.IsNullOrWhiteSpace(CustomTurnUrl);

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

    public Task EnsureInitializedAsync()
    {
        lock (_initSync)
        {
            if (_initializationTask == null || _initializationTask.IsFaulted || _initializationTask.IsCanceled)
            {
                _initializationTask = InitializeCoreAsync();
            }

            return _initializationTask;
        }
    }

    private async Task InitializeCoreAsync()
    {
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
                    ? $"Hardware GPU Encoder: {caps.PreferredEncoderName}"
                    : $"Software Encoder: {caps.PreferredEncoderName}";

                RefreshAdaptiveCacheUsage();
                RefreshCollectionsOnUiThread();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_initSync)
            {
                if (_mesh.LocalIdentity == null)
                {
                    _initializationTask = null;
                }
            }

            await _dispatcher.EnqueueAsync(() => StatusMessage = $"Lumex startup notice: {ex.Message}").ConfigureAwait(false);
        }
    }

    [RelayCommand]
    private async Task PickShareFilesAsync()
    {
        var files = await _filePickers.PickMultipleMediaFilesAsync(
            PickerLocationId.VideosLibrary,
            PickerViewMode.List,
            ".mkv", ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".webm", ".ts", ".m2ts");

        if (files.Count == 0) return;

        IsBusy = true;
        try
        {
            await _localShares.AddSharedFilesAsync(files);
            StatusMessage = $"Added {files.Count} video(s) to Lumex shares.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PickShareFolderAsync()
    {
        string? folder = await _filePickers.PickSingleFolderPathAsync(PickerLocationId.VideosLibrary);
        if (string.IsNullOrWhiteSpace(folder)) return;

        IsBusy = true;
        try
        {
            await _localShares.AddSharedFolderAsync(folder);
            StatusMessage = "Shared video folder added to Lumex pool.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveShareAsync(Guid shareId)
    {
        await _localShares.RemoveShareAsync(shareId);
    }

    public LumexLibraryCardEntry? TryGetCardGroup(PooledItemCardModel? card)
    {
        if (card == null)
        {
            return null;
        }

        return _consolidatedGroupsByCardKey.TryGetValue(card.Entry.GroupKey, out var group) ? group : null;
    }

    public PooledItemCardModel? FindPooledCardForMedia(MediaItem? item)
    {
        if (item == null)
        {
            return null;
        }

        Guid? targetId = item.LumexVirtualMediaId;
        foreach (var card in FilteredPooledItems)
        {
            if (ReferenceEquals(card.DisplayMedia, item))
            {
                return card;
            }

            if (targetId.HasValue &&
                (card.Entry.Sources.Any(s => s.Item.VirtualMediaId == targetId.Value) ||
                 (TryGetCardGroup(card) is { IsSeries: true } group &&
                  group.Episodes.Any(ep => ep.Entry.Sources.Any(s => s.Item.VirtualMediaId == targetId.Value)))))
            {
                return card;
            }
        }

        return null;
    }

    public async Task<bool> RemovePooledCardByMediaAsync(MediaItem? item)
    {
        var card = FindPooledCardForMedia(item);
        if (card == null || !card.CanRemoveLocal)
        {
            return false;
        }

        await RemovePooledCardAsync(card);
        return true;
    }

    [RelayCommand]
    private async Task RemovePooledCardAsync(PooledItemCardModel card)
    {
        if (TryGetCardGroup(card) is { IsSeries: true } seriesGroup)
        {
            var localIds = seriesGroup.Episodes
                .SelectMany(ep => ep.Entry.Sources)
                .Where(s => s.IsLocal)
                .Select(s => s.Item.VirtualMediaId)
                .Distinct()
                .ToList();

            if (localIds.Count == 0)
            {
                return;
            }

            if (await _localShares.RemoveLocalMediaRangeAsync(localIds))
            {
                StatusMessage = $"Removed '{card.Title}' ({localIds.Count} episodes) from Lumex shares.";
            }
            return;
        }

        if (card.LocalVirtualMediaId == Guid.Empty)
        {
            return;
        }

        bool removed = await _localShares.RemoveLocalMediaAsync(card.LocalVirtualMediaId);
        if (removed)
        {
            StatusMessage = $"Removed '{card.Title}' from Lumex shares.";
        }
    }

    [RelayCommand]
    private async Task CreatePairingCodeAsync()
    {
        try
        {
            await EnsureInitializedAsync();
            var invite = await _mesh.CreatePairingInviteAsync();

            await _dispatcher.EnqueueAsync(() =>
            {
                ActiveInviteCode = invite.InviteCode;
                PairingStatusText = $"Share code {invite.InviteCode} with your friend (expires in 10 min). Waiting for peer...";

                _pairPollCts?.Cancel();
                _pairPollCts?.Dispose();
                _pairPollCts = new CancellationTokenSource();
                _ = PollPairingWaitAsync(invite.InviteCode, _pairPollCts.Token);
            });
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() => PairingStatusText = $"Could not publish pairing code: {ex.Message}");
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
            await EnsureInitializedAsync();
            var result = await _mesh.AcceptPairingInviteAsync(JoinInviteCode);
            if (result == null)
            {
                PairingStatusText = "Invite code not found, expired, or signaling proxy unreachable.";
                return;
            }

            PairingStatusText = $"Paired with {result.Value.Peer.DisplayName} (Verify: {result.Value.ShortAuthString}). Connecting...";
            JoinInviteCode = string.Empty;
        }
        catch (Exception ex)
        {
            PairingStatusText = $"Pairing error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task TogglePeerConnectionAsync(PeerId peerId)
    {
        try
        {
            bool wasConnected = _mesh.TryGetActiveConnection(peerId) != null;
            if (_mesh.IsPeerConnectedOrConnecting(peerId))
            {
                await _mesh.DisconnectPeerAsync(peerId);
                StatusMessage = wasConnected
                    ? $"Disconnected peer {peerId.ShortLabel} (pairing stays saved)."
                    : $"Cancelled connection attempt to peer {peerId.ShortLabel}.";
                return;
            }

            bool sent = await _mesh.ConnectToPeerAsync(peerId);
            if (!sent)
            {
                StatusMessage = $"Could not start connection to peer {peerId.ShortLabel}. Check signaling proxy settings.";
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Connection attempt failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ConnectPeerAsync(PeerId peerId) => await TogglePeerConnectionAsync(peerId);

    [RelayCommand]
    private async Task RevokePeerAsync(PeerId peerId)
    {
        await _mesh.RevokeAndUnpairPeerAsync(peerId);
        StatusMessage = $"Unpaired and disconnected peer {peerId.ShortLabel}.";
    }

    [RelayCommand]
    private async Task KickViewerAsync(PeerId viewerPeerId)
    {
        await _mesh.Host.RevokePeerAsync(viewerPeerId);
        StatusMessage = $"Disconnected active viewer {viewerPeerId.ShortLabel}.";
    }

    [RelayCommand]
    private async Task TogglePeerTranscodeAsync(TrustedPeerDisplayModel model)
    {
        var updated = model.RawRecord with { AllowLiveTranscode = !model.AllowLiveTranscode };
        await _mesh.UpdatePeerPermissionsAsync(updated);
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

        ApplyNetworkEndpointsFromFields();
        await _mesh.UpdateLocalDisplayNameAsync(cur.LumexDisplayName);

        StatusMessage = HasCustomTurnConfigured
            ? "Saved Lumex network & custom BYO-TURN settings."
            : "Saved Lumex network settings (automatic cross-network relay active).";
    }

    [RelayCommand]
    private void ClearCustomTurn()
    {
        CustomTurnUrl = string.Empty;
        CustomTurnUsername = string.Empty;
        CustomTurnCredential = string.Empty;

        var cur = _settings.Current;
        cur.LumexCustomTurnUrl = string.Empty;
        cur.LumexCustomTurnUsername = string.Empty;
        cur.LumexTurnCredential = string.Empty;
        _settings.Save();

        ApplyNetworkEndpointsFromFields();
        StatusMessage = "Cleared custom TURN settings. Lumex will use the automatic cross-network relay when needed.";
    }

    [RelayCommand]
    private async Task PlayPooledCardAsync(PooledItemCardModel card)
    {
        // Always start cleanly with Auto; user picks or locks resolution directly inside the VideoPlayer.
        await PlayCardWithPreferenceAsync(card, StreamQualityPreference.Auto);
    }

    public async Task PlayCardWithPreferenceAsync(PooledItemCardModel card, StreamQualityPreference preference, bool overrideRelay = false)
    {
        if (TryGetCardGroup(card) is { IsSeries: true, Episodes.Count: > 0 } seriesGroup)
        {
            int startIndex = -1;
            for (int i = 0; i < seriesGroup.Episodes.Count; i++)
            {
                if (seriesGroup.Episodes[i].Entry.IsAnySourceOnline)
                {
                    startIndex = i;
                    break;
                }
            }

            if (startIndex < 0)
            {
                var firstOwner = seriesGroup.Episodes[0].Entry.BestSource.OwnerDisplayName;
                StatusMessage = $"'{seriesGroup.Title}' is offline ({firstOwner} is not connected). Click Connect on {firstOwner} first.";
                return;
            }

            await PlaySeriesEpisodesAsync(seriesGroup.Episodes, startIndex, preference, overrideRelay);
            return;
        }

        await PlayEntryWithPreferenceAsync(card.Entry, preference, overrideRelay);
    }

    public async Task PlaySeriesEpisodeAsync(
        LumexEpisodeEntry episode,
        IReadOnlyList<LumexEpisodeEntry> seriesEpisodes,
        StreamQualityPreference preference = StreamQualityPreference.Auto,
        bool overrideRelay = false)
    {
        if (seriesEpisodes == null || seriesEpisodes.Count == 0)
        {
            await PlayEntryWithPreferenceAsync(episode.Entry, preference, overrideRelay);
            return;
        }

        int idx = -1;
        for (int i = 0; i < seriesEpisodes.Count; i++)
        {
            if (string.Equals(seriesEpisodes[i].Entry.GroupKey, episode.Entry.GroupKey, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }

        await PlaySeriesEpisodesAsync(seriesEpisodes, Math.Max(0, idx), preference, overrideRelay);
    }

    private async Task PlaySeriesEpisodesAsync(
        IReadOnlyList<LumexEpisodeEntry> episodes,
        int startIndex,
        StreamQualityPreference preference,
        bool overrideRelay)
    {
        var target = episodes[Math.Clamp(startIndex, 0, episodes.Count - 1)];
        if (!target.Entry.BestSource.IsOnline)
        {
            StatusMessage = $"'{target.SeriesTitle}' S{target.SeasonNumber:D2}E{target.EpisodeNumber:D2} is offline ({target.Entry.BestSource.OwnerDisplayName} is not connected).";
            return;
        }

        IsBusy = true;
        try
        {
            await _playbackAdapter.PlayPooledSeriesAsync(episodes, startIndex, preference, overrideRelay);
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

    public async Task PlayEntryWithPreferenceAsync(PooledMediaEntry entry, StreamQualityPreference preference, bool overrideRelay = false)
    {
        var source = entry.BestSource;
        if (!source.IsOnline)
        {
            StatusMessage = $"'{entry.PrimaryItem.Title}' is offline ({source.OwnerDisplayName} is not connected). Click Connect on {source.OwnerDisplayName} first.";
            return;
        }

        IsBusy = true;
        try
        {
            await _playbackAdapter.PlayPooledSourceAsync(source, preference, overrideRelay);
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
        _inFlightPosterFetches.Clear();
        await _localShares.LoadAndIndexSharesAsync();
        await _mesh.BroadcastCatalogToOnlinePeersAsync();
        DispatchRefresh();
    }

    private async Task PollPairingWaitAsync(string inviteCode, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var deadline = DateTimeOffset.UtcNow.AddMinutes(10);

        while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) break;
                var paired = await _mesh.PollPairingCompletionWithSasAsync(inviteCode, ct).ConfigureAwait(false);
                if (paired != null)
                {
                    await _dispatcher.EnqueueAsync(() =>
                    {
                        PairingStatusText = $"Paired with {paired.Value.Peer.DisplayName} (Verify: {paired.Value.ShortAuthString}). Connecting...";
                        ActiveInviteCode = string.Empty;
                    }).ConfigureAwait(false);
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
    }

    private async Task SyncSharesAndBroadcastAsync()
    {
        await _mesh.BroadcastCatalogToOnlinePeersAsync().ConfigureAwait(false);
        DispatchRefresh();
    }

    private void LoadSettingsIntoFields()
    {
        (_settings as Services.SettingsService)?.EnsureSecretsLoaded();
        var cur = _settings.Current;
        LocalDeviceName = string.IsNullOrWhiteSpace(cur.LumexDisplayName) ? Environment.MachineName : cur.LumexDisplayName;
        IsSharingEnabled = cur.LumexSharingEnabled;
        MaxConcurrentPeers = Math.Clamp(cur.LumexMaxConcurrentPeers, 1, 8);
        MaxUploadMbps = Math.Max(0, cur.LumexMaxUploadMbps);
        AllowLiveTranscoding = cur.LumexAllowLiveTranscoding;
        _suppressAdaptiveCacheSave = true;
        try
        {
            AdaptiveCachePath = cur.LumexAdaptiveCachePath ?? string.Empty;
            AdaptiveCacheMaxGbIndex = MaxGbToIndex(cur.LumexAdaptiveCacheMaxGb);
        }
        finally
        {
            _suppressAdaptiveCacheSave = false;
        }
        StunServersText = cur.LumexStunServers;
        CustomTurnUrl = cur.LumexCustomTurnUrl;
        CustomTurnUsername = cur.LumexCustomTurnUsername;
        CustomTurnCredential = cur.LumexTurnCredential;

        ApplyAdaptiveCacheSettings(saveSettings: false);
        RefreshAdaptiveCacheUsage();
        ApplyNetworkEndpointsFromFields();
        PersistAndApplyHostPolicy(saveSettings: false);
    }

    private void ApplyNetworkEndpointsFromFields()
    {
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

    private static int MaxGbToIndex(int maxGb)
    {
        for (int i = 0; i < AdaptiveCacheCapGbOptions.Length; i++)
        {
            if (AdaptiveCacheCapGbOptions[i] == maxGb)
            {
                return i;
            }
        }

        return 1; // 25 GB
    }

    private static int IndexToMaxGb(int index)
        => index >= 0 && index < AdaptiveCacheCapGbOptions.Length ? AdaptiveCacheCapGbOptions[index] : 25;

    private void ApplyAdaptiveCacheSettings(bool saveSettings)
    {
        int maxGb = IndexToMaxGb(AdaptiveCacheMaxGbIndex);
        long capBytes = maxGb <= 0 ? 0L : (long)maxGb * 1024L * 1024L * 1024L;
        string normalizedPath = string.IsNullOrWhiteSpace(AdaptiveCachePath) ? string.Empty : AdaptiveCachePath.Trim();

        _mesh.Host.AdaptiveCache?.UpdateSettings(normalizedPath, capBytes);
        if (saveSettings)
        {
            var cur = _settings.Current;
            cur.LumexAdaptiveCachePath = normalizedPath;
            cur.LumexAdaptiveCacheMaxGb = maxGb;
            _settings.Save();
        }

        RefreshAdaptiveCacheUsage();
    }

    public void RefreshAdaptiveCacheUsage()
    {
        var cache = _mesh.Host.AdaptiveCache;
        if (cache == null)
        {
            AdaptiveCacheUsageText = "Adaptive cache unavailable";
            return;
        }

        var usage = cache.GetUsageSnapshot();
        string capLabel = usage.CapBytes <= 0 ? "Unlimited" : FormatBytes(usage.CapBytes);
        string titleWord = usage.CachedTitleCount == 1 ? "title" : "titles";
        AdaptiveCacheUsageText = $"{FormatBytes(usage.TotalBytes)} used across {usage.CachedTitleCount} {titleWord} (Cap: {capLabel})";
    }

    public IReadOnlyList<string> GetCachedProfileIds(PooledItemCardModel card)
    {
        var cache = _mesh.Host.AdaptiveCache;
        if (cache == null || card.LocalVirtualMediaId == Guid.Empty)
        {
            return Array.Empty<string>();
        }

        string? path = _localShares.TryGetLocalFilePath(card.LocalVirtualMediaId);
        if (string.IsNullOrWhiteSpace(path))
        {
            return Array.Empty<string>();
        }

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return Array.Empty<string>();
            }

            return cache.GetCachedProfileIds(
                card.LocalVirtualMediaId,
                info.Length,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public AdaptiveCacheUsage? GetAdaptiveCacheUsage() => _mesh.Host.AdaptiveCache?.GetUsageSnapshot();

    [RelayCommand]
    private async Task PickAdaptiveCacheFolderAsync()
    {
        string? folder = await _filePickers.PickSingleFolderPathAsync(PickerLocationId.VideosLibrary);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        AdaptiveCachePath = folder.Trim();
        ApplyAdaptiveCacheSettings(saveSettings: true);
        StatusMessage = $"Adaptive cache folder updated to {AdaptiveCacheDisplayPath}.";
    }

    [RelayCommand]
    private void ResetAdaptiveCacheFolder()
    {
        AdaptiveCachePath = string.Empty;
        ApplyAdaptiveCacheSettings(saveSettings: true);
        StatusMessage = "Adaptive cache folder reset to default location.";
    }

    [RelayCommand]
    private async Task ClearAdaptiveCacheAsync()
    {
        var cache = _mesh.Host.AdaptiveCache;
        if (cache == null)
        {
            return;
        }

        if (IsPreOptimizing)
        {
            CancelPreOptimize();
        }

        await cache.ClearCacheAsync().ConfigureAwait(false);
        await _dispatcher.EnqueueAsync(() =>
        {
            RefreshAdaptiveCacheUsage();
            StatusMessage = "Cleared all pre-optimized adaptive copies from disk.";
        }).ConfigureAwait(false);
    }

    [RelayCommand]
    private void CancelPreOptimize()
    {
        try { _preOptimizeCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public async Task DeleteOptimizedCopyAsync(PooledItemCardModel card)
    {
        var cache = _mesh.Host.AdaptiveCache;
        if (cache == null || card.LocalVirtualMediaId == Guid.Empty)
        {
            return;
        }

        await cache.DeleteOptimizedCopyAsync(card.LocalVirtualMediaId).ConfigureAwait(false);
        await _dispatcher.EnqueueAsync(() =>
        {
            RefreshAdaptiveCacheUsage();
            StatusMessage = $"Removed pre-optimized adaptive copy for '{card.Title}'.";
        }).ConfigureAwait(false);
    }

    public async Task PreOptimizeMediaAsync(PooledItemCardModel card, IReadOnlyList<AbrProfile> profiles)
    {
        var cache = _mesh.Host.AdaptiveCache;
        if (cache == null)
        {
            StatusMessage = "Adaptive cache is unavailable.";
            return;
        }

        if (IsPreOptimizing)
        {
            StatusMessage = "Another adaptive copy preparation is already running.";
            return;
        }

        if (card.LocalVirtualMediaId == Guid.Empty || profiles.Count == 0)
        {
            return;
        }

        string? sourcePath = _localShares.TryGetLocalFilePath(card.LocalVirtualMediaId);
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            StatusMessage = $"Could not locate original file for '{card.Title}'.";
            return;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(sourcePath);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not inspect '{card.Title}': {ex.Message}";
            return;
        }

        var localItem = card.Entry.Sources.FirstOrDefault(s => s.IsLocal && s.Item.VirtualMediaId == card.LocalVirtualMediaId)?.Item
                        ?? card.Entry.PrimaryItem;

        _preOptimizeCts?.Cancel();
        _preOptimizeCts?.Dispose();
        var cts = new CancellationTokenSource();
        _preOptimizeCts = cts;

        IsPreOptimizing = true;
        PreOptimizeProgress = 0;
        PreOptimizeStatusText = $"Preparing adaptive copy for '{card.Title}' ({profiles.Count} {(profiles.Count == 1 ? "profile" : "profiles")})…";

        var progress = new Progress<double>(ratio =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                PreOptimizeProgress = Math.Clamp(ratio * 100.0, 0.0, 100.0);
                PreOptimizeStatusText = $"Preparing '{card.Title}' — {PreOptimizeProgress:F0}%";
            });
        });

        try
        {
            var result = await Task.Run(() => cache.PreOptimizeAsync(
                card.LocalVirtualMediaId,
                info.FullName,
                info.Length,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                localItem.Height,
                profiles,
                progress,
                cts.Token), cts.Token).ConfigureAwait(false);

            await _dispatcher.EnqueueAsync(() =>
            {
                RefreshAdaptiveCacheUsage();
                if (result.BuiltProfileIds.Count > 0)
                {
                    string builtNames = string.Join(", ", result.BuiltProfileIds);
                    string skipSuffix = result.SkippedProfileMessages.Count > 0
                        ? $" (Skipped: {string.Join("; ", result.SkippedProfileMessages)})"
                        : string.Empty;
                    StatusMessage = $"Prepared adaptive copy for '{card.Title}' [{builtNames}].{skipSuffix}";
                }
                else
                {
                    StatusMessage = $"No adaptive copies were created for '{card.Title}'. {string.Join("; ", result.SkippedProfileMessages)}";
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                RefreshAdaptiveCacheUsage();
                StatusMessage = $"Cancelled adaptive copy preparation for '{card.Title}'.";
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                RefreshAdaptiveCacheUsage();
                StatusMessage = $"Adaptive copy preparation failed for '{card.Title}': {ex.Message}";
            }).ConfigureAwait(false);
        }
        finally
        {
            await _dispatcher.EnqueueAsync(() =>
            {
                IsPreOptimizing = false;
                PreOptimizeProgress = 0;
                PreOptimizeStatusText = string.Empty;
            }).ConfigureAwait(false);

            if (ReferenceEquals(_preOptimizeCts, cts))
            {
                _preOptimizeCts = null;
            }
            cts.Dispose();
        }
    }

    private void DispatchRefresh()
    {
        if (_disposed) return;
        _dispatcher.TryEnqueue(RefreshCollectionsOnUiThread);
    }

    private void RefreshCollectionsOnUiThread()
    {
        if (_disposed) return;
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(RefreshCollectionsOnUiThread);
            return;
        }

        if (_isRefreshingUi)
        {
            _refreshRequestedWhileRefreshing = true;
            return;
        }

        _isRefreshingUi = true;
        try
        {
            do
            {
                _refreshRequestedWhileRefreshing = false;

                _allPooled = _mesh.BuildPooledCatalog().ToList();
                ApplyPoolFiltersCore();

                var nextShareRoots = _localShares.GetShareRoots()
                    .Select(root => new ShareRootDisplayModel(
                        root.ShareId,
                        root.DisplayName,
                        root.Kind == ShareKind.FolderLibrary ? "Shared Folder" : "Selected Videos",
                        root.ItemCount))
                    .ToList();
                ReconcileCollectionByEquality(ShareRoots, nextShareRoots);

                var nextPeers = new List<TrustedPeerDisplayModel>();
                int connectedCount = 0;
                int connectingCount = 0;

                foreach (var (peer, status, linkType, count, detail) in _mesh.GetPeerSummaries())
                {
                    bool isOnline = status == PeerLinkStatus.Connected;
                    bool isConnecting = status == PeerLinkStatus.Connecting;
                    if (isOnline) connectedCount++;
                    else if (isConnecting) connectingCount++;

                    string statusText = status switch
                    {
                        PeerLinkStatus.Connected => $"Connected · {FormatLinkBadge(linkType)} ({count} shared)",
                        PeerLinkStatus.Connecting => string.IsNullOrWhiteSpace(detail) ? "Connecting..." : detail,
                        PeerLinkStatus.Failed => string.IsNullOrWhiteSpace(detail) ? "Connection failed · Click Connect" : $"Failed: {detail}",
                        _ => count > 0 ? $"Offline · {count} cached" : "Offline · Click Connect to stream"
                    };

                    string actionLabel = status switch
                    {
                        PeerLinkStatus.Connected => "Disconnect",
                        PeerLinkStatus.Connecting => "Connecting...",
                        _ => "Connect"
                    };

                    nextPeers.Add(new TrustedPeerDisplayModel(
                        peer.Id,
                        peer.DisplayName,
                        peer.Id.ShortLabel,
                        status,
                        isOnline,
                        isConnecting,
                        statusText,
                        actionLabel,
                        count,
                        peer.AllowLiveTranscode,
                        peer));
                }

                ReconcileCollectionByEquality(TrustedPeers, nextPeers);

                var firstOnlinePeer = TrustedPeers.FirstOrDefault(p => p.IsOnline);
                if (firstOnlinePeer != null &&
                    (PairingStatusText.EndsWith("Connecting...", StringComparison.Ordinal) ||
                     PairingStatusText.EndsWith("Connecting peer link...", StringComparison.Ordinal) ||
                     PairingStatusText.EndsWith("Linking P2P tunnel...", StringComparison.Ordinal)))
                {
                    PairingStatusText = $"{firstOnlinePeer.DisplayName}: {firstOnlinePeer.StatusText}";
                }

                HasTrustedPeers = TrustedPeers.Count > 0;
                HasConnectedPeers = connectedCount > 0;
                MeshStatusSummary = connectedCount > 0
                    ? $"{connectedCount} peer{(connectedCount == 1 ? string.Empty : "s")} connected"
                    : connectingCount > 0
                        ? "Connecting to peer..."
                        : HasTrustedPeers
                            ? "Peers offline · Click Connect"
                            : "Pair a PC to begin";

                RefreshHostTelemetry();
            }
            while (_refreshRequestedWhileRefreshing && !_disposed);
        }
        finally
        {
            _isRefreshingUi = false;
        }
    }

    public void RefreshHostTelemetry()
    {
        var snapshot = _mesh.Host.GetPerformanceSnapshot();
        var viewers = _mesh.Host.GetActiveViewers();

        var nextViewers = viewers
            .Select(v => new ActiveViewerDisplayModel(
                v.SessionId,
                v.ViewerPeerId,
                v.ViewerDisplayName,
                v.MediaTitle,
                v.Tier.ToString(),
                FormatLinkBadge(v.LinkType),
                FormatBytes(v.BytesServed),
                v.ProfileLabel,
                FormatBitrate(v.CurrentUploadBps),
                v.PeerRttMs > 0 ? $"{v.PeerRttMs} ms" : "-- ms"))
            .ToList();
        ReconcileCollectionByEquality(ActiveViewers, nextViewers);

        ActiveViewerCount = snapshot.ActiveViewerCount;
        HasActiveViewers = snapshot.ActiveViewerCount > 0;
        HostUploadSpeedText = FormatBitrate(snapshot.TotalUploadBps);
        HostTotalServedText = FormatBytes(snapshot.TotalBytesServed);
        HostSharingStateText = !snapshot.IsSharingEnabled
            ? "Paused"
            : snapshot.AllowLiveTranscoding ? "Sharing • Direct + GPU" : "Sharing • Direct Only";
        HostUploadCapText = snapshot.MaxUploadBitsPerSecond > 0
            ? FormatBitrate(snapshot.MaxUploadBitsPerSecond)
            : "Unlimited (LAN Max)";
        HostAverageRttText = snapshot.AverageRttMs > 0 ? $"{snapshot.AverageRttMs} ms" : "-- ms";
        HostConnectedPeersCountText = $"{snapshot.ConnectedPeerCount} online · max {snapshot.MaxConcurrentPeers}";

        if (snapshot.ActiveViewerCount > 0)
        {
            HostPerfButtonLabel = $"Live · {HostUploadSpeedText}";
            HostStreamSummaryText = $"Serving {snapshot.ActiveViewerCount} stream{(snapshot.ActiveViewerCount == 1 ? string.Empty : "s")} at {HostUploadSpeedText} ({HostTotalServedText} sent)";
        }
        else
        {
            HostPerfButtonLabel = "Stream Health";
            HostStreamSummaryText = snapshot.ConnectedPeerCount > 0
                ? $"Ready · {snapshot.ConnectedPeerCount} peer{(snapshot.ConnectedPeerCount == 1 ? string.Empty : "s")} connected, waiting for playback"
                : "No peers are actively streaming from this PC.";
        }
    }

    private void ApplyPoolFilters()
    {
        if (_disposed) return;
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(ApplyPoolFilters);
            return;
        }

        if (_isRefreshingUi)
        {
            _refreshRequestedWhileRefreshing = true;
            return;
        }

        _isRefreshingUi = true;
        try
        {
            ApplyPoolFiltersCore();
        }
        finally
        {
            _isRefreshingUi = false;
        }
    }

    private void ApplyPoolFiltersCore()
    {
        var existingByKey = new Dictionary<string, PooledItemCardModel>(FilteredPooledItems.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var existing in FilteredPooledItems)
        {
            existingByKey.TryAdd(existing.Entry.GroupKey, existing);
        }

        var consolidated = LumexLibraryConsolidator.ConsolidateAndSort(_allPooled);
        _consolidatedGroupsByCardKey.Clear();

        var nextCards = new List<PooledItemCardModel>(consolidated.Count);
        string q = SearchQuery?.Trim() ?? string.Empty;

        foreach (var group in consolidated)
        {
            _consolidatedGroupsByCardKey[group.PrimaryEntry.GroupKey] = group;

            if (!string.IsNullOrEmpty(q) && !MatchesSearchQuery(group, q))
            {
                continue;
            }

            PooledMediaEntry entry = group.PrimaryEntry;
            var best = entry.BestSource;
            var localSource = group.IsSeries
                ? group.Episodes.SelectMany(ep => ep.Entry.Sources).FirstOrDefault(s => s.IsLocal)
                : entry.Sources.FirstOrDefault(s => s.IsLocal);
            bool canRemoveLocal = localSource != null;
            Guid localMediaId = localSource?.Item.VirtualMediaId ?? Guid.Empty;

            string? posterUrl = ResolvePosterForGroup(group);
            string? backdropUrl = ResolveBackdropForGroup(group, localSource);
            string? logoUrl = ResolveLogoForGroup(group, localSource);
            string? releaseYear = group.IsSeries
                ? group.SeasonSubtitle
                : ResolveReleaseYear(entry, localSource);

            string peerSourceLabel = group.IsSeries
                ? BuildSeriesSourceLabel(group, best)
                : best.IsLocal
                    ? (entry.Sources.Count > 1 ? $"Your Share + {entry.Sources.Count - 1}" : "Your Share")
                    : $"{best.OwnerDisplayName}" + (entry.OnlineSourceCount > 1 ? $" (+{entry.OnlineSourceCount - 1})" : string.Empty);

            string subtitle;
            if (group.IsSeries)
            {
                subtitle = LumexLibraryConsolidator.FormatSeriesSubtitle(group.SeasonCount, group.Episodes.Count, group.IsAnyOnline);
            }
            else
            {
                var subtitleParts = new List<string>(3);
                if (!entry.IsAnySourceOnline) subtitleParts.Add("Offline");
                if (!string.IsNullOrWhiteSpace(releaseYear)) subtitleParts.Add(releaseYear);
                if (!string.IsNullOrWhiteSpace(entry.PrimaryItem.ResolutionLabel)) subtitleParts.Add(entry.PrimaryItem.ResolutionLabel);
                else if (!string.IsNullOrWhiteSpace(entry.PrimaryItem.VideoCodec)) subtitleParts.Add(entry.PrimaryItem.VideoCodec.ToUpperInvariant());
                if (entry.PrimaryItem.FileSizeBytes > 0) subtitleParts.Add(FormatBytes(entry.PrimaryItem.FileSizeBytes));
                subtitle = string.Join(" • ", subtitleParts);
            }

            string linkBadge = FormatLinkBadge(best.LinkType);
            string fileSizeText = FormatBytes(group.IsSeries ? group.TotalFileSizeBytes : entry.PrimaryItem.FileSizeBytes);
            bool isOnline = group.IsAnyOnline;
            bool isLocalOnly = group.IsSeries
                ? group.Episodes.All(ep => ep.Entry.BestSource.IsLocal && ep.Entry.Sources.Count == 1)
                : (best.IsLocal && entry.Sources.Count == 1);

            string cardSourcePath = best.IsLocal
                ? (_localShares.TryGetLocalFilePath(best.Item.VirtualMediaId) ?? string.Empty)
                : string.Empty;

            PooledItemCardModel card;
            if (existingByKey.TryGetValue(entry.GroupKey, out var reusableCard) &&
                reusableCard.Entry.PrimaryItem.VirtualMediaId == entry.PrimaryItem.VirtualMediaId &&
                string.Equals(reusableCard.DisplayMedia.SourcePath ?? string.Empty, cardSourcePath, StringComparison.OrdinalIgnoreCase))
            {
                existingByKey.Remove(entry.GroupKey);
                reusableCard.UpdateFrom(
                    entry,
                    group.Title,
                    subtitle,
                    peerSourceLabel,
                    entry.PrimaryItem.ResolutionLabel,
                    entry.PrimaryItem.HdrFormat,
                    linkBadge,
                    fileSizeText,
                    isOnline,
                    isLocalOnly,
                    canRemoveLocal,
                    localMediaId,
                    posterUrl,
                    backdropUrl,
                    logoUrl,
                    releaseYear);
                card = reusableCard;
            }
            else
            {
                card = new PooledItemCardModel(
                    entry,
                    group.Title,
                    subtitle,
                    peerSourceLabel,
                    entry.PrimaryItem.ResolutionLabel,
                    entry.PrimaryItem.HdrFormat,
                    linkBadge,
                    fileSizeText,
                    isOnline,
                    isLocalOnly,
                    canRemoveLocal,
                    localMediaId,
                    posterUrl,
                    backdropUrl,
                    logoUrl,
                    releaseYear,
                    cardSourcePath);
            }

            if (group.IsSeries)
            {
                card.DisplayMedia.IsSeries = true;
                card.DisplayMedia.SeriesTitle = group.Title;
                card.DisplayMedia.Episodes = group.Episodes
                    .Select(ep =>
                    {
                        var epBest = ep.Entry.BestSource;
                        string? localPath = epBest.IsLocal ? _localShares.TryGetLocalFilePath(epBest.Item.VirtualMediaId) : null;
                        string? epStill = _localShares.TryGetLocalEpisodeStillUrl(epBest.Item.VirtualMediaId);
                        string? epTitleOverride = _localShares.TryGetLocalEpisodeTitle(epBest.Item.VirtualMediaId);
                        return LumexLibraryConsolidator.ToQueueEpisodeMediaItem(
                            ep,
                            posterUrl,
                            backdropUrl,
                            logoUrl,
                            epTitleOverride,
                            epStill,
                            localPath);
                    })
                    .ToList();
            }
            else
            {
                card.DisplayMedia.IsSeries = false;
                card.DisplayMedia.SeriesTitle = null;
                card.DisplayMedia.Episodes = null;
            }

            nextCards.Add(card);
        }

        FilteredPooledItems.UpdateInPlace(nextCards);
        IsPoolEmpty = FilteredPooledItems.Count == 0;
    }

    private static bool MatchesSearchQuery(LumexLibraryCardEntry group, string query)
    {
        if (group.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!group.IsSeries)
        {
            return group.PrimaryEntry.Sources.Any(s => s.OwnerDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        return group.Episodes.Any(ep =>
            ep.EpisodeTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            ep.Entry.PrimaryItem.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            ep.Entry.Sources.Any(s => s.OwnerDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)));
    }

    private static string BuildSeriesSourceLabel(LumexLibraryCardEntry group, PooledMediaSource best)
    {
        int onlinePeerCount = group.Episodes
            .SelectMany(ep => ep.Entry.Sources)
            .Where(s => s.IsOnline && !s.IsLocal)
            .Select(s => s.OwnerPeerId)
            .Distinct()
            .Count();

        if (best.IsLocal)
        {
            return onlinePeerCount > 0 ? $"Your Share + {onlinePeerCount}" : "Your Share";
        }

        return onlinePeerCount > 1 ? $"{best.OwnerDisplayName} (+{onlinePeerCount - 1})" : best.OwnerDisplayName;
    }

    private string? ResolvePosterForGroup(LumexLibraryCardEntry group)
    {
        if (!group.IsSeries)
        {
            return ResolvePosterUrlAndTriggerFetch(group.PrimaryEntry);
        }

        foreach (var ep in group.Episodes)
        {
            string? resolved = ResolvePosterUrlAndTriggerFetch(ep.Entry);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        return null;
    }

    private string? ResolveBackdropForGroup(LumexLibraryCardEntry group, PooledMediaSource? localSource)
    {
        string? primary = ResolveBackdropUrl(group.PrimaryEntry, localSource);
        if (!string.IsNullOrWhiteSpace(primary) || !group.IsSeries)
        {
            return primary;
        }

        foreach (var ep in group.Episodes)
        {
            var epLocal = ep.Entry.Sources.FirstOrDefault(s => s.IsLocal);
            string? candidate = ResolveBackdropUrl(ep.Entry, epLocal);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private string? ResolveLogoForGroup(LumexLibraryCardEntry group, PooledMediaSource? localSource)
    {
        string? primary = ResolveLogoUrl(group.PrimaryEntry, localSource);
        if (!string.IsNullOrWhiteSpace(primary) || !group.IsSeries)
        {
            return primary;
        }

        foreach (var ep in group.Episodes)
        {
            var epLocal = ep.Entry.Sources.FirstOrDefault(s => s.IsLocal);
            string? candidate = ResolveLogoUrl(ep.Entry, epLocal);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void ReconcileCollectionByEquality<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
        where T : class
    {
        if (next.Count == 0)
        {
            while (target.Count > 0)
            {
                target.RemoveAt(target.Count - 1);
            }
            return;
        }

        // Reuse identical instances so UpdateInPlace skips NotifyCollectionChanged on unchanged elements.
        var existingByEquality = new Dictionary<T, T>(target.Count);
        foreach (var existing in target)
        {
            existingByEquality.TryAdd(existing, existing);
        }

        var reconciled = new List<T>(next.Count);
        foreach (var candidate in next)
        {
            reconciled.Add(existingByEquality.TryGetValue(candidate, out var preserved) ? preserved : candidate);
        }

        target.UpdateInPlace(reconciled);
    }

    private string? ResolveBackdropUrl(PooledMediaEntry entry, PooledMediaSource? localSource)
    {
        if (localSource != null)
        {
            string? localBackdrop = _localShares.TryGetLocalBackdropUrl(localSource.Item.VirtualMediaId);
            if (!string.IsNullOrWhiteSpace(localBackdrop))
            {
                return localBackdrop;
            }
        }

        foreach (var src in entry.Sources)
        {
            if (IsSafeRemoteArtworkUrl(src.Item.BackdropUrl))
            {
                return src.Item.BackdropUrl;
            }
        }

        return null;
    }

    private string? ResolveLogoUrl(PooledMediaEntry entry, PooledMediaSource? localSource)
    {
        if (localSource != null)
        {
            string? localLogo = _localShares.TryGetLocalLogoUrl(localSource.Item.VirtualMediaId);
            if (!string.IsNullOrWhiteSpace(localLogo))
            {
                return localLogo;
            }
        }

        foreach (var src in entry.Sources)
        {
            if (IsSafeRemoteArtworkUrl(src.Item.LogoUrl))
            {
                return src.Item.LogoUrl;
            }
        }

        return null;
    }

    internal static bool IsSafeRemoteArtworkUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (System.Net.IPAddress.TryParse(host, out var ip))
        {
            if (System.Net.IPAddress.IsLoopback(ip))
            {
                return false;
            }

            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                    (b[0] == 169 && b[1] == 254) ||
                    (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && b[1] == 168) ||
                    (b[0] == 100 && b[1] >= 64 && b[1] <= 127))
                {
                    return false;
                }
            }
            else if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast ||
                     (ip.GetAddressBytes()[0] & 0xFE) == 0xFC)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidRasterImageBytes(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return true; // JPEG
        }

        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return true; // PNG
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return true; // WebP
        }

        return false;
    }

    private static void EnforcePosterCacheQuota(string dir, int maxFiles)
    {
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("*.jpg");
            if (files.Length < maxFiles)
            {
                return;
            }

            foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - maxFiles + 1))
            {
                try { old.Delete(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private string? ResolveReleaseYear(PooledMediaEntry entry, PooledMediaSource? localSource)
    {
        if (localSource != null)
        {
            string? localYear = _localShares.TryGetLocalReleaseYear(localSource.Item.VirtualMediaId);
            if (!string.IsNullOrWhiteSpace(localYear))
            {
                return localYear;
            }
        }

        foreach (var src in entry.Sources)
        {
            if (!string.IsNullOrWhiteSpace(src.Item.ReleaseYear))
            {
                return src.Item.ReleaseYear;
            }
        }

        return null;
    }

    private string? ResolvePosterUrlAndTriggerFetch(PooledMediaEntry entry)
    {
        var localSource = entry.Sources.FirstOrDefault(s => s.IsLocal);
        if (localSource != null)
        {
            string? localPoster = _localShares.TryGetLocalPosterPathOrUrl(localSource.Item.VirtualMediaId);
            if (!string.IsNullOrWhiteSpace(localPoster))
            {
                return localPoster;
            }
        }

        foreach (var src in entry.Sources)
        {
            if (IsSafeRemoteArtworkUrl(src.Item.PosterUrl))
            {
                return src.Item.PosterUrl;
            }
        }

        string postersDir = _localShares.PeerPostersCacheDirectory;
        foreach (var src in entry.Sources)
        {
            if (!src.IsLocal)
            {
                string cached = Path.Combine(postersDir, $"{src.Item.VirtualMediaId:N}.jpg");
                if (File.Exists(cached))
                {
                    return cached;
                }
            }
        }

        var onlineRemote = entry.Sources.FirstOrDefault(s => !s.IsLocal && s.IsOnline);
        if (onlineRemote != null && _inFlightPosterFetches.TryAdd(onlineRemote.Item.VirtualMediaId, 1))
        {
            _ = FetchAndApplyRemotePosterAsync(onlineRemote.OwnerPeerId, onlineRemote.Item.VirtualMediaId);
        }

        return null;
    }

    private async Task FetchAndApplyRemotePosterAsync(PeerId peerId, Guid virtualMediaId)
    {
        bool gateAcquired = false;
        try
        {
            await _posterFetchGate.WaitAsync().ConfigureAwait(false);
            gateAcquired = true;
            if (_disposed) return;

            byte[]? bytes = await _mesh.FetchPeerPosterAsync(peerId, virtualMediaId).ConfigureAwait(false);
            if (bytes == null || bytes.Length == 0 || bytes.Length > 512 * 1024 || !IsValidRasterImageBytes(bytes) || _disposed)
            {
                _inFlightPosterFetches.TryRemove(virtualMediaId, out _);
                return;
            }

            string dir = _localShares.PeerPostersCacheDirectory;
            Directory.CreateDirectory(dir);
            EnforcePosterCacheQuota(dir, maxFiles: 200);
            string filePath = Path.Combine(dir, $"{virtualMediaId:N}.jpg");
            await File.WriteAllBytesAsync(filePath, bytes).ConfigureAwait(false);

            await _dispatcher.EnqueueAsync(() =>
            {
                if (_disposed) return;
                foreach (var card in FilteredPooledItems)
                {
                    bool matches = card.Entry.Sources.Any(s => s.Item.VirtualMediaId == virtualMediaId) ||
                        (TryGetCardGroup(card) is { IsSeries: true } group &&
                         group.Episodes.Any(ep => ep.Entry.Sources.Any(s => s.Item.VirtualMediaId == virtualMediaId)));
                    if (matches)
                    {
                        card.PosterUrl = filePath;
                    }
                }

                try
                {
                    if (App.Services != null)
                    {
                        bool historyUpdated = false;
                        var historyService = App.Services?.GetService(typeof(IHistoryService)) as IHistoryService;
                        if (historyService != null)
                        {
                            foreach (var h in historyService.RecentlyPlayed)
                            {
                                if (h.IsLumexStream && h.LumexVirtualMediaId == virtualMediaId)
                                {
                                    if (string.IsNullOrWhiteSpace(h.PosterUrl))
                                    {
                                        h.PosterUrl = filePath;
                                        historyUpdated = true;
                                    }
                                    if (string.IsNullOrWhiteSpace(h.BackdropUrl))
                                    {
                                        h.BackdropUrl = filePath;
                                        historyUpdated = true;
                                    }
                                }
                            }
                            if (historyUpdated)
                            {
                                _ = historyService.SaveHistoryAsync();
                            }
                        }
                        var telemetryVm = App.Services?.GetService(typeof(LumexTelemetryOverlayViewModel)) as LumexTelemetryOverlayViewModel;
                        if (telemetryVm?.IsStreamingRemote == true)
                        {
                            telemetryVm.RefreshPooledQueue();
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }).ConfigureAwait(false);
        }
        catch
        {
            _inFlightPosterFetches.TryRemove(virtualMediaId, out _);
        }
        finally
        {
            if (gateAcquired)
            {
                _posterFetchGate.Release();
            }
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

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1_073_741_824L) return $"{bytes / 1_073_741_824.0:F2} GB";
        if (bytes >= 1_048_576L) return $"{bytes / 1_048_576.0:F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    public static string FormatBitrate(long bitsPerSecond)
    {
        if (bitsPerSecond >= 1_000_000_000L) return $"{bitsPerSecond / 1_000_000_000.0:F2} Gbps";
        if (bitsPerSecond >= 1_000_000L) return $"{bitsPerSecond / 1_000_000.0:F1} Mbps";
        if (bitsPerSecond >= 1_000L) return $"{bitsPerSecond / 1_000.0:F0} Kbps";
        return "0.0 Mbps";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mesh.MeshStateChanged -= _meshChangedHandler;
        _localShares.SharesUpdated -= _sharesChangedHandler;
        _mesh.Host.ActiveViewersChanged -= _viewersChangedHandler;
        try { _pairPollCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _pairPollCts?.Dispose();
        try { _preOptimizeCts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _preOptimizeCts?.Dispose();
    }
}
