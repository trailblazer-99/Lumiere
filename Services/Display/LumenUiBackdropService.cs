using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using System;
using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Storage.Streams;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Captures the in-app visual layer (excluding floating overlays and navigation chrome) into a
/// pooled, GPU-preblurred Lumen snapshot using leading-edge frame pacing so Lumen
/// optical refraction stays responsive during continuous scrolling, resizing, and window drags.
/// </summary>
public sealed class LumenUiBackdropService
{
    public static LumenUiBackdropService Instance { get; } = new();

    private const double CaptureScaleFactor = 1.0;
    private const double MaxCaptureWidth = 1920.0;
    private const long MinCaptureIntervalMs = 20;
    private const long MinScrollCaptureIntervalMs = 33;
    private const long LiveScrollNotifyIntervalMs = 16;
    private const int InteractionSettleDelayMs = 110;
    private const double MaxLiveScrollShiftDip = 180.0;
    private static SolidColorBrush? s_rtbBoundsAnchorBrush;
    private WeakReference<Panel>? _anchoredPanelRef;

    private RenderTargetBitmap? _rtb;
    private CanvasBitmap? _rawSnapshot;
    private CanvasRenderTarget? _frostedSnapshot;
    private long _rawVersion;
    private long _frostedVersion = -1;
    private double _frostedBlurRadius = -1.0;
    private double _lastNotifiedScrollOffsetX = double.NaN;
    private double _lastNotifiedScrollOffsetY = double.NaN;
    private readonly LumenUiSceneCompositor _sceneCompositor = new();
    private readonly System.Collections.Generic.Dictionary<string, int> _perfReasons = new(StringComparer.Ordinal);
    private WeakReference<ILumenScrollSceneSource>? _sceneSourceRef;
    private volatile bool _isFullscreenTransitioning;
    private volatile bool _suppressUiCapture;
    private readonly object _suppressTokensLock = new();
    private readonly System.Collections.Generic.HashSet<int> _captureSuppressTokens = new();
    private volatile bool _hasEmbeddedCaptureSuppression;

    private bool IsUiCaptureSuppressed => _suppressUiCapture || _hasEmbeddedCaptureSuppression;

    public void SetEmbeddedCaptureSuppressed(int token, bool suppressed)
    {
        lock (_suppressTokensLock)
        {
            if (suppressed)
            {
                _captureSuppressTokens.Add(token);
            }
            else
            {
                _captureSuppressTokens.Remove(token);
            }
            _hasEmbeddedCaptureSuppression = _captureSuppressTokens.Count > 0;
        }
    }
    private int _perfCaptureCount;
    private long _perfCaptureTotalMs;
    private long _perfRenderTotalMs;
    private long _perfUploadTotalMs;
    private double _ewmaCaptureMs;
    private long _perfLastLogTicks;
    private bool _isRenderingHooked;

    private BorderEffect? _uiBlurBorder;
    private SaturationEffect? _uiBlurSaturation;
    private GaussianBlurEffect? _uiBlurEffect;

    private Rect _capturedRectInRoot;
    private Rect? _excludedMaskRectInRoot;
    private WeakReference<ScrollViewer>? _activeScrollViewerRef;
    private double _capturedScrollOffsetX;
    private double _capturedScrollOffsetY;
    private long _lastLiveScrollNotifyTicks;
    private WeakReference<FrameworkElement>? _defaultHostRef;
    private WeakReference<FrameworkElement>? _hostRef;
    private bool _isCapturing;
    private bool _dirty;
    private bool _isInteractionActive;
    private long _layoutTransitionUntilTicks;
    private long _lastCaptureTicks;
    private long _captureEpoch;
    private int _activeUiConsumers;
    private int _inPageModalDepth;
    private DispatcherQueueTimer? _paceTimer;
    private DispatcherQueueTimer? _interactionSettleTimer;
    private DispatcherQueue? _dispatcherQueue;

    public bool IsInteractionActive => _isInteractionActive;
    public bool HasActiveUiConsumers => Volatile.Read(ref _activeUiConsumers) > 0;
    internal bool HasOpenInPageModal => Volatile.Read(ref _inPageModalDepth) > 0;
    public bool HasUiSnapshot =>
        (_sceneCompositor.HasTarget && HasActiveSceneSource()) ||
        (_rawSnapshot != null && _capturedRectInRoot.Width > 1 && _capturedRectInRoot.Height > 1);
    public long RawVersion => Volatile.Read(ref _rawVersion);
    internal bool HasActiveMaskRect => _excludedMaskRectInRoot.HasValue;
    internal long SkippedCaptureNoConsumerCount { get; private set; }
    internal bool HasActiveSceneSource() => TryGetActiveSceneSource(out _);

    public void BeginFullscreenTransition() => _isFullscreenTransitioning = true;

    public void CompleteFullscreenTransition() => _isFullscreenTransitioning = false;

    public void SetSuppressUiCapture(bool suppress) => _suppressUiCapture = suppress;

    public void SetSceneSource(ILumenScrollSceneSource? source)
    {
        if (source == null)
        {
            _sceneSourceRef = null;
            _sceneCompositor.ResetTarget();
            return;
        }

        _sceneSourceRef = new WeakReference<ILumenScrollSceneSource>(source);
        _sceneCompositor.AttachDispatcher(_dispatcherQueue ?? DispatcherQueue.GetForCurrentThread());
        _lastCaptureTicks = Environment.TickCount64;
        if (IsThemeActive)
        {
            if (TryRenderActiveScene(force: true))
            {
                NotifySnapshotUpdated();
            }
        }
    }

    public void ClearSceneSource(ILumenScrollSceneSource source)
    {
        if (_sceneSourceRef != null && _sceneSourceRef.TryGetTarget(out var current) && ReferenceEquals(current, source))
        {
            _sceneSourceRef = null;
            _sceneCompositor.ResetTarget();
        }
    }

    public void NotifySceneSourceDirty(ILumenScrollSceneSource source)
    {
        if (!IsThemeActive)
        {
            return;
        }
        if (_sceneSourceRef != null && _sceneSourceRef.TryGetTarget(out var current) && ReferenceEquals(current, source))
        {
            if (TryRenderActiveScene(force: false))
            {
                NotifySnapshotUpdated();
            }
        }
    }

    private bool TryGetActiveSceneSource(out ILumenScrollSceneSource? source)
    {
        source = null;
        if (_sceneSourceRef == null || !_sceneSourceRef.TryGetTarget(out var target))
        {
            return false;
        }
        source = target;
        return true;
    }

