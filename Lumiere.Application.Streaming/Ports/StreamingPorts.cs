using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Application.Streaming.Ports;

public sealed record DeviceIdentity(
    PeerId Id,
    string DisplayName,
    string PublicKeyBase64,
    string PrivateKeyPkcs8Base64);

public sealed record ResolvedShareFile(
    Guid VirtualMediaId,
    Guid ShareId,
    string CanonicalPath,
    VirtualMediaItem Metadata);

public sealed record SignalingEnvelope(
    string MessageId,
    PeerId FromPeerId,
    PeerId ToPeerId,
    string Kind,
    string CiphertextBase64,
    DateTimeOffset CreatedAtUtc);

public sealed record PairingMailboxRecord(
    string InviteCode,
    PeerId HostPeerId,
    string HostDisplayName,
    string HostPublicKeyBase64,
    string HostSignalAddressJson,
    PeerId? JoinerPeerId,
    string? JoinerDisplayName,
    string? JoinerPublicKeyBase64,
    string? JoinerSignalAddressJson,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Swappable rendezvous and out-of-band signaling broker (HTTP mailbox, WebSocket, or local LAN).
/// </summary>
public interface ISignalingChannel
{
    bool IsConfigured { get; }

    Task PublishPairingAsync(PairingMailboxRecord record, CancellationToken ct);
    Task<PairingMailboxRecord?> AcceptPairingAsync(string inviteCode, PeerId joinerId, string joinerName, string joinerPubKeyBase64, string joinerSignalJson, CancellationToken ct);
    Task<PairingMailboxRecord?> PollPairingAsync(string inviteCode, CancellationToken ct);

    Task PostSignalAsync(SignalingEnvelope envelope, CancellationToken ct);
    Task<IReadOnlyList<SignalingEnvelope>> PollSignalsAsync(PeerId recipientId, CancellationToken ct);
    Task<IceServerConfigResponse?> FetchIceServersAsync(CancellationToken ct) => Task.FromResult<IceServerConfigResponse?>(null);
    void BindIdentity(DeviceIdentity identity) { }
}

public sealed record IceServerDescriptor(
    IReadOnlyList<string> Urls,
    string? Username = null,
    string? Credential = null);

public sealed record IceServerConfigResponse(
    IReadOnlyList<IceServerDescriptor> IceServers,
    int TtlSeconds,
    bool Configured,
    bool QuotaExceeded = false);

public sealed record PeerLinkEndpoints(
    string LocalLanEndPoint,
    IReadOnlyList<string> StunServers,
    string? TurnServerUrl,
    string? TurnUsername,
    string? TurnCredential,
    int? PortMappedUdpPort,
    IReadOnlyList<IceServerDescriptor>? RelayServers = null);

public interface IPeerConnection : IAsyncDisposable
{
    PeerId RemotePeerId { get; }
    TransportLinkType LinkType { get; }
    int CurrentRttMs { get; }
    bool IsConnected { get; }

    event EventHandler? Connected;
    event EventHandler<ReadOnlyMemory<byte>>? ControlMessageReceived;
    event EventHandler<ReadOnlyMemory<byte>>? BulkFrameReceived;
    event EventHandler<string>? Disconnected;

    Task SendControlAsync(ReadOnlyMemory<byte> utf8Payload, CancellationToken ct);
    Task SendBulkFrameAsync(ReadOnlyMemory<byte> frameBytes, CancellationToken ct);
}

public interface IPeerTransport : IAsyncDisposable
{
    Task<(string SdpOrEndpointOffer, TransportLinkType CandidateHint)> CreateOfferAsync(
        PeerId localPeerId,
        PeerId remotePeerId,
        PeerLinkEndpoints endpoints,
        CancellationToken ct);

    Task<(IPeerConnection Connection, string SdpOrEndpointAnswer)> AcceptOfferAsync(
        PeerId localPeerId,
        PeerId remotePeerId,
        string offerPayload,
        PeerLinkEndpoints endpoints,
        CancellationToken ct);

    Task<IPeerConnection> CompleteOfferAsync(
        PeerId remotePeerId,
        string offerIdOrContext,
        string answerPayload,
        CancellationToken ct);

    Task AddIceCandidateAsync(PeerId remotePeerId, string candidateJson, CancellationToken ct);
}

/// <summary>
/// 64-bit random-access disk reader isolated from WinUI and raw path exposure.
/// </summary>
public interface IChunkFileReader
{
    Task<long> GetFileSizeAsync(string canonicalPath, CancellationToken ct);
    Task<int> ReadAsync(string canonicalPath, long offset, Memory<byte> destination, CancellationToken ct);
}

public sealed record EmbeddedSubtitleDescriptor(
    Guid VirtualMediaId,
    string CanonicalMediaPath,
    int TrackNumber,
    string Format,
    long FileSizeBytes,
    DateTimeOffset LastModifiedUtc);

/// <summary>
/// Lazily extracts embedded text subtitle tracks (e.g. MKV S_TEXT/UTF8, ASS, SSA) to disk cache on demand.
/// </summary>
public interface IEmbeddedSubtitleExtractor
{
    Task<string?> GetOrExtractSubtitlePathAsync(
        Guid virtualMediaId,
        string canonicalMediaPath,
        int trackNumber,
        string format,
        long fileSize,
        DateTimeOffset lastModifiedUtc,
        CancellationToken ct);
}

/// <summary>
/// Resolves opaque virtual media IDs to canonical paths while blocking directory traversal and symlink escapes.
/// </summary>
public interface ICanonicalShareResolver
{
    void UpdatePeerAcls(IEnumerable<TrustedPeerRecord> trustedPeers);
    bool TryResolveMedia(Guid virtualMediaId, PeerId requestingPeerId, out ResolvedShareFile resolved);
    bool TryResolveSubtitle(Guid subtitleVirtualId, PeerId requestingPeerId, out string canonicalPath, out string format);
    bool TryResolveEmbeddedSubtitle(Guid subtitleVirtualId, PeerId requestingPeerId, out EmbeddedSubtitleDescriptor descriptor)
    {
        descriptor = null!;
        return false;
    }
}

public interface IMediaPosterProvider
{
    Task<ReadOnlyMemory<byte>> GetPosterBytesAsync(Guid virtualMediaId, string canonicalPath, CancellationToken ct);
}

public sealed record HardwareEncoderCapabilities(
    bool HasHardwareEncoder,
    string PreferredEncoderName,
    bool SupportsHevcEncode,
    bool SupportsH264Encode,
    IReadOnlyList<string> DetectedAdapters);

public sealed record TranscodeRequest(
    Guid SessionId,
    string SourceCanonicalPath,
    double StartPositionSeconds,
    AbrProfile TargetProfile,
    bool VideoCopyOnly,
    double SegmentDurationSeconds = 2.0,
    bool AllowHdr10Output = false);

public interface ITranscodeSession : IAsyncDisposable
{
    Guid SessionId { get; }
    string EncoderName { get; }
    double SegmentDurationSeconds { get; }
    string? CompatibilityWarning { get; }
    bool OutputIsHdr => false;
    string? DiagnosticDetails => null;

    Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct);
    Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct);
}

