using System;
using System.Runtime.InteropServices;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// SDK-verified Windows Media Foundation and DXGI/D3D11 native P/Invoke + COM vtable helpers.
/// All GUIDs and vtable slots match Windows SDK 10.0.28000.0 (mfapi.h / mfobjects.h / mfreadwrite.h / mfidl.h).
/// </summary>
internal static unsafe class MediaFoundationInterop
{
    internal const uint MF_VERSION = (0x0002u << 16) | 0x0070u;
    internal const uint MFSTARTUP_LITE = 0x1;
    internal const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    internal const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;
    internal const uint MF_SOURCE_READER_FIRST_AUDIO_STREAM = 0xFFFFFFFD;
    internal const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    internal const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    internal const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x2;
    internal const uint MF_SOURCE_READERF_ERROR = 0x1;
    internal const uint MFVideoInterlace_Progressive = 2;

    internal static readonly Guid IID_IStream = new("0000000c-0000-0000-C000-000000000046");
    internal static readonly Guid IID_IMFAttributes = new("2cd2d921-c447-44a7-a13c-4adabfc247e3");
    internal static readonly Guid IID_ID3D10Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
    internal static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    internal static readonly Guid IID_IDXGIFactory1 = new("770AAE78-F26F-4DBA-A829-253C83D1B387");
    internal static readonly Guid IID_IMFDXGIBuffer = new("e7174cfa-1c9e-48b1-8866-626226bfc258");
    internal static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    internal static readonly Guid IID_ID3D11VideoDevice = new("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");
    internal static readonly Guid IID_ID3D11VideoContext = new("61F21C45-3C0E-4a74-9CEA-67100D9AD5E4");
    internal static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    internal static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");

    internal static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    internal static readonly Guid CODECAPI_AVEncH264CABACEnable = new("ee6cad62-d305-4248-a50e-e1b255f7caf8");
    internal static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    internal static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");

