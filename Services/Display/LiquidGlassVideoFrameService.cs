using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.Graphics.Display;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Media.Playback;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Display;

[Flags]
public enum LiquidGlassParameterChangeKind
{
    None = 0,
    Blur = 1 << 0,
    Refraction = 1 << 1,
    PassThrough = 1 << 2,
    Sheen = 1 << 3,
    SystemPolicy = 1 << 4,
    All = Blur | Refraction | PassThrough | Sheen | SystemPolicy
}

/// <summary>
/// Coordinates Frame-Server GPU video capture and triple-buffered Glassy delivery for
/// Liquid Glass optical refraction overlays without halting native MPO when disabled.
/// </summary>
public sealed class LiquidGlassVideoFrameService
{
    internal interface ILiquidGlassViewportObserver
    {
        bool TryGetRootBounds(out Rect boundsInRoot);
    }

    public static LiquidGlassVideoFrameService Instance { get; } = new();

    private const int DefaultMaxCaptureWidth = 1920;
    private const int DefaultMaxFrostedWidth = 960;
    private const int MaxAcrylicFrostedWidth = 640;

    private readonly object _swapLock = new();
    private readonly object _captureLock = new();
    private readonly object _presenterDrawLock = new();
    private readonly Queue<CanvasRenderTarget> _recyclePool = new(2);

    private CanvasRenderTarget? _mfBack;
    private CanvasRenderTarget? _sharedMid;
    private CanvasRenderTarget? _presenterFront;
    private CanvasRenderTarget? _uiFront;
    private CanvasRenderTarget? _retiredMfBack;
    private CanvasRenderTarget? _retiredSharedMid;

    private bool _hasNewMid;
    private long _frameVersion;
    private long _sharedMidVersion;
    private long _presenterFrontVersion;
    private long _uiFrontVersion;
    private long _lastPresenterDrawnVersion;
    private int _generation;
    private int _uiNotifyQueued;
    private int _overlayWakeQueued;
    private bool _isDeviceLostHooked;
    private volatile bool _fp16CaptureRejectedForTrack;
    private volatile bool _areFullscreenOverlaysVisible = true;
    private volatile bool _hasFullscreenCenterOverlay;
    private long _lastFrostedRenderTicks;
    private volatile int _hostDisplayPixelWidth;
    private volatile int _activeSwapChainPixelWidth;

    private GpuEnvironmentInfo? _cachedGpuEnv;
    private int _gpuDetectStarted;
    private readonly object _gpuProfileCacheLock = new();
    private CanvasDevice? _cachedProfileDevice;
    private ActiveDxgiAdapterInfo? _cachedActiveAdapter;
    private GpuPreference _cachedProfilePref;
    private bool _cachedProfileBatterySaver;
    private uint _cachedProfileVideoW;
    private int _cachedProfileDisplayW;
    private ulong _cachedProfileDisplayLuid;
    private GpuEnvironmentInfo? _cachedProfileEnv;
    private bool _cachedProfileFullscreen;
    private LiquidGlassGpuProfile? _cachedResolvedProfile;
    internal long ActiveGpuProfileResolveCount { get; private set; }
    internal long FrostedBlurInvalidationCount { get; private set; }
    private static readonly ConditionalWeakTable<CanvasDevice, StrongBoxBool> HdrFloatSupportCache = new();
    private sealed class StrongBoxBool { public bool Value; }

    private FrameworkElement? _videoHostElement;
    private Rect _renderedVideoRectInHost;
    private Rect _lastKnownVideoRectInRoot;
    private Stretch _videoStretch = Stretch.Uniform;

    public Rect LastKnownVideoRectInRoot => _lastKnownVideoRectInRoot;
    private int _sharedMidGeneration;
    private int _presenterFrontGeneration;
    private int _uiFrontGeneration;
    private WeakReference<MediaPlayer>? _attachedPlayer;

    public const double MaxPhysicalBlurRadius = 24.0;
    public const double MaxPhysicalRefractionDisplacement = 64.0;

    public static (double Blur, double Refraction, double PassThrough, double Sheen) GetPresetParameters(Models.GlassyStylePreset preset) =>
        preset switch
        {
            Models.GlassyStylePreset.Balanced => (0.0, 85.0, 96.0, 35.0),
            Models.GlassyStylePreset.Frosted => (65.0, 35.0, 32.0, 55.0),
            _ => (0.0, 100.0, 98.0, 85.0)
        };

    private readonly object _frostedLock = new();
    private CanvasRenderTarget? _frostedVideoFront;
    private long _frostedVideoVersion = -1;
    private double _frostedVideoBlurRadius = -1;
    private bool _frostedWasFullFrame = true;
    private BorderEffect? _videoBlurBorder;
    private SaturationEffect? _videoBlurSaturation;
    private GaussianBlurEffect? _videoBlurEffect;
    private ScaleEffect? _videoBlurScale;
    private ColorMatrixEffect? _videoHdrWhiteNormalizeEffect;
    private TableTransferEffect? _videoHdrRolloffTransferEffect;
    private GammaTransferEffect? _videoHdrGammaEncodeEffect;
    private PixelShaderEffect? _videoFrostedToneMapEffect;
    private CanvasDevice? _videoFrostedToneMapDevice;
    private HdrToneMappingShaderParams? _lastFrostedToneParams;
    private PixelShaderEffect? _lastFrostedToneEffect;
    private ColorSourceEffect? _videoAcrylicBlackEffect;
    private ColorSourceEffect? _videoAcrylicTintColorEffect;
    private CompositeEffect? _videoAcrylicCompositeEffect;
    private BlendEffect? _videoAcrylicLuminosityEffect;
    private CrossFadeEffect? _videoAcrylicCrossFadeEffect;
    private CanvasRenderTarget? _chromaSampleTarget;
    private int _activeFrostedConsumers;

    private readonly HashSet<ILiquidGlassViewportObserver> _viewportObservers = new();
    private volatile bool _anyObserverMayOverlapVideo = true;
    private bool _previouslyEvaluatedAnyOverlap = true;
    private bool _hasActiveWindowedVideoRoi;
    private Rect _activeWindowedVideoRoiInRoot;
    private Rect _frostedVideoRoiRectInFrame;
    internal bool HasAnyObserverMayOverlapVideo => _anyObserverMayOverlapVideo;
    internal long WindowedSkippedUiDispatchCount { get; private set; }

    private static readonly float[] s_hdrRolloffGammaLut = CreateHdrRolloffGammaLut();

    private static float[] CreateHdrRolloffGammaLut()
    {
        const int count = 65;
        const float maxHeadroom = 4.0f;
        var lut = new float[count];
        for (int i = 0; i < count; i++)
        {
            float normHdr = (i / (float)(count - 1)) * maxHeadroom;
            float rolled = Math.Clamp((normHdr * (1.0f + 0.08f * normHdr)) / (1.0f + 0.35f * normHdr), 0.0f, 1.0f);
            lut[i] = rolled > 1e-5f ? MathF.Pow(rolled, 1.0f / 2.2f) : 0.0f;
        }
        return lut;
    }

    internal void RegisterViewportObserver(ILiquidGlassViewportObserver observer)
    {
        if (observer == null) return;
        _viewportObservers.Add(observer);
        NotifyObserverGeometryChanged();
    }

    internal void UnregisterViewportObserver(ILiquidGlassViewportObserver observer)
    {
        if (observer == null) return;
        _viewportObservers.Remove(observer);
        NotifyObserverGeometryChanged();
    }

    internal void NotifyObserverGeometryChanged()
    {
        _anyObserverMayOverlapVideo = true;
    }

    private bool RefreshWindowedVideoOverlapSnapshotOnUiThread(out bool shouldDispatchFrameUpdated)
    {
        if (Helpers.ThemeHelper.IsFullscreenPresentationActive)
        {
            _hasActiveWindowedVideoRoi = false;
            _activeWindowedVideoRoiInRoot = default;
            _anyObserverMayOverlapVideo = true;
            _previouslyEvaluatedAnyOverlap = true;
            shouldDispatchFrameUpdated = true;
            return true;
        }

        Rect videoRect = _lastKnownVideoRectInRoot;
        bool anyOverlapped = false;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        if (videoRect.Width > 1 && videoRect.Height > 1)
        {
            foreach (var observer in _viewportObservers)
            {
                if (!observer.TryGetRootBounds(out Rect obsRect) || obsRect.Width <= 1 || obsRect.Height <= 1)
                {
                    continue;
                }

                if (LiquidGlassGeometry.IsRectOverlapping(
                    videoRect.X, videoRect.Y, videoRect.Width, videoRect.Height,
                    obsRect.X, obsRect.Y, obsRect.Width, obsRect.Height, 4.0))
                {
                    anyOverlapped = true;
                    minX = Math.Min(minX, Math.Max(videoRect.X, obsRect.X));
                    minY = Math.Min(minY, Math.Max(videoRect.Y, obsRect.Y));
                    maxX = Math.Max(maxX, Math.Min(videoRect.Right, obsRect.Right));
                    maxY = Math.Max(maxY, Math.Min(videoRect.Bottom, obsRect.Bottom));
                }
            }
        }

        _hasActiveWindowedVideoRoi = anyOverlapped && maxX > minX && maxY > minY;
        _activeWindowedVideoRoiInRoot = _hasActiveWindowedVideoRoi
            ? new Rect(minX, minY, maxX - minX, maxY - minY)
            : default;

        bool wasAny = _previouslyEvaluatedAnyOverlap;
        _previouslyEvaluatedAnyOverlap = anyOverlapped;
        _anyObserverMayOverlapVideo = anyOverlapped;
        shouldDispatchFrameUpdated = anyOverlapped || wasAny;
        return anyOverlapped;
    }

