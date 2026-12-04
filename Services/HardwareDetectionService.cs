using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services;

public enum GpuType
{
    Integrated,
    Discrete,
    Unknown
}

public sealed record ActiveDxgiAdapterInfo(
    string Description,
    uint VendorId,
    long DedicatedVideoMemoryMB,
    bool IsSoftwareAdapter,
    bool IsLowVramOrIntegrated);

public sealed class GpuDeviceInfo
{
    public string Name { get; set; } = string.Empty;
    public GpuType Type { get; set; } = GpuType.Unknown;
    public long DedicatedMemoryMB { get; set; }
    public string DriverVersion { get; set; } = string.Empty;
    public string DisplayLabel => $"{Name} ({Type}{(DedicatedMemoryMB > 0 ? $", {DedicatedMemoryMB} MB" : "")})";
}

public sealed class GpuEnvironmentInfo
{
    public bool HasDualGpu => AvailableGpus.Count > 1;
    public List<GpuDeviceInfo> AvailableGpus { get; set; } = [];
    public GpuDeviceInfo? IntegratedGpu => AvailableGpus.FirstOrDefault(g => g.Type == GpuType.Integrated);
    public GpuDeviceInfo? DiscreteGpu => AvailableGpus.FirstOrDefault(g => g.Type == GpuType.Discrete);
    public string Summary => HasDualGpu
        ? $"Dual GPU ({string.Join(" + ", AvailableGpus.Select(g => g.Name))})"
        : AvailableGpus.Count == 1 ? AvailableGpus[0].Name : "Standard Video Adapter";
}

public class HardwareAnalysisResult
{
    public bool SupportsLocalAi { get; set; }
    public string GpuName { get; set; } = string.Empty;
    public long TotalPhysicalMemoryMB { get; set; }
    public GpuEnvironmentInfo GpuEnvironment { get; set; } = new();
}

