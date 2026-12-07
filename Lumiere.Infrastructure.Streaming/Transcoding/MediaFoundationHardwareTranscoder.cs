using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;
using static Lumiere.Infrastructure.Streaming.Transcoding.MediaFoundationInterop;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// 100% Native Windows Media Foundation Hardware MFT transcoder (NVENC / AMD AMF / Intel QSV / ARM64 MF).
/// Outputs fragmented MP4 (init.mp4 + 2s .m4s segments) via MFCreateFMPEG4MediaSink with zero external binaries.
/// </summary>
public sealed class MediaFoundationHardwareTranscoder : IHardwareTranscoder
{
    private HardwareEncoderCapabilities? _cachedCaps;

    public Task<HardwareEncoderCapabilities> ProbeCapabilitiesAsync(CancellationToken ct)
    {
        if (_cachedCaps != null)
        {
            return Task.FromResult(_cachedCaps);
        }

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows())
            {
                _cachedCaps = new HardwareEncoderCapabilities(false, "Unsupported OS", false, false, Array.Empty<string>());
                return _cachedCaps;
            }

            try
            {
                MFStartup(MF_VERSION, MFSTARTUP_LITE);
                var h264Names = EnumerateHardwareEncoders(MFVideoFormat_H264);
                var hevcNames = EnumerateHardwareEncoders(MFVideoFormat_HEVC);

                var allNames = h264Names.Concat(hevcNames).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                bool hasHw = allNames.Count > 0;
                string preferred = h264Names.FirstOrDefault() ?? hevcNames.FirstOrDefault() ?? "Microsoft H.264 MFT (Software Fallback)";

                _cachedCaps = new HardwareEncoderCapabilities(
                    HasHardwareEncoder: hasHw,
                    PreferredEncoderName: preferred,
                    SupportsHevcEncode: hevcNames.Count > 0,
                    SupportsH264Encode: true,
                    DetectedAdapters: allNames);

                return _cachedCaps;
            }
            catch
            {
                _cachedCaps = new HardwareEncoderCapabilities(false, "Microsoft H.264 MFT", false, true, Array.Empty<string>());
                return _cachedCaps;
            }
        }, ct);
    }

    public async Task<ITranscodeSession> OpenSessionAsync(TranscodeRequest request, CancellationToken ct)
    {
        var caps = await ProbeCapabilitiesAsync(ct).ConfigureAwait(false);
        var session = new MediaFoundationTranscodeSession(request, caps.PreferredEncoderName);
        await session.StartAsync(ct).ConfigureAwait(false);
        return session;
    }

    private static unsafe List<string> EnumerateHardwareEncoders(Guid videoSubtype)
    {
        var results = new List<string>();
        var outputInfo = new MFT_REGISTER_TYPE_INFO
        {
            guidMajorType = MFMediaType_Video,
            guidSubtype = videoSubtype
        };

        IntPtr* ppActivate = null;
        uint count = 0;
        int hr = MFTEnumEx(
            MFT_CATEGORY_VIDEO_ENCODER,
            MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
            null,
            &outputInfo,
            out ppActivate,
            out count);

        if (hr < 0 || ppActivate == null)
        {
            return results;
        }

        try
        {
            for (uint i = 0; i < count; i++)
            {
                IntPtr activate = ppActivate[i];
                if (activate == IntPtr.Zero) continue;

                try
                {
                    string? name = AttrGetAllocatedString(activate, in MFT_FRIENDLY_NAME_Attribute);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        results.Add(name.Trim());
                    }
                }
                finally
                {
                    Marshal.Release(activate);
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem((IntPtr)ppActivate);
        }

        return results;
    }
}

internal sealed class MediaFoundationTranscodeSession : ITranscodeSession
{
    private readonly TranscodeRequest _request;
    private readonly SegmentedFmp4BoxSinkStream _boxSink = new();
    private readonly CancellationTokenSource _pumpCts = new();
    private Task? _pumpTask;
    private string? _compatibilityWarning;
    private bool _disposed;

    public MediaFoundationTranscodeSession(TranscodeRequest request, string encoderName)
    {
        _request = request;
        EncoderName = request.VideoCopyOnly ? "MF Video Copy + AAC MFT" : encoderName;
    }

    public Guid SessionId => _request.SessionId;
    public string EncoderName { get; }
    public double SegmentDurationSeconds => _request.SegmentDurationSeconds;
    public string? CompatibilityWarning => _compatibilityWarning;

