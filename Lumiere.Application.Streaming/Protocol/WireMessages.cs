using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Application.Streaming.Protocol;

public static class WireProtocolConstants
{
    public const int ProtocolVersion = 1;
    public const uint BulkMagic = 0x4C584D31; // "LXM1"
    public const int BulkHeaderSizeBytes = 41;
}

public enum BulkFrameKind : byte
{
    DirectRangeChunk = 1,
    VariableInitSegment = 2,
    VariableMediaSegment = 3,
    SubtitlePayload = 4,
    PosterThumbnail = 5,
    ErrorFrame = 255
}

/// <summary>
/// 41-byte fixed little-endian binary header for zero-overhead chunk transfer across P2P channels.
/// Layout: Magic(4) | Kind(1) | SessionId(16) | RequestId(8) | SeekEpoch(4) | OffsetOrSeq(8) -> plus TotalSize(8) &amp; Flags(1)?
/// Wait: kept compact at 50 bytes to include full 64-bit Offset and TotalFileSize.
/// </summary>
public readonly record struct BulkFrameHeader(
    BulkFrameKind Kind,
    Guid SessionId,
    ulong RequestId,
    uint SeekEpoch,
    long OffsetOrSequence,
    long TotalFileSizeBytes,
    int PayloadLength,
    bool IsEndOfStream)
{
    public const int EncodedSize = 54;

    public static void Write(Span<byte> destination, in BulkFrameHeader header)
    {
        if (destination.Length < EncodedSize)
        {
            throw new ArgumentException($"Destination span must be at least {EncodedSize} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0, 4), WireProtocolConstants.BulkMagic);
        destination[4] = (byte)header.Kind;
        header.SessionId.TryWriteBytes(destination.Slice(5, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(destination.Slice(21, 8), header.RequestId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(29, 4), header.SeekEpoch);
        BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(33, 8), header.OffsetOrSequence);
        BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(41, 8), header.TotalFileSizeBytes);
        BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(49, 4), header.PayloadLength);
        destination[53] = header.IsEndOfStream ? (byte)1 : (byte)0;
    }

    public static bool TryRead(ReadOnlySpan<byte> source, out BulkFrameHeader header)
    {
        if (source.Length < EncodedSize)
        {
            header = default;
            return false;
        }

        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(0, 4));
        if (magic != WireProtocolConstants.BulkMagic)
        {
            header = default;
            return false;
        }

        var kind = (BulkFrameKind)source[4];
        var sessionId = new Guid(source.Slice(5, 16));
        ulong requestId = BinaryPrimitives.ReadUInt64LittleEndian(source.Slice(21, 8));
        uint seekEpoch = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(29, 4));
        long offset = BinaryPrimitives.ReadInt64LittleEndian(source.Slice(33, 8));
        long totalSize = BinaryPrimitives.ReadInt64LittleEndian(source.Slice(41, 8));
        int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(49, 4));
        bool eos = source[53] != 0;

        header = new BulkFrameHeader(kind, sessionId, requestId, seekEpoch, offset, totalSize, payloadLen, eos);
        return payloadLen >= 0 && source.Length >= EncodedSize + payloadLen;
    }
}

public sealed record WireControlEnvelope(string Type, string PayloadJson)
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Encode<T>(string type, T payload)
    {
        var envelope = new WireControlEnvelope(type, JsonSerializer.Serialize(payload, SerializerOptions));
        return JsonSerializer.SerializeToUtf8Bytes(envelope, SerializerOptions);
    }

    public static WireControlEnvelope? Decode(ReadOnlySpan<byte> utf8Bytes)
    {
        return JsonSerializer.Deserialize<WireControlEnvelope>(utf8Bytes, SerializerOptions);
    }

    public T? DeserializePayload<T>()
    {
        return JsonSerializer.Deserialize<T>(PayloadJson, SerializerOptions);
    }
}

public static class ControlMessageTypes
{
    public const string Hello = "hello";
    public const string CatalogRequest = "catalog.req";
    public const string CatalogResponse = "catalog.res";
    public const string PreflightRequest = "preflight.req";
    public const string PreflightResponse = "preflight.res";
    public const string RangeBatchRequest = "range.req";
    public const string CancelBeforeEpoch = "range.cancel";
    public const string TranscodeOpenRequest = "transcode.open.req";
    public const string TranscodeOpenResponse = "transcode.open.res";
    public const string SegmentRequest = "segment.req";
    public const string SegmentTransferStart = "segment.start";
    public const string SubtitleRequest = "subtitle.req";
    public const string PosterRequest = "poster.req";
    public const string StreamClose = "stream.close";
    public const string PeerDisconnecting = "peer.disconnect";
    public const string Ping = "ping";
    public const string Pong = "pong";
}

public sealed record HelloMessage(
    int ProtocolVersion,
    string PeerId,
    string DisplayName,
    PeerCapabilities Capabilities,
    long CatalogRevision);

public sealed record CatalogSyncRequestMessage(long KnownRevision);

public sealed record CatalogSyncResponseMessage(VirtualCatalogSnapshot Snapshot);

public sealed record PreflightRequestMessage(
    Guid VirtualMediaId,
    PeerCapabilities ViewerCapabilities,
    StreamQualityPreference Preference,
    bool OverrideDirectOverRelay,
    long? ProbedThroughputBps = null);

public sealed record PreflightResponseMessage(
    bool Allowed,
    VirtualMediaItem? Manifest,
    ActivePlaybackTier RecommendedTier,
    AbrProfile? InitialProfile,
    IReadOnlyList<AbrProfile> Ladder,
    TransportLinkType LinkType,
    bool HostAllowsLiveTranscode,
    string? WarningMessage,
    string? DenialReason);

public sealed record RangeBatchRequestMessage(
    Guid SessionId,
    Guid VirtualMediaId,
    ulong FirstRequestId,
    uint SeekEpoch,
    long StartOffset,
    int ChunkCount,
    int ChunkSizeBytes);

public sealed record CancelBeforeEpochMessage(Guid SessionId, uint NewSeekEpoch);

public sealed record TranscodeOpenRequestMessage(
    Guid SessionId,
    Guid VirtualMediaId,
    double StartSeconds,
    string ProfileId,
    bool VideoCopyOnly);

public sealed record TranscodeOpenResponseMessage(
    Guid SessionId,
    bool Success,
    string EncoderName,
    double SegmentDurationSeconds,
    string? WarningOrError,
    bool OutputPreservesHdr = false);

public sealed record SegmentRequestMessage(
    Guid SessionId,
    ulong RequestId,
    uint SeekEpoch,
    int SequenceNumber);

public sealed record SegmentTransferStartMessage(
    Guid SessionId,
    ulong RequestId,
    int SequenceNumber);

public sealed record SubtitleRequestMessage(
    Guid SessionId,
    Guid SubtitleVirtualId,
    ulong RequestId);

public sealed record StreamCloseMessage(Guid SessionId, string Reason);

public sealed record PosterRequestMessage(Guid RequestId, Guid VirtualMediaId);

public sealed record PingPongMessage(long SentTicksUtc);
