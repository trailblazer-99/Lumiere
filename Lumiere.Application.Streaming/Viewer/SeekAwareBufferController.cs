using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Protocol;
using Lumiere.Domain.Streaming.Models;

namespace Lumiere.Application.Streaming.Viewer;

/// <summary>
/// Dual-region 64-bit read-ahead cache with instant seek-epoch cancellation and metadata LRU pinning.
/// Isolates WMF head/tail container probes from thrashing the sequential read-ahead buffer on 100 GB+ files.
/// </summary>
public sealed class SeekAwareBufferController : IAsyncDisposable
{
    public const int ChunkSizeBytes = 512 * 1024;                               // 512 KiB low-latency chunks
    public const int DefaultLookAheadChunks = 24;                              // 12 MiB default read-ahead pipeline
    public const int MaxLookAheadChunks = 64;                                  // 32 MiB ceiling (~10s @ 25 Mbps 4K HDR)
    public const int MaxWindowChunks = 128;                                    // 64 MiB sliding RAM window
    public const int MaxPinnedMetadataChunks = 24;                             // 12 MiB pinned head/tail LRU

    private readonly Guid _sessionId;
    private readonly Guid _virtualMediaId;
    private readonly long _totalFileSizeBytes;
    private readonly long _averageBitrateBps;
    private readonly IPeerConnection _connection;

    private readonly ConcurrentDictionary<long, byte[]> _pinnedMetadataCache = new();
    private readonly ConcurrentDictionary<long, byte[]> _windowCache = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<byte[]>> _inFlightChunks = new();
    private readonly ConcurrentQueue<long> _windowOrder = new();
    private readonly ConcurrentQueue<long> _pinnedOrder = new();

    private readonly object _seekSync = new();
    private CancellationTokenSource _epochCts = new();
    private uint _seekEpoch = 1;
    private long _nextRequestId = 1;
    private long _lastRequestedOffset = -1;
    private long _bytesReceivedWindow;
    private long _totalBytesReceived;
    private long _lastThroughputSampleTicks = Stopwatch.GetTimestamp();
    private long _lastComputedThroughputBps;
    private int _activeWaiters;
    private bool _disposed;

    public SeekAwareBufferController(
        Guid sessionId,
        Guid virtualMediaId,
        long totalFileSizeBytes,
        IPeerConnection connection,
        long averageBitrateBps = 0)
    {
        _sessionId = sessionId;
        _virtualMediaId = virtualMediaId;
        _totalFileSizeBytes = totalFileSizeBytes;
        _averageBitrateBps = Math.Max(0, averageBitrateBps);
        _connection = connection;
    }

    public static int ComputeTargetLookAheadChunks(long averageFileBitrateBps)
    {
        if (averageFileBitrateBps <= 0)
        {
            return DefaultLookAheadChunks;
        }

        // Target >= 10 seconds of read-ahead so high-bitrate 4K HDR Direct streams stay well above
        // AbrDecisionEngine.DirectLowBufferThresholdSeconds (4.0s) instead of falsely stepping down to SDR.
        double bytesFor10s = (averageFileBitrateBps / 8.0) * 10.0;
        int chunks = (int)Math.Ceiling(bytesFor10s / ChunkSizeBytes);
        return Math.Clamp(chunks, DefaultLookAheadChunks, MaxLookAheadChunks);
    }

    public uint CurrentSeekEpoch
    {
        get { lock (_seekSync) { return _seekEpoch; } }
    }

    public long TotalBytesReceived => Interlocked.Read(ref _totalBytesReceived);

    public bool IsTransferIdle => Volatile.Read(ref _activeWaiters) == 0 && _inFlightChunks.IsEmpty && Interlocked.Read(ref _totalBytesReceived) > 0;

    public long SampleIntervalThroughputBps()
    {
        long nowTicks = Stopwatch.GetTimestamp();
        long prevTicks = Interlocked.Exchange(ref _lastThroughputSampleTicks, nowTicks);
        long bytes = Interlocked.Exchange(ref _bytesReceivedWindow, 0);
        double elapsedSec = (double)(nowTicks - prevTicks) / Stopwatch.Frequency;
        if (elapsedSec <= 0.05)
        {
            return Interlocked.Read(ref _lastComputedThroughputBps);
        }

        if (bytes > 0)
        {
            long bps = (long)((bytes * 8.0) / elapsedSec);
            Interlocked.Exchange(ref _lastComputedThroughputBps, bps);
            return bps;
        }

        return Volatile.Read(ref _activeWaiters) == 0 && _inFlightChunks.IsEmpty
            ? Interlocked.Read(ref _lastComputedThroughputBps)
            : 0;
    }

