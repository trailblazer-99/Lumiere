using System;
using System.Runtime.InteropServices;
using static Lumiere.Infrastructure.Streaming.Transcoding.MediaFoundationInterop;
using static Lumiere.Infrastructure.Streaming.Transcoding.NvEncInterop;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// Hardware 10-bit HEVC Main10 HDR10/HLG encoder bound directly to an NVIDIA DXGI adapter via nvEncodeAPI64.dll.
/// Bypasses both the Windows Optimus MFT 0x8000FFFF failure and MFCreateFMPEG4MediaSink's 'HEVC' rejection.
/// </summary>
internal sealed unsafe class NvEncHevcMain10Encoder : IDisposable
{
    private readonly uint _apiVer;
    private readonly uint _width;
    private readonly uint _height;
    private readonly IntPtr _fnList;
    private readonly IntPtr _encoder;
    private readonly IntPtr _d3dDevice;
    private readonly IntPtr _d3dContext;
    private readonly IntPtr _inputTexture;
    private readonly IntPtr _registeredRes;
    private readonly IntPtr _mappedRes;
    private readonly IntPtr _bitstreamBuf;
    private readonly IntPtr _picParams;
    private readonly IntPtr _lockParams;
    private readonly IntPtr _videoDevice;
    private readonly IntPtr _videoContext;
    private IntPtr _videoProcessorEnum;
    private IntPtr _videoProcessor;
    private IntPtr _outputView;
    private uint _vpSrcW;
    private uint _vpSrcH;
    private uint _vpSrcFormat;
    private uint _frameIdx;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiAdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public uint SampleCount, SampleQuality;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11VideoProcessorContentDesc
    {
        public uint InputFrameFormat; // 0 = progressive
        public uint InputFrameRateNum, InputFrameRateDen;
        public uint InputWidth, InputHeight;
        public uint OutputFrameRateNum, OutputFrameRateDen;
        public uint OutputWidth, OutputHeight;
        public uint Usage; // 0 = playback
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11VideoProcessorOutputViewDesc
    {
        public uint ViewDimension; // 1 = TEXTURE2D
        public uint MipSlice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11VideoProcessorInputViewDesc
    {
        public uint FourCC;
        public uint ViewDimension; // 1 = TEXTURE2D
        public uint MipSlice;
        public uint ArraySlice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11VideoProcessorStream
    {
        public int Enable;
        public uint OutputIndex;
        public uint InputFrameOrField;
        public uint PastFrames;
        public uint FutureFrames;
        public IntPtr* ppPastSurfaces;
        public IntPtr pInputSurface;
        public IntPtr* ppFutureSurfaces;
        public IntPtr* ppPastSurfacesRight;
        public IntPtr pInputSurfaceRight;
        public IntPtr* ppFutureSurfacesRight;
    }

    public IntPtr D3dDevice => _d3dDevice;
    public bool IsHlg { get; }
    public string AdapterName { get; }

    private NvEncHevcMain10Encoder(
        uint apiVer,
        uint width,
        uint height,
        bool isHlg,
        string adapterName,
        IntPtr fnList,
        IntPtr encoder,
        IntPtr d3dDevice,
        IntPtr d3dContext,
        IntPtr inputTexture,
        IntPtr registeredRes,
        IntPtr mappedRes,
        IntPtr bitstreamBuf,
        IntPtr videoDevice,
        IntPtr videoContext)
    {
        _apiVer = apiVer;
        _width = width;
        _height = height;
        IsHlg = isHlg;
        AdapterName = adapterName;
        _fnList = fnList;
        _encoder = encoder;
        _d3dDevice = d3dDevice;
        _d3dContext = d3dContext;
        _inputTexture = inputTexture;
        _registeredRes = registeredRes;
        _mappedRes = mappedRes;
        _bitstreamBuf = bitstreamBuf;
        _videoDevice = videoDevice;
        _videoContext = videoContext;
        _picParams = Marshal.AllocHGlobal(4096);
        _lockParams = Marshal.AllocHGlobal(2048);
    }

    public static bool IsAvailable() => TryGetApi(out _, out _) && HasNvidiaDxgiAdapter();

    public static bool TryCreate(
        uint width,
        uint height,
        uint fpsNum,
        uint fpsDen,
        uint targetBitrateBps,
        uint gopLength,
        bool isHlg,
        out NvEncHevcMain10Encoder? encoder,
        out string errorReason)
    {
        encoder = null;
        errorReason = string.Empty;

        if (!TryGetApi(out uint apiVer, out IntPtr pCreate))
        {
            errorReason = "nvEncodeAPI64.dll v13+ not available";
            return false;
        }

        IntPtr nvAdapter = FindNvidiaAdapter(out string adapterName);
        if (nvAdapter == IntPtr.Zero)
        {
            errorReason = "No NVIDIA DXGI adapter found";
            return false;
        }

        IntPtr d3dDev = IntPtr.Zero;
        IntPtr d3dCtx = IntPtr.Zero;
        IntPtr fnList = IntPtr.Zero;
        IntPtr hEnc = IntPtr.Zero;
        IntPtr pTex = IntPtr.Zero;
        IntPtr regRes = IntPtr.Zero;
        IntPtr bsBuf = IntPtr.Zero;
        IntPtr mapped = IntPtr.Zero;
        IntPtr videoDev = IntPtr.Zero;
        IntPtr videoCtx = IntPtr.Zero;
        IntPtr openP = IntPtr.Zero;
        IntPtr presetCfg = IntPtr.Zero;
        IntPtr initP = IntPtr.Zero;
        IntPtr regP = IntPtr.Zero;
        IntPtr bsP = IntPtr.Zero;
        IntPtr mapP = IntPtr.Zero;

        try
        {
            int hrD = D3D11CreateDevice(nvAdapter, 0 /* UNKNOWN */, IntPtr.Zero, 0x820 /* VIDEO_SUPPORT | BGRA_SUPPORT */, IntPtr.Zero, 0, 7, out d3dDev, out _, out d3dCtx);
            if (hrD < 0 || d3dDev == IntPtr.Zero)
            {
                errorReason = $"D3D11CreateDevice(NV) failed 0x{hrD:X8}";
                return false;
            }

            if (Marshal.QueryInterface(d3dDev, in IID_ID3D10Multithread, out IntPtr mtPtr) >= 0 && mtPtr != IntPtr.Zero)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(IntPtr**)mtPtr)[5])(mtPtr, 1);
                Marshal.Release(mtPtr);
            }

            _ = Marshal.QueryInterface(d3dDev, in IID_ID3D11VideoDevice, out videoDev);
            _ = Marshal.QueryInterface(d3dCtx, in IID_ID3D11VideoContext, out videoCtx);

            fnList = Marshal.AllocHGlobal(4096);
            new Span<byte>((void*)fnList, 4096).Clear();
            WriteU32(fnList, 0, StructVer(apiVer, 2));
            int st = ((delegate* unmanaged[Stdcall]<IntPtr, int>)pCreate)(fnList);
            if (st != 0)
            {
                errorReason = $"NvEncodeAPICreateInstance status={st}";
                return false;
            }

            openP = Marshal.AllocHGlobal(2048);
            new Span<byte>((void*)openP, 2048).Clear();
            WriteU32(openP, 0, StructVer(apiVer, 1));
            WriteU32(openP, 4, 0); // NV_ENC_DEVICE_TYPE_DIRECTX
            WriteI64(openP, 8, (long)d3dDev);
            WriteU32(openP, 24, apiVer);
            st = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)ReadSlot(fnList, SlotOpenEncodeSessionEx))(openP, &hEnc);
            if (st != 0 || hEnc == IntPtr.Zero)
            {
                errorReason = $"nvEncOpenEncodeSessionEx status={st}";
                return false;
            }