/// <summary>
/// Hardware-accelerated on-the-fly transcoder (100% native Windows Media Foundation MFTs).
/// </summary>
public interface IHardwareTranscoder
{
    Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct);
    Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct);
}

/// <summary>
/// Persistent cryptographic identity, paired peer trust records, and offline catalog cache.
/// </summary>
public interface ITrustedPeerStore
{
    Task<DeviceIdentity> GetOrCreateDeviceIdentityAsync(string defaultDisplayName, CancellationToken ct);
    Task UpdateLocalDisplayNameAsync(string displayName, CancellationToken ct);
    Task<IReadOnlyList<TrustedPeerRecord>> GetTrustedPeersAsync(CancellationToken ct);
    Task SaveTrustedPeerAsync(TrustedPeerRecord peer, CancellationToken ct);
    Task RemoveTrustedPeerAsync(PeerId peerId, CancellationToken ct);
    Task<VirtualCatalogSnapshot?> GetCachedCatalogAsync(PeerId peerId, CancellationToken ct);
    Task SaveCachedCatalogAsync(VirtualCatalogSnapshot snapshot, CancellationToken ct);
}

public interface IHostPowerGuard
{
    IDisposable AcquireActiveTransferLock(string reason);
}

public interface ILocalHttpStreamBridge : IAsyncDisposable
{
    Uri RegisterDirectStream(
        Guid sessionId,
        string sessionToken,
        long totalBytes,
        string contentType,
        Func<long, int, CancellationToken, Task<ReadOnlyMemory<byte>>> readRangeAsync);

