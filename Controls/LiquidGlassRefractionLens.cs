using System;
using System.IO;
using System.Numerics;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Renders single-pass HLSL Glassy Liquid Glass optical edge refraction, dispersion,
/// Gaussian frosted blur sharing, materialize transitions, and diagonal Fresnel specular highlights.
/// </summary>
public sealed class LiquidGlassRefractionLens : UserControl, LiquidGlassVideoFrameService.ILiquidGlassViewportObserver
{
    private static readonly byte[]? s_shaderBytes = LoadEmbeddedShaderBytes("LiquidGlass.cso");

    private CanvasControl? _canvas;
    private BorderEffect? _borderEffect;
    private Transform2DEffect? _transformEffect;
    private GaussianBlurEffect? _customBlurEffect;
    private CanvasDevice? _customBlurDevice;
    private CropEffect? _acrylicCropEffect;
    private ColorSourceEffect? _acrylicBlackEffect;
    private ColorSourceEffect? _acrylicTintColorEffect;
    private CompositeEffect? _acrylicBackdropCompositeEffect;
    private BlendEffect? _acrylicLuminosityEffect;
    private CrossFadeEffect? _acrylicCrossFadeEffect;
    private CropEffect? _acrylicOutputCropEffect;
    private PixelShaderEffect? _shaderEffect;
    private CanvasDevice? _shaderDevice;
    private ICanvasImage? _lastShaderSource1;
    private CanvasSolidColorBrush? _cachedSolidBrush;
    private CanvasDevice? _cachedSolidBrushDevice;
    private Color _cachedSolidBrushColor;
    private CanvasImageBrush? _cachedAcrylicImageBrush;
    private CanvasDevice? _cachedAcrylicImageBrushDevice;
    private CanvasLinearGradientBrush? _cachedFallbackWashBrush;
    private CanvasDevice? _cachedFallbackWashDevice;
    private bool _cachedWashIsLight;
    private bool _cachedWashIsUi;
    private float _cachedWashVeilDensity = -1f;
    private CanvasLinearGradientBrush? _cachedFallbackSheenBrush;
    private CanvasDevice? _cachedFallbackSheenDevice;
    private bool _cachedSheenIsLight;
    private float _cachedSheenFactor = -1f;
    private CanvasRadialGradientBrush? _cachedFallbackGlowBrush;
    private CanvasDevice? _cachedFallbackGlowDevice;
    private bool _cachedGlowIsLight;
    private float _cachedGlowSheen = -1f;
    private CanvasBitmap? _transparentPixel;
    private readonly CanvasGradientStop[] _washStops = new CanvasGradientStop[3];
    private readonly CanvasGradientStop[] _sheenStops = new CanvasGradientStop[4];
    private readonly CanvasGradientStop[] _glowStops = new CanvasGradientStop[3];
    private readonly CanvasGradientStop[] _topStripStops = new CanvasGradientStop[2];

    private CanvasGeometry? _asymmetricGeometry;
    private float _geomWidth;
    private float _geomHeight;
    private CornerRadius _geomCornerRadius;
    private ICanvasResourceCreator? _geomCreator;

    // ── Shader uniform dirty-tracking (P1 optimization) ────────────────────────────
    // Avoids redundant COM PropertySet writes when uniforms haven't changed between frames.
    // _uniformCacheShader forces a full uniform sync whenever a new PixelShaderEffect is created (init / device-lost).
    private PixelShaderEffect? _uniformCacheShader;
    private Vector2 _lastLensSize;
    private Vector2 _lastPointerPos = new(-1000f, -1000f);
    private Vector4 _lastCornerRadii;
    private Vector4 _lastBevelMask;
    private Vector4 _lastTintColor;
    private Vector4 _lastBackdropBounds;
    private float _lastRefractAmount = -1f;
    private float _lastPassThrough = -1f;
    private float _lastSheen = -1f;
    private float _lastMaterializeProgress = -1f;
    private float _lastIsLightUi = -1f;
    private float _lastIsVideoBackdrop = -1f;
    private float _lastHasPointer = -1f;
    private float _lastDpiScale = -1f;
    private float _lastTintStrength = -1f;
    private float _lastInteractivePulse = -1f;
    private float _lastHdrWhiteScale = -1f;
    private float _lastReadabilityLift = -1f;
    private float _lastCrystalMode = -1f;
    private float _lastFrostedMode = -1f;
    private int _lastMaxSamplerOffset = -1;

    private bool _isActive;
    private bool _isSubscribed;
    private bool _isRegisteredFrostedConsumer;
    private bool _isRegisteredUiConsumer;
    private bool _isRegisteredViewportObserver;
    private bool _autoActivateFullscreen;
    private bool _lastDrawnOverlappedVideo;
    private Point _lastScreenOrigin = new(-10000, -10000);
    private Point _cachedOriginInMainRoot;
    private bool _originCacheValid;
    private Vector2 _localPointer = new(-1000f, -1000f);
    private bool _hasPointerInside;
    private float _materializeProgress = 1.0f;
    private float _pressPulse;
    private long _lastAnimTickMs;
    private DispatcherQueueTimer? _effectAnimTimer;
    private Microsoft.UI.Windowing.AppWindow? _trackedPopupAppWindow;
    private DispatcherQueueTimer? _popupOriginRetryTimer;
    private int _popupOriginRetryCount;

    public double LensCornerRadius { get; set; } = 8.0;
    public CornerRadius? CustomCornerRadius { get; set; }
    public LensBevelEdges BevelEdges { get; set; } = LensBevelEdges.All;
    public bool IsTopEdgeStrip { get; set; }
    public bool UseSharedFrostedBackdrop { get; set; } = true;
    public bool IsNestedInGlassSurface { get; set; }
    public double BlurScale { get; set; } = 1.0;
    public double RefractionScale { get; set; } = 1.0;
    public double OpticalLiftStrength { get; set; } = 0.65;
    public LiquidGlassVariant Variant { get; set; } = LiquidGlassVariant.Regular;
    public Color SemanticTintColor { get; set; } = Colors.Transparent;
    public bool MaterializeOnActivate { get; set; }
    public double ReadabilityLift { get; set; } = 0.0;
    public double MinimumBlurRadiusDip { get; set; } = 0.0;
    public bool ForceDarkSmokedGlass { get; set; }