            presetCfg = Marshal.AllocHGlobal(8192);
            new Span<byte>((void*)presetCfg, 8192).Clear();
            WriteU32(presetCfg, 0, StructVer(apiVer, 5) | (1u << 31));
            WriteU32(presetCfg, 8, StructVer(apiVer, 9) | (1u << 31));
            st = ((delegate* unmanaged[Stdcall]<IntPtr, Guid, Guid, uint, IntPtr, int>)ReadSlot(fnList, SlotGetEncodePresetConfigEx))(
                hEnc, NvEncCodecHevcGuid, NvEncPresetP3Guid, NvEncTuningInfoLowLatency, presetCfg);
            if (st != 0)
            {
                errorReason = $"nvEncGetEncodePresetConfigEx status={st}";
                return false;
            }

            uint safeFpsNum = fpsNum > 0 ? fpsNum : 24000u;
            uint safeFpsDen = fpsDen > 0 ? fpsDen : 1001u;
            uint safeGop = Math.Clamp(gopLength, 15u, 120u);
            uint avgBitrate = Math.Clamp(targetBitrateBps, 2_000_000u, 80_000_000u);
            uint maxBitrate = (uint)Math.Min(100_000_000UL, (ulong)(avgBitrate * 1.4));

            IntPtr cfg = presetCfg + 8;
            WriteGuid(cfg, 4, in NvEncHevcProfileMain10Guid);
            WriteU32(cfg, 20, safeGop);
            WriteU32(cfg, 24, 1); // IPP (zero B-frame reorder delay for smooth live segments)
            WriteU32(cfg, 40 + 4, NvEncRcModeVbr);
            WriteU32(cfg, 40 + 20, avgBitrate);
            WriteU32(cfg, 40 + 24, maxBitrate);

