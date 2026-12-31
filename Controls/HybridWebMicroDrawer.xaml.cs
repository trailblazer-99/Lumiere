using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Windows.System;
using Windows.UI.ViewManagement;

namespace LumiereMediaPlayer.Controls;

/// <summary>
/// Lightweight, shared-cookie contextual WebView2 drawer for actions blocked by official native APIs
/// (Twitch Follow/Subs/Drops/Channel Points/Polls/VOD Chat Replay; YouTube Community/Bell/embed-blocked 101/150).
/// Strictly follows <c>lumiere-memory-optimization</c>: lazy initialization, <c>MemoryUsageTargetLevel.Low</c>
/// before <c>TrySuspendAsync()</c> when hidden, and full disposal on page teardown.
/// </summary>
public sealed partial class HybridWebMicroDrawer : UserControl
{
    private static readonly TimeSpan IdleDisposeGrace = TimeSpan.FromSeconds(15);
    private static readonly UISettings s_uiSettings = new();

    private WebView2? _webView;
    private DispatcherTimer? _idleDisposeTimer;
    private IDisposable? _memoryTrimToken;
    private Storyboard? _drawerStoryboard;
    private WeakReference<Control>? _previousFocusedControl;
    private (string Url, string Title, bool IsDark)? _pendingOpen;
    private int _openGen;
    private bool _isInitializing;
    private bool _isDisposed;
    private bool _isSuspended;
    private string _currentUrl = string.Empty;
    private bool _isDark = true;

    public event EventHandler<string>? PromoteToFullWebRequested;
    public event EventHandler? DrawerClosed;

    public bool IsOpen => Visibility == Visibility.Visible;
    public string CurrentUrl => _currentUrl;

    public HybridWebMicroDrawer()
    {
        InitializeComponent();
    }

    public async Task OpenAsync(string url, string title, bool isDark)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        bool wasOpen = IsOpen;
        if (!wasOpen && XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is Control focusedCtrl)
        {
            _previousFocusedControl = new WeakReference<Control>(focusedCtrl);
        }

