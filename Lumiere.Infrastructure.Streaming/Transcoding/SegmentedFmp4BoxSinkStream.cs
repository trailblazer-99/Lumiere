using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// Managed COM IStream fed into MFCreateFMPEG4MediaSink that incrementally splits ISO-BMFF boxes
/// into an initialization segment (ftyp + moov) and bounded 2-second fragmented media segments (moof + mdat).
/// </summary>
public sealed class SegmentedFmp4BoxSinkStream : IStream, IDisposable
{
    private const int DefaultMaxRetainedHistorySegments = 12;
    private const int ProducerMaxLeadSegments = 18;

    private readonly MemoryStream _boxBuffer = new(256 * 1024);
    private readonly List<byte> _initAccumulator = new();
    private readonly List<byte> _pendingFragment = new();
    private readonly ConcurrentDictionary<int, byte[]> _segments = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> _segmentWaiters = new();
    private readonly TaskCompletionSource<byte[]> _initReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _sync = new();

    private byte[]? _initSegment;
    private int _nextSequenceNumber;
    private int _highestRequestedSeq;
    private long _logicalPosition;
    private bool _hasSeenMoov;
    private bool _pendingHasMoof;
    private bool _completed;

    public bool HasInitializationSegment
    {
        get { lock (_sync) { return _initSegment != null; } }
    }

