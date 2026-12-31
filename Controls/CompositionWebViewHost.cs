using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windows.UI.Core;
using WinRT.Interop;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Shared host for a WebView2 <see cref="CoreWebView2CompositionController"/> inside a zero-redirection-bitmap
/// (<c>WS_EX_NOREDIRECTIONBITMAP</c>) child HWND backed by an OS <see cref="Windows.UI.Composition.Compositor"/>
/// <see cref="DesktopWindowTarget"/> with a <see cref="CompositionRoundedRectangleGeometry"/> clip.
/// Using <see cref="ContainerVisual"/> satisfies CsWinRT's <c>IInspectable</c> contract on
/// <see cref="CoreWebView2CompositionController.RootVisualTarget"/> and delivers hardware DWM anti-aliased
/// rounded corners over every WinUI 3 backdrop (Dark, Light, Mica, Acrylic, Lumen) with zero corner bleed.
/// </summary>
internal class CompositionWebViewHost : IDisposable
{
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const int SW_HIDE = 0;
    private const int RGN_DIFF = 4;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const int GWLP_USERDATA = -21;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_SETFOCUS = 0x0007;
    private const uint WM_ERASEBKGND = 0x0014;
    private const uint WM_SETCURSOR = 0x0020;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_RBUTTONDBLCLK = 0x0206;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MBUTTONDBLCLK = 0x0209;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_XBUTTONDOWN = 0x020B;
    private const uint WM_XBUTTONUP = 0x020C;
    private const uint WM_XBUTTONDBLCLK = 0x020D;
    private const uint WM_MOUSEHWHEEL = 0x020E;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint TME_LEAVE = 0x00000002;

    private const int HTTRANSPARENT = -1;
    private const int HTCLIENT = 1;

    private const int MK_LBUTTON = 0x0001;
    private const int MK_RBUTTON = 0x0002;
    private const int MK_SHIFT = 0x0004;
    private const int MK_CONTROL = 0x0008;
    private const int MK_MBUTTON = 0x0010;
    private const int MK_XBUTTON1 = 0x0020;
    private const int MK_XBUTTON2 = 0x0040;

    private static readonly Guid IidICompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    private static readonly object ClassLock = new();
    private static readonly WndProcDelegate PinnedWndProc = StaticWndProc;
    private static readonly ConcurrentDictionary<string, bool> RegisteredClasses = new(StringComparer.Ordinal);
    private static readonly object OverlayLock = new();
    private static readonly HashSet<CompositionWebViewHost> LiveHosts = [];
    private static readonly List<WeakReference<FrameworkElement>> OverlayExclusions = [];
    private static int s_overlayGeneration;
    [ThreadStatic] private static IntPtr t_systemDispatcherQueueController;
    [ThreadStatic] private static Compositor? t_sharedCompositor;

    public static void RegisterOverlayExclusion(FrameworkElement element)
    {
        if (element == null) return;
        bool added = false;
        lock (OverlayLock)
        {
            for (int i = OverlayExclusions.Count - 1; i >= 0; i--)
            {
                if (!OverlayExclusions[i].TryGetTarget(out var existing))
                {
                    OverlayExclusions.RemoveAt(i);
                }
                else if (ReferenceEquals(existing, element))
                {
                    return;
                }
            }
            OverlayExclusions.Add(new WeakReference<FrameworkElement>(element));
            added = true;
        }
        if (added)
        {
            element.Unloaded -= OnOverlayExclusionUnloaded;
            element.Unloaded += OnOverlayExclusionUnloaded;
            NotifyOverlayStateChanged();
        }
    }

    public static void UnregisterOverlayExclusion(FrameworkElement element)
    {
        if (element == null) return;
        element.Unloaded -= OnOverlayExclusionUnloaded;
        bool removed = false;
        lock (OverlayLock)
        {
            for (int i = OverlayExclusions.Count - 1; i >= 0; i--)
            {
                if (!OverlayExclusions[i].TryGetTarget(out var existing) || ReferenceEquals(existing, element))
                {
                    OverlayExclusions.RemoveAt(i);
                    removed = true;
                }
            }
        }
        if (removed)
        {
            NotifyOverlayStateChanged();
        }
    }

