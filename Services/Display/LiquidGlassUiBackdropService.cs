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
/// pooled, GPU-preblurred Glassy snapshot using leading-edge frame pacing so Liquid Glass
/// optical refraction stays responsive during continuous scrolling, resizing, and window drags.
/// </summary>
public sealed class LiquidGlassUiBackdropService
{
    public static LiquidGlassUiBackdropService Instance { get; } = new();

    private const double CaptureScaleFactor = 0.55;
    private const double MaxCaptureWidth = 960.0;
    private const long MinCaptureIntervalMs = 20;
    private const long LiveScrollCaptureIntervalMs = 45;
    private static SolidColorBrush? s_rtbBoundsAnchorBrush;

    private RenderTargetBitmap? _rtb;
    private CanvasBitmap? _rawSnapshot;
    private CanvasRenderTarget? _frostedSnapshot;
    private CanvasRenderTarget? _lumaProbeTarget;
    private long _rawVersion;
    private long _frostedVersion = -1;
    private double _frostedBlurRadius = -1.0;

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
    public bool HasUiSnapshot => _rawSnapshot != null && _capturedRectInRoot.Width > 1 && _capturedRectInRoot.Height > 1;
    internal bool HasActiveMaskRect => _excludedMaskRectInRoot.HasValue;
    internal long SkippedCaptureNoConsumerCount { get; private set; }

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

    private LiquidGlassUiBackdropService()
    {
        LiquidGlassVideoFrameService.Instance.ParametersChangedDetailed += OnParametersChanged;
    }

