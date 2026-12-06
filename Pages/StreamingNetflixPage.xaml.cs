using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Pages
{
    public sealed partial class StreamingNetflixPage : Page, IStreamingWebViewPage
    {
        private const string NetflixHomeUrl = "https://www.netflix.com";
        private readonly StreamingWebViewHost _host;
        private string _targetUrl = NetflixHomeUrl;

        public bool CanGoBack => _host.CanGoBack;

        public void GoBack() => _host.GoBack();

        public StreamingNetflixPage()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Disabled;
            _host = new StreamingWebViewHost(
                WebViewContainer,
                LoadingOverlay,
                ErrorOverlay,
                DispatcherQueue,
                () => _targetUrl,
                SetFullscreenPresentation,
                "NetflixPage",
                StreamingWebViewHelper.GetOrCreateNetflixEnvironmentAsync,
                StreamingWebViewHelper.ConfigureNetflixCoreWebView2Async);
            _ = _host.InitializeAsync();
        }

        internal static string SanitizeNetflixUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return NetflixHomeUrl;
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                StreamingWebViewHelper.IsNetflixHost(uri.Host))
            {
                return uri.ToString();
            }
            return NetflixHomeUrl;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _targetUrl = SanitizeNetflixUrl(e.Parameter as string);
            _host.MarkActiveAndNavigateIfReady();
        }

        private void OnWebViewContainerSizeChanged(object sender, SizeChangedEventArgs e) =>
            _host.InvalidateWebViewLayout();

        private void OnRetryClick(object sender, RoutedEventArgs e) =>
            _host.Retry();

        public void SetFullscreenPresentation(bool isFullScreen)
        {
            PageContent.Margin = isFullScreen ? new Thickness(0) : new Thickness(0, 48, 0, 0);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            _host.Dispose();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e) =>
            _host.Dispose();
    }
}
