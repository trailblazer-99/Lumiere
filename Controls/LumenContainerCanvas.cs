using System;
using System.Collections.Generic;
using System.Numerics;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace LumiereMediaPlayer.Controls;

public readonly record struct ClusterSlotConfig(
    FrameworkElement Element,
    double CornerRadius,
    double SemanticTintWeight = 0.0);

/// <summary>
/// Lumen GlassEffectContainer equivalent: renders up to 10 sibling circular/capsule Lumen
/// elements inside one CanvasControl swapchain and one HLSL draw pass, supporting shared backdrop
/// sampling, polynomial smin bridging, materialize reveal, and radiant container-wide illumination.
/// </summary>
public sealed class LumenContainerCanvas : UserControl, LumenVideoFrameService.ILumenViewportObserver
{
    public const int MaxClusterShapes = 10;

    private static readonly byte[]? s_clusterShaderBytes =
        LumenRefractionLens.LoadEmbeddedShaderBytes("LumenCluster.cso");
    private static readonly string[] s_rectPropNames =
        { "ShapeRect0", "ShapeRect1", "ShapeRect2", "ShapeRect3", "ShapeRect4", "ShapeRect5", "ShapeRect6", "ShapeRect7", "ShapeRect8", "ShapeRect9" };
    private static readonly string[] s_metaPropNames =
        { "ShapeMeta0", "ShapeMeta1", "ShapeMeta2", "ShapeMeta3", "ShapeMeta4", "ShapeMeta5", "ShapeMeta6", "ShapeMeta7", "ShapeMeta8", "ShapeMeta9" };

    private CanvasControl? _canvas;
    private BorderEffect? _borderEffect;
    private Transform2DEffect? _transformEffect;
    private BorderEffect? _desktopBorderEffect;
    private Transform2DEffect? _desktopTransformEffect;
    private CompositeEffect? _desktopCompositeEffect;
    private PixelShaderEffect? _shaderEffect;
    private CanvasDevice? _shaderDevice;
    private CanvasBitmap? _transparentPixel;
    private CanvasSolidColorBrush? _fallbackBrush;
    private CanvasDevice? _fallbackBrushDevice;
    private Color _fallbackBrushColor;
    private static int s_perfClusterDrawCount;
    private static long s_perfClusterDrawTotalUs;
    private static long s_perfClusterDrawLastLogTicks;

    // ── Shader uniform & slot dirty-tracking (P2 optimization) ─────────────────────
    private PixelShaderEffect? _uniformCacheShader;
    private ICanvasImage? _lastShaderSource1;
    private readonly Vector4[] _lastShapeRects = new Vector4[MaxClusterShapes];
    private readonly Vector4[] _lastShapeMetas = new Vector4[MaxClusterShapes];
    private readonly Vector4[] _cachedSlotRects = new Vector4[MaxClusterShapes];
    private readonly float[] _cachedSlotCornerRadii = new float[MaxClusterShapes];
    private readonly bool[] _cachedSlotVisible = new bool[MaxClusterShapes];
    private bool _slotTransformsDirty = true;
    private float _cachedSlotDipScale = -1f;
    private bool _lastDrawnOverlappedVideo;
    private Vector4 _lastClusterViewport;
    private Vector4 _lastBackdropBounds;
    private Vector4 _lastAccentTintColor;
    private Vector2 _lastPointerPos;
    private float _lastHasPointer;
    private float _lastDpiScale;
    private float _lastMaterializeProgress;
    private float _lastIsLightUi;
    private float _lastHdrWhiteScale = -1f;
    private float _lastCrystalMode = -1f;
    private int _lastMaxSamplerOffset = -1;

    private Point _cachedOriginInMainRoot;
    private bool _originCacheValid;

    private readonly List<ClusterSlotConfig> _slots = new();
    private readonly float[] _slotPulses = new float[MaxClusterShapes];
    private readonly Dictionary<FrameworkElement, long> _visibilityCallbackTokens = new();
    private FrameworkElement? _pointerScope;
    private PointerEventHandler? _slotPressHandler;
    private PointerEventHandler? _slotHoverSyncHandler;

    private bool _isActive;
    private bool _isSubscribed;
    private bool _isRegisteredFrostedConsumer;
    private bool _isRegisteredUiConsumer;
    private bool _isRegisteredViewportObserver;
    private Vector2 _localPointer = new(-1000f, -1000f);
    private bool _hasPointerInside;
    private float _materializeProgress = 1.0f;
    private long _lastAnimTickMs;
    private long _hoverSyncUntilMs;
    private long _lastInvalidatedVideoFrameVersion = -1;
    private DispatcherQueueTimer? _animTimer;

    private bool _useCircularSlots;

    public LumenVariant Variant { get; set; } = LumenVariant.Regular;
    public bool UseCircularSlots
    {
        get => _useCircularSlots;
        set
        {
            if (_useCircularSlots == value) return;
            _useCircularSlots = value;
            _slotTransformsDirty = true;
        }
    }
    public double MergeSpacing { get; set; } = 5.0;
    public double RefractionScale { get; set; } = 1.0;
    public double OpticalLiftStrength { get; set; } = 0.72;
    public Color SemanticAccentTint { get; set; } = Colors.Transparent;
    public bool MaterializeOnActivate { get; set; }
    public double ReadabilityLift { get; set; } = 0.0;
    public double MinimumBlurRadiusDip { get; set; } = 0.0;

