using System;
using System.Threading;
using LumiereMediaPlayer.Services.Display;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX;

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

    private CanvasSwapChainPanel? _frameServerSwapChainPanel;
    internal CanvasSwapChainPanel? SwapChainPanel => _frameServerSwapChainPanel;
    private CanvasSwapChain? _frameServerVideoSwapChain;
    private readonly object _frameServerSwapChainLock = new();
    private readonly object _frameServerMetricsLock = new();
    private DirectXPixelFormat _frameServerSwapChainFormat;
    private DirectXPixelFormat _frameServerDesiredFormatOnUi = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private int _frameServerSwapChainPixelW;
    private int _frameServerSwapChainPixelH;
    private float _frameServerSwapChainDpi = 96f;
    private bool _frameServerSwapChainHdrScRgb;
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
    }

    internal void SnapshotFrameServerHostMetrics(CanvasSwapChainPanel panel)
    {
        double dipW = panel.ActualWidth;
        double dipH = panel.ActualHeight;
        float rasterScale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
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
            LiquidGlassVideoFrameService.Instance.UpdateHostDisplayPixelWidth(pixelW);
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

        try { cts?.Cancel(); } catch { }
        try { wake?.Set(); } catch { }
        if (thread != null && thread.IsAlive && Thread.CurrentThread != thread)
        {
            try { thread.Join(400); } catch { }
        }
        try { wake?.Dispose(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    internal void SignalFrameServerRedraw(bool force = false)
    {
        if (force)
        {
            Interlocked.Exchange(ref _frameServerRedrawRequested, 1);
        }
        try { _frameServerRenderWakeEvent?.Set(); } catch { }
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
                    var dev = CanvasDevice.GetSharedDevice();
                    LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(dev);
                    bool wantHdr = _frameServerDesiredFormatOnUi == DirectXPixelFormat.R16G16B16A16Float &&
                                   LiquidGlassVideoFrameService.IsHdrFloatSupported(dev);
                    EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(panel, dev, wantHdr);
                }
                finally
                {
                    Monitor.Exit(_frameServerSwapChainLock);
                }
            }
            else
            {
                QueueConfigureFrameServerSwapChainOnUiThread();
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
        bool wantHdrScRgb)
    {
        double dipW = panel.ActualWidth;
        double dipH = panel.ActualHeight;
        if (dipW <= 1 || dipH <= 1 || !double.IsFinite(dipW) || !double.IsFinite(dipH))
        {
            return;
        }

        float rasterScale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
        float dpi = 96f * rasterScale;
        int targetPixelW = Math.Max(4, (int)Math.Round(dipW * rasterScale));
        int targetPixelH = Math.Max(4, (int)Math.Round(dipH * rasterScale));

        DirectXPixelFormat desiredFormat = wantHdrScRgb
            ? DirectXPixelFormat.R16G16B16A16Float
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;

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
            _frameServerSwapChainHdrScRgb = LiquidGlassVideoFrameService.TryConfigureSwapChainColorSpace(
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

            lock (_frameServerSwapChainLock)
            {
                if (!_frameServerPanelVisible || _isCleanedUp()) continue;

                int targetPixelW = Math.Max(4, (int)Math.Round(dipW * rasterScale));
                int targetPixelH = Math.Max(4, (int)Math.Round(dipH * rasterScale));
                float dpi = 96f * rasterScale;
                CanvasSwapChain? swapChainToPresent = null;

                try
                {
                    bool drew = LiquidGlassVideoFrameService.Instance.TryDrawLatestPresenterFrame(forceRedraw, frame =>
                    {
                        var sc = _frameServerVideoSwapChain;
                        var frameDevice = frame.Device;
                        if (frameDevice == null) return false;

                        bool wantHdrScRgb = frame.Format == DirectXPixelFormat.R16G16B16A16Float &&
                                            LiquidGlassVideoFrameService.IsHdrFloatSupported(frameDevice);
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
                            sc.ResizeBuffers((float)dipW, (float)dipH, dpi);
                            _frameServerSwapChainPixelW = targetPixelW;
                            _frameServerSwapChainPixelH = targetPixelH;
                            _frameServerSwapChainDpi = dpi;
                        }

                        var destRect = LiquidGlassVideoFrameService.ComputeVideoRenderRect(
                            dipW,
                            dipH,
                            frame.Size.Width,
                            frame.Size.Height,
                            stretch);

                        using (var ds = sc.CreateDrawingSession(Colors.Black))
                        {
                            if (destRect.Width > 0 && destRect.Height > 0 &&
                                double.IsFinite(destRect.Width) && double.IsFinite(destRect.Height))
                            {
                                ds.DrawImage(frame, destRect);
                            }
                        }

                        swapChainToPresent = sc;
                        return true;
                    });

                    if (drew && swapChainToPresent != null)
                    {
                        // Hardware VSync-paced flip (syncInterval=1) on the dedicated worker prevents 24p/60fps UI-thread judder.
                        swapChainToPresent.Present(1);
                    }
                }
                catch
                {
                    QueueResetFrameServerSwapChainOnUiThread();
                }
            }
        }
    }

    internal void SyncFrameServerVideoSurface()
    {
        _refreshFullscreenStateCaches();
        bool shouldShow = LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo
            && _isVideoPlaybackActive();

        if (!shouldShow)
        {
            _frameServerPanelVisible = false;
            if (_frameServerCanvasSubscribed)
            {
                LiquidGlassVideoFrameService.Instance.VideoPresenterFrameReady -= OnFrameServerVideoFrameUpdated;
                _frameServerCanvasSubscribed = false;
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
            _lastFrameServerHostPanel = null;
            LiquidGlassVideoFrameService.Instance.SetVideoHost(null, default);
            if (AppServices.Settings?.Current?.LiquidGlassRefraction != true)
            {
                LiquidGlassVideoFrameService.Instance.DisposeUiFrameOnUiThread();
            }
            return;
        }

        EnsureFrameServerSwapChainPanel();
        if (_frameServerSwapChainPanel == null) return;

        var globalPlayer = _getGlobalVideoPlayer();
        Panel? targetPanel = globalPlayer?.Parent as Panel;
        if (targetPanel != null)
        {
            if (!ReferenceEquals(_frameServerSwapChainPanel.Parent, targetPanel))
            {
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
        var stretch = _getVideoStretch();
        double hostW = _frameServerSwapChainPanel.ActualWidth > 1 ? _frameServerSwapChainPanel.ActualWidth : (targetPanel?.ActualWidth ?? 0);
        double hostH = _frameServerSwapChainPanel.ActualHeight > 1 ? _frameServerSwapChainPanel.ActualHeight : (targetPanel?.ActualHeight ?? 0);
        var (existingFrame, _) = LiquidGlassVideoFrameService.Instance.AcquireUiFrameAndVideoRect();
        Rect eagerRect = (hostW > 1 && hostH > 1 && existingFrame != null)
            ? LiquidGlassVideoFrameService.ComputeVideoRenderRect(hostW, hostH, existingFrame.Size.Width, existingFrame.Size.Height, stretch)
            : default;
        LiquidGlassVideoFrameService.Instance.SetVideoHost(_frameServerSwapChainPanel, eagerRect, stretch);

        EnsureFrameServerRenderThreadRunning();
        if (!_frameServerCanvasSubscribed)
        {
            LiquidGlassVideoFrameService.Instance.VideoPresenterFrameReady += OnFrameServerVideoFrameUpdated;
            _frameServerCanvasSubscribed = true;
        }

        _frameServerPanelVisible = true;
        SnapshotFrameServerHostMetrics(_frameServerSwapChainPanel);
        var dev = CanvasDevice.GetSharedDevice();
        LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(dev);
        bool wantHdr = LiquidGlassVideoFrameService.Instance.WillUseHdrFloatPipeline() &&
                       LiquidGlassVideoFrameService.IsHdrFloatSupported(dev);
        _frameServerDesiredFormatOnUi = wantHdr
            ? DirectXPixelFormat.R16G16B16A16Float
            : DirectXPixelFormat.B8G8R8A8UIntNormalized;

        if (Monitor.TryEnter(_frameServerSwapChainLock, 0))
        {
            try
            {
                EnsureOrResizeFrameServerSwapChainOnUiThreadLocked(_frameServerSwapChainPanel, dev, wantHdr);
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

    internal void SyncFrameServerVideoSurfaceFast()
    {
        _refreshFullscreenStateCaches();
        bool shouldShow = LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo
            && _isVideoPlaybackActive();
        Panel? currentTarget = _getGlobalVideoPlayer()?.Parent as Panel;

        if (shouldShow &&
            _frameServerSwapChainPanel != null &&
            _frameServerSwapChainPanel.Visibility == Visibility.Visible &&
            ReferenceEquals(currentTarget, _lastFrameServerHostPanel) &&
            ReferenceEquals(_frameServerSwapChainPanel.Parent, currentTarget))
        {
            var currentStretch = _getVideoStretch();
            bool stretchChanged;
            lock (_frameServerMetricsLock)
            {
                stretchChanged = currentStretch != _frameServerHostStretch;
                if (stretchChanged)
                {
                    _frameServerHostStretch = currentStretch;
                }
            }
            if (stretchChanged)
            {
                SignalFrameServerRedraw(force: true);
            }
            return;
        }

        if (!shouldShow && (_frameServerSwapChainPanel == null || _frameServerSwapChainPanel.Visibility == Visibility.Collapsed))
        {
            return;
        }

        SyncFrameServerVideoSurface();
    }

    internal void RenderFrameServerSwapChain()
    {
        var panel = _frameServerSwapChainPanel;
        if (panel == null || !panel.IsLoaded || panel.ActualWidth <= 1 || panel.ActualHeight <= 1)
        {
            return;
        }

        SnapshotFrameServerHostMetrics(panel);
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
    }

    private void OnFrameServerVideoFrameUpdated()
    {
        if (_frameServerPanelVisible)
        {
            try { _frameServerRenderWakeEvent?.Set(); } catch { }
        }
    }

    internal void DisposeFrameServerSwapChain()
    {
        lock (_frameServerSwapChainLock)
        {
            DisposeFrameServerSwapChainLocked();
        }
    }

    private void DisposeFrameServerSwapChainLocked()
    {
        if (_frameServerVideoSwapChain != null)
        {
            try { _frameServerVideoSwapChain.Dispose(); } catch { }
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
            LiquidGlassVideoFrameService.Instance.VideoPresenterFrameReady -= OnFrameServerVideoFrameUpdated;
            _frameServerCanvasSubscribed = false;
        }
        StopFrameServerRenderThread();
        if (_frameServerSwapChainPanel != null)
        {
            _frameServerSwapChainPanel.SwapChain = null;
            if (_frameServerSwapChainPanel.Parent is Panel parent)
            {
                try { parent.Children.Remove(_frameServerSwapChainPanel); } catch { }
            }
            _frameServerSwapChainPanel = null;
        }
        DisposeFrameServerSwapChain();
    }
}
