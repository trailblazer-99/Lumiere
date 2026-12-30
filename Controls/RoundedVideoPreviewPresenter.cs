using System;
using System.Threading;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Display;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Renders a <see cref="MediaPlayer"/> hover preview in frame-server mode onto a premultiplied-alpha
/// <see cref="CanvasSwapChainPanel"/> clipped inside GPU-anti-aliased rounded top corners so video
/// never bleeds past rounded card borders.
/// </summary>
internal sealed class RoundedVideoPreviewPresenter : IDisposable
{
    private const int MaxCopyWidthPx = 960;

    private readonly object _renderLock = new();
    private CanvasSwapChainPanel? _panel;
    private CanvasSwapChain? _swapChain;
    private CanvasRenderTarget? _frameTarget;
    private CanvasGeometry? _clipGeometry;
    private CanvasDevice? _clipDevice;
    private float _clipW;
    private float _clipH;
    private float _clipTopRadius;
    private int _swapChainPixelW;
    private int _swapChainPixelH;
    private float _swapChainDpi;

    private volatile bool _isActive;
    private volatile bool _hasFallbackTriggered;
    private float _topCornerRadius = 7f;
    private double _hostDipW;
    private double _hostDipH;
    private float _hostRasterScale = 1f;
    private MediaPlayer? _attachedPlayer;
    private int _firstFrameRaised;
    private long _sessionId;

    public bool IsUsingFallback => _hasFallbackTriggered;
    public bool HasRenderedFirstFrame => Volatile.Read(ref _firstFrameRaised) != 0;
    public event Action? FirstFrameRendered;
    public event Action? FallbackRequested;

    public void AttachPanel(CanvasSwapChainPanel panel)
    {
        if (ReferenceEquals(_panel, panel)) return;
        DetachPanel();
        _panel = panel;
        _panel.SizeChanged += OnPanelSizeChanged;
        _panel.Loaded += OnPanelLoaded;
        SnapshotPanelMetrics(panel);
    }

    public void SetTopCornerRadius(float radius)
    {
        float clamped = MathF.Max(0f, radius);
        if (MathF.Abs(Volatile.Read(ref _topCornerRadius) - clamped) < 0.1f)
        {
            return;
        }
        Volatile.Write(ref _topCornerRadius, clamped);
        RedrawLastFrame();
    }

    public void SetActive(bool active)
    {
        _isActive = active;
        if (!active)
        {
            Interlocked.Increment(ref _sessionId);
            Interlocked.Exchange(ref _firstFrameRaised, 0);
            ClearSwapChain();
        }
        else if (_panel != null)
        {
            SnapshotPanelMetrics(_panel);
        }
    }

    public void ResetForNewItem()
    {
        Interlocked.Increment(ref _sessionId);
        Interlocked.Exchange(ref _firstFrameRaised, 0);
        ClearSwapChain();
    }

    public bool TryAttachPlayer(MediaPlayer player)
    {
        if (_hasFallbackTriggered) return false;
        if (ReferenceEquals(_attachedPlayer, player)) return true;

        DetachPlayer();
        try
        {
            player.IsVideoFrameServerEnabled = true;
            player.VideoFrameAvailable -= OnVideoFrameAvailable;
            player.VideoFrameAvailable += OnVideoFrameAvailable;
            _attachedPlayer = player;
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            TriggerFallback();
            return false;
        }
    }

    public void DetachPlayer()
    {
        var existing = _attachedPlayer;
        _attachedPlayer = null;
        if (existing == null) return;
        try { existing.VideoFrameAvailable -= OnVideoFrameAvailable; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { existing.IsVideoFrameServerEnabled = false; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void TriggerFallback()
    {
        if (_hasFallbackTriggered) return;
        _hasFallbackTriggered = true;
        DetachPlayer();
        ClearSwapChain();
        FallbackRequested?.Invoke();
    }

    private void OnPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is CanvasSwapChainPanel panel)
        {
            SnapshotPanelMetrics(panel);
            EnsureSwapChainOnUiThread(panel);
        }
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is CanvasSwapChainPanel panel)
        {
            SnapshotPanelMetrics(panel);
            EnsureSwapChainOnUiThread(panel);
            RedrawLastFrame();
        }
    }

    private void SnapshotPanelMetrics(CanvasSwapChainPanel panel)
    {
        double w = panel.ActualWidth;
        double h = panel.ActualHeight;
        float scale = (float)Math.Clamp(panel.XamlRoot?.RasterizationScale ?? 1.0, 0.5, 4.0);
        lock (_renderLock)
        {
            if (w > 1 && double.IsFinite(w)) _hostDipW = w;
            if (h > 1 && double.IsFinite(h)) _hostDipH = h;
            _hostRasterScale = scale;
        }
    }