    public double EstimateBufferHealthSeconds(long averageFileBitrateBps)
    {
        long cursor = Interlocked.Read(ref _lastRequestedOffset);
        if (cursor < 0)
        {
            return 12.0; // Initial startup before first range request
        }

        if (IsTransferIdle)
        {
            // Viewer player has filled its own OS buffer and stopped pulling chunks; assume healthy.
            return 12.0;
        }

        long startChunk = cursor / ChunkSizeBytes;
        long contiguousBytes = 0;
        for (int i = 0; i < MaxWindowChunks; i++)
        {
            long idx = startChunk + i;
            if (_windowCache.TryGetValue(idx, out var data) || _pinnedMetadataCache.TryGetValue(idx, out data))
            {
                contiguousBytes += data.Length;
            }
            else if (_inFlightChunks.ContainsKey(idx))
            {
                contiguousBytes += ChunkSizeBytes / 2;
            }
            else
            {
                break;
            }
        }

        long offsetInFirstChunk = cursor % ChunkSizeBytes;
        contiguousBytes = Math.Max(0, contiguousBytes - offsetInFirstChunk);
        long bitrate = Math.Max(2_000_000L, averageFileBitrateBps);
        return (contiguousBytes * 8.0) / bitrate;
    }

    public async Task<ReadOnlyMemory<byte>> ReadRangeAsync(long offset, int length, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (offset < 0 || offset >= _totalFileSizeBytes || length <= 0)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        int clampedLength = (int)Math.Min(length, _totalFileSizeBytes - offset);
        long firstChunk = offset / ChunkSizeBytes;
        long lastChunk = (offset + clampedLength - 1) / ChunkSizeBytes;
        bool isTailProbe = IsTailProbeRegion(firstChunk);

        if (!isTailProbe)
        {
            int targetLookAhead = ComputeTargetLookAheadChunks(_averageBitrateBps);
            long prevCursor = Interlocked.Exchange(ref _lastRequestedOffset, offset);
            long jumpThreshold = Math.Max(16 * 1024 * 1024L, (long)targetLookAhead * ChunkSizeBytes);
            bool isJumpSeek = prevCursor >= 0 && Math.Abs(offset - prevCursor) > jumpThreshold;

            if (isJumpSeek && !IsRangeFullyCached(offset, clampedLength))
            {
                await TriggerSeekCancellationAsync().ConfigureAwait(false);
            }

            // Always keep read-ahead pipeline warm during sequential playback (starting from chunk 0).
            _ = PrefetchAheadAsync(lastChunk + 1, targetLookAhead);
        }

        if (firstChunk == lastChunk)
        {
            byte[] chunkData = await GetOrFetchChunkAsync(firstChunk, ct).ConfigureAwait(false);
            int innerOffset = (int)(offset - (firstChunk * ChunkSizeBytes));
            int available = Math.Max(0, Math.Min(clampedLength, chunkData.Length - innerOffset));
            return chunkData.AsMemory(innerOffset, available);
        }

        byte[] output = new byte[clampedLength];
        int written = 0;
        for (long idx = firstChunk; idx <= lastChunk && written < clampedLength; idx++)
        {
            byte[] chunkData = await GetOrFetchChunkAsync(idx, ct).ConfigureAwait(false);
            long chunkStart = idx * ChunkSizeBytes;
            int srcOffset = idx == firstChunk ? (int)(offset - chunkStart) : 0;
            int toCopy = Math.Min(clampedLength - written, chunkData.Length - srcOffset);
            if (toCopy <= 0)
            {
                break;
            }

            Buffer.BlockCopy(chunkData, srcOffset, output, written, toCopy);
            written += toCopy;
        }

        return output.AsMemory(0, written);
    }

    public void OnBulkFrameArrived(in BulkFrameHeader header, ReadOnlySpan<byte> payload)
    {
        if (header.SessionId != _sessionId || header.Kind != BulkFrameKind.DirectRangeChunk)
        {
            return;
        }

        uint activeEpoch = CurrentSeekEpoch;
        if (header.SeekEpoch < activeEpoch && !IsMetadataProbeRegion(header.OffsetOrSequence / ChunkSizeBytes))
        {
            // Drop stale chunk arriving after a user seek.
            return;
        }

        long chunkIndex = header.OffsetOrSequence / ChunkSizeBytes;
        byte[] copy = payload.ToArray();
        StoreChunk(chunkIndex, copy);

        Interlocked.Add(ref _bytesReceivedWindow, copy.Length);
        Interlocked.Add(ref _totalBytesReceived, copy.Length);

        if (_inFlightChunks.TryRemove(chunkIndex, out var tcs))
        {
            tcs.TrySetResult(copy);
        }
    }

