using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.Web.WebView2.Core;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingTwitchPage : Page, IStreamingWebViewPage
    {
        private WebView2? _webView;
        private bool _isInitialized = false;
        private bool _isInitializing = false;
        private bool _isDisposed = false;
        private int _navigationGeneration;
        private bool _hasSucceededNavigation;
        private const string TwitchHomeUrl = "https://www.twitch.tv";

        public bool CanGoBack => _webView?.CanGoBack ?? false;

        public void GoBack()
        {
            if (_webView?.CanGoBack == true)
            {
                _webView.GoBack();
            }
        }

        public StreamingTwitchPage()
        {
            this.InitializeComponent();
            this.NavigationCacheMode = NavigationCacheMode.Disabled;
            _ = InitializeTwitchWebViewAsync();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isDisposed = false;

            if (_isInitialized && _webView?.CoreWebView2 != null)
            {
                try
                {
                    LoadingOverlay.Visibility = Visibility.Visible;
                    ErrorOverlay.Visibility = Visibility.Collapsed;
                    _webView.CoreWebView2.Navigate(TwitchHomeUrl);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TwitchPage] Navigate error: {ex.Message}");
                }
            }
            else if (!_isInitializing && _webView == null)
            {
                _ = InitializeTwitchWebViewAsync();
            }
        }

        private void OnWebViewContainerSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_webView != null && !_isDisposed)
            {
                _webView.InvalidateMeasure();
                _webView.InvalidateArrange();
            }
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            DisposeWebView();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            DisposeWebView();
        }

        private async System.Threading.Tasks.Task InitializeTwitchWebViewAsync()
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
                    WebViewContainer.Children.Add(webView);

                    var env = await StreamingWebViewHelper.GetOrCreateEnvironmentAsync();
                    if (_isDisposed || !ReferenceEquals(_webView, webView))
                    {
                        WebViewContainer.Children.Remove(webView);
                        try { webView.Close(); } catch { }
                        return;
                    }

                    await webView.EnsureCoreWebView2Async(env);
                    if (_isDisposed || !ReferenceEquals(_webView, webView) || webView.CoreWebView2 == null)
                    {
                        WebViewContainer.Children.Remove(webView);
                        try { webView.Close(); } catch { }
                        return;
                    }

                    // Sync dark/light theme and viewport settings with Twitch profile
                    StreamingWebViewHelper.ConfigureCoreWebView2(webView.CoreWebView2, isDark);

                    // Hook navigation lifecycle
                    webView.CoreWebView2.NavigationStarting += OnNavigationStarting;
                    webView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
                    webView.CoreWebView2.ContainsFullScreenElementChanged += OnWebViewContainsFullScreenElementChanged;
                    webView.CoreWebView2.HistoryChanged += OnWebViewHistoryChanged;
                    webView.CoreWebView2.ProcessFailed += OnWebViewProcessFailed;
                    webView.CoreWebView2.NewWindowRequested += OnWebViewNewWindowRequested;
                    _isInitialized = true;
                }

                if (_isInitialized && !_isDisposed && _webView?.CoreWebView2 != null)
                {
                    WebViewContainer.InvalidateMeasure();
                    _webView.InvalidateMeasure();
                    _webView.InvalidateArrange();
                    _webView.CoreWebView2.Navigate(TwitchHomeUrl);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TwitchPage] WebView2 initialization error: {ex.Message}");
                if (!_isInitialized && _webView != null)
                {
                    var partial = _webView;
                    _webView = null;
                    try { WebViewContainer.Children.Remove(partial); } catch { }
                    try { partial.Close(); } catch { }
                }
                if (!_isDisposed)
                {
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    ErrorOverlay.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void OnWebViewProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                ErrorOverlay.Visibility = Visibility.Visible;
            });
        }

        private void OnWebViewNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;
            if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                try { sender.Navigate(uri.ToString()); } catch { }
            }
        }

        private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
        {
            System.Threading.Interlocked.Increment(ref _navigationGeneration);
            ErrorOverlay.Visibility = Visibility.Collapsed;
        }

        private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (_isDisposed) return;

            if (args.IsSuccess)
            {
                _hasSucceededNavigation = true;
                LoadingOverlay.Visibility = Visibility.Collapsed;
                ErrorOverlay.Visibility = Visibility.Collapsed;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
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
                LoadingOverlay.Visibility = Visibility.Collapsed;
                ErrorOverlay.Visibility = Visibility.Visible;
            }
            else if (LoadingOverlay.Visibility == Visibility.Visible)
            {
                int navGen = _navigationGeneration;
                _ = System.Threading.Tasks.Task.Delay(750).ContinueWith(_ =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && !_hasSucceededNavigation && navGen == _navigationGeneration &&
                            LoadingOverlay.Visibility == Visibility.Visible)
                        {
                            LoadingOverlay.Visibility = Visibility.Collapsed;
                            ErrorOverlay.Visibility = Visibility.Visible;
                        }
                    });
                }, System.Threading.Tasks.TaskScheduler.Default);
            }
        }

        private void OnRetryClick(object sender, RoutedEventArgs e)
        {
            ErrorOverlay.Visibility = Visibility.Collapsed;
            LoadingOverlay.Visibility = Visibility.Visible;
            if (_webView?.CoreWebView2 != null)
            {
                _webView.CoreWebView2.Navigate(TwitchHomeUrl);
            }
            else
            {
                _ = InitializeTwitchWebViewAsync();
            }
        }

        private void DisposeWebView()
        {
            _isDisposed = true;
            PageContent.Margin = new Thickness(0, 48, 0, 0);
            if (StreamingWebViewHelper.ShouldExitFullscreenOnDispose())
            {
                App.MainWindowInstance?.SetFullScreenMode(false);
            }

            if (_webView != null)
            {
                try
                {
                    if (_isInitialized && _webView.CoreWebView2 != null)
                    {
                        _webView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                        _webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                        _webView.CoreWebView2.ContainsFullScreenElementChanged -= OnWebViewContainsFullScreenElementChanged;
                        _webView.CoreWebView2.HistoryChanged -= OnWebViewHistoryChanged;
                        _webView.CoreWebView2.ProcessFailed -= OnWebViewProcessFailed;
                        _webView.CoreWebView2.NewWindowRequested -= OnWebViewNewWindowRequested;
                    }
                    _webView.Close();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[TwitchPage] Exception during WebView2 disposal: {ex.Message}");
                }

                WebViewContainer.Children.Remove(_webView);
                _webView = null;
                _isInitialized = false;
                System.Diagnostics.Debug.WriteLine("[TwitchPage] WebView2 components fully disposed.");
            }
        }

        public void SetFullscreenPresentation(bool isFullScreen)
        {
            PageContent.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 48, 0, 0);
        }

        private void OnWebViewHistoryChanged(CoreWebView2 sender, object args)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                App.MainWindowInstance?.UpdateBackButtonState();
            });
        }

        private void OnWebViewContainsFullScreenElementChanged(CoreWebView2 sender, object args)
        {
            if (_isDisposed) return;
            var isFullScreen = sender.ContainsFullScreenElement;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isDisposed) return;
                SetFullscreenPresentation(isFullScreen);
                App.MainWindowInstance?.SetFullScreenMode(isFullScreen);
            });
        }
    }
}