    public bool IsThemeActive =>
        App.Services != null &&
        AppServices.Settings?.Current?.BackdropType == AppThemeBackdrop.LiquidGlass;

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
                mainWindow.LiquidGlassCaptureHost is FrameworkElement captureHost &&
                (ReferenceEquals(requestedHost, mainWindow.RootNavigationView) ||
                 ReferenceEquals(requestedHost, mainWindow.ContentFrameHost)))
            {
                return captureHost;
            }
            return requestedHost;
        }

        if (mainWindow?.LiquidGlassCaptureHost is FrameworkElement activeHost && activeHost.IsLoaded)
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
        return mainWindow?.LiquidGlassCaptureHost ?? mainWindow?.RootNavigationView;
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
        NotifySnapshotUpdated();
    }

    internal enum GlassyPopupAdaptiveMode
    {
        ClearCrystal = 0,
        TextFrost = 1,
        SmokedObsidian = 2
    }

    internal readonly record struct GlassyPopupProbeResult(
        GlassyPopupAdaptiveMode Mode,
        double MeanLuma,
        double AlphaCoverage,
        double EdgeDensity);

    internal static GlassyPopupProbeResult EvaluatePopupAdaptiveMode(ReadOnlySpan<byte> bgraPixels, int width, int height, bool isLightUi)
    {
        if (width <= 2 || height <= 2 || bgraPixels.Length < width * height * 4)
        {
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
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
                return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.SmokedObsidian, meanLuma, alphaCoverage, edgeDensity);
            }
            if (edgeDensity >= 0.045)
            {
                return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.TextFrost, meanLuma, alphaCoverage, edgeDensity);
            }
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, meanLuma, alphaCoverage, edgeDensity);
        }

        double brightFrac = validCount > 0 ? (double)brightCount / validCount : 0.0;
        if (validCount > 0 && (brightFrac >= 0.16 || meanLuma > 0.46))
        {
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.SmokedObsidian, meanLuma, alphaCoverage, edgeDensity);
        }
        if (edgeDensity >= 0.045)
        {
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.TextFrost, meanLuma, alphaCoverage, edgeDensity);
        }
        return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, meanLuma, alphaCoverage, edgeDensity);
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

    internal GlassyPopupProbeResult ProbePopupBackdropForRect(Rect rectInRoot, bool isLightUi)
    {
        if (!IsThemeActive || _rawSnapshot == null ||
            _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1 ||
            rectInRoot.Width <= 1 || rectInRoot.Height <= 1)
        {
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
        }

        try
        {
            Rect liveRect = GetLiveScrollAdjustedRect();
            double interLeft = Math.Max(rectInRoot.Left, liveRect.Left);
            double interTop = Math.Max(rectInRoot.Top, liveRect.Top);
            double interRight = Math.Min(rectInRoot.Right, liveRect.Right);
            double interBottom = Math.Min(rectInRoot.Bottom, liveRect.Bottom);
            if (interRight <= interLeft + 2.0 || interBottom <= interTop + 2.0)
            {
                return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
            }

            double texW = _rawSnapshot.SizeInPixels.Width;
            double texH = _rawSnapshot.SizeInPixels.Height;
            double sx = texW / Math.Max(1.0, liveRect.Width);
            double sy = texH / Math.Max(1.0, liveRect.Height);

            double rx0 = Math.Clamp((interLeft - liveRect.X) * sx, 0.0, texW - 1.0);
            double ry0 = Math.Clamp((interTop - liveRect.Y) * sy, 0.0, texH - 1.0);
            double rx1 = Math.Clamp((interRight - liveRect.X) * sx, rx0 + 1.0, texW);
            double ry1 = Math.Clamp((interBottom - liveRect.Y) * sy, ry0 + 1.0, texH);
            if (rx1 <= rx0 + 1.0 || ry1 <= ry0 + 1.0)
            {
                return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
            }

            const int probeSize = 32;
            CanvasDevice device = _rawSnapshot.Device;
            LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(device);
            if (_lumaProbeTarget == null ||
                _lumaProbeTarget.SizeInPixels.Width != probeSize ||
                !ReferenceEquals(_lumaProbeTarget.Device, device))
            {
                try { _lumaProbeTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _lumaProbeTarget = new CanvasRenderTarget(
                    device,
                    probeSize,
                    probeSize,
                    96f,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
            }

            using (var ds = _lumaProbeTarget.CreateDrawingSession())
            {
                ds.Clear(Colors.Transparent);
                ds.DrawImage(
                    _rawSnapshot,
                    new Rect(0, 0, probeSize, probeSize),
                    new Rect(rx0, ry0, rx1 - rx0, ry1 - ry0),
                    1.0f,
                    CanvasImageInterpolation.Linear);
            }

            byte[] pixels = _lumaProbeTarget.GetPixelBytes();
            return EvaluatePopupAdaptiveMode(pixels, probeSize, probeSize, isLightUi);
        }
        catch
        {
            return new GlassyPopupProbeResult(GlassyPopupAdaptiveMode.ClearCrystal, isLightUi ? 1.0 : 0.0, 0.0, 0.0);
        }
    }

    public bool ShouldUseSmokedGlassForRect(Rect rectInRoot, bool isLightUi) =>
        ProbePopupBackdropForRect(rectInRoot, isLightUi).Mode == GlassyPopupAdaptiveMode.SmokedObsidian;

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
                double dx = sv.HorizontalOffset - _capturedScrollOffsetX;
                double dy = sv.VerticalOffset - _capturedScrollOffsetY;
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
        if (!IsThemeActive || _rawSnapshot == null || _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1)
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
    /// Returns a GPU-cached pre-blurred snapshot shared across all UI Liquid Glass lenses so only
    /// one GaussianBlur pass runs per UI capture or Blur parameter adjustment.
    /// </summary>
    public (CanvasBitmap? Snapshot, Rect RectInRoot) AcquireFrostedUiSnapshotAndRect(ICanvasResourceCreator? creator = null)
    {
        if (!IsThemeActive || _rawSnapshot == null || _capturedRectInRoot.Width <= 1 || _capturedRectInRoot.Height <= 1)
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
        double targetBlur = LiquidGlassVideoFrameService.Instance.EffectiveBlurRadius;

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
                LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(targetDevice);
                try { _frostedSnapshot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _frostedSnapshot = new CanvasRenderTarget(
                    targetDevice,
                    outW,
                    outH,
                    96f,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
            }

            double refFactor = LiquidGlassVideoFrameService.Instance.ActiveRefractionAmount / 100.0;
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
                : (float)Math.Clamp(targetBlur * texelScale, 0.0, LiquidGlassVideoFrameService.MaxPhysicalBlurRadius);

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

    public void ScheduleCapture(FrameworkElement? host = null, int delayMs = 28) =>
        ScheduleCaptureCore(host, delayMs, bypassConsumerGate: false);

    private void ScheduleCaptureCore(FrameworkElement? host, int delayMs, bool bypassConsumerGate)
    {
        if (!IsThemeActive || HasOpenInPageModal)
        {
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
            TriggerCaptureOnDispatcher();
            return;
        }

        // Leading-edge cadence: capture immediately on first request after an idle gap,
        // or pace smoothly without resetting an already-running frame timer.
        if (elapsed >= MinCaptureIntervalMs && (_paceTimer == null || !_paceTimer.IsRunning))
        {
            int leadMs = Math.Clamp(delayMs, 0, 16);
            if (leadMs == 0)
            {
                TriggerCaptureOnDispatcher();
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

    public void EnsureFreshCapture(FrameworkElement? host = null, long maxAgeMs = 120)
    {
        if (!IsThemeActive || _isInteractionActive)
        {
            return;
        }

        long age = Environment.TickCount64 - _lastCaptureTicks;
        if (_rawSnapshot == null || age >= maxAgeMs)
        {
            ScheduleCaptureCore(host, delayMs: 0, bypassConsumerGate: true);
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
        long now = Environment.TickCount64;
        if (!wasActive || now - _lastLiveScrollNotifyTicks >= 12)
        {
            _lastLiveScrollNotifyTicks = now;
            NotifySnapshotUpdated();
        }

        long elapsed = now - _lastCaptureTicks;
        if (HasActiveUiConsumers && !_isCapturing &&
            (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)?.IsVideoPlaybackActive != true)
        {
            if (elapsed >= LiveScrollCaptureIntervalMs)
            {
                _paceTimer?.Stop();
                ScheduleCaptureCore(null, delayMs: 0, bypassConsumerGate: false);
            }
            else if (_paceTimer == null || !_paceTimer.IsRunning)
            {
                int waitMs = Math.Clamp((int)(LiveScrollCaptureIntervalMs - Math.Max(0, elapsed)), 16, (int)LiveScrollCaptureIntervalMs);
                StartPaceTimer(waitMs);
            }
        }

        var dq = _dispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            return;
        }

        if (_interactionSettleTimer == null)
        {
            _interactionSettleTimer = dq.CreateTimer();
            _interactionSettleTimer.IsRepeating = false;
            _interactionSettleTimer.Interval = TimeSpan.FromMilliseconds(55);
            _interactionSettleTimer.Tick += (_, _) =>
            {
                _isInteractionActive = false;
                if (IsThemeActive)
                {
                    ScheduleCapture(ResolveHost(null), delayMs: 0);
                }
            };
        }

        _interactionSettleTimer.Stop();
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
        ScheduleCapture(host is ScrollViewer ? ResolveHost(null) : (host ?? ResolveHost(null)), delayMs: 0);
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
        try { _lumaProbeTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _rawSnapshot = null;
        _frostedSnapshot = null;
        _lumaProbeTarget = null;
        _rawVersion = 0;
        _frostedVersion = -1;
        _frostedBlurRadius = -1.0;
        _capturedRectInRoot = default;
        _excludedMaskRectInRoot = null;
        _activeScrollViewerRef = null;
        _capturedScrollOffsetX = 0;
        _capturedScrollOffsetY = 0;
        _lastCaptureTicks = 0;
        _dirty = false;
        Interlocked.Exchange(ref _inPageModalDepth, 0);
        NotifySnapshotUpdated();
    }

    private void OnParametersChanged(LiquidGlassParameterChangeKind changedKinds)
    {
        if ((changedKinds & (LiquidGlassParameterChangeKind.Blur | LiquidGlassParameterChangeKind.Refraction | LiquidGlassParameterChangeKind.SystemPolicy)) != 0)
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
            TriggerCaptureOnDispatcher();
            return;
        }

        if (_paceTimer == null)
        {
            _paceTimer = dq.CreateTimer();
            _paceTimer.IsRepeating = false;
            _paceTimer.Tick += (_, _) =>
            {
                _dirty = false;
                TriggerCaptureOnDispatcher();
            };
        }

        _paceTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, intervalMs));
        _paceTimer.Start();
    }

    private void TriggerCaptureOnDispatcher()
    {
        FrameworkElement? host = ResolveHost(null);
        if (host == null || !IsThemeActive || _isCapturing)
        {
            return;
        }

        _ = CaptureHostAsync(host);
    }

    private async Task CaptureHostAsync(FrameworkElement host)
    {
        if (_isCapturing || !IsThemeActive || HasOpenInPageModal || !host.IsLoaded)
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
            _lastCaptureTicks = Environment.TickCount64;
            double capScrollX = 0.0;
            double capScrollY = 0.0;
            if (_activeScrollViewerRef != null && _activeScrollViewerRef.TryGetTarget(out var activeSv) && activeSv.IsLoaded)
            {
                try
                {
                    capScrollX = activeSv.HorizontalOffset;
                    capScrollY = activeSv.VerticalOffset;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            Point originInRoot = host.TransformToVisual(null).TransformPoint(new Point(0, 0));
            Rect capturedRect = new(originInRoot.X, originInRoot.Y, actualW, actualH);

            double scale = CaptureScaleFactor;
            if (actualW * scale > MaxCaptureWidth)
            {
                scale = MaxCaptureWidth / actualW;
            }

            int targetW = Math.Max(4, (int)Math.Round(actualW * scale));
            int targetH = Math.Max(4, (int)Math.Round(actualH * scale));

            _rtb ??= new RenderTargetBitmap();
            Panel? anchorPanel = host as Panel;
            Brush? savedAnchorBg = null;
            bool injectedAnchorBg = false;
            if (anchorPanel != null && anchorPanel.Background == null)
            {
                savedAnchorBg = anchorPanel.Background;
                s_rtbBoundsAnchorBrush ??= new SolidColorBrush(Windows.UI.Color.FromArgb(1, 0, 0, 0));
                anchorPanel.Background = s_rtbBoundsAnchorBrush;
                injectedAnchorBg = true;
            }
            try
            {
                await _rtb.RenderAsync(host, targetW, targetH);
            }
            finally
            {
                if (injectedAnchorBg && anchorPanel != null)
                {
                    anchorPanel.Background = savedAnchorBg;
                }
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

            IBuffer pixels = await _rtb.GetPixelsAsync();
            if (captureEpoch != Interlocked.Read(ref _captureEpoch) || !IsThemeActive || pixels == null || pixels.Length == 0)
            {
                return;
            }

            uint expectedBytes = (uint)(pw * ph * 4);
            var device = CanvasDevice.GetSharedDevice();
            LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(device);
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
            double blurRadius = LiquidGlassVideoFrameService.Instance.EffectiveBlurRadius;
            if ((blurRadius > 0.25 || _excludedMaskRectInRoot.HasValue) && HasActiveUiConsumers)
            {
                // Pre-render the shared frosted snapshot off the first lens OnCanvasDraw critical frame.
                EnsureFrostedUiSnapshotRendered(device, newRawVer, blurRadius);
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
                ScheduleCapture(ResolveHost(null), delayMs: 28);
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
