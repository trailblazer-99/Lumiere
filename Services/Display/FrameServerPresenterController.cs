using LumiereMediaPlayer.Helpers;
using System;
using System.Threading;
using LumiereMediaPlayer.Services.Display;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace LumiereMediaPlayer.Services.Display;

/// <summary>
/// Manages the Frame-Server <see cref="CanvasSwapChainPanel"/> host, decoupled layout metric snapshots,
/// and dedicated VSync-paced (<c>Present(1)</c>) swapchain render worker.
/// </summary>
internal sealed class FrameServerPresenterController : IDisposable
{
    private readonly Func<DispatcherQueue?> _getDispatcher;
    private readonly Func<bool> _isCleanedUp;
    private readonly Func<bool> _isVideoPlaybackActive;
    private readonly Func<MediaPlayerElement?> _getGlobalVideoPlayer;
    private readonly Func<Stretch> _getVideoStretch;
    private readonly Action _refreshFullscreenStateCaches;

    private static WeakReference<FrameServerPresenterController>? s_activeInstanceRef;
    private Controls.FrameServerSubtitleOverlay? _subtitleOverlay;

    internal static void NotifySubtitleTracksChanged()
    {
        if (s_activeInstanceRef != null && s_activeInstanceRef.TryGetTarget(out var inst))
        {
            var dq = inst._getDispatcher();
            if (dq != null && !dq.HasThreadAccess)
            {
                dq.TryEnqueue(() => inst._subtitleOverlay?.SyncActiveTracks());
            }
            else
            {
                inst._subtitleOverlay?.SyncActiveTracks();
            }
        }
    }

    internal static void NotifyCaptionStyleChanged()
    {
        if (s_activeInstanceRef != null && s_activeInstanceRef.TryGetTarget(out var inst))
        {
            var dq = inst._getDispatcher();
            if (dq != null && !dq.HasThreadAccess)
            {
                dq.TryEnqueue(() => inst._subtitleOverlay?.ApplyCaptionStyle());
            }
            else
            {
                inst._subtitleOverlay?.ApplyCaptionStyle();
            }
        }
    }

    private CanvasSwapChainPanel? _frameServerSwapChainPanel;
    internal CanvasSwapChainPanel? SwapChainPanel => _frameServerSwapChainPanel;
    private CanvasSwapChain? _frameServerVideoSwapChain;
    private PixelShaderEffect? _hdrToneMapEffect;
    private CanvasDevice? _hdrToneMapDevice;
    private HdrToneMappingShaderParams? _lastToneMapParams;
    private PixelShaderEffect? _lastToneMapEffect;
    private CanvasGeometry? _miniClipGeometry;
    private CanvasDevice? _miniClipDevice;
    private float _miniClipW;
    private float _miniClipH;
    private float _miniClipRadius;
    private CanvasStrokeStyle? _miniBezelStrokeStyle;
    private CanvasImageBrush? _miniImageBrush;
    private CanvasDevice? _miniImageBrushDevice;
    private ColorMatrixEffect? _colorBlindVideoEffect;
    private Models.ColorBlindMode _colorBlindEffectMode = Models.ColorBlindMode.Off;
    private bool _hdrStateSubscribed;
    private IDisposable? _memoryStatsToken;
    private readonly object _frameServerSwapChainLock = new();
    private readonly object _frameServerPresentLock = new();
    private readonly object _frameServerMetricsLock = new();
    private int _frameServerConfigurePending;
    private double _activeDrawDipW;
    private double _activeDrawDipH;
    private float _activeDrawRasterScale;
    private Stretch _activeDrawStretch;
    private int _activeDrawTargetPixelW;
    private int _activeDrawTargetPixelH;
    private float _activeDrawDpi;
    private CanvasSwapChain? _activeDrawSwapChainToPresent;
    private DirectXPixelFormat _frameServerSwapChainFormat;
    private DirectXPixelFormat _frameServerDesiredFormatOnUi = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private int _frameServerSwapChainPixelW;
    private int _frameServerSwapChainPixelH;
    private float _frameServerSwapChainDpi = 96f;
    private bool _frameServerSwapChainHdrScRgb;
    private string _frameServerSwapChainMonitorName = string.Empty;
    private bool _frameServerCanvasSubscribed;
    private Panel? _lastFrameServerHostPanel;
    private double _frameServerHostDipW;
    private double _frameServerHostDipH;
    private float _frameServerHostRasterScale = 1.0f;
    private Stretch _frameServerHostStretch = Stretch.Uniform;
    private volatile bool _frameServerPanelVisible;
    private Thread? _frameServerRenderThread;
    private AutoResetEvent? _frameServerRenderWakeEvent;
    private CancellationTokenSource? _frameServerRenderCts;
    private int _frameServerRedrawRequested;
    private int _frameServerConfigureQueued;
    private int _frameServerResetQueued;
    private int _frameServerPostLayoutSyncQueued;
    private string? _lastLoggedPresenterState;
    private bool? _lastLoggedSurfaceActive;

    private static void LogFrameServer(string message)
    {
        System.Diagnostics.Debug.WriteLine(message);
        Diagnostics.LumiereDiagnosticsLogger.Log(message);
    }

    public FrameServerPresenterController(
        Func<DispatcherQueue?> getDispatcher,
        Func<bool> isCleanedUp,
        Func<bool> isVideoPlaybackActive,
        Func<MediaPlayerElement?> getGlobalVideoPlayer,
        Func<Stretch> getVideoStretch,
        Action refreshFullscreenStateCaches)
    {
        _getDispatcher = getDispatcher ?? throw new ArgumentNullException(nameof(getDispatcher));
        _isCleanedUp = isCleanedUp ?? throw new ArgumentNullException(nameof(isCleanedUp));
        _isVideoPlaybackActive = isVideoPlaybackActive ?? throw new ArgumentNullException(nameof(isVideoPlaybackActive));
        _getGlobalVideoPlayer = getGlobalVideoPlayer ?? throw new ArgumentNullException(nameof(getGlobalVideoPlayer));
        _getVideoStretch = getVideoStretch ?? throw new ArgumentNullException(nameof(getVideoStretch));
        _refreshFullscreenStateCaches = refreshFullscreenStateCaches ?? throw new ArgumentNullException(nameof(refreshFullscreenStateCaches));
        s_activeInstanceRef = new WeakReference<FrameServerPresenterController>(this);
        _subtitleOverlay = new Controls.FrameServerSubtitleOverlay(_getDispatcher);
    }

