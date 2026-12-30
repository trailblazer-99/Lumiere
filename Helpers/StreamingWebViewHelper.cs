using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;

namespace LumiereMediaPlayer.Helpers
{
    /// <summary>
    /// Common contract implemented by full-bleed embedded WebView2 streaming tabs
    /// (YouTube, Twitch, Netflix, Prime Video).
    /// </summary>
    internal interface IStreamingWebViewPage
    {
        bool CanGoBack { get; }
        void GoBack();
        void SetFullscreenPresentation(bool isFullScreen);
    }

    /// <summary>
    /// Shared WebView2 lifecycle, theme configuration, history/fullscreen wiring, and cleanup
    /// host for full-bleed streaming provider tabs.
    /// </summary>
    internal sealed class StreamingWebViewHost
    {
        private readonly Grid _webViewContainer;
        private readonly UIElement _loadingOverlay;
        private readonly UIElement _errorOverlay;
        private readonly DispatcherQueue _dispatcherQueue;
        private readonly Func<string> _getTargetUrl;
        private readonly Action<bool> _setFullscreenPresentation;
        private readonly string _logTag;
        private readonly Func<Task<CoreWebView2Environment>> _getEnvironmentAsync;
        private readonly Func<CoreWebView2, Task>? _configureCoreWebView2Async;
        private readonly Action<CoreWebView2>? _detachCoreWebView2;
        private readonly Action<string>? _onSourceChanged;
        private readonly Action<bool>? _onLoadingChanged;

        private WebView2? _webView;
        private bool _isInitialized;
        private bool _isInitializing;
        private bool _isDisposed;
        private bool _isSuspended;
        private string? _pendingUrl;
        private CancellationTokenSource? _navDelayCts;
        private IDisposable? _memoryTrimToken;

        public StreamingWebViewHost(
            Grid webViewContainer,
            UIElement loadingOverlay,
            UIElement errorOverlay,
            DispatcherQueue dispatcherQueue,
            Func<string> getTargetUrl,
            Action<bool> setFullscreenPresentation,
            string logTag,
            Func<Task<CoreWebView2Environment>>? getEnvironmentAsync = null,
            Func<CoreWebView2, Task>? configureCoreWebView2Async = null,
            Action<CoreWebView2>? detachCoreWebView2 = null,
            Action<string>? onSourceChanged = null,
            Action<bool>? onLoadingChanged = null)
        {
            _webViewContainer = webViewContainer;
            _loadingOverlay = loadingOverlay;
            _errorOverlay = errorOverlay;
            _dispatcherQueue = dispatcherQueue;
            _getTargetUrl = getTargetUrl;
            _setFullscreenPresentation = setFullscreenPresentation;
            _logTag = logTag;
            _getEnvironmentAsync = getEnvironmentAsync ?? StreamingWebViewHelper.GetOrCreateEnvironmentAsync;
            _configureCoreWebView2Async = configureCoreWebView2Async;
            _detachCoreWebView2 = detachCoreWebView2;
            _onSourceChanged = onSourceChanged;
            _onLoadingChanged = onLoadingChanged;
        }

        private void SetLoadingVisible(bool visible)
        {
            _loadingOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            _onLoadingChanged?.Invoke(visible);
        }

        public bool CanGoBack => _webView?.CanGoBack ?? false;

        public void GoBack()
        {
            if (_webView?.CanGoBack == true)
            {
                _webView.GoBack();
            }
        }