    internal static byte[]? LoadEmbeddedShaderBytes(string csoFileName)
    {
        try
        {
            var asm = typeof(LiquidGlassRefractionLens).Assembly;
            string exactName = $"LumiereMediaPlayer.Shaders.{csoFileName}";
            Stream? stream = asm.GetManifestResourceStream(exactName);
            if (stream == null)
            {
                foreach (string resName in asm.GetManifestResourceNames())
                {
                    if (resName.EndsWith(csoFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        stream = asm.GetManifestResourceStream(resName);
                        break;
                    }
                }
            }
            if (stream == null)
            {
                return null;
            }

            using (stream)
            {
                byte[] buffer = new byte[stream.Length];
                stream.ReadExactly(buffer);
                return buffer;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// When true (e.g. inside fullscreen MenuFlyout / Flyout presenter templates),
    /// activates synchronously on instantiation and load so the very first render pass refracts.
    /// </summary>
    public bool AutoActivateFullscreen
    {
        get => _autoActivateFullscreen;
        set
        {
            if (_autoActivateFullscreen == value) return;
            _autoActivateFullscreen = value;
            if (value)
            {
                SyncAutoActivationState();
            }
        }
    }

    public LiquidGlassRefractionLens()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Colors.Transparent);
        Visibility = Visibility.Collapsed;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    private void EnsureGlassyPipelineInitialized()
    {
        _borderEffect ??= new BorderEffect
        {
            ExtendX = CanvasEdgeBehavior.Clamp,
            ExtendY = CanvasEdgeBehavior.Clamp
        };
        _transformEffect ??= new Transform2DEffect
        {
            InterpolationMode = CanvasImageInterpolation.Linear
        };
        if (_canvas == null)
        {
            _canvas = new CanvasControl
            {
                UseSharedDevice = true,
                IsHitTestVisible = false,
                ClearColor = Colors.Transparent
            };
            _canvas.Draw -= OnCanvasDraw;
            _canvas.Draw += OnCanvasDraw;
            Content = _canvas;
        }
    }

    private static bool IsVideoActive() =>
        App.MainWindowInstance?.IsVideoPlaybackActive == true ||
        AppServices.PlaybackViewModel?.CurrentTrack?.IsVideo == true;

    private static bool ShouldAutoActivateFullscreen() =>
        ThemeHelper.IsFullscreenPresentationActive
            ? (IsVideoActive() && LiquidGlassVideoFrameService.EffectiveFullscreenScheme != Models.FullscreenControlsScheme.Transparent)
            : LiquidGlassUiBackdropService.Instance.IsThemeActive;

    private static LiquidGlassVariant ResolveEffectiveAutoVariant() =>
        ThemeHelper.IsFullscreenPresentationActive
            ? (LiquidGlassVideoFrameService.EffectiveFullscreenScheme == Models.FullscreenControlsScheme.Acrylic
                ? LiquidGlassVariant.Acrylic
                : LiquidGlassVariant.Clear)
            : LiquidGlassVariant.Regular;

    private void SyncAutoActivationState()
    {
        if (!_autoActivateFullscreen) return;
        bool active = ShouldAutoActivateFullscreen();
        if (active)
        {
            Variant = ResolveEffectiveAutoVariant();
            RefractionScale = Variant == LiquidGlassVariant.Acrylic ? 0.0 : 1.0;
        }
        SetActive(active);
    }

    public void SetActive(bool active)
    {
        if (_isActive == active)
        {
            if (active)
            {
                EnsureGlassyPipelineInitialized();
                if (Visibility != Visibility.Visible)
                {
                    Visibility = Visibility.Visible;
                }
                UpdateSubscription();
                if (IsLoaded)
                {
                    HookParentPointerTracking(attach: true);
                }
                LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
                _canvas?.Invalidate();
            }
            return;
        }

        _isActive = active;
        if (active)
        {
            EnsureGlassyPipelineInitialized();
        }
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubscription();
        HookParentPointerTracking(attach: active && IsLoaded);
        LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
        if (active)
        {
            if (MaterializeOnActivate && ThemeHelper.IsAnimationEnabled)
            {
                _materializeProgress = 0.08f;
                StartEffectAnimation();
            }
            else
            {
                _materializeProgress = 1.0f;
            }
            _canvas?.Invalidate();
        }
        else
        {
            try { _effectAnimTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _pressPulse = 0f;
            _materializeProgress = 1.0f;
        }
    }

    public void TriggerPressPulse()
    {
        if (!_isActive || !ThemeHelper.IsAnimationEnabled)
        {
            return;
        }
        _pressPulse = 1.0f;
        StartEffectAnimation();
        if (IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    private void StartEffectAnimation()
    {
        var dq = DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            _materializeProgress = 1.0f;
            _pressPulse = 0f;
            return;
        }

        _lastAnimTickMs = Environment.TickCount64;
        if (_effectAnimTimer == null)
        {
            _effectAnimTimer = dq.CreateTimer();
            _effectAnimTimer.Interval = TimeSpan.FromMilliseconds(16);
            _effectAnimTimer.IsRepeating = true;
            _effectAnimTimer.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                float dt = Math.Clamp((now - _lastAnimTickMs) / 1000f, 0.008f, 0.05f);
                _lastAnimTickMs = now;

                if (_materializeProgress < 1.0f)
                {
                    _materializeProgress = Math.Min(1.0f, _materializeProgress + dt / 0.165f);
                }
                if (_pressPulse > 0f)
                {
                    _pressPulse = Math.Max(0f, _pressPulse - dt / 0.22f);
                }

                if (_isActive && IsLoaded)
                {
                    _canvas?.Invalidate();
                }

                if (_materializeProgress >= 1.0f && _pressPulse <= 0.001f)
                {
                    _pressPulse = 0f;
                    _effectAnimTimer.Stop();
                }
            };
        }

        if (!_effectAnimTimer.IsRunning)
        {
            _effectAnimTimer.Start();
        }
    }

    public void Invalidate()
    {
        if (_isActive && IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    public void InvalidateOriginCache()
    {
        _originCacheValid = false;
    }

    public void UpdateLocalPointer(Point? localPoint)
    {
        if (localPoint.HasValue)
        {
            _localPointer = new Vector2((float)localPoint.Value.X, (float)localPoint.Value.Y);
            _hasPointerInside = true;
        }
        else
        {
            _hasPointerInside = false;
        }

        if (_isActive && IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _originCacheValid = false;
        if (_canvas != null)
        {
            _canvas.Draw -= OnCanvasDraw;
            _canvas.Draw += OnCanvasDraw;
        }
        SyncAutoActivationState();
        TryAttachPopupWindowTracking();
        UpdateSubscription();
        HookParentPointerTracking(attach: _isActive);
        LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
        if (_isActive)
        {
            _canvas?.Invalidate();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        try { _effectAnimTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        try { _popupOriginRetryTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        DetachPopupWindowTracking();
        _originCacheValid = false;
        HookParentPointerTracking(attach: false);
        if (_isRegisteredFrostedConsumer)
        {
            _isRegisteredFrostedConsumer = false;
            LiquidGlassVideoFrameService.Instance.DecrementFrostedConsumer();
        }
        if (_isRegisteredUiConsumer)
        {
            _isRegisteredUiConsumer = false;
            LiquidGlassUiBackdropService.Instance.DecrementUiConsumer();
        }
        if (_isRegisteredViewportObserver)
        {
            _isRegisteredViewportObserver = false;
            LiquidGlassVideoFrameService.Instance.UnregisterViewportObserver(this);
        }
        UpdateSubscription();
        if (_canvas != null)
        {
            _canvas.Draw -= OnCanvasDraw;
        }
        DisposeResources();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _originCacheValid = false;
        if (_isActive)
        {
            UpdateSubscription();
            LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
            _canvas?.Invalidate();
        }
    }

    private void OnEffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (!_isActive || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            _originCacheValid = false;
            return;
        }

        try
        {
            Point origin = ResolveLensOriginInMainRoot(LiquidGlassUiBackdropService.Instance.ResolveHost());
            _cachedOriginInMainRoot = origin;
            _originCacheValid = true;
            if (Math.Abs(origin.X - _lastScreenOrigin.X) > 0.5 ||
                Math.Abs(origin.Y - _lastScreenOrigin.Y) > 0.5)
            {
                _lastScreenOrigin = origin;
                LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
                _canvas?.Invalidate();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    bool LiquidGlassVideoFrameService.ILiquidGlassViewportObserver.TryGetRootBounds(out Rect boundsInRoot)
    {
        if (!_isActive || !IsLoaded || Visibility != Visibility.Visible || Opacity <= 0.001 ||
            ActualWidth <= 1 || ActualHeight <= 1)
        {
            boundsInRoot = default;
            return false;
        }

        try
        {
            Point origin = _originCacheValid
                ? _cachedOriginInMainRoot
                : ResolveOriginInMainRoot(this, LiquidGlassUiBackdropService.Instance.ResolveHost());
            _cachedOriginInMainRoot = origin;
            _originCacheValid = true;
            boundsInRoot = new Rect(origin.X, origin.Y, ActualWidth, ActualHeight);
            return true;
        }
        catch
        {
            boundsInRoot = default;
            return false;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    /// <summary>
    /// Computes this lens's top-left corner in MainWindow client DIPs.
    /// Windowed flyouts/menus live in separate popup island XamlRoots when ShouldConstrainToRootBounds is false,
    /// so we translate via OS screen pixel coordinates when XamlRoots differ.
    /// </summary>
    private void TryAttachPopupWindowTracking()
    {
        if (!_autoActivateFullscreen) return;
        try
        {
            var mainHost = LiquidGlassUiBackdropService.Instance.ResolveHost();
            if (mainHost == null || XamlRoot == null || mainHost.XamlRoot == null || ReferenceEquals(XamlRoot, mainHost.XamlRoot))
            {
                return;
            }
            var popupEnv = XamlRoot.ContentIslandEnvironment;
            if (popupEnv == null) return;
            var popupWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(popupEnv.AppWindowId);
            if (popupWindow == null || ReferenceEquals(_trackedPopupAppWindow, popupWindow)) return;
            DetachPopupWindowTracking();
            _trackedPopupAppWindow = popupWindow;
            _trackedPopupAppWindow.Changed += OnTrackedPopupAppWindowChanged;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void DetachPopupWindowTracking()
    {
        if (_trackedPopupAppWindow != null)
        {
            try { _trackedPopupAppWindow.Changed -= OnTrackedPopupAppWindowChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _trackedPopupAppWindow = null;
        }
    }

    private void OnTrackedPopupAppWindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if (!args.DidPositionChange && !args.DidSizeChange) return;
        _originCacheValid = false;
        if (_isActive && IsLoaded)
        {
            LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
            _canvas?.Invalidate();
        }
    }

    private void SchedulePopupOriginRetryIfZero(Point resolvedOrigin)
    {
        if (!_autoActivateFullscreen || Math.Abs(resolvedOrigin.X) >= 4.0 || Math.Abs(resolvedOrigin.Y) >= 4.0)
        {
            _popupOriginRetryCount = 0;
            try { _popupOriginRetryTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            return;
        }

        if (_popupOriginRetryCount >= 8)
        {
            return;
        }

        var dq = DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null) return;
        if (_popupOriginRetryTimer == null)
        {
            _popupOriginRetryTimer = dq.CreateTimer();
            _popupOriginRetryTimer.Interval = TimeSpan.FromMilliseconds(40);
            _popupOriginRetryTimer.IsRepeating = false;
            _popupOriginRetryTimer.Tick += (_, _) =>
            {
                if (!_isActive || !IsLoaded) return;
                _popupOriginRetryCount++;
                _originCacheValid = false;
                TryAttachPopupWindowTracking();
                _canvas?.Invalidate();
            };
        }
        if (!_popupOriginRetryTimer.IsRunning)
        {
            _popupOriginRetryTimer.Start();
        }
    }

    private Point ResolveLensOriginInMainRoot(FrameworkElement? mainHost) =>
        ResolveOriginInMainRoot(this, mainHost);

    internal static Point ResolveOriginInMainRoot(FrameworkElement element, FrameworkElement? mainHost)
    {
        UIElement? rootVisual = (mainHost != null &&
                                 element.XamlRoot != null &&
                                 mainHost.XamlRoot != null &&
                                 ReferenceEquals(element.XamlRoot, mainHost.XamlRoot))
            ? (App.MainWindowContent ?? mainHost.XamlRoot.Content)
            : null;
        Point localOrigin = element.TransformToVisual(rootVisual).TransformPoint(new Point(0, 0));
        if (mainHost == null || element.XamlRoot == null || mainHost.XamlRoot == null || ReferenceEquals(element.XamlRoot, mainHost.XamlRoot))
        {
            return localOrigin;
        }

        try
        {
            var popupEnv = element.XamlRoot.ContentIslandEnvironment;
            var mainWindow = App.MainWindowInstance;
            if (popupEnv != null && mainWindow != null)
            {
                var popupWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(popupEnv.AppWindowId);
                IntPtr hwnd = WindowHelper.GetWindowHandle(mainWindow);
                POINT clientZero = default;
                if (popupWindow != null && hwnd != IntPtr.Zero && ClientToScreen(hwnd, ref clientZero))
                {
                    double scale = mainHost.XamlRoot.RasterizationScale > 0 ? mainHost.XamlRoot.RasterizationScale : 1.0;
                    double dx = (popupWindow.Position.X - clientZero.X) / scale;
                    double dy = (popupWindow.Position.Y - clientZero.Y) / scale;
                    return new Point(dx + localOrigin.X, dy + localOrigin.Y);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return localOrigin;
    }

    private UIElement? _trackedPointerParent;
    private PointerEventHandler? _parentMovedHandler;
    private PointerEventHandler? _parentPressHandler;

    private void HookParentPointerTracking(bool attach)
    {
        if (!attach)
        {
            if (_trackedPointerParent != null)
            {
                try
                {
                    if (_parentMovedHandler != null)
                    {
                        _trackedPointerParent.RemoveHandler(UIElement.PointerMovedEvent, _parentMovedHandler);
                    }
                    _trackedPointerParent.PointerExited -= OnParentPointerExited;
                    if (_parentPressHandler != null)
                    {
                        _trackedPointerParent.RemoveHandler(UIElement.PointerPressedEvent, _parentPressHandler);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                _trackedPointerParent = null;
            }
            return;
        }

        if (_trackedPointerParent != null) return;
        if (Parent is UIElement parentEl)
        {
            _trackedPointerParent = parentEl;
            _parentMovedHandler ??= new PointerEventHandler(OnParentPointerMoved);
            parentEl.AddHandler(UIElement.PointerMovedEvent, _parentMovedHandler, true);
            parentEl.PointerExited += OnParentPointerExited;
            _parentPressHandler ??= new PointerEventHandler((_, _) => TriggerPressPulse());
            parentEl.AddHandler(UIElement.PointerPressedEvent, _parentPressHandler, true);
        }
    }

    private long _lastPointerInvalidateTicks;

    private void OnParentPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isActive || !IsLoaded) return;
        try
        {
            var pt = e.GetCurrentPoint(this).Position;
            if (_hasPointerInside)
            {
                float dx = (float)pt.X - _localPointer.X;
                float dy = (float)pt.Y - _localPointer.Y;
                long now = Environment.TickCount64;
                if ((dx * dx + dy * dy) < 2.25f && (now - _lastPointerInvalidateTicks) < 16)
                {
                    return;
                }
                _lastPointerInvalidateTicks = now;
            }
            UpdateLocalPointer(pt);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnParentPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hasPointerInside)
        {
            UpdateLocalPointer(null);
        }
    }

    private void UpdateSubscription()
    {
        bool shouldSubscribe = _isActive && IsLoaded;
        if (shouldSubscribe && !_isRegisteredFrostedConsumer)
        {
            _isRegisteredFrostedConsumer = true;
            LiquidGlassVideoFrameService.Instance.IncrementFrostedConsumer();
        }
        else if (!shouldSubscribe && _isRegisteredFrostedConsumer)
        {
            _isRegisteredFrostedConsumer = false;
            LiquidGlassVideoFrameService.Instance.DecrementFrostedConsumer();
        }

        if (shouldSubscribe && !_isRegisteredUiConsumer)
        {
            _isRegisteredUiConsumer = true;
            LiquidGlassUiBackdropService.Instance.IncrementUiConsumer();
        }
        else if (!shouldSubscribe && _isRegisteredUiConsumer)
        {
            _isRegisteredUiConsumer = false;
            LiquidGlassUiBackdropService.Instance.DecrementUiConsumer();
        }

        if (shouldSubscribe && !_isRegisteredViewportObserver)
        {
            _isRegisteredViewportObserver = true;
            LiquidGlassVideoFrameService.Instance.RegisterViewportObserver(this);
        }
        else if (!shouldSubscribe && _isRegisteredViewportObserver)
        {
            _isRegisteredViewportObserver = false;
            LiquidGlassVideoFrameService.Instance.UnregisterViewportObserver(this);
        }

        if (shouldSubscribe && !_isSubscribed)
        {
            LiquidGlassVideoFrameService.Instance.FrameUpdated += OnVideoFrameUpdated;
            LiquidGlassVideoFrameService.Instance.ParametersChanged += OnBackdropEnvironmentUpdated;
            LiquidGlassUiBackdropService.Instance.SnapshotUpdated += OnBackdropEnvironmentUpdated;
            LiquidGlassUiBackdropService.Instance.EnvironmentChanged += OnBackdropEnvironmentUpdated;
            _isSubscribed = true;
            if (!IsVideoActive() && LiquidGlassUiBackdropService.Instance.IsThemeActive)
            {
                LiquidGlassUiBackdropService.Instance.EnsureFreshCapture();
            }
        }
        else if (!shouldSubscribe && _isSubscribed)
        {
            LiquidGlassVideoFrameService.Instance.FrameUpdated -= OnVideoFrameUpdated;
            LiquidGlassVideoFrameService.Instance.ParametersChanged -= OnBackdropEnvironmentUpdated;
            LiquidGlassUiBackdropService.Instance.SnapshotUpdated -= OnBackdropEnvironmentUpdated;
            LiquidGlassUiBackdropService.Instance.EnvironmentChanged -= OnBackdropEnvironmentUpdated;
            _isSubscribed = false;
        }
    }

    private void OnVideoFrameUpdated()
    {
        var videoService = LiquidGlassVideoFrameService.Instance;
        if (!videoService.ShouldRenderFullscreenGlass)
        {
            return;
        }

        if (!_isActive || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        if (_originCacheValid &&
            !_lastDrawnOverlappedVideo &&
            !ThemeHelper.IsFullscreenPresentationActive &&
            !IsOverlappingRect(videoService.LastKnownVideoRectInRoot, _cachedOriginInMainRoot, (float)ActualWidth, (float)ActualHeight, 4.0))
        {
            return;
        }

        _canvas?.Invalidate();
    }

    private void OnBackdropEnvironmentUpdated()
    {
        if (!LiquidGlassVideoFrameService.Instance.ShouldRenderFullscreenGlass)
        {
            return;
        }

        if (_isActive && IsLoaded && ActualWidth > 0 && ActualHeight > 0)
        {
            _canvas?.Invalidate();
        }
    }

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!_isActive || !IsLoaded || Opacity <= 0.001 || sender.ActualWidth <= 1 || sender.ActualHeight <= 1 ||
            !double.IsFinite(sender.ActualWidth) || !double.IsFinite(sender.ActualHeight))
        {
            return;
        }

        if (_borderEffect == null || _transformEffect == null)
        {
            EnsureGlassyPipelineInitialized();
        }

        LiquidGlassVideoFrameService.EnsureD3D11MultithreadProtected(sender.Device);

        try
        {
            var videoService = LiquidGlassVideoFrameService.Instance;
            var activePreset = videoService.ActiveGlassyPreset;
            bool isCrystalPreset = activePreset == Models.GlassyStylePreset.Crystal;
            bool isFrostedPreset = activePreset == Models.GlassyStylePreset.Frosted;
            var eff = videoService.ResolveEffectiveParameters(Variant, RefractionScale, IsNestedInGlassSurface);
            if (eff.Variant == LiquidGlassVariant.Identity)
            {
                return;
            }

            float w = (float)sender.ActualWidth;
            float h = (float)sender.ActualHeight;
            float radius = IsTopEdgeStrip ? 0f : MathF.Min((float)LensCornerRadius, MathF.Min(w, h) * 0.5f);

            if (IsTopEdgeStrip)
            {
                DrawSimpleTopStrip(args.DrawingSession, w, h, eff.PassThrough, eff.Sheen);
                return;
            }

            if (Variant == LiquidGlassVariant.Acrylic)
            {
                DrawAcrylicSurface(sender, args.DrawingSession, w, h, radius);
                return;
            }

            bool sampleRaw = isCrystalPreset || !UseSharedFrostedBackdrop || BlurScale < 0.95 || !SystemAccentProvider.IsTransparencyEnabled;
            // Never reuse a potentially pre-placement cached origin for transient popup/flyout lenses
            // (AutoActivateFullscreen == true), since WinUI opens Flyouts at (0,0) before final placement.
            Point? cachedOrigin = (!_autoActivateFullscreen && _originCacheValid) ? _cachedOriginInMainRoot : null;
            AcquireBackdropForControl(this, w, h, sender, sampleRaw, useAcrylicBlur: false, out var sourceBitmap, out var sourceRectInRoot, out bool isUiBackdrop, out Point resolvedOrigin, cachedOrigin);
            if (_autoActivateFullscreen &&
                Math.Abs(resolvedOrigin.X) < 4.0 && Math.Abs(resolvedOrigin.Y) < 4.0 &&
                _originCacheValid &&
                (Math.Abs(_cachedOriginInMainRoot.X) >= 4.0 || Math.Abs(_cachedOriginInMainRoot.Y) >= 4.0))
            {
                resolvedOrigin = _cachedOriginInMainRoot;
            }
            if (!_originCacheValid || (_autoActivateFullscreen && resolvedOrigin != _cachedOriginInMainRoot))
            {
                _cachedOriginInMainRoot = resolvedOrigin;
                _originCacheValid = true;
            }
            if (_autoActivateFullscreen)
            {
                TryAttachPopupWindowTracking();
                SchedulePopupOriginRetryIfZero(resolvedOrigin);
            }

            bool isLightUi = isUiBackdrop &&
                (isCrystalPreset || !ForceDarkSmokedGlass) &&
                !ThemeHelper.IsFullscreenPresentationActive &&
                ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;

            var ds = args.DrawingSession;
            bool hasRealBackdrop = TryConfigureTransformForBackdrop(
                sender.Device,
                w,
                h,
                resolvedOrigin,
                sourceBitmap,
                sourceRectInRoot,
                _borderEffect!,
                _transformEffect!,
                ref _transparentPixel,
                out Vector4 backdropBounds);
            _lastDrawnOverlappedVideo = hasRealBackdrop && !isUiBackdrop;
            if (hasRealBackdrop)
            {
                _lastScreenOrigin = resolvedOrigin;
            }

            if (!EnsureShaderEffectInstance(sender.Device, s_shaderBytes, ref _shaderEffect, ref _shaderDevice))
            {
                DrawFallbackMeniscus(ds, sender, w, h, radius, isLightUi);
                return;
            }

            ICanvasImage glassInput = _transformEffect!;
            float baseBlur = isCrystalPreset ? 0f : eff.BlurRadius;
            double minBlurFloor = (!isCrystalPreset && hasRealBackdrop && SystemAccentProvider.IsTransparencyEnabled && (baseBlur > 0.05f || MinimumBlurRadiusDip > 0.05))
                ? MinimumBlurRadiusDip
                : 0.0;
            float effectiveTargetBlur = (float)Math.Clamp(
                Math.Max(BlurScale * baseBlur, minBlurFloor),
                0.0,
                LiquidGlassVideoFrameService.MaxPhysicalBlurRadius);
            bool useCustomBlurScale = !UseSharedFrostedBackdrop
                || Math.Abs(BlurScale - 1.0) > 0.05
                || effectiveTargetBlur > baseBlur + 0.05f;
            if (hasRealBackdrop && useCustomBlurScale && effectiveTargetBlur > 0.05f)
            {
                float blurAmount = sampleRaw
                    ? effectiveTargetBlur
                    : (effectiveTargetBlur > baseBlur ? MathF.Sqrt(MathF.Max(0f, (effectiveTargetBlur * effectiveTargetBlur) - (baseBlur * baseBlur))) : 0f);
                if (blurAmount > 0.1f)
                {
                    if (_customBlurEffect != null && !ReferenceEquals(_customBlurDevice, sender.Device))
                    {
                        DisposeEffect(ref _customBlurEffect);
                        _customBlurDevice = null;
                    }
                    _customBlurEffect ??= new GaussianBlurEffect
                    {
                        Optimization = EffectOptimization.Speed,
                        BorderMode = EffectBorderMode.Hard
                    };
                    _customBlurDevice = sender.Device;
                    _customBlurEffect.Source = _transformEffect!;
                    _customBlurEffect.BlurAmount = blurAmount;
                    glassInput = _customBlurEffect;
                }
            }

            CornerRadius corners = IsTopEdgeStrip
                ? new CornerRadius(0)
                : (CustomCornerRadius ?? new CornerRadius(radius));
            LensBevelEdges bevelEdges = IsTopEdgeStrip ? LensBevelEdges.TopOnly : BevelEdges;

            float minHalfDip = MathF.Min(w, h) * 0.5f;
            float dipScale = MathF.Max(0.5f, sender.Dpi / 96f);
            float refractNorm = hasRealBackdrop ? eff.RefractAmount : 0f;
            float crystalModeF = (isCrystalPreset && eff.RefractAmount > 0.001f && !IsTopEdgeStrip) ? 1f : 0f;
            float frostedModeF = (isFrostedPreset && SystemAccentProvider.IsTransparencyEnabled && !LiquidGlassVideoFrameService.IsHighContrastActive && !IsTopEdgeStrip) ? 1f : 0f;
            float maxExpectedDip = Math.Clamp(minHalfDip * (isCrystalPreset ? 0.42f : 0.38f), 2.5f, isCrystalPreset ? 18.5f : 14.5f) * refractNorm;
            int samplerCap = videoService.ActiveGpuProfile.MaxSamplerOffsetCap;
            int maxSamplerPx = Math.Clamp((int)MathF.Ceiling(maxExpectedDip * dipScale * 1.15f) + 6, 8, samplerCap);
            float liftStrength = IsTopEdgeStrip ? 0.18f : (float)Math.Clamp(OpticalLiftStrength, 0.0, 1.0);
            float readabilityLift = (IsTopEdgeStrip || isCrystalPreset) ? 0f : (float)Math.Clamp(ReadabilityLift, 0.0, 1.0);
            float hdrWhiteScale = (hasRealBackdrop && !isUiBackdrop)
                ? LiquidGlassVideoFrameService.ActiveHdrWhiteScaleForBitmap(sourceBitmap)
                : 0f;

            PixelShaderEffect shader = _shaderEffect!;
            bool forceWrite = !ReferenceEquals(_uniformCacheShader, shader);
            if (forceWrite)
            {
                _uniformCacheShader = shader;
                _lastShaderSource1 = null;
            }

            if (forceWrite || !ReferenceEquals(_lastShaderSource1, glassInput))
            {
                shader.Source1 = glassInput;
                shader.Source1Mapping = SamplerCoordinateMapping.Offset;
                shader.Source1Interpolation = CanvasImageInterpolation.Linear;
                shader.Source1BorderMode = EffectBorderMode.Hard;
                _lastShaderSource1 = glassInput;
            }
            if (forceWrite || maxSamplerPx != _lastMaxSamplerOffset)
            {
                shader.MaxSamplerOffset = maxSamplerPx;
                _lastMaxSamplerOffset = maxSamplerPx;
            }

            // ── Dirty-checked uniform writes — skip COM PropertySet calls when unchanged (P1) ──
            var props = shader.Properties;
            var lensSize = new Vector2(w, h);
            if (forceWrite || lensSize != _lastLensSize) { props["LensSize"] = lensSize; _lastLensSize = lensSize; }
            if (forceWrite || _localPointer != _lastPointerPos) { props["PointerPos"] = _localPointer; _lastPointerPos = _localPointer; }
            var cornerVec = new Vector4((float)corners.TopLeft, (float)corners.TopRight, (float)corners.BottomRight, (float)corners.BottomLeft);
            if (forceWrite || cornerVec != _lastCornerRadii) { props["CornerRadii"] = cornerVec; _lastCornerRadii = cornerVec; }
            var bevelVec = new Vector4(
                bevelEdges.HasFlag(LensBevelEdges.Left) ? 1f : 0f,
                bevelEdges.HasFlag(LensBevelEdges.Top) ? 1f : 0f,
                bevelEdges.HasFlag(LensBevelEdges.Right) ? 1f : 0f,
                bevelEdges.HasFlag(LensBevelEdges.Bottom) ? 1f : 0f);
            if (forceWrite || bevelVec != _lastBevelMask) { props["BevelMask"] = bevelVec; _lastBevelMask = bevelVec; }
            var tintVec = new Vector4(SemanticTintColor.R / 255f, SemanticTintColor.G / 255f, SemanticTintColor.B / 255f, SemanticTintColor.A / 255f);
            if (forceWrite || tintVec != _lastTintColor) { props["TintColor"] = tintVec; _lastTintColor = tintVec; }
            if (forceWrite || backdropBounds != _lastBackdropBounds) { props["BackdropBounds"] = backdropBounds; _lastBackdropBounds = backdropBounds; }
            if (forceWrite || refractNorm != _lastRefractAmount) { props["RefractAmount"] = refractNorm; _lastRefractAmount = refractNorm; }
            if (forceWrite || eff.PassThrough != _lastPassThrough) { props["PassThrough"] = eff.PassThrough; _lastPassThrough = eff.PassThrough; }
            if (forceWrite || eff.Sheen != _lastSheen) { props["Sheen"] = eff.Sheen; _lastSheen = eff.Sheen; }
            if (forceWrite || _materializeProgress != _lastMaterializeProgress) { props["MaterializeProgress"] = _materializeProgress; _lastMaterializeProgress = _materializeProgress; }
            float isLightUiF = isLightUi ? 1f : 0f;
            if (forceWrite || isLightUiF != _lastIsLightUi) { props["IsLightUi"] = isLightUiF; _lastIsLightUi = isLightUiF; }
            float isVideoF = (hasRealBackdrop && !isUiBackdrop) ? 1f : 0f;
            if (forceWrite || isVideoF != _lastIsVideoBackdrop) { props["IsVideoBackdrop"] = isVideoF; _lastIsVideoBackdrop = isVideoF; }
            float hasPointerF = (_hasPointerInside && eff.Sheen > 0.01f) ? 1f : 0f;
            if (forceWrite || hasPointerF != _lastHasPointer) { props["HasPointer"] = hasPointerF; _lastHasPointer = hasPointerF; }
            if (forceWrite || dipScale != _lastDpiScale) { props["DpiScale"] = dipScale; _lastDpiScale = dipScale; }
            if (forceWrite || liftStrength != _lastTintStrength) { props["TintStrength"] = liftStrength; _lastTintStrength = liftStrength; }
            if (forceWrite || _pressPulse != _lastInteractivePulse) { props["InteractivePulse"] = _pressPulse; _lastInteractivePulse = _pressPulse; }
            if (forceWrite || hdrWhiteScale != _lastHdrWhiteScale) { props["HdrWhiteScale"] = hdrWhiteScale; _lastHdrWhiteScale = hdrWhiteScale; }
            if (forceWrite || readabilityLift != _lastReadabilityLift) { props["ReadabilityLift"] = readabilityLift; _lastReadabilityLift = readabilityLift; }
            if (forceWrite || crystalModeF != _lastCrystalMode) { props["CrystalMode"] = crystalModeF; _lastCrystalMode = crystalModeF; }
            if (forceWrite || frostedModeF != _lastFrostedMode) { props["FrostedMode"] = frostedModeF; _lastFrostedMode = frostedModeF; }

            ds.DrawImage(shader, new Rect(0, 0, w, h), new Rect(0, 0, w, h));
        }
        catch
        {
            DisposeResources();
        }
    }

    private void DrawAcrylicSurface(CanvasControl sender, CanvasDrawingSession ds, float w, float h, float radius)
    {
        if (LiquidGlassVideoFrameService.IsHighContrastActive)
        {
            return;
        }

        if (!SystemAccentProvider.IsTransparencyEnabled)
        {
            var fallbackBrush = GetCachedSolidBrush(sender, ds, Color.FromArgb(238, 30, 30, 34));
            FillLensShape(ds, sender, w, h, radius, fallbackBrush);
            return;
        }

        Point? cachedOrigin = _originCacheValid ? _cachedOriginInMainRoot : null;
        AcquireBackdropForControl(
            this,
            w,
            h,
            sender,
            sampleRaw: false,
            useAcrylicBlur: true,
            out var sourceBitmap,
            out var sourceRectInRoot,
            out bool isUiBackdrop,
            out Point resolvedOrigin,
            cachedOrigin);
        if (!_originCacheValid)
        {
            _cachedOriginInMainRoot = resolvedOrigin;
            _originCacheValid = true;
        }

        bool hasRealBackdrop = TryConfigureTransformForBackdrop(
            sender.Device,
            w,
            h,
            resolvedOrigin,
            sourceBitmap,
            sourceRectInRoot,
            _borderEffect!,
            _transformEffect!,
            ref _transparentPixel,
            out Vector4 backdropBounds);
        _lastDrawnOverlappedVideo = hasRealBackdrop && !isUiBackdrop;

        if (hasRealBackdrop)
        {
            _lastScreenOrigin = resolvedOrigin;
        }
        else
        {
            var darkFallback = GetCachedSolidBrush(sender, ds, Color.FromArgb(210, 18, 18, 22));
            FillLensShape(ds, sender, w, h, radius, darkFallback);
            return;
        }

        if (!isUiBackdrop && LiquidGlassVideoFrameService.Instance.IsPrebakedAcrylicFrame(sourceBitmap))
        {
            float pCropX = Math.Clamp(backdropBounds.X, 0f, w);
            float pCropY = Math.Clamp(backdropBounds.Y, 0f, h);
            float pCropR = Math.Clamp(backdropBounds.Z, pCropX, w);
            float pCropB = Math.Clamp(backdropBounds.W, pCropY, h);
            if (pCropX <= 0.5f && pCropY <= 0.5f && pCropR >= w - 0.5f && pCropB >= h - 0.5f)
            {
                var prebakedBrush = GetCachedAcrylicImageBrush(sender, ds, _transformEffect!, w, h);
                FillLensShape(ds, sender, w, h, radius, prebakedBrush);
                return;
            }

            float pCropW = pCropR - pCropX;
            float pCropH = pCropB - pCropY;
            var letterboxBaseBrush = GetCachedSolidBrush(sender, ds, Color.FromArgb(255, 16, 16, 20));
            FillLensShape(ds, sender, w, h, radius, letterboxBaseBrush);
            if (pCropW > 0.5f && pCropH > 0.5f)
            {
                _acrylicCropEffect ??= new CropEffect { BorderMode = EffectBorderMode.Hard };
                _acrylicCropEffect.Source = _transformEffect!;
                _acrylicCropEffect.SourceRectangle = new Rect(pCropX, pCropY, pCropW, pCropH);
                var croppedPrebakedBrush = GetCachedAcrylicImageBrush(sender, ds, _acrylicCropEffect, w, h);
                FillLensShape(ds, sender, w, h, radius, croppedPrebakedBrush);
            }
            return;
        }

        float cropX = Math.Clamp(backdropBounds.X, 0f, w);
        float cropY = Math.Clamp(backdropBounds.Y, 0f, h);
        float cropR = Math.Clamp(backdropBounds.Z, cropX, w);
        float cropB = Math.Clamp(backdropBounds.W, cropY, h);
        float cropW = cropR - cropX;
        float cropH = cropB - cropY;

        if (cropW <= 0.5f || cropH <= 0.5f)
        {
            var darkFallback = GetCachedSolidBrush(sender, ds, Color.FromArgb(210, 18, 18, 22));
            FillLensShape(ds, sender, w, h, radius, darkFallback);
            return;
        }

        _acrylicCropEffect ??= new CropEffect { BorderMode = EffectBorderMode.Hard };
        _acrylicBlackEffect ??= new ColorSourceEffect { Color = Colors.Black };
        _acrylicTintColorEffect ??= new ColorSourceEffect { Color = Color.FromArgb(255, 18, 18, 22) };
        _acrylicBackdropCompositeEffect ??= new CompositeEffect { Mode = CanvasComposite.SourceOver };
        _acrylicLuminosityEffect ??= new BlendEffect { Mode = BlendEffectMode.Luminosity };
        _acrylicCrossFadeEffect ??= new CrossFadeEffect();

        _acrylicCropEffect.Source = _transformEffect!;
        _acrylicCropEffect.SourceRectangle = new Rect(cropX, cropY, cropW, cropH);

        _acrylicBackdropCompositeEffect.Sources.Clear();
        _acrylicBackdropCompositeEffect.Sources.Add(_acrylicBlackEffect);
        _acrylicBackdropCompositeEffect.Sources.Add(_acrylicCropEffect);

        // Replicate Windows 11 Dark Desktop Context Menu Acrylic:
        // 1) Blend luminosity (0.72) toward #121216 while preserving 100% of blurred video hue saturation
        // 2) Apply neutral 24% #121216 tint overlay
        _acrylicLuminosityEffect.Background = _acrylicBackdropCompositeEffect;
        _acrylicLuminosityEffect.Foreground = _acrylicTintColorEffect;

        _acrylicCrossFadeEffect.Source1 = _acrylicBackdropCompositeEffect;
        _acrylicCrossFadeEffect.Source2 = _acrylicLuminosityEffect;
        _acrylicCrossFadeEffect.CrossFade = 0.72f;

        _acrylicOutputCropEffect ??= new CropEffect { BorderMode = EffectBorderMode.Hard };
        _acrylicOutputCropEffect.Source = _acrylicCrossFadeEffect;
        _acrylicOutputCropEffect.SourceRectangle = new Rect(0, 0, w, h);

        var acrylicBrush = GetCachedAcrylicImageBrush(sender, ds, _acrylicOutputCropEffect, w, h);
        FillLensShape(ds, sender, w, h, radius, acrylicBrush);

        var tintOverlay = GetCachedSolidBrush(sender, ds, Color.FromArgb(62, 18, 18, 22));
        FillLensShape(ds, sender, w, h, radius, tintOverlay);
    }

    private CanvasSolidColorBrush GetCachedSolidBrush(CanvasControl sender, CanvasDrawingSession ds, Color color)
    {
        if (_cachedSolidBrush == null || !ReferenceEquals(_cachedSolidBrushDevice, sender.Device))
        {
            try { _cachedSolidBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _cachedSolidBrush = new CanvasSolidColorBrush(ds, color);
            _cachedSolidBrushDevice = sender.Device;
            _cachedSolidBrushColor = color;
        }
        else if (_cachedSolidBrushColor != color)
        {
            _cachedSolidBrush.Color = color;
            _cachedSolidBrushColor = color;
        }
        return _cachedSolidBrush;
    }

    private CanvasImageBrush GetCachedAcrylicImageBrush(CanvasControl sender, CanvasDrawingSession ds, ICanvasImage image, float w, float h)
    {
        if (_cachedAcrylicImageBrush == null || !ReferenceEquals(_cachedAcrylicImageBrushDevice, sender.Device))
        {
            try { _cachedAcrylicImageBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _cachedAcrylicImageBrush = new CanvasImageBrush(ds, image)
            {
                ExtendX = CanvasEdgeBehavior.Clamp,
                ExtendY = CanvasEdgeBehavior.Clamp,
                Interpolation = CanvasImageInterpolation.Linear,
                SourceRectangle = new Rect(0, 0, w, h)
            };
            _cachedAcrylicImageBrushDevice = sender.Device;
        }
        else
        {
            _cachedAcrylicImageBrush.Image = image;
            _cachedAcrylicImageBrush.SourceRectangle = new Rect(0, 0, w, h);
        }
        return _cachedAcrylicImageBrush;
    }

    internal static bool IsOverlappingRect(Rect rect, Point origin, float lensW, float lensH, double margin) =>
        LiquidGlassGeometry.IsRectOverlapping(
            rect.Left, rect.Top, rect.Width, rect.Height,
            origin.X, origin.Y, lensW, lensH, margin);

    internal static void AcquireBackdropForControl(
        FrameworkElement lensElement,
        float w,
        float h,
        CanvasControl sender,
        bool sampleRaw,
        out CanvasBitmap? sourceBitmap,
        out Rect sourceRectInRoot,
        out bool isUiBackdrop,
        out Point lensOrigin,
        Point? preResolvedOrigin = null)
        => AcquireBackdropForControl(
            lensElement, w, h, sender, sampleRaw, useAcrylicBlur: false,
            out sourceBitmap, out sourceRectInRoot, out isUiBackdrop, out lensOrigin, preResolvedOrigin);

    internal static void AcquireBackdropForControl(
        FrameworkElement lensElement,
        float w,
        float h,
        CanvasControl sender,
        bool sampleRaw,
        bool useAcrylicBlur,
        out CanvasBitmap? sourceBitmap,
        out Rect sourceRectInRoot,
        out bool isUiBackdrop,
        out Point lensOrigin,
        Point? preResolvedOrigin = null)
    {
        sourceBitmap = null;
        sourceRectInRoot = default;
        isUiBackdrop = false;

        try
        {
            lensOrigin = preResolvedOrigin ?? ResolveOriginInMainRoot(lensElement, LiquidGlassUiBackdropService.Instance.ResolveHost());
        }
        catch
        {
            lensOrigin = default;
            return;
        }

        Point origin = lensOrigin;
        var videoService = LiquidGlassVideoFrameService.Instance;
        var (rawVideoFrame, rawVideoRectInRoot) = videoService.AcquireUiFrameAndVideoRect();

        if (rawVideoFrame != null && IsOverlappingRect(rawVideoRectInRoot, origin, w, h, 2.0))
        {
            if (sampleRaw)
            {
                sourceBitmap = rawVideoFrame;
                sourceRectInRoot = rawVideoRectInRoot;
                return;
            }

            var (frostedVideoFrame, frostedVideoRectInRoot) = useAcrylicBlur
                ? videoService.AcquireAcrylicFrostedUiFrameAndVideoRect()
                : videoService.AcquireFrostedUiFrameAndVideoRect();

            if (frostedVideoFrame != null)
            {
                sourceBitmap = frostedVideoFrame;
                sourceRectInRoot = frostedVideoRectInRoot.Width > 1 ? frostedVideoRectInRoot : rawVideoRectInRoot;
                return;
            }

            sourceBitmap = rawVideoFrame;
            sourceRectInRoot = rawVideoRectInRoot;
            return;
        }

        if (LiquidGlassUiBackdropService.Instance.IsThemeActive)
        {
            isUiBackdrop = true;
            var (uiSnapshot, uiRectInRoot) = sampleRaw
                ? LiquidGlassUiBackdropService.Instance.AcquireUiSnapshotAndRect()
                : LiquidGlassUiBackdropService.Instance.AcquireFrostedUiSnapshotAndRect(sender);

            if (uiSnapshot != null && IsOverlappingRect(uiRectInRoot, origin, w, h, 4.0))
            {
                sourceBitmap = uiSnapshot;
                sourceRectInRoot = uiRectInRoot;
            }
            else if (uiSnapshot == null && !LiquidGlassUiBackdropService.Instance.IsInteractionActive && !IsVideoActive())
            {
                LiquidGlassUiBackdropService.Instance.EnsureFreshCapture();
            }
        }
    }

    internal static bool TryConfigureTransformForBackdrop(
        CanvasDevice device,
        float w,
        float h,
        Point resolvedOrigin,
        CanvasBitmap? sourceBitmap,
        Rect sourceRectInRoot,
        BorderEffect borderEffect,
        Transform2DEffect transformEffect,
        ref CanvasBitmap? transparentPixelSlot,
        out Vector4 backdropBounds)
    {
        bool hasRealBackdrop = false;
        backdropBounds = new Vector4(-10f, -10f, -5f, -5f);

        if (sourceBitmap != null &&
            ReferenceEquals(sourceBitmap.Device, device) &&
            sourceRectInRoot.Width > 1 && sourceRectInRoot.Height > 1 &&
            sourceBitmap.Size.Width > 1 && sourceBitmap.Size.Height > 1)
        {
            try
            {
                var srcSize = sourceBitmap.Size;
                float scaleX = (float)(sourceRectInRoot.Width / srcSize.Width);
                float scaleY = (float)(sourceRectInRoot.Height / srcSize.Height);
                float tx = (float)(sourceRectInRoot.X - resolvedOrigin.X);
                float ty = (float)(sourceRectInRoot.Y - resolvedOrigin.Y);

                if (float.IsFinite(scaleX) && float.IsFinite(scaleY) &&
                    scaleX > 0.001f && scaleY > 0.001f &&
                    float.IsFinite(tx) && float.IsFinite(ty))
                {
                    borderEffect.Source = sourceBitmap;
                    transformEffect.Source = borderEffect;
                    transformEffect.TransformMatrix = Matrix3x2.CreateScale(scaleX, scaleY) * Matrix3x2.CreateTranslation(tx, ty);
                    backdropBounds = new Vector4(tx, ty, tx + (float)sourceRectInRoot.Width, ty + (float)sourceRectInRoot.Height);
                    hasRealBackdrop = true;
                }
            }
            catch
            {
                hasRealBackdrop = false;
            }
        }

        if (!hasRealBackdrop)
        {
            CanvasBitmap fallbackTex = GetOrCreateTransparentPixel(device, ref transparentPixelSlot);
            borderEffect.Source = fallbackTex;
            transformEffect.Source = borderEffect;
            transformEffect.TransformMatrix = Matrix3x2.CreateScale(w, h);
        }

        return hasRealBackdrop;
    }

    internal static bool EnsureShaderEffectInstance(
        CanvasDevice device,
        byte[]? shaderBytes,
        ref PixelShaderEffect? shaderSlot,
        ref CanvasDevice? deviceSlot)
    {
        if (shaderBytes == null)
        {
            return false;
        }

        if (shaderSlot != null && ReferenceEquals(deviceSlot, device))
        {
            return true;
        }

        DisposeEffect(ref shaderSlot);
        deviceSlot = null;

        try
        {
            var effect = new PixelShaderEffect(shaderBytes)
            {
                Source1Mapping = SamplerCoordinateMapping.Offset,
                Source1Interpolation = CanvasImageInterpolation.Linear,
                Source1BorderMode = EffectBorderMode.Hard,
                MaxSamplerOffset = 36
            };
            if (!effect.IsSupported(device))
            {
                effect.Dispose();
                return false;
            }

            shaderSlot = effect;
            deviceSlot = device;
            return true;
        }
        catch
        {
            shaderSlot = null;
            deviceSlot = null;
            return false;
        }
    }

    internal static CanvasBitmap GetOrCreateTransparentPixel(CanvasDevice device, ref CanvasBitmap? transparentPixelSlot)
    {
        if (transparentPixelSlot != null && ReferenceEquals(transparentPixelSlot.Device, device))
        {
            return transparentPixelSlot;
        }

        try { transparentPixelSlot?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        transparentPixelSlot = CanvasBitmap.CreateFromBytes(
            device,
            new byte[] { 0, 0, 0, 0 },
            1,
            1,
            DirectXPixelFormat.B8G8R8A8UIntNormalized);
        return transparentPixelSlot;
    }

    private void DrawSurfaceWashAndSheen(
        CanvasDrawingSession ds,
        ICanvasResourceCreator creator,
        float w,
        float h,
        float radius,
        bool isLightUi,
        bool isUiBackdrop,
        float passThroughFactor,
        float sheenFactor)
    {
        float veilDensity = MathF.Pow(Math.Clamp(1.0f - passThroughFactor, 0f, 1f), 1.35f);
        if (IsNestedInGlassSurface)
        {
            veilDensity *= 0.45f;
        }

        if (veilDensity > 0.01f)
        {
            var device = creator.Device;
            if (_cachedFallbackWashBrush == null ||
                !ReferenceEquals(_cachedFallbackWashDevice, device) ||
                _cachedWashIsLight != isLightUi ||
                _cachedWashIsUi != isUiBackdrop ||
                MathF.Abs(_cachedWashVeilDensity - veilDensity) > 0.01f)
            {
                try { _cachedFallbackWashBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                if (isLightUi)
                {
                    _washStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(132f * veilDensity), 0, 190), 255, 255, 255) };
                    _washStops[1] = new CanvasGradientStop { Position = 0.42f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(94f * veilDensity), 0, 160), 244, 247, 255) };
                    _washStops[2] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(118f * veilDensity), 0, 180), 232, 238, 250) };
                }
                else if (isUiBackdrop)
                {
                    _washStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(90f * veilDensity), 0, 160), 26, 30, 42) };
                    _washStops[1] = new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(108f * veilDensity), 0, 180), 14, 16, 24) };
                    _washStops[2] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(132f * veilDensity), 0, 200), 10, 12, 18) };
                }
                else
                {
                    _washStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(96f * veilDensity), 0, 170), 18, 22, 32) };
                    _washStops[1] = new CanvasGradientStop { Position = 0.42f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(116f * veilDensity), 0, 190), 10, 12, 18) };
                    _washStops[2] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb((byte)Math.Clamp((int)MathF.Round(144f * veilDensity), 0, 210), 6, 8, 14) };
                }

                _cachedFallbackWashBrush = new CanvasLinearGradientBrush(ds, _washStops);
                _cachedFallbackWashDevice = device;
                _cachedWashIsLight = isLightUi;
                _cachedWashIsUi = isUiBackdrop;
                _cachedWashVeilDensity = veilDensity;
            }

            _cachedFallbackWashBrush.StartPoint = new Vector2(0, 0);
            _cachedFallbackWashBrush.EndPoint = new Vector2(0, h);
            FillLensShape(ds, creator, w, h, radius, _cachedFallbackWashBrush);
        }