    internal void SnapshotFrameServerHostMetrics(CanvasSwapChainPanel panel) =>
        SnapshotFrameServerHostMetricsCore(panel, parentFallback: null, preferParentMetrics: false);

    private void SnapshotFrameServerHostMetricsCore(
        CanvasSwapChainPanel panel,
        Panel? parentFallback,
        bool preferParentMetrics)
    {
        double dipW = panel.ActualWidth;
        double dipH = panel.ActualHeight;
        if (parentFallback != null &&
            parentFallback.ActualWidth > 1 &&
            parentFallback.ActualHeight > 1 &&
            double.IsFinite(parentFallback.ActualWidth) &&
            double.IsFinite(parentFallback.ActualHeight) &&
            (preferParentMetrics || dipW <= 1 || dipH <= 1 || !double.IsFinite(dipW) || !double.IsFinite(dipH)))
        {
            dipW = parentFallback.ActualWidth;
            dipH = parentFallback.ActualHeight;
        }
        float rasterScale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? parentFallback?.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
        Stretch stretch = _getVideoStretch();

        lock (_frameServerMetricsLock)
        {
            if (dipW > 1 && dipH > 1 && double.IsFinite(dipW) && double.IsFinite(dipH))
            {
                _frameServerHostDipW = dipW;
                _frameServerHostDipH = dipH;
                _frameServerHostRasterScale = rasterScale;
            }
            _frameServerHostStretch = stretch;
        }

        if (dipW > 1 && dipH > 1 && double.IsFinite(dipW) && double.IsFinite(dipH))
        {
            int pixelW = Math.Max(4, (int)Math.Round(dipW * rasterScale));
            int monPixelW = App.Services != null && AppServices.DisplayManager is AdvancedColorDisplayManager acdm && acdm.MonitorPixelWidth > 0
                ? acdm.MonitorPixelWidth
                : pixelW;
            LumenVideoFrameService.Instance.UpdateHostDisplayPixelWidth(Math.Max(pixelW, monPixelW));
            LumenVideoFrameService.Instance.UpdateActiveSwapChainPixelWidth(pixelW);
        }
    }