public static class HardwareDetectionService
{
    private static GpuEnvironmentInfo? _cachedGpuInfo;
    private static readonly object _cacheLock = new();
    private static readonly ConditionalWeakTable<object, ActiveDxgiAdapterInfo> ActiveAdapterCache = new();
    private static readonly Guid IidDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidDxgiAdapter1 = new("29038F61-3839-4626-91FD-086879011A05");

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DxgiAdapterDesc1Native
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    /// <summary>
    /// Inspects the actual DXGI adapter backing a Win2D CanvasDevice so quality/VRAM scaling matches
    /// the GPU really executing frame copies and shaders rather than assuming WMI discrete hardware.
    /// </summary>
    public static unsafe ActiveDxgiAdapterInfo? DetectActiveCanvasDeviceGpu(object? canvasDevice)
    {
        if (canvasDevice == null)
        {
            return null;
        }

        if (ActiveAdapterCache.TryGetValue(canvasDevice, out var cached))
        {
            return cached;
        }

        try
        {
            if (canvasDevice is not WinRT.IWinRTObject winrtObj)
            {
                return null;
            }

            var nativeObj = winrtObj.NativeObject;
            IntPtr pUnknown = nativeObj?.ThisPtr ?? IntPtr.Zero;
            if (pUnknown == IntPtr.Zero)
            {
                return null;
            }

            Guid iidAccess = IidDxgiInterfaceAccess;
            if (Marshal.QueryInterface(pUnknown, in iidAccess, out IntPtr pAccess) != 0 || pAccess == IntPtr.Zero)
            {
                GC.KeepAlive(nativeObj);
                return null;
            }

            try
            {
                IntPtr* vtblAccess = *(IntPtr**)pAccess;
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtblAccess[3];
                Guid iidDxgiDev = IidDxgiDevice;
                IntPtr pDxgiDev = IntPtr.Zero;
                if (getInterface(pAccess, &iidDxgiDev, &pDxgiDev) != 0 || pDxgiDev == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    IntPtr* vtblDev = *(IntPtr**)pDxgiDev;
                    // IDXGIDevice::GetAdapter is slot 7 (IUnknown 0..2, IDXGIObject 3..6)
                    var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtblDev[7];
                    IntPtr pAdapter = IntPtr.Zero;
                    if (getAdapter(pDxgiDev, &pAdapter) != 0 || pAdapter == IntPtr.Zero)
                    {
                        return null;
                    }

                    try
                    {
                        Guid iidAdapter1 = IidDxgiAdapter1;
                        if (Marshal.QueryInterface(pAdapter, in iidAdapter1, out IntPtr pAdapter1) != 0 || pAdapter1 == IntPtr.Zero)
                        {
                            return null;
                        }

                        try
                        {
                            IntPtr* vtblAdapter1 = *(IntPtr**)pAdapter1;
                            // IDXGIAdapter1::GetDesc1 is slot 10 (+EnumOutputs, GetDesc, CheckInterfaceSupport)
                            var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc1Native*, int>)vtblAdapter1[10];
                            DxgiAdapterDesc1Native desc = default;
                            if (getDesc1(pAdapter1, &desc) < 0)
                            {
                                return null;
                            }

                            string name = new string(desc.Description).TrimEnd('\0', ' ');
                            long vramMb = (long)(((ulong)desc.DedicatedVideoMemory) / (1024UL * 1024UL));
                            bool isSoftware = (desc.Flags & 2u) != 0; // DXGI_ADAPTER_FLAG_SOFTWARE
                            bool isLowVramOrIntegrated = isSoftware ||
                                vramMb < 2048 ||
                                (desc.VendorId == 0x8086 && vramMb < 3500) ||
                                (desc.VendorId == 0x1002 && vramMb < 2048);

                            var info = new ActiveDxgiAdapterInfo(name, desc.VendorId, vramMb, isSoftware, isLowVramOrIntegrated);
                            ActiveAdapterCache.AddOrUpdate(canvasDevice, info);
                            return info;
                        }
                        finally
                        {
                            Marshal.Release(pAdapter1);
                        }
                    }
                    finally
                    {
                        Marshal.Release(pAdapter);
                    }
                }
                finally
                {
                    Marshal.Release(pDxgiDev);
                }
            }
            finally
            {
                Marshal.Release(pAccess);
                GC.KeepAlive(nativeObj);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Analyzes the hardware to determine if it meets the requirements for local AI (Ollama).
    /// Typically requires a dedicated GPU or at least 16GB of RAM.
    /// </summary>
    public static async Task<HardwareAnalysisResult> AnalyzeHardwareAsync()
    {
        return await Task.Run(async () =>
        {
            var result = new HardwareAnalysisResult();

            try
            {
                // Check RAM
                using (var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                using (var coll = searcher.Get())
                {
                    foreach (var item in coll)
                    {
                        using (item)
                        {
                            if (item["TotalPhysicalMemory"] != null && long.TryParse(item["TotalPhysicalMemory"].ToString(), out long bytes))
                            {
                                result.TotalPhysicalMemoryMB = bytes / (1024 * 1024);
                            }
                        }
                    }
                }

                // Check GPUs and multi-GPU environment
                var gpuEnv = await DetectGpuEnvironmentAsync();
                result.GpuEnvironment = gpuEnv;

                bool hasDedicatedGpu = gpuEnv.DiscreteGpu != null;
                result.GpuName = gpuEnv.DiscreteGpu?.Name ?? gpuEnv.IntegratedGpu?.Name ?? string.Empty;

                // AI is supported if they have a dedicated GPU OR they have >= 16GB RAM for CPU inference
                result.SupportsLocalAi = hasDedicatedGpu || result.TotalPhysicalMemoryMB >= 15000;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HardwareDetection] WMI query failed: {ex.Message}");
                // Fallback: assume false if we can't detect
                result.SupportsLocalAi = false;
            }

            return result;
        });
    }

    /// <summary>
    /// Enumerates all active video controllers, classifying them into Integrated and Discrete GPUs.
    /// </summary>
    public static async Task<GpuEnvironmentInfo> DetectGpuEnvironmentAsync(bool forceRefresh = false)
    {
        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_cachedGpuInfo != null) return _cachedGpuInfo;
            }
        }

