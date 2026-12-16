using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// Managed COM IStream fed into MFCreateFMPEG4MediaSink that incrementally splits ISO-BMFF boxes
/// into an initialization segment (ftyp + moov) and bounded 2-second fragmented media segments (moof + mdat),
/// while supporting in-place COM IStream Seek/Write back-patching used by Windows Media Foundation.
/// </summary>
public sealed class SegmentedFmp4BoxSinkStream : IStream, IDisposable
{
    private const int DefaultMaxRetainedHistorySegments = 12;
    private const int ProducerMaxLeadSegments = 18;

    private readonly List<byte> _staging = new(256 * 1024);
    private readonly List<byte> _initAccumulator = new();
    private readonly List<byte> _pendingFragment = new();
    private readonly ConcurrentDictionary<int, byte[]> _segments = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> _segmentWaiters = new();
    private readonly TaskCompletionSource<byte[]> _initReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _sync = new();

    private byte[]? _initSegment;
    private int _nextSequenceNumber;
    private int _highestRequestedSeq;
    private long _baseStreamOffset;
    private long _logicalPosition;
    private long _totalStreamLength;
    private long _pendingMoofStreamOffset;
    private int _parsedInStaging;
    private int _writeCalls;
    private int _seekCalls;
    private int _readCalls;
    private string _seenBoxes = string.Empty;
    private bool _hasSeenMoov;
    private bool _pendingHasMoof;
    private bool _completed;

    public string GetDiagnostics()
    {
        lock (_sync)
        {
            string head = _staging.Count >= 8
                ? $"{BinaryPrimitives.ReadUInt32BigEndian(CollectionsMarshal.AsSpan(_staging).Slice(0, 4))}:{Encoding.ASCII.GetString(CollectionsMarshal.AsSpan(_staging).Slice(4, 4))}"
                : "none";
            return $"len={_totalStreamLength},pos={_logicalPosition},base={_baseStreamOffset},stg={_staging.Count}(head={head}),writes={_writeCalls},seeks={_seekCalls},reads={_readCalls},moov={_hasSeenMoov},seqs={_nextSequenceNumber},boxes=[{_seenBoxes}]";
        }
    }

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

            // If this sequence was already produced and evicted from trailing history, fail fast instead of stalling for timeout.
            if (sequenceNumber < _nextSequenceNumber || _completed)
            {
                return Task.FromResult(Array.Empty<byte>());
            }