    internal void EnsureFrameServerRenderThreadRunning()
    {
        if (_isCleanedUp()) return;
        if (_frameServerRenderThread != null && _frameServerRenderThread.IsAlive) return;

        _frameServerRenderCts?.Dispose();
        _frameServerRenderWakeEvent?.Dispose();
        _frameServerRenderCts = new CancellationTokenSource();
        _frameServerRenderWakeEvent = new AutoResetEvent(false);

        var cts = _frameServerRenderCts;
        var wake = _frameServerRenderWakeEvent;
        var thread = new Thread(() => FrameServerRenderLoop(cts.Token, wake))
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "LumiereFrameServerPresenter"
        };
        _frameServerRenderThread = thread;
        thread.Start();
    }

    internal void StopFrameServerRenderThread()
    {
        _frameServerPanelVisible = false;
        var cts = _frameServerRenderCts;
        var wake = _frameServerRenderWakeEvent;
        var thread = _frameServerRenderThread;
        _frameServerRenderThread = null;
        _frameServerRenderCts = null;
        _frameServerRenderWakeEvent = null;

        try { cts?.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { wake?.Set(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (thread != null && thread.IsAlive && Thread.CurrentThread != thread)
        {
            try { thread.Join(400); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        try { wake?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { cts?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    internal void SignalFrameServerRedraw(bool force = false)
    {
        if (force)
        {
            Interlocked.Exchange(ref _frameServerRedrawRequested, 1);
        }
        try { _frameServerRenderWakeEvent?.Set(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void QueueConfigureFrameServerSwapChainOnUiThread()
    {
        if (_isCleanedUp() || Interlocked.CompareExchange(ref _frameServerConfigureQueued, 1, 0) != 0)
        {
            return;
        }

        _getDispatcher()?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _frameServerConfigureQueued, 0);
            if (_isCleanedUp() || !_frameServerPanelVisible) return;
            var panel = _frameServerSwapChainPanel;
            if (panel == null || !panel.IsLoaded || panel.ActualWidth <= 1 || panel.ActualHeight <= 1) return;

            SnapshotFrameServerHostMetrics(panel);
            if (Monitor.TryEnter(_frameServerSwapChainLock, 0))
            {
                try
                {
                    var dev = LumenGraphicsDeviceProvider.GetDevice();
                    LumenVideoFrameService.EnsureD3D11MultithreadProtected(dev);
                    bool wantHdr = _frameServerDesiredFormatOnUi == DirectXPixelFormat.R16G16B16A16Float &&
                                   LumenVideoFrameService.ShouldSwapChainUseHdrScRgb() &&
                                   LumenVideoFrameService.IsHdrFloatSupported(dev);
                    EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(panel, dev, wantHdr);
                }
                finally
                {
                    Monitor.Exit(_frameServerSwapChainLock);
                }
            }
            else
            {
                // Defer to the render thread's post-present drain rather than spin-retrying TryEnqueue.
                Interlocked.Exchange(ref _frameServerConfigurePending, 1);
                return;
            }
            SignalFrameServerRedraw(force: true);
        });
    }

    private void QueueResetFrameServerSwapChainOnUiThread()
    {
        if (_isCleanedUp() || Interlocked.CompareExchange(ref _frameServerResetQueued, 1, 0) != 0)
        {
            return;
        }

        _getDispatcher()?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _frameServerResetQueued, 0);
            if (_frameServerSwapChainPanel != null)
            {
                _frameServerSwapChainPanel.SwapChain = null;
            }
            DisposeFrameServerSwapChain();
            if (!_isCleanedUp() && _frameServerPanelVisible)
            {
                SyncFrameServerVideoSurface();
            }
        });
    }

    private void EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(
        CanvasSwapChainPanel panel,
        CanvasDevice device,
        bool wantHdrScRgb,
        Panel? parentFallback = null,
        bool preferParentMetrics = false)
    {
        double dipW = panel.ActualWidth;
        double dipH = panel.ActualHeight;
        if (parentFallback != null &&
            parentFallback.ActualWidth > 1 &&
            parentFallback.ActualHeight > 1 &&
            double.IsFinite(parentFallback.ActualWidth) &&
            double.IsFinite(parentFallback.ActualHeight) &&
            (preferParentMetrics || dipW <= 1 || dipH <= 1 || !double.IsFinite(dipW) || !double.IsFinite(dipH)))
        {
            dipW = parentFallback.ActualWidth;
            dipH = parentFallback.ActualHeight;
        }
        if (dipW <= 1 || dipH <= 1 || !double.IsFinite(dipW) || !double.IsFinite(dipH))
        {
            return;
        }

        float rasterScale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? parentFallback?.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
        float dpi = 96f * rasterScale;
        int targetPixelW = Math.Max(4, (int)Math.Round(dipW * rasterScale));
        int targetPixelH = Math.Max(4, (int)Math.Round(dipH * rasterScale));

        DirectXPixelFormat desiredFormat = wantHdrScRgb
            ? DirectXPixelFormat.R16G16B16A16Float
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;
        string monitorName = (App.Services != null ? AppServices.DisplayManager?.MonitorDeviceName : null) ?? string.Empty;

        if (_frameServerVideoSwapChain == null ||
            _frameServerSwapChainFormat != desiredFormat ||
            !ReferenceEquals(_frameServerVideoSwapChain.Device, device))
        {
            DisposeFrameServerSwapChainLocked();
            _frameServerVideoSwapChain = new CanvasSwapChain(
                device,
                (float)dipW,
                (float)dipH,
                dpi,
                desiredFormat,
                bufferCount: 3,
                CanvasAlphaMode.Premultiplied);
            _frameServerSwapChainFormat = desiredFormat;
            _frameServerSwapChainPixelW = targetPixelW;
            _frameServerSwapChainPixelH = targetPixelH;
            _frameServerSwapChainDpi = dpi;
            _frameServerSwapChainMonitorName = monitorName;
            _frameServerSwapChainHdrScRgb = LumenVideoFrameService.TryConfigureSwapChainColorSpace(
                _frameServerVideoSwapChain, wantHdrScRgb);
            panel.SwapChain = _frameServerVideoSwapChain;
        }
        else if (Math.Abs(_frameServerSwapChainPixelW - targetPixelW) > 1 ||
                 Math.Abs(_frameServerSwapChainPixelH - targetPixelH) > 1 ||
                 Math.Abs(_frameServerSwapChainDpi - dpi) > 0.5f)
        {
            _frameServerVideoSwapChain.ResizeBuffers((float)dipW, (float)dipH, dpi);
            _frameServerSwapChainPixelW = targetPixelW;
            _frameServerSwapChainPixelH = targetPixelH;
            _frameServerSwapChainDpi = dpi;
            if (!string.Equals(_frameServerSwapChainMonitorName, monitorName, StringComparison.Ordinal))
            {
                _frameServerSwapChainMonitorName = monitorName;
                _frameServerSwapChainHdrScRgb = LumenVideoFrameService.TryConfigureSwapChainColorSpace(
                    _frameServerVideoSwapChain, wantHdrScRgb);
            }
        }
        else if (!string.Equals(_frameServerSwapChainMonitorName, monitorName, StringComparison.Ordinal))
        {
            _frameServerSwapChainMonitorName = monitorName;
            _frameServerSwapChainHdrScRgb = LumenVideoFrameService.TryConfigureSwapChainColorSpace(
                _frameServerVideoSwapChain, wantHdrScRgb);
        }
    }

    private void FrameServerRenderLoop(CancellationToken token, AutoResetEvent wake)
    {
        while (!token.IsCancellationRequested && !_isCleanedUp())
        {
            try
            {
                wake.WaitOne();
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (token.IsCancellationRequested || _isCleanedUp()) break;
            if (!_frameServerPanelVisible) continue;

            bool forceRedraw = Interlocked.Exchange(ref _frameServerRedrawRequested, 0) != 0;

            double dipW;
            double dipH;
            float rasterScale;
            Stretch stretch;
            lock (_frameServerMetricsLock)
            {
                dipW = _frameServerHostDipW;
                dipH = _frameServerHostDipH;
                rasterScale = _frameServerHostRasterScale;
                stretch = _frameServerHostStretch;
            }

            if (dipW <= 1 || dipH <= 1 || !double.IsFinite(dipW) || !double.IsFinite(dipH))
            {
                continue;
            }

            CanvasSwapChain? swapChainToPresent = null;
            bool drew = false;
            lock (_frameServerSwapChainLock)
            {
                if (!_frameServerPanelVisible || _isCleanedUp()) continue;

                _activeDrawDipW = dipW;
                _activeDrawDipH = dipH;
                _activeDrawRasterScale = rasterScale;
                _activeDrawStretch = stretch;
                _activeDrawTargetPixelW = Math.Max(4, (int)Math.Round(dipW * rasterScale));
                _activeDrawTargetPixelH = Math.Max(4, (int)Math.Round(dipH * rasterScale));
                _activeDrawDpi = 96f * rasterScale;
                _activeDrawSwapChainToPresent = null;

                try
                {
                    drew = LumenVideoFrameService.Instance.TryDrawLatestPresenterFrame(forceRedraw, DrawLatestPresenterFrameCallback);
                    swapChainToPresent = _activeDrawSwapChainToPresent;
                    _activeDrawSwapChainToPresent = null;
                }
                catch (Exception ex)
                {
                    LogFrameServer($"[FrameServerPresenter] Render reset triggered: {ex.Message}");
                    QueueResetFrameServerSwapChainOnUiThread();
                }
            }

            if (drew && swapChainToPresent != null && _frameServerPanelVisible && !_isCleanedUp())
            {
                // Release _frameServerSwapChainLock BEFORE Present(1) so the UI thread never stalls
                // 16-42 ms waiting on hardware VSync; _frameServerPresentLock only serializes teardown.
                lock (_frameServerPresentLock)
                {
                    if (_frameServerPanelVisible && !_isCleanedUp() && ReferenceEquals(swapChainToPresent, _frameServerVideoSwapChain))
                    {
                        try
                        {
                            swapChainToPresent.Present(1);
                        }
                        catch (Exception ex)
                        {
                            LogFrameServer($"[FrameServerPresenter] Present reset triggered: {ex.Message}");
                            QueueResetFrameServerSwapChainOnUiThread();
                        }
                    }
                }
            }

            if (Interlocked.Exchange(ref _frameServerConfigurePending, 0) != 0 && !_isCleanedUp() && _frameServerPanelVisible)
            {
                QueueConfigureFrameServerSwapChainOnUiThread();
            }
        }
    }

    private bool DrawLatestPresenterFrameCallback(CanvasRenderTarget frame)
    {
        double dipW = _activeDrawDipW;
        double dipH = _activeDrawDipH;
        float rasterScale = _activeDrawRasterScale;
        Stretch stretch = _activeDrawStretch;
        int targetPixelW = _activeDrawTargetPixelW;
        int targetPixelH = _activeDrawTargetPixelH;
        float dpi = _activeDrawDpi;

        var sc = _frameServerVideoSwapChain;
        var frameDevice = frame.Device;
        if (frameDevice == null) return false;

        bool wantHdrScRgb = LumenVideoFrameService.ShouldSwapChainUseHdrScRgb() &&
                            LumenVideoFrameService.IsHdrFloatSupported(frameDevice);
        DirectXPixelFormat desiredFormat = wantHdrScRgb
            ? DirectXPixelFormat.R16G16B16A16Float
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;

        if (sc == null ||
            _frameServerSwapChainFormat != desiredFormat ||
            _frameServerVideoSwapChain == null ||
            !ReferenceEquals(frame.Device, _frameServerVideoSwapChain.Device))
        {
            _frameServerDesiredFormatOnUi = desiredFormat;
            QueueConfigureFrameServerSwapChainOnUiThread();
            return false;
        }

        if (Math.Abs(_frameServerSwapChainPixelW - targetPixelW) > 1 ||
            Math.Abs(_frameServerSwapChainPixelH - targetPixelH) > 1 ||
            Math.Abs(_frameServerSwapChainDpi - dpi) > 0.5f)
        {
            lock (_frameServerPresentLock)
            {
                sc.ResizeBuffers((float)dipW, (float)dipH, dpi);
            }
            _frameServerSwapChainPixelW = targetPixelW;
            _frameServerSwapChainPixelH = targetPixelH;
            _frameServerSwapChainDpi = dpi;
        }

        var destRect = LumenVideoFrameService.ComputeVideoRenderRect(
            dipW,
            dipH,
            frame.Size.Width,
            frame.Size.Height,
            stretch);

        var appSettings = App.Services != null ? AppServices.Settings?.Current : null;
        var cbMode = appSettings?.ColorBlindMode ?? Models.ColorBlindMode.Off;
        var hdrSvc = App.Services != null ? AppServices.HdrPipeline as HdrPipelineService : null;
        var dispMgr = App.Services != null ? AppServices.DisplayManager : null;
        bool isContentHdr = hdrSvc?.IsContentHdr == true || (hdrSvc?.IsHdrActive == true);
        bool inputIsLinearFp16 = frame.Format == DirectXPixelFormat.R16G16B16A16Float;
        bool runToneMapShader = HdrToneMappingCoordinator.ShouldRunShaderInPresenter(
            appSettings,
            isContentHdr,
            inputIsLinearFp16,
            dispMgr?.IsHdrActive == true,
            dispMgr?.CanStreamHdr == true);

        bool usedToneMapShader = false;
        bool usedFallbackColorBlind = false;
        bool isMiniDocked = LumenVideoFrameService.Instance.IsMiniPlayerDocked;
        float miniRadius = isMiniDocked ? MathF.Min(LumenVideoFrameService.Instance.MiniPlayerCornerRadius, MathF.Min((float)dipW, (float)dipH) * 0.5f) : 0f;
        bool useRoundedMiniClip = isMiniDocked && miniRadius > 0.25f;
        bool canUseFastMiniBrush = useRoundedMiniClip && !runToneMapShader && cbMode == Models.ColorBlindMode.Off;

        using (var ds = sc.CreateDrawingSession(useRoundedMiniClip ? Colors.Transparent : Colors.Black))
        {
            CanvasActiveLayer? miniClipLayer = null;
            try
            {
                if (destRect.Width > 0 && destRect.Height > 0 &&
                    double.IsFinite(destRect.Width) && double.IsFinite(destRect.Height))
                {
                    var srcRect = new Rect(0, 0, frame.Size.Width, frame.Size.Height);
                    double scaledW = destRect.Width * rasterScale;
                    double scaledH = destRect.Height * rasterScale;
                    bool isScaled = Math.Abs(scaledW - frame.SizeInPixels.Width) > 2.0 ||
                                    Math.Abs(scaledH - frame.SizeInPixels.Height) > 2.0;
                    bool isEfficiency = LumenVideoFrameService.Instance.ActiveGpuProfile.Tier ==
                                        LumenVideoFrameService.LumenGpuQualityTier.Efficiency;
                    bool isCrossAdapter = LumenVideoFrameService.Instance.ActiveGpuProfile.IsCrossAdapterCopy;
                    bool isDownscaling4k = frame.SizeInPixels.Width >= 2560 && scaledW < frame.SizeInPixels.Width;
                    var interpolation = (isScaled && !isEfficiency && !(isCrossAdapter && isDownscaling4k))
                        ? CanvasImageInterpolation.HighQualityCubic
                        : CanvasImageInterpolation.Linear;

                    if (canUseFastMiniBrush)
                    {
                        if (_miniImageBrush == null || !ReferenceEquals(_miniImageBrushDevice, frameDevice))
                        {
                            try { _miniImageBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                            _miniImageBrush = new CanvasImageBrush(frameDevice)
                            {
                                ExtendX = CanvasEdgeBehavior.Clamp,
                                ExtendY = CanvasEdgeBehavior.Clamp
                            };
                            _miniImageBrushDevice = frameDevice;
                        }
                        _miniImageBrush.Image = frame;
                        _miniImageBrush.SourceRectangle = srcRect;
                        _miniImageBrush.Interpolation = interpolation;
                        _miniImageBrush.Transform = System.Numerics.Matrix3x2.CreateScale(
                            (float)(destRect.Width / Math.Max(1.0, frame.Size.Width)),
                            (float)(destRect.Height / Math.Max(1.0, frame.Size.Height))) *
                            System.Numerics.Matrix3x2.CreateTranslation((float)destRect.X, (float)destRect.Y);
                        ds.FillRoundedRectangle(destRect, miniRadius, miniRadius, _miniImageBrush);
                        _miniImageBrush.Image = null;
                    }
                    else
                    {
                        if (useRoundedMiniClip)
                        {
                            float fw = (float)dipW;
                            float fh = (float)dipH;
                            if (_miniClipGeometry == null ||
                                !ReferenceEquals(_miniClipDevice, frameDevice) ||
                                MathF.Abs(_miniClipW - fw) > 0.25f ||
                                MathF.Abs(_miniClipH - fh) > 0.25f ||
                                MathF.Abs(_miniClipRadius - miniRadius) > 0.1f)
                            {
                                try { _miniClipGeometry?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                                _miniClipGeometry = CanvasGeometry.CreateRoundedRectangle(frameDevice, 0f, 0f, fw, fh, miniRadius, miniRadius);
                                _miniClipDevice = frameDevice;
                                _miniClipW = fw;
                                _miniClipH = fh;
                                _miniClipRadius = miniRadius;
                            }
                            miniClipLayer = ds.CreateLayer(1.0f, _miniClipGeometry);
                        }

                        if (runToneMapShader &&
                            Controls.LumenRefractionLens.EnsureShaderEffectInstance(
                                frameDevice,
                                HdrToneMappingCoordinator.ShaderBytes,
                                ref _hdrToneMapEffect,
                                ref _hdrToneMapDevice))
                        {
                            var shader = _hdrToneMapEffect!;
                            shader.Source1 = frame;
                            shader.Source1Mapping = SamplerCoordinateMapping.OneToOne;
                            shader.MaxSamplerOffset = 0;

                            var shaderParams = HdrToneMappingCoordinator.ResolveShaderParams(
                                appSettings?.ToneMappingMode ?? Models.ToneMappingMode.DisplayAdaptive,
                                appSettings?.HdrMode ?? Models.HdrMode.Auto,
                                hdrSvc?.ContentFormat ?? Models.HdrContentFormat.None,
                                hdrSvc?.SourceMaxLuminanceNits ?? 1000f,
                                dispMgr,
                                cbMode,
                                inputIsLinearFp16,
                                wantHdrScRgb && _frameServerSwapChainHdrScRgb,
                                hdrSvc?.SourceMinLuminanceNits ?? 0.001f,
                                hdrSvc?.SourceMaxFallNits ?? 0f);

                            HdrToneMappingCoordinator.ApplyParams(shader, in shaderParams, ref _lastToneMapParams, ref _lastToneMapEffect);
                            ds.DrawImage(shader, destRect, srcRect, 1.0f, interpolation);
                            usedToneMapShader = true;

                            string renderState = $"Shader|{desiredFormat}|{_frameServerSwapChainHdrScRgb}|{frame.Format}|{appSettings?.HdrMode}|{appSettings?.ToneMappingMode}|{shaderParams.ToneOperator:F0}|{shaderParams.SourcePeakNits:F0}|{shaderParams.TargetPeakNits:F0}|{shaderParams.EdrBoostAmount:F2}|{shaderParams.OutputIsHdrScRgb:F0}|{cbMode}|{targetPixelW}x{targetPixelH}";
                            if (!string.Equals(renderState, _lastLoggedPresenterState, StringComparison.Ordinal))
                            {
                                _lastLoggedPresenterState = renderState;
                                LogFrameServer($"[FrameServerPresenter] Active HdrToneMapping.cso shader — SwapChain={desiredFormat} (scRGB={_frameServerSwapChainHdrScRgb}, outHdr={shaderParams.OutputIsHdrScRgb:F0}), Input={frame.Format}, HdrMode={appSettings?.HdrMode}, ToneMap={appSettings?.ToneMappingMode} (shaderOp={shaderParams.ToneOperator:F0}), SrcPeak={shaderParams.SourcePeakNits:F0} -> TgtPeak={shaderParams.TargetPeakNits:F0} nits (EdrBoost={shaderParams.EdrBoostAmount:F2}), ColorBlind={cbMode}, Size={targetPixelW}x{targetPixelH}");
                            }
                        }
                        else if (cbMode != Models.ColorBlindMode.Off)
                        {
                            if (_colorBlindVideoEffect == null || _colorBlindEffectMode != cbMode)
                            {
                                var m = Helpers.AccessibilityHelper.GetColorBlindCompensationMatrixValues(cbMode);
                                _colorBlindVideoEffect ??= new ColorMatrixEffect();
                                _colorBlindVideoEffect.ColorMatrix = new Matrix5x4
                                {
                                    M11 = m[0],
                                    M12 = m[1],
                                    M13 = m[2],
                                    M14 = m[3],
                                    M21 = m[4],
                                    M22 = m[5],
                                    M23 = m[6],
                                    M24 = m[7],
                                    M31 = m[8],
                                    M32 = m[9],
                                    M33 = m[10],
                                    M34 = m[11],
                                    M41 = m[12],
                                    M42 = m[13],
                                    M43 = m[14],
                                    M44 = m[15],
                                    M51 = m[16],
                                    M52 = m[17],
                                    M53 = m[18],
                                    M54 = m[19]
                                };
                                _colorBlindEffectMode = cbMode;
                            }
                            _colorBlindVideoEffect.Source = frame;
                            ds.DrawImage(_colorBlindVideoEffect, destRect, srcRect, 1.0f, interpolation);
                            usedFallbackColorBlind = true;

                            string renderState = $"CbFallback|{desiredFormat}|{frame.Format}|{runToneMapShader}|{cbMode}|{targetPixelW}x{targetPixelH}";
                            if (!string.Equals(renderState, _lastLoggedPresenterState, StringComparison.Ordinal))
                            {
                                _lastLoggedPresenterState = renderState;
                                LogFrameServer($"[FrameServerPresenter] ColorBlind fallback draw — SwapChain={desiredFormat}, Input={frame.Format}, RunToneMap={runToneMapShader}, ColorBlind={cbMode}, Size={targetPixelW}x{targetPixelH}");
                            }
                        }
                        else
                        {
                            ds.DrawImage(frame, destRect, srcRect, 1.0f, interpolation);

                            string renderState = $"Passthrough|{desiredFormat}|{frame.Format}|{runToneMapShader}|{appSettings?.HdrMode}|{appSettings?.ToneMappingMode}|{targetPixelW}x{targetPixelH}";
                            if (!string.Equals(renderState, _lastLoggedPresenterState, StringComparison.Ordinal))
                            {
                                _lastLoggedPresenterState = renderState;
                                LogFrameServer($"[FrameServerPresenter] Direct passthrough draw — SwapChain={desiredFormat}, Input={frame.Format}, RunToneMap={runToneMapShader}, HdrMode={appSettings?.HdrMode}, ToneMap={appSettings?.ToneMappingMode}, Size={targetPixelW}x{targetPixelH}");
                            }
                        }
                    }
                }
            }
            finally
            {
                miniClipLayer?.Dispose();
            }

            if (useRoundedMiniClip)
            {
                _miniBezelStrokeStyle ??= new CanvasStrokeStyle();
                bool isLightUi = LumenVideoFrameService.Instance.MiniPlayerIsLightTheme;
                var bezelColor = isLightUi
                    ? Color.FromArgb(40, 0, 0, 0)
                    : Color.FromArgb(46, 255, 255, 255);
                float inset = 0.5f;
                float innerR = MathF.Max(0.5f, miniRadius - inset);
                ds.DrawRoundedRectangle(
                    inset, inset,
                    MathF.Max(1f, (float)dipW - inset * 2f),
                    MathF.Max(1f, (float)dipH - inset * 2f),
                    innerR, innerR,
                    bezelColor, 1.0f, _miniBezelStrokeStyle);
            }
        }

        // Clear source bindings AFTER ds.Dispose() flushes the D2D graph cleanly.
        if (usedToneMapShader && _hdrToneMapEffect != null)
        {
            _hdrToneMapEffect.Source1 = null;
        }
        if (usedFallbackColorBlind && _colorBlindVideoEffect != null)
        {
            _colorBlindVideoEffect.Source = null;
        }
        else if (!usedFallbackColorBlind && _colorBlindVideoEffect != null)
        {
            try { _colorBlindVideoEffect.Source = null; _colorBlindVideoEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _colorBlindVideoEffect = null;
            _colorBlindEffectMode = Models.ColorBlindMode.Off;
        }

        _activeDrawSwapChainToPresent = sc;
        return true;
    }

    internal void SyncFrameServerVideoSurface()
    {
        _refreshFullscreenStateCaches();
        bool shouldShow = LumenVideoFrameService.IsVideoFrameServerNeededForVideo
            && _isVideoPlaybackActive();

        if (_lastLoggedSurfaceActive != shouldShow)
        {
            _lastLoggedSurfaceActive = shouldShow;
            LogFrameServer($"[FrameServerPresenter] SyncFrameServerVideoSurface shouldShow={shouldShow} (Fullscreen={Helpers.ThemeHelper.IsFullscreenPresentationActive}, Scheme={LumenVideoFrameService.EffectiveFullscreenScheme}, Backdrop={AppServices.Settings?.Current?.BackdropType})");
            if (!shouldShow)
            {
                _lastLoggedPresenterState = null;
            }
        }

        if (!shouldShow)
        {
            _frameServerPanelVisible = false;
            if (_frameServerCanvasSubscribed)
            {
                LumenVideoFrameService.Instance.VideoPresenterFrameReady -= OnFrameServerVideoFrameUpdated;
                _frameServerCanvasSubscribed = false;
            }
            if (_hdrStateSubscribed && App.Services != null)
            {
                try { AppServices.HdrPipeline.HdrStateChanged -= OnHdrStateChangedForPresenter; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                _hdrStateSubscribed = false;
            }

            if (_frameServerSwapChainPanel != null)
            {
                _frameServerSwapChainPanel.Visibility = Visibility.Collapsed;
                _frameServerSwapChainPanel.SwapChain = null;
                if (_frameServerSwapChainPanel.Parent is Panel oldPanel)
                {
                    oldPanel.Children.Remove(_frameServerSwapChainPanel);
                }
            }
            DisposeFrameServerSwapChain();
            _subtitleOverlay?.DetachAndHide();
            _lastFrameServerHostPanel = null;
            LumenVideoFrameService.Instance.SetVideoHost(null, default);
            if (!_isVideoPlaybackActive())
            {
                LumenVideoFrameService.Instance.DisposeUiFrameOnUiThread();
            }
            return;
        }

        EnsureFrameServerSwapChainPanel();
        if (_frameServerSwapChainPanel == null) return;

        var globalPlayer = _getGlobalVideoPlayer();
        Panel? targetPanel = globalPlayer?.Parent as Panel;
        bool wasReparented = false;
        if (targetPanel != null)
        {
            if (!ReferenceEquals(_frameServerSwapChainPanel.Parent, targetPanel))
            {
                wasReparented = true;
                if (_frameServerSwapChainPanel.Parent is Panel prevPanel)
                {
                    prevPanel.Children.Remove(_frameServerSwapChainPanel);
                }

                int playerIdx = globalPlayer != null ? targetPanel.Children.IndexOf(globalPlayer) : -1;
                int insertIdx = playerIdx >= 0 ? Math.Min(playerIdx + 1, targetPanel.Children.Count) : 0;
                targetPanel.Children.Insert(insertIdx, _frameServerSwapChainPanel);
            }
            _lastFrameServerHostPanel = targetPanel;
        }

        _frameServerSwapChainPanel.Visibility = Visibility.Visible;
        if (targetPanel != null)
        {
            int swapIdx = targetPanel.Children.IndexOf(_frameServerSwapChainPanel);
            int subIdx = swapIdx >= 0 ? Math.Min(swapIdx + 1, targetPanel.Children.Count) : targetPanel.Children.Count;
            _subtitleOverlay?.AttachToHost(targetPanel, subIdx, globalPlayer?.MediaPlayer, visible: true);
        }
        var stretch = _getVideoStretch();
        bool preferParentSize = wasReparented && targetPanel != null && targetPanel.ActualWidth > 1 && targetPanel.ActualHeight > 1;
        double hostW = (!preferParentSize && _frameServerSwapChainPanel.ActualWidth > 1) ? _frameServerSwapChainPanel.ActualWidth : (targetPanel?.ActualWidth ?? _frameServerSwapChainPanel.ActualWidth);
        double hostH = (!preferParentSize && _frameServerSwapChainPanel.ActualHeight > 1) ? _frameServerSwapChainPanel.ActualHeight : (targetPanel?.ActualHeight ?? _frameServerSwapChainPanel.ActualHeight);
        var (existingFrame, _) = LumenVideoFrameService.Instance.AcquireUiFrameAndVideoRect();
        Rect eagerRect = (hostW > 1 && hostH > 1 && existingFrame != null)
            ? LumenVideoFrameService.ComputeVideoRenderRect(hostW, hostH, existingFrame.Size.Width, existingFrame.Size.Height, stretch)
            : default;
        LumenVideoFrameService.Instance.SetVideoHost(_frameServerSwapChainPanel, eagerRect, stretch);

        EnsureFrameServerRenderThreadRunning();
        if (!_frameServerCanvasSubscribed)
        {
            LumenVideoFrameService.Instance.VideoPresenterFrameReady += OnFrameServerVideoFrameUpdated;
            _frameServerCanvasSubscribed = true;
        }
        if (!_hdrStateSubscribed && App.Services != null)
        {
            try
            {
                AppServices.HdrPipeline.HdrStateChanged += OnHdrStateChangedForPresenter;
                _hdrStateSubscribed = true;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        _frameServerPanelVisible = true;
        SnapshotFrameServerHostMetricsCore(_frameServerSwapChainPanel, targetPanel, preferParentSize);
        var dev = LumenGraphicsDeviceProvider.GetDevice();
        LumenVideoFrameService.EnsureD3D11MultithreadProtected(dev);
        bool wantHdr = LumenVideoFrameService.ShouldSwapChainUseHdrScRgb() &&
                       LumenVideoFrameService.IsHdrFloatSupported(dev);
        _frameServerDesiredFormatOnUi = wantHdr
            ? DirectXPixelFormat.R16G16B16A16Float
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;

        if (Monitor.TryEnter(_frameServerSwapChainLock, 0))
        {
            try
            {
                EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(
                    _frameServerSwapChainPanel, dev, wantHdr, targetPanel, preferParentSize);
            }
            finally
            {
                Monitor.Exit(_frameServerSwapChainLock);
            }
        }
        else
        {
            QueueConfigureFrameServerSwapChainOnUiThread();
        }
        SignalFrameServerRedraw(force: true);
        if (wasReparented ||
            !_frameServerSwapChainPanel.IsLoaded ||
            (targetPanel != null && targetPanel.ActualWidth > 1 &&
             (Math.Abs(_frameServerSwapChainPanel.ActualWidth - targetPanel.ActualWidth) > 1.0 ||
              Math.Abs(_frameServerSwapChainPanel.ActualHeight - targetPanel.ActualHeight) > 1.0)))
        {
            QueuePostLayoutRenderFrameServerSwapChain();
        }
    }

    internal void SyncFrameServerVideoSurfaceFast()
    {
        _refreshFullscreenStateCaches();
        bool shouldShow = LumenVideoFrameService.IsVideoFrameServerNeededForVideo
            && _isVideoPlaybackActive();

        if (_lastLoggedSurfaceActive != shouldShow)
        {
            _lastLoggedSurfaceActive = shouldShow;
            LogFrameServer($"[FrameServerPresenter] SyncFrameServerVideoSurface shouldShow={shouldShow} (Fullscreen={Helpers.ThemeHelper.IsFullscreenPresentationActive}, Scheme={LumenVideoFrameService.EffectiveFullscreenScheme}, Backdrop={AppServices.Settings?.Current?.BackdropType})");
            if (!shouldShow)
            {
                _lastLoggedPresenterState = null;
            }
        }
        Panel? currentTarget = _getGlobalVideoPlayer()?.Parent as Panel;

        if (shouldShow &&
            _frameServerSwapChainPanel != null &&
            _frameServerSwapChainPanel.Visibility == Visibility.Visible &&
            ReferenceEquals(currentTarget, _lastFrameServerHostPanel) &&
            ReferenceEquals(_frameServerSwapChainPanel.Parent, currentTarget))
        {
            var currentStretch = _getVideoStretch();
            bool stretchChanged;
            bool sizeMismatch;
            lock (_frameServerMetricsLock)
            {
                stretchChanged = currentStretch != _frameServerHostStretch;
                if (stretchChanged)
                {
                    _frameServerHostStretch = currentStretch;
                }
                double measuredW = _frameServerSwapChainPanel.ActualWidth;
                double measuredH = _frameServerSwapChainPanel.ActualHeight;
                sizeMismatch = !_frameServerSwapChainPanel.IsLoaded ||
                               measuredW <= 1 ||
                               measuredH <= 1 ||
                               Math.Abs(measuredW - _frameServerHostDipW) > 1.0 ||
                               Math.Abs(measuredH - _frameServerHostDipH) > 1.0;
            }
            if (sizeMismatch)
            {
                RenderFrameServerSwapChain();
                _subtitleOverlay?.UpdateLayoutMetrics();
                if (!_frameServerSwapChainPanel.IsLoaded ||
                    _frameServerSwapChainPanel.ActualWidth <= 1 ||
                    _frameServerSwapChainPanel.ActualHeight <= 1)
                {
                    QueuePostLayoutRenderFrameServerSwapChain();
                }
            }
            else if (stretchChanged)
            {
                SignalFrameServerRedraw(force: true);
            }
            _subtitleOverlay?.UpdateLayoutMetrics();
            return;
        }

        if (!shouldShow && (_frameServerSwapChainPanel == null || _frameServerSwapChainPanel.Visibility == Visibility.Collapsed))
        {
            return;
        }

        SyncFrameServerVideoSurface();
    }

    private void QueuePostLayoutRenderFrameServerSwapChain()
    {
        if (_isCleanedUp() || Interlocked.CompareExchange(ref _frameServerPostLayoutSyncQueued, 1, 0) != 0)
        {
            return;
        }

        _getDispatcher()?.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            Interlocked.Exchange(ref _frameServerPostLayoutSyncQueued, 0);
            if (_isCleanedUp() || !_frameServerPanelVisible)
            {
                return;
            }
            RenderFrameServerSwapChain();
        });
    }

    internal void RenderFrameServerSwapChain()
    {
        var panel = _frameServerSwapChainPanel;
        if (panel == null || !panel.IsLoaded || panel.ActualWidth <= 1 || panel.ActualHeight <= 1)
        {
            return;
        }

        SnapshotFrameServerHostMetrics(panel);
        var (existingFrame, _) = LumenVideoFrameService.Instance.AcquireUiFrameAndVideoRect();
        var stretch = _getVideoStretch();
        if (existingFrame != null)
        {
            var rect = LumenVideoFrameService.ComputeVideoRenderRect(
                panel.ActualWidth, panel.ActualHeight, existingFrame.Size.Width, existingFrame.Size.Height, stretch);
            LumenVideoFrameService.Instance.SetVideoHost(panel, rect, stretch);
        }

        // Ensure SwapChain buffers match settled panel size immediately even when paused with no incoming video frames.
        float rasterScale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
        int targetPixelW = Math.Max(4, (int)Math.Round(panel.ActualWidth * rasterScale));
        int targetPixelH = Math.Max(4, (int)Math.Round(panel.ActualHeight * rasterScale));
        if (Monitor.TryEnter(_frameServerSwapChainLock, 0))
        {
            try
            {
                if (_frameServerVideoSwapChain == null ||
                    Math.Abs(_frameServerSwapChainPixelW - targetPixelW) > 1 ||
                    Math.Abs(_frameServerSwapChainPixelH - targetPixelH) > 1)
                {
                    var dev = LumenGraphicsDeviceProvider.GetDevice();
                    LumenVideoFrameService.EnsureD3D11MultithreadProtected(dev);
                    bool wantHdr = LumenVideoFrameService.ShouldSwapChainUseHdrScRgb() &&
                                   LumenVideoFrameService.IsHdrFloatSupported(dev);
                    EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(panel, dev, wantHdr);
                }
            }
            finally
            {
                Monitor.Exit(_frameServerSwapChainLock);
            }
        }
        else
        {
            QueueConfigureFrameServerSwapChainOnUiThread();
        }

        SignalFrameServerRedraw(force: true);
    }

    private void EnsureFrameServerSwapChainPanel()
    {
        if (_frameServerSwapChainPanel != null) return;
        _frameServerSwapChainPanel = new CanvasSwapChainPanel
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        _frameServerSwapChainPanel.SizeChanged += (_, _) => RenderFrameServerSwapChain();
        _frameServerSwapChainPanel.Loaded += (_, _) => RenderFrameServerSwapChain();
        if (_memoryStatsToken == null && App.Services != null)
        {
            _memoryStatsToken = AppServices.MemoryDiagnostics.RegisterProvider("Gpu:FrameServerPresenter", GetMemoryStats);
        }
    }

    private Diagnostics.MemorySubsystemStats GetMemoryStats()
    {
        int w = Volatile.Read(ref _frameServerSwapChainPixelW);
        int h = Volatile.Read(ref _frameServerSwapChainPixelH);
        int bpp = _frameServerSwapChainFormat == DirectXPixelFormat.R16G16B16A16Float ? 8 : 4;
        long bytes = w > 0 && h > 0 ? (long)w * h * bpp * 3L : 0L;
        return new Diagnostics.MemorySubsystemStats(
            "Gpu:FrameServerPresenter",
            bytes,
            bytes > 0 ? 3 : 0,
            bytes > 0 ? $"{w}x{h}x3 ({_frameServerSwapChainFormat})" : "idle");
    }

    private void OnFrameServerVideoFrameUpdated()
    {
        if (_frameServerPanelVisible)
        {
            try { _frameServerRenderWakeEvent?.Set(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void OnHdrStateChangedForPresenter(object? sender, HdrStateChangedEventArgs e)
    {
        LumenVideoFrameService.Instance.InvalidateFrostedVideoCache();
        if (_frameServerPanelVisible)
        {
            QueueConfigureFrameServerSwapChainOnUiThread();
            SignalFrameServerRedraw(force: true);
        }
    }

    internal void DisposeFrameServerSwapChain()
    {
        lock (_frameServerSwapChainLock)
        {
            lock (_frameServerPresentLock)
            {
                DisposeFrameServerSwapChainLocked();
            }
        }
    }

    private void DisposeFrameServerSwapChainLocked()
    {
        if (_miniImageBrush != null)
        {
            try { _miniImageBrush.Image = null; _miniImageBrush.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _miniImageBrush = null;
            _miniImageBrushDevice = null;
        }
        if (_hdrToneMapEffect != null)
        {
            try { _hdrToneMapEffect.Source1 = null; _hdrToneMapEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _hdrToneMapEffect = null;
            _hdrToneMapDevice = null;
            _lastToneMapParams = null;
            _lastToneMapEffect = null;
        }
        if (_colorBlindVideoEffect != null)
        {
            try { _colorBlindVideoEffect.Source = null; _colorBlindVideoEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _colorBlindVideoEffect = null;
            _colorBlindEffectMode = Models.ColorBlindMode.Off;
        }
        if (_miniClipGeometry != null)
        {
            try { _miniClipGeometry.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _miniClipGeometry = null;
            _miniClipDevice = null;
            _miniClipW = 0f;
            _miniClipH = 0f;
            _miniClipRadius = 0f;
        }
        if (_miniBezelStrokeStyle != null)
        {
            try { _miniBezelStrokeStyle.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _miniBezelStrokeStyle = null;
        }
        if (_frameServerVideoSwapChain != null)
        {
            try { _frameServerVideoSwapChain.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _frameServerVideoSwapChain = null;
        }
        _frameServerSwapChainPixelW = 0;
        _frameServerSwapChainPixelH = 0;
        _frameServerSwapChainFormat = default;
        _frameServerSwapChainHdrScRgb = false;
    }

    public void Dispose()
    {
        if (_frameServerCanvasSubscribed)
        {
            LumenVideoFrameService.Instance.VideoPresenterFrameReady -= OnFrameServerVideoFrameUpdated;
            _frameServerCanvasSubscribed = false;
        }
        if (_hdrStateSubscribed && App.Services != null)
        {
            try { AppServices.HdrPipeline.HdrStateChanged -= OnHdrStateChangedForPresenter; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _hdrStateSubscribed = false;
        }
        StopFrameServerRenderThread();
        try { _memoryStatsToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryStatsToken = null;
        _subtitleOverlay?.Dispose();
        _subtitleOverlay = null;
        if (_frameServerSwapChainPanel != null)
        {
            _frameServerSwapChainPanel.SwapChain = null;
            if (_frameServerSwapChainPanel.Parent is Panel parent)
            {
                try { parent.Children.Remove(_frameServerSwapChainPanel); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            _frameServerSwapChainPanel = null;
        }
        DisposeFrameServerSwapChain();
    }
}
