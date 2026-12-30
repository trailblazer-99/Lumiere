using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Supplies the GPU-aligned desktop background bitmap for windowed <see cref="AppThemeBackdrop.Lumen"/>
/// modes: <see cref="LumenBackgroundMode.Desktop"/> (wallpaper-mapped refraction) and
/// <see cref="LumenBackgroundMode.LiveDesktop"/> (DXGI Desktop Duplication with cached full-monitor
/// re-crop during window drags, hybrid-GPU shared-texture fallback, HDR scRGB detection, rotation
/// tracking, and guaranteed <c>WDA_NONE</c> teardown). Returns empty in <see cref="LumenBackgroundMode.Acrylic"/>.
/// </summary>
public sealed class LumenDesktopBackdropService
{
    public static LumenDesktopBackdropService Instance { get; } = new();

    public enum DesktopWallpaperPosition
    {
        Center = 0,
        Tile = 1,
        Stretch = 2,
        Fit = 3,
        Fill = 4,
        Span = 5
    }

    public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
    }

    public readonly record struct CropRegion(
        int SrcLeft,
        int SrcTop,
        int SrcRight,
        int SrcBottom,
        int DstX,
        int DstY)
    {
        public int Width => Math.Max(0, SrcRight - SrcLeft);
        public int Height => Math.Max(0, SrcBottom - SrcTop);
        public bool IsEmpty => Width <= 0 || Height <= 0;
    }

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int CLSCTX_LOCAL_SERVER = 4;
    private const int MAX_WALLPAPER_DIM = 3840;
    private const int DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    private const int DXGI_FORMAT_R10G10B10A2_UNORM = 24;
    private const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const int D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const int D3D11_BIND_RENDER_TARGET = 0x20;
    private const int D3D11_RESOURCE_MISC_SHARED = 0x2;
    private const int D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX = 0x100;
    private const uint WAIT_OBJECT_0 = 0x00000000;
    private const int D3D11_SDK_VERSION = 7;
    private const int D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    private const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    private const int CaptureIntervalMs = 16;

    private static readonly Guid ClsidDesktopWallpaper = new("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD");
    private static readonly Guid IidDesktopWallpaper = new("B92B56A9-8B55-4E14-9A89-0199BBB6F93B");
    private static readonly Guid IidDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidDxgiResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
    private static readonly Guid IidDxgiKeyedMutex = new("9d8e1289-d7b3-465f-8126-250e349af85d");
    private static readonly Guid IidDxgiOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IidDxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    private static readonly Guid IidD3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
    private static readonly Guid IidD3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly object _sync = new();
    private IntPtr _hwnd;
    private IntPtr _affinityExcludedHwnd;
    private double _clientWidthDip = 1200.0;
    private double _clientHeightDip = 800.0;
    private double _dpiScale = 1.0;
    private bool _isActive;
    private bool _isPaused;
    private LumenBackgroundMode _requestedMode = LumenBackgroundMode.Acrylic;
    private bool _liveFallbackActive;
    private string? _statusMessage;
    private string _statusDetail = "Desktop Acrylic (DWM)";

    // Wallpaper state
    private CanvasBitmap? _wallpaperBitmap;
    private CanvasDevice? _wallpaperDevice;
    private int _loadedWallpaperOriginalW;
    private int _loadedWallpaperOriginalH;
    private long _lastWallpaperCheckTicks;
    private string? _loadedWallpaperPath;
    private long _loadedWallpaperWriteTicks;
    private DesktopWallpaperPosition _wallpaperPosition = DesktopWallpaperPosition.Fill;
    private Rect _wallpaperRectInRoot;
    private PixelRect _currentMonitorRect;
    private int _wallpaperLoadEpoch;

    // Live DXGI duplication state (primary device = Win2D shared D3D11 device)
    private readonly object _liveCaptureLock = new();
    private Thread? _liveCaptureThread;
    private AutoResetEvent? _liveCaptureWake;
    private CancellationTokenSource? _liveCaptureCts;
    private int _liveRecropRequested;
    private byte[] _dirtyRectBuffer = new byte[1024];
    private IntPtr _duplication;
    private IntPtr _d3dDevice;          // Win2D shared ID3D11Device
    private IntPtr _d3dContext;         // Win2D shared ID3D11DeviceContext
    private IntPtr _captureDevice;      // Owning adapter ID3D11Device (same as _d3dDevice on direct GPU)
    private IntPtr _captureContext;     // Owning adapter ID3D11DeviceContext
    private bool _isHybridSharedGpu;
    private IntPtr _hybridSrcSharedTex; // Shared texture on _captureDevice
    private IntPtr _hybridDstSharedTex; // Opened shared texture on _d3dDevice
    private IntPtr _captureKeyedMutex;  // IDXGIKeyedMutex on _hybridSrcSharedTex (if supported)
    private IntPtr _win2dKeyedMutex;    // IDXGIKeyedMutex on _hybridDstSharedTex (if supported)
    private IntPtr _fullMonitorTexture; // Cached full monitor texture on _d3dDevice for zero-lag drag re-crop
    private PixelRect _validFullSubrect;
    private int _fullTexW;
    private int _fullTexH;
    private int _fullTexFmt;
    private int _consecutiveTimeouts;
    private int _currentLivePollMs = CaptureIntervalMs;
    private long _lastWindowMoveTicks;
    private int _perfLiveFrames;
    private int _perfLiveTimeouts;
    private long _perfLiveLastLogTicks;
    private double _perfLastCopyAreaPct = 100.0;
    private bool _hasFullMonitorFrame;
    private bool _protectedContentDetected;
    private IntPtr _cropTexture;
    private IntPtr _cropRtv;
    private IDirect3DSurface? _cropDxSurface;
    private CanvasBitmap? _liveBitmap;
    private CanvasRenderTarget? _uprightSdrTarget;
    private Microsoft.Graphics.Canvas.Effects.ColorMatrixEffect? _hdrScaleEffect;
    private CanvasDevice? _liveDevice;
    private int _cropTexW;
    private int _cropTexH;
    private int _cropTexFmt;
    private bool _cropIsRtvBound;
    private int _uprightW;
    private int _uprightH;
    private int _lastCropClientX = int.MinValue;
    private int _lastCropClientY = int.MinValue;
    private int _lastCropClientW;
    private int _lastCropClientH;
    private PixelRect _duplOutputRect;
    private int _activeRotationDegrees;
    private float _activeHdrWhiteScale;
    private bool _duplRecreatedOnce;
    private DispatcherQueue? _dispatcherQueue;
    private CanvasDevice? _deviceLostHooked;

    public event Action? BackdropUpdated;
    public event Action? StatusChanged;

    public bool IsActive => _isActive;
    public LumenBackgroundMode RequestedMode => _requestedMode;
    public LumenBackgroundMode EffectiveMode =>
        _requestedMode == LumenBackgroundMode.LiveDesktop && _liveFallbackActive
            ? LumenBackgroundMode.Desktop
            : _requestedMode;
    public bool IsLiveDesktopFallbackActive => _liveFallbackActive;
    public string? StatusMessage => _statusMessage;
    public string StatusDetail => _statusDetail;
    // LiveDesktop HDR frames are pre-tonemapped & sRGB-encoded into SDR inside this service so
    // neither MainWindow's base canvas nor composited SDR UI lenses ever double-tonemap.
    public float ActiveDesktopHdrWhiteScale => 0f;
    public float ActiveRawHdrWhiteScale => EffectiveMode == LumenBackgroundMode.LiveDesktop ? _activeHdrWhiteScale : 0f;
    // Emitted LiveDesktop bitmaps are always upright in desktop orientation.
    public int ActiveRotationDegrees => 0;
    public int ActiveRawRotationDegrees => EffectiveMode == LumenBackgroundMode.LiveDesktop ? _activeRotationDegrees : 0;

    private readonly IDisposable _memoryTrimToken;
    private readonly IDisposable? _memoryStatsToken;

    private LumenDesktopBackdropService()
    {
        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("LumenDesktopBackdropService", tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                ReleaseTransientTargets(includeWallpaper: !_isActive || _isPaused);
            }
            else if (tier == MemoryTrimTier.Normal && (!_isActive || _isPaused))
            {
                ReleaseTransientTargets(includeWallpaper: !_isActive);
            }
        });
        if (App.Services != null)
        {
            _memoryStatsToken = AppServices.MemoryDiagnostics.RegisterProvider(
                "LumenDesktopBackdrop",
                GetMemoryStats);
        }
    }

    public void ReleaseTransientTargets(bool includeWallpaper)
    {
        lock (_liveCaptureLock)
        {
            try { _uprightSdrTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _uprightSdrTarget = null;
            _uprightW = 0;
            _uprightH = 0;
            if (!_isActive || _isPaused)
            {
                try { _liveBitmap?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _liveBitmap = null;
            }
        }
        if (includeWallpaper)
        {
            DisposeWallpaperResources();
        }
    }

    public Services.Diagnostics.MemorySubsystemStats GetMemoryStats()
    {
        long bytes = 0;
        int items = 0;
        var wp = _wallpaperBitmap;
        if (wp != null)
        {
            bytes += (long)wp.SizeInPixels.Width * (long)wp.SizeInPixels.Height * 4L;
            items++;
        }
        var live = _liveBitmap;
        if (live != null)
        {
            bytes += (long)live.SizeInPixels.Width * (long)live.SizeInPixels.Height * 4L;
            items++;
        }
        var upright = _uprightSdrTarget;
        if (upright != null)
        {
            bytes += (long)upright.SizeInPixels.Width * (long)upright.SizeInPixels.Height * 4L;
            items++;
        }
        return new Services.Diagnostics.MemorySubsystemStats("LumenDesktopBackdrop", bytes, items);
    }

    /// <summary>
    /// Returns true only for modes backed by LumenDesktopBackdropService's wallpaper or DXGI live canvas.
    /// </summary>
    public static bool IsDesktopCaptureMode(LumenBackgroundMode mode) =>
        mode is LumenBackgroundMode.Desktop or LumenBackgroundMode.LiveDesktop;

    public void Configure(
        IntPtr hwnd,
        bool isLumenThemeActive,
        LumenBackgroundMode mode,
        double clientWidthDip,
        double clientHeightDip,
        double dpiScale,
        DispatcherQueue? dispatcherQueue = null,
        bool isPaused = false)
    {
        if (dispatcherQueue != null)
        {
            _dispatcherQueue = dispatcherQueue;
        }

        _hwnd = hwnd;
        _clientWidthDip = Math.Max(1.0, clientWidthDip);
        _clientHeightDip = Math.Max(1.0, clientHeightDip);
        _dpiScale = ResolveEffectiveDpiScale(hwnd, dpiScale);
        _isPaused = isPaused;

        bool shouldBeActive = isLumenThemeActive &&
            hwnd != IntPtr.Zero &&
            IsDesktopCaptureMode(mode) &&
            !LumenVideoFrameService.IsHighContrastActive &&
            Services.Theme.SystemAccentProvider.IsTransparencyEnabled;

        bool modeChanged = _requestedMode != mode || _isActive != shouldBeActive;
        _requestedMode = mode;
        _isActive = shouldBeActive;

        if (!shouldBeActive)
        {
            StopLiveCapture(restoreAffinity: true);
            if (!IsDesktopCaptureMode(mode))
            {
                DisposeWallpaperResources();
            }
            string idleDetail = mode switch
            {
                LumenBackgroundMode.Acrylic => "Desktop Acrylic (DWM)",
                LumenBackgroundMode.Mica => "Mica (Base)",
                LumenBackgroundMode.MicaAlt => "Mica Alt (BaseAlt)",
                LumenBackgroundMode.Fluent => "Fluent 2 (Mica Alt)",
                LumenBackgroundMode.Solid => "Solid matte",
                LumenBackgroundMode.CinematicAdaptive => "Cinematic Adaptive",
                _ => "Transparency paused"
            };
            SetStatusState(null, fallbackActive: false, idleDetail);
            if (modeChanged)
            {
                RaiseBackdropUpdated();
            }
            return;
        }

        if (isPaused)
        {
            StopLiveCapture(restoreAffinity: true);
            return;
        }

        if (mode == LumenBackgroundMode.Desktop)
        {
            StopLiveCapture(restoreAffinity: true);
            RefreshWallpaperGeometry();
            UpdateWallpaperStatusDetail();
            _ = EnsureWallpaperLoadedAsync(forceReload: modeChanged || _wallpaperBitmap == null);
            return;
        }

        if (modeChanged)
        {
            _liveFallbackActive = false;
            _duplRecreatedOnce = false;
        }

        ApplyWindowCaptureAffinity(hwnd, exclude: true);
        if (_duplication == IntPtr.Zero && !_liveFallbackActive)
        {
            TryInitializeLiveDuplication();
        }

        if (_liveFallbackActive)
        {
            ApplyWindowCaptureAffinity(hwnd, exclude: false);
            RefreshWallpaperGeometry();
            _ = EnsureWallpaperLoadedAsync(forceReload: _wallpaperBitmap == null);
        }
        else
        {
            StartLiveCaptureTimer();
            CaptureLiveFrame(forceRecropOnly: false);
        }
    }

    public void NotifyWindowBoundsChanged(IntPtr hwnd, double clientWidthDip, double clientHeightDip, double dpiScale, bool forceReinit = false)
    {
        if (!_isActive || hwnd == IntPtr.Zero) return;
        _hwnd = hwnd;
        _clientWidthDip = Math.Max(1.0, clientWidthDip);
        _clientHeightDip = Math.Max(1.0, clientHeightDip);
        _dpiScale = ResolveEffectiveDpiScale(hwnd, dpiScale);

        if (EffectiveMode == LumenBackgroundMode.Desktop)
        {
            var prevMonitor = _currentMonitorRect;
            RefreshWallpaperGeometry();
            if (forceReinit || prevMonitor != _currentMonitorRect)
            {
                _ = EnsureWallpaperLoadedAsync(forceReload: true);
            }
            RaiseBackdropUpdated();
        }
        else if (EffectiveMode == LumenBackgroundMode.LiveDesktop && !_isPaused)
        {
            if (forceReinit || (TryGetMonitorRect(hwnd, out var monRect) && monRect != _duplOutputRect))
            {
                lock (_liveCaptureLock)
                {
                    ReleaseDuplicationResources();
                    _duplRecreatedOnce = false;
                    TryInitializeLiveDuplication();
                }
            }
            if (!_liveFallbackActive)
            {
                _lastWindowMoveTicks = Environment.TickCount64;
                _consecutiveTimeouts = 0;
                if (_hasFullMonitorFrame && !forceReinit)
                {
                    Interlocked.Exchange(ref _liveRecropRequested, 1);
                }
                _liveCaptureWake?.Set();
            }
        }
    }

    public void NotifyWallpaperChanged()
    {
        if (!_isActive) return;
        if (EffectiveMode == LumenBackgroundMode.Desktop)
        {
            _ = EnsureWallpaperLoadedAsync(forceReload: true);
        }
    }

    public void RefreshWallpaperIfChanged()
    {
        if (!_isActive || EffectiveMode != LumenBackgroundMode.Desktop) return;
        long now = Environment.TickCount64;
        if (now - _lastWallpaperCheckTicks < 1000) return;
        _lastWallpaperCheckTicks = now;
        _ = EnsureWallpaperLoadedAsync(forceReload: false);
    }

    public void RetryLiveDesktop()
    {
        if (!_isActive || _requestedMode != LumenBackgroundMode.LiveDesktop || _hwnd == IntPtr.Zero || _isPaused)
        {
            return;
        }
        _liveFallbackActive = false;
        _duplRecreatedOnce = false;
        StopLiveCapture(restoreAffinity: false);
        ApplyWindowCaptureAffinity(_hwnd, exclude: true);
        lock (_liveCaptureLock)
        {
            TryInitializeLiveDuplication();
        }
        if (!_liveFallbackActive)
        {
            StartLiveCaptureTimer();
        }
        RaiseBackdropUpdated();
    }

    public void SetPaused(bool paused)
    {
        if (_isPaused == paused) return;
        _isPaused = paused;
        if (!_isActive) return;

        if (paused)
        {
            StopLiveCapture(restoreAffinity: true);
        }
        else if (_requestedMode == LumenBackgroundMode.LiveDesktop && !_liveFallbackActive)
        {
            ApplyWindowCaptureAffinity(_hwnd, exclude: true);
            lock (_liveCaptureLock)
            {
                if (_duplication == IntPtr.Zero)
                {
                    TryInitializeLiveDuplication();
                }
            }
            if (!_liveFallbackActive)
            {
                StartLiveCaptureTimer();
            }
        }
    }

    public void Deactivate()
    {
        _isActive = false;
        _isPaused = false;
        UnhookDeviceLost();
        StopLiveCapture(restoreAffinity: true);
        DisposeWallpaperResources();
        SetStatusState(null, fallbackActive: false, "Desktop Acrylic (DWM)");
        RaiseBackdropUpdated();
    }

    public (CanvasBitmap? Bitmap, Rect RectInRoot, bool IsTiled) AcquireDesktopBackdrop()
    {
        if (!_isActive ||
            LumenVideoFrameService.IsHighContrastActive ||
            !Services.Theme.SystemAccentProvider.IsTransparencyEnabled)
        {
            return (null, default, false);
        }

        lock (_sync)
        {
            if (EffectiveMode == LumenBackgroundMode.LiveDesktop)
            {
                if (_uprightSdrTarget != null)
                {
                    return (_uprightSdrTarget, new Rect(0, 0, _clientWidthDip, _clientHeightDip), false);
                }
                if (_liveBitmap != null)
                {
                    return (_liveBitmap, new Rect(0, 0, _clientWidthDip, _clientHeightDip), false);
                }
            }

            if (_wallpaperBitmap != null && _wallpaperRectInRoot.Width > 1 && _wallpaperRectInRoot.Height > 1)
            {
                return (_wallpaperBitmap, _wallpaperRectInRoot, _wallpaperPosition == DesktopWallpaperPosition.Tile);
            }
        }

        return (null, default, false);
    }

    public static Rect ComputeWallpaperPlacementRect(
        double imageW,
        double imageH,
        PixelRect monitorRect,
        double virtualLeft,
        double virtualTop,
        double virtualWidth,
        double virtualHeight,
        double clientLeftPx,
        double clientTopPx,
        double dpiScale,
        DesktopWallpaperPosition fitMode)
    {
        double safeDpi = Math.Max(0.5, dpiScale);
        if (imageW <= 1 || imageH <= 1 || monitorRect.Width <= 1 || monitorRect.Height <= 1)
        {
            return new Rect(0, 0, Math.Max(1.0, monitorRect.Width / safeDpi), Math.Max(1.0, monitorRect.Height / safeDpi));
        }

        double targetLeft = monitorRect.Left;
        double targetTop = monitorRect.Top;
        double targetW = monitorRect.Width;
        double targetH = monitorRect.Height;

        if (fitMode == DesktopWallpaperPosition.Span && virtualWidth > 1 && virtualHeight > 1)
        {
            targetLeft = virtualLeft;
            targetTop = virtualTop;
            targetW = virtualWidth;
            targetH = virtualHeight;
        }

        double drawW;
        double drawH;
        switch (fitMode)
        {
            case DesktopWallpaperPosition.Fit:
                {
                    double scale = Math.Min(targetW / imageW, targetH / imageH);
                    drawW = imageW * scale;
                    drawH = imageH * scale;
                    break;
                }
            case DesktopWallpaperPosition.Stretch:
                drawW = targetW;
                drawH = targetH;
                break;
            case DesktopWallpaperPosition.Center:
            case DesktopWallpaperPosition.Tile:
                drawW = imageW;
                drawH = imageH;
                break;
            case DesktopWallpaperPosition.Fill:
            case DesktopWallpaperPosition.Span:
            default:
                {
                    double scale = Math.Max(targetW / imageW, targetH / imageH);
                    drawW = imageW * scale;
                    drawH = imageH * scale;
                    break;
                }
        }

        double screenX = fitMode == DesktopWallpaperPosition.Tile
            ? targetLeft
            : targetLeft + (targetW - drawW) * 0.5;
        double screenY = fitMode == DesktopWallpaperPosition.Tile
            ? targetTop
            : targetTop + (targetH - drawH) * 0.5;

        return new Rect(
            (screenX - clientLeftPx) / safeDpi,
            (screenY - clientTopPx) / safeDpi,
            drawW / safeDpi,
            drawH / safeDpi);
    }

    public static CropRegion ComputeLiveDesktopCropBox(
        PixelRect outputRect,
        int clientLeftPx,
        int clientTopPx,
        int clientWidthPx,
        int clientHeightPx)
    {
        if (outputRect.Width <= 0 || outputRect.Height <= 0 || clientWidthPx <= 0 || clientHeightPx <= 0)
        {
            return new CropRegion(0, 0, 0, 0, 0, 0);
        }

        int clientRightPx = clientLeftPx + clientWidthPx;
        int clientBottomPx = clientTopPx + clientHeightPx;
        int interLeft = Math.Max(outputRect.Left, clientLeftPx);
        int interTop = Math.Max(outputRect.Top, clientTopPx);
        int interRight = Math.Min(outputRect.Right, clientRightPx);
        int interBottom = Math.Min(outputRect.Bottom, clientBottomPx);

        if (interRight <= interLeft || interBottom <= interTop)
        {
            return new CropRegion(0, 0, 0, 0, 0, 0);
        }

        return new CropRegion(
            SrcLeft: interLeft - outputRect.Left,
            SrcTop: interTop - outputRect.Top,
            SrcRight: interRight - outputRect.Left,
            SrcBottom: interBottom - outputRect.Top,
            DstX: interLeft - clientLeftPx,
            DstY: interTop - clientTopPx);
    }

    public static int DxgiRotationToDegrees(int dxgiRotation) => dxgiRotation switch
    {
        2 => 90,
        3 => 180,
        4 => 270,
        _ => 0
    };

    public static float ComputeHdrWhiteScaleFromNits(float sdrWhiteNits) =>
        MathF.Max(80f, float.IsFinite(sdrWhiteNits) ? sdrWhiteNits : 80f) / 80f;

    public static bool ShouldClearCropBeforePartialCopy(int dstX, int dstY, int copyW, int copyH, int texW, int texH) =>
        dstX > 0 || dstY > 0 || copyW < texW || copyH < texH;

    public static bool IsSubrectContained(PixelRect inner, PixelRect outer) =>
        inner.Width > 0 && inner.Height > 0 &&
        inner.Left >= outer.Left && inner.Top >= outer.Top &&
        inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    public static bool IsFatalDuplicationHresult(int hr) =>
        hr != 0 && hr != DXGI_ERROR_WAIT_TIMEOUT && hr != DXGI_ERROR_ACCESS_LOST;

    /// <summary>
    /// Maps a desktop-space window crop rectangle into unrotated DXGI panel buffer coordinates.
    /// </summary>
    public static CropRegion MapDesktopCropToPanelCrop(
        PixelRect outputRect,
        int clientLeftPx,
        int clientTopPx,
        int clientWidthPx,
        int clientHeightPx,
        int rotationDeg,
        int panelTexW,
        int panelTexH)
    {
        var desktopCrop = ComputeLiveDesktopCropBox(outputRect, clientLeftPx, clientTopPx, clientWidthPx, clientHeightPx);
        if (desktopCrop.IsEmpty || panelTexW <= 0 || panelTexH <= 0)
        {
            return new CropRegion(0, 0, 0, 0, 0, 0);
        }

        int dL = desktopCrop.SrcLeft;
        int dT = desktopCrop.SrcTop;
        int dR = desktopCrop.SrcRight;
        int dB = desktopCrop.SrcBottom;
        int pL, pT, pR, pB;
        switch (rotationDeg)
        {
            case 90:
                pL = dT;
                pT = panelTexH - dR;
                pR = dB;
                pB = panelTexH - dL;
                break;
            case 180:
                pL = panelTexW - dR;
                pT = panelTexH - dB;
                pR = panelTexW - dL;
                pB = panelTexH - dT;
                break;
            case 270:
                pL = panelTexW - dB;
                pT = dL;
                pR = panelTexW - dT;
                pB = dR;
                break;
            default:
                pL = dL;
                pT = dT;
                pR = dR;
                pB = dB;
                break;
        }

        pL = Math.Clamp(pL, 0, panelTexW);
        pT = Math.Clamp(pT, 0, panelTexH);
        pR = Math.Clamp(pR, pL, panelTexW);
        pB = Math.Clamp(pB, pT, panelTexH);
        if (pR <= pL || pB <= pT)
        {
            return new CropRegion(0, 0, 0, 0, 0, 0);
        }

        return new CropRegion(pL, pT, pR, pB, desktopCrop.DstX, desktopCrop.DstY);
    }

    private static double ResolveEffectiveDpiScale(IntPtr hwnd, double fallbackScale)
    {
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                if (dpi >= 72 && dpi <= 480)
                {
                    return dpi / 96.0;
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
        return Math.Max(0.5, fallbackScale);
    }

    private void HookDeviceLost(CanvasDevice device)
    {
        if (ReferenceEquals(_deviceLostHooked, device)) return;
        UnhookDeviceLost();
        _deviceLostHooked = device;
        device.DeviceLost += OnCanvasDeviceLost;
    }

    private void UnhookDeviceLost()
    {
        if (_deviceLostHooked != null)
        {
            try { _deviceLostHooked.DeviceLost -= OnCanvasDeviceLost; }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _deviceLostHooked = null;
        }
    }

    private void OnCanvasDeviceLost(CanvasDevice sender, object args)
    {
        var dq = _dispatcherQueue;
        void Recover()
        {
            if (!_isActive) return;
            DisposeWallpaperResources();
            ReleaseDuplicationResources();
            if (EffectiveMode == LumenBackgroundMode.Desktop)
            {
                _ = EnsureWallpaperLoadedAsync(forceReload: true);
            }
            else if (EffectiveMode == LumenBackgroundMode.LiveDesktop && !_isPaused)
            {
                _duplRecreatedOnce = false;
                TryInitializeLiveDuplication();
                if (!_liveFallbackActive)
                {
                    CaptureLiveFrame(forceRecropOnly: false);
                }
            }
        }

        if (dq != null)
        {
            dq.TryEnqueue(Recover);
        }
        else
        {
            Recover();
        }
    }

    private void UpdateWallpaperStatusDetail()
    {
        lock (_sync)
        {
            if (_wallpaperBitmap != null)
            {
                string fitName = _wallpaperPosition.ToString();
                string detail = $"Wallpaper · {_wallpaperBitmap.SizeInPixels.Width}×{_wallpaperBitmap.SizeInPixels.Height} · {fitName}";
                SetStatusState(_statusMessage, _liveFallbackActive, detail);
            }
            else
            {
                SetStatusState(_statusMessage, _liveFallbackActive, "Wallpaper · Loading…");
            }
        }
    }

    private void RefreshWallpaperGeometry()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            if (!TryGetMonitorRect(_hwnd, out var monRect)) return;
            _currentMonitorRect = monRect;

            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(_hwnd, ref pt)) return;

            double vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            double vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            double vW = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            double vH = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            lock (_sync)
            {
                if (_wallpaperBitmap != null)
                {
                    double imgW = _loadedWallpaperOriginalW > 0 ? _loadedWallpaperOriginalW : _wallpaperBitmap.SizeInPixels.Width;
                    double imgH = _loadedWallpaperOriginalH > 0 ? _loadedWallpaperOriginalH : _wallpaperBitmap.SizeInPixels.Height;
                    _wallpaperRectInRoot = ComputeWallpaperPlacementRect(
                        imgW,
                        imgH,
                        monRect,
                        vLeft,
                        vTop,
                        vW,
                        vH,
                        pt.X,
                        pt.Y,
                        _dpiScale,
                        _wallpaperPosition);
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private async Task EnsureWallpaperLoadedAsync(bool forceReload)
    {
        int epoch = Interlocked.Increment(ref _wallpaperLoadEpoch);
        PixelRect targetMonitor = _currentMonitorRect;
        try
        {
            var resolved = await Task.Run(() =>
            {
                var (p, pos) = ResolveWallpaperPathAndPosition(targetMonitor);
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p))
                {
                    return ((string?)null, pos, 0L);
                }
                long ticks = 0;
                try { ticks = File.GetLastWriteTimeUtc(p).Ticks; }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return (p, pos, ticks);
            }).ConfigureAwait(false);

            if (epoch != Volatile.Read(ref _wallpaperLoadEpoch) || !_isActive)
            {
                return;
            }

            string? path = resolved.Item1;
            DesktopWallpaperPosition position = resolved.Item2;
            long writeTicks = resolved.Item3;

            if (string.IsNullOrWhiteSpace(path))
            {
                await RunOnUiThreadAsync(DisposeWallpaperResources).ConfigureAwait(false);
                SetStatusState(_statusMessage, _liveFallbackActive, "Wallpaper unavailable");
                RaiseBackdropUpdated();
                return;
            }

            var device = LumenGraphicsDeviceProvider.GetDevice();
            HookDeviceLost(device);
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);

            lock (_sync)
            {
                if (!forceReload &&
                    _wallpaperBitmap != null &&
                    ReferenceEquals(_wallpaperDevice, device) &&
                    string.Equals(_loadedWallpaperPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _loadedWallpaperWriteTicks == writeTicks &&
                    _wallpaperPosition == position)
                {
                    return;
                }
            }

            byte[] bytes = await Task.Run(() => File.ReadAllBytes(path)).ConfigureAwait(false);
            if (epoch != Volatile.Read(ref _wallpaperLoadEpoch) || !_isActive)
            {
                return;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            using var randomAccess = stream.AsRandomAccessStream();
            CanvasBitmap? loaded = await CanvasBitmap.LoadAsync(device, randomAccess).AsTask().ConfigureAwait(false);
            CanvasBitmap? finalBitmap = null;
            int origW = (int)loaded.SizeInPixels.Width;
            int origH = (int)loaded.SizeInPixels.Height;
            try
            {
                finalBitmap = loaded;
                if (loaded.SizeInPixels.Width > MAX_WALLPAPER_DIM || loaded.SizeInPixels.Height > MAX_WALLPAPER_DIM)
                {
                    float scale = MathF.Min(
                        (float)MAX_WALLPAPER_DIM / loaded.SizeInPixels.Width,
                        (float)MAX_WALLPAPER_DIM / loaded.SizeInPixels.Height);
                    int outW = Math.Max(4, (int)MathF.Round(loaded.SizeInPixels.Width * scale));
                    int outH = Math.Max(4, (int)MathF.Round(loaded.SizeInPixels.Height * scale));
                    var scaled = new CanvasRenderTarget(
                        device,
                        outW,
                        outH,
                        96f,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        CanvasAlphaMode.Premultiplied);
                    using (var ds = scaled.CreateDrawingSession())
                    {
                        ds.DrawImage(loaded, new Rect(0, 0, outW, outH), new Rect(0, 0, loaded.SizeInPixels.Width, loaded.SizeInPixels.Height), 1.0f, CanvasImageInterpolation.HighQualityCubic);
                    }
                    loaded.Dispose();
                    loaded = null;
                    finalBitmap = scaled;
                }

                if (epoch != Volatile.Read(ref _wallpaperLoadEpoch) || !_isActive)
                {
                    finalBitmap?.Dispose();
                    finalBitmap = null;
                    return;
                }

                CanvasBitmap toCommit = finalBitmap!;
                finalBitmap = null;
                loaded = null;
                await RunOnUiThreadAsync(() =>
                {
                    if (epoch != Volatile.Read(ref _wallpaperLoadEpoch) || !_isActive)
                    {
                        toCommit.Dispose();
                        return;
                    }
                    lock (_sync)
                    {
                        try { _wallpaperBitmap?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                        _wallpaperBitmap = toCommit;
                        _wallpaperDevice = device;
                        _loadedWallpaperOriginalW = origW;
                        _loadedWallpaperOriginalH = origH;
                        _loadedWallpaperPath = path;
                        _loadedWallpaperWriteTicks = writeTicks;
                        _wallpaperPosition = position;
                    }
                    RefreshWallpaperGeometry();
                    UpdateWallpaperStatusDetail();
                    RaiseBackdropUpdated();
                }).ConfigureAwait(false);
            }
            finally
            {
                loaded?.Dispose();
                finalBitmap?.Dispose();
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    private Task RunOnUiThreadAsync(Action action)
    {
        var dq = App.MainDispatcher ?? _dispatcherQueue;
        if (dq == null || dq.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dq.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                tcs.TrySetResult(false);
            }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    private static unsafe (string? Path, DesktopWallpaperPosition Position) ResolveWallpaperPathAndPosition(PixelRect targetMonitor)
    {
        DesktopWallpaperPosition pos = DesktopWallpaperPosition.Fill;
        string? resolvedPath = null;

        IntPtr pWallpaper = IntPtr.Zero;
        try
        {
            Guid clsid = ClsidDesktopWallpaper;
            Guid iid = IidDesktopWallpaper;
            if (CoCreateInstance(in clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, in iid, out pWallpaper) == 0 && pWallpaper != IntPtr.Zero)
            {
                IntPtr* vtbl = *(IntPtr**)pWallpaper;
                var getPosition = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[11];
                int rawPos = 4;
                if (getPosition(pWallpaper, &rawPos) == 0 && rawPos >= 0 && rawPos <= 5)
                {
                    pos = (DesktopWallpaperPosition)rawPos;
                }

                var getCount = (delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[6];
                var getPathAt = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[5];
                var getMonRect = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, RECT*, int>)vtbl[7];
                var getWallpaper = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[4];

                uint count = 0;
                if (getCount(pWallpaper, &count) == 0 && count > 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr pMonId = IntPtr.Zero;
                        if (getPathAt(pWallpaper, i, &pMonId) != 0 || pMonId == IntPtr.Zero) continue;
                        try
                        {
                            RECT r = default;
                            if (getMonRect(pWallpaper, pMonId, &r) == 0 &&
                                (targetMonitor.Width <= 0 ||
                                 (r.Left == targetMonitor.Left && r.Top == targetMonitor.Top)))
                            {
                                IntPtr pPath = IntPtr.Zero;
                                if (getWallpaper(pWallpaper, pMonId, &pPath) == 0 && pPath != IntPtr.Zero)
                                {
                                    try
                                    {
                                        string? candidate = Marshal.PtrToStringUni(pPath);
                                        if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                                        {
                                            resolvedPath = candidate;
                                            break;
                                        }
                                    }
                                    finally
                                    {
                                        Marshal.FreeCoTaskMem(pPath);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem(pMonId);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        finally
        {
            if (pWallpaper != IntPtr.Zero)
            {
                Marshal.Release(pWallpaper);
            }
        }

        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            string transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded))
            {
                resolvedPath = transcoded;
            }
            else
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                    if (key?.GetValue("Wallpaper") is string regPath && File.Exists(regPath))
                    {
                        resolvedPath = regPath;
                    }
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }
            }
        }

        return (resolvedPath, pos);
    }

    private unsafe void TryInitializeLiveDuplication()
    {
        ReleaseDuplicationResources();
        try
        {
            if (_hwnd == IntPtr.Zero || !TryGetMonitorRect(_hwnd, out var targetMon))
            {
                ActivateLiveFallback("Live Desktop could not detect the active monitor. Showing Desktop wallpaper instead.");
                return;
            }

            var device = LumenGraphicsDeviceProvider.GetDevice();
            HookDeviceLost(device);
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);

            if (!TryGetNativeD3D11AndDxgiDevices(device, out IntPtr pD3dDevice, out IntPtr pDxgiDevice))
            {
                ActivateLiveFallback("Live Desktop could not access the Direct3D GPU device. Showing Desktop wallpaper instead.");
                return;
            }

            IntPtr pWin2dAdapter = IntPtr.Zero;
            IntPtr pMatchedOutput1 = IntPtr.Zero;
            IntPtr pMatchedAdapter = IntPtr.Zero;
            bool isHybrid = false;
            PixelRect matchedRect = targetMon;
            int rotationDeg = 0;

            try
            {
                // Fast path: check outputs on Win2D's own GPU adapter (zero-copy direct GPU)
                var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)pDxgiDevice)[7];
                if (getAdapter(pDxgiDevice, &pWin2dAdapter) == 0 && pWin2dAdapter != IntPtr.Zero)
                {
                    TryFindMatchingOutput(pWin2dAdapter, targetMon, out pMatchedOutput1, out matchedRect, out rotationDeg);
                }

                // Hybrid-GPU fallback: enumerate all DXGI adapters to find the adapter wired to the monitor
                if (pMatchedOutput1 == IntPtr.Zero)
                {
                    Guid iidFac = IidDxgiFactory1;
                    if (CreateDXGIFactory1(in iidFac, out IntPtr pFactory) == 0 && pFactory != IntPtr.Zero)
                    {
                        try
                        {
                            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)pFactory)[12];
                            for (uint a = 0; a < 8; a++)
                            {
                                IntPtr pAdapter1 = IntPtr.Zero;
                                if (enumAdapters(pFactory, a, &pAdapter1) != 0 || pAdapter1 == IntPtr.Zero) break;
                                if (TryFindMatchingOutput(pAdapter1, targetMon, out IntPtr outCand, out PixelRect rectCand, out int rotCand))
                                {
                                    pMatchedOutput1 = outCand;
                                    pMatchedAdapter = pAdapter1;
                                    matchedRect = rectCand;
                                    rotationDeg = rotCand;
                                    isHybrid = true;
                                    break;
                                }
                                Marshal.Release(pAdapter1);
                            }
                        }
                        finally
                        {
                            Marshal.Release(pFactory);
                        }
                    }
                }
            }
            finally
            {
                if (pWin2dAdapter != IntPtr.Zero) Marshal.Release(pWin2dAdapter);
                Marshal.Release(pDxgiDevice);
            }

            if (pMatchedOutput1 == IntPtr.Zero)
            {
                if (pMatchedAdapter != IntPtr.Zero) Marshal.Release(pMatchedAdapter);
                Marshal.Release(pD3dDevice);
                ActivateLiveFallback("Live Desktop could not find a capture output for this monitor. Showing Desktop wallpaper instead.");
                return;
            }

            IntPtr pCapDevice = pD3dDevice;
            IntPtr pCapContext = IntPtr.Zero;
            bool ownsCapDevice = false;

            if (isHybrid && pMatchedAdapter != IntPtr.Zero)
            {
                IntPtr pSecondaryDev = IntPtr.Zero;
                IntPtr pSecondaryCtx = IntPtr.Zero;
                int createHr = D3D11CreateDevice(
                    pMatchedAdapter,
                    D3D_DRIVER_TYPE_UNKNOWN,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero,
                    0,
                    D3D11_SDK_VERSION,
                    out pSecondaryDev,
                    out _,
                    out pSecondaryCtx);
                Marshal.Release(pMatchedAdapter);
                pMatchedAdapter = IntPtr.Zero;
                if (createHr != 0 || pSecondaryDev == IntPtr.Zero || pSecondaryCtx == IntPtr.Zero)
                {
                    if (pSecondaryCtx != IntPtr.Zero) Marshal.Release(pSecondaryCtx);
                    if (pSecondaryDev != IntPtr.Zero) Marshal.Release(pSecondaryDev);
                    Marshal.Release(pMatchedOutput1);
                    Marshal.Release(pD3dDevice);
                    ActivateLiveFallback($"Live Desktop hybrid GPU init failed (0x{createHr:X8}). Showing Desktop wallpaper instead.");
                    return;
                }
                pCapDevice = pSecondaryDev;
                pCapContext = pSecondaryCtx;
                ownsCapDevice = true;
            }
            else if (pMatchedAdapter != IntPtr.Zero)
            {
                Marshal.Release(pMatchedAdapter);
            }

            IntPtr pDuplication = IntPtr.Zero;
            int hr;
            try
            {
                // IDXGIOutput1::DuplicateOutput is vtable slot 22
                var dupOutput = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)pMatchedOutput1)[22];
                hr = dupOutput(pMatchedOutput1, pCapDevice, &pDuplication);
            }
            finally
            {
                Marshal.Release(pMatchedOutput1);
            }

            if (hr != 0 || pDuplication == IntPtr.Zero)
            {
                if (ownsCapDevice)
                {
                    Marshal.Release(pCapContext);
                    Marshal.Release(pCapDevice);
                }
                Marshal.Release(pD3dDevice);
                ActivateLiveFallback($"Live Desktop capture is unavailable (0x{hr:X8}). Showing Desktop wallpaper instead.");
                return;
            }

            IntPtr pWin2dContext = IntPtr.Zero;
            var getCtx = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)(*(IntPtr**)pD3dDevice)[40];
            getCtx(pD3dDevice, &pWin2dContext);
            if (pWin2dContext == IntPtr.Zero)
            {
                Marshal.Release(pDuplication);
                if (ownsCapDevice)
                {
                    Marshal.Release(pCapContext);
                    Marshal.Release(pCapDevice);
                }
                Marshal.Release(pD3dDevice);
                ActivateLiveFallback("Live Desktop could not obtain GPU context. Showing Desktop wallpaper instead.");
                return;
            }

            if (!ownsCapDevice)
            {
                pCapContext = pWin2dContext;
            }

            _d3dDevice = pD3dDevice;
            _d3dContext = pWin2dContext;
            _captureDevice = pCapDevice;
            _captureContext = pCapContext;
            _isHybridSharedGpu = ownsCapDevice;
            _duplication = pDuplication;
            _duplOutputRect = matchedRect;
            _activeRotationDegrees = rotationDeg;
            _liveDevice = device;
            _hasFullMonitorFrame = false;
            _lastCropClientX = int.MinValue;
            string modeLabel = ownsCapDevice ? "Hybrid GPU" : "Direct GPU";
            SetStatusState(null, fallbackActive: false, $"Live Desktop · {matchedRect.Width}×{matchedRect.Height} · {modeLabel}");
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            ReleaseDuplicationResources();
            ActivateLiveFallback("Live Desktop encountered an error. Showing Desktop wallpaper instead.");
        }
    }

    private static unsafe bool TryFindMatchingOutput(
        IntPtr pAdapter,
        PixelRect targetMon,
        out IntPtr pOutput1,
        out PixelRect matchedRect,
        out int rotationDeg)
    {
        pOutput1 = IntPtr.Zero;
        matchedRect = targetMon;
        rotationDeg = 0;

        var enumOutputs = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)pAdapter)[7];
        for (uint i = 0; i < 16; i++)
        {
            IntPtr pOutput = IntPtr.Zero;
            if (enumOutputs(pAdapter, i, &pOutput) != 0 || pOutput == IntPtr.Zero) break;
            try
            {
                var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTPUT_DESC*, int>)(*(IntPtr**)pOutput)[7];
                DXGI_OUTPUT_DESC desc = default;
                if (getDesc(pOutput, &desc) == 0 && desc.AttachedToDesktop != 0)
                {
                    var rect = new PixelRect(
                        desc.DesktopCoordinates.Left,
                        desc.DesktopCoordinates.Top,
                        desc.DesktopCoordinates.Right,
                        desc.DesktopCoordinates.Bottom);
                    bool exact = rect.Left == targetMon.Left && rect.Top == targetMon.Top;
                    bool overlaps = rect.Left < targetMon.Right && rect.Right > targetMon.Left &&
                                    rect.Top < targetMon.Bottom && rect.Bottom > targetMon.Top;
                    if (exact || (overlaps && pOutput1 == IntPtr.Zero))
                    {
                        Guid iidOut1 = IidDxgiOutput1;
                        if (Marshal.QueryInterface(pOutput, in iidOut1, out IntPtr pOut1) == 0 && pOut1 != IntPtr.Zero)
                        {
                            if (pOutput1 != IntPtr.Zero) Marshal.Release(pOutput1);
                            pOutput1 = pOut1;
                            matchedRect = rect;
                            rotationDeg = DxgiRotationToDegrees(desc.Rotation);
                            if (exact) return true;
                        }
                    }
                }
            }
            finally
            {
                Marshal.Release(pOutput);
            }
        }
        return pOutput1 != IntPtr.Zero;
    }

    private void ActivateLiveFallback(string reason)
    {
        ReleaseDuplicationResources();
        ApplyWindowCaptureAffinity(_hwnd, exclude: false);
        SetStatusState(reason, fallbackActive: true, "Fallback · Wallpaper");
        RefreshWallpaperGeometry();
        _ = EnsureWallpaperLoadedAsync(forceReload: _wallpaperBitmap == null);
    }

    private unsafe void CaptureLiveFrame(bool forceRecropOnly)
    {
        if (!_isActive || _isPaused || _duplication == IntPtr.Zero || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero || _liveDevice == null)
        {
            return;
        }

        int clientPxW = Math.Max(4, (int)Math.Round(_clientWidthDip * _dpiScale));
        int clientPxH = Math.Max(4, (int)Math.Round(_clientHeightDip * _dpiScale));
        var pt = new POINT { X = 0, Y = 0 };
        if (!ClientToScreen(_hwnd, ref pt)) return;

        bool windowRectChanged = pt.X != _lastCropClientX || pt.Y != _lastCropClientY ||
                                 clientPxW != _lastCropClientW || clientPxH != _lastCropClientH;
        if (windowRectChanged)
        {
            _lastWindowMoveTicks = Environment.TickCount64;
            _consecutiveTimeouts = 0;
            UpdateLiveCaptureTimerInterval();
        }

        if (!forceRecropOnly)
        {
            IntPtr pResource = IntPtr.Zero;
            bool frameAcquired = false;
            try
            {
                var acquireNextFrame = (delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)(*(IntPtr**)_duplication)[8];
                DXGI_OUTDUPL_FRAME_INFO frameInfo = default;
                int hr = acquireNextFrame(_duplication, 0, &frameInfo, &pResource);
                if (hr == DXGI_ERROR_ACCESS_LOST)
                {
                    ReleaseDuplicationResources();
                    if (!_duplRecreatedOnce)
                    {
                        _duplRecreatedOnce = true;
                        TryInitializeLiveDuplication();
                    }
                    else
                    {
                        ActivateLiveFallback("Live Desktop access was lost. Showing Desktop wallpaper instead.");
                    }
                    return;
                }

                if (hr == 0 && pResource != IntPtr.Zero)
                {
                    frameAcquired = true;
                    _protectedContentDetected = frameInfo.ProtectedContentMaskedOut != 0;
                    if (frameInfo.LastPresentTime == 0)
                    {
                        _consecutiveTimeouts = Math.Min(_consecutiveTimeouts + 1, 20);
                        _perfLiveTimeouts++;
                        UpdateLiveCaptureTimerInterval();
                    }
                    else
                    {
                        Guid iidTex2D = IidD3D11Texture2D;
                        if (Marshal.QueryInterface(pResource, in iidTex2D, out IntPtr pSrcTex) == 0 && pSrcTex != IntPtr.Zero)
                        {
                            try
                            {
                                var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)(*(IntPtr**)pSrcTex)[10];
                                D3D11_TEXTURE2D_DESC srcDesc = default;
                                getDesc(pSrcTex, &srcDesc);
                                int fmt = (int)srcDesc.Format;
                                int fw = (int)srcDesc.Width;
                                int fh = (int)srcDesc.Height;

                                _activeHdrWhiteScale = fmt == DXGI_FORMAT_R16G16B16A16_FLOAT
                                    ? ComputeHdrWhiteScaleFromNits(AppServices.DisplayManager?.SdrWhiteLevelInNits ?? 80f)
                                    : 0f;

                                if (EnsureFullMonitorTexture(fw, fh, fmt))
                                {
                                    bool copySucceeded = true;
                                    var copyResource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(IntPtr**)_captureContext)[47];
                                    if (_isHybridSharedGpu && _hybridSrcSharedTex != IntPtr.Zero && _hybridDstSharedTex != IntPtr.Zero)
                                    {
                                        bool recentlyMoved = (Environment.TickCount64 - _lastWindowMoveTicks) < 250;
                                        CropRegion preCrop = MapDesktopCropToPanelCrop(_duplOutputRect, pt.X, pt.Y, clientPxW, clientPxH, _activeRotationDegrees, fw, fh);
                                        const int dragMarginPx = 192;
                                        int padL = Math.Clamp(preCrop.SrcLeft - dragMarginPx, 0, Math.Max(0, fw - 1));
                                        int padT = Math.Clamp(preCrop.SrcTop - dragMarginPx, 0, Math.Max(0, fh - 1));
                                        int padR = Math.Clamp(preCrop.SrcRight + dragMarginPx, padL + 1, fw);
                                        int padB = Math.Clamp(preCrop.SrcBottom + dragMarginPx, padT + 1, fh);
                                        long totalArea = Math.Max(1L, (long)fw * fh);
                                        long cropArea = Math.Max(1L, (long)(padR - padL) * (padB - padT));
                                        bool useCropCopy = !recentlyMoved && !preCrop.IsEmpty && (cropArea * 100L) < (totalArea * 85L);

                                        bool capLocked = true;
                                        if (_captureKeyedMutex != IntPtr.Zero)
                                        {
                                            var acqCap = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)(*(IntPtr**)_captureKeyedMutex)[8];
                                            capLocked = acqCap(_captureKeyedMutex, 0UL, 16u) == (int)WAIT_OBJECT_0;
                                        }

                                        if (!capLocked)
                                        {
                                            copySucceeded = false;
                                        }
                                        else
                                        {
                                            try
                                            {
                                                if (useCropCopy)
                                                {
                                                    var copyCapSub = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)(*(IntPtr**)_captureContext)[46];
                                                    var box = new D3D11_BOX
                                                    {
                                                        Left = (uint)padL,
                                                        Top = (uint)padT,
                                                        Front = 0,
                                                        Right = (uint)padR,
                                                        Bottom = (uint)padB,
                                                        Back = 1
                                                    };
                                                    copyCapSub(_captureContext, _hybridSrcSharedTex, 0, (uint)padL, (uint)padT, 0, pSrcTex, 0, &box);
                                                }
                                                else
                                                {
                                                    copyResource(_captureContext, _hybridSrcSharedTex, pSrcTex);
                                                }
                                                if (_captureKeyedMutex == IntPtr.Zero)
                                                {
                                                    var flushCap = (delegate* unmanaged[Stdcall]<IntPtr, void>)(*(IntPtr**)_captureContext)[111];
                                                    flushCap(_captureContext);
                                                }
                                            }
                                            finally
                                            {
                                                if (_captureKeyedMutex != IntPtr.Zero)
                                                {
                                                    var relCap = (delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)(*(IntPtr**)_captureKeyedMutex)[9];
                                                    _ = relCap(_captureKeyedMutex, 1UL);
                                                }
                                            }

                                            bool win2dLocked = true;
                                            if (_win2dKeyedMutex != IntPtr.Zero)
                                            {
                                                var acqWin = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)(*(IntPtr**)_win2dKeyedMutex)[8];
                                                win2dLocked = acqWin(_win2dKeyedMutex, 1UL, 16u) == (int)WAIT_OBJECT_0;
                                            }

                                            if (!win2dLocked)
                                            {
                                                copySucceeded = false;
                                            }
                                            else
                                            {
                                                try
                                                {
                                                    if (useCropCopy)
                                                    {
                                                        var copyOnWin2dSub = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)(*(IntPtr**)_d3dContext)[46];
                                                        var box = new D3D11_BOX
                                                        {
                                                            Left = (uint)padL,
                                                            Top = (uint)padT,
                                                            Front = 0,
                                                            Right = (uint)padR,
                                                            Bottom = (uint)padB,
                                                            Back = 1
                                                        };
                                                        copyOnWin2dSub(_d3dContext, _fullMonitorTexture, 0, (uint)padL, (uint)padT, 0, _hybridDstSharedTex, 0, &box);
                                                        _validFullSubrect = new PixelRect(padL, padT, padR, padB);
                                                        _perfLastCopyAreaPct = cropArea * 100.0 / totalArea;
                                                    }
                                                    else
                                                    {
                                                        var copyOnWin2d = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)(*(IntPtr**)_d3dContext)[47];
                                                        copyOnWin2d(_d3dContext, _fullMonitorTexture, _hybridDstSharedTex);
                                                        _validFullSubrect = new PixelRect(0, 0, fw, fh);
                                                        _perfLastCopyAreaPct = 100.0;
                                                    }
                                                }
                                                finally
                                                {
                                                    if (_win2dKeyedMutex != IntPtr.Zero)
                                                    {
                                                        var relWin = (delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)(*(IntPtr**)_win2dKeyedMutex)[9];
                                                        _ = relWin(_win2dKeyedMutex, 0UL);
                                                    }
                                                }
                                            }
                                        }
                                    }
                                    else
                                    {
                                        bool didDirtyCopy = false;
                                        if (_hasFullMonitorFrame &&
                                            _validFullSubrect.Left == 0 && _validFullSubrect.Top == 0 &&
                                            _validFullSubrect.Width == fw && _validFullSubrect.Height == fh &&
                                            frameInfo.AccumulatedFrames <= 1 &&
                                            frameInfo.TotalMetadataBufferSize > 0 &&
                                            frameInfo.TotalMetadataBufferSize <= 16u * 16u)
                                        {
                                            if (_dirtyRectBuffer.Length < frameInfo.TotalMetadataBufferSize)
                                            {
                                                _dirtyRectBuffer = new byte[frameInfo.TotalMetadataBufferSize];
                                            }
                                            uint dirtyBytes = 0;
                                            fixed (byte* pDirtyBuf = _dirtyRectBuffer)
                                            {
                                                var getDirtyRects = (delegate* unmanaged[Stdcall]<IntPtr, uint, byte*, uint*, int>)(*(IntPtr**)_duplication)[9];
                                                int dirtyHr = getDirtyRects(_duplication, (uint)_dirtyRectBuffer.Length, pDirtyBuf, &dirtyBytes);
                                                if (dirtyHr == 0 && dirtyBytes >= 16u && (dirtyBytes % 16u) == 0u)
                                                {
                                                    var copySub = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)(*(IntPtr**)_d3dContext)[46];
                                                    int rectCount = (int)(dirtyBytes / 16u);
                                                    RECT* pRects = (RECT*)pDirtyBuf;
                                                    long dirtyArea = 0;
                                                    for (int r = 0; r < rectCount; r++)
                                                    {
                                                        int rl = Math.Clamp(pRects[r].Left, 0, fw);
                                                        int rt = Math.Clamp(pRects[r].Top, 0, fh);
                                                        int rr = Math.Clamp(pRects[r].Right, rl, fw);
                                                        int rb = Math.Clamp(pRects[r].Bottom, rt, fh);
                                                        if (rr <= rl || rb <= rt) continue;
                                                        var dbox = new D3D11_BOX { Left = (uint)rl, Top = (uint)rt, Front = 0, Right = (uint)rr, Bottom = (uint)rb, Back = 1 };
                                                        copySub(_d3dContext, _fullMonitorTexture, 0, (uint)rl, (uint)rt, 0, pSrcTex, 0, &dbox);
                                                        dirtyArea += (long)(rr - rl) * (rb - rt);
                                                    }
                                                    long totalArea = Math.Max(1L, (long)fw * fh);
                                                    _perfLastCopyAreaPct = Math.Min(100.0, dirtyArea * 100.0 / totalArea);
                                                    didDirtyCopy = true;
                                                }
                                            }
                                        }
                                        if (!didDirtyCopy)
                                        {
                                            copyResource(_d3dContext, _fullMonitorTexture, pSrcTex);
                                            _perfLastCopyAreaPct = 100.0;
                                        }
                                        _validFullSubrect = new PixelRect(0, 0, fw, fh);
                                    }

                                    if (copySucceeded)
                                    {
                                        _hasFullMonitorFrame = true;
                                        _duplRecreatedOnce = false;
                                        windowRectChanged = true;
                                        _consecutiveTimeouts = 0;
                                        _perfLiveFrames++;
                                        UpdateLiveCaptureTimerInterval();

                                        string hdrTag = fmt == DXGI_FORMAT_R16G16B16A16_FLOAT ? " · HDR" : (fmt == DXGI_FORMAT_R10G10B10A2_UNORM ? " · 10-bit" : string.Empty);
                                        string gpuTag = _isHybridSharedGpu ? "Hybrid GPU" : "Direct GPU";
                                        string rotTag = _activeRotationDegrees != 0 ? $" · {_activeRotationDegrees}°" : string.Empty;
                                        string protTag = _protectedContentDetected ? " · Protected" : string.Empty;
                                        string detail = $"Live Desktop · {fw}×{fh} · {gpuTag}{hdrTag}{rotTag}{protTag}";
                                        if (!string.Equals(_statusDetail, detail, StringComparison.Ordinal))
                                        {
                                            SetStatusState(null, fallbackActive: false, detail);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.Release(pSrcTex);
                            }
                        }
                    }
                }
                else if (IsFatalDuplicationHresult(hr))
                {
                    Services.Diagnostics.LumiereDiagnosticsLogger.Log($"[LumenDesktop] AcquireNextFrame failed: 0x{hr:X8}");
                    ReleaseDuplicationResources();
                    if (!_duplRecreatedOnce)
                    {
                        _duplRecreatedOnce = true;
                        TryInitializeLiveDuplication();
                    }
                    else
                    {
                        ActivateLiveFallback($"Live Desktop capture stopped (0x{hr:X8}). Showing Desktop wallpaper instead.");
                    }
                    return;
                }
                else
                {
                    _consecutiveTimeouts = Math.Min(_consecutiveTimeouts + 1, 20);
                    _perfLiveTimeouts++;
                    UpdateLiveCaptureTimerInterval();
                }

                long perfNow = Environment.TickCount64;
                if (_perfLiveLastLogTicks == 0)
                {
                    _perfLiveLastLogTicks = perfNow;
                }
                else if (perfNow - _perfLiveLastLogTicks >= 5000)
                {
                    Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                        $"[LumenPerf.LiveDesktop] frames={_perfLiveFrames} timeouts={_perfLiveTimeouts} pollMs={_currentLivePollMs} hybrid={_isHybridSharedGpu} copyPct={_perfLastCopyAreaPct:F1}");
                    _perfLiveFrames = 0;
                    _perfLiveTimeouts = 0;
                    _perfLiveLastLogTicks = perfNow;
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
            finally
            {
                if (pResource != IntPtr.Zero) Marshal.Release(pResource);
                if (frameAcquired && _duplication != IntPtr.Zero)
                {
                    try
                    {
                        var releaseFrame = (delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)_duplication)[14];
                        _ = releaseFrame(_duplication);
                    }
                    catch (Exception ex)
                    {
                        ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                    }
                }
            }
        }

        if (!_hasFullMonitorFrame || !windowRectChanged || _fullMonitorTexture == IntPtr.Zero)
        {
            return;
        }

        CropRegion crop = MapDesktopCropToPanelCrop(_duplOutputRect, pt.X, pt.Y, clientPxW, clientPxH, _activeRotationDegrees, _fullTexW, _fullTexH);
        if (crop.IsEmpty) return;

        int safeRight = Math.Min(crop.SrcRight, _fullTexW);
        int safeBottom = Math.Min(crop.SrcBottom, _fullTexH);
        int safeLeft = Math.Clamp(crop.SrcLeft, 0, Math.Max(0, safeRight - 1));
        int safeTop = Math.Clamp(crop.SrcTop, 0, Math.Max(0, safeBottom - 1));
        if (safeRight <= safeLeft || safeBottom <= safeTop) return;

        var requestedSrc = new PixelRect(safeLeft, safeTop, safeRight, safeBottom);
        if (forceRecropOnly && !IsSubrectContained(requestedSrc, _validFullSubrect))
        {
            // Requested drag rect escapes the valid hybrid subrect copy; wait for/trigger a full frame copy.
            return;
        }

        int clampedLeft = Math.Max(safeLeft, _validFullSubrect.Left);
        int clampedTop = Math.Max(safeTop, _validFullSubrect.Top);
        int clampedRight = Math.Min(safeRight, _validFullSubrect.Right);
        int clampedBottom = Math.Min(safeBottom, _validFullSubrect.Bottom);
        if (clampedRight <= clampedLeft || clampedBottom <= clampedTop) return;

        bool needsUprightSdrTransform = _activeRotationDegrees != 0 || _fullTexFmt == DXGI_FORMAT_R16G16B16A16_FLOAT;
        int targetCropW = (_activeRotationDegrees is 90 or 270) ? clientPxH : clientPxW;
        int targetCropH = (_activeRotationDegrees is 90 or 270) ? clientPxW : clientPxH;

        if (!EnsureCropTexture(targetCropW, targetCropH, _fullTexFmt, needRtv: !needsUprightSdrTransform))
        {
            return;
        }

        int dstX = Math.Clamp(crop.DstX, 0, Math.Max(0, clientPxW - 1));
        int dstY = Math.Clamp(crop.DstY, 0, Math.Max(0, clientPxH - 1));
        int copyW = Math.Min(clampedRight - clampedLeft, _cropTexW - (needsUprightSdrTransform ? 0 : dstX));
        int copyH = Math.Min(clampedBottom - clampedTop, _cropTexH - (needsUprightSdrTransform ? 0 : dstY));
        if (copyW <= 0 || copyH <= 0) return;

        var srcBox = new D3D11_BOX
        {
            Left = (uint)clampedLeft,
            Top = (uint)clampedTop,
            Front = 0,
            Right = (uint)(clampedLeft + copyW),
            Bottom = (uint)(clampedTop + copyH),
            Back = 1
        };

        if (!needsUprightSdrTransform && _cropRtv != IntPtr.Zero &&
            ShouldClearCropBeforePartialCopy(dstX, dstY, copyW, copyH, _cropTexW, _cropTexH))
        {
            float* clearColor = stackalloc float[4] { 0f, 0f, 0f, 1f };
            var clearRtv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)(*(IntPtr**)_d3dContext)[50];
            clearRtv(_d3dContext, _cropRtv, clearColor);
        }

        var copySubresource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, void>)(*(IntPtr**)_d3dContext)[46];
        copySubresource(
            _d3dContext,
            _cropTexture,
            0,
            needsUprightSdrTransform ? 0u : (uint)dstX,
            needsUprightSdrTransform ? 0u : (uint)dstY,
            0,
            _fullMonitorTexture,
            0,
            &srcBox);

        if (needsUprightSdrTransform)
        {
            if (!EnsureUprightSdrTarget(clientPxW, clientPxH))
            {
                return;
            }
            lock (_sync)
            {
                if (_uprightSdrTarget != null && _liveBitmap != null)
                {
                    using var ds = _uprightSdrTarget.CreateDrawingSession();
                    ds.Clear(Microsoft.UI.Colors.Black);
                    ICanvasImage sourceImg = _liveBitmap;
                    if (_fullTexFmt == DXGI_FORMAT_R16G16B16A16_FLOAT && _activeHdrWhiteScale > 0.01f)
                    {
                        float gain = 1.0f / _activeHdrWhiteScale;
                        _hdrScaleEffect ??= new Microsoft.Graphics.Canvas.Effects.ColorMatrixEffect { ClampOutput = true };
                        _hdrScaleEffect.ColorMatrix = new Microsoft.Graphics.Canvas.Effects.Matrix5x4
                        {
                            M11 = gain,
                            M22 = gain,
                            M33 = gain,
                            M44 = 1f
                        };
                        _hdrScaleEffect.Source = _liveBitmap;
                        sourceImg = _hdrScaleEffect;
                    }
                    ds.Transform = _activeRotationDegrees switch
                    {
                        90 => System.Numerics.Matrix3x2.CreateRotation(MathF.PI * 0.5f) *
                              System.Numerics.Matrix3x2.CreateTranslation(dstX + copyH, dstY),
                        180 => System.Numerics.Matrix3x2.CreateRotation(MathF.PI) *
                               System.Numerics.Matrix3x2.CreateTranslation(dstX + copyW, dstY + copyH),
                        270 => System.Numerics.Matrix3x2.CreateRotation(-MathF.PI * 0.5f) *
                               System.Numerics.Matrix3x2.CreateTranslation(dstX, dstY + copyW),
                        _ => System.Numerics.Matrix3x2.CreateTranslation(dstX, dstY)
                    };
                    ds.DrawImage(sourceImg, new Rect(0, 0, copyW, copyH), new Rect(0, 0, copyW, copyH), 1.0f, CanvasImageInterpolation.NearestNeighbor);
                    ds.Transform = System.Numerics.Matrix3x2.Identity;
                }
            }
        }
        else if (_uprightSdrTarget != null)
        {
            lock (_sync)
            {
                try { _uprightSdrTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _uprightSdrTarget = null;
                _uprightW = 0;
                _uprightH = 0;
            }
        }

        _lastCropClientX = pt.X;
        _lastCropClientY = pt.Y;
        _lastCropClientW = clientPxW;
        _lastCropClientH = clientPxH;
        RaiseBackdropUpdated();
    }

    private unsafe bool EnsureFullMonitorTexture(int width, int height, int format)
    {
        int fmt = format > 0 ? format : DXGI_FORMAT_B8G8R8A8_UNORM;
        if (_fullMonitorTexture != IntPtr.Zero && _fullTexW == width && _fullTexH == height && _fullTexFmt == fmt)
        {
            return true;
        }

        DisposeFullMonitorTextures();

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = (uint)fmt,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 0,
            BindFlags = D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = 0,
            MiscFlags = 0
        };

        IntPtr pFull = IntPtr.Zero;
        var createTex = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)(*(IntPtr**)_d3dDevice)[5];
        if (createTex(_d3dDevice, &desc, IntPtr.Zero, &pFull) != 0 || pFull == IntPtr.Zero)
        {
            return false;
        }

        if (_isHybridSharedGpu)
        {
            var sharedDesc = desc;
            sharedDesc.MiscFlags = D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
            IntPtr pSrcShared = IntPtr.Zero;
            var createCapTex = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)(*(IntPtr**)_captureDevice)[5];
            if (createCapTex(_captureDevice, &sharedDesc, IntPtr.Zero, &pSrcShared) != 0 || pSrcShared == IntPtr.Zero)
            {
                sharedDesc.MiscFlags = D3D11_RESOURCE_MISC_SHARED;
                if (createCapTex(_captureDevice, &sharedDesc, IntPtr.Zero, &pSrcShared) != 0 || pSrcShared == IntPtr.Zero)
                {
                    Marshal.Release(pFull);
                    return false;
                }
            }

            Guid iidRes = IidDxgiResource;
            if (Marshal.QueryInterface(pSrcShared, in iidRes, out IntPtr pDxgiRes) != 0 || pDxgiRes == IntPtr.Zero)
            {
                Marshal.Release(pSrcShared);
                Marshal.Release(pFull);
                return false;
            }

            IntPtr sharedHandle = IntPtr.Zero;
            try
            {
                var getHandle = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)pDxgiRes)[8];
                if (getHandle(pDxgiRes, &sharedHandle) != 0 || sharedHandle == IntPtr.Zero)
                {
                    Marshal.Release(pSrcShared);
                    Marshal.Release(pFull);
                    return false;
                }
            }
            finally
            {
                Marshal.Release(pDxgiRes);
            }

            Guid iidTex2D = IidD3D11Texture2D;
            IntPtr pDstShared = IntPtr.Zero;
            var openShared = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)_d3dDevice)[28];
            if (openShared(_d3dDevice, sharedHandle, &iidTex2D, &pDstShared) != 0 || pDstShared == IntPtr.Zero)
            {
                Marshal.Release(pSrcShared);
                Marshal.Release(pFull);
                return false;
            }

            IntPtr pCapKm = IntPtr.Zero;
            IntPtr pWinKm = IntPtr.Zero;
            if ((sharedDesc.MiscFlags & D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX) != 0)
            {
                Guid iidKm = IidDxgiKeyedMutex;
                if (Marshal.QueryInterface(pSrcShared, in iidKm, out pCapKm) != 0 ||
                    Marshal.QueryInterface(pDstShared, in iidKm, out pWinKm) != 0)
                {
                    if (pCapKm != IntPtr.Zero) { Marshal.Release(pCapKm); pCapKm = IntPtr.Zero; }
                    if (pWinKm != IntPtr.Zero) { Marshal.Release(pWinKm); pWinKm = IntPtr.Zero; }
                }
            }

            _hybridSrcSharedTex = pSrcShared;
            _hybridDstSharedTex = pDstShared;
            _captureKeyedMutex = pCapKm;
            _win2dKeyedMutex = pWinKm;
        }

        _fullMonitorTexture = pFull;
        _fullTexW = width;
        _fullTexH = height;
        _fullTexFmt = fmt;
        _validFullSubrect = default;
        return true;
    }

    private bool EnsureUprightSdrTarget(int width, int height)
    {
        if (_uprightSdrTarget != null && _uprightW == width && _uprightH == height && _liveDevice != null && ReferenceEquals(_uprightSdrTarget.Device, _liveDevice))
        {
            return true;
        }
        lock (_sync)
        {
            try { _uprightSdrTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _uprightSdrTarget = new CanvasRenderTarget(
                _liveDevice!,
                width,
                height,
                96f,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                CanvasAlphaMode.Premultiplied);
            _uprightW = width;
            _uprightH = height;
            return true;
        }
    }

    private unsafe bool EnsureCropTexture(int width, int height, int format, bool needRtv)
    {
        int fmt = format > 0 ? format : DXGI_FORMAT_B8G8R8A8_UNORM;
        if (_cropTexture != IntPtr.Zero && _liveBitmap != null &&
            _cropTexW == width && _cropTexH == height && _cropTexFmt == fmt &&
            _cropIsRtvBound == needRtv)
        {
            return true;
        }

        DisposeCropTexture();

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = (uint)fmt,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 0,
            BindFlags = (uint)(D3D11_BIND_SHADER_RESOURCE | (needRtv ? D3D11_BIND_RENDER_TARGET : 0)),
            CPUAccessFlags = 0,
            MiscFlags = 0
        };

        IntPtr pTex = IntPtr.Zero;
        var createTex = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)(*(IntPtr**)_d3dDevice)[5];
        if (createTex(_d3dDevice, &desc, IntPtr.Zero, &pTex) != 0 || pTex == IntPtr.Zero)
        {
            return false;
        }

        IntPtr pRtv = IntPtr.Zero;
        if (needRtv)
        {
            var createRtv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)_d3dDevice)[9];
            if (createRtv(_d3dDevice, pTex, IntPtr.Zero, &pRtv) != 0)
            {
                pRtv = IntPtr.Zero;
            }
        }

        Guid iidSurf = IidDxgiSurface;
        if (Marshal.QueryInterface(pTex, in iidSurf, out IntPtr pDxgiSurface) != 0 || pDxgiSurface == IntPtr.Zero)
        {
            if (pRtv != IntPtr.Zero) Marshal.Release(pRtv);
            Marshal.Release(pTex);
            return false;
        }

        IntPtr pWinRtSurf = IntPtr.Zero;
        try
        {
            if (CreateDirect3D11SurfaceFromDXGISurface(pDxgiSurface, out pWinRtSurf) != 0 || pWinRtSurf == IntPtr.Zero)
            {
                if (pRtv != IntPtr.Zero) Marshal.Release(pRtv);
                Marshal.Release(pTex);
                return false;
            }

            IDirect3DSurface d3dSurface = WinRT.MarshalInterface<IDirect3DSurface>.FromAbi(pWinRtSurf);
            CanvasBitmap bitmap = CanvasBitmap.CreateFromDirect3D11Surface(_liveDevice!, d3dSurface, 96f, CanvasAlphaMode.Ignore);
            lock (_sync)
            {
                _cropTexture = pTex;
                _cropRtv = pRtv;
                _cropDxSurface = d3dSurface;
                _liveBitmap = bitmap;
                _cropTexW = width;
                _cropTexH = height;
                _cropTexFmt = fmt;
                _cropIsRtvBound = needRtv;
            }
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            if (pRtv != IntPtr.Zero) Marshal.Release(pRtv);
            Marshal.Release(pTex);
            return false;
        }
        finally
        {
            if (pWinRtSurf != IntPtr.Zero) Marshal.Release(pWinRtSurf);
            Marshal.Release(pDxgiSurface);
        }
    }

    private void UpdateLiveCaptureTimerInterval()
    {
        bool isActiveDrag = (Environment.TickCount64 - _lastWindowMoveTicks) < 400;
        int nextMs = LumenGeometry.ComputeLiveDesktopPollIntervalMs(_consecutiveTimeouts, isActiveDrag);
        if (nextMs != _currentLivePollMs)
        {
            _currentLivePollMs = nextMs;
        }
    }

    private void StartLiveCaptureTimer()
    {
        if (_liveCaptureThread is { IsAlive: true })
        {
            _liveCaptureWake?.Set();
            return;
        }

        _consecutiveTimeouts = 0;
        _currentLivePollMs = 33;
        _liveCaptureWake?.Dispose();
        _liveCaptureCts?.Dispose();
        var cts = new CancellationTokenSource();
        var wake = new AutoResetEvent(true);
        _liveCaptureCts = cts;
        _liveCaptureWake = wake;
        var thread = new Thread(() => LiveCaptureThreadLoop(cts.Token, wake))
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "LumenLiveDesktopCapture"
        };
        _liveCaptureThread = thread;
        thread.Start();
    }

    private void LiveCaptureThreadLoop(CancellationToken token, AutoResetEvent wake)
    {
        while (!token.IsCancellationRequested && _isActive && !_isPaused)
        {
            int waitMs = Math.Clamp(_currentLivePollMs, 16, 100);
            try { wake.WaitOne(waitMs); }
            catch (ObjectDisposedException) { break; }

            if (token.IsCancellationRequested || !_isActive || _isPaused)
            {
                break;
            }
            if (_hwnd != IntPtr.Zero && IsIconic(_hwnd))
            {
                continue;
            }

            bool recropOnly = Interlocked.Exchange(ref _liveRecropRequested, 0) != 0 && _hasFullMonitorFrame;
            lock (_liveCaptureLock)
            {
                if (token.IsCancellationRequested || !_isActive || _isPaused)
                {
                    break;
                }
                CaptureLiveFrame(forceRecropOnly: recropOnly);
            }
        }
    }

    private void StopLiveCapture(bool restoreAffinity)
    {
        var cts = _liveCaptureCts;
        var wake = _liveCaptureWake;
        var thread = _liveCaptureThread;
        _liveCaptureCts = null;
        _liveCaptureWake = null;
        _liveCaptureThread = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        if (wake != null)
        {
            try { wake.Set(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        if (thread is { IsAlive: true } && !ReferenceEquals(thread, Thread.CurrentThread))
        {
            try { thread.Join(250); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        try { wake?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        try { cts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

        lock (_liveCaptureLock)
        {
            ReleaseDuplicationResources();
        }
        if (restoreAffinity && _affinityExcludedHwnd != IntPtr.Zero)
        {
            ApplyWindowCaptureAffinity(_affinityExcludedHwnd, exclude: false);
        }
    }

    private void ReleaseDuplicationResources()
    {
        DisposeCropTexture();
        DisposeFullMonitorTextures();
        if (_duplication != IntPtr.Zero)
        {
            Marshal.Release(_duplication);
            _duplication = IntPtr.Zero;
        }
        if (_isHybridSharedGpu)
        {
            if (_captureContext != IntPtr.Zero) Marshal.Release(_captureContext);
            if (_captureDevice != IntPtr.Zero) Marshal.Release(_captureDevice);
        }
        _captureContext = IntPtr.Zero;
        _captureDevice = IntPtr.Zero;
        _isHybridSharedGpu = false;
        if (_d3dContext != IntPtr.Zero)
        {
            Marshal.Release(_d3dContext);
            _d3dContext = IntPtr.Zero;
        }
        if (_d3dDevice != IntPtr.Zero)
        {
            Marshal.Release(_d3dDevice);
            _d3dDevice = IntPtr.Zero;
        }
        _liveDevice = null;
        _duplOutputRect = default;
        _activeHdrWhiteScale = 0f;
        _activeRotationDegrees = 0;
        _hasFullMonitorFrame = false;
        _lastCropClientX = int.MinValue;
    }

    private void DisposeFullMonitorTextures()
    {
        if (_win2dKeyedMutex != IntPtr.Zero)
        {
            Marshal.Release(_win2dKeyedMutex);
            _win2dKeyedMutex = IntPtr.Zero;
        }
        if (_captureKeyedMutex != IntPtr.Zero)
        {
            Marshal.Release(_captureKeyedMutex);
            _captureKeyedMutex = IntPtr.Zero;
        }
        if (_hybridDstSharedTex != IntPtr.Zero)
        {
            Marshal.Release(_hybridDstSharedTex);
            _hybridDstSharedTex = IntPtr.Zero;
        }
        if (_hybridSrcSharedTex != IntPtr.Zero)
        {
            Marshal.Release(_hybridSrcSharedTex);
            _hybridSrcSharedTex = IntPtr.Zero;
        }
        if (_fullMonitorTexture != IntPtr.Zero)
        {
            Marshal.Release(_fullMonitorTexture);
            _fullMonitorTexture = IntPtr.Zero;
        }
        _fullTexW = 0;
        _fullTexH = 0;
        _fullTexFmt = 0;
        _validFullSubrect = default;
        _hasFullMonitorFrame = false;
        _protectedContentDetected = false;
    }

    private void DisposeCropTexture()
    {
        lock (_sync)
        {
            if (_hdrScaleEffect != null)
            {
                try { _hdrScaleEffect.Source = null; _hdrScaleEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _hdrScaleEffect = null;
            }
            try { _uprightSdrTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _uprightSdrTarget = null;
            _uprightW = 0;
            _uprightH = 0;
            try { _liveBitmap?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _liveBitmap = null;
            try { _cropDxSurface?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _cropDxSurface = null;
            if (_cropRtv != IntPtr.Zero)
            {
                Marshal.Release(_cropRtv);
                _cropRtv = IntPtr.Zero;
            }
            if (_cropTexture != IntPtr.Zero)
            {
                Marshal.Release(_cropTexture);
                _cropTexture = IntPtr.Zero;
            }
            _cropTexW = 0;
            _cropTexH = 0;
            _cropTexFmt = 0;
            _cropIsRtvBound = false;
        }
    }

    private void DisposeWallpaperResources()
    {
        Interlocked.Increment(ref _wallpaperLoadEpoch);
        lock (_sync)
        {
            try { _wallpaperBitmap?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _wallpaperBitmap = null;
            _wallpaperDevice = null;
            _loadedWallpaperOriginalW = 0;
            _loadedWallpaperOriginalH = 0;
            _loadedWallpaperPath = null;
            _loadedWallpaperWriteTicks = 0;
            _wallpaperRectInRoot = default;
        }
    }

    private void ApplyWindowCaptureAffinity(IntPtr hwnd, bool exclude)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            if (exclude)
            {
                if (_affinityExcludedHwnd == hwnd) return;
                if (SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE))
                {
                    _affinityExcludedHwnd = hwnd;
                }
            }
            else
            {
                SetWindowDisplayAffinity(hwnd, WDA_NONE);
                if (_affinityExcludedHwnd == hwnd)
                {
                    _affinityExcludedHwnd = IntPtr.Zero;
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void SetStatusState(string? message, bool fallbackActive, string detail)
    {
        if (_liveFallbackActive == fallbackActive &&
            string.Equals(_statusMessage, message, StringComparison.Ordinal) &&
            string.Equals(_statusDetail, detail, StringComparison.Ordinal))
        {
            return;
        }
        _liveFallbackActive = fallbackActive;
        _statusMessage = message;
        _statusDetail = detail;
        var dq = App.MainDispatcher ?? _dispatcherQueue;
        if (dq != null && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(() =>
            {
                try { StatusChanged?.Invoke(); }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            });
            return;
        }
        try
        {
            StatusChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void RaiseBackdropUpdated()
    {
        var handlers = BackdropUpdated;
        if (handlers == null) return;

        var dq = App.MainDispatcher;
        if (dq != null && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(() =>
            {
                try
                {
                    BackdropUpdated?.Invoke();
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }
            });
            return;
        }

        try
        {
            handlers.Invoke();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static unsafe bool TryGetNativeD3D11AndDxgiDevices(CanvasDevice device, out IntPtr pD3dDevice, out IntPtr pDxgiDevice)
    {
        pD3dDevice = IntPtr.Zero;
        pDxgiDevice = IntPtr.Zero;
        if (device is not WinRT.IWinRTObject winrtObj) return false;

        var nativeObj = winrtObj.NativeObject;
        IntPtr pUnknown = nativeObj?.ThisPtr ?? IntPtr.Zero;
        if (pUnknown == IntPtr.Zero) return false;

        Guid iidAccess = IidDxgiInterfaceAccess;
        if (Marshal.QueryInterface(pUnknown, in iidAccess, out IntPtr pAccess) != 0 || pAccess == IntPtr.Zero)
        {
            GC.KeepAlive(nativeObj);
            return false;
        }

        try
        {
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)pAccess)[3];
            Guid iidD3d = IidD3D11Device;
            IntPtr tmpD3d = IntPtr.Zero;
            if (getInterface(pAccess, &iidD3d, &tmpD3d) != 0 || tmpD3d == IntPtr.Zero)
            {
                return false;
            }
            Guid iidDxgi = IidDxgiDevice;
            IntPtr tmpDxgi = IntPtr.Zero;
            if (getInterface(pAccess, &iidDxgi, &tmpDxgi) != 0 || tmpDxgi == IntPtr.Zero)
            {
                Marshal.Release(tmpD3d);
                return false;
            }
            pD3dDevice = tmpD3d;
            pDxgiDevice = tmpDxgi;
            return true;
        }
        finally
        {
            Marshal.Release(pAccess);
            GC.KeepAlive(nativeObj);
        }
    }

    private static bool TryGetMonitorRect(IntPtr hwnd, out PixelRect rect)
    {
        rect = default;
        IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero) return false;
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(hMon, ref info)) return false;
        rect = new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
        return rect.Width > 0 && rect.Height > 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_POINTER_POSITION { public POINT Position; public int Visible; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public DXGI_OUTDUPL_POINTER_POSITION PointerPosition;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC { public uint Count; public uint Quality; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BOX
    {
        public uint Left;
        public uint Top;
        public uint Front;
        public uint Right;
        public uint Bottom;
        public uint Back;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, int dwClsContext, in Guid riid, out IntPtr ppv);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        IntPtr pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out int pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);
}