            var waiter = _segmentWaiters.GetOrAdd(
                sequenceNumber,
                _ => new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously));

            return WaitWithCancellationAsync(waiter.Task, ct);
        }
    }

    public void ResetBeforeRetry()
    {
        lock (_sync)
        {
            _staging.Clear();
            _initAccumulator.Clear();
            _pendingFragment.Clear();
            _segments.Clear();
            _initSegment = null;
            _nextSequenceNumber = 0;
            _highestRequestedSeq = 0;
            _baseStreamOffset = 0;
            _logicalPosition = 0;
            _totalStreamLength = 0;
            _pendingMoofStreamOffset = 0;
            _parsedInStaging = 0;
            _hasSeenMoov = false;
            _pendingHasMoof = false;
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

            ParseCompleteBoxesLocked();

            if (_pendingHasMoof && _pendingFragment.Count > 0)
            {
                byte[] segBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset);
                EmitCompletedSegmentLocked(segBytes);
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
        Interlocked.Increment(ref _writeCalls);
        if (cb > 0 && pv != null)
        {
            WriteAtLogicalPosition(pv.AsSpan(0, cb));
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
        WriteAtLogicalPosition(data);
    }

    private void WriteAtLogicalPosition(ReadOnlySpan<byte> data)
    {
        lock (_sync)
        {
            if (_logicalPosition < _baseStreamOffset)
            {
                long behind = _baseStreamOffset - _logicalPosition;
                if (behind >= data.Length)
                {
                    _logicalPosition += data.Length;
                    return;
                }

                data = data.Slice((int)behind);
                _logicalPosition = _baseStreamOffset;
            }

            long targetOffset = _logicalPosition;
            int relOffset = (int)(targetOffset - _baseStreamOffset);

            if (relOffset > _staging.Count)
            {
                int gap = relOffset - _staging.Count;
                for (int i = 0; i < gap; i++)
                {
                    _staging.Add(0);
                }
            }

            int overwrite = Math.Min(data.Length, _staging.Count - relOffset);
            for (int i = 0; i < overwrite; i++)
            {
                _staging[relOffset + i] = data[i];
            }

            if (data.Length > overwrite)
            {
                for (int i = overwrite; i < data.Length; i++)
                {
                    _staging.Add(data[i]);
                }
            }

            if (!_hasSeenMoov && relOffset < _parsedInStaging)
            {
                _initAccumulator.Clear();
                _parsedInStaging = 0;
            }

            _logicalPosition = targetOffset + data.Length;
            _totalStreamLength = Math.Max(_totalStreamLength, _baseStreamOffset + _staging.Count);

            // Defer box consumption if MF seeked backwards inside the staging window and is actively patching headers.
            if (_logicalPosition >= _totalStreamLength)
            {
                ParseCompleteBoxesLocked();
            }
        }
    }

    private void ParseCompleteBoxesLocked()
    {
        var raw = CollectionsMarshal.AsSpan(_staging);
        int totalLen = raw.Length;
        int offset = _parsedInStaging;

        while (totalLen - offset >= 8)
        {
            uint size32 = BinaryPrimitives.ReadUInt32BigEndian(raw.Slice(offset, 4));
            string fourCc = Encoding.ASCII.GetString(raw.Slice(offset + 4, 4));

            long boxSize = size32;
            int headerSize = 8;
            if (size32 == 1)
            {
                if (totalLen - offset < 16) break;
                boxSize = (long)BinaryPrimitives.ReadUInt64BigEndian(raw.Slice(offset + 8, 8));
                headerSize = 16;
            }
            else if (size32 == 0)
            {
                break; // Open-ended box awaiting size back-patch via Seek+Write
            }

            if (boxSize < headerSize || boxSize > int.MaxValue || totalLen - offset < boxSize)
            {
                break;
            }

            var boxSpan = raw.Slice(offset, (int)boxSize);
            long boxStreamOffset = _baseStreamOffset + offset;
            HandleCompletedBoxLocked(fourCc, boxSpan, boxStreamOffset);
            if (_seenBoxes.Length < 120)
            {
                _seenBoxes = string.IsNullOrEmpty(_seenBoxes) ? $"{fourCc}:{boxSize}" : $"{_seenBoxes},{fourCc}:{boxSize}";
            }
            offset += (int)boxSize;
        }

        // Never advance _baseStreamOffset until _hasSeenMoov is true so MFCreateFMPEG4MediaSink can freely Seek/patch headers near byte 0.
        if (offset > _parsedInStaging)
        {
            if (_hasSeenMoov)
            {
                _staging.RemoveRange(0, offset);
                _baseStreamOffset += offset;
                _parsedInStaging = 0;
            }
            else
            {
                _parsedInStaging = offset;
            }
        }
    }

    private void HandleCompletedBoxLocked(string fourCc, ReadOnlySpan<byte> boxBytes, long boxStreamOffset)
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
                byte[] prevBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset);
                EmitCompletedSegmentLocked(prevBytes);
                _pendingFragment.Clear();
            }

            _pendingHasMoof = true;
            _pendingMoofStreamOffset = boxStreamOffset;
            _pendingFragment.AddRange(boxBytes);
            return;
        }

        if (_pendingHasMoof)
        {
            _pendingFragment.AddRange(boxBytes);
            if (fourCc == "mdat")
            {
                byte[] segBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset);
                EmitCompletedSegmentLocked(segBytes);
                _pendingFragment.Clear();
                _pendingHasMoof = false;
            }
        }
    }

    /// <summary>
    /// Converts MFCreateFMPEG4MediaSink's monolithic-offset moof headers (tfhd base-data-offset-present)
    /// into standalone CMAF/HLS fMP4 headers using default-base-is-moof (0x020000) and moof-relative
    /// trun data_offset values, so AdaptiveMediaSource and MSE play every .m4s segment independently.
    /// </summary>
    private static byte[] RewriteStandaloneFragment(byte[] segmentBytes, long moofStreamOffset)
    {
        if (segmentBytes.Length < 16)
        {
            return segmentBytes;
        }

        uint moofSize = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(0, 4));
        if (moofSize < 16 || moofSize > segmentBytes.Length ||
            Encoding.ASCII.GetString(segmentBytes.AsSpan(4, 4)) != "moof")
        {
            return segmentBytes;
        }

        // First pass: count how many tfhd boxes have base-data-offset-present (0x000001) so we know total shrink.
        int trafsToStrip = 0;
        int pos = 8;
        int moofEnd = (int)moofSize;
        while (pos + 8 <= moofEnd)
        {
            uint childSize = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(pos, 4));
            if (childSize < 8 || pos + childSize > moofEnd) break;
            if (Encoding.ASCII.GetString(segmentBytes.AsSpan(pos + 4, 4)) == "traf")
            {
                int tPos = pos + 8;
                int tEnd = pos + (int)childSize;
                while (tPos + 8 <= tEnd)
                {
                    uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos, 4));
                    if (tcSz < 8 || tPos + tcSz > tEnd) break;
                    if (Encoding.ASCII.GetString(segmentBytes.AsSpan(tPos + 4, 4)) == "tfhd" && tcSz >= 24)
                    {
                        uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos + 8, 4));
                        if ((verFlags & 0x000001u) != 0)
                        {
                            trafsToStrip++;
                            break;
                        }
                    }
                    tPos += (int)tcSz;
                }
            }
            pos += (int)childSize;
        }

        if (trafsToStrip == 0)
        {
            return segmentBytes;
        }

        int totalShrink = trafsToStrip * 8;
        byte[] output = new byte[segmentBytes.Length - totalShrink];
        int outPos = 8; // Reserve 8 bytes for updated moof header
        pos = 8;

        while (pos + 8 <= moofEnd)
        {
            uint childSize = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(pos, 4));
            if (childSize < 8 || pos + childSize > moofEnd) break;
            string childCc = Encoding.ASCII.GetString(segmentBytes.AsSpan(pos + 4, 4));

            if (childCc != "traf")
            {
                segmentBytes.AsSpan(pos, (int)childSize).CopyTo(output.AsSpan(outPos));
                outPos += (int)childSize;
                pos += (int)childSize;
                continue;
            }

            int trafOutStart = outPos;
            outPos += 8; // Reserve 8 bytes for updated traf header
            long baseOffsetDeltaFromMoof = 0;

            int tPos = pos + 8;
            int tEnd = pos + (int)childSize;
            while (tPos + 8 <= tEnd)
            {
                uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos, 4));
                if (tcSz < 8 || tPos + tcSz > tEnd) break;
                string tcCc = Encoding.ASCII.GetString(segmentBytes.AsSpan(tPos + 4, 4));

                if (tcCc == "tfhd" && tcSz >= 24)
                {
                    uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos + 8, 4));
                    if ((verFlags & 0x000001u) != 0)
                    {
                        ulong absBaseOffset = BinaryPrimitives.ReadUInt64BigEndian(segmentBytes.AsSpan(tPos + 16, 8));
                        long rebasedBase = (long)absBaseOffset - moofStreamOffset;
                        // With default-base-is-moof, base offset becomes byte 0 of the shortened moof,
                        // and mdat has shifted earlier by totalShrink bytes.
                        baseOffsetDeltaFromMoof = rebasedBase - totalShrink;

                        uint newTfhdSz = tcSz - 8;
                        uint newVerFlags = (verFlags & ~0x000001u) | 0x020000u; // default-base-is-moof
                        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos, 4), newTfhdSz);
                        Encoding.ASCII.GetBytes("tfhd", output.AsSpan(outPos + 4, 4));
                        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos + 8, 4), newVerFlags);
                        // track_id (4 bytes)
                        segmentBytes.AsSpan(tPos + 12, 4).CopyTo(output.AsSpan(outPos + 12, 4));
                        // Copy any remaining tfhd fields after the 8-byte base_data_offset
                        int tailLen = (int)tcSz - 24;
                        if (tailLen > 0)
                        {
                            segmentBytes.AsSpan(tPos + 24, tailLen).CopyTo(output.AsSpan(outPos + 16, tailLen));
                        }
                        outPos += (int)newTfhdSz;
                        tPos += (int)tcSz;
                        continue;
                    }
                }
                else if (tcCc == "trun" && tcSz >= 20 && baseOffsetDeltaFromMoof != 0)
                {
                    segmentBytes.AsSpan(tPos, (int)tcSz).CopyTo(output.AsSpan(outPos));
                    uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(outPos + 8, 4));
                    if ((verFlags & 0x000001u) != 0) // data-offset-present
                    {
                        int oldDataOff = (int)BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(outPos + 16, 4));
                        int newDataOff = checked((int)(baseOffsetDeltaFromMoof + oldDataOff));
                        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos + 16, 4), (uint)newDataOff);
                    }
                    outPos += (int)tcSz;
                    tPos += (int)tcSz;
                    continue;
                }

                segmentBytes.AsSpan(tPos, (int)tcSz).CopyTo(output.AsSpan(outPos));
                outPos += (int)tcSz;
                tPos += (int)tcSz;
            }

            uint newTrafSize = (uint)(outPos - trafOutStart);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(trafOutStart, 4), newTrafSize);
            Encoding.ASCII.GetBytes("traf", output.AsSpan(trafOutStart + 4, 4));
            pos += (int)childSize;
        }

        uint newMoofSize = (uint)outPos;
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), newMoofSize);
        Encoding.ASCII.GetBytes("moof", output.AsSpan(4, 4));

        // Copy trailing boxes (mdat etc.) cleanly right after rewritten moof
        segmentBytes.AsSpan(moofEnd).CopyTo(output.AsSpan(outPos));
        return output;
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
        Interlocked.Increment(ref _readCalls);
        int read = 0;
        if (cb > 0 && pv != null)
        {
            lock (_sync)
            {
                if (_logicalPosition >= _baseStreamOffset)
                {
                    int rel = (int)(_logicalPosition - _baseStreamOffset);
                    if (rel < _staging.Count)
                    {
                        read = Math.Min(cb, _staging.Count - rel);
                        _staging.CopyTo(rel, pv, 0, read);
                        _logicalPosition += read;
                    }
                }
            }
        }

        if (pcbRead != IntPtr.Zero)
        {
            Marshal.WriteInt32(pcbRead, read);
        }
    }

    public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
    {
        Interlocked.Increment(ref _seekCalls);
        lock (_sync)
        {
            long target = dwOrigin switch
            {
                0 => dlibMove,                    // STREAM_SEEK_SET
                1 => _logicalPosition + dlibMove, // STREAM_SEEK_CUR
                2 => _totalStreamLength + dlibMove, // STREAM_SEEK_END
                _ => _logicalPosition
            };

            _logicalPosition = Math.Max(0, target);
            if (plibNewPosition != IntPtr.Zero)
            {
                Marshal.WriteInt64(plibNewPosition, _logicalPosition);
            }
        }
    }

    public void SetSize(long libNewSize) { }

    public void Commit(int grfCommitFlags)
    {
        lock (_sync)
        {
            if (_logicalPosition >= _totalStreamLength)
            {
                ParseCompleteBoxesLocked();
            }
        }
    }

    public void Revert() { }
    public void LockRegion(long libOffset, long cb, int dwLockType) { }
    public void UnlockRegion(long libOffset, long cb, int dwLockType) { }
    public void CopyTo(IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) { }

    public void Stat(out STATSTG pstatstg, int grfStatFlag)
    {
        lock (_sync)
        {
            pstatstg = new STATSTG
            {
                type = 2, // STGTY_STREAM
                grfMode = 2, // STGM_READWRITE so MFCreateMFByteStreamOnStream reports MFBYTESTREAM_IS_WRITABLE
                cbSize = _totalStreamLength
            };
        }
    }

    public void Clone(out IStream ppstm) => throw new NotSupportedException();

    public void Dispose()
    {
        MarkCompleted();
    }
}