    internal static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFVideoFormat_HEVC = new("43564548-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFVideoFormat_hvc1 = new("31637668-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFVideoFormat_P010 = new("30313050-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFAudioFormat_AAC = new("00001610-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MFAudioFormat_PCM = new("00000001-0000-0010-8000-00AA00389B71");

    internal static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    internal static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    internal static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    internal static readonly Guid MF_MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    internal static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    internal static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    internal static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    internal static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    internal static readonly Guid MF_MT_AUDIO_CHANNEL_MASK = new("55fb5765-644a-4caf-8479-938983bb1588");
    internal static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    internal static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    internal static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    internal static readonly Guid MF_MT_AAC_PAYLOAD_TYPE = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");
    internal static readonly Guid MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION = new("7632f0e6-9538-4d61-acda-ea29c8c14456");
    internal const uint KSAUDIO_SPEAKER_5POINT1 = 0x3F;
    internal static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    internal static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    internal static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    internal static readonly Guid MF_MT_USER_DATA = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");
    internal static readonly Guid MF_MT_MPEG4_SAMPLE_DESCRIPTION = new("261e9d83-9529-4b8f-a111-8b9c950a81a9");
    internal static readonly Guid MF_MT_MPEG4_CURRENT_SAMPLE_ENTRY = new("9aa7e155-b64a-4c1d-a500-455d600b6560");
    internal static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
    internal static readonly Guid MF_MT_VIDEO_PRIMARIES = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    internal static readonly Guid MF_MT_TRANSFER_FUNCTION = new("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    internal static readonly Guid MF_MT_YUV_MATRIX = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    internal static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    internal static readonly Guid MF_MT_VIDEO_CHROMA_SITING = new("65df2370-c773-4c33-aa64-843e068efb0c");

    internal const uint MFVideoPrimaries_BT709 = 2;
    internal const uint MFVideoPrimaries_BT2020 = 9;
    internal const uint MFVideoTransFunc_709 = 5;
    internal const uint MFVideoTransFunc_2084 = 15;
    internal const uint MFVideoTransFunc_HLG = 16;
    internal const uint MFVideoTransferMatrix_BT709 = 1;
    internal const uint MFVideoTransferMatrix_BT2020_10 = 4;
    internal const uint MFVideoChromaSubsampling_MPEG2 = 5;
    internal const uint MFNominalRange_16_235 = 2;
    internal const uint eAVEncH264VProfile_High = 100;
    internal const uint eAVEncH265VProfile_Main_420_10 = 2;
    internal const uint eAVEncCommonRateControlMode_PeakConstrainedVBR = 1;

    internal static readonly Guid MF_SOURCE_READER_D3D_MANAGER = new("ec822da2-e1e9-4b29-a0d8-563c719f5269");
    internal static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    internal static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    internal static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    internal static readonly Guid MF_SINK_WRITER_DISABLE_THROTTLING = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    internal static readonly Guid MF_SINK_WRITER_D3D_MANAGER = new("ec822da2-e1e9-4b29-a0d8-563c719f5269");

    internal static readonly Guid MF_MPEG4SINK_MOOV_BEFORE_MDAT = new("f672e3ac-e1e6-4f10-b5ec-5f3b30828816");
    internal static readonly Guid MF_MPEG4SINK_MIN_FRAGMENT_DURATION = new("a30b570c-8efd-45e8-94fe-27c84b5bdff6");

    [StructLayout(LayoutKind.Sequential)]
    internal struct MFT_REGISTER_TYPE_INFO
    {
        public Guid guidMajorType;
        public Guid guidSubtype;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT_I8
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public short boolVal;
        [FieldOffset(8)] public uint uintVal;
        [FieldOffset(8)] public long hVal;
    }

    [DllImport("mfplat.dll")]
    internal static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    internal static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateAttributes(out IntPtr ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateMediaType(out IntPtr ppMFType);

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IntPtr ppDeviceManager);

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateMFByteStreamOnStream(IntPtr pStream, out IntPtr ppByteStream);

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateSample(out IntPtr ppIMFSample);

    [DllImport("mfplat.dll")]
    internal static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IntPtr ppBuffer);

    [DllImport("dxgi.dll")]
    internal static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [DllImport("mfplat.dll")]
    internal static extern int MFTEnumEx(
        Guid guidCategory,
        uint flags,
        MFT_REGISTER_TYPE_INFO* pInputType,
        MFT_REGISTER_TYPE_INFO* pOutputType,
        out IntPtr* pppMFTActivate,
        out uint pnumMFTActivate);

    [DllImport("mf.dll")]
    internal static extern int MFCreateFMPEG4MediaSink(
        IntPtr pIByteStream,
        IntPtr pVideoMediaType,
        IntPtr pAudioMediaType,
        out IntPtr ppIMediaSink);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    internal static extern int MFCreateSourceReaderFromURL(
        string pwszURL,
        IntPtr pAttributes,
        out IntPtr ppSourceReader);

    [DllImport("mfreadwrite.dll")]
    internal static extern int MFCreateSinkWriterFromMediaSink(
        IntPtr pMediaSink,
        IntPtr pAttributes,
        out IntPtr ppSinkWriter);

    [DllImport("d3d11.dll")]
    internal static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        IntPtr pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    internal static ulong PackSizeOrRate(uint high32, uint low32) => ((ulong)high32 << 32) | low32;

    internal static void SafeRelease(ref IntPtr comPtr)
    {
        if (comPtr != IntPtr.Zero)
        {
            Marshal.Release(comPtr);
            comPtr = IntPtr.Zero;
        }
    }

    // IMFAttributes vtable helpers (verified slots from mfobjects.h lines 460-590)
    internal static int AttrGetUINT32(IntPtr attr, in Guid key, out uint val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vtbl[7];
        fixed (Guid* pKey = &key)
        fixed (uint* pVal = &val)
            return fn(attr, pKey, pVal);
    }

    internal static int AttrGetUINT64(IntPtr attr, in Guid key, out ulong val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)vtbl[8];
        fixed (Guid* pKey = &key)
        fixed (ulong* pVal = &val)
            return fn(attr, pKey, pVal);
    }

    internal static int AttrGetGUID(IntPtr attr, in Guid key, out Guid val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vtbl[10];
        fixed (Guid* pKey = &key)
        fixed (Guid* pVal = &val)
            return fn(attr, pKey, pVal);
    }

    internal static string? AttrGetAllocatedString(IntPtr attr, in Guid key)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)vtbl[13];
        IntPtr strPtr = IntPtr.Zero;
        uint len = 0;
        fixed (Guid* pKey = &key)
        {
            if (fn(attr, pKey, &strPtr, &len) < 0 || strPtr == IntPtr.Zero)
            {
                return null;
            }
        }

        try
        {
            return Marshal.PtrToStringUni(strPtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(strPtr);
        }
    }

    internal static int AttrSetUINT32(IntPtr attr, in Guid key, uint val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vtbl[21];
        fixed (Guid* pKey = &key)
            return fn(attr, pKey, val);
    }

