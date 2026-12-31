using System;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.Graphics.Canvas;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.System.Power;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Provides the single canonical Win2D <see cref="CanvasDevice"/> shared across all Lumen lenses,
/// capture services, backdrop surfaces, and swapchains. On dual-GPU laptops where Windows still
/// binds <see cref="CanvasDevice.GetSharedDevice"/> to the display-driving integrated GPU despite
/// <c>UserGpuPreferences</c>, creates one dedicated Direct3D 11 device on the high-performance
/// discrete GPU via <c>IDXGIFactory6::EnumAdapterByGpuPreference</c>, with automatic fallback to
/// the shared device on power-saving mode, battery saver, or device loss.
/// </summary>
public static class LumenGraphicsDeviceProvider
{
    private const uint DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE = 2;
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
    private const uint D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;

    private static readonly Guid IidDxgiFactory6 = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
    private static readonly Guid IidDxgiAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    private static readonly object s_lock = new();
    private static CanvasDevice? s_customDevice;
    private static bool s_initialized;
    private static bool s_fellBackAfterLoss;
    private static IntPtr s_nativeD3dDevice;
    private static IntPtr s_nativeD3dContext;

    /// <summary>True when Win2D is currently executing on a dedicated discrete-GPU CanvasDevice.</summary>
    public static bool IsUsingDiscreteCustomDevice
    {
        get
        {
            lock (s_lock)
            {
                return s_customDevice != null && !s_fellBackAfterLoss;
            }
        }
    }

    public static bool IsSharedDevice(CanvasDevice device)
    {
        try
        {
            return ReferenceEquals(device, CanvasDevice.GetSharedDevice());
        }
        catch
        {
            return true;
        }
    }