        if (sheenFactor > 0.01f)
        {
            var device = creator.Device;
            if (_cachedFallbackSheenBrush == null ||
                !ReferenceEquals(_cachedFallbackSheenDevice, device) ||
                _cachedSheenIsLight != isLightUi ||
                MathF.Abs(_cachedSheenFactor - sheenFactor) > 0.01f)
            {
                try { _cachedFallbackSheenBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                float sheenCurve = MathF.Pow(sheenFactor, 0.85f);
                byte crestAlpha = (byte)Math.Clamp((int)MathF.Round((isLightUi ? 82f : 56f) * sheenCurve), 0, 128);
                byte midGlintAlpha = (byte)Math.Clamp((int)MathF.Round((isLightUi ? 16f : 12f) * sheenCurve), 0, 28);
                byte bellyAlpha = (byte)Math.Clamp((int)MathF.Round((isLightUi ? 28f : 18f) * sheenCurve), 0, 48);
                _sheenStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb(crestAlpha, 255, 255, 255) };
                _sheenStops[1] = new CanvasGradientStop { Position = 0.22f, Color = Color.FromArgb(midGlintAlpha, 255, 255, 255) };
                _sheenStops[2] = new CanvasGradientStop { Position = 0.84f, Color = Color.FromArgb(0, 255, 255, 255) };
                _sheenStops[3] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb(bellyAlpha, 255, 255, 255) };
                _cachedFallbackSheenBrush = new CanvasLinearGradientBrush(ds, _sheenStops);
                _cachedFallbackSheenDevice = device;
                _cachedSheenIsLight = isLightUi;
                _cachedSheenFactor = sheenFactor;
            }

