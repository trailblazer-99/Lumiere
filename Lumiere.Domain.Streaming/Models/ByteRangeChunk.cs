using System;

namespace Lumiere.Domain.Streaming.Models;

/// <summary>
/// Represents an aligned 64-bit byte-range read request safe for 100 GB+ media files.
/// </summary>
public readonly record struct ByteRangeRequest
{
    public const int DefaultChunkSizeBytes = 2 * 1024 * 1024; // 2 MiB
    public const int MaxChunkSizeBytes = 4 * 1024 * 1024;     // 4 MiB hard cap

    public Guid VirtualMediaId { get; }
    public ulong RequestId { get; }
    public uint SeekEpoch { get; }
    public long Offset { get; }
    public int Length { get; }

    public ByteRangeRequest(Guid virtualMediaId, ulong requestId, uint seekEpoch, long offset, int length)
    {
        if (virtualMediaId == Guid.Empty)
        {
            throw new ArgumentException("VirtualMediaId cannot be empty.", nameof(virtualMediaId));
        }

        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "Byte offset must be non-negative.");
        }

        if (length <= 0 || length > MaxChunkSizeBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, $"Length must be within 1..{MaxChunkSizeBytes} bytes.");
        }

        VirtualMediaId = virtualMediaId;
        RequestId = requestId;
        SeekEpoch = seekEpoch;
        Offset = offset;
        Length = length;
    }

    public long ExclusiveEndOffset => checked(Offset + Length);

    /// <summary>
    /// Clamps the requested byte count safely to the actual 64-bit file size without overflowing.
    /// </summary>
    public int ClampLength(long totalFileSizeBytes)
    {
        if (totalFileSizeBytes <= 0 || Offset >= totalFileSizeBytes)
        {
            return 0;
        }

        long remaining = totalFileSizeBytes - Offset;
        return remaining >= Length ? Length : (int)remaining;
    }
}

/// <summary>
/// Metadata envelope describing a returned chunk payload over the P2P bulk channel.
/// </summary>
public readonly record struct ByteRangeSlice(
    ulong RequestId,
    uint SeekEpoch,
    long Offset,
    int Length,
    long TotalFileSizeBytes,
    bool IsEndOfStream);
