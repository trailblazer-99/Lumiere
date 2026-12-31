using System;
using System.Runtime.InteropServices;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// Dynamic loader and SDK v13.x-verified binary layout constants for nvEncodeAPI64.dll.
/// Isolated strictly so non-NVIDIA hosts, older drivers, or missing DLLs degrade cleanly with zero exceptions.
/// </summary>
internal static unsafe class NvEncInterop
{
    internal const uint NvidiaVendorId = 0x10DE;
    internal const uint DxgiFormatP010 = 104;
    internal const uint NvEncBufferFormatYuv420_10Bit = 0x00010000;
    internal const uint NvEncPicFlagForceIdr = 0x2;
    internal const uint NvEncPicFlagOutputSpsPps = 0x4;
    internal const uint NvEncPicFlagEos = 0x8;
    internal const uint NvEncPicStructFrame = 0x01;
    internal const uint NvEncTuningInfoLowLatency = 2;
    internal const uint NvEncRcModeVbr = 1;
    internal const uint NvEncBitDepth10 = 10;
    internal const uint NvEncVuiColorPrimariesBt2020 = 9;
    internal const uint NvEncVuiTransferPq = 16;
    internal const uint NvEncVuiTransferHlg = 18;
    internal const uint NvEncVuiMatrixBt2020Ncl = 9;

    internal static readonly Guid NvEncCodecHevcGuid = new("790cdc88-4522-4d7b-9425-bda9975f7603");
    internal static readonly Guid NvEncHevcProfileMain10Guid = new("fa4d2b6c-3a5b-411a-8018-0a3f5e3c9be5");
    internal static readonly Guid NvEncPresetP3Guid = new("36850110-3a07-441f-94d5-3670631f91f6");

    // Verified function-pointer slot indices from NV_ENCODE_API_FUNCTION_LIST (nvEncodeAPI.h v13.1, offset = 8 + slot * 8).
    internal const int SlotInitializeEncoder = 11;
    internal const int SlotCreateBitstreamBuffer = 14;
    internal const int SlotDestroyBitstreamBuffer = 15;
    internal const int SlotEncodePicture = 16;
    internal const int SlotLockBitstream = 17;
    internal const int SlotUnlockBitstream = 18;
    internal const int SlotMapInputResource = 25;
    internal const int SlotUnmapInputResource = 26;
    internal const int SlotDestroyEncoder = 27;
    internal const int SlotOpenEncodeSessionEx = 29;
    internal const int SlotRegisterResource = 30;
    internal const int SlotUnregisterResource = 31;
    internal const int SlotGetLastErrorString = 37;
    internal const int SlotGetEncodePresetConfigEx = 39;

    private static readonly object InitLock = new();
    private static bool s_probed;
    private static bool s_available;
    private static uint s_apiVersion;
    private static IntPtr s_createInstanceFn;

    internal static uint StructVer(uint apiVer, uint ver) => apiVer | (ver << 16) | (0x7u << 28);

    internal static bool TryGetApi(out uint apiVersion, out IntPtr createInstanceFn)
    {
        if (!s_probed)
        {
            lock (InitLock)
            {
                if (!s_probed)
                {
                    ProbeInternal();
                    s_probed = true;
                }
            }
        }

        apiVersion = s_apiVersion;
        createInstanceFn = s_createInstanceFn;
        return s_available;
    }

    private static void ProbeInternal()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (!NativeLibrary.TryLoad("nvEncodeAPI64.dll", out IntPtr lib) || lib == IntPtr.Zero)
            {
                return;
            }

            if (!NativeLibrary.TryGetExport(lib, "NvEncodeAPIGetMaxSupportedVersion", out IntPtr pMaxVer) ||
                !NativeLibrary.TryGetExport(lib, "NvEncodeAPICreateInstance", out IntPtr pCreate))
            {
                return;
            }

            uint maxVer = 0;
            int st = ((delegate* unmanaged[Stdcall]<uint*, int>)pMaxVer)(&maxVer);
            if (st != 0)
            {
                return;
            }

            uint maxMajor = maxVer >> 4;
            uint maxMinor = maxVer & 0xF;
            // Require driver support for NVENC v13.x so our exact v13 struct layouts match verbatim.
            if (maxMajor < 13)
            {
                return;
            }

            s_apiVersion = 13u | (Math.Min(maxMinor, 1u) << 24);
            s_createInstanceFn = pCreate;
            s_available = true;
        }
        catch
        {
            s_available = false;
        }
    }

    internal static void WriteU32(IntPtr ptr, int offset, uint value) =>
        Marshal.WriteInt32(ptr, offset, unchecked((int)value));

    internal static void WriteI64(IntPtr ptr, int offset, long value) =>
        Marshal.WriteInt64(ptr, offset, value);

    internal static void WriteGuid(IntPtr ptr, int offset, in Guid guid)
    {
        Span<byte> buf = stackalloc byte[16];
        guid.TryWriteBytes(buf);
        Marshal.Copy(buf.ToArray(), 0, ptr + offset, 16);
    }

    internal static IntPtr ReadSlot(IntPtr fnList, int slotIndex) =>
        Marshal.ReadIntPtr(fnList, 8 + slotIndex * 8);
}