    private bool IsRangeFullyCached(long offset, int length)
    {
        long firstChunk = offset / ChunkSizeBytes;
        long lastChunk = (offset + length - 1) / ChunkSizeBytes;
        for (long idx = firstChunk; idx <= lastChunk; idx++)
        {
            if (!_windowCache.ContainsKey(idx) && !_pinnedMetadataCache.ContainsKey(idx))
            {
                return false;
            }
        }
        return true;
    }

    private async Task TriggerSeekCancellationAsync()
    {
        uint nextEpoch;
        CancellationTokenSource oldCts;
        lock (_seekSync)
        {
            _seekEpoch++;
            nextEpoch = _seekEpoch;
            oldCts = _epochCts;
            _epochCts = new CancellationTokenSource();
        }

        try { oldCts.Cancel(); } catch { }
        oldCts.Dispose();

        foreach (var kvp in _inFlightChunks)
        {
            if (!IsMetadataProbeRegion(kvp.Key) && _inFlightChunks.TryRemove(kvp.Key, out var staleTcs))
            {
                staleTcs.TrySetCanceled();
            }
        }

        try
        {
            var cancelMsg = WireControlEnvelope.Encode(
                ControlMessageTypes.CancelBeforeEpoch,
                new CancelBeforeEpochMessage(_sessionId, nextEpoch));
            await _connection.SendControlAsync(cancelMsg, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Transport drop handled by outer coordinator.
        }
    }

    private async Task<byte[]> GetOrFetchChunkAsync(long chunkIndex, CancellationToken ct)
    {
        while (true)
        {
            if (_pinnedMetadataCache.TryGetValue(chunkIndex, out var pinned))
            {
                return pinned;
            }

            if (_windowCache.TryGetValue(chunkIndex, out var cached))
            {
                return cached;
            }

            CancellationToken epochToken;
            uint epoch;
            lock (_seekSync)
            {
                epochToken = _epochCts.Token;
                epoch = _seekEpoch;
            }

            bool createdByUs = false;
            TaskCompletionSource<byte[]> tcs;
            if (_inFlightChunks.TryGetValue(chunkIndex, out var existing))
            {
                if (existing.Task.IsCanceled || existing.Task.IsFaulted)
                {
                    _inFlightChunks.TryRemove(new System.Collections.Generic.KeyValuePair<long, TaskCompletionSource<byte[]>>(chunkIndex, existing));
                    continue;
                }

                tcs = existing;
            }
            else
            {
                tcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (_inFlightChunks.TryAdd(chunkIndex, tcs))
                {
                    createdByUs = true;
                }
                else
                {
                    continue;
                }
            }

            if (createdByUs)
            {
                long byteOffset = checked(chunkIndex * ChunkSizeBytes);
                if (byteOffset < _totalFileSizeBytes)
                {
                    ulong reqId = (ulong)Interlocked.Increment(ref _nextRequestId);
                    int batchCount = IsTailProbeRegion(chunkIndex) ? 1 : 4;
                    var batchEntries = new System.Collections.Generic.List<(long Index, TaskCompletionSource<byte[]> Tcs)>(batchCount)
                    {
                        (chunkIndex, tcs)
                    };
                    for (int b = 1; b < batchCount; b++)
                    {
                        long batchIdx = chunkIndex + b;
                        long batchOff = checked(batchIdx * ChunkSizeBytes);
                        if (batchOff >= _totalFileSizeBytes) break;
                        if (_windowCache.ContainsKey(batchIdx) || _pinnedMetadataCache.ContainsKey(batchIdx))
                        {
                            break;
                        }
                        var batchTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (!_inFlightChunks.TryAdd(batchIdx, batchTcs))
                        {
                            break;
                        }
                        batchEntries.Add((batchIdx, batchTcs));
                    }

                    var msg = WireControlEnvelope.Encode(
                        ControlMessageTypes.RangeBatchRequest,
                        new RangeBatchRequestMessage(_sessionId, _virtualMediaId, reqId, epoch, byteOffset, batchEntries.Count, ChunkSizeBytes));

                    try
                    {
                        await _connection.SendControlAsync(msg, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        foreach (var (idx, entryTcs) in batchEntries)
                        {
                            _inFlightChunks.TryRemove(new System.Collections.Generic.KeyValuePair<long, TaskCompletionSource<byte[]>>(idx, entryTcs));
                            entryTcs.TrySetCanceled();
                        }
                        throw;
                    }
                }
            }

            Interlocked.Increment(ref _activeWaiters);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, epochToken);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && !epochToken.IsCancellationRequested)
            {
                _inFlightChunks.TryRemove(new System.Collections.Generic.KeyValuePair<long, TaskCompletionSource<byte[]>>(chunkIndex, tcs));
                tcs.TrySetCanceled();
                throw new TimeoutException($"Timed out waiting for chunk {chunkIndex} from peer.");
            }
            finally
            {
                Interlocked.Decrement(ref _activeWaiters);
            }
        }
    }

