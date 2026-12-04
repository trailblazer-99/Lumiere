using System;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace LumiereMediaPlayer.Services.Hardware;

/// <summary>
/// Production implementation of <see cref="INativeDisplayHAL"/> delegating to Win32 DDC/CI,
/// WMI, and DXGI subsystems with strict resource leak prevention.
/// </summary>
public sealed class NativeDisplayHAL : INativeDisplayHAL
{
    private readonly BrightnessOverrideHelper _brightnessHelper = new();
    private bool _disposed;
    private string? _cachedGpuDescription;

    public bool IsBrightnessControlSupported => true;

    public bool IsBrightnessOverridden => _brightnessHelper.IsOverrideActive;

    public bool TryBoostHdrBrightness(IntPtr hwnd)
    {
        ThrowIfDisposed();
        return _brightnessHelper.TryOverrideToMax(hwnd);
    }

    public void RestoreBrightness(IntPtr hwnd = default)
    {
        ThrowIfDisposed();
        _brightnessHelper.Release();
    }

    public int GetDisplayCount()
    {
        int count = 0;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT r, IntPtr lp) =>
        {
            count++;
            return true;
        }, IntPtr.Zero);

        return count > 0 ? count : 1;
    }

    public string GetGpuAdapterDescription()
    {
        if (!string.IsNullOrEmpty(_cachedGpuDescription))
        {
            return _cachedGpuDescription;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            using var collection = searcher.Get();
            foreach (var item in collection)
            {
                using (item)
                {
                    var name = item["Name"]?.ToString();
                    if (!string.IsNullOrEmpty(name))
                    {
                        _cachedGpuDescription = name;
                        return name;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NativeDisplayHAL] Failed to query GPU description: {ex.Message}");
        }

        _cachedGpuDescription = "DirectX Hardware Adapter";
        return _cachedGpuDescription;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _brightnessHelper.Dispose();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
}