    private bool TryComputeWindowedOverlapRoiPixels(
        int outW,
        int outH,
        Rect videoRectInRoot,
        out Rect roiPx,
        out bool coversMostOfFrame)
    {
        coversMostOfFrame = true;
        roiPx = default;
        if (videoRectInRoot.Width <= 1 || videoRectInRoot.Height <= 1 || outW <= 1 || outH <= 1)
        {
            return false;
        }

        // Refresh active observer union if we are on the UI thread cleanly.
        if (App.IsOnMainUiThread)
        {
            RefreshWindowedVideoOverlapSnapshotOnUiThread(out _);
        }

        if (!_hasActiveWindowedVideoRoi || _activeWindowedVideoRoiInRoot.Width <= 1 || _activeWindowedVideoRoiInRoot.Height <= 1)
        {
            coversMostOfFrame = false;
            return false;
        }

        double padDip = MaxPhysicalBlurRadius + 8.0;
        double scaleX = outW / videoRectInRoot.Width;
        double scaleY = outH / videoRectInRoot.Height;
        double leftPx = Math.Clamp(Math.Floor(((_activeWindowedVideoRoiInRoot.X - padDip) - videoRectInRoot.X) * scaleX), 0, outW);
        double topPx = Math.Clamp(Math.Floor(((_activeWindowedVideoRoiInRoot.Y - padDip) - videoRectInRoot.Y) * scaleY), 0, outH);
        double rightPx = Math.Clamp(Math.Ceiling(((_activeWindowedVideoRoiInRoot.Right + padDip) - videoRectInRoot.X) * scaleX), leftPx, outW);
        double bottomPx = Math.Clamp(Math.Ceiling(((_activeWindowedVideoRoiInRoot.Bottom + padDip) - videoRectInRoot.Y) * scaleY), topPx, outH);
        double rw = rightPx - leftPx;
        double rh = bottomPx - topPx;
        if (rw < 4 || rh < 4)
        {
            coversMostOfFrame = false;
            return false;
        }

        coversMostOfFrame = (rw * rh) >= (outW * (double)outH * 0.65);
        roiPx = new Rect(leftPx, topPx, rw, rh);
        return true;
    }

    public bool HasActiveFrostedConsumers => Volatile.Read(ref _activeFrostedConsumers) > 0;
    public bool AreFullscreenOverlaysVisible => !Helpers.ThemeHelper.IsFullscreenPresentationActive || _areFullscreenOverlaysVisible;
    public bool ShouldRenderFullscreenGlass => !Helpers.ThemeHelper.IsFullscreenPresentationActive || _areFullscreenOverlaysVisible;
    public bool IsCapturingHdrFloat => _uiFront != null && _uiFront.Format == DirectXPixelFormat.R16G16B16A16Float;

    internal event Action? VideoPresenterFrameReady;

    private static readonly Guid IidDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidDxgiSwapChain3 = new("94D99BB8-BCF4-46FA-8012-743D547311E5");
    private static readonly Guid IidD3D11Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");
    private static readonly ConditionalWeakTable<CanvasDevice, object> MultithreadProtectedDevices = new();
    private static readonly object MultithreadInitLock = new();

    /// <summary>
    /// Enables D3D11 Immediate Context multithread protection on a Win2D CanvasDevice so
    /// concurrent Media Foundation CopyFrameToVideoSurface calls and UI Win2D EndDraw calls
    /// never corrupt the shared GPU driver context.
    /// </summary>
    internal void IncrementFrostedConsumer() => Interlocked.Increment(ref _activeFrostedConsumers);

    internal void DecrementFrostedConsumer() => Interlocked.Decrement(ref _activeFrostedConsumers);

    internal bool IsPrebakedAcrylicFrame(CanvasBitmap? frame) =>
        frame != null && ReferenceEquals(frame, _frostedVideoFront) && _frostedVideoBlurRadius < 0;

    /// <summary>
    /// Controls whether fullscreen Glassy HUD overlays are visible. When false during passive playback,
    /// frosted blur passes and lens redraws pause cleanly while video swapchain presentation continues uninterrupted.
    /// </summary>
    public void SetFullscreenOverlaysVisible(bool visible, bool hasCenterOverlay = false)
    {
        bool changed = _areFullscreenOverlaysVisible != visible || _hasFullscreenCenterOverlay != hasCenterOverlay;
        _areFullscreenOverlaysVisible = visible;
        _hasFullscreenCenterOverlay = hasCenterOverlay;
        if (!changed)
        {
            return;
        }

        if (hasCenterOverlay && visible && !_frostedWasFullFrame)
        {
            // Force next frosted fetch to render the full frame when center drawers/modals appear
            lock (_frostedLock)
            {
                _frostedVideoVersion = -1;
            }
        }

        if (visible)
        {
            QueueOverlayWakeNotification();
        }
    }