    public static CanvasDevice GetDevice()
    {
        lock (s_lock)
        {
            if (s_customDevice != null && !s_fellBackAfterLoss)
            {
                return s_customDevice;
            }

            if (s_initialized)
            {
                return CanvasDevice.GetSharedDevice();
            }

            s_initialized = true;
            CanvasDevice shared = CanvasDevice.GetSharedDevice();
            ActiveDxgiAdapterInfo? sharedInfo = HardwareDetectionService.DetectActiveCanvasDeviceGpu(shared);
            ulong displayAdapterLuid = App.Services != null ? (AppServices.DisplayManager?.MonitorAdapterLuid ?? 0UL) : 0UL;
            GpuPreference pref = App.Services != null
                ? (AppServices.Settings?.Current?.PreferredGpu ?? GpuPreference.Auto)
                : GpuPreference.Auto;
            bool batterySaverOn = false;
            try { batterySaverOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

            if (!ShouldPreferDiscreteAdapter(
                    pref,
                    batterySaverOn,
                    displayAdapterLuid,
                    sharedInfo?.AdapterLuid ?? 0UL,
                    sharedInfo?.IsLowVramOrIntegrated ?? false))
            {
                return shared;
            }

            if (sharedInfo != null && !sharedInfo.IsLowVramOrIntegrated && !sharedInfo.IsSoftwareAdapter)
            {
                // Shared device is already on the discrete GPU.
                return shared;
            }

            CanvasDevice? created = TryCreateHighPerformanceCanvasDevice(
                sharedInfo?.AdapterLuid ?? 0UL,
                pref == GpuPreference.Auto ? displayAdapterLuid : 0UL);
            if (created != null)
            {
                created.DeviceLost += OnCustomDeviceLost;
                s_customDevice = created;
                return created;
            }

            return shared;
        }
    }

    public static void ResetForShutdown()
    {
        lock (s_lock)
        {
            if (s_customDevice != null)
            {
                try { s_customDevice.DeviceLost -= OnCustomDeviceLost; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                try { s_customDevice.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                s_customDevice = null;
            }
            if (s_nativeD3dContext != IntPtr.Zero)
            {
                Marshal.Release(s_nativeD3dContext);
                s_nativeD3dContext = IntPtr.Zero;
            }
            if (s_nativeD3dDevice != IntPtr.Zero)
            {
                Marshal.Release(s_nativeD3dDevice);
                s_nativeD3dDevice = IntPtr.Zero;
            }
            s_initialized = false;
            s_fellBackAfterLoss = false;
        }
    }

    /// <summary>
    /// In Auto mode, matches the display-driving adapter (MonitorAdapterLuid) so XAML, Win2D,
    /// RenderTargetBitmap, and DXGI output stay on the same GPU with zero cross-adapter PCIe copies.
    /// HighPerformance remains available as an explicit discrete-GPU override.
    /// </summary>
    internal static bool ShouldPreferDiscreteAdapter(
        GpuPreference pref,
        bool batterySaverOn,
        ulong displayAdapterLuid,
        ulong sharedAdapterLuid,
        bool sharedIsIntegratedOrLowVram)
    {
        if (pref == GpuPreference.PowerSaving)
        {
            return false;
        }
        if (pref == GpuPreference.HighPerformance)
        {
            return true;
        }
        if (batterySaverOn)
        {
            return false;
        }
        if (displayAdapterLuid != 0 && sharedAdapterLuid != 0)
        {
            if (sharedAdapterLuid == displayAdapterLuid)
            {
                return false;
            }
            return sharedIsIntegratedOrLowVram;
        }
        return false;
    }

    private static void OnCustomDeviceLost(CanvasDevice sender, object args)
    {
        lock (s_lock)
        {
            if (!ReferenceEquals(s_customDevice, sender))
            {
                return;
            }
            s_fellBackAfterLoss = true;
            try { sender.DeviceLost -= OnCustomDeviceLost; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            s_customDevice = null;
        }
        LumiereDiagnosticsLogger.Log("[LumenPerf.Gpu] Custom discrete CanvasDevice lost; falling back to CanvasDevice.GetSharedDevice().");
    }

    private static unsafe CanvasDevice? TryCreateHighPerformanceCanvasDevice(ulong sharedAdapterLuid, ulong requiredAdapterLuid = 0UL)
    {
        IntPtr pFactory = IntPtr.Zero;
        IntPtr pAdapter = IntPtr.Zero;
        IntPtr pD3dDevice = IntPtr.Zero;
        IntPtr pD3dContext = IntPtr.Zero;
        IntPtr pDxgiDevice = IntPtr.Zero;
        IntPtr pInspectableDevice = IntPtr.Zero;

        try
        {
            Guid iidFac6 = IidDxgiFactory6;
            int hr = CreateDXGIFactory2(0, in iidFac6, out pFactory);
            if (hr != 0 || pFactory == IntPtr.Zero)
            {
                return null;
            }

            // IDXGIFactory6::EnumAdapterByGpuPreference is vtable slot 29
            var enumByPref = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Guid*, IntPtr*, int>)(*(IntPtr**)pFactory)[29];
            Guid iidAdapter1 = IidDxgiAdapter1;
            for (uint i = 0; i < 4; i++)
            {
                IntPtr cand = IntPtr.Zero;
                if (enumByPref(pFactory, i, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, &iidAdapter1, &cand) != 0 || cand == IntPtr.Zero)
                {
                    break;
                }

                var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc1Native*, int>)(*(IntPtr**)cand)[10];
                DxgiAdapterDesc1Native desc = default;
                if (getDesc1(cand, &desc) == 0)
                {
                    bool isSoftware = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
                    string name = new string(desc.Description).TrimEnd('\0', ' ');
                    long vramMb = (long)(((ulong)desc.DedicatedVideoMemory) / (1024UL * 1024UL));
                    ulong luid = ((ulong)(uint)desc.LuidHigh << 32) | desc.LuidLow;
                    bool isLowOrIntegrated = HardwareDetectionService.ClassifyIsIntegratedOrLowVram(name, desc.VendorId, vramMb, isSoftware);

                    if (!isSoftware && !isLowOrIntegrated && luid != sharedAdapterLuid &&
                        (requiredAdapterLuid == 0UL || luid == requiredAdapterLuid))
                    {
                        pAdapter = cand;
                        break;
                    }
                }
                Marshal.Release(cand);
            }

            if (pAdapter == IntPtr.Zero)
            {
                return null;
            }

            int[] featureLevels = { 0xB100, 0xB000, 0xA100, 0xA000 }; // 11_1, 11_0, 10_1, 10_0
            fixed (int* pLevels = featureLevels)
            {
                hr = D3D11CreateDevice(
                    pAdapter,
                    D3D_DRIVER_TYPE_UNKNOWN,
                    IntPtr.Zero,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    pLevels,
                    (uint)featureLevels.Length,
                    D3D11_SDK_VERSION,
                    out pD3dDevice,
                    out _,
                    out pD3dContext);
            }

            if (hr != 0 || pD3dDevice == IntPtr.Zero || pD3dContext == IntPtr.Zero)
            {
                return null;
            }

            Guid iidDxgi = IidDxgiDevice;
            hr = Marshal.QueryInterface(pD3dDevice, in iidDxgi, out pDxgiDevice);
            if (hr != 0 || pDxgiDevice == IntPtr.Zero)
            {
                return null;
            }

            hr = CreateDirect3D11DeviceFromDXGIDevice(pDxgiDevice, out pInspectableDevice);
            if (hr != 0 || pInspectableDevice == IntPtr.Zero)
            {
                return null;
            }

            IDirect3DDevice d3dWinrtDevice = WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(pInspectableDevice);
            CanvasDevice canvasDevice = CanvasDevice.CreateFromDirect3D11Device(d3dWinrtDevice);
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(canvasDevice);

            // Hold native references alive for process lifetime (released in ResetForShutdown).
            s_nativeD3dDevice = pD3dDevice;
            s_nativeD3dContext = pD3dContext;
            pD3dDevice = IntPtr.Zero;
            pD3dContext = IntPtr.Zero;

            ActiveDxgiAdapterInfo? activeInfo = HardwareDetectionService.DetectActiveCanvasDeviceGpu(canvasDevice);
            LumiereDiagnosticsLogger.Log(
                $"[LumenPerf.Gpu] Bound dedicated discrete Win2D CanvasDevice: '{activeInfo?.Description ?? "unknown"}' vramMB={activeInfo?.DedicatedVideoMemoryMB ?? 0} luid=0x{activeInfo?.AdapterLuid ?? 0:X}");
            return canvasDevice;
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[LumenPerf.Gpu] Failed to create dedicated discrete CanvasDevice; using shared device: {ex.Message}");
            return null;
        }
        finally
        {
            if (pInspectableDevice != IntPtr.Zero) Marshal.Release(pInspectableDevice);
            if (pDxgiDevice != IntPtr.Zero) Marshal.Release(pDxgiDevice);
            if (pD3dContext != IntPtr.Zero) Marshal.Release(pD3dContext);
            if (pD3dDevice != IntPtr.Zero) Marshal.Release(pD3dDevice);
            if (pAdapter != IntPtr.Zero) Marshal.Release(pAdapter);
            if (pFactory != IntPtr.Zero) Marshal.Release(pFactory);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DxgiAdapterDesc1Native
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory2(uint flags, in Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern unsafe int D3D11CreateDevice(
        IntPtr pAdapter,
        uint driverType,
        IntPtr software,
        uint flags,
        int* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
