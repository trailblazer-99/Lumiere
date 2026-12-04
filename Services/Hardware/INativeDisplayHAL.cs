using System;

namespace LumiereMediaPlayer.Services.Hardware;

/// <summary>
/// Hardware Abstraction Layer (HAL) interface isolating Win32, DDC/CI, and GPU display enumeration.
/// Decouples UI and services from native OS and driver P/Invoke interfaces.
/// </summary>
public interface INativeDisplayHAL : IDisposable
{
    /// <summary>Gets a value indicating whether hardware display brightness control is supported.</summary>
    bool IsBrightnessControlSupported { get; }

    /// <summary>Gets a value indicating whether display brightness is currently boosted/overridden.</summary>
    bool IsBrightnessOverridden { get; }

    /// <summary>Boosts display brightness to maximum for HDR playback.</summary>
    bool TryBoostHdrBrightness(IntPtr hwnd);

    /// <summary>Restores display brightness to previous baseline level.</summary>
    void RestoreBrightness(IntPtr hwnd = default);

    /// <summary>Gets the total number of connected physical display monitors.</summary>
    int GetDisplayCount();

    /// <summary>Gets the description of the active GPU adapter.</summary>
    string GetGpuAdapterDescription();
}
