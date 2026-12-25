using LumiereMediaPlayer.Helpers;
using System;
using System.Runtime.InteropServices;
using LumiereMediaPlayer.Services;
using Microsoft.Graphics.Display;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Windows.Foundation;

namespace LumiereMediaPlayer.Services.Display;

public enum DisplayProfileKind
{
    StandardSdr,            // Standard sRGB SDR (<= 300 nits)
    WideColorGamutSdr,      // Wide color gamut SDR (DCI-P3 / AdobeRGB)
    EntryHdr,               // DisplayHDR 400 / Laptop HDR (350-550 nits)
    TrueHdrOledOrMiniLed    // High-end HDR (>= 600 nits, OLED / Mini-LED)
}

internal readonly record struct DxgiMonitorColorMetrics(
    bool Found,
    int PixelWidth,
    int PixelHeight,
    uint BitsPerColor,
    uint ColorSpace,
    float MinLuminance,
    float MaxLuminance,
    float MaxFullFrameLuminance,
    Point RedPrimary,
    Point GreenPrimary,
    Point BluePrimary,
    ulong AdapterLuid = 0,
    string DeviceName = "");

internal readonly record struct WindowsVideoHdrStreamingSettings(
    bool EnableHdrForPlayback,
    float EdrMaxLuminance,
    bool VideoQualityOnBattery);

internal readonly record struct ResolvedDisplayColorProfile(
    DisplayAdvancedColorKind CurrentColorKind,
    bool IsHdrActive,
    bool CanStreamHdr,
    bool EnableHdrForPlayback,
    float SdrWhiteLevelInNits,
    float MaxLuminanceInNits,
    float MinLuminanceInNits,
    float MaxFullFrameLuminanceInNits,
    float EdrMaxLuminanceInNits,
    bool SupportsHdr10,
    bool SupportsWcg,
    float GamutAreaRatioToSrgb,
    int MonitorPixelWidth,
    int MonitorPixelHeight,
    uint BitsPerColor,
    DisplayProfileKind ActiveProfile,
    bool IsOnBatteryPower = false,
    bool VideoQualityOnBattery = true,
    ulong MonitorAdapterLuid = 0,
    string MonitorDeviceName = "");

/// <summary>
/// Single authoritative source for display advanced-color state, DXGI output luminance metrics,
/// and Windows HDR Video Streaming (EDR) hardware characterization across monitors.
/// </summary>
public sealed class AdvancedColorDisplayManager : IDisplayManager
{
    private const uint MonitorDefaultToNearest = 2u;
    private const float SrgbPrimariesArea = 0.11205f;
    private static readonly Guid IidDxgiFactory1 = new("770AAE78-F26F-4DBA-A829-253C83D1B387");
    private static readonly Guid IidDxgiAdapter1 = new("29038F61-3839-4626-91FD-086879011A05");
    private static readonly Guid IidDxgiOutput6 = new("068346E8-AAEC-4B84-ADD7-137F513F77A1");

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatusNative
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DxgiOutputDesc1Native
    {
        public fixed char DeviceName[32];
        public NativeRect DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
        public uint BitsPerColor;
        public uint ColorSpace;
        public fixed float RedPrimary[2];
        public fixed float GreenPrimary[2];
        public fixed float BluePrimary[2];
        public fixed float WhitePoint[2];
        public float MinLuminance;
        public float MaxLuminance;
        public float MaxFullFrameLuminance;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatusNative lpSystemPowerStatus);

