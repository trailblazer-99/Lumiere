using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace LumiereMediaPlayer.Controls;

public sealed partial class YouTubeEmbedPlayerControl : UserControl
{
    private static readonly TimeSpan HostedUnavailableCooldown = TimeSpan.FromHours(24);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> s_hostedUnavailableUntilUtc = new(StringComparer.OrdinalIgnoreCase);

    private CompositionWebViewHost? _compositionHost;
    private IntPtr _hostWindowHandle;
    private int _playerGen;
    private bool _isInitialized;
    private bool _isInitializing;
    private bool _isDisposed;
    private bool _isExternallyOccluded;
    private bool _isPlaying;
    private bool _wasPlayingBeforeSuspend;
    private bool _preferLocalFallback;
    private bool _usedLocalFallbackForCurrentLoad;
    private bool _lastIsDark = true;
    private CornerRadius _cornerRadius;
    private string _activeHostedBaseUrl = string.Empty;
    private (string? VideoId, string? PlaylistId, int StartSeconds, bool Loop, bool IsDark, bool CcForce, string? CcLang, double PlaybackRate)? _currentLoad;
    private (string? VideoId, string? PlaylistId, int StartSeconds, bool Loop, bool IsDark, bool CcForce, string? CcLang, double PlaybackRate)? _pendingLoad;

    public event EventHandler<bool>? FullscreenChanged;
    public event EventHandler<int>? PlayerErrorOccurred;
    public event EventHandler<(double CurrentSeconds, double DurationSeconds)>? PlaybackTimeUpdated;
    public event EventHandler<string>? PlaybackStateChanged;
    public event EventHandler<(string Quality, string[] AvailableLevels)>? QualityChanged;
    public event EventHandler<double>? PlaybackRateChanged;
    public event EventHandler<(double Volume, bool IsMuted)>? VolumeChanged;
    public event EventHandler? OpenInWebRequested;
    public event EventHandler? ReadyOccurred;
    public event EventHandler<(string ActiveLang, (string LanguageCode, string DisplayName)[] Tracks)>? CaptionTracksChanged;
    public event EventHandler<double[]>? AvailableRatesUpdated;
    public event EventHandler<double>? BufferedFractionUpdated;
    public event EventHandler? AutoplayBlockedOccurred;

    public bool IsUsingLocalFallback => _usedLocalFallbackForCurrentLoad || _preferLocalFallback;
    public bool IsPlayerReady { get; private set; }
    public double CurrentVolume { get; private set; } = 100;
    public bool CurrentMuted { get; private set; }
    public double CurrentPlaybackRate { get; private set; } = 1.0;
    public string CurrentQuality { get; private set; } = string.Empty;
    public double CurrentBufferedFraction { get; private set; }
    public double[] AvailablePlaybackRates { get; private set; } = [];
    public (string LanguageCode, string DisplayName)[] CaptionTracks { get; private set; } = [];
    public string ActiveCaptionLang { get; private set; } = string.Empty;

    public YouTubeEmbedPlayerControl()
    {
        InitializeComponent();
        Unloaded += OnControlUnloaded;
    }

    public void ResetForReuse() => _isDisposed = false;

    private void OnControlUnloaded(object sender, RoutedEventArgs e)
    {
        Services.Display.LumenUiBackdropService.Instance.SetEmbeddedCaptureSuppressed(_captureSuppressToken, false);
    }

    public void SetHostWindowHandle(IntPtr hwnd) => _hostWindowHandle = hwnd;

    private readonly int _captureSuppressToken = System.Threading.Interlocked.Increment(ref s_nextCaptureSuppressToken);
    private static int s_nextCaptureSuppressToken;

    public void SetOccluded(bool occluded)
    {
        _isExternallyOccluded = occluded;
        bool hide = occluded || LoadingPanel.Visibility == Visibility.Visible || ErrorPanel.Visibility == Visibility.Visible;
        _compositionHost?.SetOccluded(hide);
        Services.Display.LumenUiBackdropService.Instance.SetEmbeddedCaptureSuppressed(_captureSuppressToken, !occluded && !_isDisposed);
    }