        public void UpdateTheme(bool isDark)
        {
            if (_isDisposed || _webView?.CoreWebView2 == null) return;
            try
            {
                _webView.CoreWebView2.Profile.PreferredColorScheme = isDark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        }

        public async Task SuspendLowMemoryAsync()
        {
            if (_isDisposed || _webView?.CoreWebView2 == null) return;
            bool ok = await StreamingWebViewHelper.TrySuspendLowMemoryAsync(_webView.CoreWebView2, _logTag);
            if (ok) _isSuspended = true;
        }

        public void ResumeNormalMemory()
        {
            if (_isDisposed || _webView?.CoreWebView2 == null) return;
            StreamingWebViewHelper.ResumeNormalMemory(_webView.CoreWebView2);
            _isSuspended = false;
        }

        public void MarkActiveAndNavigateIfReady(string? overrideUrl = null)
        {
            _isDisposed = false;
            _hasSucceededNavigation = false;
            string url = !string.IsNullOrWhiteSpace(overrideUrl) ? overrideUrl : _getTargetUrl();
            if (_isInitialized && _webView?.CoreWebView2 != null)
            {
                try
                {
                    if (_isSuspended)
                    {
                        ResumeNormalMemory();
                    }
                    else
                    {
                        _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    }
                    SetLoadingVisible(true);
                    _errorOverlay.Visibility = Visibility.Collapsed;
                    _webView.CoreWebView2.Navigate(url);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[{_logTag}] Navigate error: {ex.Message}");
                }
            }
            else if (_isInitializing)
            {
                _pendingUrl = url;
            }
            else if (_webView == null)
            {
                _pendingUrl = overrideUrl;
                _ = InitializeAsync();
            }
        }

        public void InvalidateWebViewLayout()
        {
            if (_webView != null && !_isDisposed)
            {
                _webView.InvalidateMeasure();
                _webView.InvalidateArrange();
            }
        }

        public void Retry()
        {
            _errorOverlay.Visibility = Visibility.Collapsed;
            SetLoadingVisible(true);
            _hasSucceededNavigation = false;
            if (_isInitialized && _webView?.CoreWebView2 != null)
            {
                ResumeNormalMemory();
                _webView.CoreWebView2.Navigate(_getTargetUrl());
            }
            else
            {
                _isDisposed = false;
                _ = InitializeAsync();
            }
        }

        public async Task InitializeAsync()
        {
            if (_isDisposed || _isInitializing) return;
            _isInitializing = true;
            try
            {
                if (_webView == null)
                {
                    bool isDark = StreamingWebViewHelper.IsDarkTheme();
                    var webView = StreamingWebViewHelper.CreateHostControl(isDark);

                    _webView = webView;
                    _webViewContainer.Children.Add(webView);

                    var env = await _getEnvironmentAsync();
                    if (_isDisposed || !ReferenceEquals(_webView, webView))
                    {
                        _webViewContainer.Children.Remove(webView);
                        try { webView.Close(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                        return;
                    }

                    await webView.EnsureCoreWebView2Async(env);
                    if (_isDisposed || !ReferenceEquals(_webView, webView) || webView.CoreWebView2 == null)
                    {
                        _webViewContainer.Children.Remove(webView);
                        try { webView.Close(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                        return;
                    }

                    StreamingWebViewHelper.ConfigureCoreWebView2(webView.CoreWebView2, isDark);
                    if (_configureCoreWebView2Async != null)
                    {
                        await _configureCoreWebView2Async(webView.CoreWebView2);
                        if (_isDisposed || !ReferenceEquals(_webView, webView) || webView.CoreWebView2 == null)
                        {
                            _webViewContainer.Children.Remove(webView);
                            try { webView.Close(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                            return;
                        }
                    }

                    webView.CoreWebView2.NavigationStarting += OnNavigationStarting;
                    webView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
                    webView.CoreWebView2.ContainsFullScreenElementChanged += OnWebViewContainsFullScreenElementChanged;
                    webView.CoreWebView2.HistoryChanged += OnWebViewHistoryChanged;
                    webView.CoreWebView2.ProcessFailed += OnWebViewProcessFailed;
                    webView.CoreWebView2.NewWindowRequested += OnWebViewNewWindowRequested;
                    if (_onSourceChanged != null)
                    {
                        webView.CoreWebView2.SourceChanged += OnWebViewSourceChanged;
                    }
                    _memoryTrimToken?.Dispose();
                    _memoryTrimToken = MemoryTrimHelper.RegisterTrimAction($"StreamingWebViewHost:{_logTag}", tier =>
                    {
                        if (tier >= MemoryTrimTier.Deep && !_isDisposed)
                        {
                            _dispatcherQueue.TryEnqueue(() => { _ = SuspendLowMemoryAsync(); });
                        }
                    });
                    _isInitialized = true;
                }

                if (_isInitialized && !_isDisposed && _webView?.CoreWebView2 != null)
                {
                    string target = !string.IsNullOrWhiteSpace(_pendingUrl) ? _pendingUrl : _getTargetUrl();
                    _pendingUrl = null;
                    _hasSucceededNavigation = false;
                    _webViewContainer.InvalidateMeasure();
                    _webView.InvalidateMeasure();
                    _webView.InvalidateArrange();
                    _webView.CoreWebView2.Navigate(target);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[{_logTag}] Failed to initialize WebView2: {ex.Message}");
                if (!_isInitialized && _webView != null)
                {
                    var partial = _webView;
                    _webView = null;
                    try { _webViewContainer.Children.Remove(partial); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                    try { partial.Close(); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }
                if (!_isDisposed)
                {
                    SetLoadingVisible(false);
                    _errorOverlay.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _isInitializing = false;
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _isSuspended = false;
            _hasSucceededNavigation = false;
            _pendingUrl = null;
            CancelPendingNavDelay();
            SetLoadingVisible(false);
            try { _memoryTrimToken?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            _memoryTrimToken = null;
            _setFullscreenPresentation(false);
            if (_webView != null)
            {
                try
                {
                    if (StreamingWebViewHelper.ShouldExitFullscreenOnDispose())
                    {
                        App.MainWindowInstance?.SetFullScreenMode(false);
                    }
                    if (_isInitialized && _webView.CoreWebView2 != null)
                    {
                        _webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                        _webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                        _webView.CoreWebView2.ContainsFullScreenElementChanged -= OnWebViewContainsFullScreenElementChanged;
                        _webView.CoreWebView2.HistoryChanged -= OnWebViewHistoryChanged;
                        _webView.CoreWebView2.ProcessFailed -= OnWebViewProcessFailed;
                        _webView.CoreWebView2.NewWindowRequested -= OnWebViewNewWindowRequested;
                        if (_onSourceChanged != null)
                        {
                            _webView.CoreWebView2.SourceChanged -= OnWebViewSourceChanged;
                        }
                        _detachCoreWebView2?.Invoke(_webView.CoreWebView2);
                    }
                    _webView.Close();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[{_logTag}] Exception during WebView2 disposal: {ex.Message}");
                }

                _webViewContainer.Children.Remove(_webView);
                _webView = null;
                _isInitialized = false;
            }
        }

        private void CancelPendingNavDelay()
        {
            var cts = Interlocked.Exchange(ref _navDelayCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                cts.Dispose();
            }
        }

        private void OnWebViewSourceChanged(CoreWebView2 sender, CoreWebView2SourceChangedEventArgs args)
        {
            if (_isDisposed || _onSourceChanged == null) return;
            string source = sender.Source ?? string.Empty;
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (!_isDisposed) _onSourceChanged(source);
            });
        }

        private void OnWebViewProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
        {
            var kind = args.ProcessFailedKind;
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                if (kind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                {
                    Dispose();
                    _isDisposed = false; // Allow Retry() to rebuild WebView2 cleanly
                }
                SetLoadingVisible(false);
                _errorOverlay.Visibility = Visibility.Visible;
            });
        }

        private static void OnWebViewNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;
            if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                try { sender.Navigate(uri.ToString()); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
            }
        }

        private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
        {
            Interlocked.Increment(ref _navigationGeneration);
            CancelPendingNavDelay();
            _errorOverlay.Visibility = Visibility.Collapsed;
        }

        private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (_isDisposed) return;

            if (args.IsSuccess)
            {
                _hasSucceededNavigation = true;
                CancelPendingNavDelay();
                if (_logTag == "NetflixPage")
                {
                    _ = NetflixHdrDiagnostics.RecordAsync(sender);
                }

                SetLoadingVisible(false);
                _errorOverlay.Visibility = Visibility.Collapsed;
                _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (!_isDisposed && _webView != null)
                    {
                        _webView.InvalidateMeasure();
                        _webView.InvalidateArrange();
                    }
                });
            }
            else if (!StreamingWebViewHelper.IsBenignNavigationCancellation(args.WebErrorStatus))
            {
                CancelPendingNavDelay();
                SetLoadingVisible(false);
                _errorOverlay.Visibility = Visibility.Visible;
            }
            else if (_loadingOverlay.Visibility == Visibility.Visible)
            {
                int navGen = _navigationGeneration;
                CancelPendingNavDelay();
                var cts = new CancellationTokenSource();
                _navDelayCts = cts;
                CancellationToken ct = cts.Token;
                _ = Task.Delay(750, ct).ContinueWith(t =>
                {
                    if (t.IsCanceled) return;
                    _dispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && !_hasSucceededNavigation && navGen == _navigationGeneration &&
                            _loadingOverlay.Visibility == Visibility.Visible)
                        {
                            SetLoadingVisible(false);
                            _errorOverlay.Visibility = Visibility.Visible;
                        }
                    });
                }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }
        }

        private int _navigationGeneration;
        private bool _hasSucceededNavigation;

        private void OnWebViewHistoryChanged(CoreWebView2 sender, object args)
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                App.MainWindowInstance?.UpdateBackButtonState();
            });
        }

        private void OnWebViewContainsFullScreenElementChanged(CoreWebView2 sender, object args)
        {
            if (_isDisposed) return;
            bool isFullScreen = sender.ContainsFullScreenElement;
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                _setFullscreenPresentation(isFullScreen);
                App.MainWindowInstance?.SetFullScreenMode(isFullScreen);
            });
        }
    }

    /// <summary>
    /// Shared WebView2 environment cache, viewport configuration, and navigation guards
    /// for full-bleed embedded streaming pages (YouTube, Twitch, Netflix, and Prime Video).
    /// </summary>
    internal static class StreamingWebViewHelper
    {
        private const string NetflixDisabledFeatures =
            "msPlayReadyWin10,HardwareSecureDecryption,HardwareSecureDecryptionExperiment";

        private const string NetflixProbeCacheFileName = "playready-probe.json";
        private const string NetflixProbeFolderPrefix = "LumierePlayReadyProbe_";
        private const string NetflixProbeVirtualHost = "probe.lumiere.local";
        private const string NetflixProbePageFileName = "probe.html";
        private const int NetflixPlayReadyProbeTimeoutMs = 5000;
        private const uint WsPopup = 0x80000000;
        private const uint WsExToolWindow = 0x00000080;
        private const uint WsExNoActivate = 0x08000000;

        private const string NetflixPlayReadyProbeScript = """
            (async () => {
                const checkKeySystem = async (keySystem, configuration) => {
                    try {
                        const access = await navigator.requestMediaKeySystemAccess(keySystem, [configuration]);
                        await access.createMediaKeys();
                        return true;
                    } catch {
                        return false;
                    }
                };

                const sl3000 = await checkKeySystem('com.microsoft.playready.recommendation.3000', {
                    initDataTypes: ['cenc'],
                    audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
                    videoCapabilities: [{ contentType: 'video/mp4; codecs="hvc1.2.4.L150.B0"', robustness: '3000' }],
                    persistentState: 'optional',
                    distinctiveIdentifier: 'optional',
                    sessionTypes: ['temporary']
                });

                const sl2000 = sl3000 || await checkKeySystem('com.microsoft.playready.recommendation', {
                    initDataTypes: ['cenc'],
                    audioCapabilities: [{ contentType: 'audio/mp4; codecs="mp4a.40.2"' }],
                    videoCapabilities: [{ contentType: 'video/mp4; codecs="avc1.640028"', robustness: '2000' }],
                    persistentState: 'optional',
                    distinctiveIdentifier: 'optional',
                    sessionTypes: ['temporary']
                });

                window.chrome.webview.postMessage(JSON.stringify({ sl3000, sl2000 }));
            })();
            """;

        private static readonly Lock s_envLock = new();
        private static Task<CoreWebView2Environment>? s_sharedEnvTask;
        private static Task<CoreWebView2Environment>? s_netflixEnvTask;
        private static bool s_netflixPlayReadyAvailable;

        internal sealed class NetflixPlayReadyProbeCache
        {
            public string? BrowserVersion { get; init; }
            public string? OsVersion { get; init; }
            public bool PlayReadyAvailable { get; init; }
            public bool PlayReadySl3000Supported { get; init; }
        }

        internal static string BuildNetflixCompatibilityScript(bool useWidevineFallback)
        {
            string fallbackModeLiteral = useWidevineFallback ? "true" : "false";
            return $$"""
                (() => {
                    try {
                        const host = window.location.hostname || '';
                        if (host !== 'netflix.com' && !host.endsWith('.netflix.com')) {
                            return;
                        }

                        const useWidevineFallback = {{fallbackModeLiteral}};
                        const uad = navigator.userAgentData;
                        if (uad) {
                            const normalizeBrands = (list) => {
                                if (!Array.isArray(list)) return list;
                                return list
                                    .filter((b) => b && typeof b.brand === 'string' && b.brand.indexOf('WebView2') === -1)
                                    .map((b) => (useWidevineFallback && b.brand === 'Microsoft Edge'
                                        ? { brand: 'Google Chrome', version: b.version }
                                        : { brand: b.brand, version: b.version }));
                            };

                            const patchedBrands = normalizeBrands(uad.brands);
                            const patchedUad = {
                                get brands() { return patchedBrands; },
                                get mobile() { return uad.mobile; },
                                get platform() { return uad.platform; },
                                getHighEntropyValues(hints) {
                                    return uad.getHighEntropyValues(hints).then((vals) => {
                                        const out = Object.assign({}, vals);
                                        if (Array.isArray(out.brands)) out.brands = normalizeBrands(out.brands);
                                        if (Array.isArray(out.fullVersionList)) out.fullVersionList = normalizeBrands(out.fullVersionList);
                                        return out;
                                    });
                                },
                                toJSON() {
                                    const json = typeof uad.toJSON === 'function' ? uad.toJSON() : {};
                                    return Object.assign({}, json, { brands: patchedBrands });
                                }
                            };

                            try {
                                Object.defineProperty(Navigator.prototype, 'userAgentData', {
                                    get: () => patchedUad,
                                    configurable: true
                                });
                            } catch {
                                Object.defineProperty(navigator, 'userAgentData', {
                                    get: () => patchedUad,
                                    configurable: true
                                });
                            }
                        }

                        if (!useWidevineFallback) {
                            return;
                        }

                        if (navigator.mediaCapabilities && typeof navigator.mediaCapabilities.decodingInfo === 'function') {
                            const origDecodingInfo = navigator.mediaCapabilities.decodingInfo.bind(navigator.mediaCapabilities);
                            const decodingInfoShim = function (configuration) {
                                const ks = configuration && configuration.keySystemConfiguration && configuration.keySystemConfiguration.keySystem;
                                if (typeof ks === 'string' && ks.indexOf('com.microsoft.playready') === 0) {
                                    return Promise.resolve({ supported: false, smooth: false, powerEfficient: false });
                                }
                                return origDecodingInfo(configuration);
                            };
                            try {
                                navigator.mediaCapabilities.decodingInfo = decodingInfoShim;
                            } catch {}
                        }

                        if (typeof navigator.requestMediaKeySystemAccess === 'function') {
                            const origRequest = navigator.requestMediaKeySystemAccess.bind(navigator);
                            const requestShim = function (keySystem, supportedConfigurations) {
                                if (typeof keySystem === 'string' && keySystem.indexOf('com.microsoft.playready') === 0) {
                                    return Promise.reject(new DOMException('Unsupported keySystem.', 'NotSupportedError'));
                                }
                                return origRequest(keySystem, supportedConfigurations).catch((err) => {
                                    if (keySystem !== 'com.widevine.alpha' || !Array.isArray(supportedConfigurations)) {
                                        throw err;
                                    }
                                    const fallback = [];
                                    for (let i = 0; i < supportedConfigurations.length; i++) {
                                        const cfg = supportedConfigurations[i];
                                        if (!cfg || typeof cfg !== 'object') continue;
                                        const copy = Object.assign({}, cfg);
                                        let changed = false;
                                        if (copy.persistentState === 'required') {
                                            copy.persistentState = 'optional';
                                            changed = true;
                                        }
                                        if (copy.distinctiveIdentifier === 'required') {
                                            copy.distinctiveIdentifier = 'optional';
                                            changed = true;
                                        }
                                        if (Array.isArray(copy.videoCapabilities)) {
                                            copy.videoCapabilities = copy.videoCapabilities.map((vc) => {
                                                if (!vc || typeof vc !== 'object') return vc;
                                                const vCopy = Object.assign({}, vc);
                                                if (typeof vCopy.robustness === 'string' && vCopy.robustness.indexOf('HW_SECURE') === 0) {
                                                    vCopy.robustness = 'SW_SECURE_DECODE';
                                                    changed = true;
                                                }
                                                return vCopy;
                                            });
                                        }
                                        if (changed) fallback.push(copy);
                                    }
                                    if (fallback.length === 0) {
                                        throw err;
                                    }
                                    return origRequest(keySystem, fallback);
                                });
                            };
                            Object.defineProperty(Navigator.prototype, 'requestMediaKeySystemAccess', {
                                value: requestShim,
                                configurable: true,
                                writable: true
                            });
                        }
                    } catch {}
                })();
                """;
        }

        public static bool IsDarkTheme() => !ThemeHelper.ResolveIsLight(
            (AppServices.Settings?.Current?.Theme ?? AppThemeOption.Default) switch
            {
                AppThemeOption.Light => ElementTheme.Light,
                AppThemeOption.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default
            });

        public static async Task<bool> TrySuspendLowMemoryAsync(CoreWebView2? core, string logTag)
        {
            if (core == null) return false;
            try
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                bool suspended = await core.TrySuspendAsync().AsTask();
                if (!suspended)
                {
                    Services.Diagnostics.LumiereDiagnosticsLogger.Log($"[{logTag}] TrySuspendAsync returned false.");
                }
                return suspended;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
                return false;
            }
        }

        public static void ResumeNormalMemory(CoreWebView2? core)
        {
            if (core == null) return;
            try
            {
                core.Resume();
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }

        public static Task<CoreWebView2Environment> GetOrCreateEnvironmentAsync()
        {
            lock (s_envLock)
            {
                if (s_sharedEnvTask != null && !s_sharedEnvTask.IsFaulted && !s_sharedEnvTask.IsCanceled)
                {
                    return s_sharedEnvTask;
                }

                string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2Data");
                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required --disk-cache-size=104857600"
                };
                var task = CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, options).AsTask();
                s_sharedEnvTask = task;
                _ = task.ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        try
                        {
                            t.Result.BrowserProcessExited += (_, args) =>
                            {
                                Services.Diagnostics.LumiereDiagnosticsLogger.Log($"[WebView2Env] Shared browser exited (kind={args.BrowserProcessExitKind}, pid={args.BrowserProcessId}).");
                                lock (s_envLock)
                                {
                                    if (ReferenceEquals(s_sharedEnvTask, task))
                                    {
                                        s_sharedEnvTask = null;
                                    }
                                }
                            };
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
                    }
                }, TaskScheduler.Default);
                return task;
            }
        }

        /// <summary>
        /// Dedicated WebView2 environment for Netflix that uses a separate user-data folder so
        /// tracking prevention and runtime PlayReady health probing can operate without affecting
        /// Prime Video, YouTube, or Twitch. Uses native Edge PlayReady when supported by the
        /// installed WebView2 runtime (preserving SL3000/HDR where available), and automatically
        /// falls back to Widevine L3 + Chrome compatibility when MediaFoundation/PlayReady fails.
        /// </summary>
        public static Task<CoreWebView2Environment> GetOrCreateNetflixEnvironmentAsync()
        {
            lock (s_envLock)
            {
                if (s_netflixEnvTask != null && !s_netflixEnvTask.IsFaulted && !s_netflixEnvTask.IsCanceled)
                {
                    return s_netflixEnvTask;
                }

                s_netflixEnvTask = CreateNetflixEnvironmentCoreAsync();
                return s_netflixEnvTask;
            }
        }

        internal static string? BuildNetflixEnvironmentArguments(bool playReadyAvailable) =>
            playReadyAvailable ? null : $"--disable-features={NetflixDisabledFeatures}";

        internal static bool TryReadPlayReadyProbeCache(
            string cachePath,
            string? runtimeVersion,
            string? osVersion,
            out bool playReadyAvailable)
        {
            playReadyAvailable = false;
            if (string.IsNullOrWhiteSpace(runtimeVersion) ||
                string.IsNullOrWhiteSpace(osVersion) ||
                !File.Exists(cachePath))
            {
                return false;
            }

            try
            {
                string json = File.ReadAllText(cachePath);
                NetflixPlayReadyProbeCache? cache =
                    System.Text.Json.JsonSerializer.Deserialize<NetflixPlayReadyProbeCache>(json);
                if (cache != null &&
                    string.Equals(cache.BrowserVersion, runtimeVersion, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(cache.OsVersion, osVersion, StringComparison.OrdinalIgnoreCase))
                {
                    playReadyAvailable = cache.PlayReadyAvailable;
                    return true;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            return false;
        }

        internal static void WritePlayReadyProbeCache(
            string cachePath,
            string? runtimeVersion,
            string? osVersion,
            bool playReadyAvailable,
            bool playReadySl3000Supported)
        {
            if (string.IsNullOrWhiteSpace(runtimeVersion) || string.IsNullOrWhiteSpace(osVersion))
            {
                return;
            }

            try
            {
                string? directory = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var payload = new NetflixPlayReadyProbeCache
                {
                    BrowserVersion = runtimeVersion,
                    OsVersion = osVersion,
                    PlayReadyAvailable = playReadyAvailable,
                    PlayReadySl3000Supported = playReadySl3000Supported
                };
                File.WriteAllText(cachePath, System.Text.Json.JsonSerializer.Serialize(payload));
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        internal static (bool PlayReadyAvailable, bool PlayReadySl3000Supported) ParsePlayReadyProbeResult(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return (false, false);
            }

            try
            {
                using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
                System.Text.Json.JsonElement root = doc.RootElement;
                bool sl3000 = root.TryGetProperty("sl3000", out System.Text.Json.JsonElement sl3Elem) &&
                    sl3Elem.ValueKind == System.Text.Json.JsonValueKind.True;
                bool sl2000 = root.TryGetProperty("sl2000", out System.Text.Json.JsonElement sl2Elem) &&
                    sl2Elem.ValueKind == System.Text.Json.JsonValueKind.True;
                return (sl3000 || sl2000, sl3000);
            }
            catch
            {
                return (false, false);
            }
        }

        private static string? TryGetAvailableBrowserVersionString()
        {
            try
            {
                return CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch
            {
                return null;
            }
        }

        private static async Task<CoreWebView2Environment> CreateNetflixEnvironmentCoreAsync()
        {
            string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2NetflixData");
            Directory.CreateDirectory(userDataFolder);

            string? runtimeVersion = TryGetAvailableBrowserVersionString();
            string osVersion = Environment.OSVersion.Version.ToString();
            string cachePath = Path.Combine(userDataFolder, NetflixProbeCacheFileName);

            if (!TryReadPlayReadyProbeCache(cachePath, runtimeVersion, osVersion, out bool playReadyAvailable))
            {
                var probeResult = await ProbePlayReadySupportAsync(ApplicationData.Current.TemporaryFolder.Path);
                playReadyAvailable = probeResult.PlayReadyAvailable;
                if (probeResult.ProbeSucceeded)
                {
                    WritePlayReadyProbeCache(cachePath, runtimeVersion, osVersion, playReadyAvailable, probeResult.PlayReadySl3000Supported);
                }
            }

            System.Threading.Volatile.Write(ref s_netflixPlayReadyAvailable, playReadyAvailable);

            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = BuildNetflixEnvironmentArguments(playReadyAvailable),
                EnableTrackingPrevention = false
            };
            return await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, options).AsTask();
        }

        private static async Task<(bool PlayReadyAvailable, bool PlayReadySl3000Supported, bool ProbeSucceeded)> ProbePlayReadySupportAsync(
            string tempRoot)
        {
            CleanupStaleProbeFolders(tempRoot);

            string probeRoot = Path.Combine(tempRoot, NetflixProbeFolderPrefix + Guid.NewGuid().ToString("N"));
            string wwwFolder = Path.Combine(probeRoot, "www");
            string probeUserDataFolder = Path.Combine(probeRoot, "udf");
            nint hwnd = IntPtr.Zero;
            CoreWebView2Environment? probeEnv = null;
            CoreWebView2Controller? controller = null;
            CoreWebView2? coreWebView = null;
            bool probeSucceeded = false;

            TaskCompletionSource<bool> navTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<string?> msgTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

            void OnNavCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args) =>
                navTcs.TrySetResult(args.IsSuccess);

            void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
            {
                try
                {
                    msgTcs.TrySetResult(args.TryGetWebMessageAsString());
                }
                catch
                {
                    msgTcs.TrySetResult(null);
                }
            }

            void OnBrowserProcessExited(CoreWebView2Environment sender, CoreWebView2BrowserProcessExitedEventArgs args)
            {
                sender.BrowserProcessExited -= OnBrowserProcessExited;
                TryDeleteDirectory(probeRoot);
            }

            try
            {
                Directory.CreateDirectory(wwwFolder);
                Directory.CreateDirectory(probeUserDataFolder);
                File.WriteAllText(
                    Path.Combine(wwwFolder, NetflixProbePageFileName),
                    "<!doctype html><html><body></body></html>");

                hwnd = CreateWindowExW(
                    WsExToolWindow | WsExNoActivate,
                    "STATIC",
                    string.Empty,
                    WsPopup,
                    -32000,
                    -32000,
                    1,
                    1,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    return (false, false, false);
                }

                probeEnv = await CoreWebView2Environment.CreateWithOptionsAsync(null, probeUserDataFolder, null).AsTask();
                probeEnv.BrowserProcessExited += OnBrowserProcessExited;

                controller = await probeEnv.CreateCoreWebView2ControllerAsync(
                    CoreWebView2ControllerWindowReference.CreateFromWindowHandle((ulong)(nuint)hwnd)).AsTask();
                controller.IsVisible = false;

                coreWebView = controller.CoreWebView2;
                coreWebView.SetVirtualHostNameToFolderMapping(
                    NetflixProbeVirtualHost,
                    wwwFolder,
                    CoreWebView2HostResourceAccessKind.Allow);
                coreWebView.NavigationCompleted += OnNavCompleted;
                coreWebView.WebMessageReceived += OnWebMessageReceived;

                coreWebView.Navigate($"https://{NetflixProbeVirtualHost}/{NetflixProbePageFileName}");

                Task navTimeout = Task.Delay(NetflixPlayReadyProbeTimeoutMs);
                if (await Task.WhenAny(navTcs.Task, navTimeout) != navTcs.Task || !await navTcs.Task)
                {
                    return (false, false, false);
                }

                await coreWebView.ExecuteScriptAsync(NetflixPlayReadyProbeScript).AsTask();

                Task msgTimeout = Task.Delay(NetflixPlayReadyProbeTimeoutMs);
                if (await Task.WhenAny(msgTcs.Task, msgTimeout) != msgTcs.Task)
                {
                    return (false, false, false);
                }

                var parsed = ParsePlayReadyProbeResult(await msgTcs.Task);
                probeSucceeded = true;
                return (parsed.PlayReadyAvailable, parsed.PlayReadySl3000Supported, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[NetflixPage] PlayReady probe failed: {ex.Message}");
                return (false, false, false);
            }
            finally
            {
                if (coreWebView != null)
                {
                    coreWebView.NavigationCompleted -= OnNavCompleted;
                    coreWebView.WebMessageReceived -= OnWebMessageReceived;
                    try
                    {
                        coreWebView.ClearVirtualHostNameToFolderMapping(NetflixProbeVirtualHost);
                    }
                    catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }

                try
                {
                    controller?.Close();
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

                if (hwnd != IntPtr.Zero)
                {
                    DestroyWindow(hwnd);
                }

                if (probeEnv == null)
                {
                    TryDeleteDirectory(probeRoot);
                }
                else if (!probeSucceeded)
                {
                    try { probeEnv.BrowserProcessExited -= OnBrowserProcessExited; } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                    TryDeleteDirectory(probeRoot);
                }
            }
        }

        private static void CleanupStaleProbeFolders(string tempRoot)
        {
            try
            {
                DateTime cutoffUtc = DateTime.UtcNow.AddMinutes(-5);
                foreach (string dir in Directory.GetDirectories(tempRoot, NetflixProbeFolderPrefix + "*"))
                {
                    try
                    {
                        if (Directory.GetCreationTimeUtc(dir) < cutoffUtc)
                        {
                            Directory.Delete(dir, recursive: true);
                        }
                    }
                    catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern nint CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            nint hWndParent,
            nint hMenu,
            nint hInstance,
            nint lpParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool DestroyWindow(nint hWnd);

        internal static string BuildChromeDesktopUserAgent(string? userAgent)
        {
            if (string.IsNullOrWhiteSpace(userAgent))
            {
                return string.Empty;
            }

            string cleaned = Regex.Replace(userAgent, @"\s+Edg(?:A|iOS|W)?/\S+", string.Empty, RegexOptions.CultureInvariant);
            return Regex.Replace(cleaned, @"\s{2,}", " ", RegexOptions.CultureInvariant).Trim();
        }

        public static WebView2 CreateHostControl(bool isDark) => new()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            MinWidth = 0,
            MinHeight = 0,
            DefaultBackgroundColor = isDark
                ? Color.FromArgb(255, 15, 15, 15)
                : Color.FromArgb(255, 248, 248, 248)
        };

        public static void ConfigureCoreWebView2(CoreWebView2 coreWebView, bool isDark)
        {
            coreWebView.Profile.PreferredColorScheme = isDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;

            try
            {
                coreWebView.Settings.IsStatusBarEnabled = false;
                coreWebView.Settings.IsSwipeNavigationEnabled = false;
                coreWebView.Settings.AreHostObjectsAllowed = false;
#if !DEBUG
                coreWebView.Settings.AreDevToolsEnabled = false;
#endif
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        public static async Task ConfigureNetflixCoreWebView2Async(CoreWebView2 coreWebView)
        {
            try
            {
                coreWebView.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            bool useWidevineFallback = !System.Threading.Volatile.Read(ref s_netflixPlayReadyAvailable);
            if (useWidevineFallback)
            {
                try
                {
                    string chromeUserAgent = BuildChromeDesktopUserAgent(coreWebView.Settings.UserAgent);
                    if (!string.IsNullOrEmpty(chromeUserAgent))
                    {
                        coreWebView.Settings.UserAgent = chromeUserAgent;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            coreWebView.PermissionRequested += OnNetflixPermissionRequested;

            try
            {
                await coreWebView.AddScriptToExecuteOnDocumentCreatedAsync(
                    BuildNetflixCompatibilityScript(useWidevineFallback));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[NetflixPage] Failed to register compatibility script: {ex.Message}");
            }
        }

        internal static bool IsNetflixHost(string? host) =>
            !string.IsNullOrEmpty(host) &&
            (host.Equals("netflix.com", StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".netflix.com", StringComparison.OrdinalIgnoreCase));

        private static void OnNetflixPermissionRequested(
            CoreWebView2 sender,
            CoreWebView2PermissionRequestedEventArgs args)
        {
            if (args.PermissionKind == CoreWebView2PermissionKind.Autoplay &&
                Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) &&
                IsNetflixHost(uri.Host))
            {
                args.State = CoreWebView2PermissionState.Allow;
                args.Handled = true;
            }
        }

        /// <summary>
        /// Single-page apps like Twitch and YouTube routinely abort preflight or redirect requests
        /// during initial hydration; treat those cancellations as non-fatal so ErrorOverlay does not flash.
        /// </summary>
        public static bool IsBenignNavigationCancellation(CoreWebView2WebErrorStatus status) =>
            status == CoreWebView2WebErrorStatus.OperationCanceled ||
            status == CoreWebView2WebErrorStatus.ConnectionAborted;

        public static bool ShouldExitFullscreenOnDispose()
        {
            MainWindow? mainWindow = App.MainWindowInstance;
            if (mainWindow == null)
            {
                return false;
            }

            if (mainWindow.IsStreamingFullScreen || mainWindow.IsFullscreenVideoActive)
            {
                return true;
            }

            return mainWindow.AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen;
        }

        /// <summary>
        /// Swaps a Twitch navigation <see cref="PathIcon"/> between the outline controller (inactive)
        /// and solid brand-filled controller (active) using cached per-icon geometries.
        /// </summary>
        public static void UpdateTwitchControllerIcon(
            PathIcon? icon,
            bool isActive,
            Brush brandBrush,
            ref PathGeometry? outlineCache,
            ref PathGeometry? filledCache) =>
            UpdateGeometryBrandIcon(icon, isActive, brandBrush, CreateTwitchControllerGeometry, ref outlineCache, ref filledCache);

        public static void UpdateNetflixIcon(
            PathIcon? icon,
            bool isActive,
            Brush brandBrush,
            ref PathGeometry? outlineCache,
            ref PathGeometry? filledCache) =>
            UpdateGeometryBrandIcon(icon, isActive, brandBrush, CreateNetflixIconGeometry, ref outlineCache, ref filledCache);

        public static void UpdatePrimeVideoIcon(
            PathIcon? icon,
            bool isActive,
            Brush brandBrush,
            ref PathGeometry? outlineCache,
            ref PathGeometry? filledCache) =>
            UpdateGeometryBrandIcon(icon, isActive, brandBrush, CreatePrimeVideoIconGeometry, ref outlineCache, ref filledCache);

        private static void UpdateGeometryBrandIcon(
            PathIcon? icon,
            bool isActive,
            Brush brandBrush,
            Func<bool, PathGeometry> geometryFactory,
            ref PathGeometry? outlineCache,
            ref PathGeometry? filledCache)
        {
            if (icon == null)
            {
                return;
            }

            PathGeometry targetGeometry = isActive
                ? (filledCache ??= geometryFactory(true))
                : (outlineCache ??= geometryFactory(false));

            if (!ReferenceEquals(icon.Data, targetGeometry))
            {
                icon.Data = targetGeometry;
            }

            if (!ReferenceEquals(icon.Foreground, brandBrush))
            {
                icon.Foreground = brandBrush;
            }
        }

        internal static PathGeometry CreateNetflixIconGeometry(bool isFilled)
        {
            PathGeometry geometry = new() { FillRule = FillRule.EvenOdd };
            AddRoundedRectFigure(geometry.Figures, 1.0, 1.0, 15.0, 15.0, 3.0);
            if (!isFilled)
            {
                AddRoundedRectFigure(geometry.Figures, 2.0, 2.0, 14.0, 14.0, 2.0);
                geometry.Figures.Add(CreateNetflixNFigure(5.0, 4.0, 11.0, 12.0, 1.8));
            }
            else
            {
                geometry.Figures.Add(CreateNetflixNFigure(4.5, 3.5, 11.5, 12.5, 2.0));
            }
            return geometry;
        }

        private static void AddRoundedRectFigure(
            PathFigureCollection figures,
            double left,
            double top,
            double right,
            double bottom,
            double radius)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(left + radius, top),
                IsClosed = true,
                IsFilled = true
            };

            figure.Segments.Add(CreateLineSegment(right - radius, top));
            figure.Segments.Add(CreateArcSegment(right, top + radius, radius));
            figure.Segments.Add(CreateLineSegment(right, bottom - radius));
            figure.Segments.Add(CreateArcSegment(right - radius, bottom, radius));
            figure.Segments.Add(CreateLineSegment(left + radius, bottom));
            figure.Segments.Add(CreateArcSegment(left, bottom - radius, radius));
            figure.Segments.Add(CreateLineSegment(left, top + radius));
            figure.Segments.Add(CreateArcSegment(left + radius, top, radius));
            figures.Add(figure);
        }

        internal static PathGeometry CreatePrimeVideoIconGeometry(bool isFilled)
        {
            PathGeometry geometry = new() { FillRule = FillRule.EvenOdd };
            geometry.Figures.Add(CreateCircleFigure(8.0, 8.0, 7.0));
            if (!isFilled)
            {
                geometry.Figures.Add(CreateCircleFigure(8.0, 8.0, 6.0));
                geometry.Figures.Add(CreatePlayTriangleFigure(6.5, 5.2, 11.5, 8.0, 6.5, 10.8));
            }
            else
            {
                geometry.Figures.Add(CreatePlayTriangleFigure(6.2, 4.8, 11.8, 8.0, 6.2, 11.2));
            }
            return geometry;
        }

        private static PathFigure CreateNetflixNFigure(double left, double top, double right, double bottom, double stem)
        {
            double midTopY = top + (bottom - top) * 0.35;
            double midBotY = bottom - (bottom - top) * 0.35;
            PathFigure figure = new()
            {
                StartPoint = new Point(left, bottom),
                IsClosed = true,
                IsFilled = true
            };
            figure.Segments.Add(CreateLineSegment(left, top));
            figure.Segments.Add(CreateLineSegment(left + stem, top));
            figure.Segments.Add(CreateLineSegment(right - stem, midBotY));
            figure.Segments.Add(CreateLineSegment(right - stem, top));
            figure.Segments.Add(CreateLineSegment(right, top));
            figure.Segments.Add(CreateLineSegment(right, bottom));
            figure.Segments.Add(CreateLineSegment(right - stem, bottom));
            figure.Segments.Add(CreateLineSegment(left + stem, midTopY));
            figure.Segments.Add(CreateLineSegment(left + stem, bottom));
            return figure;
        }

        private static PathFigure CreatePlayTriangleFigure(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(x1, y1),
                IsClosed = true,
                IsFilled = true
            };
            figure.Segments.Add(CreateLineSegment(x2, y2));
            figure.Segments.Add(CreateLineSegment(x3, y3));
            return figure;
        }

        /// <summary>
        /// Builds the 16x11 game-controller geometry matching Segoe Fluent Icons U+E7FC, either as a
        /// hollow 1px outline or as a solid filled silhouette with carved D-pad and button cutouts.
        /// </summary>
        internal static PathGeometry CreateTwitchControllerGeometry(bool isFilled)
        {
            PathGeometry geometry = new()
            {
                FillRule = FillRule.EvenOdd
            };

            AddPillFigure(geometry.Figures, 0.0, 0.0, 16.0, 11.0, 5.5);
            if (!isFilled)
            {
                AddPillFigure(geometry.Figures, 1.0, 1.0, 15.0, 10.0, 4.5);
            }

            geometry.Figures.Add(CreateDpadFigure());
            geometry.Figures.Add(CreateCircleFigure(12.0, 4.0, 1.0));
            geometry.Figures.Add(CreateCircleFigure(10.0, 7.0, 1.0));
            return geometry;
        }

        private static void AddPillFigure(
            PathFigureCollection figures,
            double left,
            double top,
            double right,
            double bottom,
            double radius)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(left + radius, top),
                IsClosed = true,
                IsFilled = true
            };

            figure.Segments.Add(CreateLineSegment(right - radius, top));
            figure.Segments.Add(CreateArcSegment(right - radius, bottom, radius));
            figure.Segments.Add(CreateLineSegment(left + radius, bottom));
            figure.Segments.Add(CreateArcSegment(left + radius, top, radius));
            figures.Add(figure);
        }

        private static PathFigure CreateDpadFigure()
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(5.0, 3.5),
                IsClosed = true,
                IsFilled = true
            };

            (double x, double y, bool isArc)[] steps =
            [
                (5.0, 5.0, false),
                (6.5, 5.0, false),
                (6.5, 6.0, true),
                (5.0, 6.0, false),
                (5.0, 7.5, false),
                (4.0, 7.5, true),
                (4.0, 6.0, false),
                (2.5, 6.0, false),
                (2.5, 5.0, true),
                (4.0, 5.0, false),
                (4.0, 3.5, false),
                (5.0, 3.5, true)
            ];

            foreach ((double x, double y, bool isArc) in steps)
            {
                figure.Segments.Add(isArc ? CreateArcSegment(x, y, 0.5) : CreateLineSegment(x, y));
            }

            return figure;
        }

        private static PathFigure CreateCircleFigure(double cx, double cy, double radius)
        {
            PathFigure figure = new()
            {
                StartPoint = new Point(cx + radius, cy),
                IsClosed = true,
                IsFilled = true
            };

            figure.Segments.Add(CreateArcSegment(cx - radius, cy, radius));
            figure.Segments.Add(CreateArcSegment(cx + radius, cy, radius));
            return figure;
        }

        private static LineSegment CreateLineSegment(double x, double y) => new()
        {
            Point = new Point(x, y)
        };

        private static ArcSegment CreateArcSegment(double x, double y, double radius) => new()
        {
            Point = new Point(x, y),
            Size = new Size(radius, radius),
            RotationAngle = 0.0,
            IsLargeArc = false,
            SweepDirection = SweepDirection.Clockwise
        };
    }
}