    internal static bool QueryIsOnBatteryPower()
    {
        try
        {
            if (GetSystemPowerStatus(out var status))
            {
                return status.ACLineStatus == 0;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    private DisplayInformation? _displayInfo;
    private IntPtr _hwnd;
    private IntPtr _lastMonitorHandle;
    private string _lastLoggedDisplaySummary = "";

    private static void LogHdrDisplay(string message)
    {
        System.Diagnostics.Debug.WriteLine(message);
        Diagnostics.LumiereDiagnosticsLogger.Log(message);
    }

    // ── Current state ────────────────────────────────────────────────
    private volatile bool _isHdrActive;
    private volatile bool _canStreamHdr;
    private volatile bool _enableHdrForPlayback;
    private volatile bool _isOnBatteryPower;
    private volatile bool _videoQualityOnBattery = true;
    private ulong _monitorAdapterLuid;
    private string _monitorDeviceName = string.Empty;
    private float _sdrWhiteLevelInNits = 80f;
    private float _maxLuminanceInNits = 300f;
    private float _minLuminanceInNits = 0.1f;
    private float _maxFullFrameLuminanceInNits = 250f;
    private float _edrMaxLuminanceInNits;
    private volatile bool _supportsHdr10;
    private volatile bool _supportsWcg;
    private float _gamutAreaRatioToSrgb = 1.0f;
    private int _monitorPixelWidth;
    private int _monitorPixelHeight;
    private uint _bitsPerColor = 8u;
    private DisplayProfileKind _activeProfile = DisplayProfileKind.StandardSdr;
    private DisplayAdvancedColorKind _currentColorKind = DisplayAdvancedColorKind.StandardDynamicRange;

    // ── Events ───────────────────────────────────────────────────────
    public event EventHandler? AdvancedColorInfoChanged;

    // ── Public properties ─────────────────────────────────────────────
    public bool IsHdrActive => _isHdrActive;
    public bool IsWcgActive => _currentColorKind == DisplayAdvancedColorKind.WideColorGamut;
    public bool CanStreamHdr => _canStreamHdr;
    public bool IsHdrStreamingCapableOnly => !_isHdrActive && _canStreamHdr;
    public bool IsOnBatteryPower => _isOnBatteryPower;
    public bool VideoQualityOnBattery => _videoQualityOnBattery;
    public ulong MonitorAdapterLuid => _monitorAdapterLuid;
    public string MonitorDeviceName => _monitorDeviceName;
    public bool EnableHdrForPlayback => _enableHdrForPlayback;
    public float SdrWhiteLevelInNits => _sdrWhiteLevelInNits;
    public float MaxLuminanceInNits => _maxLuminanceInNits;
    public float MinLuminanceInNits => _minLuminanceInNits;
    public float MaxFullFrameLuminanceInNits => _maxFullFrameLuminanceInNits;
    public float EdrMaxLuminanceInNits => _edrMaxLuminanceInNits;
    public bool SupportsHdr10 => _supportsHdr10;
    public bool SupportsWcg => _supportsWcg;
    public float GamutAreaRatioToSrgb => _gamutAreaRatioToSrgb;
    public int MonitorPixelWidth => _monitorPixelWidth;
    public int MonitorPixelHeight => _monitorPixelHeight;
    public uint BitsPerColor => _bitsPerColor;
    public DisplayProfileKind ActiveDisplayProfile => _activeProfile;
    public DisplayAdvancedColorKind CurrentColorKind => _currentColorKind;

    public string DisplayProfileSummary => _activeProfile switch
    {
        DisplayProfileKind.TrueHdrOledOrMiniLed =>
            $"High-End HDR Display ({_maxLuminanceInNits:F0} nits peak, {_maxFullFrameLuminanceInNits:F0} nits sustained)",
        DisplayProfileKind.EntryHdr =>
            $"Entry HDR Display ({_maxLuminanceInNits:F0} nits peak)",
        DisplayProfileKind.WideColorGamutSdr => _canStreamHdr
            ? $"Wide Color Gamut + HDR Streaming ({_maxLuminanceInNits:F0} nits EDR)"
            : "Wide Color Gamut Display (DCI-P3 SDR)",
        _ => _canStreamHdr
            ? $"HDR Video Streaming Display ({_maxLuminanceInNits:F0} nits EDR, {_sdrWhiteLevelInNits:F0} nits SDR white)"
            : $"Standard sRGB Display ({_sdrWhiteLevelInNits:F0} nits white)"
    };

    public AdvancedColorDisplayManager() { }

    public void InitializeForWindow(Window window)
    {
        try
        {
            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            _lastMonitorHandle = _hwnd != IntPtr.Zero ? MonitorFromWindow(_hwnd, MonitorDefaultToNearest) : IntPtr.Zero;
            var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);

            if (_displayInfo != null)
            {
                try { _displayInfo.AdvancedColorInfoChanged -= OnAdvancedColorInfoChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            _displayInfo = DisplayInformation.CreateForWindowId(windowId);
            _displayInfo.AdvancedColorInfoChanged += OnAdvancedColorInfoChanged;
            UpdateColorInfo();
        }
        catch (Exception ex)
        {
            LogHdrDisplay($"[HDR] Failed to init DisplayInformation: {ex.Message}");
        }
    }

    internal void NotifyWindowMonitorOrDpiChanged(bool forceRefresh = false)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            IntPtr hMon = MonitorFromWindow(_hwnd, MonitorDefaultToNearest);
            if (forceRefresh || (hMon != IntPtr.Zero && hMon != _lastMonitorHandle))
            {
                _lastMonitorHandle = hMon;
                UpdateColorInfo();
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void OnAdvancedColorInfoChanged(DisplayInformation sender, object args)
    {
        UpdateColorInfo();
    }

    public void UpdateColorInfo()
    {
        if (_displayInfo == null) return;

        try
        {
            var aci = _displayInfo.GetAdvancedColorInfo();
            bool availableHdr = aci.IsAdvancedColorKindAvailable(DisplayAdvancedColorKind.HighDynamicRange);
            bool availableWcg = aci.IsAdvancedColorKindAvailable(DisplayAdvancedColorKind.WideColorGamut);
            bool supportsHdr10Meta = aci.IsHdrMetadataFormatCurrentlySupported(DisplayHdrMetadataFormat.Hdr10)
                                  || aci.IsHdrMetadataFormatCurrentlySupported(DisplayHdrMetadataFormat.Hdr10Plus);

            var dxgiMetrics = _hwnd != IntPtr.Zero
                ? TryQueryMonitorDxgiMetrics(_hwnd)
                : default;
            var videoStreaming = ReadWindowsVideoStreamingHdrSettings();
            bool onBattery = QueryIsOnBatteryPower();

            var resolved = ResolveDisplayColorProfile(
                currentKind: aci.CurrentAdvancedColorKind,
                availableHdrKind: availableHdr,
                availableWcgKind: availableWcg,
                supportsHdr10Meta: supportsHdr10Meta,
                aciMaxLuminance: (float)aci.MaxLuminanceInNits,
                aciFullFrameLuminance: (float)aci.MaxAverageFullFrameLuminanceInNits,
                aciMinLuminance: (float)aci.MinLuminanceInNits,
                aciSdrWhiteLevel: (float)aci.SdrWhiteLevelInNits,
                aciRed: aci.RedPrimary,
                aciGreen: aci.GreenPrimary,
                aciBlue: aci.BluePrimary,
                dxgi: dxgiMetrics,
                videoSettings: videoStreaming,
                isOnBattery: onBattery);

            ApplyResolvedProfile(resolved);

            string displaySummary =
                $"[HDR Display] Profile: {_activeProfile}, Kind: {_currentColorKind}, StreamHdr: {_canStreamHdr} (WinReg={_enableHdrForPlayback}, EDR={_edrMaxLuminanceInNits:F0}, Battery={_isOnBatteryPower}, BatQuality={_videoQualityOnBattery}), " +
                $"Peak: {_maxLuminanceInNits:F0} nits, FullFrame: {_maxFullFrameLuminanceInNits:F0} nits, White: {_sdrWhiteLevelInNits:F0} nits, Min: {_minLuminanceInNits:F4} nits, " +
                $"GamutRatio: {_gamutAreaRatioToSrgb:F2}x, Size: {_monitorPixelWidth}x{_monitorPixelHeight}@{_bitsPerColor}bpc, Output={_monitorDeviceName}, AdapterLUID=0x{_monitorAdapterLuid:X}";
            if (displaySummary != _lastLoggedDisplaySummary)
            {
                _lastLoggedDisplaySummary = displaySummary;
                LogHdrDisplay(displaySummary);
            }

            App.MainDispatcher?.TryEnqueue(() =>
            {
                AdvancedColorInfoChanged?.Invoke(this, EventArgs.Empty);
            });
        }
        catch (Exception ex)
        {
            LogHdrDisplay($"[HDR Display] Failed to read AdvancedColorInfo: {ex.Message}");
        }
    }

    private void ApplyResolvedProfile(ResolvedDisplayColorProfile resolved)
    {
        _currentColorKind = resolved.CurrentColorKind;
        _isHdrActive = resolved.IsHdrActive;
        _canStreamHdr = resolved.CanStreamHdr;
        _enableHdrForPlayback = resolved.EnableHdrForPlayback;
        _isOnBatteryPower = resolved.IsOnBatteryPower;
        _videoQualityOnBattery = resolved.VideoQualityOnBattery;
        _monitorAdapterLuid = resolved.MonitorAdapterLuid;
        _monitorDeviceName = resolved.MonitorDeviceName;
        _sdrWhiteLevelInNits = resolved.SdrWhiteLevelInNits;
        _maxLuminanceInNits = resolved.MaxLuminanceInNits;
        _minLuminanceInNits = resolved.MinLuminanceInNits;
        _maxFullFrameLuminanceInNits = resolved.MaxFullFrameLuminanceInNits;
        _edrMaxLuminanceInNits = resolved.EdrMaxLuminanceInNits;
        _supportsHdr10 = resolved.SupportsHdr10;
        _supportsWcg = resolved.SupportsWcg;
        _gamutAreaRatioToSrgb = resolved.GamutAreaRatioToSrgb;
        _monitorPixelWidth = resolved.MonitorPixelWidth;
        _monitorPixelHeight = resolved.MonitorPixelHeight;
        _bitsPerColor = resolved.BitsPerColor;
        _activeProfile = resolved.ActiveProfile;
    }

    internal static ResolvedDisplayColorProfile ResolveDisplayColorProfile(
        bool isHdrKind,
        bool isWcgKind,
        bool availableHdrKind,
        bool availableWcgKind,
        bool supportsHdr10Meta,
        float aciMaxLuminance,
        float aciFullFrameLuminance,
        float aciMinLuminance,
        float aciSdrWhiteLevel,
        Point aciRed,
        Point aciGreen,
        Point aciBlue,
        WindowsVideoHdrStreamingSettings videoSettings = default,
        bool isOnBattery = false)
        => ResolveDisplayColorProfile(
            isHdrKind
                ? DisplayAdvancedColorKind.HighDynamicRange
                : (isWcgKind ? DisplayAdvancedColorKind.WideColorGamut : DisplayAdvancedColorKind.StandardDynamicRange),
            availableHdrKind, availableWcgKind, supportsHdr10Meta,
            aciMaxLuminance, aciFullFrameLuminance, aciMinLuminance, aciSdrWhiteLevel,
            aciRed, aciGreen, aciBlue,
            dxgi: default,
            videoSettings: videoSettings,
            isOnBattery: isOnBattery);

    internal static ResolvedDisplayColorProfile ResolveDisplayColorProfile(
        DisplayAdvancedColorKind currentKind,
        bool availableHdrKind,
        bool availableWcgKind,
        bool supportsHdr10Meta,
        float aciMaxLuminance,
        float aciFullFrameLuminance,
        float aciMinLuminance,
        float aciSdrWhiteLevel,
        Point aciRed,
        Point aciGreen,
        Point aciBlue,
        DxgiMonitorColorMetrics dxgi,
        WindowsVideoHdrStreamingSettings videoSettings,
        bool isOnBattery = false)
    {
        bool isHdrActive = currentKind == DisplayAdvancedColorKind.HighDynamicRange;
        float whiteNits = float.IsFinite(aciSdrWhiteLevel) ? Math.Clamp(aciSdrWhiteLevel, 80f, 480f) : 80f;

        // Detect Windows "HDR video streaming: Supported" / EDR laptops even when "HDR games, apps and more: Not supported"
        bool edrPermittedOnPower = !isOnBattery || videoSettings.VideoQualityOnBattery;
        bool enableHdrForPlayback = videoSettings.EnableHdrForPlayback;
        float edrNits = float.IsFinite(videoSettings.EdrMaxLuminance) && videoSettings.EdrMaxLuminance > 0f
            ? Math.Clamp(videoSettings.EdrMaxLuminance, 180f, 1600f)
            : 0f;

        bool canStreamHdr = isHdrActive
                         || (enableHdrForPlayback && edrPermittedOnPower);

        float dxgiPeak = dxgi.Found && float.IsFinite(dxgi.MaxLuminance) ? dxgi.MaxLuminance : 0f;
        float rawPeak = MathF.Max(float.IsFinite(aciMaxLuminance) ? aciMaxLuminance : 0f, dxgiPeak);
        if (canStreamHdr)
        {
            float fallbackEdrPeak = edrNits >= 180f ? edrNits : MathF.Max(whiteNits * 1.35f, 260f);
            rawPeak = MathF.Max(rawPeak, fallbackEdrPeak);
        }
        float maxNits = MathF.Max(whiteNits, rawPeak > 0f ? rawPeak : 250f);

        float dxgiFull = dxgi.Found && float.IsFinite(dxgi.MaxFullFrameLuminance) ? dxgi.MaxFullFrameLuminance : 0f;
        float rawFull = MathF.Max(float.IsFinite(aciFullFrameLuminance) ? aciFullFrameLuminance : 0f, dxgiFull);
        float maxFullFrame = rawFull >= 80f
            ? MathF.Min(maxNits, rawFull)
            : (isHdrActive && maxNits >= 550f ? MathF.Min(maxNits, MathF.Max(250f, maxNits * 0.40f)) : maxNits);

        float dxgiMin = dxgi.Found && float.IsFinite(dxgi.MinLuminance) && dxgi.MinLuminance >= 0f ? dxgi.MinLuminance : float.MaxValue;
        float aciMin = float.IsFinite(aciMinLuminance) && aciMinLuminance >= 0f ? aciMinLuminance : float.MaxValue;
        float minNits = MathF.Min(dxgiMin, aciMin);
        if (!float.IsFinite(minNits) || minNits > 20f)
        {
            minNits = isHdrActive ? 0.05f : 0.1f;
        }

        Point r = HasValidChromaticity(aciRed) ? aciRed : (dxgi.Found && HasValidChromaticity(dxgi.RedPrimary) ? dxgi.RedPrimary : new Point(0.640, 0.330));
        Point g = HasValidChromaticity(aciGreen) ? aciGreen : (dxgi.Found && HasValidChromaticity(dxgi.GreenPrimary) ? dxgi.GreenPrimary : new Point(0.300, 0.600));
        Point b = HasValidChromaticity(aciBlue) ? aciBlue : (dxgi.Found && HasValidChromaticity(dxgi.BluePrimary) ? dxgi.BluePrimary : new Point(0.150, 0.060));
        float gamutRatio = ComputeGamutAreaRatioToSrgb(r, g, b);

        bool supportsHdr10 = isHdrActive || supportsHdr10Meta || availableHdrKind;
        bool supportsWcg = currentKind == DisplayAdvancedColorKind.WideColorGamut
                        || availableWcgKind
                        || gamutRatio >= 1.15f;

        DisplayProfileKind profile;
        if (isHdrActive && maxNits >= 550f)
        {
            profile = DisplayProfileKind.TrueHdrOledOrMiniLed;
        }
        else if (isHdrActive || (supportsHdr10 && maxNits >= 350f))
        {
            profile = DisplayProfileKind.EntryHdr;
        }
        else if (supportsWcg)
        {
            profile = DisplayProfileKind.WideColorGamutSdr;
        }
        else
        {
            profile = DisplayProfileKind.StandardSdr;
        }

        return new ResolvedDisplayColorProfile(
            CurrentColorKind: currentKind,
            IsHdrActive: isHdrActive,
            CanStreamHdr: canStreamHdr,
            EnableHdrForPlayback: enableHdrForPlayback,
            SdrWhiteLevelInNits: whiteNits,
            MaxLuminanceInNits: maxNits,
            MinLuminanceInNits: minNits,
            MaxFullFrameLuminanceInNits: maxFullFrame,
            EdrMaxLuminanceInNits: edrNits,
            SupportsHdr10: supportsHdr10,
            SupportsWcg: supportsWcg,
            GamutAreaRatioToSrgb: gamutRatio,
            MonitorPixelWidth: dxgi.Found ? dxgi.PixelWidth : 0,
            MonitorPixelHeight: dxgi.Found ? dxgi.PixelHeight : 0,
            BitsPerColor: dxgi.Found && dxgi.BitsPerColor >= 6 ? dxgi.BitsPerColor : (isHdrActive ? 10u : 8u),
            ActiveProfile: profile,
            IsOnBatteryPower: isOnBattery,
            VideoQualityOnBattery: videoSettings.VideoQualityOnBattery,
            MonitorAdapterLuid: dxgi.Found ? dxgi.AdapterLuid : 0UL,
            MonitorDeviceName: dxgi.Found ? dxgi.DeviceName : string.Empty);
    }

    private static bool HasValidChromaticity(Point p) =>
        double.IsFinite(p.X) && double.IsFinite(p.Y) && p.X > 0.01 && p.Y > 0.01 && p.X + p.Y <= 1.05;

    internal static float ComputeGamutAreaRatioToSrgb(Point r, Point g, Point b)
    {
        double area = 0.5 * Math.Abs(
            r.X * (g.Y - b.Y) +
            g.X * (b.Y - r.Y) +
            b.X * (r.Y - g.Y));
        if (area <= 0.02 || !double.IsFinite(area))
        {
            return 1.0f;
        }

        return Math.Clamp((float)(area / SrgbPrimariesArea), 0.7f, 2.0f);
    }

    internal static WindowsVideoHdrStreamingSettings ReadWindowsVideoStreamingHdrSettings()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\VideoSettings");
            if (key == null)
            {
                return default;
            }

            bool enablePlayback = ConvertToInt(key.GetValue("EnableHDRForPlayback")) != 0;
            float userEdr = ConvertToFloat(key.GetValue("UserSetEDRMaxLuminance"));
            float sysEdr = ConvertToFloat(key.GetValue("EDRMaxLuminance"));
            float edr = userEdr > 0f ? userEdr : sysEdr;
            bool batteryQual = ConvertToInt(key.GetValue("VideoQualityOnBattery")) != 0;
            return new WindowsVideoHdrStreamingSettings(enablePlayback, edr, batteryQual);
        }
        catch
        {
            return default;
        }
    }

    private static int ConvertToInt(object? val)
    {
        if (val is int i) return i;
        if (val is uint u) return (int)u;
        if (val is long l) return (int)l;
        return 0;
    }

    private static float ConvertToFloat(object? val)
    {
        if (val is int i) return i;
        if (val is uint u) return u;
        if (val is float f) return f;
        if (val is double d) return (float)d;
        return 0f;
    }

    private static unsafe DxgiMonitorColorMetrics TryQueryMonitorDxgiMetrics(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return default;
        }

        IntPtr targetMonitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (targetMonitor == IntPtr.Zero)
        {
            return default;
        }

        IntPtr pFactory = IntPtr.Zero;
        try
        {
            Guid iidFactory = IidDxgiFactory1;
            if (CreateDXGIFactory1(in iidFactory, out pFactory) < 0 || pFactory == IntPtr.Zero)
            {
                return default;
            }

            IntPtr* vtblFactory = *(IntPtr**)pFactory;
            // IDXGIFactory1::EnumAdapters1 is slot 12
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtblFactory[12];

            for (uint aIdx = 0; ; aIdx++)
            {
                IntPtr pAdapter = IntPtr.Zero;
                int hrA = enumAdapters1(pFactory, aIdx, &pAdapter);
                if (hrA < 0 || pAdapter == IntPtr.Zero)
                {
                    break;
                }

                try
                {
                    IntPtr* vtblAdapter = *(IntPtr**)pAdapter;
                    ulong adapterLuid = 0UL;
                    Guid iidAdapter1 = IidDxgiAdapter1;
                    if (Marshal.QueryInterface(pAdapter, in iidAdapter1, out IntPtr pAdapter1) == 0 && pAdapter1 != IntPtr.Zero)
                    {
                        try
                        {
                            IntPtr* vtblAdapter1 = *(IntPtr**)pAdapter1;
                            var getAdapterDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc1Native*, int>)vtblAdapter1[10];
                            DxgiAdapterDesc1Native aDesc = default;
                            if (getAdapterDesc1(pAdapter1, &aDesc) >= 0)
                            {
                                adapterLuid = ((ulong)(uint)aDesc.LuidHigh << 32) | aDesc.LuidLow;
                            }
                        }
                        finally
                        {
                            Marshal.Release(pAdapter1);
                        }
                    }

                    // IDXGIAdapter::EnumOutputs is slot 7
                    var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtblAdapter[7];

                    for (uint oIdx = 0; ; oIdx++)
                    {
                        IntPtr pOutput = IntPtr.Zero;
                        int hrO = enumOutputs(pAdapter, oIdx, &pOutput);
                        if (hrO < 0 || pOutput == IntPtr.Zero)
                        {
                            break;
                        }

                        try
                        {
                            Guid iidOut6 = IidDxgiOutput6;
                            if (Marshal.QueryInterface(pOutput, in iidOut6, out IntPtr pOutput6) == 0 && pOutput6 != IntPtr.Zero)
                            {
                                try
                                {
                                    IntPtr* vtblOut6 = *(IntPtr**)pOutput6;
                                    // IDXGIOutput6::GetDesc1 is slot 27
                                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DxgiOutputDesc1Native*, int>)vtblOut6[27];
                                    DxgiOutputDesc1Native desc = default;
                                    if (getDesc1(pOutput6, &desc) >= 0 && desc.Monitor == targetMonitor)
                                    {
                                        int pxW = Math.Max(0, desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left);
                                        int pxH = Math.Max(0, desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top);
                                        string devName = new string(desc.DeviceName).TrimEnd('\0', ' ');
                                        return new DxgiMonitorColorMetrics(
                                            Found: true,
                                            PixelWidth: pxW,
                                            PixelHeight: pxH,
                                            BitsPerColor: desc.BitsPerColor,
                                            ColorSpace: desc.ColorSpace,
                                            MinLuminance: desc.MinLuminance,
                                            MaxLuminance: desc.MaxLuminance,
                                            MaxFullFrameLuminance: desc.MaxFullFrameLuminance,
                                            RedPrimary: new Point(desc.RedPrimary[0], desc.RedPrimary[1]),
                                            GreenPrimary: new Point(desc.GreenPrimary[0], desc.GreenPrimary[1]),
                                            BluePrimary: new Point(desc.BluePrimary[0], desc.BluePrimary[1]),
                                            AdapterLuid: adapterLuid,
                                            DeviceName: devName);
                                    }
                                }
                                finally
                                {
                                    Marshal.Release(pOutput6);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.Release(pOutput);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(pAdapter);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        finally
        {
            if (pFactory != IntPtr.Zero)
            {
                Marshal.Release(pFactory);
            }
        }

        return default;
    }
}