    public async Task PauseAndOccludeAsync()
    {
        if (_isDisposed) return;
        int gen = System.Threading.Volatile.Read(ref _playerGen);
        _wasPlayingBeforeSuspend = _isPlaying;
        SetOccluded(true);
        await PauseAsync();
        CoreWebView2? core = _compositionHost?.CoreWebView2;
        if (_isDisposed || gen != System.Threading.Volatile.Read(ref _playerGen) || !_isExternallyOccluded || core == null) return;
        await StreamingWebViewHelper.TrySuspendLowMemoryAsync(core, "YouTubeEmbed");
    }

    public async Task ResumeFromOccludeAsync(bool occluded = false)
    {
        if (_isDisposed) return;
        int gen = System.Threading.Volatile.Read(ref _playerGen);
        CoreWebView2? core = _compositionHost?.CoreWebView2;
        if (core != null)
        {
            StreamingWebViewHelper.ResumeNormalMemory(core);
        }
        SetOccluded(occluded);
        if (!occluded && _wasPlayingBeforeSuspend && gen == System.Threading.Volatile.Read(ref _playerGen))
        {
            _wasPlayingBeforeSuspend = false;
            await PlayAsync();
        }
    }

    public void SetCornerRadius(CornerRadius radius)
    {
        CornerRadius clamped = new(
            Math.Max(0, radius.TopLeft),
            Math.Max(0, radius.TopRight),
            Math.Max(0, radius.BottomRight),
            Math.Max(0, radius.BottomLeft));

        if (Math.Abs(_cornerRadius.TopLeft - clamped.TopLeft) < 0.01 &&
            Math.Abs(_cornerRadius.TopRight - clamped.TopRight) < 0.01 &&
            Math.Abs(_cornerRadius.BottomRight - clamped.BottomRight) < 0.01 &&
            Math.Abs(_cornerRadius.BottomLeft - clamped.BottomLeft) < 0.01)
        {
            return;
        }

        _cornerRadius = clamped;
        LoadingPanel.CornerRadius = clamped;
        ErrorPanel.CornerRadius = clamped;
        _compositionHost?.SetCornerRadius(clamped);
    }

    public async Task LoadVideoAsync(
        string? videoId,
        string? playlistId,
        int startSeconds,
        bool loop,
        bool isDark,
        bool ccForce = false,
        string? ccLang = null,
        double playbackRate = 1.0)
    {
        if (string.IsNullOrWhiteSpace(videoId) && string.IsNullOrWhiteSpace(playlistId))
        {
            return;
        }

        double clampedRate = Math.Clamp(playbackRate, 0.25, 2.0);
        int gen = System.Threading.Interlocked.Increment(ref _playerGen);
        _isDisposed = false;
        _isPlaying = false;
        _wasPlayingBeforeSuspend = false;
        CurrentPlaybackRate = clampedRate;
        CurrentQuality = string.Empty;
        _currentLoad = (videoId, playlistId, Math.Max(0, startSeconds), loop, isDark, ccForce, ccLang, clampedRate);
        _lastIsDark = isDark;
        _usedLocalFallbackForCurrentLoad = false;

        if (_isInitializing)
        {
            _pendingLoad = _currentLoad;
            return;
        }

        ErrorPanel.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        _compositionHost?.SetOccluded(true);

        bool ready = await EnsureWebViewAsync(isDark);
        if (!ready || _isDisposed || gen != System.Threading.Volatile.Read(ref _playerGen) || _compositionHost?.CoreWebView2 == null)
        {
            return;
        }

        if (_pendingLoad.HasValue)
        {
            var queued = _pendingLoad.Value;
            _pendingLoad = null;
            await LoadVideoAsync(queued.VideoId, queued.PlaylistId, queued.StartSeconds, queued.Loop, queued.IsDark, queued.CcForce, queued.CcLang, queued.PlaybackRate);
            return;
        }

        _compositionHost.CoreWebView2.Profile.PreferredColorScheme = isDark
            ? CoreWebView2PreferredColorScheme.Dark
            : CoreWebView2PreferredColorScheme.Light;

        if (_preferLocalFallback && TryNavigateLocalFallback(persistSessionPreference: false))
        {
            return;
        }

        string configuredUrl = GetConfiguredHostedBaseUrl();
        _activeHostedBaseUrl = configuredUrl;
        DateTimeOffset? persistedUntil = AppServices.YouTubeLocalStore?.GetEmbedUnavailableUntil(configuredUrl);
        if (((s_hostedUnavailableUntilUtc.TryGetValue(configuredUrl, out DateTimeOffset untilUtc) && untilUtc > DateTimeOffset.UtcNow) ||
             (persistedUntil.HasValue && persistedUntil.Value > DateTimeOffset.UtcNow)) &&
            TryNavigateLocalFallback(persistSessionPreference: false))
        {
            return;
        }

        string origin = YouTubeUrlHelper.GetOriginFromUrl(configuredUrl);
        string targetUrl = YouTubeUrlHelper.BuildEmbedShimUrl(
            configuredUrl, videoId, playlistId, Math.Max(0, startSeconds), autoplay: true, loop: loop, isDark: isDark, origin: origin,
            ccForce: ccForce, ccLang: ccLang, playbackRate: clampedRate);

        try
        {
            LumiereDiagnosticsLogger.Log($"[YouTubeEmbed] Navigating v={videoId} list={playlistId} origin={origin}");
            _compositionHost.CoreWebView2.Navigate(targetUrl);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            TryNavigateLocalFallback(persistSessionPreference: true);
        }
    }