    Uri RegisterVariableStream(
        Guid sessionId,
        string sessionToken,
        double totalDurationSeconds,
        double segmentDurationSeconds,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> getInitSegmentAsync,
        Func<int, CancellationToken, Task<ReadOnlyMemory<byte>>> getMediaSegmentAsync);

    Uri RegisterSubtitle(
        Guid sessionId,
        string sessionToken,
        Guid subtitleId,
        string format,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> readSubtitleAsync);

    void UnregisterSession(Guid sessionId);
}

public interface IBandwidthLimiter
{
    void SetLimitBitsPerSecond(long bitsPerSecond);
    ValueTask WaitForBudgetAsync(int byteCount, CancellationToken ct);
}

public sealed record AdaptiveCacheUsage(
    long TotalBytes,
    int CachedTitleCount,
    int CachedProfileCount,
    long CapBytes);

public sealed record CachedProfileMetadata(
    string ProfileId,
    double SegmentDurationSeconds,
    int TotalSegments,
    long TotalBytes,
    long SourceFileSizeBytes,
    DateTimeOffset SourceLastModifiedUtc,
    bool OutputIsHdr = false);

public sealed record PreOptimizeResult(
    IReadOnlyList<string> BuiltProfileIds,
    IReadOnlyList<string> SkippedProfileMessages);

/// <summary>
/// Optional, host-controlled local disk cache for pre-optimized adaptive fMP4 copies.
/// Zero external binaries; Full Quality Direct always reads the untouched original file.
/// </summary>
public interface IAdaptiveSegmentCache
{
    string CacheRoot { get; }
    long CapBytes { get; }
    void UpdateSettings(string? cacheRoot, long capBytes);
    bool TryGetCachedProfile(Guid virtualMediaId, string profileId, long sourceFileSizeBytes, DateTimeOffset sourceLastModifiedUtc, out CachedProfileMetadata metadata);
    bool TryGetCachedInit(Guid virtualMediaId, string profileId, long sourceFileSizeBytes, DateTimeOffset sourceLastModifiedUtc, out ReadOnlyMemory<byte> initBytes);
    bool TryGetCachedSegment(Guid virtualMediaId, string profileId, int sequenceNumber, long sourceFileSizeBytes, DateTimeOffset sourceLastModifiedUtc, out ReadOnlyMemory<byte> segmentBytes);
    IReadOnlyList<string> GetCachedProfileIds(Guid virtualMediaId, long sourceFileSizeBytes, DateTimeOffset sourceLastModifiedUtc);
    Task<PreOptimizeResult> PreOptimizeAsync(
        Guid virtualMediaId,
        string sourceCanonicalPath,
        long sourceFileSizeBytes,
        DateTimeOffset sourceLastModifiedUtc,
        int sourceHeight,
        IReadOnlyList<AbrProfile> profiles,
        IProgress<double>? progress,
        CancellationToken ct);
    Task DeleteOptimizedCopyAsync(Guid virtualMediaId, CancellationToken ct = default);
    Task ClearCacheAsync(CancellationToken ct = default);
    AdaptiveCacheUsage GetUsageSnapshot();
}
