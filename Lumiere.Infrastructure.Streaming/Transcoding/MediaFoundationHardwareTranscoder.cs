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
    private string? _preferredHevcEncoderName;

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
                _preferredHevcEncoderName = hevcNames.FirstOrDefault();
                string preferred = h264Names.FirstOrDefault() ?? _preferredHevcEncoderName ?? "Microsoft H.264 MFT (Software Fallback)";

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
        var session = new MediaFoundationTranscodeSession(
            request,
            caps.PreferredEncoderName,
            caps.SupportsHevcEncode,
            _preferredHevcEncoderName);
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
    private readonly string _hardwareEncoderName;
    private readonly bool _supportsHevcEncode;
    private readonly string? _hevcEncoderName;
    private volatile string _activeEncoderName;
    private volatile bool _outputIsHdr;
    private bool _attemptedSurroundAudio;
    private bool _attemptedHdr10Encode;
    private Task? _pumpTask;
    private string? _compatibilityWarning;
    private string _diagnosticStage = "Init";
    private string _diagnosticLog = string.Empty;
    private int _samplesWritten;
    private uint _lastActualStream;
    private uint _lastTargetSinkStream;
    private long _lastSampleTimestamp;
    private bool _disposed;

    public override string ToString() => $"stage={_diagnosticStage}(act={_lastActualStream}->sink={_lastTargetSinkStream},ts={_lastSampleTimestamp}),samples={_samplesWritten},log=[{_diagnosticLog}],warn='{_compatibilityWarning}',sink=[{_boxSink.GetDiagnostics()}]";

    public MediaFoundationTranscodeSession(
        TranscodeRequest request,
        string encoderName,
        bool supportsHevcEncode = false,
        string? hevcEncoderName = null)
    {
        _request = request;
        _hardwareEncoderName = encoderName;
        _supportsHevcEncode = supportsHevcEncode;
        _hevcEncoderName = hevcEncoderName;
        _activeEncoderName = request.VideoCopyOnly ? "MF Video Copy + AAC MFT" : encoderName;
    }

    public Guid SessionId => _request.SessionId;
    public string EncoderName => _activeEncoderName;
    public double SegmentDurationSeconds => _request.SegmentDurationSeconds;
    public string? CompatibilityWarning => _compatibilityWarning;
    public bool OutputIsHdr => _outputIsHdr;
    public string? DiagnosticDetails => string.IsNullOrEmpty(_diagnosticLog) ? null : _diagnosticLog;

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

        try
        {
            bool allowSurround = _request.VideoCopyOnly || _request.TargetProfile.TargetAudioBps >= 256_000;
            // Enable true 10-bit HEVC Main10 HDR10/HLG transcoding from 1080p High onwards when viewer permits HDR
            // and a direct hardware Main10 backend (NVENC v13+ -> hvc1 fMP4) is available. Always falls back cleanly
            // to tone-mapped H.264 BT.709 SDR with zero exceptions on SDR sources, < 1080p High, or unsupported GPUs.
            bool wantHdr10 = !(_request.VideoCopyOnly) &&
                             _request.AllowHdr10Output &&
                             _request.TargetProfile.MaxHeight >= 1080 &&
                             _request.TargetProfile.TargetAudioBps >= 256_000 &&
                             NvEncHevcMain10Encoder.IsAvailable();

            if (_request.VideoCopyOnly)
            {
                if (RunTranscodeLoopWindows(videoCopyOnly: true, allowSurroundAudio: allowSurround, allowHdr10Output: false) || _pumpCts.IsCancellationRequested)
                {
                    return;
                }

                // Hybrid compressed MKV video copy failed before producing video; reset any partial header bytes and fall back to GPU transcode.
                _compatibilityWarning = null;
                _activeEncoderName = _hardwareEncoderName;
                _outputIsHdr = false;
                _boxSink.ResetBeforeRetry();
                RunTranscodeWithFallbacks(allowSurround, allowHdr10: false);
            }
            else
            {
                _activeEncoderName = _hardwareEncoderName;
                _outputIsHdr = false;
                RunTranscodeWithFallbacks(allowSurround, allowHdr10: wantHdr10);
            }
        }
        finally
        {
            _boxSink.MarkCompleted();
        }
    }

    [SupportedOSPlatform("windows")]
    private void RunTranscodeWithFallbacks(bool allowSurround, bool allowHdr10)
    {
        if (allowHdr10)
        {
            _attemptedHdr10Encode = true;
            if (RunNvEncHdr10LoopWindows(allowSurroundAudio: allowSurround) || _pumpCts.IsCancellationRequested)
            {
                return;
            }

            if (_samplesWritten == 0)
            {
                _compatibilityWarning = null;
                _activeEncoderName = _hardwareEncoderName;
                _outputIsHdr = false;
                _boxSink.ResetBeforeRetry();
            }
            else
            {
                return;
            }
        }

        if (RunTranscodeLoopWindows(videoCopyOnly: false, allowSurroundAudio: allowSurround, allowHdr10Output: false) ||
            _pumpCts.IsCancellationRequested)
        {
            return;
        }

        if (_attemptedSurroundAudio && _samplesWritten == 0)
        {
            _compatibilityWarning = null;
            _activeEncoderName = _hardwareEncoderName;
            _outputIsHdr = false;
            _boxSink.ResetBeforeRetry();
            RunTranscodeLoopWindows(videoCopyOnly: false, allowSurroundAudio: false, allowHdr10Output: false);
        }
    }

    [SupportedOSPlatform("windows")]
    private unsafe bool RunNvEncHdr10LoopWindows(bool allowSurroundAudio)
    {
        NvEncHevcMain10Encoder? nvEnc = null;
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
        var preSinkAudioSamples = new List<(IntPtr Sample, long Ts)>();
        bool wroteAnySample = false;
        int videoSamplesWritten = 0;

        try
        {
            MFStartup(MF_VERSION, MFSTARTUP_LITE);

            // 1. Lightweight source probe (check HDR colorimetry, dimensions, fps before touching the dGPU).
            uint srcW = 1920, srcH = 1080;
            ulong frameRatePacked = PackSizeOrRate(24000, 1001);
            bool sourceIsHdr = false;
            bool isHlg = false;
            {
                ThrowIfFailed(MFCreateAttributes(out IntPtr probeAttrs, 2), "MFCreateAttributes(hdr-probe)");
                try
                {
                    AttrSetUINT32(probeAttrs, in MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
                    if (MFCreateSourceReaderFromURL(_request.SourceCanonicalPath, probeAttrs, out IntPtr probeReader) < 0 || probeReader == IntPtr.Zero)
                    {
                        _diagnosticLog += "NVENC_SKIP(probe_open_failed);";
                        return false;
                    }
                    try
                    {
                        for (uint s = 0; s < 16; s++)
                        {
                            if (SourceReaderGetCurrentMediaType(probeReader, s, out IntPtr nat) < 0 || nat == IntPtr.Zero) continue;
                            try
                            {
                                if (AttrGetGUID(nat, in MF_MT_MAJOR_TYPE, out Guid major) >= 0 && major == MFMediaType_Video)
                                {
                                    if (AttrGetUINT64(nat, in MF_MT_FRAME_SIZE, out ulong sz) >= 0)
                                    {
                                        srcW = (uint)(sz >> 32);
                                        srcH = (uint)(sz & 0xFFFFFFFF);
                                    }
                                    if (AttrGetUINT64(nat, in MF_MT_FRAME_RATE, out ulong fr) >= 0 && fr != 0)
                                    {
                                        frameRatePacked = fr;
                                    }
                                    bool hasHdrPrim = AttrGetUINT32(nat, in MF_MT_VIDEO_PRIMARIES, out uint natPrim) >= 0 && natPrim == MFVideoPrimaries_BT2020;
                                    bool hasPq = AttrGetUINT32(nat, in MF_MT_TRANSFER_FUNCTION, out uint natTf) >= 0 && natTf == MFVideoTransFunc_2084;
                                    bool hasHlg = natTf == MFVideoTransFunc_HLG;
                                    sourceIsHdr = hasHdrPrim || hasPq || hasHlg;
                                    isHlg = hasHlg && !hasPq;
                                    break;
                                }
                            }
                            finally
                            {
                                SafeRelease(ref nat);
                            }
                        }
                    }
                    finally
                    {
                        SafeRelease(ref probeReader);
                    }
                }
                finally
                {
                    SafeRelease(ref probeAttrs);
                }
            }

            if (!sourceIsHdr)
            {
                _diagnosticLog += "NVENC_SKIP(source_sdr);";
                return false;
            }

            ComputeScaledDimensions(srcW, srcH, (uint)_request.TargetProfile.MaxWidth, (uint)_request.TargetProfile.MaxHeight, out uint outW, out uint outH);
            uint fpsNum = (uint)(frameRatePacked >> 32);
            uint fpsDen = (uint)(frameRatePacked & 0xFFFFFFFF);
            if (fpsNum == 0 || fpsDen == 0) { fpsNum = 24000; fpsDen = 1001; }
            uint gopFrames = Math.Max(15u, (uint)Math.Round(((double)fpsNum / fpsDen) * _request.SegmentDurationSeconds));

            // 2. Open direct NVENC HEVC Main10 session on the NVIDIA DXGI adapter.
            if (!NvEncHevcMain10Encoder.TryCreate(
                    outW, outH, fpsNum, fpsDen,
                    (uint)_request.TargetProfile.TargetVideoBps,
                    gopFrames,
                    isHlg,
                    out nvEnc,
                    out string nvErr) || nvEnc == null)
            {
                _diagnosticLog += $"NVENC_SKIP({nvErr});";
                return false;
            }

            if (MFCreateDXGIDeviceManager(out uint resetToken, out dxgiManager) < 0 || dxgiManager == IntPtr.Zero)
            {
                _diagnosticLog += "NVENC_SKIP(dxgi_mgr_failed);";
                return false;
            }
            ThrowIfFailed(DxgiManagerResetDevice(dxgiManager, nvEnc.D3dDevice, resetToken), "DxgiManagerResetDevice(NV)");

            // 3. Open SourceReader bound to the NVIDIA D3D11 device outputting 10-bit P010 BT.2020 PQ/HLG.
            ThrowIfFailed(MFCreateAttributes(out readerAttrs, 4), "MFCreateAttributes(nv-reader)");
            AttrSetUINT32(readerAttrs, in MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            AttrSetUnknown(readerAttrs, in MF_SOURCE_READER_D3D_MANAGER, dxgiManager);
            AttrSetUINT32(readerAttrs, in MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1);
            if (MFCreateSourceReaderFromURL(_request.SourceCanonicalPath, readerAttrs, out sourceReader) < 0 || sourceReader == IntPtr.Zero)
            {
                _diagnosticLog += "NVENC_SKIP(reader_open_failed);";
                return false;
            }

            SourceReaderSetStreamSelection(sourceReader, MF_SOURCE_READER_ALL_STREAMS, false);

            uint videoNativeStreamIdx = 0;
            bool hasVideo = false;
            for (uint s = 0; s < 16; s++)
            {
                if (SourceReaderGetCurrentMediaType(sourceReader, s, out IntPtr nat) < 0 || nat == IntPtr.Zero) continue;
                try
                {
                    if (AttrGetGUID(nat, in MF_MT_MAJOR_TYPE, out Guid major) >= 0 && major == MFMediaType_Video)
                    {
                        videoNativeStreamIdx = s;
                        hasVideo = true;
                        break;
                    }
                }
                finally
                {
                    SafeRelease(ref nat);
                }
            }

            if (!hasVideo)
            {
                return false;
            }

            SourceReaderSetStreamSelection(sourceReader, videoNativeStreamIdx, true);
            if (!TrySetDecodedVideoFormat(sourceReader, videoNativeStreamIdx, in MFVideoFormat_P010, applyHdr10: true, includeChromaSiting: true, isHlg: isHlg) &&
                !TrySetDecodedVideoFormat(sourceReader, videoNativeStreamIdx, in MFVideoFormat_P010, applyHdr10: true, includeChromaSiting: false, isHlg: isHlg))
            {
                _diagnosticLog += "NVENC_SKIP(set_p010_failed);";
                return false;
            }

            bool hasAudio = TryConfigureReaderAudio(sourceReader, allowSurroundAudio, out uint audioNativeStreamIdx, out uint audioRate, out uint audioChannels, out uint audioChannelMask);
            _attemptedSurroundAudio = allowSurroundAudio && audioChannels > 2;

            if (_request.StartPositionSeconds > 0.25)
            {
                SourceReaderSetCurrentPosition(sourceReader, (long)(_request.StartPositionSeconds * 10_000_000.0));
            }

            // 4. Decode and encode the first real video frame so genuine VPS/SPS/PPS build our hvcC + colr nclx init box.
            long baseTimestamp = -1;
            HevcAnnexBToHvc1Converter.ConvertedHevcSample? firstEncoded = null;
            long firstVideoTs = 0;
            long firstVideoDur = Math.Max(100_000L, (long)(10_000_000.0 * fpsDen / fpsNum));
            bool videoEnded = false;
            bool audioEnded = !hasAudio;

            while (!_pumpCts.IsCancellationRequested && firstEncoded == null && !videoEnded)
            {
                int readHr = SourceReaderReadSample(sourceReader, MF_SOURCE_READER_ALL_STREAMS, 0, out uint actualIdx, out uint flags, out long ts, out IntPtr sample);
                if (readHr < 0 || (flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    _diagnosticLog += $"NVENC_SKIP(read_hr=0x{readHr:X8},f=0x{flags:X});";
                    SafeRelease(ref sample);
                    return false;
                }
                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    SafeRelease(ref sample);
                    if (actualIdx == videoNativeStreamIdx) videoEnded = true;
                    else if (hasAudio && actualIdx == audioNativeStreamIdx) audioEnded = true;
                    continue;
                }
                if (sample == IntPtr.Zero) continue;

                if (actualIdx == videoNativeStreamIdx)
                {
                    try
                    {
                        if (baseTimestamp < 0 && ts >= 0) baseTimestamp = ts;
                        long relTs = (baseTimestamp > 0 && ts >= baseTimestamp) ? (ts - baseTimestamp) : Math.Max(0, ts);
                        long dur = firstVideoDur;
                        if (SampleGetDuration(sample, out long sd) >= 0 && sd > 0) dur = sd;

                        if (!nvEnc.TryCopyAndEncodeSample(sample, relTs, dur, forceKeyFrame: true, out byte[] annexB, out _, srcW, srcH))
                        {
                            _diagnosticLog += "NVENC_SKIP(first_frame_encode_failed);";
                            return false;
                        }

                        var conv = HevcAnnexBToHvc1Converter.ConvertSample(annexB);
                        if (conv.Vps == null || conv.Sps == null || conv.Pps == null || conv.LengthPrefixedData.Length == 0)
                        {
                            _diagnosticLog += $"NVENC_SKIP(missing_params vps={conv.Vps != null} sps={conv.Sps != null} pps={conv.Pps != null} len={conv.LengthPrefixedData.Length});";
                            return false;
                        }

                        firstEncoded = conv;
                        firstVideoTs = relTs;
                        firstVideoDur = dur;
                    }
                    finally
                    {
                        SafeRelease(ref sample);
                    }
                }
                else if (hasAudio && actualIdx == audioNativeStreamIdx && preSinkAudioSamples.Count < 64)
                {
                    if (baseTimestamp < 0 && ts >= 0) baseTimestamp = ts;
                    preSinkAudioSamples.Add((sample, ts)); // ownership transferred to list
                }
                else
                {
                    SafeRelease(ref sample);
                }
            }

            if (firstEncoded == null)
            {
                return false;
            }

            // 5. Build hvc1 fMP4 output sink with hvcC + colr nclx (BT.2020 PQ=16 / HLG=18).
            var first = firstEncoded.Value;
            byte[] hvcC = HevcAnnexBToHvc1Converter.BuildHvcC(first.Vps!, first.Sps!, first.Pps!, is10Bit: true);
            ushort colrTransfer = isHlg ? (ushort)18 : (ushort)16;
            byte[] sampleEntry = HevcAnnexBToHvc1Converter.BuildHvc1SampleEntry(
                (ushort)outW, (ushort)outH, hvcC,
                colorPrimaries: 9, transferCharacteristics: colrTransfer, matrixCoefficients: 9, fullRange: false);

            IntPtr unkStream = Marshal.GetIUnknownForObject(_boxSink);
            try { ThrowIfFailed(Marshal.QueryInterface(unkStream, in IID_IStream, out iStreamPtr), "QI IStream(NV)"); }
            finally { Marshal.Release(unkStream); }
            ThrowIfFailed(MFCreateMFByteStreamOnStream(iStreamPtr, out mfByteStream), "MFCreateMFByteStreamOnStream(NV)");

            ThrowIfFailed(MFCreateMediaType(out videoOutType), "MFCreateMediaType(hvc1)");
            AttrSetGUID(videoOutType, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
            AttrSetGUID(videoOutType, in MF_MT_SUBTYPE, in MFVideoFormat_hvc1);
            AttrSetUINT64(videoOutType, in MF_MT_FRAME_SIZE, PackSizeOrRate(outW, outH));
            AttrSetUINT64(videoOutType, in MF_MT_FRAME_RATE, PackSizeOrRate(fpsNum, fpsDen));
            AttrSetUINT64(videoOutType, in MF_MT_PIXEL_ASPECT_RATIO, PackSizeOrRate(1, 1));
            AttrSetUINT32(videoOutType, in MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            AttrSetUINT32(videoOutType, in MF_MT_AVG_BITRATE, (uint)_request.TargetProfile.TargetVideoBps);
            AttrSetUINT32(videoOutType, in MF_MT_MPEG2_PROFILE, eAVEncH265VProfile_Main_420_10);
            AttrSetUINT32(videoOutType, in MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT2020);
            AttrSetUINT32(videoOutType, in MF_MT_TRANSFER_FUNCTION, isHlg ? MFVideoTransFunc_HLG : MFVideoTransFunc_2084);
            AttrSetUINT32(videoOutType, in MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT2020_10);
            AttrSetUINT32(videoOutType, in MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
            AttrSetBlob(videoOutType, in MF_MT_MPEG4_SAMPLE_DESCRIPTION, sampleEntry);
            AttrSetBlob(videoOutType, in MF_MT_USER_DATA, hvcC);
            AttrSetBlob(videoOutType, in MF_MT_MPEG_SEQUENCE_HEADER, hvcC);
            AttrSetUINT32(videoOutType, in MF_MT_MPEG4_CURRENT_SAMPLE_ENTRY, 0);

            if (hasAudio)
            {
                audioOutType = BuildTargetAudioType(_request.TargetProfile, audioRate, audioChannels, audioChannelMask);
            }

            ThrowIfFailed(MFCreateFMPEG4MediaSink(mfByteStream, videoOutType, audioOutType, out mediaSink), "MFCreateFMPEG4MediaSink(hvc1)");
            if (Marshal.QueryInterface(mediaSink, in IID_IMFAttributes, out IntPtr msAttrs) >= 0 && msAttrs != IntPtr.Zero)
            {
                try
                {
                    long minFrag100Ns = Math.Max(10_000_000L, (long)(_request.SegmentDurationSeconds * 10_000_000.0) - 250_000L);
                    AttrSetUINT64(msAttrs, in MF_MPEG4SINK_MIN_FRAGMENT_DURATION, (ulong)minFrag100Ns);
                }
                finally { Marshal.Release(msAttrs); }
            }

            ThrowIfFailed(MFCreateAttributes(out sinkAttrs, 2), "MFCreateAttributes(nv-sink)");
            AttrSetUINT32(sinkAttrs, in MF_SINK_WRITER_DISABLE_THROTTLING, 1);
            ThrowIfFailed(MFCreateSinkWriterFromMediaSink(mediaSink, sinkAttrs, out sinkWriter), "MFCreateSinkWriterFromMediaSink(hvc1)");
            ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, 0, videoOutType), "SinkWriterSetInputMediaType(hvc1)");

            if (hasAudio)
            {
                IntPtr audIn = IntPtr.Zero;
                try
                {
                    if (SourceReaderGetCurrentMediaType(sourceReader, audioNativeStreamIdx, out audIn) >= 0)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, 1, audIn), "SinkWriterSetInputMediaType(nv-audio)");
                    }
                }
                finally { SafeRelease(ref audIn); }
            }

            ThrowIfFailed(SinkWriterBeginWriting(sinkWriter), "SinkWriter.BeginWriting(hvc1)");

            string hdrLabel = isHlg ? "HLG" : "HDR10";
            string audioLabel = audioChannels > 2 ? "5.1 AAC" : "Stereo AAC";
            _activeEncoderName = hasAudio
                ? $"NVENC HEVC Main10 ({hdrLabel}, {audioLabel})"
                : $"NVENC HEVC Main10 ({hdrLabel})";
            _outputIsHdr = true;
            _diagnosticStage = "NvEncHdr10Loop";

            // Write encoded frame 0 and any queued initial audio samples.
            WriteHvc1Sample(sinkWriter, first.LengthPrefixedData, firstVideoTs, firstVideoDur, isKeyFrame: true);
            videoSamplesWritten++;
            _samplesWritten++;
            wroteAnySample = true;

            foreach (var (audSmp, audTs) in preSinkAudioSamples)
            {
                IntPtr local = audSmp;
                try
                {
                    if (baseTimestamp > 0 && audTs >= baseTimestamp) SampleSetTime(local, audTs - baseTimestamp);
                    if (SinkWriterWriteSample(sinkWriter, 1, local) >= 0) _samplesWritten++;
                }
                finally { SafeRelease(ref local); }
            }
            preSinkAudioSamples.Clear();

            // 6. Stream remaining frames on the dGPU -> hvc1 fMP4.
            long framesSinceIdr = 1;
            while (!_pumpCts.IsCancellationRequested && !(videoEnded && audioEnded))
            {
                _boxSink.WaitForConsumerBudget(_pumpCts.Token);
                if (_pumpCts.IsCancellationRequested) break;

                int readHr = SourceReaderReadSample(sourceReader, MF_SOURCE_READER_ALL_STREAMS, 0, out uint actualIdx, out uint flags, out long ts, out IntPtr sample);
                if (readHr < 0 || (flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    SafeRelease(ref sample);
                    break;
                }
                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    SafeRelease(ref sample);
                    if (actualIdx == videoNativeStreamIdx) videoEnded = true;
                    else if (hasAudio && actualIdx == audioNativeStreamIdx) audioEnded = true;
                    else { videoEnded = true; audioEnded = true; }
                    continue;
                }
                if (sample == IntPtr.Zero) continue;

                try
                {
                    if (baseTimestamp < 0 && ts >= 0) baseTimestamp = ts;
                    long relTs = (baseTimestamp > 0 && ts >= baseTimestamp) ? (ts - baseTimestamp) : Math.Max(0, ts);

                    if (actualIdx == videoNativeStreamIdx)
                    {
                        long dur = firstVideoDur;
                        if (SampleGetDuration(sample, out long sd) >= 0 && sd > 0) dur = sd;
                        bool forceIdr = framesSinceIdr >= gopFrames;
                        if (!nvEnc.TryCopyAndEncodeSample(sample, relTs, dur, forceIdr, out byte[] annexB, out bool isKey, srcW, srcH))
                        {
                            _diagnosticStage = "NvEncFrameFailed";
                            break;
                        }

                        var conv = HevcAnnexBToHvc1Converter.ConvertSample(annexB);
                        if (conv.LengthPrefixedData.Length > 0)
                        {
                            bool clean = isKey || conv.ContainsIdrOrCra;
                            WriteHvc1Sample(sinkWriter, conv.LengthPrefixedData, relTs, dur, clean);
                            framesSinceIdr = clean ? 1 : framesSinceIdr + 1;
                            videoSamplesWritten++;
                            _samplesWritten++;
                            _lastSampleTimestamp = ts;
                        }
                    }
                    else if (hasAudio && actualIdx == audioNativeStreamIdx)
                    {
                        if (baseTimestamp > 0 && ts >= baseTimestamp) SampleSetTime(sample, relTs);
                        int wHr = SinkWriterWriteSample(sinkWriter, 1, sample);
                        if (wHr < 0) Marshal.ThrowExceptionForHR(wHr);
                        _samplesWritten++;
                    }
                }
                finally
                {
                    SafeRelease(ref sample);
                }
            }

            if (!_pumpCts.IsCancellationRequested && videoSamplesWritten > 0)
            {
                _diagnosticStage = "Finalizing(hvc1)";
                SinkWriterFinalize(sinkWriter);
                _diagnosticStage = "Done(hvc1)";
            }

            return videoSamplesWritten > 0;
        }
        catch (Exception ex)
        {
            _diagnosticLog += $"NVENC_ERR({ex.Message});";
            return wroteAnySample && videoSamplesWritten > 0;
        }
        finally
        {
            foreach (var (audSmp, _) in preSinkAudioSamples)
            {
                IntPtr local = audSmp;
                SafeRelease(ref local);
            }
            preSinkAudioSamples.Clear();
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
            nvEnc?.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteHvc1Sample(IntPtr sinkWriter, byte[] lengthPrefixedData, long ts100Ns, long dur100Ns, bool isKeyFrame)
    {
        ThrowIfFailed(MFCreateSample(out IntPtr smp), "MFCreateSample(hvc1)");
        IntPtr mb = IntPtr.Zero;
        try
        {
            ThrowIfFailed(MFCreateMemoryBuffer((uint)lengthPrefixedData.Length, out mb), "MFCreateMemoryBuffer(hvc1)");
            ThrowIfFailed(BufferLock(mb, out IntPtr dst, out _, out _), "BufferLock(hvc1)");
            try
            {
                Marshal.Copy(lengthPrefixedData, 0, dst, lengthPrefixedData.Length);
            }
            finally
            {
                BufferUnlock(mb);
            }
            ThrowIfFailed(BufferSetCurrentLength(mb, (uint)lengthPrefixedData.Length), "BufferSetCurrentLength(hvc1)");
            ThrowIfFailed(SampleAddBuffer(smp, mb), "SampleAddBuffer(hvc1)");
            SampleSetTime(smp, ts100Ns);
            SampleSetDuration(smp, dur100Ns);
            if (isKeyFrame)
            {
                AttrSetUINT32(smp, in MFSampleExtension_CleanPoint, 1);
            }
            ThrowIfFailed(SinkWriterWriteSample(sinkWriter, 0, smp), "SinkWriterWriteSample(hvc1)");
        }
        finally
        {
            SafeRelease(ref mb);
            SafeRelease(ref smp);
        }
    }

    [SupportedOSPlatform("windows")]
    private unsafe bool RunTranscodeLoopWindows(bool videoCopyOnly, bool allowSurroundAudio, bool allowHdr10Output)
    {
        _attemptedSurroundAudio = false;
        _attemptedHdr10Encode = false;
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
        bool wroteAnySample = false;
        bool hasVideo = false;
        int videoSamplesWritten = 0;

        try
        {
            MFStartup(MF_VERSION, MFSTARTUP_LITE);

            // 1. Setup DXGI device manager when video transcoding is enabled so hardware decode + GPU resize + hardware encode stay in VRAM.
            // VideoCopyOnly passes compressed video packets + PCM audio without DXGI video surfaces.
            uint resetToken = 0;
            if (!videoCopyOnly &&
                D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x820 /* VIDEO_SUPPORT | BGRA_SUPPORT */, IntPtr.Zero, 0, 7, out d3dDevice, out _, out d3dCtx) >= 0 &&
                d3dDevice != IntPtr.Zero)
            {
                if (Marshal.QueryInterface(d3dDevice, in IID_ID3D10Multithread, out IntPtr mtPtr) >= 0 && mtPtr != IntPtr.Zero)
                {
                    IntPtr* mtVtbl = *(IntPtr**)mtPtr;
                    // ID3D10Multithread slots: 0-2 IUnknown, 3 Enter, 4 Leave, 5 SetMultithreadProtected(BOOL)
                    var setMt = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)mtVtbl[5];
                    setMt(mtPtr, 1);
                    Marshal.Release(mtPtr);
                }

                if (MFCreateDXGIDeviceManager(out resetToken, out dxgiManager) >= 0 && dxgiManager != IntPtr.Zero)
                {
                    DxgiManagerResetDevice(dxgiManager, d3dDevice, resetToken);
                }
            }

            // 2. Open SourceReader on host local media file.
            // MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING cannot be combined with MF_SOURCE_READER_D3D_MANAGER (returns E_INVALIDARG 0x80070057);
            // use MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING when D3D manager is active, and fall back to basic reader if needed.
            ThrowIfFailed(MFCreateAttributes(out readerAttrs, 4), "MFCreateAttributes(reader)");
            AttrSetUINT32(readerAttrs, in MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            if (dxgiManager != IntPtr.Zero)
            {
                AttrSetUnknown(readerAttrs, in MF_SOURCE_READER_D3D_MANAGER, dxgiManager);
                if (!videoCopyOnly)
                {
                    AttrSetUINT32(readerAttrs, in MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1);
                }
            }
            else if (!videoCopyOnly)
            {
                AttrSetUINT32(readerAttrs, in MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);
            }

            _diagnosticStage = "ReaderOpen";
            int openHr = MFCreateSourceReaderFromURL(_request.SourceCanonicalPath, readerAttrs, out sourceReader);
            if (openHr < 0 || sourceReader == IntPtr.Zero)
            {
                SafeRelease(ref sourceReader);
                SafeRelease(ref readerAttrs);
                ThrowIfFailed(MFCreateAttributes(out readerAttrs, 2), "MFCreateAttributes(reader-fallback)");
                if (!videoCopyOnly)
                {
                    AttrSetUINT32(readerAttrs, in MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);
                }
                openHr = MFCreateSourceReaderFromURL(_request.SourceCanonicalPath, readerAttrs, out sourceReader);
            }

            if (openHr < 0 || sourceReader == IntPtr.Zero)
            {
                _compatibilityWarning = $"Windows Media Foundation could not demux this source container (0x{openHr:X8}). Try Full Direct Stream instead.";
                return false;
            }

            // 3. Deselect all streams initially, then select the primary video track and the first decodable audio track
            //    (skipping TrueHD/DTS tracks when an AC3/EAC3/AAC track exists on the file).
            SourceReaderSetStreamSelection(sourceReader, MF_SOURCE_READER_ALL_STREAMS, false);

            hasVideo = TryConfigureReaderVideo(sourceReader, _request.TargetProfile, videoCopyOnly, allowHdr10Output, out uint videoNativeStreamIdx, out uint srcW, out uint srcH, out ulong frameRatePacked, out Guid videoInSubtype, out IntPtr sourceVideoType, out bool sourceIsHdr, out bool encodeHdr10);
            bool hasAudio = TryConfigureReaderAudio(sourceReader, allowSurroundAudio, out uint audioNativeStreamIdx, out uint audioRate, out uint audioChannels, out uint audioChannelMask);
            _attemptedSurroundAudio = allowSurroundAudio && audioChannels > 2;
            _attemptedHdr10Encode = !videoCopyOnly && encodeHdr10;
            if (!videoCopyOnly)
            {
                string baseEnc = encodeHdr10 && !string.IsNullOrWhiteSpace(_hevcEncoderName)
                    ? _hevcEncoderName!
                    : _hardwareEncoderName;
                string audioTag = audioChannels > 2 ? "5.1 AAC" : "Stereo AAC";
                string modeTag = encodeHdr10 ? $"HDR10, {audioTag}" : audioTag;
                _activeEncoderName = hasAudio ? $"{baseEnc} ({modeTag})" : (encodeHdr10 ? $"{baseEnc} (HDR10)" : baseEnc);
            }
            _outputIsHdr = hasVideo && (videoCopyOnly ? sourceIsHdr : encodeHdr10);

            _diagnosticStage = $"ReaderConfigured(v={hasVideo},a={hasAudio})";
            if (!hasVideo && !hasAudio)
            {
                _compatibilityWarning = "No decodable video or audio tracks found by Windows Media Foundation.";
                return false;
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
                videoOutType = BuildTargetVideoType(_request.TargetProfile, srcW, srcH, frameRatePacked, videoCopyOnly, encodeHdr10, videoInSubtype, sourceVideoType);
            }
            if (hasAudio)
            {
                audioOutType = BuildTargetAudioType(_request.TargetProfile, audioRate, audioChannels, audioChannelMask);
            }

            ThrowIfFailed(MFCreateFMPEG4MediaSink(mfByteStream, videoOutType, audioOutType, out mediaSink), "MFCreateFMPEG4MediaSink");
            if (Marshal.QueryInterface(mediaSink, in IID_IMFAttributes, out IntPtr mediaSinkAttrs) >= 0 && mediaSinkAttrs != IntPtr.Zero)
            {
                try
                {
                    // Note: never set MF_MPEG4SINK_MOOV_BEFORE_MDAT on FMP4 live streaming sink; that triggers full-file
                    // Finalize remuxing instead of streaming fragmented moov + ~2s moof/mdat boxes immediately.
                    long minFrag100Ns = Math.Max(10_000_000L, (long)(_request.SegmentDurationSeconds * 10_000_000.0) - 250_000L);
                    AttrSetUINT64(mediaSinkAttrs, in MF_MPEG4SINK_MIN_FRAGMENT_DURATION, (ulong)minFrag100Ns);
                }
                finally
                {
                    Marshal.Release(mediaSinkAttrs);
                }
            }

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
                    if (videoCopyOnly)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkVideoIdx, videoOutType), "SinkWriterSetInputMediaType(video-copy)");
                    }
                    else if (SourceReaderGetCurrentMediaType(sourceReader, videoNativeStreamIdx, out vidIn) >= 0)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkVideoIdx, vidIn), "SinkWriterSetInputMediaType(video)");
                        ConfigureVideoEncoderCodecApi(sinkWriter, sinkVideoIdx, ComputeKeyFrameInterval(frameRatePacked), encodeHdr10);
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
                    if (SourceReaderGetCurrentMediaType(sourceReader, audioNativeStreamIdx, out audIn) >= 0)
                    {
                        ThrowIfFailed(SinkWriterSetInputMediaType(sinkWriter, sinkAudioIdx, audIn), "SinkWriterSetInputMediaType(audio)");
                    }
                }
                finally
                {
                    SafeRelease(ref audIn);
                }
            }

            _diagnosticStage = "BeginWriting";
            ThrowIfFailed(SinkWriterBeginWriting(sinkWriter), "SinkWriter.BeginWriting");
            _diagnosticStage = "ReadLoop";

            long baseTimestamp = -1;
            bool videoEnded = !hasVideo;
            bool audioEnded = !hasAudio;
            int audioSamplesWritten = 0;
            _diagnosticStage = "ReadLoop";
            while (!_pumpCts.IsCancellationRequested && !(videoEnded && audioEnded))
            {
                _boxSink.WaitForConsumerBudget(_pumpCts.Token);
                if (_pumpCts.IsCancellationRequested)
                {
                    break;
                }

                uint streamMask = MF_SOURCE_READER_ALL_STREAMS;
                int readHr = SourceReaderReadSample(sourceReader, streamMask, 0, out uint actualIdx, out uint flags, out long ts, out IntPtr sample);
                if (readHr < 0 || (flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    _diagnosticLog += $"BRK(s={_samplesWritten},hr=0x{readHr:X8},f=0x{flags:X},act={actualIdx},ts={ts});";
                    _diagnosticStage = $"ReadBreak(hr=0x{readHr:X8},flags=0x{flags:X},act={actualIdx})";
                    SafeRelease(ref sample);
                    break;
                }

                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    if (hasVideo && actualIdx == videoNativeStreamIdx) videoEnded = true;
                    else if (hasAudio && actualIdx == audioNativeStreamIdx) audioEnded = true;
                    else
                    {
                        videoEnded = true;
                        audioEnded = true;
                    }

                    _diagnosticLog += $"EOS(s={_samplesWritten},act={actualIdx},f=0x{flags:X},ts={ts});";
                    _diagnosticStage = $"EOS(act={actualIdx},v={videoSamplesWritten},a={audioSamplesWritten})";
                    SafeRelease(ref sample);
                    if (videoEnded && audioEnded)
                    {
                        break;
                    }

                    continue;
                }

                if (_samplesWritten < 5)
                {
                    _diagnosticLog += $"R(s={_samplesWritten},act={actualIdx},f=0x{flags:X},ts={ts},smp={(sample != IntPtr.Zero ? 1 : 0)});";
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

                    bool isVideoSample = hasVideo && (!hasAudio || actualIdx == videoNativeStreamIdx);
                    uint targetSinkStream = isVideoSample ? sinkVideoIdx : sinkAudioIdx;
                    _lastActualStream = actualIdx;
                    _lastTargetSinkStream = targetSinkStream;
                    _lastSampleTimestamp = ts;
                    int writeHr = SinkWriterWriteSample(sinkWriter, targetSinkStream, sample);
                    if (writeHr < 0)
                    {
                        _diagnosticStage = $"WriteSampleFailed(hr=0x{writeHr:X8})";
                        Marshal.ThrowExceptionForHR(writeHr);
                    }
                    _samplesWritten++;
                    if (isVideoSample) videoSamplesWritten++; else audioSamplesWritten++;
                    wroteAnySample = true;
                }
                finally
                {
                    SafeRelease(ref sample);
                }
            }

            bool producedValidStream = wroteAnySample && (!hasVideo || videoSamplesWritten > 0);
            if (!_pumpCts.IsCancellationRequested && producedValidStream)
            {
                _diagnosticStage = "Finalizing";
                SinkWriterFinalize(sinkWriter);
                _diagnosticStage = "Done";
            }

            return producedValidStream;
        }
        catch (Exception ex)
        {
            _compatibilityWarning ??= $"Windows Media Foundation encode stopped: {ex.Message}";
            return wroteAnySample && (!hasVideo || videoSamplesWritten > 0);
        }
        finally
        {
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

    private static bool TryConfigureReaderVideo(
        IntPtr reader,
        Domain.Streaming.Models.AbrProfile profile,
        bool videoCopyOnly,
        bool allowHdr10Output,
        out uint selectedStreamIdx,
        out uint width,
        out uint height,
        out ulong frameRatePacked,
        out Guid subtype,
        out IntPtr currentType,
        out bool sourceIsHdr,
        out bool encodeHdr10)
    {
        selectedStreamIdx = 0;
        width = (uint)profile.MaxWidth;
        height = (uint)profile.MaxHeight;
        frameRatePacked = PackSizeOrRate(30000, 1001);
        subtype = MFVideoFormat_H264;
        currentType = IntPtr.Zero;
        sourceIsHdr = false;
        encodeHdr10 = false;

        IntPtr nativeType = IntPtr.Zero;
        for (uint s = 0; s < 16; s++)
        {
            if (SourceReaderGetCurrentMediaType(reader, s, out IntPtr candidate) < 0 || candidate == IntPtr.Zero)
            {
                continue;
            }

            if (AttrGetGUID(candidate, in MF_MT_MAJOR_TYPE, out Guid major) >= 0 && major == MFMediaType_Video)
            {
                selectedStreamIdx = s;
                nativeType = candidate;
                break;
            }

            SafeRelease(ref candidate);
        }

        if (nativeType == IntPtr.Zero)
        {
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

            bool hasHdrPrim = AttrGetUINT32(nativeType, in MF_MT_VIDEO_PRIMARIES, out uint natPrim) >= 0 && natPrim == 9u;
            bool hasHdrTf = AttrGetUINT32(nativeType, in MF_MT_TRANSFER_FUNCTION, out uint natTf) >= 0 && (natTf == 15u || natTf == 16u);
            sourceIsHdr = hasHdrPrim || hasHdrTf;

            SourceReaderSetStreamSelection(reader, selectedStreamIdx, true);

            if (videoCopyOnly)
            {
                width = srcW;
                height = srcH;
                currentType = nativeType;
                nativeType = IntPtr.Zero;
                return true;
            }

            // On >= 1080p HDR10-capable sessions, try native 10-bit P010 BT.2020 PQ decode for HEVC Main10 output.
            // If P010 isn't accepted by the decoder, fall straight back to NV12 BT.709 tone-mapped SDR below.
            if (allowHdr10Output && sourceIsHdr)
            {
                if (TrySetDecodedVideoFormat(reader, selectedStreamIdx, in MFVideoFormat_P010, applyHdr10: true, includeChromaSiting: true) ||
                    TrySetDecodedVideoFormat(reader, selectedStreamIdx, in MFVideoFormat_P010, applyHdr10: true, includeChromaSiting: false))
                {
                    encodeHdr10 = true;
                    ComputeScaledDimensions(srcW, srcH, (uint)profile.MaxWidth, (uint)profile.MaxHeight, out uint hdrW, out uint hdrH);
                    width = hdrW;
                    height = hdrH;
                    return true;
                }
            }

            // Decode to native-size NV12 with explicit BT.709 colorimetry so Windows MF Video Processor
            // tone-maps HDR10 PQ BT.2020 sources cleanly to SDR BT.709 instead of passing raw un-tone-mapped PQ.
            if (MFCreateMediaType(out IntPtr decodedType) >= 0)
            {
                try
                {
                    AttrSetGUID(decodedType, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
                    AttrSetGUID(decodedType, in MF_MT_SUBTYPE, in MFVideoFormat_NV12);
                    ApplyBt709ColorAttributes(decodedType);
                    if (SourceReaderSetCurrentMediaType(reader, selectedStreamIdx, decodedType) < 0)
                    {
                        SafeRelease(ref decodedType);
                        if (MFCreateMediaType(out decodedType) < 0)
                        {
                            SourceReaderSetStreamSelection(reader, selectedStreamIdx, false);
                            return false;
                        }
                        AttrSetGUID(decodedType, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
                        AttrSetGUID(decodedType, in MF_MT_SUBTYPE, in MFVideoFormat_NV12);
                        if (SourceReaderSetCurrentMediaType(reader, selectedStreamIdx, decodedType) < 0)
                        {
                            SourceReaderSetStreamSelection(reader, selectedStreamIdx, false);
                            return false;
                        }
                    }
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

    private static bool TryConfigureReaderAudio(IntPtr reader, bool allowSurroundAudio, out uint selectedStreamIdx, out uint sampleRate, out uint channels, out uint channelMask)
    {
        selectedStreamIdx = 1;
        sampleRate = 48000;
        channels = 2;
        channelMask = 0;

        // Scan all audio streams in order so containers where Track 1 is undecodable TrueHD/DTS-HD
        // automatically fall back to a natively decodable secondary E-AC3/AC3/AAC audio track.
        for (uint s = 0; s < 16; s++)
        {
            if (SourceReaderGetCurrentMediaType(reader, s, out IntPtr nativeAudio) < 0 || nativeAudio == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                if (AttrGetGUID(nativeAudio, in MF_MT_MAJOR_TYPE, out Guid major) < 0 || major != MFMediaType_Audio)
                {
                    continue;
                }

                uint candidateRate = 48000;
                if (AttrGetUINT32(nativeAudio, in MF_MT_AUDIO_SAMPLES_PER_SECOND, out uint sr) >= 0 && sr > 0)
                {
                    // Windows Inbox AAC Encoder supports 44100 and 48000 Hz cleanly.
                    candidateRate = sr == 44100u ? 44100u : 48000u;
                }

                uint sourceChannels = 2;
                if (AttrGetUINT32(nativeAudio, in MF_MT_AUDIO_NUM_CHANNELS, out uint ch) >= 0 && ch > 0)
                {
                    sourceChannels = ch;
                }

                // Prefer 5.1 surround PCM on high quality tiers (>= 1080p High / Hybrid) when source has >= 6 channels,
                // falling back seamlessly to 2ch stereo if the decoder does not expose 6ch PCM.
                uint[] attempts = allowSurroundAudio && sourceChannels >= 6u ? [6u, 2u] : [Math.Min(sourceChannels, 2u)];
                foreach (uint candidateChannels in attempts)
                {
                    if (MFCreateMediaType(out IntPtr pcmType) >= 0)
                    {
                        try
                        {
                            AttrSetGUID(pcmType, in MF_MT_MAJOR_TYPE, in MFMediaType_Audio);
                            AttrSetGUID(pcmType, in MF_MT_SUBTYPE, in MFAudioFormat_PCM);
                            AttrSetUINT32(pcmType, in MF_MT_AUDIO_SAMPLES_PER_SECOND, candidateRate);
                            AttrSetUINT32(pcmType, in MF_MT_AUDIO_NUM_CHANNELS, candidateChannels);
                            AttrSetUINT32(pcmType, in MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                            if (candidateChannels == 6u)
                            {
                                AttrSetUINT32(pcmType, in MF_MT_AUDIO_CHANNEL_MASK, KSAUDIO_SPEAKER_5POINT1);
                            }

                            if (SourceReaderSetCurrentMediaType(reader, s, pcmType) >= 0)
                            {
                                SourceReaderSetStreamSelection(reader, s, true);
                                selectedStreamIdx = s;
                                sampleRate = candidateRate;
                                channels = candidateChannels;
                                channelMask = candidateChannels == 6u ? KSAUDIO_SPEAKER_5POINT1 : 0u;
                                return true;
                            }
                        }
                        finally
                        {
                            SafeRelease(ref pcmType);
                        }
                    }
                }
            }
            finally
            {
                SafeRelease(ref nativeAudio);
            }
        }

        return false;
    }

    private static bool TrySetDecodedVideoFormat(
        IntPtr reader,
        uint streamIdx,
        in Guid subtype,
        bool applyHdr10,
        bool includeChromaSiting,
        bool isHlg = false)
    {
        if (MFCreateMediaType(out IntPtr decodedType) < 0 || decodedType == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            AttrSetGUID(decodedType, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
            AttrSetGUID(decodedType, in MF_MT_SUBTYPE, in subtype);
            if (applyHdr10)
            {
                ApplyBt2020HdrColorAttributes(decodedType, includeChromaSiting, isHlg);
            }
            else
            {
                ApplyBt709ColorAttributes(decodedType);
            }

            return SourceReaderSetCurrentMediaType(reader, streamIdx, decodedType) >= 0;
        }
        finally
        {
            SafeRelease(ref decodedType);
        }
    }

    private static IntPtr BuildTargetVideoType(
        Domain.Streaming.Models.AbrProfile profile,
        uint width,
        uint height,
        ulong frameRatePacked,
        bool videoCopyOnly,
        bool encodeHdr10,
        Guid sourceSubtype,
        IntPtr sourceVideoType)
    {
        if (videoCopyOnly && sourceVideoType != IntPtr.Zero)
        {
            return sourceVideoType;
        }

        ThrowIfFailed(MFCreateMediaType(out IntPtr type), "MFCreateMediaType(video)");
        AttrSetGUID(type, in MF_MT_MAJOR_TYPE, in MFMediaType_Video);
        if (encodeHdr10)
        {
            AttrSetGUID(type, in MF_MT_SUBTYPE, in MFVideoFormat_HEVC);
        }
        else
        {
            AttrSetGUID(type, in MF_MT_SUBTYPE, in MFVideoFormat_H264);
        }
        AttrSetUINT32(type, in MF_MT_AVG_BITRATE, (uint)profile.TargetVideoBps);
        AttrSetUINT32(type, in MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        AttrSetUINT64(type, in MF_MT_FRAME_SIZE, PackSizeOrRate(width, height));
        AttrSetUINT64(type, in MF_MT_FRAME_RATE, frameRatePacked);
        AttrSetUINT64(type, in MF_MT_PIXEL_ASPECT_RATIO, PackSizeOrRate(1, 1));
        AttrSetUINT32(type, in MF_MT_MAX_KEYFRAME_SPACING, ComputeKeyFrameInterval(frameRatePacked));
        AttrSetUINT32(type, in MF_MT_MPEG2_PROFILE, encodeHdr10 ? eAVEncH265VProfile_Main_420_10 : eAVEncH264VProfile_High);
        if (encodeHdr10)
        {
            ApplyBt2020HdrColorAttributes(type, includeChromaSiting: true, isHlg: false);
        }
        else
        {
            ApplyBt709ColorAttributes(type);
        }
        return type;
    }

    private static void ApplyBt2020HdrColorAttributes(IntPtr mediaType, bool includeChromaSiting, bool isHlg)
    {
        AttrSetUINT32(mediaType, in MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT2020);
        AttrSetUINT32(mediaType, in MF_MT_TRANSFER_FUNCTION, isHlg ? MFVideoTransFunc_HLG : MFVideoTransFunc_2084);
        AttrSetUINT32(mediaType, in MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT2020_10);
        AttrSetUINT32(mediaType, in MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        if (includeChromaSiting)
        {
            AttrSetUINT32(mediaType, in MF_MT_VIDEO_CHROMA_SITING, MFVideoChromaSubsampling_MPEG2);
        }
    }

    private static void ApplyBt709ColorAttributes(IntPtr mediaType)
    {
        AttrSetUINT32(mediaType, in MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
        AttrSetUINT32(mediaType, in MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
        AttrSetUINT32(mediaType, in MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
        AttrSetUINT32(mediaType, in MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
    }

    private static uint ComputeKeyFrameInterval(ulong frameRatePacked)
    {
        uint num = (uint)(frameRatePacked >> 32);
        uint den = (uint)(frameRatePacked & 0xFFFFFFFF);
        if (num == 0 || den == 0)
        {
            return 24u;
        }

        double fps = (double)num / den;
        return (uint)Math.Clamp((int)Math.Round(fps), 15, 60);
    }

    private static void ConfigureVideoEncoderCodecApi(IntPtr sinkWriter, uint videoStreamIdx, uint gopFrames, bool encodeHdr10)
    {
        Guid guidNull = Guid.Empty;
        if (SinkWriterGetServiceForStream(sinkWriter, videoStreamIdx, in guidNull, in IID_ICodecAPI, out IntPtr codecApi) < 0 || codecApi == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _ = CodecApiSetUInt32(codecApi, in CODECAPI_AVEncMPVGOPSize, gopFrames);
            _ = CodecApiSetUInt32(codecApi, in CODECAPI_AVEncMPVDefaultBPictureCount, 0u);
            if (!encodeHdr10)
            {
                _ = CodecApiSetBool(codecApi, in CODECAPI_AVEncH264CABACEnable, true);
            }
            _ = CodecApiSetUInt32(codecApi, in CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_PeakConstrainedVBR);
        }
        finally
        {
            SafeRelease(ref codecApi);
        }
    }

    private static IntPtr BuildTargetAudioType(Domain.Streaming.Models.AbrProfile profile, uint sampleRate, uint channels, uint channelMask)
    {
        bool isSurround = channels == 6u;
        uint snappedBytesPerSec;
        if (isSurround)
        {
            // Microsoft Inbox AAC Encoder MFT for 6ch (5.1) accepts { 72000, 96000, 120000, 144000 } bytes/sec (6 x stereo base).
            snappedBytesPerSec = profile.TargetAudioBps >= 320_000 ? 96000u : 72000u;
        }
        else
        {
            // Microsoft Inbox AAC Encoder MFT for stereo strictly accepts { 12000, 16000, 20000, 24000 } bytes/sec.
            uint targetBps = (uint)(profile.TargetAudioBps / 8);
            snappedBytesPerSec = targetBps switch
            {
                >= 24000 => 24000u,
                >= 20000 => 20000u,
                >= 16000 => 16000u,
                _ => 12000u
            };
        }

        ThrowIfFailed(MFCreateMediaType(out IntPtr type), "MFCreateMediaType(audio)");
        AttrSetGUID(type, in MF_MT_MAJOR_TYPE, in MFMediaType_Audio);
        AttrSetGUID(type, in MF_MT_SUBTYPE, in MFAudioFormat_AAC);
        AttrSetUINT32(type, in MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate == 44100u ? 44100u : 48000u);
        AttrSetUINT32(type, in MF_MT_AUDIO_NUM_CHANNELS, channels);
        if (isSurround && channelMask != 0)
        {
            AttrSetUINT32(type, in MF_MT_AUDIO_CHANNEL_MASK, channelMask);
        }
        AttrSetUINT32(type, in MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        AttrSetUINT32(type, in MF_MT_AUDIO_AVG_BYTES_PER_SECOND, snappedBytesPerSec);
        AttrSetUINT32(type, in MF_MT_AAC_PAYLOAD_TYPE, 0);
        AttrSetUINT32(type, in MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, isSurround ? 0x2Au : 0x29u);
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
            string baseMsg = Marshal.GetExceptionForHR(hr)?.Message ?? $"HRESULT 0x{hr:X8}";
            throw new COMException($"{call} failed (0x{hr:X8}): {baseMsg}", hr);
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