            uint hevcBf = (uint)Marshal.ReadInt32(cfg, 168 + 16);
            hevcBf |= (1u << 7);  // repeatSPSPPS
            hevcBf &= ~(3u << 9);
            hevcBf |= (1u << 9);  // chromaFormatIDC = 1 (4:2:0)
            WriteU32(cfg, 168 + 16, hevcBf);
            WriteU32(cfg, 168 + 20, safeGop);

            // VUI BT.2020 + ST 2084 PQ (16) or ARIB STD-B67 HLG (18) + BT.2020 NCL (9) limited swing.
            int vui = 168 + 64;
            WriteU32(cfg, vui + 8, 1);
            WriteU32(cfg, vui + 12, 5); // unspecified
            WriteU32(cfg, vui + 16, 0); // limited range
            WriteU32(cfg, vui + 20, 1); // colourDescriptionPresentFlag
            WriteU32(cfg, vui + 24, NvEncVuiColorPrimariesBt2020);
            WriteU32(cfg, vui + 28, isHlg ? NvEncVuiTransferHlg : NvEncVuiTransferPq);
            WriteU32(cfg, vui + 32, NvEncVuiMatrixBt2020Ncl);

            WriteU32(cfg, 168 + 200, NvEncBitDepth10); // outputBitDepth
            WriteU32(cfg, 168 + 204, NvEncBitDepth10); // inputBitDepth

            initP = Marshal.AllocHGlobal(4096);
            new Span<byte>((void*)initP, 4096).Clear();
            WriteU32(initP, 0, StructVer(apiVer, 7) | (1u << 31));
            WriteGuid(initP, 4, in NvEncCodecHevcGuid);
            WriteGuid(initP, 20, in NvEncPresetP3Guid);
            WriteU32(initP, 36, width);
            WriteU32(initP, 40, height);
            WriteU32(initP, 44, width);
            WriteU32(initP, 48, height);
            WriteU32(initP, 52, safeFpsNum);
            WriteU32(initP, 56, safeFpsDen);
            WriteU32(initP, 64, 1); // enablePTD
            WriteI64(initP, 88, (long)cfg);
            WriteU32(initP, 96, width);
            WriteU32(initP, 100, height);
            WriteU32(initP, 136, NvEncTuningInfoLowLatency);