    private async Task PrefetchAheadAsync(long startChunkIndex, int count)
    {
        var addedEntries = new System.Collections.Generic.List<(long Index, TaskCompletionSource<byte[]> Tcs)>(Math.Max(1, count));
        try
        {
            CancellationToken epochToken;
            uint epoch;
            lock (_seekSync)
            {
                if (_disposed) return;
                epochToken = _epochCts.Token;
                epoch = _seekEpoch;
            }

            long firstMissing = -1;

            for (int i = 0; i < count; i++)
            {
                long idx = startChunkIndex + i;
                long offset = checked(idx * ChunkSizeBytes);
                if (offset >= _totalFileSizeBytes)
                {
                    break;
                }

                bool alreadyHave = _windowCache.ContainsKey(idx) ||
                                   _pinnedMetadataCache.ContainsKey(idx) ||
                                   _inFlightChunks.ContainsKey(idx);

                if (!alreadyHave)
                {
                    var prefetchTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (!_inFlightChunks.TryAdd(idx, prefetchTcs))
                    {
                        if (firstMissing >= 0) break;
                        continue;
                    }
                    if (firstMissing < 0)
                    {
                        firstMissing = idx;
                    }
                    addedEntries.Add((idx, prefetchTcs));
                }
                else if (firstMissing >= 0)
                {
                    // Stop at first cached/in-flight gap so the contiguous range sent to the host matches _inFlightChunks 1:1.
                    break;
                }
            }

            if (firstMissing >= 0 && addedEntries.Count > 0)
            {
                if (epochToken.IsCancellationRequested)
                {
                    CleanupInFlightEntries(addedEntries);
                    return;
                }

                ulong reqId = (ulong)Interlocked.Increment(ref _nextRequestId);
                var msg = WireControlEnvelope.Encode(
                    ControlMessageTypes.RangeBatchRequest,
                    new RangeBatchRequestMessage(_sessionId, _virtualMediaId, reqId, epoch, checked(firstMissing * ChunkSizeBytes), addedEntries.Count, ChunkSizeBytes));

                await _connection.SendControlAsync(msg, epochToken).ConfigureAwait(false);
            }
        }
        catch
        {
            CleanupInFlightEntries(addedEntries);
            // Best-effort prefetch; direct reads retry synchronously on demand.
        }
    }

    private void CleanupInFlightEntries(System.Collections.Generic.List<(long Index, TaskCompletionSource<byte[]> Tcs)> entries)
    {
        foreach (var (idx, entryTcs) in entries)
        {
            _inFlightChunks.TryRemove(new System.Collections.Generic.KeyValuePair<long, TaskCompletionSource<byte[]>>(idx, entryTcs));
            entryTcs.TrySetCanceled();
        }
    }

    private void StoreChunk(long chunkIndex, byte[] data)
    {
        if (IsMetadataProbeRegion(chunkIndex))
        {
            if (_pinnedMetadataCache.TryAdd(chunkIndex, data))
            {
                _pinnedOrder.Enqueue(chunkIndex);
                while (_pinnedMetadataCache.Count > MaxPinnedMetadataChunks && _pinnedOrder.TryDequeue(out long evict))
                {
                    _pinnedMetadataCache.TryRemove(evict, out _);
                }
            }
            else
            {
                _pinnedMetadataCache[chunkIndex] = data;
            }
            return;
        }

        if (_windowCache.TryAdd(chunkIndex, data))
        {
            _windowOrder.Enqueue(chunkIndex);
            while (_windowCache.Count > MaxWindowChunks && _windowOrder.TryDequeue(out long evict))
            {
                _windowCache.TryRemove(evict, out _);
            }
        }
        else
        {
            _windowCache[chunkIndex] = data;
        }
    }

    private bool IsMetadataProbeRegion(long chunkIndex)
    {
        if (chunkIndex <= 3) // First 2 MiB (MP4 ftyp/moov or MKV EBML Header/Tracks)
        {
            return true;
        }

        return IsTailProbeRegion(chunkIndex);
    }

    private bool IsTailProbeRegion(long chunkIndex)
    {
        long totalChunks = Math.Max(1, (_totalFileSizeBytes + ChunkSizeBytes - 1) / ChunkSizeBytes);
        return chunkIndex >= Math.Max(0, totalChunks - 8); // Last ~4 MiB (MP4 moov / MKV Cues)
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        lock (_seekSync)
        {
            try { _epochCts.Cancel(); } catch { }
            _epochCts.Dispose();
        }

        foreach (var kvp in _inFlightChunks)
        {
            kvp.Value.TrySetCanceled();
        }
        _inFlightChunks.Clear();
        _windowCache.Clear();
        _pinnedMetadataCache.Clear();
        return ValueTask.CompletedTask;
    }
}