    public Task<byte[]> WaitForInitializationSegmentAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            if (_initSegment != null)
            {
                return Task.FromResult(_initSegment);
            }
        }

        return WaitWithCancellationAsync(_initReadyTcs.Task, ct);
    }

    public Task<byte[]> WaitForSegmentAsync(int sequenceNumber, CancellationToken ct)
    {
        UpdateHighestRequestedLocked(sequenceNumber, lockTaken: false);

        if (_segments.TryGetValue(sequenceNumber, out var existing))
        {
            return Task.FromResult(existing);
        }

        lock (_sync)
        {
            UpdateHighestRequestedLocked(sequenceNumber, lockTaken: true);

            if (_segments.TryGetValue(sequenceNumber, out existing))
            {
                return Task.FromResult(existing);
            }

            if (_completed)
            {
                return Task.FromResult(Array.Empty<byte>());
            }

            var waiter = _segmentWaiters.GetOrAdd(
                sequenceNumber,
                _ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));

            return WaitWithCancellationAsync(waiter.Task, ct);
        }
    }

    public void WaitForConsumerBudget(CancellationToken ct)
    {
        lock (_sync)
        {
            while (!_completed &&
                   !ct.IsCancellationRequested &&
                   (_nextSequenceNumber - _highestRequestedSeq) > ProducerMaxLeadSegments)
            {
                Monitor.Wait(_sync, 50);
            }
        }
    }

    private void UpdateHighestRequestedLocked(int sequenceNumber, bool lockTaken)
    {
        if (sequenceNumber <= Volatile.Read(ref _highestRequestedSeq))
        {
            return;
        }

        if (lockTaken)
        {
            if (sequenceNumber > _highestRequestedSeq)
            {
                _highestRequestedSeq = sequenceNumber;
                Monitor.PulseAll(_sync);
            }
            return;
        }

        lock (_sync)
        {
            if (sequenceNumber > _highestRequestedSeq)
            {
                _highestRequestedSeq = sequenceNumber;
                Monitor.PulseAll(_sync);
            }
        }
    }

    public void MarkCompleted()
    {
        lock (_sync)
        {
            if (_completed) return;
            _completed = true;

            if (_pendingHasMoof && _pendingFragment.Count > 0)
            {
                EmitCompletedSegmentLocked(_pendingFragment.ToArray());
                _pendingFragment.Clear();
                _pendingHasMoof = false;
            }

            if (_initSegment == null && _initAccumulator.Count > 0)
            {
                _initSegment = _initAccumulator.ToArray();
                _initReadyTcs.TrySetResult(_initSegment);
            }
            else if (_initSegment == null)
            {
                _initReadyTcs.TrySetResult(Array.Empty<byte>());
            }

            foreach (var kvp in _segmentWaiters)
            {
                kvp.Value.TrySetResult(Array.Empty<byte>());
            }
            _segmentWaiters.Clear();
            Monitor.PulseAll(_sync);
        }
    }

    public void Write(byte[] pv, int cb, IntPtr pcbWritten)
    {
        if (cb > 0 && pv != null)
        {
            lock (_sync)
            {
                _boxBuffer.Write(pv, 0, cb);
                _logicalPosition += cb;
                ParseCompleteBoxesLocked();
            }
        }

        if (pcbWritten != IntPtr.Zero)
        {
            Marshal.WriteInt32(pcbWritten, cb);
        }
    }

    /// <summary>
    /// Feeds raw bytes directly in unit tests or non-COM paths.
    /// </summary>
    public void WriteRawBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;

        lock (_sync)
        {
            _boxBuffer.Write(data);
            _logicalPosition += data.Length;
            ParseCompleteBoxesLocked();
        }
    }

    private void ParseCompleteBoxesLocked()
    {
        byte[] raw = _boxBuffer.GetBuffer();
        int totalLen = (int)_boxBuffer.Length;
        int offset = 0;

        while (totalLen - offset >= 8)
        {
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(offset, 4));
            string fourCc = Encoding.ASCII.GetString(raw, offset + 4, 4);

            long boxSize = size32;
            int headerSize = 8;
            if (size32 == 1)
            {
                if (totalLen - offset < 16) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(raw.AsSpan(offset + 8, 8));
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                break; // Open-ended box until stream end
            }

            if (boxSize < headerSize || boxSize > int.MaxValue || totalLen - offset < boxSize)
            {
                break;
            }

            var boxSpan = raw.AsSpan(offset, (int)boxSize);
            HandleCompletedBoxLocked(fourCc, boxSpan);
            offset += (int)boxSize;
        }

        if (offset > 0)
        {
            int remaining = totalLen - offset;
            if (remaining > 0)
            {
                Buffer.BlockCopy(raw, offset, raw, 0, remaining);
            }
            _boxBuffer.SetLength(remaining);
        }
    }

    private void HandleCompletedBoxLocked(string fourCc, ReadOnlySpan<byte> boxBytes)
    {
        if (!_hasSeenMoov)
        {
            if (fourCc is "ftyp" or "moov" or "free" or "skip" or "uuid")
            {
                _initAccumulator.AddRange(boxBytes);
                if (fourCc == "moov")
                {
                    _hasSeenMoov = true;
                    _initSegment = _initAccumulator.ToArray();
                    _initReadyTcs.TrySetResult(_initSegment);
                }
                return;
            }
        }

        if (fourCc == "moof")
        {
            if (_pendingHasMoof && _pendingFragment.Count > 0)
            {
                EmitCompletedSegmentLocked(_pendingFragment.ToArray());
                _pendingFragment.Clear();
            }

            _pendingHasMoof = true;
            _pendingFragment.AddRange(boxBytes);
            return;
        }

        if (_pendingHasMoof)
        {
            _pendingFragment.AddRange(boxBytes);
            if (fourCc == "mdat")
            {
                EmitCompletedSegmentLocked(_pendingFragment.ToArray());
                _pendingFragment.Clear();
                _pendingHasMoof = false;
            }
        }
    }

    private void EmitCompletedSegmentLocked(byte[] segmentBytes)
    {
        int seq = _nextSequenceNumber++;
        _segments[seq] = segmentBytes;

        int pruneCutoff = Volatile.Read(ref _highestRequestedSeq) - DefaultMaxRetainedHistorySegments;
        if (pruneCutoff > 0)
        {
            foreach (int oldKey in _segments.Keys)
            {
                if (oldKey < pruneCutoff)
                {
                    _segments.TryRemove(oldKey, out _);
                }
            }
        }

        if (_segmentWaiters.TryRemove(seq, out var waiter))
        {
            waiter.TrySetResult(segmentBytes);
        }
    }

    private static async Task<byte[]> WaitWithCancellationAsync(Task<byte[]> innerTask, CancellationToken ct)
    {
        using var reg = ct.Register(() => { });
        return await innerTask.WaitAsync(ct).ConfigureAwait(false);
    }

    public void Read(byte[] pv, int cb, IntPtr pcbRead)
    {
        if (pcbRead != IntPtr.Zero) Marshal.WriteInt32(pcbRead, 0);
    }

    public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
    {
        long target = dwOrigin switch
        {
            0 => dlibMove, // STREAM_SEEK_SET
            1 => _logicalPosition + dlibMove, // STREAM_SEEK_CUR
            2 => _logicalPosition + dlibMove, // STREAM_SEEK_END
            _ => _logicalPosition
        };

        _logicalPosition = Math.Max(0, target);
        if (plibNewPosition != IntPtr.Zero)
        {
            Marshal.WriteInt64(plibNewPosition, _logicalPosition);
        }
    }

    public void SetSize(long libNewSize) { }
    public void Commit(int grfCommitFlags) { }
    public void Revert() { }
    public void LockRegion(long libOffset, long cb, int dwLockType) { }
    public void UnlockRegion(long libOffset, long cb, int dwLockType) { }
    public void CopyTo(IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) { }

    public void Stat(out STATSTG pstatstg, int grfStatFlag)
    {
        pstatstg = new STATSTG
        {
            type = 2, // STGTY_STREAM
            grfMode = 2, // STGM_READWRITE so MFCreateMFByteStreamOnStream reports MFBYTESTREAM_IS_WRITABLE
            cbSize = _logicalPosition
        };
    }

    public void Clone(out IStream ppstm) => throw new NotSupportedException();

    public void Dispose()
    {
        MarkCompleted();
        _boxBuffer.Dispose();
    }
}