            _cachedFallbackSheenBrush.StartPoint = new Vector2(0, 0);
            _cachedFallbackSheenBrush.EndPoint = new Vector2(0, h);
            FillLensShape(ds, creator, w, h, radius, _cachedFallbackSheenBrush);
        }

        if (_hasPointerInside && sheenFactor > 0.01f)
        {
            var device = creator.Device;
            if (_cachedFallbackGlowBrush == null ||
                !ReferenceEquals(_cachedFallbackGlowDevice, device) ||
                _cachedGlowIsLight != isLightUi ||
                MathF.Abs(_cachedGlowSheen - sheenFactor) > 0.01f)
            {
                try { _cachedFallbackGlowBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                float baseGlow = isLightUi ? 62f : 48f;
                byte glowAlpha = (byte)Math.Clamp((int)MathF.Round(baseGlow * sheenFactor), 0, 96);
                byte edgeAlpha = (byte)Math.Clamp((int)MathF.Round(16f * sheenFactor), 0, 28);
                _glowStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb(glowAlpha, 255, 255, 255) };
                _glowStops[1] = new CanvasGradientStop { Position = 0.55f, Color = Color.FromArgb(edgeAlpha, 255, 255, 255) };
                _glowStops[2] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb(0, 255, 255, 255) };
                _cachedFallbackGlowBrush = new CanvasRadialGradientBrush(ds, _glowStops);
                _cachedFallbackGlowDevice = device;
                _cachedGlowIsLight = isLightUi;
                _cachedGlowSheen = sheenFactor;
            }

            float spotRadius = MathF.Max(90f, MathF.Min(w, h) * 0.55f);
            _cachedFallbackGlowBrush.Center = _localPointer;
            _cachedFallbackGlowBrush.RadiusX = spotRadius;
            _cachedFallbackGlowBrush.RadiusY = spotRadius;
            FillLensShape(ds, creator, w, h, radius, _cachedFallbackGlowBrush);
        }
    }

    /// <summary>
    /// Fast 2-stop gradient path for top-edge divider/hairline strips, bypassing backdrop acquisition and full HLSL dispatch (P5).
    /// </summary>
    private void DrawSimpleTopStrip(CanvasDrawingSession ds, float w, float h, float passThroughFactor, float sheenFactor)
    {
        if (LiquidGlassVideoFrameService.IsHighContrastActive)
        {
            return;
        }

        bool isLightUi = !ThemeHelper.IsFullscreenPresentationActive &&
            ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
        float visibilityScale = MathF.Max(sheenFactor, (1.0f - passThroughFactor) * 0.65f);
        byte crestAlpha = (byte)Math.Clamp((int)MathF.Round((isLightUi ? 48f : 32f) * visibilityScale * _materializeProgress), 0, 72);
        if (crestAlpha == 0)
        {
            return;
        }

        _topStripStops[0] = new CanvasGradientStop { Position = 0.0f, Color = Color.FromArgb(crestAlpha, 255, 255, 255) };
        _topStripStops[1] = new CanvasGradientStop { Position = 1.0f, Color = Color.FromArgb(0, 255, 255, 255) };
        using var stripBrush = new CanvasLinearGradientBrush(ds, _topStripStops)
        {
            StartPoint = new Vector2(0f, 0f),
            EndPoint = new Vector2(0f, MathF.Max(1f, h))
        };
        ds.FillRectangle(0f, 0f, w, h, stripBrush);
    }

    private void DrawFallbackMeniscus(CanvasDrawingSession ds, CanvasControl canvas, float w, float h, float radius, bool isLightUi = false)
    {
        var videoService = LiquidGlassVideoFrameService.Instance;
        DrawSurfaceWashAndSheen(ds, canvas, w, h, radius, isLightUi, isUiBackdrop: true, videoService.PassThroughFactor, videoService.SheenFactor);
    }

    private void FillLensShape(CanvasDrawingSession ds, ICanvasResourceCreator creator, float w, float h, float uniformRadius, ICanvasBrush brush)
    {
        if (CustomCornerRadius is CornerRadius cr)
        {
            bool uniform = Math.Abs(cr.TopLeft - cr.TopRight) < 0.1 &&
                           Math.Abs(cr.TopLeft - cr.BottomRight) < 0.1 &&
                           Math.Abs(cr.TopLeft - cr.BottomLeft) < 0.1;
            if (!uniform)
            {
                EnsureAsymmetricGeometry(creator, w, h, cr);
                if (_asymmetricGeometry != null)
                {
                    ds.FillGeometry(_asymmetricGeometry, brush);
                    return;
                }
            }
            float r = MathF.Min((float)cr.TopLeft, MathF.Min(w, h) * 0.5f);
            ds.FillRoundedRectangle(0f, 0f, w, h, r, r, brush);
            return;
        }

        ds.FillRoundedRectangle(0f, 0f, w, h, uniformRadius, uniformRadius, brush);
    }

    private void EnsureAsymmetricGeometry(ICanvasResourceCreator creator, float w, float h, CornerRadius cr)
    {
        if (_asymmetricGeometry != null &&
            ReferenceEquals(_geomCreator, creator) &&
            MathF.Abs(_geomWidth - w) < 0.25f &&
            MathF.Abs(_geomHeight - h) < 0.25f &&
            _geomCornerRadius == cr)
        {
            return;
        }

        try { _asymmetricGeometry?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _asymmetricGeometry = null;

        float maxR = MathF.Min(w, h) * 0.5f;
        float tl = Math.Clamp((float)cr.TopLeft, 0f, maxR);
        float tr = Math.Clamp((float)cr.TopRight, 0f, maxR);
        float br = Math.Clamp((float)cr.BottomRight, 0f, maxR);
        float bl = Math.Clamp((float)cr.BottomLeft, 0f, maxR);

        using var builder = new CanvasPathBuilder(creator);
        builder.BeginFigure(tl, 0f);
        builder.AddLine(w - tr, 0f);
        if (tr > 0.1f)
        {
            builder.AddArc(new Vector2(w, tr), tr, tr, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        builder.AddLine(w, h - br);
        if (br > 0.1f)
        {
            builder.AddArc(new Vector2(w - br, h), br, br, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        builder.AddLine(bl, h);
        if (bl > 0.1f)
        {
            builder.AddArc(new Vector2(0f, h - bl), bl, bl, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        builder.AddLine(0f, tl);
        if (tl > 0.1f)
        {
            builder.AddArc(new Vector2(tl, 0f), tl, tl, 0f, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
        }
        builder.EndFigure(CanvasFigureLoop.Closed);

        _asymmetricGeometry = CanvasGeometry.CreatePath(builder);
        _geomWidth = w;
        _geomHeight = h;
        _geomCornerRadius = cr;
        _geomCreator = creator;
    }

    /// <summary>
    /// Generates a 2-channel Direct2D displacement map (Red = X, Green = Y, 128 = neutral)
    /// encoding Snell's-law curved rim refraction and subtle convex lens curvature.
    /// </summary>
    public static byte[] GenerateDisplacementMapBytes(int width, int height, float cornerRadius, bool topEdgeOnly) =>
        LiquidGlassGeometry.GenerateDisplacementMapBytes(width, height, cornerRadius, topEdgeOnly);

    private void DisposeResources()
    {
        try { _transparentPixel?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _transparentPixel = null;
        try { _asymmetricGeometry?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _asymmetricGeometry = null;
        _geomCreator = null;
        _uniformCacheShader = null;
        _lastShaderSource1 = null;
        _lastDrawnOverlappedVideo = false;

        try { _cachedSolidBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _cachedSolidBrush = null;
        _cachedSolidBrushDevice = null;

        if (_cachedAcrylicImageBrush != null)
        {
            try { _cachedAcrylicImageBrush.Image = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { _cachedAcrylicImageBrush.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _cachedAcrylicImageBrush = null;
        }
        _cachedAcrylicImageBrushDevice = null;

        try { _cachedFallbackWashBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _cachedFallbackWashBrush = null;
        _cachedFallbackWashDevice = null;
        _cachedWashVeilDensity = -1f;

        try { _cachedFallbackSheenBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _cachedFallbackSheenBrush = null;
        _cachedFallbackSheenDevice = null;
        _cachedSheenFactor = -1f;

        try { _cachedFallbackGlowBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _cachedFallbackGlowBrush = null;
        _cachedFallbackGlowDevice = null;
        _cachedGlowSheen = -1f;

        if (_transformEffect != null) _transformEffect.Source = null;
        DisposeEffect(ref _transformEffect);
        if (_borderEffect != null) _borderEffect.Source = null;
        DisposeEffect(ref _borderEffect);
        DisposeEffect(ref _shaderEffect);
        _shaderDevice = null;
        if (_customBlurEffect != null) _customBlurEffect.Source = null;
        DisposeEffect(ref _customBlurEffect);
        _customBlurDevice = null;
        if (_acrylicOutputCropEffect != null) _acrylicOutputCropEffect.Source = null;
        DisposeEffect(ref _acrylicOutputCropEffect);
        if (_acrylicCrossFadeEffect != null)
        {
            _acrylicCrossFadeEffect.Source1 = null;
            _acrylicCrossFadeEffect.Source2 = null;
        }
        DisposeEffect(ref _acrylicCrossFadeEffect);
        if (_acrylicLuminosityEffect != null)
        {
            _acrylicLuminosityEffect.Background = null;
            _acrylicLuminosityEffect.Foreground = null;
        }
        DisposeEffect(ref _acrylicLuminosityEffect);
        _acrylicBackdropCompositeEffect?.Sources.Clear();
        DisposeEffect(ref _acrylicBackdropCompositeEffect);
        DisposeEffect(ref _acrylicTintColorEffect);
        DisposeEffect(ref _acrylicBlackEffect);
        if (_acrylicCropEffect != null) _acrylicCropEffect.Source = null;
        DisposeEffect(ref _acrylicCropEffect);
    }

    private static void DisposeEffect<T>(ref T? effect) where T : class, IDisposable
    {
        if (effect != null)
        {
            try { effect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            effect = null;
        }
    }
}