            st = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotInitializeEncoder))(hEnc, initP);
            if (st != 0)
            {
                errorReason = $"nvEncInitializeEncoder status={st} ({GetLastError(fnList, hEnc)})";
                return false;
            }

            // Allocate GPU P010 input surface with RENDER_TARGET so D3D11 VideoProcessorBlt can scale straight into it.
            var texDesc = new D3D11Texture2DDesc
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormatP010,
                SampleCount = 1,
                Usage = 0, // DEFAULT
                BindFlags = 0x20 /* RENDER_TARGET */
            };
            int hrTex = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, IntPtr, IntPtr*, int>)(*(IntPtr**)d3dDev)[5])(d3dDev, &texDesc, IntPtr.Zero, &pTex);
            if (hrTex < 0 || pTex == IntPtr.Zero)
            {
                texDesc.BindFlags = 0;
                hrTex = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, IntPtr, IntPtr*, int>)(*(IntPtr**)d3dDev)[5])(d3dDev, &texDesc, IntPtr.Zero, &pTex);
                if (hrTex < 0 || pTex == IntPtr.Zero)
                {
                    errorReason = $"CreateTexture2D(P010) failed 0x{hrTex:X8}";
                    return false;
                }
            }

            regP = Marshal.AllocHGlobal(2048);
            new Span<byte>((void*)regP, 2048).Clear();
            WriteU32(regP, 0, StructVer(apiVer, 5));
            WriteU32(regP, 8, width);
            WriteU32(regP, 12, height);
            WriteI64(regP, 24, (long)pTex);
            WriteU32(regP, 40, NvEncBufferFormatYuv420_10Bit);
            st = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotRegisterResource))(hEnc, regP);
            regRes = Marshal.ReadIntPtr(regP, 32);
            if (st != 0 || regRes == IntPtr.Zero)
            {
                errorReason = $"nvEncRegisterResource status={st}";
                return false;
            }

            bsP = Marshal.AllocHGlobal(1024);
            new Span<byte>((void*)bsP, 1024).Clear();
            WriteU32(bsP, 0, StructVer(apiVer, 1));
            st = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotCreateBitstreamBuffer))(hEnc, bsP);
            bsBuf = Marshal.ReadIntPtr(bsP, 16);
            if (st != 0 || bsBuf == IntPtr.Zero)
            {
                errorReason = $"nvEncCreateBitstreamBuffer status={st}";
                return false;
            }

            mapP = Marshal.AllocHGlobal(2048);
            new Span<byte>((void*)mapP, 2048).Clear();
            WriteU32(mapP, 0, StructVer(apiVer, 4));
            WriteI64(mapP, 16, (long)regRes);
            st = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotMapInputResource))(hEnc, mapP);
            mapped = Marshal.ReadIntPtr(mapP, 24);
            if (st != 0 || mapped == IntPtr.Zero)
            {
                errorReason = $"nvEncMapInputResource status={st}";
                return false;
            }

            encoder = new NvEncHevcMain10Encoder(
                apiVer, width, height, isHlg, adapterName,
                fnList, hEnc, d3dDev, d3dCtx, pTex, regRes, mapped, bsBuf, videoDev, videoCtx);
            // Ownership transferred to encoder instance.
            fnList = hEnc = d3dDev = d3dCtx = pTex = regRes = mapped = bsBuf = videoDev = videoCtx = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (openP != IntPtr.Zero) Marshal.FreeHGlobal(openP);
            if (presetCfg != IntPtr.Zero) Marshal.FreeHGlobal(presetCfg);
            if (initP != IntPtr.Zero) Marshal.FreeHGlobal(initP);
            if (regP != IntPtr.Zero) Marshal.FreeHGlobal(regP);
            if (bsP != IntPtr.Zero) Marshal.FreeHGlobal(bsP);
            if (mapP != IntPtr.Zero) Marshal.FreeHGlobal(mapP);
            if (mapped != IntPtr.Zero && hEnc != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotUnmapInputResource))(hEnc, mapped);
            if (bsBuf != IntPtr.Zero && hEnc != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotDestroyBitstreamBuffer))(hEnc, bsBuf);
            if (regRes != IntPtr.Zero && hEnc != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(fnList, SlotUnregisterResource))(hEnc, regRes);
            if (hEnc != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, int>)ReadSlot(fnList, SlotDestroyEncoder))(hEnc);
            if (fnList != IntPtr.Zero) Marshal.FreeHGlobal(fnList);
            SafeRelease(ref pTex);
            SafeRelease(ref videoCtx);
            SafeRelease(ref videoDev);
            SafeRelease(ref d3dCtx);
            SafeRelease(ref d3dDev);
            SafeRelease(ref nvAdapter);
        }
    }

    public bool TryCopyAndEncodeSample(
        IntPtr sourceSample,
        long timestamp100Ns,
        long duration100Ns,
        bool forceKeyFrame,
        out byte[] annexBBytes,
        out bool isKeyFrame,
        uint visibleSourceWidth = 0,
        uint visibleSourceHeight = 0)
    {
        annexBBytes = Array.Empty<byte>();
        isKeyFrame = false;

        if (!CopySampleIntoInputTexture(sourceSample, visibleSourceWidth, visibleSourceHeight))
        {
            return false;
        }

        new Span<byte>((void*)_picParams, 4096).Clear();
        WriteU32(_picParams, 0, StructVer(_apiVer, 7) | (1u << 31));
        WriteU32(_picParams, 4, _width);
        WriteU32(_picParams, 8, _height);
        WriteU32(_picParams, 12, _width);
        WriteU32(_picParams, 16, forceKeyFrame ? (NvEncPicFlagForceIdr | NvEncPicFlagOutputSpsPps) : 0u);
        WriteU32(_picParams, 20, _frameIdx++);
        WriteI64(_picParams, 24, timestamp100Ns);
        WriteI64(_picParams, 32, duration100Ns > 0 ? duration100Ns : 417083L);
        WriteI64(_picParams, 40, (long)_mappedRes);
        WriteI64(_picParams, 48, (long)_bitstreamBuf);
        WriteU32(_picParams, 64, NvEncBufferFormatYuv420_10Bit);
        WriteU32(_picParams, 68, NvEncPicStructFrame);

        int encSt = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotEncodePicture))(_encoder, _picParams);
        if (encSt != 0)
        {
            return false;
        }

        new Span<byte>((void*)_lockParams, 2048).Clear();
        WriteU32(_lockParams, 0, StructVer(_apiVer, 2) | (1u << 31));
        WriteI64(_lockParams, 8, (long)_bitstreamBuf);
        int lockSt = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotLockBitstream))(_encoder, _lockParams);
        if (lockSt != 0)
        {
            return false;
        }

        try
        {
            uint bsSize = (uint)Marshal.ReadInt32(_lockParams, 36);
            IntPtr bsPtr = Marshal.ReadIntPtr(_lockParams, 56);
            uint picType = (uint)Marshal.ReadInt32(_lockParams, 64);
            if (bsSize == 0 || bsPtr == IntPtr.Zero)
            {
                return false;
            }

            annexBBytes = new byte[bsSize];
            Marshal.Copy(bsPtr, annexBBytes, 0, (int)bsSize);
            isKeyFrame = picType is 2u or 3u; // I or IDR
            return true;
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotUnlockBitstream))(_encoder, _bitstreamBuf);
        }
    }

    private bool CopySampleIntoInputTexture(IntPtr sample, uint visibleSourceWidth, uint visibleSourceHeight)
    {
        if (SampleGetBufferByIndex(sample, 0, out IntPtr buffer) < 0 || buffer == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            // Fast path: zero-copy GPU texture -> NVENC registered P010 texture inside GTX 1650 Ti VRAM.
            if (Marshal.QueryInterface(buffer, in IID_IMFDXGIBuffer, out IntPtr dxgiBuf) >= 0 && dxgiBuf != IntPtr.Zero)
            {
                try
                {
                    if (DxgiBufferGetResource(dxgiBuf, in IID_ID3D11Texture2D, out IntPtr srcTex) >= 0 && srcTex != IntPtr.Zero)
                    {
                        try
                        {
                            DxgiBufferGetSubresourceIndex(dxgiBuf, out uint subIdx);
                            D3D11Texture2DDesc srcDesc = default;
                            ((delegate* unmanaged[Stdcall]<IntPtr, D3D11Texture2DDesc*, void>)(*(IntPtr**)srcTex)[10])(srcTex, &srcDesc);

                            uint cropW = visibleSourceWidth > 0 && visibleSourceWidth <= srcDesc.Width ? visibleSourceWidth : srcDesc.Width;
                            uint cropH = visibleSourceHeight > 0 && visibleSourceHeight <= srcDesc.Height ? visibleSourceHeight : srcDesc.Height;

                            if (cropW == _width && cropH == _height && srcDesc.Format == DxgiFormatP010)
                            {
                                var box = new D3D11Box { Left = 0, Top = 0, Front = 0, Right = _width, Bottom = _height, Back = 1 };
                                // ID3D11DeviceContext::CopySubresourceRegion is slot 46
                                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11Box*, void>)(*(IntPtr**)_d3dContext)[46])(
                                    _d3dContext, _inputTexture, 0, 0, 0, 0, srcTex, subIdx, &box);
                                return true;
                            }

                            if (TryVideoProcessorBlt(srcTex, subIdx, srcDesc.Width, srcDesc.Height, cropW, cropH, srcDesc.Format))
                            {
                                return true;
                            }
                        }
                        finally
                        {
                            SafeRelease(ref srcTex);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(dxgiBuf);
                }
            }

            // CPU fallback (software-decoded P010 buffer): upload directly when matching dimensions.
            if (BufferLock(buffer, out IntPtr srcData, out _, out uint curLen) >= 0 && srcData != IntPtr.Zero)
            {
                try
                {
                    uint expectedMinBytes = _width * _height * 3u; // P010 = 2 bytes/Y + 1 byte/UV avg (3 bytes/px)
                    if (curLen >= expectedMinBytes)
                    {
                        // ID3D11DeviceContext::UpdateSubresource is slot 48
                        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11Box*, IntPtr, uint, uint, void>)(*(IntPtr**)_d3dContext)[48])(
                            _d3dContext, _inputTexture, 0, null, srcData, _width * 2u, curLen);
                        return true;
                    }
                }
                finally
                {
                    BufferUnlock(buffer);
                }
            }

            return false;
        }
        finally
        {
            SafeRelease(ref buffer);
        }
    }

    private bool TryVideoProcessorBlt(IntPtr srcTex, uint subIdx, uint srcW, uint srcH, uint cropW, uint cropH, uint srcFormat)
    {
        if (_videoDevice == IntPtr.Zero || _videoContext == IntPtr.Zero)
        {
            return false;
        }

        if (_videoProcessor == IntPtr.Zero || _vpSrcW != srcW || _vpSrcH != srcH || _vpSrcFormat != srcFormat)
        {
            SafeRelease(ref _outputView);
            SafeRelease(ref _videoProcessor);
            SafeRelease(ref _videoProcessorEnum);

            var contentDesc = new D3D11VideoProcessorContentDesc
            {
                InputFrameFormat = 0,
                InputFrameRateNum = 24000,
                InputFrameRateDen = 1001,
                InputWidth = srcW,
                InputHeight = srcH,
                OutputFrameRateNum = 24000,
                OutputFrameRateDen = 1001,
                OutputWidth = _width,
                OutputHeight = _height,
                Usage = 0
            };

            // ID3D11VideoDevice verified slots (d3d11.h): CreateVideoProcessor=4, CreateVideoProcessorOutputView=9, CreateVideoProcessorEnumerator=10
            IntPtr vpEnum = IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, D3D11VideoProcessorContentDesc*, IntPtr*, int>)(*(IntPtr**)_videoDevice)[10])(_videoDevice, &contentDesc, &vpEnum) < 0 || vpEnum == IntPtr.Zero)
            {
                return false;
            }

            IntPtr vp = IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr*, int>)(*(IntPtr**)_videoDevice)[4])(_videoDevice, vpEnum, 0, &vp) < 0 || vp == IntPtr.Zero)
            {
                Marshal.Release(vpEnum);
                return false;
            }

            var ovDesc = new D3D11VideoProcessorOutputViewDesc { ViewDimension = 1, MipSlice = 0 };
            IntPtr ov = IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, D3D11VideoProcessorOutputViewDesc*, IntPtr*, int>)(*(IntPtr**)_videoDevice)[9])(_videoDevice, _inputTexture, vpEnum, &ovDesc, &ov) < 0 || ov == IntPtr.Zero)
            {
                Marshal.Release(vp);
                Marshal.Release(vpEnum);
                return false;
            }

            _videoProcessorEnum = vpEnum;
            _videoProcessor = vp;
            _outputView = ov;
            _vpSrcW = srcW;
            _vpSrcH = srcH;
            _vpSrcFormat = srcFormat;
        }

        // Crop decoder alignment padding (e.g. 3840x2176 -> 3840x2160) so scaled HDR10 output never shows a bottom green bar.
        var srcRect = new NativeRect { Left = 0, Top = 0, Right = (int)cropW, Bottom = (int)cropH };
        var dstRect = new NativeRect { Left = 0, Top = 0, Right = (int)_width, Bottom = (int)_height };
        // ID3D11VideoContext verified slots (d3d11.h): VideoProcessorSetOutputTargetRect=13, VideoProcessorSetStreamSourceRect=30
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, NativeRect*, void>)(*(IntPtr**)_videoContext)[13])(_videoContext, _videoProcessor, 1, &dstRect);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, NativeRect*, void>)(*(IntPtr**)_videoContext)[30])(_videoContext, _videoProcessor, 0, 1, &srcRect);

        var ivDesc = new D3D11VideoProcessorInputViewDesc { FourCC = 0, ViewDimension = 1, MipSlice = 0, ArraySlice = subIdx };
        IntPtr iv = IntPtr.Zero;
        // ID3D11VideoDevice::CreateVideoProcessorInputView = slot 8 (verified d3d11.h)
        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, D3D11VideoProcessorInputViewDesc*, IntPtr*, int>)(*(IntPtr**)_videoDevice)[8])(_videoDevice, srcTex, _videoProcessorEnum, &ivDesc, &iv) < 0 || iv == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            var stream = new D3D11VideoProcessorStream { Enable = 1, pInputSurface = iv };
            // ID3D11VideoContext::VideoProcessorBlt = slot 53 (verified d3d11.h)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, uint, D3D11VideoProcessorStream*, int>)(*(IntPtr**)_videoContext)[53])(
                _videoContext, _videoProcessor, _outputView, 0, 1, &stream);
            return hr >= 0;
        }
        finally
        {
            Marshal.Release(iv);
        }
    }

    private static bool HasNvidiaDxgiAdapter()
    {
        IntPtr adapter = FindNvidiaAdapter(out _);
        if (adapter == IntPtr.Zero)
        {
            return false;
        }
        Marshal.Release(adapter);
        return true;
    }

    private static IntPtr FindNvidiaAdapter(out string adapterName)
    {
        adapterName = "NVIDIA GPU";
        IntPtr factory = IntPtr.Zero;
        try
        {
            if (CreateDXGIFactory1(in IID_IDXGIFactory1, out factory) < 0 || factory == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[12];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter = IntPtr.Zero;
                if (enumAdapters1(factory, i, &adapter) < 0 || adapter == IntPtr.Zero)
                {
                    break;
                }

                DxgiAdapterDesc1 desc = default;
                if (((delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc1*, int>)(*(IntPtr**)adapter)[10])(adapter, &desc) >= 0 &&
                    desc.VendorId == NvidiaVendorId)
                {
                    adapterName = new string(desc.Description).TrimEnd('\0', ' ');
                    return adapter;
                }

                Marshal.Release(adapter);
            }
        }
        catch { }
        finally
        {
            SafeRelease(ref factory);
        }

        return IntPtr.Zero;
    }

    private static string GetLastError(IntPtr fnList, IntPtr encoder)
    {
        try
        {
            IntPtr p = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)ReadSlot(fnList, SlotGetLastErrorString))(encoder);
            return p != IntPtr.Zero ? (Marshal.PtrToStringAnsi(p) ?? string.Empty) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_mappedRes != IntPtr.Zero && _encoder != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotUnmapInputResource))(_encoder, _mappedRes);
        if (_bitstreamBuf != IntPtr.Zero && _encoder != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotDestroyBitstreamBuffer))(_encoder, _bitstreamBuf);
        if (_registeredRes != IntPtr.Zero && _encoder != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)ReadSlot(_fnList, SlotUnregisterResource))(_encoder, _registeredRes);
        if (_encoder != IntPtr.Zero)
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)ReadSlot(_fnList, SlotDestroyEncoder))(_encoder);

        Marshal.FreeHGlobal(_picParams);
        Marshal.FreeHGlobal(_lockParams);
        Marshal.FreeHGlobal(_fnList);

        IntPtr ov = _outputView, vp = _videoProcessor, vpEnum = _videoProcessorEnum, tex = _inputTexture;
        IntPtr vCtx = _videoContext, vDev = _videoDevice, ctx = _d3dContext, dev = _d3dDevice;
        SafeRelease(ref ov);
        SafeRelease(ref vp);
        SafeRelease(ref vpEnum);
        SafeRelease(ref tex);
        SafeRelease(ref vCtx);
        SafeRelease(ref vDev);
        SafeRelease(ref ctx);
        SafeRelease(ref dev);
    }
}