    public Task StartAsync(CancellationToken ct)
    {
        _pumpTask = Task.Factory.StartNew(
            RunTranscodeLoop,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        return Task.CompletedTask;
    }

    public async Task<ReadOnlyMemory<byte>> GetInitializationSegmentAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _pumpCts.Token);
        return await _boxSink.WaitForInitializationSegmentAsync(linked.Token).ConfigureAwait(false);
    }

    public async Task<ReadOnlyMemory<byte>> GetMediaSegmentAsync(int sequenceNumber, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _pumpCts.Token);
        return await _boxSink.WaitForSegmentAsync(sequenceNumber, linked.Token).ConfigureAwait(false);
    }

    private void RunTranscodeLoop()
    {
        if (!OperatingSystem.IsWindows())
        {
            _compatibilityWarning = "Windows Media Foundation transcoding requires Windows.";
            _boxSink.MarkCompleted();
            return;
        }

        RunTranscodeLoopWindows();
    }

    [SupportedOSPlatform("windows")]
    private unsafe void RunTranscodeLoopWindows()
    {
        IntPtr d3dDevice = IntPtr.Zero;
        IntPtr d3dCtx = IntPtr.Zero;
        IntPtr dxgiManager = IntPtr.Zero;
        IntPtr readerAttrs = IntPtr.Zero;
        IntPtr sourceReader = IntPtr.Zero;
        IntPtr iStreamPtr = IntPtr.Zero;
        IntPtr mfByteStream = IntPtr.Zero;
        IntPtr videoOutType = IntPtr.Zero;
        IntPtr audioOutType = IntPtr.Zero;
        IntPtr mediaSink = IntPtr.Zero;
        IntPtr sinkAttrs = IntPtr.Zero;
        IntPtr sinkWriter = IntPtr.Zero;

        try
        {
            MFStartup(MF_VERSION, MFSTARTUP_LITE);

            // 1. Setup DXGI device manager so hardware decode + GPU resize + hardware encode stay in VRAM.
            uint resetToken = 0;
            if (D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x820 /* VIDEO_SUPPORT | BGRA_SUPPORT */, IntPtr.Zero, 0, 7, out d3dDevice, out _, out d3dCtx) >= 0 &&
                d3dDevice != IntPtr.Zero)
            {
                if (Marshal.QueryInterface(d3dDevice, in IID_ID3D10Multithread, out IntPtr mtPtr) >= 0 && mtPtr != IntPtr.Zero)
                {
                    IntPtr* mtVtbl = *(IntPtr**)mtPtr;
                    var setMt = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)mtVtbl[3];
                    setMt(mtPtr, 1);
                    Marshal.Release(mtPtr);
                }

                if (MFCreateDXGIDeviceManager(out resetToken, out dxgiManager) >= 0 && dxgiManager != IntPtr.Zero)
                {
                    DxgiManagerResetDevice(dxgiManager, d3dDevice, resetToken);
                }
            }

            // 2. Open SourceReader on host local media file.
            ThrowIfFailed(MFCreateAttributes(out readerAttrs, 4), "MFCreateAttributes(reader)");
            AttrSetUINT32(readerAttrs, in MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            if (!_request.VideoCopyOnly)
            {
                AttrSetUINT32(readerAttrs, in MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);
            }
            if (dxgiManager != IntPtr.Zero)
            {
                AttrSetUnknown(readerAttrs, in MF_SOURCE_READER_D3D_MANAGER, dxgiManager);
            }

            int openHr = MFCreateSourceReaderFromURL(_request.SourceCanonicalPath, readerAttrs, out sourceReader);
            if (openHr < 0 || sourceReader == IntPtr.Zero)
            {
                _compatibilityWarning = $"Windows Media Foundation could not demux this source container (0x{openHr:X8}). Try Full Direct Stream instead.";
                return;
            }

            // 3. Detect exact native 0-based stream indices so mixed Audio-first containers route cleanly,
            // then configure video & audio input types on SourceReader.
            FindPrimaryNativeStreamIndices(sourceReader, out uint videoNativeStreamIdx, out uint audioNativeStreamIdx);
            bool hasVideo = TryConfigureReaderVideo(sourceReader, _request.TargetProfile, _request.VideoCopyOnly, out uint srcW, out uint srcH, out ulong frameRatePacked, out Guid videoInSubtype, out IntPtr sourceVideoType);
            bool hasAudio = TryConfigureReaderAudio(sourceReader, out uint audioRate, out uint audioChannels);

            if (!hasVideo && !hasAudio)
            {
                _compatibilityWarning = "No decodable video or audio tracks found by Windows Media Foundation.";
                return;
            }

            if (_request.StartPositionSeconds > 0.25)
            {
                SourceReaderSetCurrentPosition(sourceReader, (long)(_request.StartPositionSeconds * 10_000_000.0));
            }

            // 4. Create fragmented MP4 sink wrapping our managed ISO-BMFF splitter stream.
            IntPtr unkStream = Marshal.GetIUnknownForObject(_boxSink);
            try
            {
                ThrowIfFailed(Marshal.QueryInterface(unkStream, in IID_IStream, out iStreamPtr), "QI IStream");
            }
            finally
            {
                Marshal.Release(unkStream);
            }

            ThrowIfFailed(MFCreateMFByteStreamOnStream(iStreamPtr, out mfByteStream), "MFCreateMFByteStreamOnStream");

            if (hasVideo)
            {
                videoOutType = BuildTargetVideoType(_request.TargetProfile, srcW, srcH, frameRatePacked, _request.VideoCopyOnly, videoInSubtype, sourceVideoType);
            }
            if (hasAudio)
            {
                audioOutType = BuildTargetAudioType(_request.TargetProfile, audioRate, audioChannels);
            }

            ThrowIfFailed(MFCreateFMPEG4MediaSink(mfByteStream, videoOutType, audioOutType, out mediaSink), "MFCreateFMPEG4MediaSink");
            AttrSetUINT32(mediaSink, in MF_MPEG4SINK_MOOV_BEFORE_MDAT, 1);
            AttrSetUINT64(mediaSink, in MF_MPEG4SINK_MIN_FRAGMENT_DURATION, (ulong)(_request.SegmentDurationSeconds * 10_000_000.0));

            ThrowIfFailed(MFCreateAttributes(out sinkAttrs, 3), "MFCreateAttributes(sink)");
            AttrSetUINT32(sinkAttrs, in MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            AttrSetUINT32(sinkAttrs, in MF_SINK_WRITER_DISABLE_THROTTLING, 1);
            if (dxgiManager != IntPtr.Zero)
            {
                AttrSetUnknown(sinkAttrs, in MF_SINK_WRITER_D3D_MANAGER, dxgiManager);
            }

            ThrowIfFailed(MFCreateSinkWriterFromMediaSink(mediaSink, sinkAttrs, out sinkWriter), "MFCreateSinkWriterFromMediaSink");

            uint sinkVideoIdx = 0;
            uint sinkAudioIdx = hasVideo ? 1u : 0u;
            uint nextStream = 0;

            if (hasVideo)
            {
                sinkVideoIdx = nextStream++;
                IntPtr vidIn = IntPtr.Zero;
                try
                {
                    if (_request.VideoCopyOnly)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkVideoIdx, videoOutType), "SinkWriterSetInputMediaType(video-copy)");
                    }
                    else if (SourceReaderGetCurrentMediaType(sourceReader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, out vidIn) >= 0)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkVideoIdx, vidIn), "SinkWriterSetInputMediaType(video)");
                    }
                }
                finally
                {
                    SafeRelease(ref vidIn);
                }
            }

            if (hasAudio)
            {
                sinkAudioIdx = nextStream++;
                IntPtr audIn = IntPtr.Zero;
                try
                {
                    if (SourceReaderGetCurrentMediaType(sourceReader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, out audIn) >= 0)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkAudioIdx, audIn), "SinkWriterSetInputMediaType(audio)");
                    }
                }
                finally
                {
                    SafeRelease(ref audIn);
                }
            }

            ThrowIfFailed(SinkWriterBeginWriting(sinkWriter), "SinkWriter.BeginWriting");

            long baseTimestamp = -1;
            while (!_pumpCts.IsCancellationRequested)
            {
                _boxSink.WaitForConsumerBudget(_pumpCts.Token);
                if (_pumpCts.IsCancellationRequested)
                {
                    break;
                }

                uint streamMask = hasVideo && hasAudio ? 0xFFFFFFFEu : (hasVideo ? MF_SOURCE_READER_FIRST_VIDEO_STREAM : MF_SOURCE_READER_FIRST_AUDIO_STREAM);
                int readHr = SourceReaderReadSample(sourceReader, streamMask, 0, out uint actualIdx, out uint flags, out long ts, out IntPtr sample);
                if (readHr < 0 || (flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    SafeRelease(ref sample);
                    break;
                }

                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    SafeRelease(ref sample);
                    break;
                }

                if (sample == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    if (baseTimestamp < 0 && ts >= 0)
                    {
                        baseTimestamp = ts;
                    }

                    if (baseTimestamp > 0 && ts >= baseTimestamp)
                    {
                        SampleSetTime(sample, ts - baseTimestamp);
                    }

                    uint targetSinkStream = hasVideo && (!hasAudio || actualIdx == videoNativeStreamIdx)
                        ? sinkVideoIdx
                        : sinkAudioIdx;
                    SinkWriterWriteSample(sinkWriter, targetSinkStream, sample);
                }
                finally
                {
                    SafeRelease(ref sample);
                }
            }

            if (!_pumpCts.IsCancellationRequested)
            {
                SinkWriterFinalize(sinkWriter);
            }
        }
        catch (Exception ex)
        {
            _compatibilityWarning ??= $"Windows Media Foundation encode stopped: {ex.Message}";
        }
        finally
        {
            _boxSink.MarkCompleted();
            SafeRelease(ref sinkWriter);
            SafeRelease(ref sinkAttrs);
            SafeRelease(ref mediaSink);
            SafeRelease(ref audioOutType);
            SafeRelease(ref videoOutType);
            SafeRelease(ref mfByteStream);
            SafeRelease(ref iStreamPtr);
            SafeRelease(ref sourceReader);
            SafeRelease(ref readerAttrs);
            SafeRelease(ref dxgiManager);
            SafeRelease(ref d3dCtx);
            SafeRelease(ref d3dDevice);
        }
    }

    private static void FindPrimaryNativeStreamIndices(IntPtr reader, out uint videoStreamIdx, out uint audioStreamIdx)
    {
        videoStreamIdx = 0;
        audioStreamIdx = 1;
        bool foundVideo = false;
        bool foundAudio = false;

        for (uint s = 0; s < 16 && !(foundVideo && foundAudio); s++)
        {
            if (SourceReaderGetCurrentMediaType(reader, s, out IntPtr mediaType) < 0 || mediaType == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                if (AttrGetGUID(mediaType, in MF_MT_MAJOR_TYPE, out Guid major) >= 0)
                {
                    if (!foundVideo && major == MFMediaType_Video)
                    {
                        videoStreamIdx = s;
                        foundVideo = true;
                    }
                    else if (!foundAudio && major == MFMediaType_Audio)
                    {
                        audioStreamIdx = s;
                        foundAudio = true;
                    }
                }
            }
            finally
            {
                SafeRelease(ref mediaType);
            }
        }
    }

    private static bool TryConfigureReaderVideo(
        IntPtr reader,
        Domain.Streaming.Models.AbrProfile profile,
        bool videoCopyOnly,
        out uint width,
        out uint height,
        out ulong frameRatePacked,
        out Guid subtype,
        out IntPtr currentType)
    {
        width = (uint)profile.MaxWidth;
        height = (uint)profile.MaxHeight;
        frameRatePacked = PackSizeOrRate(30000, 1001);
        subtype = MFVideoFormat_H264;
        currentType = IntPtr.Zero;

        if (SourceReaderGetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, out var nativeType) < 0 || nativeType == IntPtr.Zero)
        {
            SourceReaderSetStreamSelection(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, false);
            return false;
        }

        try
        {
            uint srcW = 1920;
            uint srcH = 1080;
            if (AttrGetUINT64(nativeType, in MF_MT_FRAME_SIZE, out ulong sizePacked) >= 0)
            {
                srcW = (uint)(sizePacked >> 32);
                srcH = (uint)(sizePacked & 0xFFFFFFFF);
            }
            if (AttrGetUINT64(nativeType, in MF_MT_FRAME_RATE, out ulong fps) >= 0 && fps != 0)
            {
                frameRatePacked = fps;
            }
            AttrGetGUID(nativeType, in MF_MT_SUBTYPE, out subtype);

            if (videoCopyOnly)
            {
                width = srcW;
                height = srcH;
                currentType = nativeType;
                nativeType = IntPtr.Zero;
                return true;
            }

            // Decode to native-size NV12 on SourceReader (hardware-safe) and scale cleanly in SinkWriter output type.
            if (MFCreateMediaType(out IntPtr decodedType) >= 0)
            {
                try
                {
                    AttrSetGUID(decodedType, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
                    AttrSetGUID(decodedType, in MF_MT_SUBTYPE, in MFVideoFormat_NV12);
                    SourceReaderSetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, decodedType);
                }
                finally
                {
                    SafeRelease(ref decodedType);
                }
            }

            ComputeScaledDimensions(srcW, srcH, (uint)profile.MaxWidth, (uint)profile.MaxHeight, out uint outW, out uint outH);
            width = outW;
            height = outH;
            return true;
        }
        finally
        {
            SafeRelease(ref nativeType);
        }
    }

    private static bool TryConfigureReaderAudio(IntPtr reader, out uint sampleRate, out uint channels)
    {
        sampleRate = 48000;
        channels = 2;

        if (SourceReaderGetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, out var nativeAudio) < 0 || nativeAudio == IntPtr.Zero)
        {
            SourceReaderSetStreamSelection(reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, false);
            return false;
        }

        try
        {
            if (AttrGetUINT32(nativeAudio, in MF_MT_AUDIO_SAMPLES_PER_SECOND, out uint sr) >= 0 && sr > 0)
            {
                sampleRate = sr;
            }
            if (AttrGetUINT32(nativeAudio, in MF_MT_AUDIO_NUM_CHANNELS, out uint ch) >= 0 && ch > 0)
            {
                channels = Math.Min(ch, 2u); // Normalize stereo AAC for universal Wi-Fi compatibility
            }

            if (MFCreateMediaType(out IntPtr pcmType) >= 0)
            {
                try
                {
                    AttrSetGUID(pcmType, in MF_MT_MAJOR_TYPE, in MFMediaType_Audio);
                    AttrSetGUID(pcmType, in MF_MT_SUBTYPE, in MFAudioFormat_PCM);
                    AttrSetUINT32(pcmType, in MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate);
                    AttrSetUINT32(pcmType, in MF_MT_AUDIO_NUM_CHANNELS, channels);
                    SourceReaderSetCurrentMediaType(reader, MF_SOURCE_READER_FIRST_AUDIO_STREAM, pcmType);
                }
                finally
                {
                    SafeRelease(ref pcmType);
                }
            }

            return true;
        }
        finally
        {
            SafeRelease(ref nativeAudio);
        }
    }

    private static IntPtr BuildTargetVideoType(
        Domain.Streaming.Models.AbrProfile profile,
        uint width,
        uint height,
        ulong frameRatePacked,
        bool videoCopyOnly,
        Guid sourceSubtype,
        IntPtr sourceVideoType)
    {
        if (videoCopyOnly && sourceVideoType != IntPtr.Zero)
        {
            return sourceVideoType;
        }

        ThrowIfFailed(MFCreateMediaType(out IntPtr type), "MFCreateMediaType(video)");
        AttrSetGUID(type, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
        AttrSetGUID(type, in MF_MT_SUBTYPE, in MFVideoFormat_H264);
        AttrSetUINT32(type, in MF_MT_AVG_BITRATE, (uint)profile.TargetVideoBps);
        AttrSetUINT32(type, in MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        AttrSetUINT64(type, in MF_MT_FRAME_SIZE, PackSizeOrRate(width, height));
        AttrSetUINT64(type, in MF_MT_FRAME_RATE, frameRatePacked);
        AttrSetUINT32(type, in MF_MT_MAX_KEYFRAME_SPACING, 60);
        return type;
    }

    private static IntPtr BuildTargetAudioType(Domain.Streaming.Models.AbrProfile profile, uint sampleRate, uint channels)
    {
        ThrowIfFailed(MFCreateMediaType(out IntPtr type), "MFCreateMediaType(audio)");
        AttrSetGUID(type, in MF_MT_MAJOR_TYPE, in MFMediaType_Audio);
        AttrSetGUID(type, in MF_MT_SUBTYPE, in MFAudioFormat_AAC);
        AttrSetUINT32(type, in MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate);
        AttrSetUINT32(type, in MF_MT_AUDIO_NUM_CHANNELS, channels);
        AttrSetUINT32(type, in MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (uint)(profile.TargetAudioBps / 8));
        return type;
    }

    private static void ComputeScaledDimensions(uint srcW, uint srcH, uint maxW, uint maxH, out uint outW, out uint outH)
    {
        if (srcW == 0 || srcH == 0)
        {
            outW = maxW;
            outH = maxH;
            return;
        }

        double scale = Math.Min(1.0, Math.Min((double)maxW / srcW, (double)maxH / srcH));
        outW = Math.Max(2u, ((uint)(srcW * scale)) & ~1u);
        outH = Math.Max(2u, ((uint)(srcH * scale)) & ~1u);
    }

    private static void ThrowIfFailed(int hr, string call)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pumpCts.Cancel(); } catch { }
        if (_pumpTask != null)
        {
            try { await _pumpTask.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
        }
        _boxSink.Dispose();
        _pumpCts.Dispose();
    }
}
