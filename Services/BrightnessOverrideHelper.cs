using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Uses both Win32 DDC/CI (Dxva2.dll) and WMI (WmiMonitorBrightness) to boost
/// display brightness to 100 % during HDR playback and restore it afterwards.
/// This covers both laptop internal panels and external monitors.
/// </summary>
internal sealed class BrightnessOverrideHelper : IDisposable
{
    // ── Global persistent baseline tracking across app lifecycle ─────
    private const string EmergencyBaselineSettingKey = "HdrBaselineBrightness";
    private static readonly object s_globalSyncLock = new();
    private static readonly SemaphoreSlim s_wmiGate = new(1, 1);
    private static readonly SemaphoreSlim s_ddcGate = new(1, 1);
    private static long s_lastDdcTimestamp;
    private const int MinDdcInterCommandDelayMs = 50;
    private static readonly ConcurrentDictionary<string, uint> s_ddcBaselinesByDevice = new(StringComparer.OrdinalIgnoreCase);
    private static byte? s_persistentBaselineWmi;
    private static uint? s_persistentBaselineDdc;
    private static bool s_isWmiOverrideActive;
    private static bool s_isDdcOverrideActive;
    private static bool s_winRtUnsupported = true;
    private static bool s_wmiUnsupported = false;
    private static bool s_ddcUnsupported = false;

    // ── Instance state ──────────────────────────────────────────────
    private readonly object _stateLock = new();
    private PHYSICAL_MONITOR[]? _activeMonitors;
    private uint _activeMonitorsCount;
    private IntPtr _physicalMonitorHandle;
    private IntPtr _lastHwnd;
    private string _activeDdcDeviceKey = string.Empty;
    private uint? _savedDdcBrightness;
    private byte? _savedWmiBrightness;
    private bool _ddcOverrideActive;
    private bool _wmiOverrideActive;
    private bool _disposed;
    private volatile bool _overrideRequested;
    private CancellationTokenSource? _wmiCts;
    private Task? _lastWmiTask;
    private Task? _lastDdcTask;
    private Windows.Graphics.Display.BrightnessOverride? _winRtOverride;

    static BrightnessOverrideHelper()
    {
        // Windows.Graphics.Display.BrightnessOverride is a UWP API and is unsupported in desktop WinUI 3.
        // Pre-emptively flagging it as unsupported prevents throwing first-chance COMExceptions inside WinRT.Runtime.dll.
        s_winRtUnsupported = true;
        s_wmiUnsupported = false;
        s_ddcUnsupported = false;

        // Try restoring emergency baseline if app previously crashed or was killed while overridden
        TryRestoreEmergencyBaseline();
    }

    public BrightnessOverrideHelper()
    {
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        if (IsOverrideActive)
        {
            ReleaseSynchronous();
        }
    }

