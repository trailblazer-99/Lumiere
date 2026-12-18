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
    private readonly Dictionary<uint, ulong> _cumulativeDecodeTimeByTrack = new();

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
            _cumulativeDecodeTimeByTrack.Clear();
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
                byte[] segBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset, _cumulativeDecodeTimeByTrack);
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
                byte[] prevBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset, _cumulativeDecodeTimeByTrack);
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
                byte[] segBytes = RewriteStandaloneFragment(_pendingFragment.ToArray(), _pendingMoofStreamOffset, _cumulativeDecodeTimeByTrack);
                EmitCompletedSegmentLocked(segBytes);
                _pendingFragment.Clear();
                _pendingHasMoof = false;
            }
        }
    }

    private const int TfhdBaseDataOffsetBytes = 8;
    private const int TfdtV1BoxBytes = 20;

    /// <summary>
    /// Converts MFCreateFMPEG4MediaSink's monolithic-offset moof headers (tfhd base-data-offset-present)
    /// into standalone CMAF/HLS fMP4 headers using default-base-is-moof (0x020000), moof-relative
    /// trun data_offset values, and monotonic version-1 tfdt boxes, so AdaptiveMediaSource and MSE
    /// decode every .m4s segment seamlessly across segment boundaries.
    /// </summary>
    private static byte[] RewriteStandaloneFragment(
        byte[] segmentBytes,
        long moofStreamOffset,
        Dictionary<uint, ulong>? cumulativeDecodeTimeByTrack = null)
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

        int moofEnd = (int)moofSize;
        MeasureMoofRewriteDelta(segmentBytes, moofEnd, out int trafsToStrip, out int trafsNeedingTfdt);
        if (trafsToStrip == 0 && trafsNeedingTfdt == 0)
        {
            if (cumulativeDecodeTimeByTrack != null)
            {
                TrackOriginalDecodeTimes(segmentBytes, moofEnd, cumulativeDecodeTimeByTrack);
            }
            return segmentBytes;
        }

        int totalSizeDelta = (trafsNeedingTfdt * TfdtV1BoxBytes) - (trafsToStrip * TfhdBaseDataOffsetBytes);
        byte[] output = new byte[segmentBytes.Length + totalSizeDelta];
        int outPos = 8; // Reserve 8 bytes for updated moof header
        int pos = 8;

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

            outPos = RewriteTrafBox(
                segmentBytes,
                pos,
                pos + (int)childSize,
                moofStreamOffset,
                totalSizeDelta,
                cumulativeDecodeTimeByTrack,
                output,
                outPos);
            pos += (int)childSize;
        }

        uint newMoofSize = (uint)outPos;
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), newMoofSize);
        Encoding.ASCII.GetBytes("moof", output.AsSpan(4, 4));

        // Copy trailing boxes (mdat etc.) cleanly right after rewritten moof
        segmentBytes.AsSpan(moofEnd).CopyTo(output.AsSpan(outPos));
        return output;
    }

    private static void MeasureMoofRewriteDelta(byte[] segmentBytes, int moofEnd, out int trafsToStrip, out int trafsNeedingTfdt)
    {
        trafsToStrip = 0;
        trafsNeedingTfdt = 0;
        int pos = 8;
        while (pos + 8 <= moofEnd)
        {
            uint childSize = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(pos, 4));
            if (childSize < 8 || pos + childSize > moofEnd) break;
            if (Encoding.ASCII.GetString(segmentBytes.AsSpan(pos + 4, 4)) == "traf")
            {
                InspectTrafHeaderState(segmentBytes, pos + 8, pos + (int)childSize, out bool hasBaseOffset, out bool hasTfhd, out bool hasTfdt, out _);
                if (hasBaseOffset) trafsToStrip++;
                if (hasTfhd && !hasTfdt) trafsNeedingTfdt++;
            }
            pos += (int)childSize;
        }
    }

    private static void InspectTrafHeaderState(
        byte[] segmentBytes,
        int tPos,
        int tEnd,
        out bool hasBaseOffset,
        out bool hasTfhd,
        out bool hasTfdt,
        out ulong existingTfdtDecodeTime)
    {
        hasBaseOffset = false;
        hasTfhd = false;
        hasTfdt = false;
        existingTfdtDecodeTime = 0;

        while (tPos + 8 <= tEnd)
        {
            uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos, 4));
            if (tcSz < 8 || tPos + tcSz > tEnd) break;
            string tcCc = Encoding.ASCII.GetString(segmentBytes.AsSpan(tPos + 4, 4));
            if (tcCc == "tfhd" && tcSz >= 16)
            {
                hasTfhd = true;
                uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos + 8, 4));
                if ((verFlags & 0x000001u) != 0 && tcSz >= 24)
                {
                    hasBaseOffset = true;
                }
            }
            else if (tcCc == "tfdt" && tcSz >= 16)
            {
                hasTfdt = true;
                byte version = segmentBytes[tPos + 8];
                existingTfdtDecodeTime = version == 1 && tcSz >= 20
                    ? BinaryPrimitives.ReadUInt64BigEndian(segmentBytes.AsSpan(tPos + 12, 8))
                    : BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos + 12, 4));
            }
            tPos += (int)tcSz;
        }
    }

    private static void TrackOriginalDecodeTimes(byte[] segmentBytes, int moofEnd, Dictionary<uint, ulong> cumulativeDecodeTimeByTrack)
    {
        int pos = 8;
        while (pos + 8 <= moofEnd)
        {
            uint childSize = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(pos, 4));
            if (childSize < 8 || pos + childSize > moofEnd) break;
            if (Encoding.ASCII.GetString(segmentBytes.AsSpan(pos + 4, 4)) == "traf")
            {
                int tPos = pos + 8;
                int tEnd = pos + (int)childSize;
                InspectTrafHeaderState(segmentBytes, tPos, tEnd, out _, out bool hasTfhd, out bool hasTfdt, out ulong existingTfdt);
                if (hasTfhd && hasTfdt)
                {
                    uint trackId = 0;
                    uint defaultDur = 0;
                    ulong trafDuration = 0;
                    while (tPos + 8 <= tEnd)
                    {
                        uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos, 4));
                        if (tcSz < 8 || tPos + tcSz > tEnd) break;
                        string tcCc = Encoding.ASCII.GetString(segmentBytes.AsSpan(tPos + 4, 4));
                        if (tcCc == "tfhd" && tcSz >= 16)
                        {
                            ReadTfhdMetadata(segmentBytes.AsSpan(tPos, (int)tcSz), out trackId, out defaultDur);
                        }
                        else if (tcCc == "trun" && tcSz >= 16)
                        {
                            trafDuration += SumTrunDurations(segmentBytes.AsSpan(tPos, (int)tcSz), defaultDur);
                        }
                        tPos += (int)tcSz;
                    }
                    if (trackId != 0)
                    {
                        cumulativeDecodeTimeByTrack[trackId] = existingTfdt + trafDuration;
                    }
                }
            }
            pos += (int)childSize;
        }
    }

    private static int RewriteTrafBox(
        byte[] segmentBytes,
        int trafStart,
        int tEnd,
        long moofStreamOffset,
        int totalSizeDelta,
        Dictionary<uint, ulong>? cumulativeDecodeTimeByTrack,
        byte[] output,
        int outPos)
    {
        int trafOutStart = outPos;
        outPos += 8; // Reserve 8 bytes for updated traf header

        InspectTrafHeaderState(segmentBytes, trafStart + 8, tEnd, out bool trafHadBaseOffset, out _, out bool trafHadTfdt, out ulong existingTfdt);

        // With default-base-is-moof, base offset becomes byte 0 of the rewritten moof,
        // and mdat has shifted by totalSizeDelta bytes.
        long baseOffsetDeltaFromMoof = totalSizeDelta;
        uint trackId = 0;
        uint defaultSampleDuration = 0;
        ulong baseDecodeTime = existingTfdt;
        ulong trafDuration = 0;

        int tPos = trafStart + 8;
        while (tPos + 8 <= tEnd)
        {
            uint tcSz = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos, 4));
            if (tcSz < 8 || tPos + tcSz > tEnd) break;
            string tcCc = Encoding.ASCII.GetString(segmentBytes.AsSpan(tPos + 4, 4));

            if (tcCc == "tfhd" && tcSz >= 16)
            {
                ReadTfhdMetadata(segmentBytes.AsSpan(tPos, (int)tcSz), out trackId, out defaultSampleDuration);
                if (!trafHadTfdt && cumulativeDecodeTimeByTrack != null)
                {
                    cumulativeDecodeTimeByTrack.TryGetValue(trackId, out baseDecodeTime);
                }

                uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(segmentBytes.AsSpan(tPos + 8, 4));
                if ((verFlags & 0x000001u) != 0 && tcSz >= 24)
                {
                    ulong absBaseOffset = BinaryPrimitives.ReadUInt64BigEndian(segmentBytes.AsSpan(tPos + 16, 8));
                    long rebasedBase = (long)absBaseOffset - moofStreamOffset;
                    baseOffsetDeltaFromMoof = rebasedBase + totalSizeDelta;

                    uint newTfhdSz = tcSz - TfhdBaseDataOffsetBytes;
                    uint newVerFlags = (verFlags & ~0x000001u) | 0x020000u; // default-base-is-moof
                    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos, 4), newTfhdSz);
                    Encoding.ASCII.GetBytes("tfhd", output.AsSpan(outPos + 4, 4));
                    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos + 8, 4), newVerFlags);
                    segmentBytes.AsSpan(tPos + 12, 4).CopyTo(output.AsSpan(outPos + 12, 4));
                    int tailLen = (int)tcSz - 24;
                    if (tailLen > 0)
                    {
                        segmentBytes.AsSpan(tPos + 24, tailLen).CopyTo(output.AsSpan(outPos + 16, tailLen));
                    }
                    outPos += (int)newTfhdSz;
                }
                else
                {
                    segmentBytes.AsSpan(tPos, (int)tcSz).CopyTo(output.AsSpan(outPos));
                    outPos += (int)tcSz;
                }

                if (!trafHadTfdt)
                {
                    WriteTfdtV1Box(output.AsSpan(outPos, TfdtV1BoxBytes), baseDecodeTime);
                    outPos += TfdtV1BoxBytes;
                }

                tPos += (int)tcSz;
                continue;
            }

            if (tcCc == "trun" && tcSz >= 16)
            {
                ReadOnlySpan<byte> srcTrun = segmentBytes.AsSpan(tPos, (int)tcSz);
                trafDuration += SumTrunDurations(srcTrun, defaultSampleDuration);
                srcTrun.CopyTo(output.AsSpan(outPos));

                if (tcSz >= 20 && (trafHadBaseOffset || baseOffsetDeltaFromMoof != 0))
                {
                    uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(outPos + 8, 4));
                    if ((verFlags & 0x000001u) != 0) // data-offset-present
                    {
                        int oldDataOff = (int)BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(outPos + 16, 4));
                        int newDataOff = checked((int)(baseOffsetDeltaFromMoof + oldDataOff));
                        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(outPos + 16, 4), (uint)newDataOff);
                    }
                }

                outPos += (int)tcSz;
                tPos += (int)tcSz;
                continue;
            }

            segmentBytes.AsSpan(tPos, (int)tcSz).CopyTo(output.AsSpan(outPos));
            outPos += (int)tcSz;
            tPos += (int)tcSz;
        }

        if (trackId != 0 && cumulativeDecodeTimeByTrack != null)
        {
            cumulativeDecodeTimeByTrack[trackId] = baseDecodeTime + trafDuration;
        }

        uint newTrafSize = (uint)(outPos - trafOutStart);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(trafOutStart, 4), newTrafSize);
        Encoding.ASCII.GetBytes("traf", output.AsSpan(trafOutStart + 4, 4));
        return outPos;
    }

    private static void ReadTfhdMetadata(ReadOnlySpan<byte> tfhdBox, out uint trackId, out uint defaultSampleDuration)
    {
        uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(tfhdBox.Slice(8, 4));
        trackId = BinaryPrimitives.ReadUInt32BigEndian(tfhdBox.Slice(12, 4));
        defaultSampleDuration = 0;

        int cursor = 16;
        if ((verFlags & 0x000001u) != 0) cursor += 8; // base_data_offset
        if ((verFlags & 0x000002u) != 0) cursor += 4; // sample_description_index
        if ((verFlags & 0x000008u) != 0 && cursor + 4 <= tfhdBox.Length)
        {
            defaultSampleDuration = BinaryPrimitives.ReadUInt32BigEndian(tfhdBox.Slice(cursor, 4));
        }
    }

    private static ulong SumTrunDurations(ReadOnlySpan<byte> trunBox, uint defaultSampleDuration)
    {
        uint verFlags = BinaryPrimitives.ReadUInt32BigEndian(trunBox.Slice(8, 4));
        uint sampleCount = BinaryPrimitives.ReadUInt32BigEndian(trunBox.Slice(12, 4));
        if (sampleCount == 0) return 0;

        if ((verFlags & 0x000100u) == 0)
        {
            return (ulong)sampleCount * defaultSampleDuration;
        }

        int cursor = 16;
        if ((verFlags & 0x000001u) != 0) cursor += 4; // data_offset
        if ((verFlags & 0x000004u) != 0) cursor += 4; // first_sample_flags

        int entryStride =
            ((verFlags & 0x000100u) != 0 ? 4 : 0) +
            ((verFlags & 0x000200u) != 0 ? 4 : 0) +
            ((verFlags & 0x000400u) != 0 ? 4 : 0) +
            ((verFlags & 0x000800u) != 0 ? 4 : 0);
        if (entryStride < 4) return 0;

        ulong total = 0;
        for (uint i = 0; i < sampleCount && cursor + 4 <= trunBox.Length; i++)
        {
            total += BinaryPrimitives.ReadUInt32BigEndian(trunBox.Slice(cursor, 4));
            cursor += entryStride;
        }
        return total;
    }

    private static void WriteTfdtV1Box(Span<byte> dst, ulong baseMediaDecodeTime)
    {
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(0, 4), (uint)TfdtV1BoxBytes);
        Encoding.ASCII.GetBytes("tfdt", dst.Slice(4, 4));
        BinaryPrimitives.WriteUInt32BigEndian(dst.Slice(8, 4), 0x01000000u); // version 1, flags 0
        BinaryPrimitives.WriteUInt64BigEndian(dst.Slice(12, 8), baseMediaDecodeTime);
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