        return await Task.Run(() =>
        {
            var env = new GpuEnvironmentInfo();

            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM, DriverVersion FROM Win32_VideoController");
                using var coll = searcher.Get();

                foreach (var item in coll)
                {
                    using (item)
                    {
                        string name = item["Name"]?.ToString()?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        long ramMb = 0;
                        if (item["AdapterRAM"] != null && long.TryParse(item["AdapterRAM"].ToString(), out long bytes))
                        {
                            ramMb = bytes / (1024 * 1024);
                        }

                        string driverVersion = item["DriverVersion"]?.ToString()?.Trim() ?? string.Empty;

                        // Classify GPU as Discrete vs Integrated
                        GpuType type;
                        if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Quadro", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("GTX", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("AMD Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ||
                            ramMb > 1024)
                        {
                            type = GpuType.Discrete;
                        }
                        else
                        {
                            type = GpuType.Integrated;
                        }

                        env.AvailableGpus.Add(new GpuDeviceInfo
                        {
                            Name = name,
                            Type = type,
                            DedicatedMemoryMB = ramMb,
                            DriverVersion = driverVersion
                        });
                    }
                }

                lock (_cacheLock)
                {
                    _cachedGpuInfo = env;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HardwareDetection] DetectGpuEnvironmentAsync failed: {ex.Message}");
            }

            return env;
        });
    }

    internal static string? TryGetPackagedApplicationUserModelId()
    {
        try
        {
            string familyName = Windows.ApplicationModel.Package.Current.Id.FamilyName;
            if (!string.IsNullOrWhiteSpace(familyName))
            {
                return $"{familyName}!App";
            }
        }
        catch
        {
            // Expected when running unpackaged (e.g., MSTest host or side-by-side exe)
        }
        return null;
    }

    private static IReadOnlyList<string> GetDirectXPreferenceKeys()
    {
        var keys = new List<string>(2);
        string? aumid = TryGetPackagedApplicationUserModelId();
        if (!string.IsNullOrWhiteSpace(aumid))
        {
            keys.Add(aumid);
        }

        string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            keys.Add(exePath);
        }

        return keys;
    }

    /// <summary>
    /// Updates the Windows Graphics Performance Preference for Lumière in HKCU\Software\Microsoft\DirectX\UserGpuPreferences.
    /// Writes both MSIX AUMID (required for Store/packaged WinUI apps) and executable path so Direct3D 11 and
    /// Media Foundation video hardware decoders route to the user's preferred GPU on launch.
    /// </summary>
    public static void ApplyGpuPreferenceToWindows(GpuPreference preference)
    {
        try
        {
            var targets = GetDirectXPreferenceKeys();
            if (targets.Count == 0) return;

            const string subKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (key == null) return;

            foreach (string targetKey in targets)
            {
                switch (preference)
                {
                    case GpuPreference.PowerSaving:
                        key.SetValue(targetKey, "GpuPreference=1;");
                        Debug.WriteLine($"[HardwareDetection] Configured Windows GPU preference: PowerSaving (iGPU) for {targetKey}");
                        break;
                    case GpuPreference.HighPerformance:
                        key.SetValue(targetKey, "GpuPreference=2;");
                        Debug.WriteLine($"[HardwareDetection] Configured Windows GPU preference: HighPerformance (dGPU) for {targetKey}");
                        break;
                    case GpuPreference.Auto:
                    default:
                        if (key.GetValue(targetKey) != null)
                        {
                            key.DeleteValue(targetKey, throwOnMissingValue: false);
                            Debug.WriteLine($"[HardwareDetection] Reset Windows GPU preference to Auto (Default) for {targetKey}");
                        }
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HardwareDetection] Failed to update DirectX UserGpuPreferences: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the current Windows DirectX UserGpuPreferences for the Lumière process (MSIX AUMID or exe path).
    /// </summary>
    public static GpuPreference GetCurrentWindowsGpuPreference()
    {
        try
        {
            var targets = GetDirectXPreferenceKeys();
            if (targets.Count == 0) return GpuPreference.Auto;

            const string subKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key == null) return GpuPreference.Auto;

            foreach (string targetKey in targets)
            {
                if (key.GetValue(targetKey) is string prefStr)
                {
                    if (prefStr.Contains("GpuPreference=1")) return GpuPreference.PowerSaving;
                    if (prefStr.Contains("GpuPreference=2")) return GpuPreference.HighPerformance;
                }
            }
        }
        catch { }

        return GpuPreference.Auto;
    }
}