    public void EnsureSwapChainOnUiThread(CanvasSwapChainPanel? panel = null)
    {
        panel ??= _panel;
        if (panel == null || !panel.IsLoaded || panel.ActualWidth <= 1 || panel.ActualHeight <= 1 || _hasFallbackTriggered)
        {
            return;
        }

        SnapshotPanelMetrics(panel);
        if (!Monitor.TryEnter(_renderLock, 0)) return;
        try
        {
            float dipW = (float)_hostDipW;
            float dipH = (float)_hostDipH;
            float scale = _hostRasterScale;
            float dpi = 96f * scale;
            int pxW = Math.Max(4, (int)Math.Round(dipW * scale));
            int pxH = Math.Max(4, (int)Math.Round(dipH * scale));

            var device = LumenGraphicsDeviceProvider.GetDevice();
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);

            if (_swapChain == null || !ReferenceEquals(_swapChain.Device, device))
            {
                DisposeSwapChainResourcesLocked();
                _swapChain = new CanvasSwapChain(
                    device,
                    dipW,
                    dipH,
                    dpi,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    bufferCount: 2,
                    CanvasAlphaMode.Premultiplied);
                _swapChainPixelW = pxW;
                _swapChainPixelH = pxH;
                _swapChainDpi = dpi;
                panel.SwapChain = _swapChain;
            }
            else if (Math.Abs(_swapChainPixelW - pxW) > 1 ||
                     Math.Abs(_swapChainPixelH - pxH) > 1 ||
                     Math.Abs(_swapChainDpi - dpi) > 0.5f)
            {
                _swapChain.ResizeBuffers(dipW, dipH, dpi);
                _swapChainPixelW = pxW;
                _swapChainPixelH = pxH;
                _swapChainDpi = dpi;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            TriggerFallback();
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
    }

    private void OnVideoFrameAvailable(MediaPlayer sender, object args)
    {
        if (!_isActive || _hasFallbackTriggered || sender == null) return;

        long capturedSession = Volatile.Read(ref _sessionId);
        uint natW;
        uint natH;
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
        if (natW == 0 || natH == 0) return;

        int targetW = (int)natW;
        int targetH = (int)natH;
        if (targetW > MaxCopyWidthPx)
        {
            double s = (double)MaxCopyWidthPx / targetW;
            targetW = MaxCopyWidthPx;
            targetH = Math.Max(2, (int)Math.Round(targetH * s));
        }

        if (!Monitor.TryEnter(_renderLock, 0)) return;
        CanvasSwapChain? scToPresent = null;
        try
        {
            if (!_isActive || capturedSession != Volatile.Read(ref _sessionId)) return;
            var sc = _swapChain;
            if (sc == null || _hostDipW <= 1 || _hostDipH <= 1) return;

            var device = sc.Device;
            LumenVideoFrameService.EnsureD3D11MultithreadProtected(device);

            if (_frameTarget == null ||
                !ReferenceEquals(_frameTarget.Device, device) ||
                _frameTarget.SizeInPixels.Width != targetW ||
                _frameTarget.SizeInPixels.Height != targetH)
            {
                try { _frameTarget?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _frameTarget = new CanvasRenderTarget(
                    device,
                    targetW,
                    targetH,
                    96f,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    CanvasAlphaMode.Premultiplied);
            }

            sender.CopyFrameToVideoSurface(_frameTarget);
            DrawFrameLocked(sc, _frameTarget);
            scToPresent = sc;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            TriggerFallback();
            return;
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }

        if (scToPresent != null)
        {
            try { scToPresent.Present(0); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            if (Interlocked.CompareExchange(ref _firstFrameRaised, 1, 0) == 0)
            {
                try { FirstFrameRendered?.Invoke(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
        }
    }

    private void RedrawLastFrame()
    {
        if (!_isActive || _hasFallbackTriggered) return;
        if (!Monitor.TryEnter(_renderLock, 0)) return;
        CanvasSwapChain? scToPresent = null;
        try
        {
            if (_swapChain != null && _frameTarget != null && Volatile.Read(ref _firstFrameRaised) != 0)
            {
                DrawFrameLocked(_swapChain, _frameTarget);
                scToPresent = _swapChain;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
        if (scToPresent != null)
        {
            try { scToPresent.Present(0); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private void DrawFrameLocked(CanvasSwapChain sc, CanvasRenderTarget frame)
    {
        float dipW = (float)_hostDipW;
        float dipH = (float)_hostDipH;
        float scale = _hostRasterScale;
        float dpi = 96f * scale;
        int pxW = Math.Max(4, (int)Math.Round(dipW * scale));
        int pxH = Math.Max(4, (int)Math.Round(dipH * scale));

        if (Math.Abs(_swapChainPixelW - pxW) > 1 ||
            Math.Abs(_swapChainPixelH - pxH) > 1 ||
            Math.Abs(_swapChainDpi - dpi) > 0.5f)
        {
            sc.ResizeBuffers(dipW, dipH, dpi);
            _swapChainPixelW = pxW;
            _swapChainPixelH = pxH;
            _swapChainDpi = dpi;
        }

        float topR = MathF.Min(Volatile.Read(ref _topCornerRadius), MathF.Min(dipW * 0.5f, dipH * 0.5f));
        var dest = LumenGeometry.ComputeVideoRenderRect(
            dipW, dipH, frame.Size.Width, frame.Size.Height, LumenStretchMode.UniformToFill);
        var src = new Rect(0, 0, frame.Size.Width, frame.Size.Height);

        using var ds = sc.CreateDrawingSession(Colors.Transparent);
        CanvasActiveLayer? layer = null;
        try
        {
            if (topR > 0.25f)
            {
                EnsureTopRoundedGeometryLocked(sc.Device, dipW, dipH, topR);
                if (_clipGeometry != null)
                {
                    layer = ds.CreateLayer(1.0f, _clipGeometry);
                }
            }
            ds.DrawImage(frame, new Rect(dest.X, dest.Y, dest.Width, dest.Height), src, 1.0f, CanvasImageInterpolation.Linear);
        }
        finally
        {
            layer?.Dispose();
        }
    }

    private void EnsureTopRoundedGeometryLocked(ICanvasResourceCreator creator, float w, float h, float topR)
    {
        var dev = creator.Device;
        if (_clipGeometry != null &&
            ReferenceEquals(_clipDevice, dev) &&
            MathF.Abs(_clipW - w) <= 0.25f &&
            MathF.Abs(_clipH - h) <= 0.25f &&
            MathF.Abs(_clipTopRadius - topR) <= 0.1f)
        {
            return;
        }

        try { _clipGeometry?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _clipGeometry = CreateTopRoundedRectGeometry(creator, w, h, topR);
        _clipDevice = dev;
        _clipW = w;
        _clipH = h;
        _clipTopRadius = topR;
    }

    internal static CanvasGeometry CreateTopRoundedRectGeometry(ICanvasResourceCreator creator, float w, float h, float topRadius)
    {
        float r = Math.Clamp(topRadius, 0f, MathF.Min(w * 0.5f, h));
        using var pb = new CanvasPathBuilder(creator);
        pb.BeginFigure(r, 0f);
        pb.AddLine(w - r, 0f);
        if (r > 0.1f)
        {
            pb.AddArc(new System.Numerics.Vector2(w, r), r, r, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        pb.AddLine(w, h);
        pb.AddLine(0f, h);
        pb.AddLine(0f, r);
        if (r > 0.1f)
        {
            pb.AddArc(new System.Numerics.Vector2(r, 0f), r, r, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        pb.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(pb);
    }

    private void ClearSwapChain()
    {
        if (!Monitor.TryEnter(_renderLock, 0)) return;
        try
        {
            if (_swapChain != null)
            {
                using (var ds = _swapChain.CreateDrawingSession(Colors.Transparent)) { }
                _swapChain.Present(0);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
    }

    private void DetachPanel()
    {
        if (_panel == null) return;
        _panel.SizeChanged -= OnPanelSizeChanged;
        _panel.Loaded -= OnPanelLoaded;
        try { _panel.SwapChain = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _panel = null;
    }

    private void DisposeSwapChainResourcesLocked()
    {
        if (_clipGeometry != null)
        {
            try { _clipGeometry.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _clipGeometry = null;
            _clipDevice = null;
            _clipW = 0f;
            _clipH = 0f;
            _clipTopRadius = 0f;
        }
        if (_frameTarget != null)
        {
            try { _frameTarget.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _frameTarget = null;
        }
        if (_swapChain != null)
        {
            try { _swapChain.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _swapChain = null;
        }
        _swapChainPixelW = 0;
        _swapChainPixelH = 0;
        _swapChainDpi = 0f;
    }

    public void Dispose()
    {
        _isActive = false;
        DetachPlayer();
        DetachPanel();
        lock (_renderLock)
        {
            DisposeSwapChainResourcesLocked();
        }
    }
}