    /// <summary>
    /// Boost the monitor's brightness to its maximum level.
    /// Returns <c>true</c> if either WinRT, WMI, or DDC/CI override was applied successfully.
    /// </summary>
    public bool TryOverrideToMax(IntPtr hwnd)
    {
        CancellationTokenSource cts;
        lock (_stateLock)
        {
            if (_disposed) return false;

            // If already actively overridden to max, retain current override
            if (_overrideRequested && (_wmiOverrideActive || _ddcOverrideActive || _winRtOverride != null))
            {
                _lastHwnd = hwnd;
                return true;
            }

            _lastHwnd = hwnd;
            _overrideRequested = true;

            // Cancel any pending WMI restore operations for this helper
            try
            {
                _wmiCts?.Cancel();
                _wmiCts?.Dispose();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            _wmiCts = new CancellationTokenSource();
            cts = _wmiCts;
        }

        try
        {
            // 0. Try WinRT BrightnessOverride (Tier 0 for modern laptops/tablets).
            // Strictly mutually exclusive fallback: if supported and applied, RETURN immediately!
            if (!s_winRtUnsupported)
            {
                try
                {
                    var bo = Windows.Graphics.Display.BrightnessOverride.GetDefaultForSystem();
                    if (bo != null && bo.IsSupported)
                    {
                        bo.SetBrightnessLevel(1.0, Windows.Graphics.Display.DisplayBrightnessOverrideOptions.None);
                        bo.StartOverride();
                        lock (_stateLock)
                        {
                            _winRtOverride = bo;
                        }
                        Debug.WriteLine("[HDR Brightness] Tier 0 WinRT BrightnessOverride applied: 100%");
                        return true;
                    }
                    else
                    {
                        s_winRtUnsupported = true;
                    }
                }
                catch (Exception ex)
                {
                    s_winRtUnsupported = true;
                    Debug.WriteLine($"[HDR Brightness] Tier 0 WinRT BrightnessOverride unsupported or failed: {ex.Message}");
                }
            }

            // Only attempt Tier 1 (WMI) and Tier 2 (DDC/CI) if Tier 0 was not applied.
            var token = cts.Token;
            bool windowOnInternalPanel = IsWindowOnInternalPanel(hwnd);
            _lastWmiTask = Task.Run(async () =>
            {
                try
                {
                    if (token.IsCancellationRequested) return;

                    bool tier1Applied = false;

                    // 1. Try WMI (Tier 1) ONLY when the Lumière window is on the internal laptop panel.
                    // Never blast the laptop built-in panel when watching on an external monitor.
                    if (windowOnInternalPanel && !s_wmiUnsupported)
                    {
                        try
                        {
                            // Ensure WMI only queries and captures baseline if _wmiOverrideActive is false and no other tier is active
                            byte? currentWmi = null;
                            bool shouldQueryWmi;
                            lock (s_globalSyncLock)
                            {
                                lock (_stateLock)
                                {
                                    shouldQueryWmi = !s_isWmiOverrideActive && !_wmiOverrideActive
                                                     && !s_isDdcOverrideActive && !_ddcOverrideActive
                                                     && _winRtOverride == null;
                                }
                            }

                            if (!shouldQueryWmi)
                            {
                                lock (s_globalSyncLock)
                                {
                                    if (s_isWmiOverrideActive)
                                    {
                                        lock (_stateLock)
                                        {
                                            _wmiOverrideActive = true;
                                            _savedWmiBrightness = s_persistentBaselineWmi;
                                        }
                                        tier1Applied = true;
                                        Debug.WriteLine($"[HDR Brightness] WMI laptop override already active: baseline={s_persistentBaselineWmi}%");
                                    }
                                }
                            }
                            else
                            {
                                currentWmi = await GetWmiBrightnessAsync(token).ConfigureAwait(false);

                                if (token.IsCancellationRequested) return;

                                if (currentWmi.HasValue)
                                {
                                    if (await s_wmiGate.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false))
                                    {
                                        try
                                        {
                                            if (token.IsCancellationRequested) return;

                                            lock (s_globalSyncLock)
                                            {
                                                lock (_stateLock)
                                                {
                                                    if (!_overrideRequested || _disposed || token.IsCancellationRequested)
                                                    {
                                                        return;
                                                    }

                                                    // Save baseline only if not currently overridden by any tier
                                                    if (!s_isWmiOverrideActive && !_wmiOverrideActive
                                                        && !s_isDdcOverrideActive && !_ddcOverrideActive
                                                        && _winRtOverride == null)
                                                    {
                                                        s_persistentBaselineWmi = currentWmi.Value;
                                                        SaveEmergencyBaseline(currentWmi.Value);
                                                        Debug.WriteLine($"[HDR Brightness] Captured persistent baseline WMI brightness: {s_persistentBaselineWmi.Value}%");
                                                    }

                                                    _savedWmiBrightness = s_persistentBaselineWmi ?? currentWmi.Value;

                                                    if (SetWmiBrightness(100))
                                                    {
                                                        // Verify we were not released or disposed while SetWmiBrightness was executing
                                                        if (!_overrideRequested || _disposed)
                                                        {
                                                            byte revertTarget = _savedWmiBrightness ?? 70;
                                                            SetWmiBrightness(revertTarget);
                                                            _wmiOverrideActive = false;
                                                            s_isWmiOverrideActive = false;
                                                            ClearEmergencyBaseline();
                                                            Debug.WriteLine($"[HDR Brightness] WMI override cancelled mid-flight, immediately reverted to {revertTarget}%");
                                                            return;
                                                        }

                                                        _wmiOverrideActive = true;
                                                        s_isWmiOverrideActive = true;
                                                        tier1Applied = true;
                                                        Debug.WriteLine($"[HDR Brightness] WMI laptop override applied: baseline={_savedWmiBrightness}% -> 100%");
                                                    }
                                                }
                                            }
                                        }
                                        finally
                                        {
                                            s_wmiGate.Release();
                                        }
                                    }
                                }
                                else
                                {
                                    if (!token.IsCancellationRequested)
                                    {
                                        lock (s_globalSyncLock)
                                        {
                                            s_wmiUnsupported = true;
                                        }
                                    }
                                    Debug.WriteLine("[HDR Brightness] WMI brightness unsupported or no WMI monitor instance found on this device.");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[HDR Brightness] WMI override failed in background: {ex.Message}");
                        }
                    }

                    if (token.IsCancellationRequested) return;

                    // 2. Try DDC/CI (Tier 2 for external monitors).
                    // Strictly mutually exclusive fallback: only attempt if Tier 0 and Tier 1 were not applied.
                    if (!tier1Applied)
                    {
                        await TryApplyDdcOverrideAsync(hwnd, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[HDR Brightness] Override fallback execution failed: {ex.Message}");
                }
            }, token);

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] General override failed: {ex.Message}");
            return false;
        }
    }

    private async Task TryApplyDdcOverrideAsync(IntPtr hwnd, CancellationToken token)
    {
        if (s_ddcUnsupported) return;
        try
        {
            if (token.IsCancellationRequested) return;

            var targetHwnd = hwnd != IntPtr.Zero ? hwnd : GetDesktopWindow();
            if (targetHwnd == IntPtr.Zero) return;

            var hMonitor = MonitorFromWindow(targetHwnd, MONITOR_DEFAULTTONEAREST);
            if (hMonitor == IntPtr.Zero) return;
            string monitorDeviceKey = GetMonitorDeviceNameFromHandle(hMonitor);

            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
            {
                var monitors = new PHYSICAL_MONITOR[count];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                {
                    IntPtr hPhysical = monitors[0].hPhysicalMonitor;

                    lock (_stateLock)
                    {
                        if (!_overrideRequested || _disposed || token.IsCancellationRequested)
                        {
                            DestroyPhysicalMonitors(count, monitors);
                            return;
                        }

                        if (_activeMonitors != null && _activeMonitorsCount > 0)
                        {
                            try
                            {
                                DestroyPhysicalMonitors(_activeMonitorsCount, _activeMonitors);
                            }
                            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            _activeMonitors = null;
                            _activeMonitorsCount = 0;
                            _physicalMonitorHandle = IntPtr.Zero;
                        }

                        _activeMonitors = monitors;
                        _activeMonitorsCount = count;
                        _physicalMonitorHandle = hPhysical;
                        _activeDdcDeviceKey = monitorDeviceKey;
                    }

                    // Query brightness via safe DDC gate with rate limiting
                    var (getOk, min, current, max) = await SafeGetMonitorBrightnessAsync(hPhysical, TimeSpan.FromSeconds(3), token).ConfigureAwait(false);

                    if (getOk)
                    {
                        lock (s_globalSyncLock)
                        {
                            lock (_stateLock)
                            {
                                uint baselineForDevice = !string.IsNullOrEmpty(monitorDeviceKey)
                                    ? s_ddcBaselinesByDevice.GetOrAdd(monitorDeviceKey, current)
                                    : (s_persistentBaselineDdc ?? current);

                                if (!s_isDdcOverrideActive && !_ddcOverrideActive
                                    && !s_isWmiOverrideActive && !_wmiOverrideActive
                                    && _winRtOverride == null)
                                {
                                    s_persistentBaselineDdc = baselineForDevice;
                                    SaveEmergencyBaseline((int)baselineForDevice);
                                    Debug.WriteLine($"[HDR Brightness] Captured persistent baseline DDC/CI brightness ({monitorDeviceKey}): {baselineForDevice} (range {min}-{max})");
                                }

                                _savedDdcBrightness = baselineForDevice;
                            }
                        }

                        // Boost brightness via safe DDC gate with rate limiting
                        bool setOk = await SafeSetMonitorBrightnessAsync(hPhysical, max, TimeSpan.FromSeconds(3), token).ConfigureAwait(false);

                        bool needsRevert = false;
                        uint revertTarget = 100u;
                        lock (s_globalSyncLock)
                        {
                            lock (_stateLock)
                            {
                                if (setOk)
                                {
                                    if (!_overrideRequested || _disposed || token.IsCancellationRequested)
                                    {
                                        revertTarget = _savedDdcBrightness ?? 100u;
                                        needsRevert = true;
                                        _ddcOverrideActive = false;
                                        s_isDdcOverrideActive = false;
                                    }
                                    else
                                    {
                                        _ddcOverrideActive = true;
                                        s_isDdcOverrideActive = true;
                                        Debug.WriteLine($"[HDR Brightness] DDC/CI monitor override applied: baseline={_savedDdcBrightness} → {max} (range {min}–{max})");
                                    }
                                }
                            }
                        }

                        if (needsRevert)
                        {
                            await SafeSetMonitorBrightnessAsync(hPhysical, revertTarget, TimeSpan.FromSeconds(3), CancellationToken.None).ConfigureAwait(false);
                            ClearEmergencyBaseline();
                            lock (_stateLock)
                            {
                                if (_activeMonitors != null && _activeMonitorsCount > 0)
                                {
                                    try { DestroyPhysicalMonitors(_activeMonitorsCount, _activeMonitors); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                    _activeMonitors = null;
                                    _activeMonitorsCount = 0;
                                    _physicalMonitorHandle = IntPtr.Zero;
                                }
                            }
                            return;
                        }
                    }

                    lock (_stateLock)
                    {
                        if (!_ddcOverrideActive)
                        {
                            if (_activeMonitors != null && _activeMonitorsCount > 0)
                            {
                                try { DestroyPhysicalMonitors(_activeMonitorsCount, _activeMonitors); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                _activeMonitors = null;
                                _activeMonitorsCount = 0;
                                _physicalMonitorHandle = IntPtr.Zero;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] DDC/CI override attempt failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Restore the monitor brightness to the level saved before the override.
    /// </summary>
    public void Release()
    {
        CancellationTokenSource? ctsToCancel;
        bool shouldRestoreWmi = false;
        byte targetWmi = 70;
        bool shouldRestoreDdc = false;
        uint targetDdc = 100;
        IntPtr hPhysical = IntPtr.Zero;
        PHYSICAL_MONITOR[]? monitorsToDestroy = null;
        uint countToDestroy = 0;
        Windows.Graphics.Display.BrightnessOverride? winRtToStop = null;

        lock (s_globalSyncLock)
        {
            lock (_stateLock)
            {
                if (s_wmiUnsupported) shouldRestoreWmi = false;
                if (s_ddcUnsupported) shouldRestoreDdc = false;
                winRtToStop = _winRtOverride;
                _winRtOverride = null;
                _overrideRequested = false;

                ctsToCancel = _wmiCts;
                _wmiCts = null;

                if (_wmiOverrideActive)
                {
                    _wmiOverrideActive = false;
                    shouldRestoreWmi = true;
                }

                if (_ddcOverrideActive || s_isDdcOverrideActive)
                {
                    _ddcOverrideActive = false;
                    s_isDdcOverrideActive = false;
                    shouldRestoreDdc = true;
                    monitorsToDestroy = _activeMonitors;
                    countToDestroy = _activeMonitorsCount;
                    _activeMonitors = null;
                    _activeMonitorsCount = 0;
                    hPhysical = _physicalMonitorHandle;
                    _physicalMonitorHandle = IntPtr.Zero;
                }

                if (s_isWmiOverrideActive)
                {
                    shouldRestoreWmi = true;
                }
                targetWmi = s_persistentBaselineWmi ?? _savedWmiBrightness ?? (byte)70;
                uint? deviceDdcBaseline = !string.IsNullOrEmpty(_activeDdcDeviceKey) &&
                                          s_ddcBaselinesByDevice.TryGetValue(_activeDdcDeviceKey, out uint devBase)
                    ? devBase
                    : null;
                targetDdc = _savedDdcBrightness ?? deviceDdcBaseline ?? s_persistentBaselineDdc ?? 100u;
            }
        }

        try
        {
            ctsToCancel?.Cancel();
            ctsToCancel?.Dispose();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        // Tier 0: Stop WinRT override
        if (winRtToStop != null)
        {
            try
            {
                winRtToStop.StopOverride();
                Debug.WriteLine("[HDR Brightness] Tier 0 WinRT BrightnessOverride restored.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HDR Brightness] Tier 0 WinRT StopOverride error: {ex.Message}");
            }
        }

        // Tier 1: Restore WMI (internal display)
        if (shouldRestoreWmi)
        {
            byte safeTarget = Math.Clamp(targetWmi, (byte)0, (byte)100);
            _lastWmiTask = Task.Run(async () =>
            {
                try
                {
                    if (await s_wmiGate.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false))
                    {
                        try
                        {
                            lock (_stateLock)
                            {
                                if (_overrideRequested && !_disposed)
                                {
                                    return; // A new override request was made while waiting
                                }
                            }

                            if (SetWmiBrightness(safeTarget))
                            {
                                Debug.WriteLine($"[HDR Brightness] WMI laptop brightness restored -> {safeTarget}%");
                            }
                            lock (s_globalSyncLock)
                            {
                                s_isWmiOverrideActive = false;
                                s_persistentBaselineWmi = null; // Clear so subsequent media samples fresh system level
                            }
                            ClearEmergencyBaseline();
                        }
                        finally
                        {
                            s_wmiGate.Release();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[HDR Brightness] WMI background restore error: {ex.Message}");
                }
            });
            Debug.WriteLine($"[HDR Brightness] WMI laptop brightness restore scheduled -> {safeTarget}%");
        }

        // Tier 2: Restore DDC/CI (external monitor)
        if (shouldRestoreDdc)
        {
            IntPtr lastHwnd = _lastHwnd;
            if (lastHwnd == IntPtr.Zero)
            {
                lastHwnd = (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.WindowHandle ?? IntPtr.Zero;
            }

            _lastDdcTask = Task.Run(async () =>
            {
                try
                {
                    if (monitorsToDestroy != null && countToDestroy > 0)
                    {
                        try
                        {
                            IntPtr hMon = monitorsToDestroy[0].hPhysicalMonitor;
                            var (getOk, min, cur, max) = await SafeGetMonitorBrightnessAsync(hMon, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                            if (getOk)
                            {
                                uint safeTarget = Math.Clamp(targetDdc, min, max);
                                if (await SafeSetMonitorBrightnessAsync(hMon, safeTarget, TimeSpan.FromSeconds(3)).ConfigureAwait(false))
                                {
                                    Debug.WriteLine($"[HDR Brightness] DDC/CI monitor brightness restored to {safeTarget}");
                                }
                            }
                        }
                        finally
                        {
                            try { DestroyPhysicalMonitors(countToDestroy, monitorsToDestroy); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        }
                    }
                    else if (lastHwnd != IntPtr.Zero)
                    {
                        // Fallback in case physical handle was previously closed
                        var hMonitor = MonitorFromWindow(lastHwnd, MONITOR_DEFAULTTONEAREST);
                        if (hMonitor != IntPtr.Zero && GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
                        {
                            var monitors = new PHYSICAL_MONITOR[count];
                            if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                            {
                                try
                                {
                                    var (getOk, min, cur, max) = await SafeGetMonitorBrightnessAsync(monitors[0].hPhysicalMonitor, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                                    if (getOk)
                                    {
                                        uint safeTarget = Math.Clamp(targetDdc, min, max);
                                        if (await SafeSetMonitorBrightnessAsync(monitors[0].hPhysicalMonitor, safeTarget, TimeSpan.FromSeconds(3)).ConfigureAwait(false))
                                        {
                                            Debug.WriteLine($"[HDR Brightness] DDC/CI fallback restored to {safeTarget}");
                                        }
                                    }
                                }
                                finally
                                {
                                    try { DestroyPhysicalMonitors(count, monitors); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                                }
                            }
                        }
                    }

                    lock (s_globalSyncLock)
                    {
                        s_isDdcOverrideActive = false;
                        s_persistentBaselineDdc = null; // Clear so subsequent media samples fresh monitor level
                        if (!string.IsNullOrEmpty(_activeDdcDeviceKey))
                        {
                            s_ddcBaselinesByDevice.TryRemove(_activeDdcDeviceKey, out _);
                            _activeDdcDeviceKey = string.Empty;
                        }
                    }
                    ClearEmergencyBaseline();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[HDR Brightness] DDC/CI background restore error: {ex.Message}");
                }
            });
        }
    }

    private void ReleaseSynchronous()
    {
        try
        {
            Windows.Graphics.Display.BrightnessOverride? winRtToStop;
            bool shouldRestoreWmi = false;
            byte targetWmi = 70;
            bool shouldRestoreDdc = false;
            uint targetDdc = 100;
            PHYSICAL_MONITOR[]? monitorsToDestroy = null;
            uint countToDestroy = 0;
            IntPtr lastHwnd;

            lock (s_globalSyncLock)
            {
                lock (_stateLock)
                {
                    winRtToStop = _winRtOverride;
                    _winRtOverride = null;
                    _overrideRequested = false;

                    if (_wmiOverrideActive)
                    {
                        _wmiOverrideActive = false;
                        shouldRestoreWmi = true;
                    }

                    if (_ddcOverrideActive)
                    {
                        _ddcOverrideActive = false;
                        shouldRestoreDdc = true;
                        _physicalMonitorHandle = IntPtr.Zero;
                        monitorsToDestroy = _activeMonitors;
                        countToDestroy = _activeMonitorsCount;
                        _activeMonitors = null;
                        _activeMonitorsCount = 0;
                    }

                    lastHwnd = _lastHwnd;

                    if (s_isWmiOverrideActive)
                    {
                        shouldRestoreWmi = true;
                    }
                    if (s_isDdcOverrideActive)
                    {
                        shouldRestoreDdc = true;
                    }
                    targetWmi = s_persistentBaselineWmi ?? _savedWmiBrightness ?? (byte)70;
                    targetDdc = s_persistentBaselineDdc ?? _savedDdcBrightness ?? 100u;

                    s_isWmiOverrideActive = false;
                    s_isDdcOverrideActive = false;
                    s_persistentBaselineWmi = null;
                    s_persistentBaselineDdc = null;
                }
            }

            try
            {
                _wmiCts?.Cancel();
                _wmiCts?.Dispose();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (winRtToStop != null)
            {
                try { winRtToStop.StopOverride(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (shouldRestoreWmi)
            {
                try
                {
                    byte safeTarget = Math.Clamp(targetWmi, (byte)0, (byte)100);
                    SetWmiBrightness(safeTarget);
                    Debug.WriteLine($"[HDR Brightness] WMI laptop brightness synchronously restored -> {safeTarget}%");
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (shouldRestoreDdc)
            {
                try
                {
                    if (monitorsToDestroy != null && countToDestroy > 0)
                    {
                        var (getOk, min, cur, max) = SafeGetMonitorBrightnessSync(monitorsToDestroy[0].hPhysicalMonitor, TimeSpan.FromSeconds(2));
                        if (getOk)
                        {
                            uint safeTarget = Math.Clamp(targetDdc, min, max);
                            SafeSetMonitorBrightnessSync(monitorsToDestroy[0].hPhysicalMonitor, safeTarget, TimeSpan.FromSeconds(2));
                        }
                        try { DestroyPhysicalMonitors(countToDestroy, monitorsToDestroy); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                    else if (lastHwnd != IntPtr.Zero)
                    {
                        var hMonitor = MonitorFromWindow(lastHwnd, MONITOR_DEFAULTTONEAREST);
                        if (hMonitor != IntPtr.Zero && GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
                        {
                            var monitors = new PHYSICAL_MONITOR[count];
                            if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                            {
                                var (getOk, min, cur, max) = SafeGetMonitorBrightnessSync(monitors[0].hPhysicalMonitor, TimeSpan.FromSeconds(2));
                                if (getOk)
                                {
                                    uint safeTarget = Math.Clamp(targetDdc, min, max);
                                    SafeSetMonitorBrightnessSync(monitors[0].hPhysicalMonitor, safeTarget, TimeSpan.FromSeconds(2));
                                }
                                try { DestroyPhysicalMonitors(count, monitors); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            }
                        }
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            ClearEmergencyBaseline();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] Synchronous release failed: {ex.Message}");
        }
    }

    private static void SaveEmergencyBaseline(int baseline)
    {
        if (baseline < 0 || baseline > 100) return;
        try
        {
            if (AppServices.Settings != null)
            {
                App.DispatchToMainUiThread(() =>
                {
                    try
                    {
                        AppServices.Settings.Current.EmergencyHdrBaselineBrightness = baseline;
                        AppServices.Settings.Save();
                        Debug.WriteLine($"[HDR Brightness] Saved emergency baseline to Settings: {baseline}%");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[HDR Brightness] Failed to persist emergency baseline: {ex.Message}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] Failed to persist emergency baseline: {ex.Message}");
        }
    }

    private static void ClearEmergencyBaseline()
    {
        try
        {
            if (AppServices.Settings != null && AppServices.Settings.Current.EmergencyHdrBaselineBrightness.HasValue)
            {
                App.DispatchToMainUiThread(() =>
                {
                    try
                    {
                        if (AppServices.Settings.Current.EmergencyHdrBaselineBrightness.HasValue)
                        {
                            AppServices.Settings.Current.EmergencyHdrBaselineBrightness = null;
                            AppServices.Settings.Save();
                            Debug.WriteLine("[HDR Brightness] Cleared emergency baseline from Settings");
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[HDR Brightness] Failed to clear emergency baseline: {ex.Message}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] Failed to clear emergency baseline: {ex.Message}");
        }
    }

    /// <summary>
    /// Checks <c>AppSettings</c> on app startup or shutdown and restores baseline brightness
    /// if the app was previously terminated while overridden.
    /// </summary>
    public static void TryRestoreEmergencyBaseline()
    {
        try
        {
            int? raw = null;
            try
            {
                raw = AppServices.Settings?.Current?.EmergencyHdrBaselineBrightness;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (!raw.HasValue) return;

            int baseline = raw.Value;
            if (baseline < 0 || baseline > 100)
            {
                ClearEmergencyBaseline();
                return;
            }

            Debug.WriteLine($"[HDR Brightness] Found emergency baseline in Settings: {baseline}%. Attempting restoration...");

            // 1. Try restoring via WMI
            try
            {
                byte safeWmi = (byte)Math.Clamp(baseline, 0, 100);
                if (SetWmiBrightness(safeWmi))
                {
                    Debug.WriteLine($"[HDR Brightness] Emergency baseline restored via WMI: {safeWmi}%");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HDR Brightness] Emergency WMI restore failed: {ex.Message}");
            }

            // 2. Try restoring via DDC/CI
            try
            {
                IntPtr hwnd = IntPtr.Zero;
                hwnd = (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.WindowHandle ?? IntPtr.Zero;
                if (hwnd == IntPtr.Zero)
                {
                    hwnd = GetDesktopWindow();
                }

                if (hwnd != IntPtr.Zero)
                {
                    var hMonitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (hMonitor != IntPtr.Zero && GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
                    {
                        var monitors = new PHYSICAL_MONITOR[count];
                        if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                        {
                            for (int i = 0; i < count; i++)
                            {
                                try
                                {
                                    var (getOk, min, cur, max) = SafeGetMonitorBrightnessSync(monitors[i].hPhysicalMonitor, TimeSpan.FromSeconds(2));
                                    if (getOk)
                                    {
                                        uint safeTarget = Math.Clamp((uint)baseline, min, max);
                                        if (SafeSetMonitorBrightnessSync(monitors[i].hPhysicalMonitor, safeTarget, TimeSpan.FromSeconds(2)))
                                        {
                                            Debug.WriteLine($"[HDR Brightness] Emergency baseline restored via DDC/CI on monitor {i}: {safeTarget}");
                                        }
                                    }
                                }
                                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            }
                            DestroyPhysicalMonitors(count, monitors);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HDR Brightness] Emergency DDC/CI restore failed: {ex.Message}");
            }

            ClearEmergencyBaseline();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] TryRestoreEmergencyBaseline failed: {ex.Message}");
        }
    }

    public bool IsOverrideActive
    {
        get
        {
            lock (_stateLock)
            {
                return _ddcOverrideActive || _wmiOverrideActive || _overrideRequested || _winRtOverride != null;
            }
        }
    }

    public static bool IsAnyOverrideActive
    {
        get
        {
            lock (s_globalSyncLock)
            {
                return s_isWmiOverrideActive || s_isDdcOverrideActive;
            }
        }
    }

    internal static void ResetBaselineForTesting()
    {
        lock (s_globalSyncLock)
        {
            s_ddcBaselinesByDevice.Clear();
            s_persistentBaselineWmi = null;
            s_persistentBaselineDdc = null;
            s_isWmiOverrideActive = false;
            s_isDdcOverrideActive = false;
            s_winRtUnsupported = true;
            s_wmiUnsupported = false;
            s_ddcUnsupported = false;
            s_lastDdcTimestamp = 0;
        }
        ClearEmergencyBaseline();
    }

    internal static byte? PersistentBaselineWmi
    {
        get
        {
            lock (s_globalSyncLock)
            {
                return s_persistentBaselineWmi;
            }
        }
    }

    internal static uint? PersistentBaselineDdc
    {
        get
        {
            lock (s_globalSyncLock)
            {
                return s_persistentBaselineDdc;
            }
        }
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;

        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Release();

        var timeout = (App.MainDispatcher?.HasThreadAccess == true)
            ? TimeSpan.FromMilliseconds(100)
            : TimeSpan.FromMilliseconds(1000);
        WaitForPendingRestore(timeout);
    }

    public void WaitForPendingRestore(TimeSpan timeout)
    {
        try
        {
            Task? wmiTask;
            Task? ddcTask;
            lock (_stateLock)
            {
                wmiTask = _lastWmiTask;
                ddcTask = _lastDdcTask;
            }
            var tasks = new[] { wmiTask, ddcTask }.Where(t => t != null).ToArray();
            if (tasks.Length > 0)
            {
                Task.WaitAll(tasks!, timeout);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    // ── WMI Helper Methods ────────────────────────────────────────────

    private static Task<byte?> GetWmiBrightnessAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (cancellationToken.IsCancellationRequested) return null;
            return GetWmiBrightness();
        }, cancellationToken);
    }

    private static byte? GetWmiBrightness()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"));
            using var collection = searcher.Get();
            if (collection != null)
            {
                foreach (ManagementObject mObj in collection)
                {
                    using (mObj)
                    {
                        var val = mObj["CurrentBrightness"];
                        if (val != null)
                        {
                            byte b = Convert.ToByte(val);
                            if (b <= 100)
                            {
                                return b;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WMI Brightness] Get failed (hardware or WMI absent): {ex.Message}");
        }
        return null;
    }

    private static bool SetWmiBrightness(byte targetBrightness)
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Connect();
            var path = new ManagementPath("WmiMonitorBrightnessMethods");
            using var mclass = new ManagementClass(scope, path, null);
            using var instances = mclass.GetInstances();
            if (instances != null)
            {
                bool success = false;
                foreach (ManagementObject instance in instances)
                {
                    using (instance)
                    {
                        try
                        {
                            using var inParams = instance.GetMethodParameters("WmiSetBrightness");
                            if (inParams != null)
                            {
                                inParams["Timeout"] = 0u;
                                inParams["Brightness"] = targetBrightness;
                                using var outParams = instance.InvokeMethod("WmiSetBrightness", inParams, null);
                                success = true;
                            }
                        }
                        catch (Exception exInner)
                        {
                            Debug.WriteLine($"[WMI Brightness] Instance InvokeMethod failed: {exInner.Message}");
                        }
                    }
                }
                return success;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WMI Brightness] Set failed (hardware or WMI absent): {ex.Message}");
            return false;
        }
        return false;
    }

    // ── DDC/CI Rate Limiting & Gating ─────────────────────────────────

    private static async Task EnforceDdcRateLimitAsync(CancellationToken token)
    {
        long last = Interlocked.Read(ref s_lastDdcTimestamp);
        if (last > 0)
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs < MinDdcInterCommandDelayMs)
            {
                int delayMs = (int)Math.Ceiling(MinDdcInterCommandDelayMs - elapsedMs);
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                }
            }
        }
    }

    private static void EnforceDdcRateLimitSync()
    {
        long last = Interlocked.Read(ref s_lastDdcTimestamp);
        if (last > 0)
        {
            double elapsedMs = (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs < MinDdcInterCommandDelayMs)
            {
                int delayMs = (int)Math.Ceiling(MinDdcInterCommandDelayMs - elapsedMs);
                if (delayMs > 0)
                {
                    Thread.Sleep(delayMs);
                }
            }
        }
    }

    private static async Task<(bool success, uint min, uint current, uint max)> SafeGetMonitorBrightnessAsync(
        IntPtr hPhysicalMonitor, TimeSpan timeout, CancellationToken token = default)
    {
        if (hPhysicalMonitor == IntPtr.Zero || token.IsCancellationRequested) return (false, 0, 0, 0);

        if (!await s_ddcGate.WaitAsync(timeout).ConfigureAwait(false))
        {
            Debug.WriteLine("[HDR Brightness] DDC/CI gate timeout during GetMonitorBrightness");
            return (false, 0, 0, 0);
        }

        try
        {
            if (token.IsCancellationRequested) return (false, 0, 0, 0);
            await EnforceDdcRateLimitAsync(token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return (false, 0, 0, 0);
            bool ok = GetMonitorBrightness(hPhysicalMonitor, out uint min, out uint current, out uint max);
            s_lastDdcTimestamp = Stopwatch.GetTimestamp();
            return (ok, min, current, max);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] SafeGetMonitorBrightnessAsync failed: {ex.Message}");
            return (false, 0, 0, 0);
        }
        finally
        {
            s_ddcGate.Release();
        }
    }

    private static async Task<bool> SafeSetMonitorBrightnessAsync(
        IntPtr hPhysicalMonitor, uint brightness, TimeSpan timeout, CancellationToken token = default)
    {
        if (hPhysicalMonitor == IntPtr.Zero || token.IsCancellationRequested) return false;

        if (!await s_ddcGate.WaitAsync(timeout).ConfigureAwait(false))
        {
            Debug.WriteLine("[HDR Brightness] DDC/CI gate timeout during SetMonitorBrightness");
            return false;
        }

        try
        {
            if (token.IsCancellationRequested) return false;
            await EnforceDdcRateLimitAsync(token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return false;
            bool ok = SetMonitorBrightness(hPhysicalMonitor, brightness);
            s_lastDdcTimestamp = Stopwatch.GetTimestamp();
            return ok;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] SafeSetMonitorBrightnessAsync failed: {ex.Message}");
            return false;
        }
        finally
        {
            s_ddcGate.Release();
        }
    }

    private static (bool success, uint min, uint current, uint max) SafeGetMonitorBrightnessSync(
        IntPtr hPhysicalMonitor, TimeSpan timeout)
    {
        if (hPhysicalMonitor == IntPtr.Zero) return (false, 0, 0, 0);

        if (!s_ddcGate.Wait(timeout))
        {
            Debug.WriteLine("[HDR Brightness] DDC/CI gate timeout during synchronous GetMonitorBrightness");
            return (false, 0, 0, 0);
        }

        try
        {
            EnforceDdcRateLimitSync();
            bool ok = GetMonitorBrightness(hPhysicalMonitor, out uint min, out uint current, out uint max);
            s_lastDdcTimestamp = Stopwatch.GetTimestamp();
            return (ok, min, current, max);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] SafeGetMonitorBrightnessSync failed: {ex.Message}");
            return (false, 0, 0, 0);
        }
        finally
        {
            s_ddcGate.Release();
        }
    }

    private static bool SafeSetMonitorBrightnessSync(
        IntPtr hPhysicalMonitor, uint brightness, TimeSpan timeout)
    {
        if (hPhysicalMonitor == IntPtr.Zero) return false;

        if (!s_ddcGate.Wait(timeout))
        {
            Debug.WriteLine("[HDR Brightness] DDC/CI gate timeout during synchronous SetMonitorBrightness");
            return false;
        }

        try
        {
            EnforceDdcRateLimitSync();
            bool ok = SetMonitorBrightness(hPhysicalMonitor, brightness);
            s_lastDdcTimestamp = Stopwatch.GetTimestamp();
            return ok;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[HDR Brightness] SafeSetMonitorBrightnessSync failed: {ex.Message}");
            return false;
        }
        finally
        {
            s_ddcGate.Release();
        }
    }

    internal static bool ClassifyOutputTechnologyIsInternal(uint outputTechnology)
    {
        // DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000 (-2147483648),
        // DISPLAYPORT_EMBEDDED = 11, UDI_EMBEDDED = 13, LVDS = 6
        return outputTechnology == 0x80000000u ||
               outputTechnology == 11u ||
               outputTechnology == 13u ||
               outputTechnology == 6u;
    }

    private static unsafe bool IsWindowOnInternalPanel(IntPtr hwnd)
    {
        try
        {
            IntPtr hMonitor = hwnd != IntPtr.Zero ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : IntPtr.Zero;
            if (hMonitor == IntPtr.Zero)
            {
                return true;
            }

            string targetDevice = GetMonitorDeviceNameFromHandle(hMonitor);
            if (string.IsNullOrWhiteSpace(targetDevice))
            {
                return true;
            }

            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
            {
                return true;
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
            {
                return true;
            }

            for (uint i = 0; i < pathCount; i++)
            {
                var srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = 1, // DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref srcName) == 0)
                {
                    string gdiName = srcName.viewGdiDeviceName ?? string.Empty;
                    if (string.Equals(gdiName, targetDevice, StringComparison.OrdinalIgnoreCase))
                    {
                        return ClassifyOutputTechnologyIsInternal(paths[i].targetInfo.outputTechnology);
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return true;
    }

    private static string GetMonitorDeviceNameFromHandle(IntPtr hMonitor)
    {
        try
        {
            var mi = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
            if (GetMonitorInfoW(hMonitor, ref mi))
            {
                return mi.szDevice?.TrimEnd('\0') ?? string.Empty;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return string.Empty;
    }

    // ── DDC/CI & DisplayConfig P/Invoke ──────────────────────────────

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public int rcLeft, rcTop, rcRight, rcBottom;
        public int rcWorkLeft, rcWorkTop, rcWorkRight, rcWorkBottom;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO { }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor, out uint numberOfPhysicalMonitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor, uint physicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] physicalMonitorArray);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(
        uint physicalMonitorArraySize,
        [In] PHYSICAL_MONITOR[] physicalMonitorArray);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(
        IntPtr hMonitor, out uint minimumBrightness,
        out uint currentBrightness, out uint maximumBrightness);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(
        IntPtr hMonitor, uint newBrightness);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }
}
