using System;
using System.Collections.Generic;
using System.Numerics;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.Graphics.Canvas;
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
/// Glassy GlassEffectContainer equivalent: renders up to 10 sibling circular/capsule Liquid Glass
/// elements inside one CanvasControl swapchain and one HLSL draw pass, supporting shared backdrop
/// sampling, polynomial smin bridging, materialize reveal, and radiant container-wide illumination.
/// </summary>
public sealed class LiquidGlassContainerCanvas : UserControl, LiquidGlassVideoFrameService.ILiquidGlassViewportObserver
{
    public const int MaxClusterShapes = 10;

    private static readonly byte[]? s_clusterShaderBytes =
        LiquidGlassRefractionLens.LoadEmbeddedShaderBytes("LiquidGlassCluster.cso");
    private static readonly string[] s_rectPropNames =
        { "ShapeRect0", "ShapeRect1", "ShapeRect2", "ShapeRect3", "ShapeRect4", "ShapeRect5", "ShapeRect6", "ShapeRect7", "ShapeRect8", "ShapeRect9" };
    private static readonly string[] s_metaPropNames =
        { "ShapeMeta0", "ShapeMeta1", "ShapeMeta2", "ShapeMeta3", "ShapeMeta4", "ShapeMeta5", "ShapeMeta6", "ShapeMeta7", "ShapeMeta8", "ShapeMeta9" };

    private CanvasControl? _canvas;
    private BorderEffect? _borderEffect;
    private Transform2DEffect? _transformEffect;
    private GaussianBlurEffect? _customBlurEffect;
    private CanvasDevice? _customBlurDevice;
    private PixelShaderEffect? _shaderEffect;
    private CanvasDevice? _shaderDevice;
    private CanvasBitmap? _transparentPixel;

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
    private float _lastRefractAmount;
    private float _lastPassThrough;
    private float _lastSheen;
    private float _lastMaterializeProgress;
    private float _lastIsLightUi;
    private float _lastIsVideoBackdrop;
    private float _lastTintLift;
    private float _lastHdrWhiteScale = -1f;
    private float _lastReadabilityLift = -1f;
    private float _lastCrystalMode = -1f;
    private float _lastFrostedMode = -1f;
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
    private DispatcherQueueTimer? _animTimer;

    public LiquidGlassVariant Variant { get; set; } = LiquidGlassVariant.Regular;
    public double MergeSpacing { get; set; } = 5.0;
    public double RefractionScale { get; set; } = 1.0;
    public double OpticalLiftStrength { get; set; } = 0.72;
    public Color SemanticAccentTint { get; set; } = Colors.Transparent;
    public bool MaterializeOnActivate { get; set; }
    public double ReadabilityLift { get; set; } = 0.0;
    public double MinimumBlurRadiusDip { get; set; } = 0.0;