        StopIdleDisposeTimer();
        _drawerStoryboard?.Stop();
        _drawerStoryboard = null;
        int gen = System.Threading.Interlocked.Increment(ref _openGen);
        _isDisposed = false;
        _isDark = isDark;
        _currentUrl = url;
        DrawerTitleText.Text = string.IsNullOrWhiteSpace(title) ? "Web Actions" : title;
        ToolTipService.SetToolTip(DrawerTitleText, DrawerTitleText.Text);
        DrawerErrorOverlay.Visibility = Visibility.Collapsed;
        DrawerLoadingOverlay.Visibility = Visibility.Visible;
        UpdateResponsiveWidth();
        Visibility = Visibility.Visible;
        if (!wasOpen)
        {
            PlayDrawerTransition(opening: true, gen);
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (IsOpen && !_isDisposed) DrawerCloseButton.Focus(FocusState.Programmatic);
            });
        }
        CompositionWebViewHost.RegisterOverlayExclusion(DrawerSurface);
        EnsureMemoryTrimHook();

        if (_isInitializing)
        {
            _pendingOpen = (url, DrawerTitleText.Text, isDark);
            return;
        }

        bool ready = await EnsureWebViewAsync(isDark);
        if (_pendingOpen is { } queued && !_isDisposed && IsOpen)
        {
            _pendingOpen = null;
            if (!string.Equals(queued.Url, url, StringComparison.Ordinal))
            {
                await OpenAsync(queued.Url, queued.Title, queued.IsDark);
                return;
            }
        }
        if (!ready || _isDisposed || gen != System.Threading.Volatile.Read(ref _openGen) || !IsOpen || _webView?.CoreWebView2 == null)
        {
            if (_webView?.CoreWebView2 != null && !IsOpen && !_isDisposed)
            {
                _ = StreamingWebViewHelper.TrySuspendLowMemoryAsync(_webView.CoreWebView2, "HybridDrawer");
                _isSuspended = true;
                StartIdleDisposeTimer();
            }
            return;
        }

        try
        {
            if (_isSuspended)
            {
                StreamingWebViewHelper.ResumeNormalMemory(_webView.CoreWebView2);
                _isSuspended = false;
            }
            else
            {
                _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            _webView.CoreWebView2.Profile.PreferredColorScheme = isDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
            _webView.CoreWebView2.Navigate(url);
            LumiereDiagnosticsLogger.Log($"[HybridDrawer] Opened {uri.Host}{uri.AbsolutePath}");
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            DrawerLoadingOverlay.Visibility = Visibility.Collapsed;
            DrawerErrorText.Text = "Could not load this Twitch/YouTube action right now.";
            DrawerErrorOverlay.Visibility = Visibility.Visible;
        }
    }

    public void UpdateTheme(bool isDark)
    {
        _isDark = isDark;
        if (_webView?.CoreWebView2 != null && !_isDisposed)
        {
            try
            {
                _webView.CoreWebView2.Profile.PreferredColorScheme = isDark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    public async Task SuspendForOverlayAsync()
    {
        CoreWebView2? core = _webView?.CoreWebView2;
        if (core != null && !_isDisposed && !_isSuspended)
        {
            bool ok = await StreamingWebViewHelper.TrySuspendLowMemoryAsync(core, "HybridDrawer");
            if (ok) _isSuspended = true;
        }
    }

    public async Task CloseAndSuspendAsync()
    {
        int gen = System.Threading.Interlocked.Increment(ref _openGen);
        _pendingOpen = null;
        if (IsOpen)
        {
            PlayDrawerTransition(opening: false, gen);
        }
        else
        {
            Visibility = Visibility.Collapsed;
            CompositionWebViewHost.UnregisterOverlayExclusion(DrawerSurface);
        }
        RestorePreviousFocus();
        CoreWebView2? core = _webView?.CoreWebView2;
        if (core != null && !_isDisposed)
        {
            bool ok = await StreamingWebViewHelper.TrySuspendLowMemoryAsync(core, "HybridDrawer");
            if (ok) _isSuspended = true;
            if (!_isDisposed && !IsOpen)
            {
                StartIdleDisposeTimer();
            }
        }
        DrawerClosed?.Invoke(this, EventArgs.Empty);
    }

    private void PlayDrawerTransition(bool opening, int gen)
    {
        _drawerStoryboard?.Stop();
        _drawerStoryboard = null;
        bool reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !s_uiSettings.AnimationsEnabled;
        if (reduceMotion)
        {
            DrawerSlideTransform.X = 0;
            DrawerSurface.Opacity = opening ? 1.0 : 0.0;
            if (!opening)
            {
                Visibility = Visibility.Collapsed;
                CompositionWebViewHost.UnregisterOverlayExclusion(DrawerSurface);
            }
            return;
        }

        double fromX = opening ? 32.0 : DrawerSlideTransform.X;
        double toX = opening ? 0.0 : 32.0;
        double fromOpacity = opening ? 0.0 : DrawerSurface.Opacity;
        double toOpacity = opening ? 1.0 : 0.0;
        var duration = new Duration(TimeSpan.FromMilliseconds(opening ? 220 : 160));
        var ease = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };

        DrawerSlideTransform.X = fromX;
        DrawerSurface.Opacity = fromOpacity;

        var sb = new Storyboard();
        var xAnim = new DoubleAnimation { From = fromX, To = toX, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(xAnim, DrawerSlideTransform);
        Storyboard.SetTargetProperty(xAnim, "X");
        var opAnim = new DoubleAnimation { From = fromOpacity, To = toOpacity, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(opAnim, DrawerSurface);
        Storyboard.SetTargetProperty(opAnim, "Opacity");
        sb.Children.Add(xAnim);
        sb.Children.Add(opAnim);
        sb.Completed += (_, _) =>
        {
            if (ReferenceEquals(_drawerStoryboard, sb)) _drawerStoryboard = null;
            if (!opening && gen == System.Threading.Volatile.Read(ref _openGen))
            {
                Visibility = Visibility.Collapsed;
                DrawerSlideTransform.X = 0;
                DrawerSurface.Opacity = 1.0;
                CompositionWebViewHost.UnregisterOverlayExclusion(DrawerSurface);
                if (!_isDisposed && _webView != null) StartIdleDisposeTimer();
            }
        };
        _drawerStoryboard = sb;
        sb.Begin();
    }

    private void RestorePreviousFocus()
    {
        if (_previousFocusedControl != null && _previousFocusedControl.TryGetTarget(out Control? target))
        {
            _previousFocusedControl = null;
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { target.Focus(FocusState.Programmatic); }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            });
        }
    }

    private void OnDrawerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && IsOpen)
        {
            e.Handled = true;
            _ = CloseAndSuspendAsync();
        }
    }

    private void DisposeWebViewOnly()
    {
        WebView2? wv = _webView;
        _webView = null;
        if (wv != null)
        {
            try
            {
                if (wv.CoreWebView2 != null)
                {
                    wv.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                    wv.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
                    wv.CoreWebView2.ProcessFailed -= OnProcessFailed;
                    wv.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                }
                wv.Close();
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
            WebViewHostGrid.Children.Remove(wv);
        }
    }

    public void DisposeDrawer()
    {
        System.Threading.Interlocked.Increment(ref _openGen);
        _pendingOpen = null;
        _drawerStoryboard?.Stop();
        _drawerStoryboard = null;
        StopIdleDisposeTimer();
        try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        _memoryTrimToken = null;
        _isDisposed = true;
        _isSuspended = false;
        Visibility = Visibility.Collapsed;
        DrawerSlideTransform.X = 0;
        DrawerSurface.Opacity = 1.0;
        CompositionWebViewHost.UnregisterOverlayExclusion(DrawerSurface);
        DisposeWebViewOnly();
    }

    private void EnsureMemoryTrimHook()
    {
        if (_memoryTrimToken != null) return;
        _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction("HybridWebMicroDrawer", tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!IsOpen && _webView != null)
                    {
                        DisposeDrawer();
                    }
                });
            }
        });
    }

    private void StartIdleDisposeTimer()
    {
        if (_idleDisposeTimer == null)
        {
            _idleDisposeTimer = new DispatcherTimer { Interval = IdleDisposeGrace };
            _idleDisposeTimer.Tick += OnIdleDisposeTimerTick;
        }
        _idleDisposeTimer.Stop();
        _idleDisposeTimer.Start();
    }

    private void StopIdleDisposeTimer()
    {
        if (_idleDisposeTimer != null)
        {
            _idleDisposeTimer.Stop();
        }
    }

    private void OnIdleDisposeTimerTick(object? sender, object e)
    {
        StopIdleDisposeTimer();
        if (!IsOpen && _webView != null)
        {
            LumiereDiagnosticsLogger.Log("[HybridDrawer] Idle grace expired — disposing WebView2.");
            DisposeDrawer();
        }
    }

    private async Task<bool> EnsureWebViewAsync(bool isDark)
    {
        if (_webView?.CoreWebView2 != null) return true;
        if (_isInitializing) return false;

        _isInitializing = true;
        WebView2? created = null;
        try
        {
            created = StreamingWebViewHelper.CreateHostControl(isDark);
            _webView = created;
            WebViewHostGrid.Children.Add(created);

            CoreWebView2Environment env = await StreamingWebViewHelper.GetOrCreateEnvironmentAsync();
            if (_isDisposed || !ReferenceEquals(_webView, created))
            {
                WebViewHostGrid.Children.Remove(created);
                try { created.Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return false;
            }

            await created.EnsureCoreWebView2Async(env);
            if (_isDisposed || !ReferenceEquals(_webView, created) || created.CoreWebView2 == null)
            {
                WebViewHostGrid.Children.Remove(created);
                try { created.Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                return false;
            }

            StreamingWebViewHelper.ConfigureCoreWebView2(created.CoreWebView2, isDark);
            created.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            created.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            created.CoreWebView2.ProcessFailed += OnProcessFailed;
            created.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            // Forward unhandled Escape when WebView2 owns HWND focus (lets web modals close first).
            try
            {
                await created.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    "if (window.top === window) { document.addEventListener('keydown', function(e) { " +
                    "if (e.key === 'Escape' && !e.isComposing && !e.ctrlKey && !e.altKey && !e.metaKey && !document.fullscreenElement) { " +
                    "var ev = e; setTimeout(function() { if (!ev.defaultPrevented && window.chrome && window.chrome.webview) { " +
                    "window.chrome.webview.postMessage('__lumiere_drawer_escape__'); } }, 0); } }, false); }");
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            DisposeWebViewOnly();
            DrawerLoadingOverlay.Visibility = Visibility.Collapsed;
            DrawerErrorText.Text = "Unable to initialize the Web actions drawer.";
            DrawerErrorOverlay.Visibility = Visibility.Visible;
            return false;
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_isDisposed) return;
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            DrawerLoadingOverlay.Visibility = Visibility.Collapsed;
            if (!args.IsSuccess && !StreamingWebViewHelper.IsBenignNavigationCancellation(args.WebErrorStatus))
            {
                DrawerErrorText.Text = "Could not load this page. Try opening full Web view.";
                DrawerErrorOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                DrawerErrorOverlay.Visibility = Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(sender.Source))
                {
                    _currentUrl = sender.Source;
                }
            }
        });
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            try { sender.Navigate(uri.ToString()); }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_isDisposed || !IsOpen) return;
        if (!Uri.TryCreate(args.Source, UriKind.Absolute, out Uri? src) ||
            !string.Equals(src.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        try
        {
            if (string.Equals(args.TryGetWebMessageAsString(), "__lumiere_drawer_escape__", StringComparison.Ordinal))
            {
                DispatcherQueue?.TryEnqueue(() =>
                {
                    if (!_isDisposed && IsOpen)
                    {
                        _ = CloseAndSuspendAsync();
                    }
                });
            }
        }
        catch (ArgumentException) { /* non-string payload */ }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
    }

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            DrawerLoadingOverlay.Visibility = Visibility.Collapsed;
            DrawerErrorText.Text = "Web drawer process stopped. Retry to reload.";
            DrawerErrorOverlay.Visibility = Visibility.Visible;
        });
    }

    private void OnPromoteFullWebClick(object sender, RoutedEventArgs e)
    {
        string target = _currentUrl;
        // Dispose synchronously BEFORE opening full Web mode so two full WebView2 renderers never coexist.
        DisposeDrawer();
        DrawerClosed?.Invoke(this, EventArgs.Empty);
        PromoteToFullWebRequested?.Invoke(this, target);
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await CloseAndSuspendAsync();
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void OnDrawerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveWidth();
    }

    private void OnDrawerUnloaded(object sender, RoutedEventArgs e)
    {
        if (_idleDisposeTimer != null)
        {
            _idleDisposeTimer.Stop();
            _idleDisposeTimer.Tick -= OnIdleDisposeTimerTick;
            _idleDisposeTimer = null;
        }
        DisposeDrawer();
    }

    private void UpdateResponsiveWidth()
    {
        if (ActualWidth > 0)
        {
            double target = Math.Clamp(ActualWidth - 24, 280, 440);
            if (double.IsNaN(DrawerSurface.Width) || Math.Abs(DrawerSurface.Width - target) > 1.0)
            {
                DrawerSurface.Width = target;
            }
        }
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_currentUrl))
            {
                await OpenAsync(_currentUrl, DrawerTitleText.Text, _isDark);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }
}