    private void QueueOverlayWakeNotification()
    {
        if (Interlocked.CompareExchange(ref _overlayWakeQueued, 1, 0) != 0)
        {
            return;
        }

        DispatcherQueue? dispatcher = App.IsOnMainUiThread
            ? (App.MainDispatcher)
            : App.MainDispatcher;
        if (dispatcher == null)
        {
            Interlocked.Exchange(ref _overlayWakeQueued, 0);
            return;
        }

        bool queued = dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _overlayWakeQueued, 0);
            WarmAndNotifyFrostedObserversOnUiThread();
        });

        if (!queued)
        {
            Interlocked.Exchange(ref _overlayWakeQueued, 0);
        }
    }

    /// <summary>
    /// Pre-bakes the cached frosted surface for the newly active fullscreen scheme (e.g. Acrylic ↔ Glassy)
    /// and notifies active lenses so scheme switching takes effect on the very next composition frame.
    /// </summary>
    public void PrewarmCurrentFullscreenFrostedFrame() =>
        WarmAndNotifyFrostedObserversOnUiThread();

    private void WarmAndNotifyFrostedObserversOnUiThread()
    {
        try
        {
            if (ShouldRenderFullscreenGlass)
            {
                if (HasActiveFrostedConsumers)
                {
                    if (IsFullscreenAcrylicVideoActive)
                    {
                        _ = AcquireAcrylicFrostedUiFrameAndVideoRect();
                    }
                    else if (IsLiquidGlassEnabledForVideo && EffectiveBlurRadius > 0.25)
                    {
                        _ = AcquireFrostedUiFrameAndVideoRect();
                    }
                }
                FrameUpdated?.Invoke();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static float ActiveHdrWhiteScaleForBitmap(CanvasBitmap? bitmap)
    {
        if (bitmap == null || bitmap.Format != DirectXPixelFormat.R16G16B16A16Float)
        {
            return 0f;
        }

        float whiteNits = 200f;
        try
        {
            if (App.Services != null && AppServices.DisplayManager != null)
            {
                whiteNits = MathF.Max(80f, AppServices.DisplayManager.SdrWhiteLevelInNits);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return MathF.Max(1.0f, whiteNits / 80f);
    }

    internal static unsafe bool TryConfigureSwapChainColorSpace(CanvasSwapChain? swapChain, bool isHdrScRgb)
    {
        if (swapChain == null)
        {
            return false;
        }

        try
        {
            if (swapChain is not WinRT.IWinRTObject winrtObj)
            {
                return false;
            }

            var nativeObj = winrtObj.NativeObject;
            IntPtr pUnknown = nativeObj?.ThisPtr ?? IntPtr.Zero;
            if (pUnknown == IntPtr.Zero)
            {
                return false;
            }

            Guid iidAccess = IidDxgiInterfaceAccess;
            if (Marshal.QueryInterface(pUnknown, in iidAccess, out IntPtr pAccess) != 0 || pAccess == IntPtr.Zero)
            {
                GC.KeepAlive(nativeObj);
                return false;
            }

            try
            {
                IntPtr* vtblAccess = *(IntPtr**)pAccess;
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtblAccess[3];
                Guid iidSwap3 = IidDxgiSwapChain3;
                IntPtr pSwap3 = IntPtr.Zero;
                if (getInterface(pAccess, &iidSwap3, &pSwap3) != 0 || pSwap3 == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    IntPtr* vtblSwap3 = *(IntPtr**)pSwap3;
                    // IDXGISwapChain3::CheckColorSpaceSupport (slot 37), SetColorSpace1 (slot 38)
                    uint desiredColorSpace = isHdrScRgb ? 1u /* G10_NONE_P709 scRGB */ : 0u /* G22_NONE_P709 sRGB */;
                    var checkSupport = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, int>)vtblSwap3[37];
                    uint supportFlags = 0;
                    if (checkSupport(pSwap3, desiredColorSpace, &supportFlags) < 0 || (supportFlags & 2u) == 0)
                    {
                        return false;
                    }

                    var setColorSpace1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtblSwap3[38];
                    return setColorSpace1(pSwap3, desiredColorSpace) >= 0;
                }
                finally
                {
                    Marshal.Release(pSwap3);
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
            return false;
        }
    }

    internal static bool IsHdrFloatSupported(CanvasDevice? device)
    {
        if (device == null)
        {
            return false;
        }

        if (HdrFloatSupportCache.TryGetValue(device, out var cached))
        {
            return cached.Value;
        }

        bool supported = false;
        try
        {
            supported = device.IsPixelFormatSupported(DirectXPixelFormat.R16G16B16A16Float);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        HdrFloatSupportCache.AddOrUpdate(device, new StrongBoxBool { Value = supported });
        return supported;
    }

    internal bool WillUseHdrFloatPipeline()
    {
        if (_fp16CaptureRejectedForTrack || !IsVideoFrameServerNeededForVideo)
        {
            return false;
        }

        try
        {
            if (App.Services == null)
            {
                return false;
            }

            var hdr = AppServices.HdrPipeline;
            var dm = AppServices.DisplayManager;
            var settings = AppServices.Settings?.Current;
            bool isHdrRelevant = hdr?.IsHdrActive == true
                              || (hdr is HdrPipelineService hp && hp.IsContentHdr)
                              || dm?.IsHdrActive == true
                              || dm?.IsWcgActive == true
                              || settings?.HdrMode == Models.HdrMode.ForceOn
                              || settings?.HdrMode == Models.HdrMode.ForceSdr;

            if (!isHdrRelevant)
            {
                return false;
            }

            return IsHdrFloatSupported(CanvasDevice.GetSharedDevice());
        }
        catch
        {
            return false;
        }
    }

    internal static bool ShouldSwapChainUseHdrScRgb()
    {
        try
        {
            if (App.Services == null || AppServices.DisplayManager == null)
            {
                return false;
            }

            var dm = AppServices.DisplayManager;
            bool advancedColorDesktop = dm.IsHdrActive || dm.IsWcgActive;
            return advancedColorDesktop && AppServices.Settings?.Current?.HdrMode != Models.HdrMode.ForceSdr;
        }
        catch
        {
            return false;
        }
    }

    internal void UpdateActiveSwapChainPixelWidth(int widthPx)
    {
        _activeSwapChainPixelWidth = widthPx > 0 ? widthPx : 0;
    }

    internal void InvalidateFrostedVideoCache()
    {
        lock (_frostedLock)
        {
            _frostedVideoVersion = -1;
        }
        FrostedBlurInvalidationCount++;
    }

    internal static int ComputeOptimalCaptureWidth(
        int natW,
        int natH,
        int tierMaxCaptureWidth,
        int swapChainPixelWidth,
        bool isFullscreen,
        out int targetH)
    {
        int capW = Math.Max(640, tierMaxCaptureWidth);
        if (!isFullscreen && swapChainPixelWidth >= 320)
        {
            capW = Math.Clamp(Math.Max(swapChainPixelWidth, 1280), 640, tierMaxCaptureWidth);
        }

        int targetW = Math.Min(natW, capW);
        targetW = Math.Max(2, (targetW / 2) * 2);
        double ratio = (double)targetW / Math.Max(1, natW);
        targetH = Math.Max(2, ((int)Math.Round(natH * ratio) / 2) * 2);
        return targetW;
    }

    private void EnsureGpuProfileInitialized()
    {
        if (Volatile.Read(ref _gpuDetectStarted) != 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _gpuDetectStarted, 1, 0) == 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    _cachedGpuEnv = await HardwareDetectionService.DetectGpuEnvironmentAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            });
        }
    }

    public void UpdateHostDisplayPixelWidth(int pixelWidth)
    {
        if (pixelWidth > 0)
        {
            _hostDisplayPixelWidth = pixelWidth;
        }
    }

    public LiquidGlassGpuProfile ActiveGpuProfile
    {
        get
        {
            EnsureGpuProfileInitialized();
            var settings = TryGetAppSettings();
            GpuPreference pref = settings?.PreferredGpu ?? GpuPreference.Auto;
            bool batterySaver = Helpers.ThemeHelper.IsBatterySaverActive;
            bool isFullscreen = Helpers.ThemeHelper.IsFullscreenPresentationActive;
            uint videoW = NaturalVideoWidth;
            int displayW = _hostDisplayPixelWidth;
            ulong displayLuid = App.Services != null ? AppServices.DisplayManager.MonitorAdapterLuid : 0UL;
            var gpuEnv = _cachedGpuEnv;
            CanvasDevice? device = null;
            try
            {
                device = CanvasDevice.GetSharedDevice();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            lock (_gpuProfileCacheLock)
            {
                bool deviceChanged = !ReferenceEquals(device, _cachedProfileDevice);
                if (deviceChanged)
                {
                    _cachedProfileDevice = device;
                    _cachedActiveAdapter = null;
                    if (device != null)
                    {
                        try
                        {
                            _cachedActiveAdapter = HardwareDetectionService.DetectActiveCanvasDeviceGpu(device);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    }
                }

                if (_cachedResolvedProfile is { } cached &&
                    !deviceChanged &&
                    _cachedProfilePref == pref &&
                    _cachedProfileBatterySaver == batterySaver &&
                    _cachedProfileVideoW == videoW &&
                    _cachedProfileDisplayW == displayW &&
                    _cachedProfileDisplayLuid == displayLuid &&
                    ReferenceEquals(_cachedProfileEnv, gpuEnv) &&
                    _cachedProfileFullscreen == isFullscreen)
                {
                    return cached;
                }

                ActiveGpuProfileResolveCount++;
                var profile = ResolveGpuProfile(
                    gpuEnv,
                    pref,
                    batterySaver,
                    videoW,
                    _cachedActiveAdapter,
                    (uint)Math.Max(0, displayW),
                    displayLuid);

                // Pace windowed frosted Glassy blurs at ~60Hz max to curb GPU churn while keeping fullscreen HUD fluid
                if (!isFullscreen && profile.MinFrostedIntervalMs == 0)
                {
                    profile = profile with { MinFrostedIntervalMs = 16 };
                }

                _cachedProfilePref = pref;
                _cachedProfileBatterySaver = batterySaver;
                _cachedProfileVideoW = videoW;
                _cachedProfileDisplayW = displayW;
                _cachedProfileDisplayLuid = displayLuid;
                _cachedProfileEnv = gpuEnv;
                _cachedProfileFullscreen = isFullscreen;
                _cachedResolvedProfile = profile;
                return profile;
            }
        }
    }

    public static LiquidGlassGpuProfile ResolveGpuProfile(
        GpuEnvironmentInfo? gpuEnv,
        GpuPreference preference,
        bool batterySaverActive,
        uint videoWidth = 0)
        => ResolveGpuProfile(gpuEnv, preference, batterySaverActive, videoWidth, activeAdapter: null, displayPixelWidth: 0);

    public static LiquidGlassGpuProfile ResolveGpuProfile(
        GpuEnvironmentInfo? gpuEnv,
        GpuPreference preference,
        bool batterySaverActive,
        uint videoWidth,
        ActiveDxgiAdapterInfo? activeAdapter,
        uint displayPixelWidth = 0,
        ulong displayAdapterLuid = 0)
    {
        bool isCrossAdapter = activeAdapter != null &&
                                activeAdapter.AdapterLuid != 0 &&
                                displayAdapterLuid != 0 &&
                                activeAdapter.AdapterLuid != displayAdapterLuid;

        if (batterySaverActive || preference == GpuPreference.PowerSaving)
        {
            return new LiquidGlassGpuProfile(
                LiquidGlassGpuQualityTier.Efficiency,
                MaxCaptureWidth: 1280,
                MaxFrostedWidth: 720,
                MaxAcrylicFrostedWidth: 512,
                MaxSamplerOffsetCap: 48,
                PreferBalancedBlur: false,
                MinFrostedIntervalMs: 33,
                IsCrossAdapterCopy: isCrossAdapter);
        }

        // If Windows bound our Win2D/DXGI device to an integrated / low-VRAM GPU (e.g. dual-GPU laptop under Auto),
        // scale cleanly up to the physical monitor width (QHD/4K) when non-software hardware is active, while respecting 1920 cap at FHD/unknown.
        if (activeAdapter != null && activeAdapter.IsLowVramOrIntegrated)
        {
            int maxAllowed = isCrossAdapter ? 2560 : 3840;
            int maxCap = (!activeAdapter.IsSoftwareAdapter && displayPixelWidth > 1920)
                ? Math.Clamp((int)displayPixelWidth, 1280, maxAllowed)
                : DefaultMaxCaptureWidth;
            int iGpuCaptureCap = displayPixelWidth > 0
                ? Math.Clamp((int)displayPixelWidth, 1280, maxCap)
                : DefaultMaxCaptureWidth;
            return new LiquidGlassGpuProfile(
                LiquidGlassGpuQualityTier.Balanced,
                MaxCaptureWidth: iGpuCaptureCap,
                MaxFrostedWidth: DefaultMaxFrostedWidth,
                MaxAcrylicFrostedWidth: MaxAcrylicFrostedWidth,
                MaxSamplerOffsetCap: 72,
                PreferBalancedBlur: false,
                MinFrostedIntervalMs: 33,
                IsCrossAdapterCopy: isCrossAdapter);
        }

        if (gpuEnv?.DiscreteGpu is { } discrete)
        {
            // WMI AdapterRAM is uint32 and caps around 4095 MB for >= 4 GB discrete GPUs.
            int captureCap = discrete.DedicatedMemoryMB >= 3500
                ? ((videoWidth > 3840 && displayPixelWidth > 3840 && !isCrossAdapter)
                    ? Math.Min((int)displayPixelWidth, 5120)
                    : ((videoWidth > 2560 || displayPixelWidth > 2560) ? 3840 : 2560))
                : 2560;
            if (isCrossAdapter && captureCap > 3840)
            {
                captureCap = 3840;
            }
            return new LiquidGlassGpuProfile(
                LiquidGlassGpuQualityTier.Ultra,
                MaxCaptureWidth: captureCap,
                MaxFrostedWidth: 1280,
                MaxAcrylicFrostedWidth: 768,
                MaxSamplerOffsetCap: 96,
                PreferBalancedBlur: true,
                MinFrostedIntervalMs: 0,
                IsCrossAdapterCopy: isCrossAdapter);
        }

        if (preference == GpuPreference.HighPerformance && gpuEnv == null)
        {
            int captureCap = (videoWidth > 3840 && displayPixelWidth > 3840)
                ? Math.Min((int)displayPixelWidth, 5120)
                : ((videoWidth > 2560 || displayPixelWidth > 2560) ? 3840 : 2560);
            return new LiquidGlassGpuProfile(
                LiquidGlassGpuQualityTier.Ultra,
                MaxCaptureWidth: captureCap,
                MaxFrostedWidth: 1280,
                MaxAcrylicFrostedWidth: 768,
                MaxSamplerOffsetCap: 96,
                PreferBalancedBlur: true,
                MinFrostedIntervalMs: 0,
                IsCrossAdapterCopy: isCrossAdapter);
        }

        int balancedCap = displayPixelWidth > 1920
            ? Math.Clamp((int)displayPixelWidth, 1280, 3840)
            : DefaultMaxCaptureWidth;
        return new LiquidGlassGpuProfile(
            LiquidGlassGpuQualityTier.Balanced,
            MaxCaptureWidth: balancedCap,
            MaxFrostedWidth: DefaultMaxFrostedWidth,
            MaxAcrylicFrostedWidth: MaxAcrylicFrostedWidth,
            MaxSamplerOffsetCap: 72,
            PreferBalancedBlur: false,
            MinFrostedIntervalMs: 0,
            IsCrossAdapterCopy: isCrossAdapter);
    }

    internal static unsafe bool EnsureD3D11MultithreadProtected(CanvasDevice? device)
    {
        if (device == null)
        {
            return false;
        }

        if (MultithreadProtectedDevices.TryGetValue(device, out _))
        {
            return true;
        }

        lock (MultithreadInitLock)
        {
            if (MultithreadProtectedDevices.TryGetValue(device, out _))
            {
                return true;
            }

            try
            {
                if (!TryWithD3D11Multithread(device, pMultithread =>
                {
                    IntPtr* vtblMt = *(IntPtr**)pMultithread;
                    // ID3D11Multithread::SetMultithreadProtected is vtable slot 5 (0..2 IUnknown, 3 Enter, 4 Leave, 5 SetMultithreadProtected, 6 GetMultithreadProtected).
                    var setMtProtected = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)vtblMt[5];
                    var getMtProtected = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtblMt[6];
                    _ = setMtProtected(pMultithread, 1);
                    return getMtProtected(pMultithread) != 0;
                }))
                {
                    return false;
                }

                MultithreadProtectedDevices.AddOrUpdate(device, new object());
                return true;
            }
            catch (Exception ex)
            {
                var msg = $"[LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected] Error: {ex.Message}";
                System.Diagnostics.Debug.WriteLine(msg);
                Diagnostics.LumiereDiagnosticsLogger.Log(msg);
                return false;
            }
        }
    }

    internal static unsafe bool IsD3D11MultithreadProtected(CanvasDevice? device)
    {
        if (device == null)
        {
            return false;
        }

        try
        {
            return TryWithD3D11Multithread(device, pMultithread =>
            {
                IntPtr* vtblMt = *(IntPtr**)pMultithread;
                var getMtProtected = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtblMt[6];
                return getMtProtected(pMultithread) != 0;
            });
        }
        catch
        {
            return false;
        }
    }

    internal static bool? TryEnsureSharedDeviceD3D11MultithreadProtected()
    {
        if (EnsureD3D11MultithreadProtected(null) || IsD3D11MultithreadProtected(null))
        {
            return false;
        }

        CanvasDevice? device;
        try
        {
            device = CanvasDevice.GetSharedDevice();
        }
        catch
        {
            return null;
        }

        if (device == null)
        {
            return false;
        }

        return EnsureD3D11MultithreadProtected(device) && IsD3D11MultithreadProtected(device);
    }

    private static unsafe bool TryWithD3D11Multithread(CanvasDevice device, Func<IntPtr, bool> action)
    {
        if (device is not WinRT.IWinRTObject winrtObj)
        {
            return false;
        }

        var nativeObj = winrtObj.NativeObject;
        IntPtr pUnknown = nativeObj?.ThisPtr ?? IntPtr.Zero;
        if (pUnknown == IntPtr.Zero)
        {
            return false;
        }

        Guid iidAccess = IidDxgiInterfaceAccess;
        if (Marshal.QueryInterface(pUnknown, in iidAccess, out IntPtr pAccess) != 0 || pAccess == IntPtr.Zero)
        {
            GC.KeepAlive(nativeObj);
            return false;
        }

        try
        {
            IntPtr* vtblAccess = *(IntPtr**)pAccess;
            // IDirect3DDxgiInterfaceAccess::GetInterface is vtable slot 3 (after IUnknown QI/AddRef/Release).
            var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtblAccess[3];
            Guid iidMt = IidD3D11Multithread;
            IntPtr pMultithread = IntPtr.Zero;
            if (getInterface(pAccess, &iidMt, &pMultithread) != 0 || pMultithread == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                return action(pMultithread);
            }
            finally
            {
                Marshal.Release(pMultithread);
            }
        }
        finally
        {
            Marshal.Release(pAccess);
            GC.KeepAlive(nativeObj);
        }
    }

    public static double ScaleBlurPercentToRadius(double percent)
        => (Math.Clamp(percent, 0.0, 100.0) / 100.0) * MaxPhysicalBlurRadius;

    public static double ScaleRefractionPercentToDisplacement(double percent)
        => (Math.Clamp(percent, 0.0, 100.0) / 100.0) * MaxPhysicalRefractionDisplacement;

    private static Models.AppSettings? TryGetAppSettings() =>
        App.Services != null ? AppServices.Settings?.Current : null;

    public static Models.FullscreenControlsScheme EffectiveFullscreenScheme =>
        TryGetAppSettings()?.FullscreenControlsScheme ?? Models.FullscreenControlsScheme.Acrylic;

    public static bool IsLiquidGlassEnabledForVideo =>
        Helpers.ThemeHelper.IsFullscreenPresentationActive
            ? EffectiveFullscreenScheme == Models.FullscreenControlsScheme.Glassy
            : TryGetAppSettings()?.BackdropType == Models.AppThemeBackdrop.LiquidGlass;

    public static bool IsFullscreenAcrylicVideoActive =>
        Helpers.ThemeHelper.IsFullscreenPresentationActive
        && EffectiveFullscreenScheme == Models.FullscreenControlsScheme.Acrylic;

    public static bool IsVideoFrameServerNeededForPresentation(bool isFullscreenPresentation)
    {
        var settings = TryGetAppSettings();
        if (settings != null && settings.ColorBlindMode != Models.ColorBlindMode.Off)
        {
            return true;
        }

        bool backdropNeedsFrameServer = isFullscreenPresentation
            ? EffectiveFullscreenScheme != Models.FullscreenControlsScheme.Transparent
            : settings?.BackdropType == Models.AppThemeBackdrop.LiquidGlass;

        if (backdropNeedsFrameServer)
        {
            return true;
        }

        bool isContentHdr = App.Services != null &&
            (AppServices.HdrPipeline?.IsHdrActive == true ||
             (AppServices.HdrPipeline is HdrPipelineService hp && hp.IsContentHdr) ||
             (AppServices.Playback?.CurrentTrack is { } tr &&
              !string.IsNullOrEmpty(tr.HdrFormat) &&
              !tr.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase)));

        bool displayHdrOrEdr = App.Services != null &&
            (AppServices.DisplayManager?.IsHdrActive == true || AppServices.DisplayManager?.CanStreamHdr == true);

        return HdrToneMappingCoordinator.RequiresToneMappingShaderOutsideGlass(
            settings,
            isContentHdr,
            displayHdrOrEdr);
    }

    public static bool IsVideoFrameServerNeededForVideo =>
        IsVideoFrameServerNeededForPresentation(Helpers.ThemeHelper.IsFullscreenPresentationActive);

    public bool IsEnabled => IsLiquidGlassEnabledForVideo || IsVideoFrameServerNeededForVideo;
    internal bool HasReadyUiFrame => _uiFront != null || (_hasNewMid && _sharedMid != null);
    internal bool HasReadyPresenterFrame => _presenterFront != null || _sharedMid != null || _uiFront != null;
    public Models.GlassyStylePreset ActiveGlassyPreset => TryGetAppSettings()?.GlassyPreset ?? Models.GlassyStylePreset.Crystal;
    public double ActiveBlurAmount => GetPresetParameters(ActiveGlassyPreset).Blur;
    public double ActiveRefractionAmount => GetPresetParameters(ActiveGlassyPreset).Refraction;
    public double ActivePassThroughAmount => GetPresetParameters(ActiveGlassyPreset).PassThrough;
    public double ActiveSheenAmount => GetPresetParameters(ActiveGlassyPreset).Sheen;
    public float PassThroughFactor => (float)(ActivePassThroughAmount / 100.0);
    public float SheenFactor => (float)(ActiveSheenAmount / 100.0);
    public double EffectiveBlurRadius => ScaleBlurPercentToRadius(ActiveBlurAmount);
    public double EffectiveRefractionDisplacement => ScaleRefractionPercentToDisplacement(ActiveRefractionAmount);
    public long FrameVersion => Volatile.Read(ref _frameVersion);
    public uint NaturalVideoWidth { get; private set; }
    public uint NaturalVideoHeight { get; private set; }

    public event Action? FrameUpdated;
    public event Action? ParametersChanged;
    public event Action<LiquidGlassParameterChangeKind>? ParametersChangedDetailed;

    public void NotifyParametersChanged() => NotifyParametersChanged(LiquidGlassParameterChangeKind.All);

    public void NotifyParametersChanged(LiquidGlassParameterChangeKind changedKinds)
    {
        if (changedKinds == LiquidGlassParameterChangeKind.None)
        {
            return;
        }

        try
        {
            if ((changedKinds & (LiquidGlassParameterChangeKind.Blur | LiquidGlassParameterChangeKind.Refraction | LiquidGlassParameterChangeKind.SystemPolicy)) != 0)
            {
                _frostedVideoVersion = -1;
                FrostedBlurInvalidationCount++;
            }
            ParametersChangedDetailed?.Invoke(changedKinds);
            ParametersChanged?.Invoke();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[LiquidGlassVideoFrameService.NotifyParametersChanged] Error: {ex.Message}");
        }
    }

    public readonly record struct EffectiveGlassParameters(
        float RefractAmount,
        float PassThrough,
        float Sheen,
        float BlurRadius,
        LiquidGlassVariant Variant);

    public enum LiquidGlassGpuQualityTier
    {
        Efficiency,
        Balanced,
        Ultra
    }

    public readonly record struct LiquidGlassGpuProfile(
        LiquidGlassGpuQualityTier Tier,
        int MaxCaptureWidth,
        int MaxFrostedWidth,
        int MaxAcrylicFrostedWidth,
        int MaxSamplerOffsetCap,
        bool PreferBalancedBlur,
        long MinFrostedIntervalMs,
        bool IsCrossAdapterCopy = false);

    public static bool IsHighContrastActive
    {
        get
        {
            try
            {
                return AppServices.Settings?.Current?.HighContrastMode == true ||
                       SystemAccentProvider.IsHighContrastEnabled;
            }
            catch
            {
                return false;
            }
        }
    }

    public EffectiveGlassParameters ResolveEffectiveParameters(
        LiquidGlassVariant requestedVariant,
        double refractionScale,
        bool isNestedInGlassSurface = false)
    {
        if (requestedVariant == LiquidGlassVariant.Identity || IsHighContrastActive)
        {
            return new EffectiveGlassParameters(0f, 0f, 0f, 0f, LiquidGlassVariant.Identity);
        }

        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            float reducedPass = Math.Min(PassThroughFactor, 0.25f);
            float reducedSheen = Math.Min(SheenFactor, 0.35f);
            return new EffectiveGlassParameters(0f, reducedPass, reducedSheen, 0f, LiquidGlassVariant.Regular);
        }

        float refractNorm = (float)Math.Clamp((refractionScale * EffectiveRefractionDisplacement) / 32.0, 0.0, 1.85);
        float effectivePass = isNestedInGlassSurface
            ? Math.Clamp(1.0f - ((1.0f - PassThroughFactor) * 0.45f), 0f, 1f)
            : PassThroughFactor;
        return new EffectiveGlassParameters(
            refractNorm,
            effectivePass,
            SheenFactor,
            (float)EffectiveBlurRadius,
            requestedVariant);
    }

    private LiquidGlassVideoFrameService()
    {
        SystemAccentProvider.TransparencyEffectsChanged += OnTransparencyEffectsChanged;
        SystemAccentProvider.HighContrastChanged += OnHighContrastPolicyChanged;
    }

    private void OnTransparencyEffectsChanged()
    {
        try
        {
            (App.MainDispatcher ?? App.MainWindowContent?.DispatcherQueue)?
                .TryEnqueue(() => NotifyParametersChanged(LiquidGlassParameterChangeKind.SystemPolicy));
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnHighContrastPolicyChanged()
    {
        try
        {
            (App.MainDispatcher ?? App.MainWindowContent?.DispatcherQueue)?
                .TryEnqueue(() => NotifyParametersChanged(LiquidGlassParameterChangeKind.SystemPolicy));
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void AttachMediaPlayer(MediaPlayer? player)
    {
        if (player == null) return;

        try
        {
            EnsureD3D11MultithreadProtected(CanvasDevice.GetSharedDevice());
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (_attachedPlayer != null && _attachedPlayer.TryGetTarget(out var existing))
        {
            if (ReferenceEquals(existing, player)) return;
            try { existing.VideoFrameAvailable -= OnMediaPlayerVideoFrameAvailable; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        try
        {
            player.VideoFrameAvailable -= OnMediaPlayerVideoFrameAvailable;
            player.VideoFrameAvailable += OnMediaPlayerVideoFrameAvailable;
            _attachedPlayer = new WeakReference<MediaPlayer>(player);
            _fp16CaptureRejectedForTrack = false;
        }
        catch (Exception ex)
        {
            var msg = $"[LiquidGlassVideoFrameService.AttachMediaPlayer] Error: {ex.Message}";
            System.Diagnostics.Debug.WriteLine(msg);
            Diagnostics.LumiereDiagnosticsLogger.Log(msg);
        }
    }

    public void DetachMediaPlayer(MediaPlayer? player)
    {
        if (player == null) return;
        try
        {
            player.VideoFrameAvailable -= OnMediaPlayerVideoFrameAvailable;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (_attachedPlayer != null && _attachedPlayer.TryGetTarget(out var existing) && ReferenceEquals(existing, player))
        {
            _attachedPlayer = null;
        }
        _fp16CaptureRejectedForTrack = false;
        ClearFrames();
    }

    public void SetVideoHost(FrameworkElement? hostElement, Rect renderedRectInHost, Stretch stretch = Stretch.Uniform)
    {
        _videoHostElement = hostElement;
        _renderedVideoRectInHost = renderedRectInHost;
        _videoStretch = stretch;
        if (hostElement == null || renderedRectInHost.Width <= 0 || renderedRectInHost.Height <= 0)
        {
            _lastKnownVideoRectInRoot = default;
            NotifyObserverGeometryChanged();
            return;
        }
        if (hostElement.IsLoaded)
        {
            try
            {
                var pt = hostElement.TransformToVisual(null).TransformPoint(new Point(renderedRectInHost.X, renderedRectInHost.Y));
                _lastKnownVideoRectInRoot = new Rect(pt.X, pt.Y, renderedRectInHost.Width, renderedRectInHost.Height);
            }
            catch
            {
                _lastKnownVideoRectInRoot = renderedRectInHost;
            }
        }
        NotifyObserverGeometryChanged();
    }

    public void UpdateRenderedVideoRect(Rect renderedRectInHost)
    {
        _renderedVideoRectInHost = renderedRectInHost;
        NotifyObserverGeometryChanged();
    }

    private static void DisposeTargetList(List<CanvasRenderTarget>? list)
    {
        if (list == null) return;
        foreach (var target in list)
        {
            var t = target;
            TryDisposeTarget(ref t);
        }
    }

    private void ReturnOrRetireTargetUnsafe(
        CanvasRenderTarget? candidate,
        int expectedW,
        int expectedH,
        DirectXPixelFormat expectedFormat,
        CanvasDevice? expectedDevice,
        ref List<CanvasRenderTarget>? toDispose)
    {
        if (candidate == null ||
            ReferenceEquals(candidate, _sharedMid) ||
            ReferenceEquals(candidate, _presenterFront) ||
            ReferenceEquals(candidate, _uiFront) ||
            ReferenceEquals(candidate, _mfBack))
        {
            return;
        }

        if (_recyclePool.Count < 2 &&
            expectedDevice != null &&
            (int)candidate.SizeInPixels.Width == expectedW &&
            (int)candidate.SizeInPixels.Height == expectedH &&
            candidate.Format == expectedFormat &&
            ReferenceEquals(candidate.Device, expectedDevice))
        {
            _recyclePool.Enqueue(candidate);
        }
        else
        {
            (toDispose ??= new List<CanvasRenderTarget>()).Add(candidate);
        }
    }

    private void AddIfUnpinnedForDisposeUnsafe(CanvasRenderTarget? candidate, ref List<CanvasRenderTarget>? toDispose)
    {
        if (candidate == null ||
            ReferenceEquals(candidate, _sharedMid) ||
            ReferenceEquals(candidate, _presenterFront) ||
            ReferenceEquals(candidate, _uiFront) ||
            ReferenceEquals(candidate, _mfBack))
        {
            return;
        }
        (toDispose ??= new List<CanvasRenderTarget>()).Add(candidate);
    }

    public void ClearFrames()
    {
        Interlocked.Increment(ref _generation);
        List<CanvasRenderTarget>? toDispose = null;
        lock (_presenterDrawLock)
        {
            lock (_swapLock)
            {
                _hasNewMid = false;
                _sharedMidGeneration = 0;
                _sharedMidVersion = 0;
                _lastPresenterDrawnVersion = 0;

                var oldMid = _sharedMid;
                _sharedMid = null;
                var oldPres = _presenterFront;
                _presenterFront = null;
                _presenterFrontGeneration = 0;
                _presenterFrontVersion = 0;

                while (_recyclePool.Count > 0)
                {
                    AddIfUnpinnedForDisposeUnsafe(_recyclePool.Dequeue(), ref toDispose);
                }

                AddIfUnpinnedForDisposeUnsafe(oldMid, ref toDispose);
                AddIfUnpinnedForDisposeUnsafe(oldPres, ref toDispose);
                TryDisposeTarget(ref _retiredSharedMid);
            }
        }
        lock (_captureLock)
        {
            TryDisposeTarget(ref _mfBack);
            TryDisposeTarget(ref _retiredMfBack);
        }
        DisposeTargetList(toDispose);
        lock (_frostedLock)
        {
            DisposeFrostedResourcesUnsafe();
        }
        NaturalVideoWidth = 0;
        NaturalVideoHeight = 0;
        _lastKnownVideoRectInRoot = default;
        _fp16CaptureRejectedForTrack = false;
        Interlocked.Increment(ref _frameVersion);
        if (ShouldRenderFullscreenGlass)
        {
            QueueFrameUpdatedNotification();
        }
    }

    /// <summary>
    /// Acquires the latest captured frame strictly for the Frame-Server swapchain presenter without
    /// touching UI-thread XAML objects. Executes <paramref name="drawAction"/> under the presenter pin
    /// so MF callbacks never recycle or overwrite the texture mid-draw.
    /// </summary>
    internal bool TryDrawLatestPresenterFrame(bool forceRedraw, Func<CanvasRenderTarget, bool> drawAction)
    {
        if (drawAction == null) return false;
        List<CanvasRenderTarget>? toDispose = null;
        bool presented = false;

        lock (_presenterDrawLock)
        {
            CanvasRenderTarget? frameToDraw;
            long versionToDraw;
            lock (_swapLock)
            {
                int currentGen = Volatile.Read(ref _generation);
                if (_sharedMid != null &&
                    _sharedMidGeneration == currentGen &&
                    (!ReferenceEquals(_presenterFront, _sharedMid) || _presenterFrontVersion != _sharedMidVersion))
                {
                    var oldPres = _presenterFront;
                    _presenterFront = _sharedMid;
                    _presenterFrontGeneration = _sharedMidGeneration;
                    _presenterFrontVersion = _sharedMidVersion;
                    ReturnOrRetireTargetUnsafe(
                        oldPres,
                        (int)_sharedMid.SizeInPixels.Width,
                        (int)_sharedMid.SizeInPixels.Height,
                        _sharedMid.Format,
                        _sharedMid.Device,
                        ref toDispose);
                }
                else if (_presenterFront != null && _presenterFrontGeneration != currentGen)
                {
                    var oldPres = _presenterFront;
                    _presenterFront = null;
                    _presenterFrontGeneration = 0;
                    _presenterFrontVersion = 0;
                    AddIfUnpinnedForDisposeUnsafe(oldPres, ref toDispose);
                }

                frameToDraw = _presenterFront;
                versionToDraw = _presenterFrontVersion;
                if (frameToDraw == null || (!forceRedraw && _lastPresenterDrawnVersion == versionToDraw))
                {
                    frameToDraw = null;
                }
            }

            if (frameToDraw != null)
            {
                presented = drawAction(frameToDraw);
                if (presented)
                {
                    _lastPresenterDrawnVersion = versionToDraw;
                }
            }
        }

        DisposeTargetList(toDispose);
        return presented;
    }

    /// <summary>
    /// Computes the destination video rect inside a host container according to its Stretch mode.
    /// </summary>
    public static Rect ComputeVideoRenderRect(double hostWidth, double hostHeight, double videoWidth, double videoHeight, Stretch stretch)
    {
        var activeAspect = App.Services != null
            ? (AppServices.PlaybackViewModel?.SelectedAspectRatio ?? AppServices.Settings?.Current?.DefaultAspectRatio ?? AspectRatioOption.Auto)
            : AspectRatioOption.Auto;

        if (activeAspect is AspectRatioOption.Ratio16x9 or AspectRatioOption.Ratio4x3 or AspectRatioOption.Ratio21x9)
        {
            return Helpers.VideoAspectLayoutHelper.ComputeForcedAspectRect(hostWidth, hostHeight, activeAspect);
        }

        Stretch effectiveStretch = activeAspect == AspectRatioOption.Fill ? Stretch.Fill : stretch;
        var mode = effectiveStretch switch
        {
            Stretch.None => LiquidGlassStretchMode.None,
            Stretch.Fill => LiquidGlassStretchMode.Fill,
            Stretch.UniformToFill => LiquidGlassStretchMode.UniformToFill,
            _ => LiquidGlassStretchMode.Uniform
        };

        var r = LiquidGlassGeometry.ComputeVideoRenderRect(hostWidth, hostHeight, videoWidth, videoHeight, mode);
        return new Rect(r.X, r.Y, r.Width, r.Height);
    }

    public (CanvasRenderTarget? Frame, Rect VideoRectInRoot) AcquireUiFrameAndVideoRect()
    {
        List<CanvasRenderTarget>? toDispose = null;
        int currentGen = Volatile.Read(ref _generation);

        lock (_swapLock)
        {
            if (_sharedMid != null &&
                _sharedMidGeneration == currentGen &&
                (!ReferenceEquals(_uiFront, _sharedMid) || _uiFrontVersion != _sharedMidVersion))
            {
                var oldUi = _uiFront;
                _uiFront = _sharedMid;
                _uiFrontGeneration = _sharedMidGeneration;
                _uiFrontVersion = _sharedMidVersion;
                _hasNewMid = false;
                ReturnOrRetireTargetUnsafe(
                    oldUi,
                    (int)_sharedMid.SizeInPixels.Width,
                    (int)_sharedMid.SizeInPixels.Height,
                    _sharedMid.Format,
                    _sharedMid.Device,
                    ref toDispose);
            }
            else if (_uiFront != null && _uiFrontGeneration != currentGen)
            {
                var oldUi = _uiFront;
                _uiFront = null;
                _uiFrontGeneration = 0;
                _uiFrontVersion = 0;
                AddIfUnpinnedForDisposeUnsafe(oldUi, ref toDispose);
            }
        }

        DisposeTargetList(toDispose);

        Rect rectInRoot = new Rect(0, 0, 0, 0);
        var host = _videoHostElement;
        FrameworkElement? sizeHost = (host != null && host.ActualWidth > 1 && host.ActualHeight > 1)
            ? host
            : host?.Parent as FrameworkElement;

        Rect localRect = _renderedVideoRectInHost;
        if (_uiFront != null &&
            sizeHost != null &&
            sizeHost.ActualWidth > 1 &&
            sizeHost.ActualHeight > 1 &&
            _uiFront.Size.Width > 1 &&
            _uiFront.Size.Height > 1)
        {
            localRect = ComputeVideoRenderRect(
                sizeHost.ActualWidth,
                sizeHost.ActualHeight,
                _uiFront.Size.Width,
                _uiFront.Size.Height,
                _videoStretch);
        }

        if (sizeHost != null && sizeHost.IsLoaded && localRect.Width > 0 && localRect.Height > 0)
        {
            try
            {
                var pt = sizeHost.TransformToVisual(null).TransformPoint(new Point(localRect.X, localRect.Y));
                rectInRoot = new Rect(pt.X, pt.Y, localRect.Width, localRect.Height);
            }
            catch
            {
                rectInRoot = localRect;
            }
        }

        if (currentGen != Volatile.Read(ref _generation))
        {
            return (null, rectInRoot);
        }

        _lastKnownVideoRectInRoot = rectInRoot;
        return (_uiFront, rectInRoot);
    }

    /// <summary>
    /// Clones the latest UI-visible video frame into a standalone GPU render target on the UI thread
    /// so fullscreen/windowed transitions preserve continuous video imagery across pipeline resets.
    /// </summary>
    internal CanvasRenderTarget? CloneCurrentUiFrameOnUiThread()
    {
        try
        {
            var (frame, _) = AcquireUiFrameAndVideoRect();
            if (frame == null || frame.SizeInPixels.Width == 0 || frame.SizeInPixels.Height == 0)
            {
                return null;
            }

            var device = frame.Device;
            if (device == null)
            {
                return null;
            }

            EnsureD3D11MultithreadProtected(device);
            var clone = new CanvasRenderTarget(
                device,
                frame.SizeInPixels.Width,
                frame.SizeInPixels.Height,
                96f,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                CanvasAlphaMode.Premultiplied);
            ColorMatrixEffect? matrix = null;
            GammaTransferEffect? gamma = null;
            try
            {
                using (var ds = clone.CreateDrawingSession())
                {
                    ds.Clear(Colors.Black);
                    ICanvasImage drawImage = frame;
                    if (frame.Format == DirectXPixelFormat.R16G16B16A16Float)
                    {
                        float invWhite = 1.0f / MathF.Max(1.0f, ActiveHdrWhiteScaleForBitmap(frame));
                        matrix = new ColorMatrixEffect
                        {
                            Source = frame,
                            ColorMatrix = new Matrix5x4
                            {
                                M11 = invWhite,
                                M22 = invWhite,
                                M33 = invWhite,
                                M44 = 1f
                            }
                        };
                        gamma = new GammaTransferEffect
                        {
                            Source = matrix,
                            RedExponent = 1f / 2.2f,
                            GreenExponent = 1f / 2.2f,
                            BlueExponent = 1f / 2.2f
                        };
                        drawImage = gamma;
                    }
                    ds.DrawImage(drawImage);
                }
            }
            finally
            {
                // Dispose D2D effects outside ds.Dispose() flush boundary.
                if (gamma != null)
                {
                    gamma.Source = null;
                    try { gamma.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                if (matrix != null)
                {
                    matrix.Source = null;
                    try { matrix.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            }
            return clone;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns a GPU-cached pre-blurred video frame matching current Blur strength so multiple active lenses
    /// share a single GaussianBlur pass per video frame rather than blurring independently.
    /// </summary>
    public (CanvasRenderTarget? Frame, Rect VideoRectInRoot) AcquireFrostedUiFrameAndVideoRect()
        => AcquireFrostedInternal(EffectiveBlurRadius, useNaturalAcrylic: false);

    /// <summary>
    /// Returns a GPU-cached pre-blurred video frame calibrated for Windows 11 Dark Acrylic
    /// (constant ~20px blur spread and balanced saturation, independent of Glassy sliders).
    /// </summary>
    public (CanvasRenderTarget? Frame, Rect VideoRectInRoot) AcquireAcrylicFrostedUiFrameAndVideoRect()
        => AcquireFrostedInternal(20.0, useNaturalAcrylic: true);

    private (CanvasRenderTarget? Frame, Rect VideoRectInRoot) AcquireFrostedInternal(double targetBlur, bool useNaturalAcrylic)
    {
        var (rawFrame, rectInRoot) = AcquireUiFrameAndVideoRect();
        if (rawFrame == null || rectInRoot.Width <= 1 || rectInRoot.Height <= 1)
        {
            return (null, rectInRoot);
        }

        if (targetBlur <= 0.25)
        {
            return (rawFrame, rectInRoot);
        }

        long ver = Volatile.Read(ref _frameVersion);
        double cacheKeyRadius = useNaturalAcrylic ? -targetBlur : targetBlur;
        var gpuProfile = ActiveGpuProfile;
        bool isFullscreen = Helpers.ThemeHelper.IsFullscreenPresentationActive;
        bool needFullFrame = isFullscreen
            ? (_hasFullscreenCenterOverlay || Helpers.ThemeHelper.HasOpenFullscreenPopups)
            : false;

        lock (_frostedLock)
        {
            int maxTargetWidth = useNaturalAcrylic ? gpuProfile.MaxAcrylicFrostedWidth : gpuProfile.MaxFrostedWidth;
            uint srcWPre = rawFrame.SizeInPixels.Width;
            uint srcHPre = rawFrame.SizeInPixels.Height;
            double downscalePre = srcWPre > maxTargetWidth ? (double)maxTargetWidth / srcWPre : 1.0;
            int outW = Math.Max(4, (int)Math.Round(srcWPre * downscalePre));
            int outH = Math.Max(4, (int)Math.Round(srcHPre * downscalePre));

            Rect desiredRoiPx = default;
            bool useWindowedRoi = !isFullscreen &&
                TryComputeWindowedOverlapRoiPixels(outW, outH, rectInRoot, out desiredRoiPx, out bool coversMost) &&
                !coversMost;
            if (!isFullscreen && !useWindowedRoi)
            {
                if (!_hasActiveWindowedVideoRoi)
                {
                    return (rawFrame, rectInRoot);
                }
                needFullFrame = true;
            }

            bool roiSatisfied = needFullFrame
                ? _frostedWasFullFrame
                : (!isFullscreen
                    ? (!_frostedWasFullFrame &&
                       desiredRoiPx.X >= _frostedVideoRoiRectInFrame.X - 0.5 &&
                       desiredRoiPx.Y >= _frostedVideoRoiRectInFrame.Y - 0.5 &&
                       desiredRoiPx.Right <= _frostedVideoRoiRectInFrame.Right + 0.5 &&
                       desiredRoiPx.Bottom <= _frostedVideoRoiRectInFrame.Bottom + 0.5)
                    : true);

            if (_frostedVideoFront != null &&
                _frostedVideoVersion == ver &&
                Math.Abs(_frostedVideoBlurRadius - cacheKeyRadius) < 0.05 &&
                roiSatisfied &&
                ReferenceEquals(_frostedVideoFront.Device, rawFrame.Device))
            {
                return (_frostedVideoFront, rectInRoot);
            }

            if (_frostedVideoFront != null &&
                gpuProfile.MinFrostedIntervalMs > 0 &&
                (Environment.TickCount64 - _lastFrostedRenderTicks) < gpuProfile.MinFrostedIntervalMs &&
                Math.Abs(_frostedVideoBlurRadius - cacheKeyRadius) < 0.05 &&
                roiSatisfied &&
                ReferenceEquals(_frostedVideoFront.Device, rawFrame.Device))
            {
                return (_frostedVideoFront, rectInRoot);
            }

            try
            {
                int captureGen = Volatile.Read(ref _generation);
                var rawDevice = rawFrame.Device;
                if (rawDevice == null)
                {
                    return (null, rectInRoot);
                }

                EnsureD3D11MultithreadProtected(rawDevice);

                uint srcW = rawFrame.SizeInPixels.Width;
                uint srcH = rawFrame.SizeInPixels.Height;
                if (srcW <= 1 || srcH <= 1)
                {
                    return (null, rectInRoot);
                }

                double downscale = downscalePre;
                // Encode HDR FP16 frames into 32-bpp BGRA8 perceptual space before blurring to halve blur VRAM/bandwidth.
                DirectXPixelFormat targetFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;

                if (_frostedVideoFront == null ||
                    (int)_frostedVideoFront.SizeInPixels.Width != outW ||
                    (int)_frostedVideoFront.SizeInPixels.Height != outH ||
                    _frostedVideoFront.Format != targetFormat ||
                    !ReferenceEquals(_frostedVideoFront.Device, rawDevice))
                {
                    TryDisposeTarget(ref _frostedVideoFront);
                    _frostedVideoFront = new CanvasRenderTarget(
                        rawDevice,
                        outW,
                        outH,
                        96f,
                        targetFormat,
                        CanvasAlphaMode.Premultiplied);
                }

                float targetSat = useNaturalAcrylic
                    ? 1.06f
                    : (float)(1.0 + (0.26 * (ActiveRefractionAmount / 100.0)) + (targetBlur > 0.5 ? 0.08 : 0.0));
                _videoBlurBorder ??= new BorderEffect { ExtendX = CanvasEdgeBehavior.Clamp, ExtendY = CanvasEdgeBehavior.Clamp };
                _videoBlurSaturation ??= new SaturationEffect();
                _videoBlurSaturation.Saturation = targetSat;
                _videoBlurEffect ??= new GaussianBlurEffect
                {
                    BorderMode = EffectBorderMode.Hard
                };
                _videoBlurEffect.Optimization = gpuProfile.PreferBalancedBlur
                    ? EffectOptimization.Balanced
                    : EffectOptimization.Speed;
                _videoBlurScale ??= new ScaleEffect
                {
                    InterpolationMode = CanvasImageInterpolation.Linear
                };

                double texelScale = outW / Math.Max(1.0, rectInRoot.Width);
                float scaledBlur = (float)Math.Clamp(targetBlur * texelScale, 0.0, MaxPhysicalBlurRadius);

                // Downscale first in linear space (~4-9x fewer texels) before HDR roll-off encoding and GaussianBlur.
                _videoBlurBorder.Source = rawFrame;
                ICanvasImage scaledOrRaw;
                if (downscale < 0.999)
                {
                    _videoBlurScale.Source = _videoBlurBorder;
                    _videoBlurScale.Scale = new Vector2((float)outW / Math.Max(1f, srcW), (float)outH / Math.Max(1f, srcH));
                    scaledOrRaw = _videoBlurScale;
                }
                else
                {
                    _videoBlurScale.Source = null;
                    scaledOrRaw = _videoBlurBorder;
                }

                ICanvasImage satSource = scaledOrRaw;
                bool isHdrFrostedSource = rawFrame.Format == DirectXPixelFormat.R16G16B16A16Float;
                var toneSettings = TryGetAppSettings();
                var hdrSvc = App.Services != null ? AppServices.HdrPipeline as HdrPipelineService : null;
                bool isContentHdr = hdrSvc?.IsContentHdr == true || (App.Services != null && AppServices.HdrPipeline?.IsHdrActive == true);
                if (isHdrFrostedSource || (!isContentHdr && toneSettings?.HdrMode == Models.HdrMode.ForceOn))
                {
                    if (Controls.LiquidGlassRefractionLens.EnsureShaderEffectInstance(
                        rawDevice,
                        HdrToneMappingCoordinator.ShaderBytes,
                        ref _videoFrostedToneMapEffect,
                        ref _videoFrostedToneMapDevice))
                    {
                        var shader = _videoFrostedToneMapEffect!;
                        shader.Source1 = scaledOrRaw;
                        shader.Source1Mapping = SamplerCoordinateMapping.OneToOne;
                        shader.MaxSamplerOffset = 0;

                        var tp = HdrToneMappingCoordinator.ResolveShaderParams(
                            toneSettings?.ToneMappingMode ?? Models.ToneMappingMode.DisplayAdaptive,
                            toneSettings?.HdrMode ?? Models.HdrMode.Auto,
                            hdrSvc?.ContentFormat ?? Models.HdrContentFormat.None,
                            hdrSvc?.SourceMaxLuminanceNits ?? 1000f,
                            App.Services != null ? AppServices.DisplayManager : null,
                            Models.ColorBlindMode.Off,
                            inputIsLinearFp16: isHdrFrostedSource,
                            swapChainIsHdrScRgb: false,
                            sourceMinNits: hdrSvc?.SourceMinLuminanceNits ?? 0.001f,
                            contentMaxFallNits: hdrSvc?.SourceMaxFallNits ?? 0f);
                        HdrToneMappingCoordinator.ApplyParams(shader, in tp, ref _lastFrostedToneParams, ref _lastFrostedToneEffect);
                        satSource = shader;
                    }
                    else if (isHdrFrostedSource)
                    {
                        float invHeadroomScale = 1.0f / (MathF.Max(1.0f, ActiveHdrWhiteScaleForBitmap(rawFrame)) * 4.0f);
                        _videoHdrWhiteNormalizeEffect ??= new ColorMatrixEffect();
                        _videoHdrWhiteNormalizeEffect.Source = scaledOrRaw;
                        _videoHdrWhiteNormalizeEffect.ColorMatrix = new Matrix5x4
                        {
                            M11 = invHeadroomScale,
                            M22 = invHeadroomScale,
                            M33 = invHeadroomScale,
                            M44 = 1f
                        };
                        _videoHdrRolloffTransferEffect ??= new TableTransferEffect
                        {
                            AlphaDisable = true,
                            ClampOutput = true,
                            RedTable = s_hdrRolloffGammaLut,
                            GreenTable = s_hdrRolloffGammaLut,
                            BlueTable = s_hdrRolloffGammaLut
                        };
                        _videoHdrRolloffTransferEffect.Source = _videoHdrWhiteNormalizeEffect;
                        satSource = _videoHdrRolloffTransferEffect;
                    }
                }

                _videoBlurSaturation.Source = satSource;
                _videoBlurEffect.Source = _videoBlurSaturation;
                _videoBlurEffect.BlurAmount = scaledBlur;
                ICanvasImage preTintImage = scaledBlur > 0.1f
                    ? _videoBlurEffect
                    : _videoBlurSaturation;

                ICanvasImage drawSource = preTintImage;
                if (useNaturalAcrylic)
                {
                    ICanvasImage acrylicInput = preTintImage;

                    // Pre-bake Windows 11 Dark Acrylic (#121216) luminosity blend once per video frame
                    // instead of evaluating a 7-effect graph separately on every visible lens control.
                    _videoAcrylicBlackEffect ??= new ColorSourceEffect { Color = Colors.Black };
                    _videoAcrylicTintColorEffect ??= new ColorSourceEffect { Color = Color.FromArgb(255, 18, 18, 22) };
                    _videoAcrylicCompositeEffect ??= new CompositeEffect { Mode = CanvasComposite.SourceOver };
                    _videoAcrylicLuminosityEffect ??= new BlendEffect { Mode = BlendEffectMode.Luminosity };
                    _videoAcrylicCrossFadeEffect ??= new CrossFadeEffect { CrossFade = 0.72f };

                    _videoAcrylicCompositeEffect.Sources.Clear();
                    _videoAcrylicCompositeEffect.Sources.Add(_videoAcrylicBlackEffect);
                    _videoAcrylicCompositeEffect.Sources.Add(acrylicInput);

                    _videoAcrylicLuminosityEffect.Background = _videoAcrylicCompositeEffect;
                    _videoAcrylicLuminosityEffect.Foreground = _videoAcrylicTintColorEffect;

                    _videoAcrylicCrossFadeEffect.Source1 = _videoAcrylicCompositeEffect;
                    _videoAcrylicCrossFadeEffect.Source2 = _videoAcrylicLuminosityEffect;
                    drawSource = _videoAcrylicCrossFadeEffect;
                }

                if (Volatile.Read(ref _generation) != captureGen)
                {
                    return (null, rectInRoot);
                }

                var outputRect = new Rect(0, 0, outW, outH);
                // Never dispose any D2D effect inside CreateDrawingSession(): Win2D flushes commands in ds.Dispose().
                using (var ds = _frostedVideoFront.CreateDrawingSession())
                {
                    ds.Clear(Colors.Transparent);
                    if (needFullFrame || outH < 64)
                    {
                        ds.DrawImage(drawSource, outputRect, outputRect);
                        if (useNaturalAcrylic)
                        {
                            ds.FillRectangle(outputRect, Color.FromArgb(62, 18, 18, 22));
                        }
                    }
                    else if (!isFullscreen && useWindowedRoi)
                    {
                        ds.DrawImage(drawSource, desiredRoiPx, desiredRoiPx);
                        if (useNaturalAcrylic)
                        {
                            ds.FillRectangle(desiredRoiPx, Color.FromArgb(62, 18, 18, 22));
                        }
                    }
                    else
                    {
                        // Fullscreen ROI band optimization: evaluate blur DAG only for top/bottom Glassy control strips
                        double topH = Math.Clamp(Math.Ceiling(outH * 0.22), 16.0, outH * 0.5);
                        double botY = Math.Floor(outH * 0.64);
                        double botH = Math.Max(16.0, outH - botY);
                        var topBand = new Rect(0, 0, outW, topH);
                        var botBand = new Rect(0, botY, outW, botH);
                        ds.DrawImage(drawSource, topBand, topBand);
                        ds.DrawImage(drawSource, botBand, botBand);
                        if (useNaturalAcrylic)
                        {
                            ds.FillRectangle(topBand, Color.FromArgb(62, 18, 18, 22));
                            ds.FillRectangle(botBand, Color.FromArgb(62, 18, 18, 22));
                        }
                    }
                }

                _frostedVideoVersion = ver;
                _frostedVideoBlurRadius = cacheKeyRadius;
                _frostedWasFullFrame = needFullFrame;
                _frostedVideoRoiRectInFrame = (!isFullscreen && useWindowedRoi) ? desiredRoiPx : default;
                _lastFrostedRenderTicks = Environment.TickCount64;
                return (_frostedVideoFront, rectInRoot);
            }
            catch
            {
                DisposeFrostedResourcesUnsafe();
                return (rawFrame, rectInRoot);
            }
            finally
            {
                // Release rawFrame from cached singleton effects immediately so triple-buffer swaps can safely reuse it.
                if (_videoAcrylicCrossFadeEffect != null)
                {
                    _videoAcrylicCrossFadeEffect.Source1 = null;
                    _videoAcrylicCrossFadeEffect.Source2 = null;
                }
                if (_videoAcrylicLuminosityEffect != null)
                {
                    _videoAcrylicLuminosityEffect.Background = null;
                    _videoAcrylicLuminosityEffect.Foreground = null;
                }
                if (_videoAcrylicCompositeEffect != null) _videoAcrylicCompositeEffect.Sources.Clear();
                if (_videoHdrGammaEncodeEffect != null) _videoHdrGammaEncodeEffect.Source = null;
                if (_videoHdrRolloffTransferEffect != null) _videoHdrRolloffTransferEffect.Source = null;
                if (_videoHdrWhiteNormalizeEffect != null) _videoHdrWhiteNormalizeEffect.Source = null;
                if (_videoFrostedToneMapEffect != null) _videoFrostedToneMapEffect.Source1 = null;
                if (_videoBlurScale != null) _videoBlurScale.Source = null;
                if (_videoBlurEffect != null) _videoBlurEffect.Source = null;
                if (_videoBlurSaturation != null) _videoBlurSaturation.Source = null;
                if (_videoBlurBorder != null) _videoBlurBorder.Source = null;
            }
        }
    }

    public void DisposeUiFrameOnUiThread()
    {
        List<CanvasRenderTarget>? toDispose = null;
        lock (_swapLock)
        {
            var oldUi = _uiFront;
            _uiFront = null;
            _uiFrontGeneration = 0;
            _uiFrontVersion = 0;
            AddIfUnpinnedForDisposeUnsafe(oldUi, ref toDispose);
        }
        DisposeTargetList(toDispose);
        lock (_frostedLock)
        {
            DisposeFrostedResourcesUnsafe();
        }
    }

    private void DisposeFrostedResourcesUnsafe()
    {
        TryDisposeTarget(ref _frostedVideoFront);
        TryDisposeTarget(ref _chromaSampleTarget);
        _frostedVideoVersion = -1;
        _frostedVideoBlurRadius = -1;
        TryDisposeEffect(ref _videoAcrylicCrossFadeEffect);
        TryDisposeEffect(ref _videoAcrylicLuminosityEffect);
        TryDisposeEffect(ref _videoAcrylicCompositeEffect);
        TryDisposeEffect(ref _videoAcrylicTintColorEffect);
        TryDisposeEffect(ref _videoAcrylicBlackEffect);
        TryDisposeEffect(ref _videoHdrGammaEncodeEffect);
        TryDisposeEffect(ref _videoHdrRolloffTransferEffect);
        TryDisposeEffect(ref _videoHdrWhiteNormalizeEffect);
        TryDisposeEffect(ref _videoFrostedToneMapEffect);
        _videoFrostedToneMapDevice = null;
        _lastFrostedToneParams = null;
        _lastFrostedToneEffect = null;
        TryDisposeEffect(ref _videoBlurScale);
        TryDisposeEffect(ref _videoBlurEffect);
        TryDisposeEffect(ref _videoBlurSaturation);
        TryDisposeEffect(ref _videoBlurBorder);
    }

    /// <summary>
    /// Samples the current live GPU video frame down to a 32x18 BGRA buffer on the UI thread
    /// without opening a second Media Foundation source reader on the active media file.
    /// </summary>
    internal bool TrySampleLiveSceneChromaPixels(out byte[]? bgra)
    {
        bgra = null;
        if (!App.IsOnMainUiThread)
        {
            return false;
        }

        var (rawFrame, _) = AcquireUiFrameAndVideoRect();
        if (rawFrame == null || rawFrame.SizeInPixels.Width <= 1 || rawFrame.SizeInPixels.Height <= 1)
        {
            return false;
        }

        lock (_frostedLock)
        {
            try
            {
                var device = rawFrame.Device;
                if (device == null) return false;
                EnsureD3D11MultithreadProtected(device);

                if (_chromaSampleTarget == null || !ReferenceEquals(_chromaSampleTarget.Device, device))
                {
                    TryDisposeTarget(ref _chromaSampleTarget);
                    _chromaSampleTarget = new CanvasRenderTarget(
                        device,
                        32,
                        18,
                        96f,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        CanvasAlphaMode.Premultiplied);
                }

                var srcRect = new Rect(0, 0, rawFrame.Size.Width, rawFrame.Size.Height);
                var dstRect = new Rect(0, 0, 32, 18);
                using (var ds = _chromaSampleTarget.CreateDrawingSession())
                {
                    ds.Clear(Colors.Black);
                    ds.DrawImage(rawFrame, dstRect, srcRect, 1f, CanvasImageInterpolation.Linear);
                }

                bgra = _chromaSampleTarget.GetPixelBytes();
                return bgra != null && bgra.Length >= 32 * 18 * 4;
            }
            catch
            {
                TryDisposeTarget(ref _chromaSampleTarget);
                bgra = null;
                return false;
            }
        }
    }

    private static void TryDisposeEffect<T>(ref T? effect) where T : class, IDisposable
    {
        if (effect == null) return;
        try { effect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        effect = null;
    }

    private void OnMediaPlayerVideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (!IsEnabled || sender == null)
        {
            return;
        }

        uint natW = 0;
        uint natH = 0;
        try
        {
            var session = sender.PlaybackSession;
            if (session == null) return;
            natW = session.NaturalVideoWidth;
            natH = session.NaturalVideoHeight;
        }
        catch
        {
            return;
        }

        if (natW == 0 || natH == 0)
        {
            return;
        }

        NaturalVideoWidth = natW;
        NaturalVideoHeight = natH;

        int maxCaptureWidth = ActiveGpuProfile.MaxCaptureWidth;
        int targetW = ComputeOptimalCaptureWidth(
            (int)natW,
            (int)natH,
            maxCaptureWidth,
            _activeSwapChainPixelWidth,
            Helpers.ThemeHelper.IsFullscreenPresentationActive,
            out int targetH);

        List<CanvasRenderTarget>? toDispose = null;
        lock (_captureLock)
        {
            TryDisposeTarget(ref _retiredMfBack);

            try
            {
                var device = CanvasDevice.GetSharedDevice();
                EnsureD3D11MultithreadProtected(device);
                if (!_isDeviceLostHooked)
                {
                    _isDeviceLostHooked = true;
                    device.DeviceLost += OnCanvasDeviceLost;
                }

                DirectXPixelFormat desiredFormat = WillUseHdrFloatPipeline() && IsHdrFloatSupported(device)
                    ? DirectXPixelFormat.R16G16B16A16Float
                    : DirectXPixelFormat.B8G8R8A8UIntNormalized;

                if (_mfBack == null ||
                    (int)_mfBack.SizeInPixels.Width != targetW ||
                    (int)_mfBack.SizeInPixels.Height != targetH ||
                    _mfBack.Format != desiredFormat ||
                    !ReferenceEquals(_mfBack.Device, device))
                {
                    Diagnostics.LumiereDiagnosticsLogger.Log($"[LiquidGlassVideoFrameService] Allocating capture surface {targetW}x{targetH} ({desiredFormat}, Tier={ActiveGpuProfile.Tier}, fp16Rejected={_fp16CaptureRejectedForTrack})");
                    if (_mfBack != null)
                    {
                        (toDispose ??= new List<CanvasRenderTarget>()).Add(_mfBack);
                        _mfBack = null;
                    }

                    lock (_swapLock)
                    {
                        while (_recyclePool.Count > 0)
                        {
                            var pooled = _recyclePool.Dequeue();
                            if ((int)pooled.SizeInPixels.Width == targetW &&
                                (int)pooled.SizeInPixels.Height == targetH &&
                                pooled.Format == desiredFormat &&
                                ReferenceEquals(pooled.Device, device))
                            {
                                _mfBack = pooled;
                                break;
                            }
                            AddIfUnpinnedForDisposeUnsafe(pooled, ref toDispose);
                        }
                    }

                    DisposeTargetList(toDispose);
                    toDispose = null;

                    _mfBack ??= new CanvasRenderTarget(
                        device,
                        targetW,
                        targetH,
                        96f,
                        desiredFormat,
                        CanvasAlphaMode.Premultiplied);
                }

                try
                {
                    sender.CopyFrameToVideoSurface(_mfBack);
                }
                catch when (desiredFormat == DirectXPixelFormat.R16G16B16A16Float)
                {
                    // Single-shot automatic fallback to BGRA8 + ACES tone map if driver/codec rejects FP16 surface
                    _fp16CaptureRejectedForTrack = true;
                    Diagnostics.LumiereDiagnosticsLogger.Log($"[LiquidGlassVideoFrameService] CopyFrameToVideoSurface rejected FP16 ({targetW}x{targetH}); falling back to B8G8R8A8UIntNormalized + shader tone-mapping.");
                    _mfBack.Dispose();
                    _mfBack = new CanvasRenderTarget(
                        device,
                        targetW,
                        targetH,
                        96f,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        CanvasAlphaMode.Premultiplied);
                    sender.CopyFrameToVideoSurface(_mfBack);
                    NotifyHdrPipelineFormatFallback();
                }
            }
            catch (Exception ex)
            {
                var msg = $"[LiquidGlassVideoFrameService.CopyFrame] Handled: {ex.Message}";
                System.Diagnostics.Debug.WriteLine(msg);
                Diagnostics.LumiereDiagnosticsLogger.Log(msg);
                TryDisposeTarget(ref _mfBack);
                DisposeTargetList(toDispose);
                return;
            }

            int captureGen = Volatile.Read(ref _generation);
            lock (_swapLock)
            {
                var oldMid = _sharedMid;
                _sharedMid = _mfBack;
                _mfBack = null;
                _sharedMidGeneration = _sharedMid != null ? captureGen : 0;
                _sharedMidVersion = Interlocked.Increment(ref _frameVersion);
                _hasNewMid = _sharedMid != null;

                ReturnOrRetireTargetUnsafe(oldMid, targetW, targetH, _sharedMid?.Format ?? DirectXPixelFormat.B8G8R8A8UIntNormalized, _sharedMid?.Device, ref toDispose);
            }
        }

        DisposeTargetList(toDispose);

        // Wake the dedicated VSync SwapChain presenter directly without hopping onto the WinUI UI thread first.
        VideoPresenterFrameReady?.Invoke();

        if (ShouldRenderFullscreenGlass &&
            (Helpers.ThemeHelper.IsFullscreenPresentationActive || _anyObserverMayOverlapVideo))
        {
            QueueFrameUpdatedNotification();
        }
        else if (ShouldRenderFullscreenGlass)
        {
            WindowedSkippedUiDispatchCount++;
        }
    }

    private static void NotifyHdrPipelineFormatFallback()
    {
        var dispatcher = App.MainDispatcher;
        dispatcher?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            try
            {
                AppServices.HdrPipeline?.RefreshFrameServerToneMapping();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    private void OnCanvasDeviceLost(CanvasDevice sender, object args)
    {
        try
        {
            sender.DeviceLost -= OnCanvasDeviceLost;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _isDeviceLostHooked = false;
        ClearFrames();
    }

    private void QueueFrameUpdatedNotification()
    {
        if (Interlocked.CompareExchange(ref _uiNotifyQueued, 1, 0) != 0)
        {
            return;
        }

        DispatcherQueue? dispatcher = App.IsOnMainUiThread
            ? (App.MainDispatcher)
            : App.MainDispatcher;
        if (dispatcher == null)
        {
            Interlocked.Exchange(ref _uiNotifyQueued, 0);
            return;
        }

        bool queued = dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _uiNotifyQueued, 0);
            try
            {
                // Skip Glassy lens invalidations when fullscreen HUD overlays are auto-hidden,
                // or when zero active windowed lenses overlap the playing video frame.
                RefreshWindowedVideoOverlapSnapshotOnUiThread(out bool shouldDispatch);
                if (ShouldRenderFullscreenGlass && shouldDispatch)
                {
                    FrameUpdated?.Invoke();
                }
            }
            catch (Exception ex)
            {
                var msg = $"[LiquidGlassVideoFrameService.FrameUpdated] Error: {ex.Message}";
                System.Diagnostics.Debug.WriteLine(msg);
                Diagnostics.LumiereDiagnosticsLogger.Log(msg);
            }
        });

        if (!queued)
        {
            Interlocked.Exchange(ref _uiNotifyQueued, 0);
        }
    }

    private static void TryDisposeTarget(ref CanvasRenderTarget? target)
    {
        if (target == null) return;
        try { target.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        target = null;
    }
}