    internal static int AttrSetUINT64(IntPtr attr, in Guid key, ulong val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)vtbl[22];
        fixed (Guid* pKey = &key)
            return fn(attr, pKey, val);
    }

    internal static int AttrSetGUID(IntPtr attr, in Guid key, in Guid val)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vtbl[24];
        fixed (Guid* pKey = &key)
        fixed (Guid* pVal = &val)
            return fn(attr, pKey, pVal);
    }

    internal static int AttrSetUnknown(IntPtr attr, in Guid key, IntPtr punk)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)vtbl[27];
        fixed (Guid* pKey = &key)
            return fn(attr, pKey, punk);
    }

    internal static int AttrSetBlob(IntPtr attr, in Guid key, ReadOnlySpan<byte> data)
    {
        IntPtr* vtbl = *(IntPtr**)attr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, byte*, uint, int>)vtbl[26];
        fixed (Guid* pKey = &key)
        fixed (byte* pData = data)
            return fn(attr, pKey, pData, (uint)data.Length);
    }

    // IMFSample verified slots (mfobjects.h)
    internal static int SampleSetTime(IntPtr sample, long timestamp100Ns)
    {
        IntPtr* vtbl = *(IntPtr**)sample;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)vtbl[36];
        return fn(sample, timestamp100Ns);
    }

    internal static int SampleGetDuration(IntPtr sample, out long duration100Ns)
    {
        IntPtr* vtbl = *(IntPtr**)sample;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, long*, int>)vtbl[37];
        fixed (long* pDur = &duration100Ns)
            return fn(sample, pDur);
    }

    internal static int SampleSetDuration(IntPtr sample, long duration100Ns)
    {
        IntPtr* vtbl = *(IntPtr**)sample;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)vtbl[38];
        return fn(sample, duration100Ns);
    }

    // IMFSample verified slot 40 = GetBufferByIndex (mfobjects.h; slot 41 is ConvertToContiguousBuffer)
    internal static int SampleGetBufferByIndex(IntPtr sample, uint index, out IntPtr buffer)
    {
        IntPtr* vtbl = *(IntPtr**)sample;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[40];
        fixed (IntPtr* pBuf = &buffer)
            return fn(sample, index, pBuf);
    }

    internal static int SampleAddBuffer(IntPtr sample, IntPtr buffer)
    {
        IntPtr* vtbl = *(IntPtr**)sample;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[42];
        return fn(sample, buffer);
    }

    // IMFMediaBuffer verified slots (mfobjects.h)
    internal static int BufferLock(IntPtr buffer, out IntPtr data, out uint maxLen, out uint curLen)
    {
        IntPtr* vtbl = *(IntPtr**)buffer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)vtbl[3];
        fixed (IntPtr* pData = &data)
        fixed (uint* pMax = &maxLen)
        fixed (uint* pCur = &curLen)
            return fn(buffer, pData, pMax, pCur);
    }

    internal static int BufferUnlock(IntPtr buffer)
    {
        IntPtr* vtbl = *(IntPtr**)buffer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[4];
        return fn(buffer);
    }

    internal static int BufferSetCurrentLength(IntPtr buffer, uint currentLength)
    {
        IntPtr* vtbl = *(IntPtr**)buffer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[6];
        return fn(buffer, currentLength);
    }

    // IMFDXGIBuffer verified slot 3 = GetResource, slot 4 = GetSubresourceIndex
    internal static int DxgiBufferGetResource(IntPtr dxgiBuffer, in Guid riid, out IntPtr resource)
    {
        IntPtr* vtbl = *(IntPtr**)dxgiBuffer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[3];
        fixed (Guid* pRiid = &riid)
        fixed (IntPtr* pRes = &resource)
            return fn(dxgiBuffer, pRiid, pRes);
    }

    internal static int DxgiBufferGetSubresourceIndex(IntPtr dxgiBuffer, out uint subresourceIndex)
    {
        IntPtr* vtbl = *(IntPtr**)dxgiBuffer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[4];
        fixed (uint* pIdx = &subresourceIndex)
            return fn(dxgiBuffer, pIdx);
    }

    // IMFDXGIDeviceManager slot 7 = ResetDevice (verified mfobjects.h line 6659)
    internal static int DxgiManagerResetDevice(IntPtr manager, IntPtr d3dDevice, uint resetToken)
    {
        IntPtr* vtbl = *(IntPtr**)manager;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)vtbl[7];
        return fn(manager, d3dDevice, resetToken);
    }

    // IMFSourceReader verified vtable slots (mfreadwrite.h lines 470-555)
    internal static int SourceReaderSetStreamSelection(IntPtr reader, uint streamIndex, bool selected)
    {
        IntPtr* vtbl = *(IntPtr**)reader;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)vtbl[4];
        return fn(reader, streamIndex, selected ? 1 : 0);
    }

    internal static int SourceReaderGetCurrentMediaType(IntPtr reader, uint streamIndex, out IntPtr mediaType)
    {
        IntPtr* vtbl = *(IntPtr**)reader;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[6];
        fixed (IntPtr* pType = &mediaType)
            return fn(reader, streamIndex, pType);
    }

    internal static int SourceReaderSetCurrentMediaType(IntPtr reader, uint streamIndex, IntPtr mediaType)
    {
        IntPtr* vtbl = *(IntPtr**)reader;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[7];
        return fn(reader, streamIndex, IntPtr.Zero, mediaType);
    }

    internal static int SourceReaderSetCurrentPosition(IntPtr reader, long position100Ns)
    {
        IntPtr* vtbl = *(IntPtr**)reader;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT_I8*, int>)vtbl[8];
        Guid guidNull = Guid.Empty;
        var pv = new PROPVARIANT_I8 { vt = 20 /* VT_I8 */, hVal = position100Ns };
        return fn(reader, &guidNull, &pv);
    }

    internal static int SourceReaderReadSample(
        IntPtr reader,
        uint streamIndex,
        uint controlFlags,
        out uint actualStreamIndex,
        out uint streamFlags,
        out long timestamp100Ns,
        out IntPtr sample)
    {
        IntPtr* vtbl = *(IntPtr**)reader;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)vtbl[9];
        fixed (uint* pAct = &actualStreamIndex)
        fixed (uint* pFlags = &streamFlags)
        fixed (long* pTs = &timestamp100Ns)
        fixed (IntPtr* pSample = &sample)
            return fn(reader, streamIndex, controlFlags, pAct, pFlags, pTs, pSample);
    }

    // IMFSinkWriter verified vtable slots (mfreadwrite.h lines 1355-1413)
    internal static int SinkWriterAddStream(IntPtr writer, IntPtr targetMediaType, out uint streamIndex)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)vtbl[3];
        fixed (uint* pIdx = &streamIndex)
            return fn(writer, targetMediaType, pIdx);
    }

    internal static int SinkWriterSetInputMediaType(IntPtr writer, uint streamIndex, IntPtr inputMediaType)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)vtbl[4];
        return fn(writer, streamIndex, inputMediaType, IntPtr.Zero);
    }

    internal static int SinkWriterBeginWriting(IntPtr writer)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[5];
        return fn(writer);
    }

    internal static int SinkWriterWriteSample(IntPtr writer, uint streamIndex, IntPtr sample)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)vtbl[6];
        return fn(writer, streamIndex, sample);
    }

    internal static int SinkWriterFinalize(IntPtr writer)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[11];
        return fn(writer);
    }

    internal static int SinkWriterGetServiceForStream(IntPtr writer, uint streamIndex, in Guid serviceGuid, in Guid riid, out IntPtr serviceObj)
    {
        IntPtr* vtbl = *(IntPtr**)writer;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, Guid*, IntPtr*, int>)vtbl[12];
        fixed (Guid* pService = &serviceGuid)
        fixed (Guid* pRiid = &riid)
        fixed (IntPtr* pOut = &serviceObj)
            return fn(writer, streamIndex, pService, pRiid, pOut);
    }

    // ICodecAPI slot 9 = SetValue (strmif.h line 4696)
    internal static int CodecApiSetUInt32(IntPtr codecApi, in Guid api, uint value)
    {
        IntPtr* vtbl = *(IntPtr**)codecApi;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT_I8*, int>)vtbl[9];
        var vnt = new PROPVARIANT_I8 { vt = 19 /* VT_UI4 */, uintVal = value };
        fixed (Guid* pApi = &api)
            return fn(codecApi, pApi, &vnt);
    }

    internal static int CodecApiSetBool(IntPtr codecApi, in Guid api, bool value)
    {
        IntPtr* vtbl = *(IntPtr**)codecApi;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT_I8*, int>)vtbl[9];
        var vnt = new PROPVARIANT_I8 { vt = 11 /* VT_BOOL */, boolVal = (short)(value ? -1 : 0) };
        fixed (Guid* pApi = &api)
            return fn(codecApi, pApi, &vnt);
    }
}