    private bool TryRenderActiveScene(bool force)
    {
        if (!IsThemeActive || !TryGetActiveSceneSource(out var source) || source == null)
        {
            return false;
        }
        if (Helpers.ThemeHelper.IsFullscreenPresentationActive &&
            (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive == true)
        {
            return false;
        }

        if (!source.TryBuildLumenSceneFrame(out var frame))
        {
            return false;
        }

        _sceneCompositor.AttachDispatcher(_dispatcherQueue ?? DispatcherQueue.GetForCurrentThread());
        if (_sceneCompositor.RenderIfDirty(frame, _excludedMaskRectInRoot, force))
        {
            _capturedRectInRoot = _sceneCompositor.RectInRoot;
            Interlocked.Increment(ref _rawVersion);
            _frostedVersion = -1;
            return true;
        }
        return false;
    }

    private void OnSceneAssetLoaded()
    {
        if (IsThemeActive && TryRenderActiveScene(force: false))
        {
            NotifySnapshotUpdated();
        }
    }

    private void RecordCaptureReason(string reason)
    {
        string key = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason;
        _perfReasons[key] = _perfReasons.TryGetValue(key, out int count) ? count + 1 : 1;
    }

    private bool TryGetActiveBackdrop(out CanvasBitmap? bitmap, out Rect liveRect)
    {
        if (TryGetActiveSceneSource(out _))
        {
            if (!_sceneCompositor.HasTarget)
            {
                TryRenderActiveScene(force: false);
            }
            if (_sceneCompositor.HasTarget && _sceneCompositor.CurrentTarget != null)
            {
                bitmap = _sceneCompositor.CurrentTarget;
                liveRect = _sceneCompositor.RectInRoot;
                return true;
            }
        }
        if (_rawSnapshot != null && _capturedRectInRoot.Width > 1 && _capturedRectInRoot.Height > 1)
        {
            bitmap = _rawSnapshot;
            liveRect = GetLiveScrollAdjustedRect();
            return true;
        }
        bitmap = null;
        liveRect = default;
        return false;
    }

    internal void IncrementInPageModalOpen() => Interlocked.Increment(ref _inPageModalDepth);

    internal void DecrementInPageModalOpen()
    {
        int remaining = Interlocked.Decrement(ref _inPageModalDepth);
        if (remaining <= 0)
        {
            Interlocked.Exchange(ref _inPageModalDepth, 0);
            if (IsThemeActive)
            {
                EnsureFreshCapture();
            }
        }
    }

    internal void IncrementUiConsumer()
    {
        int count = Interlocked.Increment(ref _activeUiConsumers);
        if (count == 1 && IsThemeActive && !_isInteractionActive &&
            (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive != true)
        {
            EnsureFreshCapture();
        }
    }

    internal void DecrementUiConsumer()
    {
        int remaining = Interlocked.Decrement(ref _activeUiConsumers);
        if (remaining < 0)
        {
            Interlocked.Exchange(ref _activeUiConsumers, 0);
        }
    }

    public event Action? SnapshotUpdated;
    public event Action? EnvironmentChanged;

    private IDisposable? _memoryTrimToken;
    private IDisposable? _memoryStatsToken;

    private LumenUiBackdropService()
    {
        LumenVideoFrameService.Instance.ParametersChangedDetailed += OnParametersChanged;
        _sceneCompositor.AssetLoaded += OnSceneAssetLoaded;
        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("LumenUiBackdropService", tier =>
        {
            if (tier >= MemoryTrimTier.Deep || (tier == MemoryTrimTier.Normal && !IsThemeActive))
            {
                App.DispatchToMainUiThread(() =>
                {
                    ClearSnapshot();
                    _sceneCompositor.TrimIdle(tier);
                });
            }
            else if (tier == MemoryTrimTier.Normal)
            {
                App.DispatchToMainUiThread(() => _sceneCompositor.TrimIdle(MemoryTrimTier.Normal));
            }
        });
        if (App.Services != null)
        {
            _memoryStatsToken = AppServices.MemoryDiagnostics.RegisterProvider(
                "LumenUiBackdrop",
                GetMemoryStats);
        }
    }

    public Services.Diagnostics.MemorySubsystemStats GetMemoryStats()
    {
        long bytes = 0;
        int items = 0;
        var raw = _rawSnapshot;
        if (raw != null)
        {
            bytes += (long)raw.SizeInPixels.Width * (long)raw.SizeInPixels.Height * 4L;
            items++;
        }
        var frosted = _frostedSnapshot;
        if (frosted != null)
        {
            bytes += (long)frosted.SizeInPixels.Width * (long)frosted.SizeInPixels.Height * 4L;
            items++;
        }
        var rtb = _rtb;
        if (rtb != null)
        {
            bytes += (long)rtb.PixelWidth * (long)rtb.PixelHeight * 4L;
            items++;
        }
        var scene = _sceneCompositor.GetMemoryStats();
        bytes += scene.EstimatedBytes;
        items += scene.CachedBitmaps;
        return new Services.Diagnostics.MemorySubsystemStats("LumenUiBackdrop", bytes, items, $"textLayouts={scene.TextLayouts}");
    }

    public bool IsThemeActive =>
        App.Services != null &&
        AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.Lumen;

    public bool IsEnabled => IsThemeActive;

    public void SetDefaultHost(FrameworkElement? host)
    {
        _defaultHostRef = host != null ? new WeakReference<FrameworkElement>(host) : null;
    }

    public FrameworkElement? ResolveHost(FrameworkElement? requestedHost = null)
    {
        var mainWindow = App.MainWindowInstance;
        if (requestedHost != null)
        {
            if (mainWindow != null &&
                mainWindow.LumenCaptureHost is FrameworkElement captureHost &&
                (ReferenceEquals(requestedHost, mainWindow.RootNavigationView) ||
                 ReferenceEquals(requestedHost, mainWindow.ContentFrameHost)))
            {
                return captureHost;
            }
            return requestedHost;
        }

        if (mainWindow?.LumenCaptureHost is FrameworkElement activeHost && activeHost.IsLoaded)
        {
            return activeHost;
        }
        if (_defaultHostRef != null && _defaultHostRef.TryGetTarget(out var defHost) && defHost.IsLoaded)
        {
            return defHost;
        }
        if (_hostRef != null && _hostRef.TryGetTarget(out var lastHost) && lastHost.IsLoaded)
        {
            return lastHost;
        }
        return mainWindow?.LumenCaptureHost ?? mainWindow?.RootNavigationView;
    }

    public void SetActiveMaskRect(Rect? maskRectInRoot)
    {
        Rect? normalized = maskRectInRoot is { Width: > 1, Height: > 1 } r ? r : null;
        if (_excludedMaskRectInRoot == null && normalized == null)
        {
            return;
        }
        if (_excludedMaskRectInRoot is { } cur && normalized is { } next &&
            Math.Abs(cur.X - next.X) < 0.5 && Math.Abs(cur.Y - next.Y) < 0.5 &&
            Math.Abs(cur.Width - next.Width) < 0.5 && Math.Abs(cur.Height - next.Height) < 0.5)
        {
            return;
        }

        _excludedMaskRectInRoot = normalized;
        _frostedVersion = -1;
        if (TryGetActiveSceneSource(out _))
        {
            TryRenderActiveScene(force: false);
        }
        NotifySnapshotUpdated();
    }

    internal enum LumenPopupAdaptiveMode
    {
        ClearCrystal = 0,
        TextFrost = 1,
        SmokedObsidian = 2
    }

    internal readonly record struct LumenPopupProbeResult(
        LumenPopupAdaptiveMode Mode,
        double MeanLuma,
        double AlphaCoverage,
        double EdgeDensity);

    internal static LumenPopupProbeResult EvaluatePopupAdaptiveMode(ReadOnlySpan<byte> bgraPixels, int width, int height, bool isLightUi)
    {
        if (width <= 2 || height <= 2 || bgraPixels.Length < width * height * 4)
        {
            return new LumenPopupProbeResult(LumenPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
        }

        int totalPixels = width * height;
        int validCount = 0;
        int darkCount = 0;
        int brightCount = 0;
        int colorfulCount = 0;
        int edgeHits = 0;
        int sampleCount = 0;
        double lumaSum = 0.0;

        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width * 4;
            int nextRowBase = Math.Min(height - 1, y + 1) * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = rowBase + x * 4;
                byte a = bgraPixels[i + 3];
                sampleCount++;

                if (x + 1 < width && y + 1 < height)
                {
                    int ir = i + 4;
                    int id = nextRowBase + x * 4;
                    double l0 = (0.299 * bgraPixels[i + 2] + 0.587 * bgraPixels[i + 1] + 0.114 * bgraPixels[i]) / 255.0;
                    double lr = (0.299 * bgraPixels[ir + 2] + 0.587 * bgraPixels[ir + 1] + 0.114 * bgraPixels[ir]) / 255.0;
                    double ld = (0.299 * bgraPixels[id + 2] + 0.587 * bgraPixels[id + 1] + 0.114 * bgraPixels[id]) / 255.0;
                    double dAlpha = (Math.Abs(a - bgraPixels[ir + 3]) + Math.Abs(a - bgraPixels[id + 3])) / 255.0;
                    double grad = Math.Abs(l0 - lr) + Math.Abs(l0 - ld) + dAlpha * 0.65;
                    if (grad > 0.085)
                    {
                        edgeHits++;
                    }
                }

                if (a <= 24)
                {
                    continue;
                }

                double invA = a < 255 ? 255.0 / a : 1.0;
                double b = Math.Min(255.0, bgraPixels[i] * invA);
                double g = Math.Min(255.0, bgraPixels[i + 1] * invA);
                double r = Math.Min(255.0, bgraPixels[i + 2] * invA);

                double luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                double chroma = (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) / 255.0;

                validCount++;
                lumaSum += luma;
                if (luma < 0.48) darkCount++;
                if (luma > 0.56) brightCount++;
                if (chroma > 0.12) colorfulCount++;
            }
        }

        double alphaCoverage = (double)validCount / Math.Max(1, totalPixels);
        double edgeDensity = (double)edgeHits / Math.Max(1, sampleCount);
        double meanLuma = validCount > 0 ? lumaSum / validCount : (isLightUi ? 1.0 : 0.0);

        if (isLightUi)
        {
            double darkFrac = validCount > 0 ? (double)darkCount / validCount : 0.0;
            double colorfulFrac = validCount > 0 ? (double)colorfulCount / validCount : 0.0;
            if (validCount > 0 && alphaCoverage >= 0.28 && (darkFrac >= 0.14 || meanLuma < 0.64 || (colorfulFrac >= 0.22 && meanLuma < 0.74)))
            {
                return new LumenPopupProbeResult(LumenPopupAdaptiveMode.SmokedObsidian, meanLuma, alphaCoverage, edgeDensity);
            }
            if (edgeDensity >= 0.045)
            {
                return new LumenPopupProbeResult(LumenPopupAdaptiveMode.TextFrost, meanLuma, alphaCoverage, edgeDensity);
            }
            return new LumenPopupProbeResult(LumenPopupAdaptiveMode.ClearCrystal, meanLuma, alphaCoverage, edgeDensity);
        }

        double brightFrac = validCount > 0 ? (double)brightCount / validCount : 0.0;
        if (validCount > 0 && (brightFrac >= 0.16 || meanLuma > 0.46))
        {
            return new LumenPopupProbeResult(LumenPopupAdaptiveMode.SmokedObsidian, meanLuma, alphaCoverage, edgeDensity);
        }
        if (edgeDensity >= 0.045)
        {
            return new LumenPopupProbeResult(LumenPopupAdaptiveMode.TextFrost, meanLuma, alphaCoverage, edgeDensity);
        }
        return new LumenPopupProbeResult(LumenPopupAdaptiveMode.ClearCrystal, meanLuma, alphaCoverage, edgeDensity);
    }

    internal static bool EvaluateShouldUseSmokedGlass(ReadOnlySpan<byte> bgraPixels, bool isLightUi)
    {
        int validCount = 0;
        int darkCount = 0;
        int brightCount = 0;
        int colorfulCount = 0;
        double lumaSum = 0.0;

        for (int i = 0; i + 3 < bgraPixels.Length; i += 4)
        {
            byte a = bgraPixels[i + 3];
            if (a <= 24)
            {
                continue;
            }

            double invA = a < 255 ? 255.0 / a : 1.0;
            double b = Math.Min(255.0, bgraPixels[i] * invA);
            double g = Math.Min(255.0, bgraPixels[i + 1] * invA);
            double r = Math.Min(255.0, bgraPixels[i + 2] * invA);

            double luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            double chroma = (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) / 255.0;

            validCount++;
            lumaSum += luma;
            if (luma < 0.48) darkCount++;
            if (luma > 0.56) brightCount++;
            if (chroma > 0.12) colorfulCount++;
        }

        if (validCount == 0)
        {
            return false;
        }

        double meanLuma = lumaSum / validCount;
        if (isLightUi)
        {
            double darkFrac = (double)darkCount / validCount;
            double colorfulFrac = (double)colorfulCount / validCount;
            return darkFrac >= 0.14 || meanLuma < 0.64 || (colorfulFrac >= 0.22 && meanLuma < 0.74);
        }

        double brightFrac = (double)brightCount / validCount;
        return brightFrac >= 0.16 || meanLuma > 0.46;
    }

    internal LumenPopupProbeResult ProbePopupBackdropForRect(Rect rectInRoot, bool isLightUi)
    {
        // Pure-zero Clear Lumen never overrides popup tint/blur based on a pixel readback, so
        // skip the synchronous 32x32 GetPixelBytes() stall completely.
        _ = rectInRoot;
        return new LumenPopupProbeResult(LumenPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
    }

    public bool ShouldUseSmokedGlassForRect(Rect rectInRoot, bool isLightUi) =>
        ProbePopupBackdropForRect(rectInRoot, isLightUi).Mode == LumenPopupAdaptiveMode.SmokedObsidian;

    private Rect GetLiveScrollAdjustedRect()
    {
        Rect rect = _capturedRectInRoot;
        if (rect.Width <= 1 || rect.Height <= 1)
        {
            return rect;
        }

        if (_activeScrollViewerRef != null && _activeScrollViewerRef.TryGetTarget(out var sv) && sv.IsLoaded)
        {
            try
            {
                double dx = LumenGeometry.ClampLiveScrollDelta(sv.HorizontalOffset - _capturedScrollOffsetX, MaxLiveScrollShiftDip);
                double dy = LumenGeometry.ClampLiveScrollDelta(sv.VerticalOffset - _capturedScrollOffsetY, MaxLiveScrollShiftDip);
                if (double.IsFinite(dx) && double.IsFinite(dy) && (Math.Abs(dx) > 0.25 || Math.Abs(dy) > 0.25))
                {
                    return new Rect(rect.X - dx, rect.Y - dy, rect.Width, rect.Height);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        return rect;
    }

    public (CanvasBitmap? Snapshot, Rect RectInRoot) AcquireUiSnapshotAndRect()
    {
        if (!IsThemeActive)
        {
            return (null, default);
        }
        if (TryGetActiveSceneSource(out _))
        {
            if (!_sceneCompositor.HasTarget)
            {
                TryRenderActiveScene(force: false);
            }
            if (_sceneCompositor.HasTarget && _sceneCompositor.CurrentTarget != null)
            {
                return (_sceneCompositor.CurrentTarget, _sceneCompositor.RectInRoot);
            }
        }
        if (_rawSnapshot == null || _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1)
        {
            return (null, default);
        }
        Rect liveRect = GetLiveScrollAdjustedRect();
        if (_excludedMaskRectInRoot.HasValue)
        {
            long rawVer = Volatile.Read(ref _rawVersion);
            if (EnsureFrostedUiSnapshotRendered(_rawSnapshot.Device, rawVer, targetBlur: 0.0) && _frostedSnapshot != null)
            {
                return (_frostedSnapshot, liveRect);
            }
        }
        return (_rawSnapshot, liveRect);
    }

    /// <summary>
    /// Returns a GPU-cached pre-blurred snapshot shared across all UI Lumen lenses so only
    /// one GaussianBlur pass runs per UI capture or Blur parameter adjustment.
    /// </summary>
    public (CanvasBitmap? Snapshot, Rect RectInRoot) AcquireFrostedUiSnapshotAndRect(ICanvasResourceCreator? creator = null)
    {
        if (!IsThemeActive)
        {
            return (null, default);
        }
        if (TryGetActiveSceneSource(out _))
        {
            if (!_sceneCompositor.HasTarget)
            {
                TryRenderActiveScene(force: false);
            }
            if (_sceneCompositor.HasTarget && _sceneCompositor.CurrentTarget != null)
            {
                return (_sceneCompositor.CurrentTarget, _sceneCompositor.RectInRoot);
            }
        }
        if (_rawSnapshot == null || _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1)
        {
            return (null, default);
        }

        Rect liveRect = GetLiveScrollAdjustedRect();
        CanvasDevice targetDevice;
        try
        {
            targetDevice = creator?.Device ?? _rawSnapshot.Device;
        }
        catch
        {
            return (null, default);
        }

        long rawVer = Volatile.Read(ref _rawVersion);
        double targetBlur = LumenVideoFrameService.Instance.EffectiveBlurRadius;

        // Skip intermediate CanvasRenderTarget copy & SaturationEffect pass when blur is disabled (~0%) and no hover mask applies.
        if (targetBlur <= 0.25 && !_excludedMaskRectInRoot.HasValue)
        {
            return (_rawSnapshot, liveRect);
        }

        if (_frostedSnapshot != null &&
            _frostedVersion == rawVer &&
            Math.Abs(_frostedBlurRadius - targetBlur) < 0.05 &&
            ReferenceEquals(_frostedSnapshot.Device, targetDevice))
        {
            return (_frostedSnapshot, liveRect);
        }

        return EnsureFrostedUiSnapshotRendered(targetDevice, rawVer, targetBlur)
            ? (_frostedSnapshot!, liveRect)
            : (_rawSnapshot, liveRect);
    }

    private bool EnsureFrostedUiSnapshotRendered(CanvasDevice targetDevice, long rawVer, double targetBlur)
    {
        if (_rawSnapshot == null || _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1 ||
            (targetBlur <= 0.25 && !_excludedMaskRectInRoot.HasValue))
        {
            return false;
        }

        if (_frostedSnapshot != null &&
            _frostedVersion == rawVer &&
            Math.Abs(_frostedBlurRadius - targetBlur) < 0.05 &&
            ReferenceEquals(_frostedSnapshot.Device, targetDevice))
        {
            return true;
        }

        try
        {
            int outW = Math.Max(4, (int)_rawSnapshot.SizeInPixels.Width);
            int outH = Math.Max(4, (int)_rawSnapshot.SizeInPixels.Height);

            if (_frostedSnapshot == null ||
                (int)_frostedSnapshot.SizeInPixels.Width != outW ||
                (int)_frostedSnapshot.SizeInPixels.Height != outH ||
                !ReferenceEquals(_frostedSnapshot.Device, targetDevice))
            {
                LumenVideoFrameService.EnsureD3D11MultithreadProtected(targetDevice);
                try { _frostedSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _frostedSnapshot = new CanvasRenderTarget(
                    targetDevice,
                    outW,
                    outH,
                    96f,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
            }

            double refFactor = LumenVideoFrameService.Instance.ActiveRefractionAmount / 100.0;
            float targetSat = (float)(1.0 + (0.24 * refFactor) + (targetBlur > 0.5 ? 0.08 : 0.0));

            _uiBlurBorder ??= new BorderEffect { ExtendX = CanvasEdgeBehavior.Clamp, ExtendY = CanvasEdgeBehavior.Clamp };
            _uiBlurSaturation ??= new SaturationEffect();
            _uiBlurSaturation.Saturation = targetSat;
            _uiBlurEffect ??= new GaussianBlurEffect
            {
                Optimization = EffectOptimization.Speed,
                BorderMode = EffectBorderMode.Hard
            };

            double texelScale = outW / Math.Max(1.0, _capturedRectInRoot.Width);
            float scaledBlur = targetBlur <= 0.25
                ? 0f
                : (float)Math.Clamp(targetBlur * texelScale, 0.0, LumenVideoFrameService.MaxPhysicalBlurRadius);

            _uiBlurBorder.Source = _rawSnapshot;
            _uiBlurSaturation.Source = _uiBlurBorder;
            _uiBlurEffect.Source = _uiBlurSaturation;
            _uiBlurEffect.BlurAmount = scaledBlur;

            using (var ds = _frostedSnapshot.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                if (targetBlur <= 0.25)
                {
                    ds.DrawImage(_rawSnapshot);
                }
                else
                {
                    ds.DrawImage(scaledBlur > 0.1f ? (ICanvasImage)_uiBlurEffect : _uiBlurSaturation);
                }

                if (_excludedMaskRectInRoot is { } maskRect)
                {
                    double sx = outW / Math.Max(1.0, _capturedRectInRoot.Width);
                    double sy = outH / Math.Max(1.0, _capturedRectInRoot.Height);
                    double mx = (maskRect.X - _capturedRectInRoot.X) * sx;
                    double my = (maskRect.Y - _capturedRectInRoot.Y) * sy;
                    double mw = maskRect.Width * sx;
                    double mh = maskRect.Height * sy;
                    double x0 = Math.Clamp(mx - 2.0, 0.0, outW);
                    double y0 = Math.Clamp(my - 2.0, 0.0, outH);
                    double x1 = Math.Clamp(mx + mw + 2.0, x0, outW);
                    double y1 = Math.Clamp(my + mh + 2.0, y0, outH);
                    if (x1 > x0 + 0.5 && y1 > y0 + 0.5)
                    {
                        var prevBlend = ds.Blend;
                        ds.Blend = CanvasBlend.Copy;
                        ds.FillRectangle(new Rect(x0, y0, x1 - x0, y1 - y0), Colors.Transparent);
                        ds.Blend = prevBlend;
                    }
                }
            }

            _frostedVersion = rawVer;
            _frostedBlurRadius = targetBlur;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (_uiBlurEffect != null) _uiBlurEffect.Source = null;
            if (_uiBlurSaturation != null) _uiBlurSaturation.Source = null;
            if (_uiBlurBorder != null) _uiBlurBorder.Source = null;
        }
    }

    public void ScheduleCapture(FrameworkElement? host = null, int delayMs = 28, string reason = "schedule") =>
        ScheduleCaptureCore(host, delayMs, bypassConsumerGate: false, reason);

    private void ScheduleCaptureCore(FrameworkElement? host, int delayMs, bool bypassConsumerGate, string reason)
    {
        if (!IsThemeActive || HasOpenInPageModal || _isFullscreenTransitioning || _suppressUiCapture ||
            (Helpers.ThemeHelper.IsFullscreenPresentationActive &&
             (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive == true))
        {
            return;
        }

        if (TryGetActiveSceneSource(out _))
        {
            if (TryRenderActiveScene(force: false))
            {
                NotifySnapshotUpdated();
            }
            return;
        }

        if (!bypassConsumerGate && !HasActiveUiConsumers)
        {
            SkippedCaptureNoConsumerCount++;
            return;
        }

        FrameworkElement? targetHost = ResolveHost(host);
        if (targetHost == null)
        {
            return;
        }

        RecordCaptureReason(reason);
        _hostRef = new WeakReference<FrameworkElement>(targetHost);
        _dispatcherQueue ??= targetHost.DispatcherQueue;

        if (_isCapturing)
        {
            _dirty = true;
            return;
        }

        long now = Environment.TickCount64;
        long elapsed = now - _lastCaptureTicks;

        if (delayMs <= 0 && elapsed >= MinCaptureIntervalMs)
        {
            _paceTimer?.Stop();
            TriggerCaptureOnDispatcher(reason);
            return;
        }

        // Leading-edge cadence: capture immediately on first request after an idle gap,
        // or pace smoothly without resetting an already-running frame timer.
        if (elapsed >= MinCaptureIntervalMs && (_paceTimer == null || !_paceTimer.IsRunning))
        {
            int leadMs = Math.Clamp(delayMs, 0, 16);
            if (leadMs == 0)
            {
                TriggerCaptureOnDispatcher(reason);
                return;
            }
            StartPaceTimer(leadMs);
            return;
        }

        _dirty = true;
        if (_paceTimer == null || !_paceTimer.IsRunning)
        {
            long remaining = Math.Max(1L, MinCaptureIntervalMs - Math.Max(0L, elapsed));
            int waitMs = Math.Clamp((int)remaining, 1, 36);
            StartPaceTimer(waitMs);
        }
    }

    public void EnsureFreshCapture(FrameworkElement? host = null, long maxAgeMs = 120, string reason = "ensureFresh")
    {
        if (!IsThemeActive || _isInteractionActive || _isFullscreenTransitioning || _suppressUiCapture)
        {
            return;
        }

        if (TryGetActiveSceneSource(out _))
        {
            if (TryRenderActiveScene(force: false))
            {
                NotifySnapshotUpdated();
            }
            return;
        }

        long age = Environment.TickCount64 - _lastCaptureTicks;
        if (_rawSnapshot == null || age >= maxAgeMs)
        {
            ScheduleCaptureCore(host, delayMs: 0, bypassConsumerGate: true, reason);
        }
    }

    /// <summary>
    /// Tracks live ScrollViewer offset changes at 60Hz+ while keeping periodic live RTB captures (~45ms)
    /// active during drags so glass surfaces always reflect scrolling content at that exact moment.
    /// </summary>
    public void NotifyInteractionMoving(FrameworkElement? host = null)
    {
        if (!IsThemeActive)
        {
            return;
        }

        if (host is ScrollViewer sv && (sv.VerticalScrollMode != ScrollMode.Disabled || sv.HorizontalScrollMode != ScrollMode.Disabled))
        {
            _activeScrollViewerRef = new WeakReference<ScrollViewer>(sv);
            _dispatcherQueue ??= sv.DispatcherQueue;
        }
        else if (host != null)
        {
            _hostRef = new WeakReference<FrameworkElement>(host);
            _dispatcherQueue ??= host.DispatcherQueue;
        }

        bool wasActive = _isInteractionActive;
        _isInteractionActive = true;
        EnsureRenderingHook(attach: true);
        long now = Environment.TickCount64;
        bool scrollOffsetMoved = true;
        if (_activeScrollViewerRef != null && _activeScrollViewerRef.TryGetTarget(out var activeSv) && activeSv.IsLoaded)
        {
            double curX = activeSv.HorizontalOffset;
            double curY = activeSv.VerticalOffset;
            scrollOffsetMoved = double.IsNaN(_lastNotifiedScrollOffsetX) ||
                                Math.Abs(curX - _lastNotifiedScrollOffsetX) >= 0.25 ||
                                Math.Abs(curY - _lastNotifiedScrollOffsetY) >= 0.25;
            if (scrollOffsetMoved && (!wasActive || now - _lastLiveScrollNotifyTicks >= LiveScrollNotifyIntervalMs))
            {
                _lastNotifiedScrollOffsetX = curX;
                _lastNotifiedScrollOffsetY = curY;
            }
        }
        // When a page supplies a direct Win2D scene source, render it synchronously on the GPU
        // (< 1 ms) and skip RenderTargetBitmap completely.
        if (TryGetActiveSceneSource(out _))
        {
            bool rendered = TryRenderActiveScene(force: false);
            if (!wasActive || rendered || (scrollOffsetMoved && now - _lastLiveScrollNotifyTicks >= LiveScrollNotifyIntervalMs))
            {
                _lastLiveScrollNotifyTicks = now;
                NotifySnapshotUpdated();
            }
        }
        else
        {
            if (!wasActive || (scrollOffsetMoved && now - _lastLiveScrollNotifyTicks >= LiveScrollNotifyIntervalMs))
            {
                _lastLiveScrollNotifyTicks = now;
                NotifySnapshotUpdated();
            }
            if (!_isCapturing && (!wasActive || now - _lastCaptureTicks >= MinScrollCaptureIntervalMs))
            {
                ScheduleCapture(ResolveHost(null), delayMs: 0, reason: "scrollMove");
            }
            else if (_isCapturing)
            {
                _dirty = true;
            }
        }

        ArmInteractionSettleTimer(InteractionSettleDelayMs);
    }

    /// <summary>
    /// Drives frame-accurate Win2D scene updates during NavigationView pane collapse/expand
    /// (and reflow transitions) so the TransportBar refraction tracks moving cards smoothly
    /// at display refresh rate with zero stale horizontal ghosting.
    /// </summary>
    public void NotifyLayoutTransition(int durationMs = 380)
    {
        if (!IsThemeActive)
        {
            return;
        }

        int clampedMs = Math.Clamp(durationMs, 100, 1000);
        long now = Environment.TickCount64;
        long targetEnd = now + clampedMs;
        if (targetEnd > Volatile.Read(ref _layoutTransitionUntilTicks))
        {
            Volatile.Write(ref _layoutTransitionUntilTicks, targetEnd);
        }

        _isInteractionActive = true;
        EnsureRenderingHook(attach: true);

        if (TryGetActiveSceneSource(out var source) && source != null)
        {
            source.MarkLayoutDirty();
            if (TryRenderActiveScene(force: true))
            {
                _lastLiveScrollNotifyTicks = now;
                NotifySnapshotUpdated();
            }
        }
        else if (!_isCapturing && now - _lastCaptureTicks >= MinScrollCaptureIntervalMs)
        {
            ScheduleCapture(ResolveHost(null), delayMs: 0, reason: "paneTransition");
        }

        ArmInteractionSettleTimer(clampedMs + 32);
    }

    private void ArmInteractionSettleTimer(int delayMs)
    {
        var dq = _dispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            return;
        }

        if (_interactionSettleTimer == null)
        {
            _interactionSettleTimer = dq.CreateTimer();
            _interactionSettleTimer.IsRepeating = false;
            _interactionSettleTimer.Tick += (_, _) =>
            {
                long remaining = Volatile.Read(ref _layoutTransitionUntilTicks) - Environment.TickCount64;
                if (remaining > 0)
                {
                    _interactionSettleTimer!.Interval = TimeSpan.FromMilliseconds(Math.Max(16, remaining + 16));
                    _interactionSettleTimer.Start();
                    return;
                }

                _isInteractionActive = false;
                Volatile.Write(ref _layoutTransitionUntilTicks, 0);
                EnsureRenderingHook(attach: false);
                if (!IsThemeActive)
                {
                    return;
                }

                if (TryGetActiveSceneSource(out var src) && src != null)
                {
                    src.MarkLayoutDirty();
                    if (TryRenderActiveScene(force: true))
                    {
                        NotifySnapshotUpdated();
                    }
                }
                else
                {
                    ScheduleCapture(ResolveHost(null), delayMs: 0);
                }
            };
        }

        _interactionSettleTimer.Stop();
        _interactionSettleTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(16, delayMs));
        _interactionSettleTimer.Start();
    }

    public void NotifyScrollSettled(FrameworkElement? host = null)
    {
        if (!IsThemeActive)
        {
            return;
        }

        if (host is ScrollViewer sv && (sv.VerticalScrollMode != ScrollMode.Disabled || sv.HorizontalScrollMode != ScrollMode.Disabled))
        {
            _activeScrollViewerRef = new WeakReference<ScrollViewer>(sv);
        }
        try { _interactionSettleTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _isInteractionActive = false;
        EnsureRenderingHook(attach: false);
        ScheduleCapture(host is ScrollViewer ? ResolveHost(null) : (host ?? ResolveHost(null)), delayMs: 0);
    }

    private void EnsureRenderingHook(bool attach)
    {
        if (attach)
        {
            if (!_isRenderingHooked)
            {
                try
                {
                    CompositionTarget.Rendering += OnCompositionRendering;
                    _isRenderingHooked = true;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
        }
        else if (_isRenderingHooked)
        {
            try
            {
                CompositionTarget.Rendering -= OnCompositionRendering;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _isRenderingHooked = false;
        }
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (!IsThemeActive || !_isInteractionActive)
        {
            EnsureRenderingHook(attach: false);
            return;
        }

        if (TryGetActiveSceneSource(out var activeSource) && activeSource != null)
        {
            if (Environment.TickCount64 <= Volatile.Read(ref _layoutTransitionUntilTicks))
            {
                activeSource.MarkLayoutDirty();
            }
            if (TryRenderActiveScene(force: false))
            {
                _lastLiveScrollNotifyTicks = Environment.TickCount64;
                NotifySnapshotUpdated();
            }
            return;
        }

        bool needsCapture = _rawSnapshot == null || _dirty;
        if (_activeScrollViewerRef != null && _activeScrollViewerRef.TryGetTarget(out var activeSv) && activeSv.IsLoaded)
        {
            double curX = activeSv.HorizontalOffset;
            double curY = activeSv.VerticalOffset;
            bool movedSinceNotify = double.IsNaN(_lastNotifiedScrollOffsetX) ||
                                    Math.Abs(curX - _lastNotifiedScrollOffsetX) >= 0.25 ||
                                    Math.Abs(curY - _lastNotifiedScrollOffsetY) >= 0.25;
            if (movedSinceNotify)
            {
                _lastNotifiedScrollOffsetX = curX;
                _lastNotifiedScrollOffsetY = curY;
                _lastLiveScrollNotifyTicks = Environment.TickCount64;
                NotifySnapshotUpdated();
            }

            if (Math.Abs(curX - _capturedScrollOffsetX) >= 0.5 ||
                Math.Abs(curY - _capturedScrollOffsetY) >= 0.5)
            {
                needsCapture = true;
            }
        }

        if (needsCapture && !_isCapturing)
        {
            _dirty = false;
            TriggerCaptureOnDispatcher("vsyncRender");
        }
    }

    public void NotifyEnvironmentChanged(bool recapture = false)
    {
        if (!IsThemeActive)
        {
            return;
        }

        if (recapture)
        {
            ScheduleCapture(null, delayMs: 16);
        }

        try
        {
            EnvironmentChanged?.Invoke();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public void ClearSnapshot()
    {
        Interlocked.Increment(ref _captureEpoch);
        _isInteractionActive = false;
        EnsureRenderingHook(attach: false);
        try { _interactionSettleTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _paceTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _uiBlurEffect?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _uiBlurSaturation?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _uiBlurBorder?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _uiBlurEffect = null;
        _uiBlurSaturation = null;
        _uiBlurBorder = null;
        _rtb = null;
        try { _rawSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { _frostedSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (_anchoredPanelRef != null && _anchoredPanelRef.TryGetTarget(out var prevAnchor) &&
            ReferenceEquals(prevAnchor.Background, s_rtbBoundsAnchorBrush))
        {
            prevAnchor.Background = null;
        }
        _anchoredPanelRef = null;
        _sceneSourceRef = null;
        _sceneCompositor.ResetTarget();
        if (!_isCapturing)
        {
            _perfReasons.Clear();
        }
        _rawSnapshot = null;
        _frostedSnapshot = null;
        _rawVersion = 0;
        _frostedVersion = -1;
        _frostedBlurRadius = -1.0;
        _capturedRectInRoot = default;
        _excludedMaskRectInRoot = null;
        _activeScrollViewerRef = null;
        _capturedScrollOffsetX = 0;
        _capturedScrollOffsetY = 0;
        _lastNotifiedScrollOffsetX = double.NaN;
        _lastNotifiedScrollOffsetY = double.NaN;
        _ewmaCaptureMs = 0.0;
        _lastCaptureTicks = 0;
        _dirty = false;
        Interlocked.Exchange(ref _inPageModalDepth, 0);
        NotifySnapshotUpdated();
    }

    private void OnParametersChanged(LumenParameterChangeKind changedKinds)
    {
        if ((changedKinds & (LumenParameterChangeKind.Blur | LumenParameterChangeKind.Refraction | LumenParameterChangeKind.SystemPolicy)) != 0)
        {
            _frostedVersion = -1;
        }
        NotifySnapshotUpdated();
    }

    private void StartPaceTimer(int intervalMs)
    {
        var dq = _dispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            TriggerCaptureOnDispatcher("paceImmediate");
            return;
        }

        if (_paceTimer == null)
        {
            _paceTimer = dq.CreateTimer();
            _paceTimer.IsRepeating = false;
            _paceTimer.Tick += (_, _) =>
            {
                _dirty = false;
                TriggerCaptureOnDispatcher("paceTimer");
            };
        }

        _paceTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, intervalMs));
        _paceTimer.Start();
    }

    private void TriggerCaptureOnDispatcher(string reason = "direct")
    {
        FrameworkElement? host = ResolveHost(null);
        if (host == null || !IsThemeActive || _isCapturing || _isFullscreenTransitioning || IsUiCaptureSuppressed)
        {
            return;
        }

        RecordCaptureReason(reason);
        _ = CaptureHostAsync(host);
    }

    private async Task CaptureHostAsync(FrameworkElement host)
    {
        if (_isCapturing || !IsThemeActive || HasOpenInPageModal || _isFullscreenTransitioning || IsUiCaptureSuppressed || !host.IsLoaded ||
            (Helpers.ThemeHelper.IsFullscreenPresentationActive &&
             (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive == true))
        {
            return;
        }

        double actualW = host.ActualWidth;
        double actualH = host.ActualHeight;
        if (actualW < 4 || actualH < 4 || host.XamlRoot is { IsHostVisible: false })
        {
            return;
        }

        _isCapturing = true;
        long captureEpoch = Interlocked.Read(ref _captureEpoch);
        try
        {
            long captureStartTicks = Environment.TickCount64;
            _lastCaptureTicks = captureStartTicks;
            ScrollViewer? capturedSv = null;
            double capScrollX = 0.0;
            double capScrollY = 0.0;
            if (_activeScrollViewerRef != null && _activeScrollViewerRef.TryGetTarget(out var activeSv) && activeSv.IsLoaded)
            {
                capturedSv = activeSv;
                try
                {
                    capScrollX = activeSv.HorizontalOffset;
                    capScrollY = activeSv.VerticalOffset;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            Point originInRoot = host.TransformToVisual(null).TransformPoint(new Point(0, 0));
            Rect capturedRect = new(originInRoot.X, originInRoot.Y, actualW, actualH);

            double scale = LumenGeometry.ComputeScrollCaptureScale(_isInteractionActive, CaptureScaleFactor);
            if (actualW * scale > MaxCaptureWidth)
            {
                scale = MaxCaptureWidth / actualW;
            }

            int targetW = Math.Max(4, (int)Math.Round(actualW * scale));
            int targetH = Math.Max(4, (int)Math.Round(actualH * scale));

            _rtb ??= new RenderTargetBitmap();
            if (host is Panel anchorPanel)
            {
                s_rtbBoundsAnchorBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(1, 0, 0, 0));
                if (anchorPanel.Background == null)
                {
                    // Set once and clear in ClearSnapshot() to avoid double Background invalidations per RTB frame.
                    anchorPanel.Background = s_rtbBoundsAnchorBrush;
                    _anchoredPanelRef = new WeakReference<Panel>(anchorPanel);
                }
            }
            long renderStartTicks = Environment.TickCount64;
            await _rtb.RenderAsync(host, targetW, targetH);
            long renderDoneTicks = Environment.TickCount64;

            // Sample scroll offset AFTER RenderAsync completes so _capturedScrollOffset matches the
            // rasterized compositor frame rather than lagging behind by one frame of scroll travel.
            if (capturedSv != null && capturedSv.IsLoaded)
            {
                try
                {
                    capScrollX = capturedSv.HorizontalOffset;
                    capScrollY = capturedSv.VerticalOffset;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (captureEpoch != Interlocked.Read(ref _captureEpoch) || !IsThemeActive)
            {
                return;
            }

            int pw = _rtb.PixelWidth;
            int ph = _rtb.PixelHeight;
            if (pw <= 1 || ph <= 1)
            {
                return;
            }

            long uploadStartTicks = Environment.TickCount64;
            IBuffer pixels = await _rtb.GetPixelsAsync();
            if (captureEpoch != Interlocked.Read(ref _captureEpoch) || !IsThemeActive || pixels == null || pixels.Length == 0)
            {
                return;
            }

            uint expectedBytes = (uint)(pw * ph * 4);
            var device = LumenGraphicsDeviceProvider.GetDevice();
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);
            bool reused = false;

            if (_rawSnapshot != null &&
                _rawSnapshot.SizeInPixels.Width == (uint)pw &&
                _rawSnapshot.SizeInPixels.Height == (uint)ph &&
                ReferenceEquals(_rawSnapshot.Device, device) &&
                pixels.Length == expectedBytes)
            {
                try
                {
                    _rawSnapshot.SetPixelBytes(pixels);
                    reused = true;
                }
                catch
                {
                    reused = false;
                }
            }

            if (!reused)
            {
                try { _rawSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                if (!_isCapturing)
                {
                    _perfReasons.Clear();
                }
                _rawSnapshot = null;

                if (pixels.Length == expectedBytes)
                {
                    _rawSnapshot = CanvasBitmap.CreateFromBytes(
                        device,
                        pixels,
                        pw,
                        ph,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized);
                }
                else
                {
                    byte[] rented = ArrayPool<byte>.Shared.Rent((int)expectedBytes);
                    try
                    {
                        int copyLen = Math.Min((int)pixels.Length, (int)expectedBytes);
                        await Task.Run(() =>
                        {
                            pixels.CopyTo(0, rented, 0, copyLen);
                            if (copyLen < (int)expectedBytes)
                            {
                                Array.Clear(rented, copyLen, (int)expectedBytes - copyLen);
                            }
                        });

                        if (captureEpoch != Interlocked.Read(ref _captureEpoch) || !IsThemeActive)
                        {
                            return;
                        }

                        IBuffer exactView = rented.AsBuffer(0, (int)expectedBytes);
                        if (_rawSnapshot != null &&
                            _rawSnapshot.SizeInPixels.Width == (uint)pw &&
                            _rawSnapshot.SizeInPixels.Height == (uint)ph &&
                            ReferenceEquals(_rawSnapshot.Device, device))
                        {
                            _rawSnapshot.SetPixelBytes(exactView);
                        }
                        else
                        {
                            try { _rawSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            _rawSnapshot = CanvasBitmap.CreateFromBytes(
                                device,
                                exactView,
                                pw,
                                ph,
                                DirectXPixelFormat.B8G8R8A8UIntNormalized);
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rented);
                    }
                }
            }

            _capturedScrollOffsetX = capScrollX;
            _capturedScrollOffsetY = capScrollY;
            _capturedRectInRoot = capturedRect;
            long newRawVer = Interlocked.Increment(ref _rawVersion);
            _frostedVersion = -1;
            double blurRadius = LumenVideoFrameService.Instance.EffectiveBlurRadius;
            if ((blurRadius > 0.25 || _excludedMaskRectInRoot.HasValue) && HasActiveUiConsumers)
            {
                // Pre-render the shared frosted snapshot off the first lens OnCanvasDraw critical frame.
                EnsureFrostedUiSnapshotRendered(device, newRawVer, blurRadius);
            }
            long captureDoneTicks = Environment.TickCount64;
            long totalMs = Math.Max(0L, captureDoneTicks - captureStartTicks);
            long renderMs = Math.Max(0L, renderDoneTicks - renderStartTicks);
            long uploadMs = Math.Max(0L, captureDoneTicks - uploadStartTicks);
            _ewmaCaptureMs = _ewmaCaptureMs <= 0.0
                ? totalMs
                : (_ewmaCaptureMs * 0.70) + (totalMs * 0.30);
            _perfCaptureCount++;
            _perfCaptureTotalMs += totalMs;
            _perfRenderTotalMs += renderMs;
            _perfUploadTotalMs += uploadMs;
            if (_perfLastLogTicks == 0)
            {
                _perfLastLogTicks = captureDoneTicks;
            }
            else if (captureDoneTicks - _perfLastLogTicks >= 5000 && _perfCaptureCount > 0)
            {
                double avgMs = (double)_perfCaptureTotalMs / _perfCaptureCount;
                double avgRenderMs = (double)_perfRenderTotalMs / _perfCaptureCount;
                double avgUploadMs = (double)_perfUploadTotalMs / _perfCaptureCount;
                string reasonsSummary = _perfReasons.Count > 0
                    ? string.Join(",", System.Linq.Enumerable.Select(_perfReasons, kv => $"{kv.Key}:{kv.Value}"))
                    : "none";
                Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[LumenPerf.UiBackdrop] captures={_perfCaptureCount} avgMs={avgMs:F1} renderMs={avgRenderMs:F1} uploadMs={avgUploadMs:F1} lastSize={pw}x{ph} scale={scale:F2} reasons={reasonsSummary}");
                _perfCaptureCount = 0;
                _perfCaptureTotalMs = 0;
                _perfRenderTotalMs = 0;
                _perfUploadTotalMs = 0;
                if (!_isCapturing)
                {
                    _perfReasons.Clear();
                }
                _perfLastLogTicks = captureDoneTicks;
            }
            NotifySnapshotUpdated();
        }
        catch
        {
            _rtb = null;
        }
        finally
        {
            _isCapturing = false;
            if (_dirty && IsThemeActive)
            {
                _dirty = false;
                ScheduleCapture(ResolveHost(null), delayMs: _isInteractionActive ? 0 : 16);
            }
        }
    }

    private void NotifySnapshotUpdated()
    {
        try
        {
            SnapshotUpdated?.Invoke();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