    public void ShowEmbedBlockedFallback(string message)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
        ErrorTitleText.Text = "Embedding Disabled";
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        _compositionHost?.SetOccluded(true);
    }

    public Task PauseAsync() => ExecuteVoidScriptAsync("window.__lumiereYtPause && window.__lumiereYtPause()");
    public Task PlayAsync() => ExecuteVoidScriptAsync("window.__lumiereYtPlay && window.__lumiereYtPlay()");
    public Task TogglePlayPauseAsync() => ExecuteVoidScriptAsync("window.__lumiereYtTogglePlay && window.__lumiereYtTogglePlay()");
    public Task ToggleMuteAsync() => ExecuteVoidScriptAsync("window.__lumiereYtToggleMute && window.__lumiereYtToggleMute()");
    public Task SetMutedAsync(bool muted)
    {
        CurrentMuted = muted;
        return ExecuteVoidScriptAsync($"window.__lumiereYtSetMuted && window.__lumiereYtSetMuted({(muted ? "true" : "false")})");
    }
    public Task SetCaptionsAsync(bool enabled, string? langCode = null)
    {
        string escapedLang = JsonSerializer.Serialize(langCode ?? string.Empty);
        return ExecuteVoidScriptAsync($"window.__lumiereYtSetCaptions && window.__lumiereYtSetCaptions({(enabled ? "true" : "false")}, {escapedLang})");
    }
    public Task NextVideoAsync() => ExecuteVoidScriptAsync("window.__lumiereYtNextVideo && window.__lumiereYtNextVideo()");
    public Task PreviousVideoAsync() => ExecuteVoidScriptAsync("window.__lumiereYtPreviousVideo && window.__lumiereYtPreviousVideo()");
    public Task PlayVideoAtAsync(int index) => ExecuteVoidScriptAsync($"window.__lumiereYtPlayVideoAt && window.__lumiereYtPlayVideoAt({Math.Max(0, index)})");
    public Task SetShuffleAsync(bool shuffle) => ExecuteVoidScriptAsync($"window.__lumiereYtSetShuffle && window.__lumiereYtSetShuffle({(shuffle ? "true" : "false")})");
    public Task SetLoopAsync(bool loop) => ExecuteVoidScriptAsync($"window.__lumiereYtSetLoop && window.__lumiereYtSetLoop({(loop ? "true" : "false")})");
    public async Task<bool> TryLoadVideoInPlaceAsync(string videoId, int startSeconds = 0, string? playlistId = null)
    {
        if (_isDisposed || !_isInitialized || !IsPlayerReady || _compositionHost?.CoreWebView2 == null || string.IsNullOrWhiteSpace(videoId))
        {
            return false;
        }
        try
        {
            string vidJson = JsonSerializer.Serialize(videoId.Trim());
            string listJson = JsonSerializer.Serialize(playlistId ?? string.Empty);
            string script = $"window.__lumiereYtLoadVideo ? window.__lumiereYtLoadVideo({vidJson}, {Math.Max(0, startSeconds)}, {listJson}) : false";
            string raw = await _compositionHost.CoreWebView2.ExecuteScriptAsync(script).AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(500));
            if (string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                if (_currentLoad.HasValue)
                {
                    _currentLoad = _currentLoad.Value with { VideoId = videoId.Trim(), PlaylistId = playlistId, StartSeconds = Math.Max(0, startSeconds) };
                }
                return true;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return false;
    }
    public Task SetVolumeAsync(double volume0To100)
    {
        double clamped = Math.Clamp(volume0To100, 0, 100);
        CurrentVolume = clamped;
        if (clamped > 0) CurrentMuted = false;
        return ExecuteVoidScriptAsync($"window.__lumiereYtSetVolume && window.__lumiereYtSetVolume({Math.Round(clamped).ToString(CultureInfo.InvariantCulture)})");
    }
    public Task SetPlaybackRateAsync(double rate)
    {
        double clamped = Math.Clamp(rate, 0.25, 2.0);
        CurrentPlaybackRate = clamped;
        return ExecuteVoidScriptAsync($"window.__lumiereYtSetPlaybackRate && window.__lumiereYtSetPlaybackRate({clamped.ToString("0.##", CultureInfo.InvariantCulture)})");
    }
    public Task SeekToAsync(int seconds) => ExecuteVoidScriptAsync($"window.__lumiereYtSeekTo && window.__lumiereYtSeekTo({Math.Max(0, seconds)})");

    public async Task<double?> TryGetCurrentTimeSecondsAsync()
    {
        if (_isDisposed || !_isInitialized || _compositionHost?.CoreWebView2 == null) return null;
        try
        {
            string raw = await _compositionHost.CoreWebView2.ExecuteScriptAsync("window.__lumiereYtGetCurrentTime ? window.__lumiereYtGetCurrentTime() : null").AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(500));
            if (double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                double.IsFinite(seconds) && seconds >= 0)
            {
                return seconds;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        return null;
    }

    public void UpdateTheme(bool isDark)
    {
        _lastIsDark = isDark;
        bool isHc = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive;
        RequestedTheme = isHc ? ElementTheme.Default : (isDark ? ElementTheme.Dark : ElementTheme.Light);
        _compositionHost?.UpdateTheme(isDark);
        if (_compositionHost?.CoreWebView2 != null && !_isDisposed)
        {
            try
            {
                _compositionHost.CoreWebView2.Profile.PreferredColorScheme = isDark
                    ? CoreWebView2PreferredColorScheme.Dark
                    : CoreWebView2PreferredColorScheme.Light;
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    public void DisposePlayer()
    {
        System.Threading.Interlocked.Increment(ref _playerGen);
        _isDisposed = true;
        Services.Display.LumenUiBackdropService.Instance.SetEmbeddedCaptureSuppressed(_captureSuppressToken, false);
        _isInitializing = false;
        IsPlayerReady = false;
        _isPlaying = false;
        _wasPlayingBeforeSuspend = false;
        _isExternallyOccluded = false;
        _pendingLoad = null;
        _currentLoad = null;
        _activeHostedBaseUrl = string.Empty;
        CaptionTracks = [];
        AvailablePlaybackRates = [];
        ActiveCaptionLang = string.Empty;
        CurrentQuality = string.Empty;
        LoadingPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;

        CompositionWebViewHost? host = _compositionHost;
        _compositionHost = null;
        _isInitialized = false;

        if (host != null)
        {
            try
            {
                if (host.CoreWebView2 != null)
                {
                    host.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
                    host.CoreWebView2.ContainsFullScreenElementChanged -= OnContainsFullScreenElementChanged;
                    host.CoreWebView2.ProcessFailed -= OnProcessFailed;
                    host.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
                    host.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                    host.CoreWebView2.PermissionRequested -= OnPermissionRequested;
                }
                host.Dispose();
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    private static string GetConfiguredHostedBaseUrl()
    {
        string url = AppServices.ConfigService?.Config?.YouTubeEmbedHostUrl ?? YouTubeUrlHelper.HostedEmbedBaseUrl;
        return string.IsNullOrWhiteSpace(url) ? YouTubeUrlHelper.HostedEmbedBaseUrl : url;
    }

    private async Task<bool> EnsureWebViewAsync(bool isDark)
    {
        if (_isInitialized && _compositionHost?.CoreWebView2 != null) return true;
        if (_isInitializing) return false;

        _isInitializing = true;
        try
        {
            var host = new CompositionWebViewHost(EmbedHostGrid, _hostWindowHandle, "LumiereYouTubeDCompHost", "YouTubeDComp");
            _compositionHost = host;

            CoreWebView2Environment env = await StreamingWebViewHelper.GetOrCreateEnvironmentAsync();
            if (_isDisposed || !ReferenceEquals(_compositionHost, host))
            {
                host.Dispose();
                return false;
            }

            bool ok = await host.InitializeAsync(env, isDark, _cornerRadius, isOccluded: true);
            if (!ok || _isDisposed || !ReferenceEquals(_compositionHost, host) || host.CoreWebView2 == null)
            {
                host.Dispose();
                if (ReferenceEquals(_compositionHost, host)) _compositionHost = null;
                if (!_isDisposed)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                    ErrorTitleText.Text = "Player Unavailable";
                    ErrorText.Text = "Unable to initialize the YouTube embed player.";
                    ErrorPanel.Visibility = Visibility.Visible;
                }
                return false;
            }

            StreamingWebViewHelper.ConfigureCoreWebView2(host.CoreWebView2, isDark);

            string localEmbedFolder = Path.Combine(AppContext.BaseDirectory, "Assets", "YouTubeEmbed");
            if (Directory.Exists(localEmbedFolder))
            {
                host.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    YouTubeUrlHelper.LocalEmbedVirtualHost,
                    localEmbedFolder,
                    CoreWebView2HostResourceAccessKind.Allow);
            }

            host.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            host.CoreWebView2.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
            host.CoreWebView2.ProcessFailed += OnProcessFailed;
            host.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            host.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            host.CoreWebView2.PermissionRequested += OnPermissionRequested;
            _isInitialized = true;
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            bool wasDisposed = _isDisposed;
            DisposePlayer();
            if (!wasDisposed)
            {
                LoadingPanel.Visibility = Visibility.Collapsed;
                ErrorTitleText.Text = "Player Unavailable";
                ErrorText.Text = "Unable to initialize the YouTube embed player.";
                ErrorPanel.Visibility = Visibility.Visible;
            }
            return false;
        }
        finally
        {
            _isInitializing = false;
        }
    }

    private bool TryNavigateLocalFallback(bool persistSessionPreference = true)
    {
        if (_usedLocalFallbackForCurrentLoad || _isDisposed || !_currentLoad.HasValue || _compositionHost?.CoreWebView2 == null)
        {
            return false;
        }

        string localHtml = Path.Combine(AppContext.BaseDirectory, "Assets", "YouTubeEmbed", "youtube.html");
        if (!File.Exists(localHtml)) return false;

        _usedLocalFallbackForCurrentLoad = true;
        if (persistSessionPreference) _preferLocalFallback = true;

        var load = _currentLoad.Value;
        string fallbackUrl = YouTubeUrlHelper.BuildEmbedShimUrl(
            YouTubeUrlHelper.LocalEmbedBaseUrl,
            load.VideoId,
            load.PlaylistId,
            load.StartSeconds,
            autoplay: true,
            loop: load.Loop,
            isDark: load.IsDark,
            origin: $"https://{YouTubeUrlHelper.LocalEmbedVirtualHost}",
            ccForce: load.CcForce,
            ccLang: load.CcLang,
            playbackRate: load.PlaybackRate);

        try
        {
            LumiereDiagnosticsLogger.Log($"[YouTubeEmbed] Navigating local virtual-host fallback v={load.VideoId}");
            _compositionHost.CoreWebView2.Navigate(fallbackUrl);
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    private async Task ExecuteVoidScriptAsync(string script)
    {
        if (_isDisposed || !_isInitialized || _compositionHost?.CoreWebView2 == null) return;
        try
        {
            await _compositionHost.CoreWebView2.ExecuteScriptAsync(script).AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(400));
        }
        catch (TimeoutException) { }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_isDisposed) return;

        LumiereDiagnosticsLogger.Log($"[YouTubeEmbed] NavCompleted ok={args.IsSuccess} http={args.HttpStatusCode} err={args.WebErrorStatus}");
        if (!args.IsSuccess || args.HttpStatusCode >= 400)
        {
            if (StreamingWebViewHelper.IsBenignNavigationCancellation(args.WebErrorStatus) && args.HttpStatusCode < 400)
            {
                return;
            }

            if (args.HttpStatusCode == 404 && !string.IsNullOrWhiteSpace(_activeHostedBaseUrl))
            {
                DateTimeOffset cooldownUntil = DateTimeOffset.UtcNow.Add(HostedUnavailableCooldown);
                s_hostedUnavailableUntilUtc[_activeHostedBaseUrl] = cooldownUntil;
                AppServices.YouTubeLocalStore?.SetEmbedUnavailableUntil(_activeHostedBaseUrl, cooldownUntil);
            }

            if (TryNavigateLocalFallback()) return;

            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorTitleText.Text = "Unable to Load Player";
            ErrorText.Text = "Check your connection or open this video in Web View.";
            ErrorPanel.Visibility = Visibility.Visible;
            _compositionHost?.SetOccluded(true);
            return;
        }

        LoadingPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;
        _compositionHost?.SetOccluded(_isExternallyOccluded);
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_isDisposed) return;
        try
        {
            string msg = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(msg)) return;
            using JsonDocument doc = JsonDocument.Parse(msg);
            if (!doc.RootElement.TryGetProperty("type", out JsonElement typeProp) || typeProp.ValueKind != JsonValueKind.String) return;

            string msgType = typeProp.GetString()?.ToLowerInvariant() ?? string.Empty;
            int msgGen = System.Threading.Volatile.Read(ref _playerGen);
            if (msgType is "ready" or "error")
            {
                LumiereDiagnosticsLogger.Log($"[YouTubeEmbed] WebMsg type={msgType} raw={msg}");
            }

            switch (msgType)
            {
                case "ready":
                    double rVol = doc.RootElement.TryGetProperty("volume", out JsonElement rvEl) && rvEl.TryGetDouble(out double rvv) ? Math.Clamp(rvv, 0, 100) : CurrentVolume;
                    bool rMuted = doc.RootElement.TryGetProperty("muted", out JsonElement rmEl) && rmEl.ValueKind == JsonValueKind.True;
                    double rRate = doc.RootElement.TryGetProperty("rate", out JsonElement rrEl) && rrEl.TryGetDouble(out double rrv) ? Math.Clamp(rrv, 0.25, 2.0) : CurrentPlaybackRate;
                    string rQuality = doc.RootElement.TryGetProperty("quality", out JsonElement rqEl) && rqEl.ValueKind == JsonValueKind.String ? rqEl.GetString() ?? string.Empty : string.Empty;
                    string[] rLevels = ReadStringArray(doc.RootElement, "levels");
                    double[] rRates = [];
                    if (doc.RootElement.TryGetProperty("rates", out JsonElement ratesEl) && ratesEl.ValueKind == JsonValueKind.Array)
                    {
                        var rateList = new System.Collections.Generic.List<double>();
                        foreach (JsonElement re in ratesEl.EnumerateArray())
                        {
                            if (re.TryGetDouble(out double rv) && double.IsFinite(rv) && rv >= 0.25 && rv <= 2.0)
                            {
                                rateList.Add(rv);
                            }
                        }
                        rRates = [.. rateList];
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isDisposed || msgGen != System.Threading.Volatile.Read(ref _playerGen)) return;
                        IsPlayerReady = true;
                        LoadingPanel.Visibility = Visibility.Collapsed;
                        ErrorPanel.Visibility = Visibility.Collapsed;
                        _compositionHost?.SetOccluded(_isExternallyOccluded);
                        CurrentVolume = rVol;
                        CurrentMuted = rMuted;
                        CurrentPlaybackRate = rRate;
                        CurrentQuality = rQuality;
                        AvailablePlaybackRates = rRates;
                        VolumeChanged?.Invoke(this, (rVol, rMuted));
                        PlaybackRateChanged?.Invoke(this, rRate);
                        if (rRates.Length > 0) AvailableRatesUpdated?.Invoke(this, rRates);
                        QualityChanged?.Invoke(this, (rQuality, rLevels));
                        ReadyOccurred?.Invoke(this, EventArgs.Empty);
                    });
                    break;
                case "captions":
                    string activeLang = doc.RootElement.TryGetProperty("activeLang", out JsonElement alEl) && alEl.ValueKind == JsonValueKind.String
                        ? alEl.GetString() ?? string.Empty
                        : string.Empty;
                    (string LanguageCode, string DisplayName)[] capTracks = [];
                    if (doc.RootElement.TryGetProperty("tracks", out JsonElement trEl) && trEl.ValueKind == JsonValueKind.Array)
                    {
                        var trackList = new System.Collections.Generic.List<(string, string)>();
                        foreach (JsonElement tr in trEl.EnumerateArray())
                        {
                            if (tr.ValueKind != JsonValueKind.Object) continue;
                            string langCode = tr.TryGetProperty("languageCode", out JsonElement lcEl) && lcEl.ValueKind == JsonValueKind.String ? lcEl.GetString() ?? string.Empty : string.Empty;
                            string name = tr.TryGetProperty("displayName", out JsonElement dnEl) && dnEl.ValueKind == JsonValueKind.String ? dnEl.GetString() ?? string.Empty : string.Empty;
                            if (!string.IsNullOrWhiteSpace(langCode))
                            {
                                trackList.Add((langCode, string.IsNullOrWhiteSpace(name) ? langCode : name));
                            }
                        }
                        capTracks = [.. trackList];
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isDisposed || msgGen != System.Threading.Volatile.Read(ref _playerGen)) return;
                        ActiveCaptionLang = activeLang;
                        CaptionTracks = capTracks;
                        CaptionTracksChanged?.Invoke(this, (activeLang, capTracks));
                    });
                    break;
                case "autoplay_blocked":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen)) AutoplayBlockedOccurred?.Invoke(this, EventArgs.Empty);
                    });
                    break;
                case "quality":
                    string quality = doc.RootElement.TryGetProperty("quality", out JsonElement qEl) && qEl.ValueKind == JsonValueKind.String ? qEl.GetString() ?? string.Empty : string.Empty;
                    string[] levels = ReadStringArray(doc.RootElement, "levels");
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen))
                        {
                            CurrentQuality = quality;
                            QualityChanged?.Invoke(this, (quality, levels));
                        }
                    });
                    break;
                case "rate":
                    if (doc.RootElement.TryGetProperty("rate", out JsonElement rateEl) && rateEl.TryGetDouble(out double rateVal))
                    {
                        double clamped = Math.Clamp(rateVal, 0.25, 2.0);
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen))
                            {
                                CurrentPlaybackRate = clamped;
                                PlaybackRateChanged?.Invoke(this, clamped);
                            }
                        });
                    }
                    break;
                case "volume":
                    double vol = doc.RootElement.TryGetProperty("volume", out JsonElement vEl) && vEl.TryGetDouble(out double vv) ? Math.Clamp(vv, 0, 100) : CurrentVolume;
                    bool muted = doc.RootElement.TryGetProperty("muted", out JsonElement mEl) && mEl.ValueKind == JsonValueKind.True;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen))
                        {
                            CurrentVolume = vol;
                            CurrentMuted = muted;
                            VolumeChanged?.Invoke(this, (vol, muted));
                        }
                    });
                    break;
                case "state":
                    string state = doc.RootElement.TryGetProperty("state", out JsonElement stEl) ? stEl.GetString() ?? string.Empty : string.Empty;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen) && !string.IsNullOrEmpty(state))
                        {
                            if (string.Equals(state, "playing", StringComparison.OrdinalIgnoreCase)) _isPlaying = true;
                            else if (state is "paused" or "ended" or "cued") _isPlaying = false;
                            PlaybackStateChanged?.Invoke(this, state);
                        }
                    });
                    break;
                case "time":
                    double cur = doc.RootElement.TryGetProperty("current", out JsonElement cEl) && cEl.TryGetDouble(out double cv) ? cv : 0;
                    double dur = doc.RootElement.TryGetProperty("duration", out JsonElement dEl) && dEl.TryGetDouble(out double dv) ? dv : 0;
                    double buf = doc.RootElement.TryGetProperty("buffered", out JsonElement bEl) && bEl.TryGetDouble(out double bv) ? Math.Clamp(bv, 0.0, 1.0) : CurrentBufferedFraction;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _playerGen))
                        {
                            CurrentBufferedFraction = buf;
                            BufferedFractionUpdated?.Invoke(this, buf);
                            PlaybackTimeUpdated?.Invoke(this, (cur, dur));
                        }
                    });
                    break;
                case "error":
                    int code = doc.RootElement.TryGetProperty("code", out JsonElement codeEl) && codeEl.TryGetInt32(out int cd) ? cd : 0;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isDisposed || msgGen != System.Threading.Volatile.Read(ref _playerGen)) return;
                        _isPlaying = false;
                        LoadingPanel.Visibility = Visibility.Collapsed;
                        ErrorTitleText.Text = code == 153 ? "Origin Configuration Error (153)" : "Playback Restricted";
                        ErrorText.Text = code switch
                        {
                            101 or 150 => "YouTube blocked embedded playback for this video (Error " + code + "). Open in Web View to watch it.",
                            100 => "This video is unavailable, private, or removed.",
                            153 => "YouTube rejected the embed origin referrer (Error 153). Use Web View or deploy the hosted HTTPS shim.",
                            _ => $"YouTube player error ({code}). Try Web View instead."
                        };
                        ErrorPanel.Visibility = Visibility.Visible;
                        _compositionHost?.SetOccluded(true);
                        PlayerErrorOccurred?.Invoke(this, code);
                    });
                    break;
            }
        }
        catch (JsonException ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }
    }

    private void OnContainsFullScreenElementChanged(CoreWebView2 sender, object args)
    {
        if (_isDisposed) return;
        bool isFull = sender.ContainsFullScreenElement;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isDisposed) FullscreenChanged?.Invoke(this, isFull);
        });
    }

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        var kind = args.ProcessFailedKind;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            var saved = _currentLoad;
            if (kind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                DisposePlayer();
                _currentLoad = saved;
                _isDisposed = false; // Allow Retry to rebuild cleanly
            }
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorTitleText.Text = "Player Stopped";
            ErrorText.Text = "The YouTube player process stopped unexpectedly.";
            ErrorPanel.Visibility = Visibility.Visible;
            _compositionHost?.SetOccluded(true);
        });
    }

    private void OnPermissionRequested(CoreWebView2 sender, CoreWebView2PermissionRequestedEventArgs args)
    {
        if (args.PermissionKind == CoreWebView2PermissionKind.Autoplay &&
            Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) &&
            (uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith("youtube-nocookie.com", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, YouTubeUrlHelper.LocalEmbedVirtualHost, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(uri.Host, "trailblazer-99.github.io", StringComparison.OrdinalIgnoreCase)))
        {
            args.State = CoreWebView2PermissionState.Allow;
            args.Handled = true;
        }
    }

    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _ = Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isDisposed) _compositionHost?.RequestSync();
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_currentLoad.HasValue)
            {
                _preferLocalFallback = false;
                string configuredUrl = GetConfiguredHostedBaseUrl();
                s_hostedUnavailableUntilUtc.TryRemove(configuredUrl, out _);
                AppServices.YouTubeLocalStore?.SetEmbedUnavailableUntil(configuredUrl, null);
                var l = _currentLoad.Value;
                await LoadVideoAsync(l.VideoId, l.PlaylistId, l.StartSeconds, l.Loop, l.IsDark, l.CcForce, l.CcLang, l.PlaybackRate);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }

    private static string[] ReadStringArray(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var items = new System.Collections.Generic.List<string>();
        foreach (JsonElement el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s)) items.Add(s);
            }
        }
        return items.ToArray();
    }

    private void OnOpenWebViewClick(object sender, RoutedEventArgs e) => OpenInWebRequested?.Invoke(this, EventArgs.Empty);
}