    public LiquidGlassContainerCanvas()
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
            LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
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
        };
        SizeChanged += (_, _) =>
        {
            _originCacheValid = false;
            _slotTransformsDirty = true;
            if (_isActive)
            {
                LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
                _canvas?.Invalidate();
            }
        };
        EffectiveViewportChanged += (_, _) =>
        {
            _originCacheValid = false;
            _slotTransformsDirty = true;
            if (_isActive && IsLoaded)
            {
                LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
            }
        };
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
                EnsureGlassyPipelineInitialized();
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
        HookScopePointerTracking(attach: active && IsLoaded);
        LiquidGlassVideoFrameService.Instance.NotifyObserverGeometryChanged();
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
                if ((dx * dx + dy * dy) < 2.25f && (now - _lastScopePointerInvalidateTicks) < 16)
                {
                    return;
                }
                _lastScopePointerInvalidateTicks = now;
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
                if (_materializeProgress < 1.0f)
                {
                    _materializeProgress = Math.Min(1.0f, _materializeProgress + dt / 0.165f);
                    if (_materializeProgress < 1.0f) anyActive = true;
                }

                for (int i = 0; i < _slots.Count; i++)
                {
                    if (_slotPulses[i] > 0f)
                    {
                        _slotPulses[i] = Math.Max(0f, _slotPulses[i] - dt / 0.22f);
                        if (_slotPulses[i] > 0.001f) anyActive = true;
                        else _slotPulses[i] = 0f;
                    }
                }

                if (now < _hoverSyncUntilMs)
                {
                    anyActive = true;
                }

                if (_isActive && IsLoaded)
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
            LiquidGlassVideoFrameService.Instance.ParametersChanged += OnBackdropUpdated;
            LiquidGlassUiBackdropService.Instance.SnapshotUpdated += OnBackdropUpdated;
            LiquidGlassUiBackdropService.Instance.EnvironmentChanged += OnBackdropUpdated;
            _isSubscribed = true;
            if (App.MainWindowInstance?.IsVideoPlaybackActive != true && LiquidGlassUiBackdropService.Instance.IsThemeActive)
            {
                LiquidGlassUiBackdropService.Instance.EnsureFreshCapture();
            }
        }
        else if (!shouldSubscribe && _isSubscribed)
        {
            LiquidGlassVideoFrameService.Instance.FrameUpdated -= OnVideoFrameUpdated;
            LiquidGlassVideoFrameService.Instance.ParametersChanged -= OnBackdropUpdated;
            LiquidGlassUiBackdropService.Instance.SnapshotUpdated -= OnBackdropUpdated;
            LiquidGlassUiBackdropService.Instance.EnvironmentChanged -= OnBackdropUpdated;
            _isSubscribed = false;
        }
    }

    bool LiquidGlassVideoFrameService.ILiquidGlassViewportObserver.TryGetRootBounds(out Rect boundsInRoot)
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
                : LiquidGlassRefractionLens.ResolveOriginInMainRoot(this, LiquidGlassUiBackdropService.Instance.ResolveHost());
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
            !LiquidGlassRefractionLens.IsOverlappingRect(
                videoService.LastKnownVideoRectInRoot,
                _cachedOriginInMainRoot,
                (float)ActualWidth,
                (float)ActualHeight,
                4.0))
        {
            return;
        }

        _canvas?.Invalidate();
    }

    private void OnBackdropUpdated()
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
            !double.IsFinite(sender.ActualWidth) || !double.IsFinite(sender.ActualHeight) || _slots.Count == 0)
        {
            return;
        }

        if (_borderEffect == null || _transformEffect == null)
        {
            EnsureGlassyPipelineInitialized();
        }

        try
        {
            var videoService = LiquidGlassVideoFrameService.Instance;
            var activePreset = videoService.ActiveGlassyPreset;
            bool isCrystalPreset = activePreset == Models.GlassyStylePreset.Crystal;
            bool isFrostedPreset = activePreset == Models.GlassyStylePreset.Frosted;
            var eff = videoService.ResolveEffectiveParameters(Variant, RefractionScale);
            if (eff.Variant == LiquidGlassVariant.Identity)
            {
                return;
            }

            float w = (float)sender.ActualWidth;
            float h = (float)sender.ActualHeight;

            bool sampleRaw = isCrystalPreset || !SystemAccentProvider.IsTransparencyEnabled;
            Point? cachedOrigin = _originCacheValid ? _cachedOriginInMainRoot : null;
            LiquidGlassRefractionLens.AcquireBackdropForControl(
                this,
                w,
                h,
                sender,
                sampleRaw,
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

            bool isLightUi = isUiBackdrop &&
                !ThemeHelper.IsFullscreenPresentationActive &&
                ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;

            bool hasRealBackdrop = LiquidGlassRefractionLens.TryConfigureTransformForBackdrop(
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

            if (!LiquidGlassRefractionLens.EnsureShaderEffectInstance(sender.Device, s_clusterShaderBytes, ref _shaderEffect, ref _shaderDevice))
            {
                return;
            }

            float dipScale = MathF.Max(0.5f, sender.Dpi / 96f);
            float refractNorm = hasRealBackdrop ? eff.RefractAmount : 0f;
            float crystalModeF = (isCrystalPreset && eff.RefractAmount > 0.001f) ? 1f : 0f;
            float frostedModeF = (isFrostedPreset && SystemAccentProvider.IsTransparencyEnabled && !LiquidGlassVideoFrameService.IsHighContrastActive) ? 1f : 0f;
            int samplerCap = videoService.ActiveGpuProfile.MaxSamplerOffsetCap;
            int maxSamplerPx = Math.Clamp((int)MathF.Ceiling((isCrystalPreset ? 18.5f : 14.5f) * refractNorm * dipScale * 1.15f) + 6, 8, samplerCap);
            float hdrWhiteScale = (hasRealBackdrop && !isUiBackdrop)
                ? LiquidGlassVideoFrameService.ActiveHdrWhiteScaleForBitmap(sourceBitmap)
                : 0f;

            PixelShaderEffect shader = _shaderEffect!;
            bool forceWrite = !ReferenceEquals(_uniformCacheShader, shader);
            if (forceWrite)
            {
                _lastShaderSource1 = null;
            }

            ICanvasImage glassInput = _transformEffect!;
            float baseBlur = isCrystalPreset ? 0f : eff.BlurRadius;
            double minBlurFloor = (!isCrystalPreset && hasRealBackdrop && SystemAccentProvider.IsTransparencyEnabled && (baseBlur > 0.05f || MinimumBlurRadiusDip > 0.05))
                ? MinimumBlurRadiusDip
                : 0.0;
            float effectiveTargetBlur = (float)Math.Clamp(
                Math.Max(baseBlur, minBlurFloor),
                0.0,
                LiquidGlassVideoFrameService.MaxPhysicalBlurRadius);
            if (hasRealBackdrop && effectiveTargetBlur > baseBlur + 0.05f)
            {
                float blurAmount = baseBlur <= 0.05f
                    ? effectiveTargetBlur
                    : MathF.Sqrt(MathF.Max(0f, (effectiveTargetBlur * effectiveTargetBlur) - (baseBlur * baseBlur)));
                if (blurAmount > 0.1f)
                {
                    if (_customBlurEffect != null && !ReferenceEquals(_customBlurDevice, sender.Device))
                    {
                        _customBlurEffect.Source = null;
                        try { _customBlurEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                        _customBlurEffect = null;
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
                        float r = (float)Math.Min(cfg.CornerRadius * scaleRatio, Math.Min(hw, hh));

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
            float hasPointerF = (_hasPointerInside && eff.Sheen > 0.01f) ? 1f : 0f;
            if (forceWrite || hasPointerF != _lastHasPointer) { props["HasPointer"] = hasPointerF; _lastHasPointer = hasPointerF; }
            if (forceWrite || dipScale != _lastDpiScale) { props["DpiScale"] = dipScale; _lastDpiScale = dipScale; }
            if (forceWrite || refractNorm != _lastRefractAmount) { props["RefractAmount"] = refractNorm; _lastRefractAmount = refractNorm; }
            if (forceWrite || eff.PassThrough != _lastPassThrough) { props["PassThrough"] = eff.PassThrough; _lastPassThrough = eff.PassThrough; }
            if (forceWrite || eff.Sheen != _lastSheen) { props["Sheen"] = eff.Sheen; _lastSheen = eff.Sheen; }
            if (forceWrite || _materializeProgress != _lastMaterializeProgress) { props["MaterializeProgress"] = _materializeProgress; _lastMaterializeProgress = _materializeProgress; }
            float isLightUiF = isLightUi ? 1f : 0f;
            if (forceWrite || isLightUiF != _lastIsLightUi) { props["IsLightUi"] = isLightUiF; _lastIsLightUi = isLightUiF; }
            float isVideoF = (hasRealBackdrop && !isUiBackdrop) ? 1f : 0f;
            if (forceWrite || isVideoF != _lastIsVideoBackdrop) { props["IsVideoBackdrop"] = isVideoF; _lastIsVideoBackdrop = isVideoF; }
            float tintLiftF = (float)Math.Clamp(OpticalLiftStrength, 0.0, 1.0);
            if (forceWrite || tintLiftF != _lastTintLift) { props["TintLift"] = tintLiftF; _lastTintLift = tintLiftF; }
            if (forceWrite || hdrWhiteScale != _lastHdrWhiteScale) { props["HdrWhiteScale"] = hdrWhiteScale; _lastHdrWhiteScale = hdrWhiteScale; }
            var accentTintVec = new Vector4(
                SemanticAccentTint.R / 255f,
                SemanticAccentTint.G / 255f,
                SemanticAccentTint.B / 255f,
                eff.Variant == LiquidGlassVariant.Identity ? 0f : SemanticAccentTint.A / 255f);
            if (forceWrite || accentTintVec != _lastAccentTintColor) { props["AccentTintColor"] = accentTintVec; _lastAccentTintColor = accentTintVec; }
            float readabilityLiftF = isCrystalPreset ? 0f : (float)Math.Clamp(ReadabilityLift, 0.0, 1.0);
            if (forceWrite || readabilityLiftF != _lastReadabilityLift) { props["ReadabilityLift"] = readabilityLiftF; _lastReadabilityLift = readabilityLiftF; }
            if (forceWrite || crystalModeF != _lastCrystalMode) { props["CrystalMode"] = crystalModeF; _lastCrystalMode = crystalModeF; }
            if (forceWrite || frostedModeF != _lastFrostedMode) { props["FrostedMode"] = frostedModeF; _lastFrostedMode = frostedModeF; }

            args.DrawingSession.DrawImage(shader, new Rect(0, 0, w, h), new Rect(0, 0, w, h));
        }
        catch
        {
            DisposeResources();
        }
    }

    private void DisposeResources()
    {
        try { _transparentPixel?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        _transparentPixel = null;
        _uniformCacheShader = null;
        _lastShaderSource1 = null;
        _slotTransformsDirty = true;
        _lastDrawnOverlappedVideo = false;
        if (_customBlurEffect != null)
        {
            _customBlurEffect.Source = null;
            try { _customBlurEffect.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            _customBlurEffect = null;
            _customBlurDevice = null;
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