    private static void OnOverlayExclusionUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            UnregisterOverlayExclusion(element);
        }
    }

    public static void NotifyOverlayStateChanged()
    {
        System.Threading.Interlocked.Increment(ref s_overlayGeneration);
        CompositionWebViewHost[] snapshot;
        lock (OverlayLock)
        {
            if (LiveHosts.Count == 0) return;
            snapshot = [.. LiveHosts];
        }
        foreach (CompositionWebViewHost host in snapshot)
        {
            if (host._isDisposed) continue;
            var dq = host._hostElement.DispatcherQueue;
            if (dq == null || dq.HasThreadAccess)
            {
                host.SyncPlacementAndVisibility(force: true);
            }
            else
            {
                dq.TryEnqueue(() =>
                {
                    if (!host._isDisposed)
                    {
                        host.SyncPlacementAndVisibility(force: true);
                    }
                });
            }
        }
    }

    private readonly FrameworkElement _hostElement;
    private readonly string _windowClassName;
    private readonly string _logTag;
    private IntPtr _parentHwnd;
    private IntPtr _childHwnd;

    private Compositor? _compositor;
    private DesktopWindowTarget? _desktopTarget;
    private ContainerVisual? _rootVisual;
    private ContainerVisual? _webViewVisual;
    private CompositionRoundedRectangleGeometry? _roundedRect;
    private CompositionGeometricClip? _geometricClip;

    private CoreWebView2CompositionController? _compositionController;
    private CoreWebView2Controller? _controller;
    private CoreWebView2? _coreWebView2;

    private CornerRadius _cornerRadius;
    private bool _isOccluded;
    private volatile bool _isDisposed;
    private bool _trackingMouseLeave;
    private bool _eventsHooked;
    private IntPtr _currentCursor = IntPtr.Zero;

    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private int _lastW = -1;
    private int _lastH = -1;
    private bool _lastVisible;
    private float _lastTl = -1;
    private float _lastTr = -1;
    private float _lastBr = -1;
    private float _lastBl = -1;
    private bool _loggedFirstShow;
    private bool _hasCustomRegion;
    private int _lastOverlayGen = -1;
    private long _lastPopupCheckTickMs = long.MinValue;
    private readonly List<(int L, int T, int R, int B, int E)> _lastCutouts = [];
    private readonly List<(int L, int T, int R, int B, int E)> _scratchCutouts = [];

    public CoreWebView2? CoreWebView2 => _coreWebView2;

    public CompositionWebViewHost(
        FrameworkElement hostElement,
        IntPtr parentHwnd,
        string windowClassName = "LumiereDCompWebViewHost",
        string logTag = "DCompWebView")
    {
        _hostElement = hostElement ?? throw new ArgumentNullException(nameof(hostElement));
        _parentHwnd = parentHwnd;
        _windowClassName = string.IsNullOrWhiteSpace(windowClassName) ? "LumiereDCompWebViewHost" : windowClassName;
        _logTag = string.IsNullOrWhiteSpace(logTag) ? "DCompWebView" : logTag;
    }

    public async Task<bool> InitializeAsync(CoreWebView2Environment env, bool isDark, CornerRadius initialRadius, bool isOccluded)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (_isDisposed) return false;

        _cornerRadius = initialRadius;
        _isOccluded = isOccluded;

        if (_parentHwnd == IntPtr.Zero && App.MainWindowInstance != null)
        {
            _parentHwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        }

        if (_parentHwnd == IntPtr.Zero)
        {
            LumiereDiagnosticsLogger.Log($"[{_logTag}] Initialize failed: parent HWND is zero.");
            return false;
        }

        if (!EnsureWindowClassRegistered(_windowClassName, _logTag))
        {
            return false;
        }

        IntPtr hInstance = GetModuleHandleW(null);
        _childHwnd = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP,
            _windowClassName,
            string.Empty,
            WS_CHILD | WS_CLIPSIBLINGS,
            0,
            0,
            1,
            1,
            _parentHwnd,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        if (_childHwnd == IntPtr.Zero)
        {
            LumiereDiagnosticsLogger.Log($"[{_logTag}] CreateWindowExW failed: win32={Marshal.GetLastWin32Error()}");
            return false;
        }

        SetWindowLongPtrW(_childHwnd, GWLP_USERDATA, GCHandle.ToIntPtr(GCHandle.Alloc(this)));

        if (!InitializeWinRtComposition())
        {
            Dispose();
            return false;
        }

        try
        {
            CoreWebView2ControllerWindowReference windowRef =
                CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)(nuint)_childHwnd);
            CoreWebView2CompositionController compController =
                await env.CreateCoreWebView2CompositionControllerAsync(windowRef).AsTask();

            if (_isDisposed || _childHwnd == IntPtr.Zero || _webViewVisual == null)
            {
                try { ((CoreWebView2Controller)compController).Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return false;
            }

            _compositionController = compController;
            _controller = compController;
            _coreWebView2 = compController.CoreWebView2;

            // Windows.UI.Composition.ContainerVisual implements IInspectable and is natively accepted by WinRT WebView2.
            _compositionController.RootVisualTarget = _webViewVisual;
            _compositionController.CursorChanged += OnCursorChanged;
            UpdateCursorFromController();

            _controller.ShouldDetectMonitorScaleChanges = true;
            _controller.DefaultBackgroundColor = isDark
                ? Color.FromArgb(255, 15, 15, 15)
                : Color.FromArgb(255, 248, 248, 248);

            HookHostEvents();
            lock (OverlayLock) { LiveHosts.Add(this); }
            SyncPlacementAndVisibility(force: true);
            LumiereDiagnosticsLogger.Log($"[{_logTag}] Composition host initialized (Windows.UI.Composition RootVisualTarget attached, rounded clip active).");
            return true;
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[{_logTag}] InitializeAsync failed: 0x{ex.HResult:X8} {ex.Message}");
            Dispose();
            return false;
        }
    }

    public void UpdateTheme(bool isDark)
    {
        if (_isDisposed || _controller == null) return;
        try
        {
            _controller.DefaultBackgroundColor = isDark
                ? Color.FromArgb(255, 15, 15, 15)
                : Color.FromArgb(255, 248, 248, 248);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    public void SetCornerRadius(CornerRadius radius)
    {
        _cornerRadius = radius;
        SyncPlacementAndVisibility(force: false);
    }

    public void SetOccluded(bool occluded)
    {
        if (_isOccluded == occluded) return;
        _isOccluded = occluded;
        SyncPlacementAndVisibility(force: false);
    }

    public void RequestSync() => SyncPlacementAndVisibility(force: false);

    private bool InitializeWinRtComposition()
    {
        try
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() == null && t_systemDispatcherQueueController == IntPtr.Zero)
            {
                DispatcherQueueOptions options = new()
                {
                    dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                    threadType = 2,    // DQTYPE_THREAD_CURRENT
                    apartmentType = 2  // DQTAT_COM_STA
                };
                int dqHr = CreateDispatcherQueueController(options, out IntPtr controllerPtr);
                if (dqHr < 0 || controllerPtr == IntPtr.Zero)
                {
                    LumiereDiagnosticsLogger.Log($"[{_logTag}] CreateDispatcherQueueController failed: 0x{dqHr:X8}");
                    return false;
                }
                t_systemDispatcherQueueController = controllerPtr;
            }

            _compositor = t_sharedCompositor ??= new Compositor();
            IntPtr compositorPtr = ((WinRT.IWinRTObject)_compositor).NativeObject.ThisPtr;
            Guid iid = IidICompositorDesktopInterop;
            int qiHr = Marshal.QueryInterface(compositorPtr, in iid, out IntPtr interopPtr);
            if (qiHr < 0 || interopPtr == IntPtr.Zero)
            {
                LumiereDiagnosticsLogger.Log($"[{_logTag}] QI(ICompositorDesktopInterop) failed: 0x{qiHr:X8}");
                return false;
            }

            IntPtr targetPtr = IntPtr.Zero;
            try
            {
                int targetHr = DesktopInterop_CreateDesktopWindowTarget(interopPtr, _childHwnd, isTopmost: false, out targetPtr);
                if (targetHr < 0 || targetPtr == IntPtr.Zero)
                {
                    LumiereDiagnosticsLogger.Log($"[{_logTag}] CreateDesktopWindowTarget failed: 0x{targetHr:X8}");
                    return false;
                }
                _desktopTarget = DesktopWindowTarget.FromAbi(targetPtr);
            }
            finally
            {
                if (targetPtr != IntPtr.Zero) Marshal.Release(targetPtr);
                Marshal.Release(interopPtr);
            }

            _rootVisual = _compositor.CreateContainerVisual();
            _webViewVisual = _compositor.CreateContainerVisual();
            _roundedRect = _compositor.CreateRoundedRectangleGeometry();
            _geometricClip = _compositor.CreateGeometricClip(_roundedRect);
            _rootVisual.Clip = _geometricClip;
            _rootVisual.Children.InsertAtTop(_webViewVisual);
            _desktopTarget.Root = _rootVisual;
            return true;
        }
        catch (Exception ex)
        {
            LumiereDiagnosticsLogger.Log($"[{_logTag}] InitializeWinRtComposition failed: 0x{ex.HResult:X8} {ex.Message}");
            return false;
        }
    }

    private void HookHostEvents()
    {
        if (_eventsHooked) return;
        _eventsHooked = true;
        _hostElement.LayoutUpdated += OnHostLayoutUpdated;
        _hostElement.SizeChanged += OnHostSizeChanged;
        _hostElement.Loaded += OnHostLoaded;
        _hostElement.Unloaded += OnHostUnloaded;
    }

    private void UnhookHostEvents()
    {
        if (!_eventsHooked) return;
        _eventsHooked = false;
        _hostElement.LayoutUpdated -= OnHostLayoutUpdated;
        _hostElement.SizeChanged -= OnHostSizeChanged;
        _hostElement.Loaded -= OnHostLoaded;
        _hostElement.Unloaded -= OnHostUnloaded;
    }

    private void OnHostLayoutUpdated(object? sender, object e) => SyncPlacementAndVisibility(force: false);
    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => SyncPlacementAndVisibility(force: false);
    private void OnHostLoaded(object sender, RoutedEventArgs e) => SyncPlacementAndVisibility(force: true);
    private void OnHostUnloaded(object sender, RoutedEventArgs e) => SetNativeVisibility(false);

    private bool IsEffectivelyVisible()
    {
        if (_isOccluded || !_hostElement.IsLoaded || _hostElement.XamlRoot == null)
        {
            return false;
        }

        if (_hostElement.ActualWidth < 1 || _hostElement.ActualHeight < 1)
        {
            return false;
        }

        DependencyObject? cur = _hostElement;
        while (cur != null)
        {
            if (cur is UIElement ui && (ui.Visibility != Visibility.Visible || ui.Opacity <= 0.001))
            {
                return false;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }

        return true;
    }

    private void SyncPlacementAndVisibility(bool force)
    {
        if (_isDisposed || _childHwnd == IntPtr.Zero) return;

        bool visible = IsEffectivelyVisible();
        if (!visible)
        {
            if (force || _lastVisible)
            {
                SetNativeVisibility(false);
            }
            return;
        }

        double scale = _hostElement.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0) scale = 1.0;

        Point origin;
        try
        {
            origin = _hostElement.TransformToVisual(null).TransformPoint(new Point(0, 0));
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            SetNativeVisibility(false);
            return;
        }

        int pxX = (int)Math.Round(origin.X * scale);
        int pxY = (int)Math.Round(origin.Y * scale);
        int pxW = Math.Max(1, (int)Math.Round(_hostElement.ActualWidth * scale));
        int pxH = Math.Max(1, (int)Math.Round(_hostElement.ActualHeight * scale));

        float maxRadius = Math.Min(pxW, pxH) * 0.5f;
        float tl = Math.Clamp((float)(_cornerRadius.TopLeft * scale), 0f, maxRadius);
        float tr = Math.Clamp((float)(_cornerRadius.TopRight * scale), 0f, maxRadius);
        float br = Math.Clamp((float)(_cornerRadius.BottomRight * scale), 0f, maxRadius);
        float bl = Math.Clamp((float)(_cornerRadius.BottomLeft * scale), 0f, maxRadius);

        bool rectChanged = force || pxX != _lastX || pxY != _lastY || pxW != _lastW || pxH != _lastH;
        bool clipChanged = force || pxW != _lastW || pxH != _lastH ||
                           Math.Abs(tl - _lastTl) > 0.05f || Math.Abs(tr - _lastTr) > 0.05f ||
                           Math.Abs(br - _lastBr) > 0.05f || Math.Abs(bl - _lastBl) > 0.05f;
        bool visChanged = force || !_lastVisible;

        if (!rectChanged && !clipChanged && !visChanged)
        {
            int curOverlayGen = System.Threading.Volatile.Read(ref s_overlayGeneration);
            long nowTick = Environment.TickCount64;
            if (!force && curOverlayGen == _lastOverlayGen &&
                _lastPopupCheckTickMs != long.MinValue && (nowTick - _lastPopupCheckTickMs) < 100)
            {
                return;
            }
            UpdateOverlayRegionClip(pxX, pxY, pxW, pxH, scale, force: curOverlayGen != _lastOverlayGen);
            return;
        }

        _lastX = pxX;
        _lastY = pxY;
        _lastW = pxW;
        _lastH = pxH;
        _lastTl = tl;
        _lastTr = tr;
        _lastBr = br;
        _lastBl = bl;

        if (rectChanged)
        {
            // Place at HWND_TOP so the DComp child HWND renders above WinUI 3's DesktopChildSiteBridge child HWND.
            uint flags = SWP_NOACTIVATE | (visChanged ? SWP_SHOWWINDOW : 0);
            SetWindowPos(_childHwnd, HWND_TOP, pxX, pxY, pxW, pxH, flags);
            if (_rootVisual != null)
            {
                _rootVisual.Size = new Vector2(pxW, pxH);
            }
            if (_webViewVisual != null)
            {
                _webViewVisual.Size = new Vector2(pxW, pxH);
            }
            if (_controller != null)
            {
                try
                {
                    _controller.Bounds = new Rect(0, 0, pxW, pxH);
                    _controller.NotifyParentWindowPositionChanged();
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                }
            }
        }

        if (clipChanged && _roundedRect != null)
        {
            float bottomR = Math.Max(br, bl);
            float topR = Math.Max(tl, tr);
            if (topR <= 0.5f && bottomR > 0.5f)
            {
                // Shift top edge above y=0 so top corners stay flush-square while bottom corners round cleanly.
                _roundedRect.Offset = new Vector2(0f, -bottomR);
                _roundedRect.Size = new Vector2(pxW, pxH + bottomR);
                _roundedRect.CornerRadius = new Vector2(bottomR, bottomR);
            }
            else
            {
                float r = Math.Max(topR, bottomR);
                _roundedRect.Offset = Vector2.Zero;
                _roundedRect.Size = new Vector2(pxW, pxH);
                _roundedRect.CornerRadius = new Vector2(r, r);
            }
        }

        if (visChanged)
        {
            SetNativeVisibility(true);
            if (!_loggedFirstShow)
            {
                _loggedFirstShow = true;
                LumiereDiagnosticsLogger.Log($"[{_logTag}] Showing HWND=0x{_childHwnd:X} at ({pxX},{pxY}) {pxW}x{pxH} r=({tl:0.#},{tr:0.#},{br:0.#},{bl:0.#}) scale={scale:0.##}");
            }
        }

        UpdateOverlayRegionClip(pxX, pxY, pxW, pxH, scale, force: rectChanged || visChanged);
    }

    private void UpdateOverlayRegionClip(int pxX, int pxY, int pxW, int pxH, double scale, bool force)
    {
        if (_childHwnd == IntPtr.Zero || _hostElement.XamlRoot == null) return;

        _scratchCutouts.Clear();

        static double ResolveElementCornerRadius(FrameworkElement el)
        {
            if (el is Microsoft.UI.Xaml.Controls.Control ctrl && ctrl.CornerRadius.TopLeft > 0)
            {
                return ctrl.CornerRadius.TopLeft;
            }
            if (el is Microsoft.UI.Xaml.Controls.Border border && border.CornerRadius.TopLeft > 0)
            {
                return border.CornerRadius.TopLeft;
            }
            if (VisualTreeHelper.GetChildrenCount(el) > 0)
            {
                DependencyObject first = VisualTreeHelper.GetChild(el, 0);
                if (first is Microsoft.UI.Xaml.Controls.Border innerBorder && innerBorder.CornerRadius.TopLeft > 0)
                {
                    return innerBorder.CornerRadius.TopLeft;
                }
                if (first is Microsoft.UI.Xaml.Controls.Control innerCtrl && innerCtrl.CornerRadius.TopLeft > 0)
                {
                    return innerCtrl.CornerRadius.TopLeft;
                }
            }
            return 8.0;
        }

        void TryAddElementCutout(FrameworkElement? el, double defaultRadiusDip)
        {
            if (el == null || !el.IsLoaded || el.Visibility != Visibility.Visible || el.Opacity <= 0.001) return;
            if (el.ActualWidth < 1 || el.ActualHeight < 1) return;
            if (!ReferenceEquals(el.XamlRoot, _hostElement.XamlRoot)) return;
            try
            {
                Rect bounds = el.TransformToVisual(null).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                int l = (int)Math.Ceiling(bounds.Left * scale);
                int t = (int)Math.Ceiling(bounds.Top * scale);
                int r = (int)Math.Floor(bounds.Right * scale);
                int b = (int)Math.Floor(bounds.Bottom * scale);

                int cl = Math.Max(0, l - pxX);
                int ct = Math.Max(0, t - pxY);
                int cr = Math.Min(pxW, r - pxX);
                int cb = Math.Min(pxH, b - pxY);
                if (cr > cl && cb > ct)
                {
                    double dipRadius = ResolveElementCornerRadius(el);
                    if (dipRadius <= 0.1) dipRadius = defaultRadiusDip;
                    int ellipse = Math.Max(0, (int)Math.Round(dipRadius * 2.0 * scale));
                    _scratchCutouts.Add((cl, ct, cr, cb, ellipse));
                }
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        try
        {
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(_hostElement.XamlRoot);
            for (int i = 0; i < popups.Count; i++)
            {
                var p = popups[i];
                if (p.IsOpen && p.Child is FrameworkElement child)
                {
                    TryAddElementCutout(child, defaultRadiusDip: 8.0);
                }
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        _lastOverlayGen = System.Threading.Volatile.Read(ref s_overlayGeneration);
        _lastPopupCheckTickMs = Environment.TickCount64;

        lock (OverlayLock)
        {
            for (int i = OverlayExclusions.Count - 1; i >= 0; i--)
            {
                if (OverlayExclusions[i].TryGetTarget(out var el))
                {
                    TryAddElementCutout(el, defaultRadiusDip: 14.0);
                }
                else
                {
                    OverlayExclusions.RemoveAt(i);
                }
            }
        }

        if (_scratchCutouts.Count == 0)
        {
            if (_hasCustomRegion || force && _lastCutouts.Count > 0)
            {
                SetWindowRgn(_childHwnd, IntPtr.Zero, true);
                _hasCustomRegion = false;
                _lastCutouts.Clear();
            }
            return;
        }

        bool changed = force || !_hasCustomRegion || _scratchCutouts.Count != _lastCutouts.Count;
        if (!changed)
        {
            for (int i = 0; i < _scratchCutouts.Count; i++)
            {
                if (_scratchCutouts[i] != _lastCutouts[i])
                {
                    changed = true;
                    break;
                }
            }
        }
        if (!changed) return;

        IntPtr baseRgn = CreateRectRgn(0, 0, pxW, pxH);
        if (baseRgn == IntPtr.Zero) return;

        for (int i = 0; i < _scratchCutouts.Count; i++)
        {
            var (l, t, r, b, ellipse) = _scratchCutouts[i];
            IntPtr cutRgn = ellipse > 0
                ? CreateRoundRectRgn(l, t, r, b, ellipse, ellipse)
                : CreateRectRgn(l, t, r, b);
            if (cutRgn != IntPtr.Zero)
            {
                CombineRgn(baseRgn, baseRgn, cutRgn, RGN_DIFF);
                DeleteObject(cutRgn);
            }
        }

        if (SetWindowRgn(_childHwnd, baseRgn, true) == 0)
        {
            DeleteObject(baseRgn);
            return;
        }

        _hasCustomRegion = true;
        _lastCutouts.Clear();
        _lastCutouts.AddRange(_scratchCutouts);
    }

    private void SetNativeVisibility(bool visible)
    {
        _lastVisible = visible;
        if (_childHwnd != IntPtr.Zero)
        {
            if (visible)
            {
                SetWindowPos(_childHwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            else
            {
                ShowWindow(_childHwnd, SW_HIDE);
            }
        }

        if (_controller != null)
        {
            try
            {
                _controller.IsVisible = visible;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    private void OnCursorChanged(CoreWebView2CompositionController sender, object args)
    {
        UpdateCursorFromController();
        if (_childHwnd != IntPtr.Zero && GetCursorPos(out POINT pt) && WindowFromPoint(pt) == _childHwnd)
        {
            SetCursor(_currentCursor);
        }
    }

    private void UpdateCursorFromController()
    {
        if (_compositionController == null) return;
        try
        {
            CoreCursor? cursor = _compositionController.Cursor;
            _currentCursor = LoadCursorW(IntPtr.Zero, (IntPtr)MapCoreCursorId(cursor?.Type ?? CoreCursorType.Arrow));
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static int MapCoreCursorId(CoreCursorType type) => type switch
    {
        CoreCursorType.IBeam => 32513,
        CoreCursorType.Wait => 32514,
        CoreCursorType.Cross => 32515,
        CoreCursorType.UpArrow => 32516,
        CoreCursorType.SizeNorthwestSoutheast => 32642,
        CoreCursorType.SizeNortheastSouthwest => 32643,
        CoreCursorType.SizeWestEast => 32644,
        CoreCursorType.SizeNorthSouth => 32645,
        CoreCursorType.SizeAll => 32646,
        CoreCursorType.UniversalNo => 32648,
        CoreCursorType.Hand => 32649,
        CoreCursorType.Help => 32651,
        _ => 32512
    };

    private bool IsInsideRoundedRect(int cx, int cy)
    {
        if (cx < 0 || cy < 0 || cx >= _lastW || cy >= _lastH) return false;
        if (CheckCorner(cx, cy, _lastTl)) return false;
        if (CheckCorner(_lastW - 1 - cx, cy, _lastTr)) return false;
        if (CheckCorner(_lastW - 1 - cx, _lastH - 1 - cy, _lastBr)) return false;
        if (CheckCorner(cx, _lastH - 1 - cy, _lastBl)) return false;
        return true;

        static bool CheckCorner(float dxCorner, float dyCorner, float r)
        {
            if (r <= 0.5f || dxCorner >= r || dyCorner >= r) return false;
            float dx = r - dxCorner;
            float dy = r - dyCorner;
            return (dx * dx) + (dy * dy) > (r * r);
        }
    }

    private IntPtr HandleWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_isDisposed)
        {
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case WM_ERASEBKGND:
                return (IntPtr)1;
            case WM_NCHITTEST:
                {
                    POINT pt = new() { X = LoWord(lParam), Y = HiWord(lParam) };
                    ScreenToClient(hwnd, ref pt);
                    return (IntPtr)(IsInsideRoundedRect(pt.X, pt.Y) ? HTCLIENT : HTTRANSPARENT);
                }
            case WM_SETCURSOR:
                if (LoWord(lParam) == HTCLIENT && _currentCursor != IntPtr.Zero)
                {
                    SetCursor(_currentCursor);
                    return (IntPtr)1;
                }
                break;
            case WM_SETFOCUS:
                try { _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return IntPtr.Zero;
            case WM_MOUSEMOVE:
                EnsureTrackMouseLeave(hwnd);
                ForwardMouse(CoreWebView2MouseEventKind.Move, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_MOUSELEAVE:
                _trackingMouseLeave = false;
                ForwardMouse(CoreWebView2MouseEventKind.Leave, IntPtr.Zero, 0, new Point(0, 0));
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
                SetCapture(hwnd);
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.LeftButtonDown, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                ReleaseCapture();
                ForwardMouse(CoreWebView2MouseEventKind.LeftButtonUp, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_LBUTTONDBLCLK:
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.LeftButtonDoubleClick, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_RBUTTONDOWN:
                SetCapture(hwnd);
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.RightButtonDown, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                ReleaseCapture();
                ForwardMouse(CoreWebView2MouseEventKind.RightButtonUp, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_RBUTTONDBLCLK:
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.RightButtonDoubleClick, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_MBUTTONDOWN:
                SetCapture(hwnd);
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.MiddleButtonDown, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_MBUTTONUP:
                ReleaseCapture();
                ForwardMouse(CoreWebView2MouseEventKind.MiddleButtonUp, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_MBUTTONDBLCLK:
                FocusHost();
                ForwardMouse(CoreWebView2MouseEventKind.MiddleButtonDoubleClick, wParam, 0, ClientPoint(lParam));
                return IntPtr.Zero;
            case WM_XBUTTONDOWN:
                ForwardMouse(CoreWebView2MouseEventKind.XButtonDown, wParam, (uint)(ushort)HiWord(wParam), ClientPoint(lParam));
                return (IntPtr)1;
            case WM_XBUTTONUP:
                ForwardMouse(CoreWebView2MouseEventKind.XButtonUp, wParam, (uint)(ushort)HiWord(wParam), ClientPoint(lParam));
                return (IntPtr)1;
            case WM_XBUTTONDBLCLK:
                ForwardMouse(CoreWebView2MouseEventKind.XButtonDoubleClick, wParam, (uint)(ushort)HiWord(wParam), ClientPoint(lParam));
                return (IntPtr)1;
            case WM_MOUSEWHEEL:
            case WM_MOUSEHWHEEL:
                {
                    POINT pt = new() { X = LoWord(lParam), Y = HiWord(lParam) };
                    ScreenToClient(hwnd, ref pt);
                    uint wheelData = unchecked((uint)HiWord(wParam));
                    CoreWebView2MouseEventKind kind = msg == WM_MOUSEWHEEL
                        ? CoreWebView2MouseEventKind.Wheel
                        : CoreWebView2MouseEventKind.HorizontalWheel;
                    ForwardMouse(kind, wParam, wheelData, new Point(pt.X, pt.Y));
                    return IntPtr.Zero;
                }
            case WM_DESTROY:
                {
                    lock (OverlayLock) { LiveHosts.Remove(this); }
                    IntPtr handlePtr = GetWindowLongPtrW(hwnd, GWLP_USERDATA);
                    SetWindowLongPtrW(hwnd, GWLP_USERDATA, IntPtr.Zero);
                    if (_childHwnd == hwnd) _childHwnd = IntPtr.Zero;
                    if (handlePtr != IntPtr.Zero)
                    {
                        try { GCHandle.FromIntPtr(handlePtr).Free(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    }
                    return IntPtr.Zero;
                }
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void FocusHost()
    {
        if (_childHwnd != IntPtr.Zero)
        {
            SetFocus(_childHwnd);
        }
        try
        {
            _controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private unsafe void EnsureTrackMouseLeave(IntPtr hwnd)
    {
        if (_trackingMouseLeave) return;
        _trackingMouseLeave = true;
        TRACKMOUSEEVENT tme = new()
        {
            cbSize = (uint)sizeof(TRACKMOUSEEVENT),
            dwFlags = TME_LEAVE,
            hwndTrack = hwnd,
            dwHoverTime = 0
        };
        TrackMouseEvent(ref tme);
    }

    private void ForwardMouse(CoreWebView2MouseEventKind kind, IntPtr wParam, uint mouseData, Point point)
    {
        if (_compositionController == null || _isDisposed) return;
        try
        {
            _compositionController.SendMouseInput(kind, MapVirtualKeys(wParam), mouseData, point);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private static CoreWebView2MouseEventVirtualKeys MapVirtualKeys(IntPtr wParam)
    {
        int raw = (int)(wParam.ToInt64() & 0xFFFF);
        CoreWebView2MouseEventVirtualKeys keys = CoreWebView2MouseEventVirtualKeys.None;
        if ((raw & MK_LBUTTON) != 0) keys |= CoreWebView2MouseEventVirtualKeys.LeftButton;
        if ((raw & MK_RBUTTON) != 0) keys |= CoreWebView2MouseEventVirtualKeys.RightButton;
        if ((raw & MK_SHIFT) != 0) keys |= CoreWebView2MouseEventVirtualKeys.Shift;
        if ((raw & MK_CONTROL) != 0) keys |= CoreWebView2MouseEventVirtualKeys.Control;
        if ((raw & MK_MBUTTON) != 0) keys |= CoreWebView2MouseEventVirtualKeys.MiddleButton;
        if ((raw & MK_XBUTTON1) != 0) keys |= CoreWebView2MouseEventVirtualKeys.XButton1;
        if ((raw & MK_XBUTTON2) != 0) keys |= CoreWebView2MouseEventVirtualKeys.XButton2;
        return keys;
    }

    private static int LoWord(IntPtr value) => (short)(value.ToInt64() & 0xFFFF);
    private static int HiWord(IntPtr value) => (short)((value.ToInt64() >> 16) & 0xFFFF);
    private static Point ClientPoint(IntPtr lParam) => new(LoWord(lParam), HiWord(lParam));

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        lock (OverlayLock) { LiveHosts.Remove(this); }

        UnhookHostEvents();

        if (_compositionController != null)
        {
            try { _compositionController.CursorChanged -= OnCursorChanged; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            try { _compositionController.RootVisualTarget = null; } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        if (_controller != null)
        {
            try { _controller.Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _controller = null;
        }

        _compositionController = null;
        _coreWebView2 = null;

        try
        {
            if (_desktopTarget != null) _desktopTarget.Root = null;
            if (_rootVisual != null)
            {
                _rootVisual.Clip = null;
                _rootVisual.Children.RemoveAll();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

        _geometricClip?.Dispose();
        _geometricClip = null;
        _roundedRect?.Dispose();
        _roundedRect = null;
        _webViewVisual?.Dispose();
        _webViewVisual = null;
        _rootVisual?.Dispose();
        _rootVisual = null;
        _desktopTarget?.Dispose();
        _desktopTarget = null;
        // _compositor is shared per UI thread via t_sharedCompositor — never dispose it per host.
        _compositor = null;

        if (_childHwnd != IntPtr.Zero)
        {
            IntPtr hwnd = _childHwnd;
            _childHwnd = IntPtr.Zero;
            IntPtr handlePtr = GetWindowLongPtrW(hwnd, GWLP_USERDATA);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, IntPtr.Zero);
            DestroyWindow(hwnd);
            if (handlePtr != IntPtr.Zero)
            {
                try { GCHandle.FromIntPtr(handlePtr).Free(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
        }
    }

    private static unsafe bool EnsureWindowClassRegistered(string classNameValue, string logTag)
    {
        if (RegisteredClasses.ContainsKey(classNameValue))
        {
            return true;
        }

        lock (ClassLock)
        {
            if (RegisteredClasses.ContainsKey(classNameValue))
            {
                return true;
            }

            IntPtr hInstance = GetModuleHandleW(null);
            fixed (char* className = classNameValue)
            {
                WNDCLASSEXW wc = new()
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(PinnedWndProc),
                    cbClsExtra = 0,
                    cbWndExtra = 0,
                    hInstance = hInstance,
                    hIcon = IntPtr.Zero,
                    hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)32512),
                    hbrBackground = IntPtr.Zero,
                    lpszMenuName = null,
                    lpszClassName = className,
                    hIconSm = IntPtr.Zero
                };

                ushort atom = RegisterClassExW(ref wc);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                    {
                        LumiereDiagnosticsLogger.Log($"[{logTag}] RegisterClassExW failed: win32={err}");
                        return false;
                    }
                }
            }

            RegisteredClasses[classNameValue] = true;
            return true;
        }
    }

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        IntPtr ptr = GetWindowLongPtrW(hwnd, GWLP_USERDATA);
        if (ptr != IntPtr.Zero && GCHandle.FromIntPtr(ptr).Target is CompositionWebViewHost host)
        {
            return host.HandleWndProc(hwnd, msg, wParam, lParam);
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    // ── ICompositorDesktopInterop slot 3 (verified against Windows SDK 10.0.28000.0 windows.ui.composition.interop.h) ──

    private static unsafe int DesktopInterop_CreateDesktopWindowTarget(IntPtr interop, IntPtr hwndTarget, bool isTopmost, out IntPtr result)
    {
        IntPtr local = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(void***)interop)[3])(interop, hwndTarget, isTopmost ? 1 : 0, &local);
        result = local;
        return hr;
    }

    // ── Win32 / CoreMessaging interop ──────────────────────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("CoreMessaging.dll", ExactSpelling = true)]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr dispatcherQueueController);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hwndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ScreenToClient(IntPtr hwnd, ref POINT lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int iMode);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}