    public LumenContainerCanvas()
    {
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Colors.Transparent);
        Visibility = Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            _originCacheValid = false;
            _slotTransformsDirty = true;
            if (_canvas != null)
            {
                _canvas.Draw -= OnCanvasDraw;
                _canvas.Draw += OnCanvasDraw;
            }
            HookScopePointerTracking(attach: _isActive);
            if (_isActive)
            {
                RehookTrackedElements();
            }
            UpdateSubscription();
            LumenVideoFrameService.Instance.NotifyObserverGeometryChanged();
            if (_isActive)
            {
                _canvas?.Invalidate();
            }
        };
        Unloaded += (_, _) =>
        {
            try { _animTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _originCacheValid = false;
            _slotTransformsDirty = true;
            HookScopePointerTracking(attach: false);
            UnhookTrackedElements();
            if (_isRegisteredFrostedConsumer)
            {
                _isRegisteredFrostedConsumer = false;
                LumenVideoFrameService.Instance.DecrementFrostedConsumer();
            }
            if (_isRegisteredUiConsumer)
            {
                _isRegisteredUiConsumer = false;
                LumenUiBackdropService.Instance.DecrementUiConsumer();
            }
            if (_isRegisteredViewportObserver)
            {
                _isRegisteredViewportObserver = false;
                LumenVideoFrameService.Instance.UnregisterViewportObserver(this);
            }
            UpdateSubscription();
            if (_canvas != null)
            {
                _canvas.Draw -= OnCanvasDraw;
            }
            DisposeResources();
        };
        SizeChanged += (_, _) =>
        {
            _originCacheValid = false;
            _slotTransformsDirty = true;
            if (_isActive)
            {
                LumenVideoFrameService.Instance.NotifyObserverGeometryChanged();
                _canvas?.Invalidate();
            }
        };
        EffectiveViewportChanged += (_, _) =>
        {
            _originCacheValid = false;
            _slotTransformsDirty = true;
            if (_isActive && IsLoaded)
            {
                LumenVideoFrameService.Instance.NotifyObserverGeometryChanged();
            }
        };
    }

    private void EnsureLumenPipelineInitialized()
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
            var win2dDevice = LumenGraphicsDeviceProvider.GetDevice();
            bool useShared = LumenGraphicsDeviceProvider.IsSharedDevice(win2dDevice);
            _canvas = new CanvasControl
            {
                UseSharedDevice = useShared,
                IsHitTestVisible = false,
                ClearColor = Colors.Transparent
            };
            if (!useShared)
            {
                _canvas.CustomDevice = win2dDevice;
            }
            _canvas.Draw -= OnCanvasDraw;
            _canvas.Draw += OnCanvasDraw;
            Content = _canvas;
        }
    }

    public void AttachScope(FrameworkElement? pointerScope, IReadOnlyList<ClusterSlotConfig> slots)
    {
        HookScopePointerTracking(attach: false);
        UnhookTrackedElements();

        _pointerScope = pointerScope;
        _slots.Clear();
        Array.Clear(_slotPulses, 0, _slotPulses.Length);

        int count = Math.Min(slots.Count, MaxClusterShapes);
        _slotPressHandler ??= new PointerEventHandler(OnTrackedElementPointerPressed);
        _slotHoverSyncHandler ??= new PointerEventHandler(OnTrackedElementHoverChanged);
        for (int i = 0; i < count; i++)
        {
            var cfg = slots[i];
            if (cfg.Element == null) continue;
            _slots.Add(cfg);
            if (_isActive && IsLoaded)
            {
                cfg.Element.SizeChanged += OnSlotLayoutChanged;
                cfg.Element.AddHandler(UIElement.PointerPressedEvent, _slotPressHandler, true);
                cfg.Element.AddHandler(UIElement.PointerEnteredEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerExitedEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerReleasedEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerCanceledEvent, _slotHoverSyncHandler, true);
                long token = cfg.Element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnSlotVisibilityChanged);
                _visibilityCallbackTokens[cfg.Element] = token;
            }
        }

        if (_isActive && IsLoaded)
        {
            HookScopePointerTracking(attach: true);
            _canvas?.Invalidate();
        }
    }

    public void SetActive(bool active)
    {
        if (_isActive == active)
        {
            if (active)
            {
                EnsureLumenPipelineInitialized();
                if (Visibility != Visibility.Visible)
                {
                    Visibility = Visibility.Visible;
                }
                UpdateSubscription();
                if (IsLoaded)
                {
                    HookScopePointerTracking(attach: true);
                    RehookTrackedElements();
                }
                LumenVideoFrameService.Instance.NotifyObserverGeometryChanged();
                _canvas?.Invalidate();
            }
            return;
        }

        _isActive = active;
        if (active)
        {
            EnsureLumenPipelineInitialized();
        }
        Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubscription();
        HookScopePointerTracking(attach: active && IsLoaded);
        LumenVideoFrameService.Instance.NotifyObserverGeometryChanged();
        if (active)
        {
            RehookTrackedElements();
        }
        else
        {
            UnhookTrackedElements();
        }

        if (active)
        {
            if (MaterializeOnActivate && ThemeHelper.IsAnimationEnabled)
            {
                _materializeProgress = 0.08f;
                StartAnimationTimer();
            }
            else
            {
                _materializeProgress = 1.0f;
            }
            _canvas?.Invalidate();
        }
        else
        {
            try { _animTimer?.Stop(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            Array.Clear(_slotPulses, 0, _slotPulses.Length);
            _materializeProgress = 1.0f;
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
        _slotTransformsDirty = true;
    }

    public void TriggerSlotPulse(FrameworkElement target)
    {
        if (!_isActive || !ThemeHelper.IsAnimationEnabled)
        {
            return;
        }

        for (int i = 0; i < _slots.Count; i++)
        {
            if (ReferenceEquals(_slots[i].Element, target))
            {
                _slotPulses[i] = 1.0f;
                StartAnimationTimer();
                if (IsLoaded)
                {
                    _canvas?.Invalidate();
                }
                break;
            }
        }
    }

    private void OnTrackedElementPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            TriggerSlotPulse(fe);
        }
        NotifyHoverSpringWindow();
    }

    private void OnTrackedElementHoverChanged(object sender, PointerRoutedEventArgs e)
    {
        NotifyHoverSpringWindow();
    }

    private void NotifyHoverSpringWindow()
    {
        if (!_isActive || !ThemeHelper.IsAnimationEnabled)
        {
            return;
        }
        _hoverSyncUntilMs = Environment.TickCount64 + 280;
        StartAnimationTimer();
        if (IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    private void OnSlotLayoutChanged(object sender, SizeChangedEventArgs e)
    {
        _slotTransformsDirty = true;
        if (_isActive && IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    private void OnSlotVisibilityChanged(DependencyObject sender, DependencyProperty dp)
    {
        _slotTransformsDirty = true;
        if (_isActive && IsLoaded)
        {
            _canvas?.Invalidate();
        }
    }

    private void HookScopePointerTracking(bool attach)
    {
        if (!attach)
        {
            if (_pointerScope != null)
            {
                try
                {
                    _pointerScope.PointerMoved -= OnScopePointerMoved;
                    _pointerScope.PointerExited -= OnScopePointerExited;
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            return;
        }

        if (_pointerScope != null)
        {
            _pointerScope.PointerMoved -= OnScopePointerMoved;
            _pointerScope.PointerMoved += OnScopePointerMoved;
            _pointerScope.PointerExited -= OnScopePointerExited;
            _pointerScope.PointerExited += OnScopePointerExited;
        }
    }

    private void RehookTrackedElements()
    {
        UnhookTrackedElements();
        _slotTransformsDirty = true;
        _slotPressHandler ??= new PointerEventHandler(OnTrackedElementPointerPressed);
        _slotHoverSyncHandler ??= new PointerEventHandler(OnTrackedElementHoverChanged);
        foreach (var cfg in _slots)
        {
            try
            {
                cfg.Element.SizeChanged += OnSlotLayoutChanged;
                cfg.Element.AddHandler(UIElement.PointerPressedEvent, _slotPressHandler, true);
                cfg.Element.AddHandler(UIElement.PointerEnteredEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerExitedEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerReleasedEvent, _slotHoverSyncHandler, true);
                cfg.Element.AddHandler(UIElement.PointerCanceledEvent, _slotHoverSyncHandler, true);
                long token = cfg.Element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, OnSlotVisibilityChanged);
                _visibilityCallbackTokens[cfg.Element] = token;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private void UnhookTrackedElements()
    {
        foreach (var cfg in _slots)
        {
            try
            {
                cfg.Element.SizeChanged -= OnSlotLayoutChanged;
                if (_slotPressHandler != null)
                {
                    cfg.Element.RemoveHandler(UIElement.PointerPressedEvent, _slotPressHandler);
                }
                if (_slotHoverSyncHandler != null)
                {
                    cfg.Element.RemoveHandler(UIElement.PointerEnteredEvent, _slotHoverSyncHandler);
                    cfg.Element.RemoveHandler(UIElement.PointerExitedEvent, _slotHoverSyncHandler);
                    cfg.Element.RemoveHandler(UIElement.PointerReleasedEvent, _slotHoverSyncHandler);
                    cfg.Element.RemoveHandler(UIElement.PointerCanceledEvent, _slotHoverSyncHandler);
                }
                if (_visibilityCallbackTokens.TryGetValue(cfg.Element, out long token))
                {
                    cfg.Element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        _visibilityCallbackTokens.Clear();
    }

    private long _lastScopePointerInvalidateTicks;

    private void OnScopePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isActive || !IsLoaded) return;
        try
        {
            Point pt = e.GetCurrentPoint(this).Position;
            float px = (float)pt.X;
            float py = (float)pt.Y;
            if (_hasPointerInside)
            {
                float dx = px - _localPointer.X;
                float dy = py - _localPointer.Y;
                long now = Environment.TickCount64;
                if (!LumenGeometry.ShouldAllowPointerMoveInvalidate(dx, dy, now - _lastScopePointerInvalidateTicks))
                {
                    return;
                }
                _lastScopePointerInvalidateTicks = now;
            }
            else
            {
                _lastScopePointerInvalidateTicks = Environment.TickCount64;
            }
            _localPointer = new Vector2(px, py);
            _hasPointerInside = true;
            _canvas?.Invalidate();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private void OnScopePointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hasPointerInside)
        {
            _hasPointerInside = false;
            _canvas?.Invalidate();
        }
    }

    private void StartAnimationTimer()
    {
        var dq = DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (dq == null)
        {
            _materializeProgress = 1.0f;
            Array.Clear(_slotPulses, 0, _slotPulses.Length);
            return;
        }

        _lastAnimTickMs = Environment.TickCount64;
        if (_animTimer == null)
        {
            _animTimer = dq.CreateTimer();
            _animTimer.Interval = TimeSpan.FromMilliseconds(16);
            _animTimer.IsRepeating = true;
            _animTimer.Tick += (_, _) =>
            {
                long now = Environment.TickCount64;
                float dt = Math.Clamp((now - _lastAnimTickMs) / 1000f, 0.008f, 0.05f);
                _lastAnimTickMs = now;

                bool anyActive = false;
                bool anyChanged = false;
                if (_materializeProgress < 1.0f)
                {
                    float nextMat = Math.Min(1.0f, _materializeProgress + dt / 0.165f);
                    if (nextMat != _materializeProgress)
                    {
                        _materializeProgress = nextMat;
                        anyChanged = true;
                    }
                    if (_materializeProgress < 1.0f) anyActive = true;
                }

                for (int i = 0; i < _slots.Count; i++)
                {
                    if (_slotPulses[i] > 0f)
                    {
                        float nextPulse = Math.Max(0f, _slotPulses[i] - dt / 0.22f);
                        if (nextPulse <= 0.001f) nextPulse = 0f;
                        if (nextPulse != _slotPulses[i])
                        {
                            _slotPulses[i] = nextPulse;
                            anyChanged = true;
                        }
                        if (nextPulse > 0f) anyActive = true;
                    }
                }

                if (now < _hoverSyncUntilMs)
                {
                    anyActive = true;
                    anyChanged = true;
                }

                if (anyChanged && _isActive && IsLoaded)
                {
                    _canvas?.Invalidate();
                }

                if (!anyActive)
                {
                    _animTimer.Stop();
                }
            };
        }

        if (!_animTimer.IsRunning)
        {
            _animTimer.Start();
        }
    }

    private void UpdateSubscription()
    {
        bool shouldSubscribe = _isActive && IsLoaded;
        if (shouldSubscribe && !_isRegisteredFrostedConsumer)
        {
            _isRegisteredFrostedConsumer = true;
            LumenVideoFrameService.Instance.IncrementFrostedConsumer();
        }
        else if (!shouldSubscribe && _isRegisteredFrostedConsumer)
        {
            _isRegisteredFrostedConsumer = false;
            LumenVideoFrameService.Instance.DecrementFrostedConsumer();
        }

        if (shouldSubscribe && !_isRegisteredUiConsumer)
        {
            _isRegisteredUiConsumer = true;
            LumenUiBackdropService.Instance.IncrementUiConsumer();
        }
        else if (!shouldSubscribe && _isRegisteredUiConsumer)
        {
            _isRegisteredUiConsumer = false;
            LumenUiBackdropService.Instance.DecrementUiConsumer();
        }

        if (shouldSubscribe && !_isRegisteredViewportObserver)
        {
            _isRegisteredViewportObserver = true;
            LumenVideoFrameService.Instance.RegisterViewportObserver(this);
        }
        else if (!shouldSubscribe && _isRegisteredViewportObserver)
        {
            _isRegisteredViewportObserver = false;
            LumenVideoFrameService.Instance.UnregisterViewportObserver(this);
        }

        if (shouldSubscribe && !_isSubscribed)
        {
            LumenVideoFrameService.Instance.FrameUpdated += OnVideoFrameUpdated;
            LumenVideoFrameService.Instance.ParametersChanged += OnBackdropUpdated;
            LumenUiBackdropService.Instance.SnapshotUpdated += OnUiSnapshotUpdated;
            LumenUiBackdropService.Instance.EnvironmentChanged += OnBackdropUpdated;
            LumenDesktopBackdropService.Instance.BackdropUpdated += OnBackdropUpdated;
            _isSubscribed = true;
            if (App.MainWindowInstance?.IsVideoPlaybackActive != true && LumenUiBackdropService.Instance.IsThemeActive)
            {
                LumenUiBackdropService.Instance.EnsureFreshCapture();
            }
        }
        else if (!shouldSubscribe && _isSubscribed)
        {
            LumenVideoFrameService.Instance.FrameUpdated -= OnVideoFrameUpdated;
            LumenVideoFrameService.Instance.ParametersChanged -= OnBackdropUpdated;
            LumenUiBackdropService.Instance.SnapshotUpdated -= OnUiSnapshotUpdated;
            LumenUiBackdropService.Instance.EnvironmentChanged -= OnBackdropUpdated;
            LumenDesktopBackdropService.Instance.BackdropUpdated -= OnBackdropUpdated;
            _isSubscribed = false;
        }
    }

    private void OnUiSnapshotUpdated()
    {
        if (!_isActive || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0 || LumenRefractionLens.IsEffectivelyHiddenInTree(this))
        {
            return;
        }
        OnBackdropUpdated();
    }

    bool LumenVideoFrameService.ILumenViewportObserver.TryGetRootBounds(out Rect boundsInRoot)
    {
        if (!_isActive || !IsLoaded || Visibility != Visibility.Visible || Opacity <= 0.001 ||
            ActualWidth <= 1 || ActualHeight <= 1 || _slots.Count == 0)
        {
            boundsInRoot = default;
            return false;
        }

        try
        {
            Point origin = _originCacheValid
                ? _cachedOriginInMainRoot
                : LumenRefractionLens.ResolveOriginInMainRoot(this, LumenUiBackdropService.Instance.ResolveHost());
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

    private void OnVideoFrameUpdated()
    {
        var videoService = LumenVideoFrameService.Instance;
        if (!videoService.ShouldRenderFullscreenGlass ||
            (videoService.IsMiniPlayerDocked && !ThemeHelper.IsFullscreenPresentationActive))
        {
            return;
        }

        if (!_isActive || !IsLoaded || ActualWidth <= 0 || ActualHeight <= 0 ||
            LumenRefractionLens.IsEffectivelyHiddenInTree(this))
        {
            return;
        }

        if (_originCacheValid &&
            !_lastDrawnOverlappedVideo &&
            !ThemeHelper.IsFullscreenPresentationActive &&
            !LumenRefractionLens.IsOverlappingRect(
                videoService.LastKnownVideoRectInRoot,
                _cachedOriginInMainRoot,
                (float)ActualWidth,
                (float)ActualHeight,
                4.0))
        {
            return;
        }

        long ver = videoService.FrameVersion;
        if (ver == _lastInvalidatedVideoFrameVersion)
        {
            return;
        }
        _lastInvalidatedVideoFrameVersion = ver;
        _canvas?.Invalidate();
    }

    private void OnBackdropUpdated()
    {
        var dq = App.MainDispatcher;
        if (dq != null && !dq.HasThreadAccess)
        {
            dq.TryEnqueue(OnBackdropUpdated);
            return;
        }

        if (!LumenVideoFrameService.Instance.ShouldRenderFullscreenGlass)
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
            !double.IsFinite(sender.ActualWidth) || !double.IsFinite(sender.ActualHeight) || _slots.Count == 0)
        {
            return;
        }

        if (_borderEffect == null || _transformEffect == null)
        {
            EnsureLumenPipelineInitialized();
        }

        try
        {
            var videoService = LumenVideoFrameService.Instance;
            var eff = videoService.ResolveEffectiveParameters(Variant, RefractionScale);
            if (eff.Variant == LumenVariant.Identity)
            {
                return;
            }

            float w = (float)sender.ActualWidth;
            float h = (float)sender.ActualHeight;

            bool useLumen = true;
            // Pure-zero Clear Lumen always samples the full native-res frame (0.0 DIP blur)
            bool sampleRaw = true;
            float dipScale = MathF.Max(0.5f, sender.Dpi / 96f);
            bool isUiBackdrop;
            bool hasRealBackdrop;
            Vector4 backdropBounds;
            ICanvasImage glassInput;
            float hdrWhiteScale = 0f;
            int maxSamplerPx;
            PixelShaderEffect shader;
            bool forceWrite;

            if (!LumenRefractionLens.EnsureShaderEffectInstance(sender.Device, s_clusterShaderBytes, ref _shaderEffect, ref _shaderDevice))
            {
                bool fallbackLight = !ThemeHelper.IsFullscreenPresentationActive &&
                    ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;
                DrawFallbackSlotMeniscus(args.DrawingSession, sender, dipScale, fallbackLight, isOpaqueFallback: false);
                return;
            }
            shader = _shaderEffect!;
            forceWrite = !ReferenceEquals(_uniformCacheShader, shader);
            if (forceWrite)
            {
                _uniformCacheShader = shader;
                _lastShaderSource1 = null;
            }

            Point? cachedOrigin = _originCacheValid ? _cachedOriginInMainRoot : null;
            LumenRefractionLens.AcquireBackdropForControl(
                this,
                w,
                h,
                sender,
                sampleRaw,
                useAcrylicBlur: false,
                out var sourceBitmap,
                out var sourceRectInRoot,
                out isUiBackdrop,
                out Point resolvedOrigin,
                cachedOrigin);
            if (!_originCacheValid)
            {
                _cachedOriginInMainRoot = resolvedOrigin;
                _originCacheValid = true;
            }

            hasRealBackdrop = LumenRefractionLens.TryConfigureTransformForBackdrop(
                sender.Device,
                w,
                h,
                resolvedOrigin,
                sourceBitmap,
                sourceRectInRoot,
                _borderEffect!,
                _transformEffect!,
                ref _transparentPixel,
                out backdropBounds);
            _lastDrawnOverlappedVideo = hasRealBackdrop && !isUiBackdrop;

            int samplerCap = videoService.ActiveGpuProfile.MaxSamplerOffsetCap;
            float maxSlotHalfMin = 18.0f;
            bool anyPulseActive = false;
            int slotScanCount = Math.Min(_slots.Count, MaxClusterShapes);
            for (int i = 0; i < slotScanCount; i++)
            {
                if (_slotPulses[i] > 0.001f) anyPulseActive = true;
                if (_cachedSlotVisible[i])
                {
                    float hm = MathF.Min(_cachedSlotRects[i].Z, _cachedSlotRects[i].W);
                    if (hm > maxSlotHalfMin || i == 0) maxSlotHalfMin = MathF.Max(2f, hm);
                }
            }
            maxSamplerPx = LumenGeometry.ComputeClusterMaxSamplerOffsetPx(maxSlotHalfMin, anyPulseActive, dipScale, samplerCap);
            hdrWhiteScale = (hasRealBackdrop && !isUiBackdrop)
                ? LumenVideoFrameService.ActiveHdrWhiteScaleForBitmap(sourceBitmap)
                : 0f;

            glassInput = LumenRefractionLens.TryComposeWithDesktopBackdrop(
                sender.Device,
                resolvedOrigin,
                isUiBackdrop,
                ref hasRealBackdrop,
                _transformEffect!,
                ref _desktopBorderEffect,
                ref _desktopTransformEffect,
                ref _desktopCompositeEffect,
                ref backdropBounds);

            bool isLightUi = isUiBackdrop &&
                !ThemeHelper.IsFullscreenPresentationActive &&
                ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;

            bool transparencyEnabled = Services.Theme.SystemAccentProvider.IsTransparencyEnabled;
            float refractNorm = hasRealBackdrop ? (transparencyEnabled ? 1.0f : eff.RefractAmount) : 0f;
            float crystalModeF = (transparencyEnabled && refractNorm > 0.001f) ? 1f : 0f;
            if (!transparencyEnabled)
            {
                DrawFallbackSlotMeniscus(args.DrawingSession, sender, dipScale, isLightUi, isOpaqueFallback: true);
                return;
            }

            if (!ReferenceEquals(_lastShaderSource1, glassInput))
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

            bool recomputeSlotTransforms =
                _slotTransformsDirty ||
                Environment.TickCount64 < _hoverSyncUntilMs ||
                MathF.Abs(dipScale - _cachedSlotDipScale) > 0.01f;

            if (!recomputeSlotTransforms)
            {
                int trackedCount = Math.Min(_slots.Count, MaxClusterShapes);
                for (int i = 0; i < trackedCount; i++)
                {
                    var el = _slots[i].Element;
                    bool isSlotVisible = el.Visibility == Visibility.Visible && el.IsLoaded && el.ActualWidth > 1 && el.ActualHeight > 1;
                    if (_cachedSlotVisible[i] != isSlotVisible)
                    {
                        recomputeSlotTransforms = true;
                        break;
                    }
                }
            }

            if (recomputeSlotTransforms)
            {
                int trackedCount = Math.Min(_slots.Count, MaxClusterShapes);
                for (int i = 0; i < trackedCount; i++)
                {
                    _cachedSlotVisible[i] = false;
                    var cfg = _slots[i];
                    var el = cfg.Element;
                    if (el.Visibility != Visibility.Visible || !el.IsLoaded || el.ActualWidth <= 1 || el.ActualHeight <= 1)
                    {
                        continue;
                    }

                    try
                    {
                        float ew = (float)el.ActualWidth;
                        float eh = (float)el.ActualHeight;
                        var xform = el.TransformToVisual(this);
                        Point p0 = xform.TransformPoint(new Point(0, 0));
                        Point p1 = xform.TransformPoint(new Point(ew, eh));
                        if (!double.IsFinite(p0.X) || !double.IsFinite(p0.Y) || !double.IsFinite(p1.X) || !double.IsFinite(p1.Y) ||
                            !float.IsFinite(ew) || !float.IsFinite(eh))
                        {
                            continue;
                        }
                        float x0 = (float)Math.Min(p0.X, p1.X);
                        float y0 = (float)Math.Min(p0.Y, p1.Y);
                        float x1 = (float)Math.Max(p0.X, p1.X);
                        float y1 = (float)Math.Max(p0.Y, p1.Y);
                        float tw = MathF.Max(2f, x1 - x0);
                        float th = MathF.Max(2f, y1 - y0);
                        float snappedLeft = MathF.Round(x0 * dipScale) / dipScale;
                        float snappedTop = MathF.Round(y0 * dipScale) / dipScale;
                        float snappedW = MathF.Round(tw * dipScale) / dipScale;
                        float snappedH = MathF.Round(th * dipScale) / dipScale;
                        float cx = snappedLeft + snappedW * 0.5f;
                        float cy = snappedTop + snappedH * 0.5f;
                        float hw = snappedW * 0.5f;
                        float hh = snappedH * 0.5f;
                        float scaleRatio = MathF.Max(0.5f, MathF.Min(snappedW, snappedH) / MathF.Max(1f, MathF.Min(ew, eh)));
                        float r = (float)(_useCircularSlots
                            ? Math.Min(hw, hh)
                            : Math.Min(cfg.CornerRadius * scaleRatio, Math.Min(hw, hh)));

                        _cachedSlotRects[i] = new Vector4(cx, cy, hw, hh);
                        _cachedSlotCornerRadii[i] = r;
                        _cachedSlotVisible[i] = true;
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }

                _slotTransformsDirty = false;
                _cachedSlotDipScale = dipScale;
            }

            var props = shader.Properties;
            int activeCount = 0;

            // Pack visible slots densely so the GPU shader loop only executes active controls
            for (int i = 0; i < _slots.Count && activeCount < MaxClusterShapes; i++)
            {
                if (!_cachedSlotVisible[i])
                {
                    continue;
                }

                var rectVec = _cachedSlotRects[i];
                var metaVec = new Vector4(
                    _cachedSlotCornerRadii[i],
                    (float)Math.Clamp(_slots[i].SemanticTintWeight, 0.0, 1.0),
                    _slotPulses[i],
                    1.0f);
                if (forceWrite || rectVec != _lastShapeRects[activeCount])
                {
                    props[s_rectPropNames[activeCount]] = rectVec;
                    _lastShapeRects[activeCount] = rectVec;
                }
                if (forceWrite || metaVec != _lastShapeMetas[activeCount])
                {
                    props[s_metaPropNames[activeCount]] = metaVec;
                    _lastShapeMetas[activeCount] = metaVec;
                }
                activeCount++;
            }

            if (activeCount == 0)
            {
                return;
            }

            if (forceWrite)
            {
                _uniformCacheShader = shader;
            }

            var inactiveRect = new Vector4(-5000f, -5000f, 4f, 4f);
            for (int i = activeCount; i < MaxClusterShapes; i++)
            {
                if (forceWrite || _lastShapeRects[i] != inactiveRect)
                {
                    props[s_rectPropNames[i]] = inactiveRect;
                    _lastShapeRects[i] = inactiveRect;
                }
                if (forceWrite || _lastShapeMetas[i] != Vector4.Zero)
                {
                    props[s_metaPropNames[i]] = Vector4.Zero;
                    _lastShapeMetas[i] = Vector4.Zero;
                }
            }

            var clusterViewport = new Vector4(w, h, (float)Math.Max(0.0, MergeSpacing), activeCount);
            if (forceWrite || clusterViewport != _lastClusterViewport) { props["ClusterViewport"] = clusterViewport; _lastClusterViewport = clusterViewport; }
            if (forceWrite || backdropBounds != _lastBackdropBounds) { props["BackdropBounds"] = backdropBounds; _lastBackdropBounds = backdropBounds; }
            if (forceWrite || _localPointer != _lastPointerPos) { props["PointerPos"] = _localPointer; _lastPointerPos = _localPointer; }
            float hasPointerF = (_hasPointerInside && (useLumen || eff.Sheen > 0.01f)) ? 1f : 0f;
            if (forceWrite || hasPointerF != _lastHasPointer) { props["HasPointer"] = hasPointerF; _lastHasPointer = hasPointerF; }
            if (forceWrite || dipScale != _lastDpiScale) { props["DpiScale"] = dipScale; _lastDpiScale = dipScale; }
            if (forceWrite || _materializeProgress != _lastMaterializeProgress) { props["MaterializeProgress"] = _materializeProgress; _lastMaterializeProgress = _materializeProgress; }
            float isLightUiF = isLightUi ? 1f : 0f;
            if (forceWrite || isLightUiF != _lastIsLightUi) { props["IsLightUi"] = isLightUiF; _lastIsLightUi = isLightUiF; }
            if (forceWrite || hdrWhiteScale != _lastHdrWhiteScale) { props["HdrWhiteScale"] = hdrWhiteScale; _lastHdrWhiteScale = hdrWhiteScale; }
            var accentTintVec = new Vector4(
                SemanticAccentTint.R / 255f,
                SemanticAccentTint.G / 255f,
                SemanticAccentTint.B / 255f,
                eff.Variant == LumenVariant.Identity ? 0f : SemanticAccentTint.A / 255f);
            if (forceWrite || accentTintVec != _lastAccentTintColor) { props["AccentTintColor"] = accentTintVec; _lastAccentTintColor = accentTintVec; }
            if (forceWrite || crystalModeF != _lastCrystalMode) { props["CrystalMode"] = crystalModeF; _lastCrystalMode = crystalModeF; }

            long drawStart = System.Diagnostics.Stopwatch.GetTimestamp();
            args.DrawingSession.DrawImage(shader, new Rect(0, 0, w, h), new Rect(0, 0, w, h));
            long drawElapsedUs = (System.Diagnostics.Stopwatch.GetTimestamp() - drawStart) * 1_000_000L / System.Diagnostics.Stopwatch.Frequency;
            s_perfClusterDrawCount++;
            s_perfClusterDrawTotalUs += drawElapsedUs;
            long perfNow = Environment.TickCount64;
            if (s_perfClusterDrawLastLogTicks == 0)
            {
                s_perfClusterDrawLastLogTicks = perfNow;
            }
            else if (perfNow - s_perfClusterDrawLastLogTicks >= 5000 && s_perfClusterDrawCount > 0)
            {
                double avgMs = (s_perfClusterDrawTotalUs / 1000.0) / s_perfClusterDrawCount;
                Services.Diagnostics.LumiereDiagnosticsLogger.Log(
                    $"[LumenPerf.Cluster] draws={s_perfClusterDrawCount} avgDrawMs={avgMs:F3} slots={activeCount} lastSize={w:F0}x{h:F0} maxSamplerPx={maxSamplerPx}");
                s_perfClusterDrawCount = 0;
                s_perfClusterDrawTotalUs = 0;
                s_perfClusterDrawLastLogTicks = perfNow;
            }
        }
        catch (Exception ex)
        {
            Services.Diagnostics.LumiereDiagnosticsLogger.Log($"[LumenLive.ClusterERR] {ex.GetType().Name}: {ex.Message}");
            DisposeResources();
        }
    }

    private void DrawFallbackSlotMeniscus(CanvasDrawingSession ds, CanvasControl sender, float dipScale, bool isLightUi, bool isOpaqueFallback)
    {
        if (LumenVideoFrameService.IsHighContrastActive)
        {
            return;
        }

        Color fillColor = isOpaqueFallback
            ? (isLightUi ? Color.FromArgb(242, 244, 246, 250) : Color.FromArgb(238, 30, 30, 34))
            : (isLightUi ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255));
        Color strokeColor = isLightUi ? Color.FromArgb(44, 0, 0, 0) : Color.FromArgb(48, 255, 255, 255);

        if (_fallbackBrush == null || !ReferenceEquals(_fallbackBrushDevice, sender.Device))
        {
            try { _fallbackBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _fallbackBrush = new CanvasSolidColorBrush(ds, fillColor);
            _fallbackBrushDevice = sender.Device;
            _fallbackBrushColor = fillColor;
        }
        else if (_fallbackBrushColor != fillColor)
        {
            _fallbackBrush.Color = fillColor;
            _fallbackBrushColor = fillColor;
        }

        using var strokeBrush = new CanvasSolidColorBrush(ds, strokeColor);
        int count = Math.Min(_slots.Count, MaxClusterShapes);
        for (int i = 0; i < count; i++)
        {
            var el = _slots[i].Element;
            if (el.Visibility != Visibility.Visible || !el.IsLoaded || el.ActualWidth <= 1 || el.ActualHeight <= 1)
            {
                continue;
            }
            try
            {
                var pt = el.TransformToVisual(this).TransformPoint(new Point(0, 0));
                float sw = (float)el.ActualWidth;
                float sh = (float)el.ActualHeight;
                float r = (float)(_useCircularSlots ? Math.Min(sw, sh) * 0.5 : Math.Min(_slots[i].CornerRadius, Math.Min(sw, sh) * 0.5));
                ds.FillRoundedRectangle((float)pt.X, (float)pt.Y, sw, sh, r, r, _fallbackBrush);
                ds.DrawRoundedRectangle((float)pt.X + 0.5f, (float)pt.Y + 0.5f, MathF.Max(1f, sw - 1f), MathF.Max(1f, sh - 1f), r, r, strokeBrush, 1.0f);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
        _ = dipScale;
    }

    private void DisposeResources()
    {
        try { _fallbackBrush?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _fallbackBrush = null;
        _fallbackBrushDevice = null;
        try { _transparentPixel?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _transparentPixel = null;
        _uniformCacheShader = null;
        _lastShaderSource1 = null;
        _slotTransformsDirty = true;
        _lastDrawnOverlappedVideo = false;
        if (_desktopCompositeEffect != null)
        {
            _desktopCompositeEffect.Sources.Clear();
            try { _desktopCompositeEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _desktopCompositeEffect = null;
        }
        if (_desktopTransformEffect != null)
        {
            _desktopTransformEffect.Source = null;
            try { _desktopTransformEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _desktopTransformEffect = null;
        }
        if (_desktopBorderEffect != null)
        {
            _desktopBorderEffect.Source = null;
            try { _desktopBorderEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _desktopBorderEffect = null;
        }
        if (_transformEffect != null)
        {
            _transformEffect.Source = null;
            try { _transformEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _transformEffect = null;
        }
        if (_borderEffect != null)
        {
            _borderEffect.Source = null;
            try { _borderEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _borderEffect = null;
        }
        if (_shaderEffect != null)
        {
            try { _shaderEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _shaderEffect = null;
        }
        _shaderDevice = null;
    }
}
