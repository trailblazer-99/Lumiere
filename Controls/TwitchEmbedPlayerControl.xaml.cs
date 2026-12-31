using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TwitchEmbedPlayerControl : UserControl
{
    private static readonly TimeSpan HostedUnavailableCooldown = TimeSpan.FromHours(24);
    private static readonly TimeSpan HostedErrorCooldown = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ReadyFallbackTimeout = TimeSpan.FromSeconds(8);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> s_hostedUnavailableUntilUtc = new(StringComparer.OrdinalIgnoreCase);

    private TwitchCompositionWebViewHost? _compositionHost;
    private DispatcherTimer? _readyFallbackTimer;
    private int _readyTimerGeneration;
    private IntPtr _hostWindowHandle;
    private int _loadGeneration;
    private bool _isInitialized;
    private bool _isInitializing;
    private bool _isDisposed;
    private bool _isExternallyOccluded;
    private bool _isPlaying;
    private bool _wasPlayingBeforeSuspend;
    private bool _preferLocalFallback;
    private bool _usedLocalFallbackForCurrentRoute;
    private bool _lastIsDark = true;
    private bool _initialMuted;
    private CornerRadius _cornerRadius;
    private string _activeHostedBaseUrl = string.Empty;
    private TwitchRoute? _currentRoute;
    private (TwitchRoute Route, bool IsDark, bool InitialMuted)? _pendingRoute;

    public event EventHandler<bool>? FullscreenChanged;
    public event EventHandler? ProcessFailedOccurred;
    public event EventHandler<bool>? EmbedFallbackChanged;
    public event EventHandler<bool>? StreamOfflineChanged;
    public event EventHandler<bool>? PlayingStateChanged;
    public event EventHandler? EmbedReady;
    public event EventHandler<(string ActiveQuality, (string Name, string Group)[] Qualities)>? QualitiesChanged;

    public string CurrentQuality { get; private set; } = string.Empty;
    public (string Name, string Group)[] AvailableQualities { get; private set; } = [];

    public bool IsUsingLocalFallback => _usedLocalFallbackForCurrentRoute || _preferLocalFallback;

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

    public Task PauseAsync()
    {
        bool wasPlaying = _isPlaying;
        return ExecuteVoidScriptAsync(wasPlaying
            ? "window.__lumierePause ? window.__lumierePause() : (window.__lumiereTogglePlay && window.__lumiereTogglePlay())"
            : "window.__lumierePause && window.__lumierePause()");
    }

    public Task PlayAsync()
    {
        bool wasPlaying = _isPlaying;
        return ExecuteVoidScriptAsync(!wasPlaying
            ? "window.__lumierePlay ? window.__lumierePlay() : (window.__lumiereTogglePlay && window.__lumiereTogglePlay())"
            : "window.__lumierePlay && window.__lumierePlay()");
    }

    public async Task PauseAndOccludeAsync()
    {
        if (_isDisposed) return;
        int gen = System.Threading.Volatile.Read(ref _loadGeneration);
        _wasPlayingBeforeSuspend = _isPlaying;
        SetOccluded(true);
        await PauseAsync();
        CoreWebView2? core = _compositionHost?.CoreWebView2;
        if (_isDisposed || gen != System.Threading.Volatile.Read(ref _loadGeneration) || !_isExternallyOccluded || core == null) return;
        await StreamingWebViewHelper.TrySuspendLowMemoryAsync(core, "TwitchEmbed");
    }

    public async Task ResumeFromOccludeAsync(bool occluded = false)
    {
        if (_isDisposed) return;
        int gen = System.Threading.Volatile.Read(ref _loadGeneration);
        CoreWebView2? core = _compositionHost?.CoreWebView2;
        if (core != null)
        {
            StreamingWebViewHelper.ResumeNormalMemory(core);
        }
        SetOccluded(occluded);
        if (!occluded && _wasPlayingBeforeSuspend && gen == System.Threading.Volatile.Read(ref _loadGeneration))
        {
            _wasPlayingBeforeSuspend = false;
            await PlayAsync();
        }
    }

    public TwitchEmbedPlayerControl()
    {
        InitializeComponent();
        Unloaded += OnControlUnloaded;
    }

    private void OnControlUnloaded(object sender, RoutedEventArgs e)
    {
        StopReadyFallbackTimer();
        Services.Display.LumenUiBackdropService.Instance.SetEmbeddedCaptureSuppressed(_captureSuppressToken, false);
    }

    private void StartReadyFallbackTimer()
    {
        _readyTimerGeneration = System.Threading.Volatile.Read(ref _loadGeneration);
        if (_readyFallbackTimer == null)
        {
            _readyFallbackTimer = new DispatcherTimer { Interval = ReadyFallbackTimeout };
            _readyFallbackTimer.Tick += OnReadyFallbackTimerTick;
        }
        _readyFallbackTimer.Stop();
        _readyFallbackTimer.Start();
    }

    private void StopReadyFallbackTimer()
    {
        _readyFallbackTimer?.Stop();
    }

    private void OnReadyFallbackTimerTick(object? sender, object e)
    {
        StopReadyFallbackTimer();
        if (_isDisposed) return;
        if (_readyTimerGeneration != System.Threading.Volatile.Read(ref _loadGeneration)) return;
        if (ErrorPanel.Visibility != Visibility.Visible)
        {
            LoadingPanel.Visibility = Visibility.Collapsed;
            _compositionHost?.SetOccluded(_isExternallyOccluded);
        }
    }

    public Task ReloadFromHostedAsync()
    {
        _preferLocalFallback = false;
        string configuredUrl = GetConfiguredHostedBaseUrl();
        s_hostedUnavailableUntilUtc.TryRemove(configuredUrl, out _);
        AppServices.TwitchLocalStore?.SetEmbedUnavailableUntil(configuredUrl, null);
        return _currentRoute != null ? LoadRouteAsync(_currentRoute, _lastIsDark) : Task.CompletedTask;
    }

    private static string GetConfiguredHostedBaseUrl()
    {
        string configuredUrl = AppServices.ConfigService?.Config?.TwitchEmbedHostUrl ?? TwitchUrlHelper.HostedEmbedBaseUrl;
        return string.IsNullOrWhiteSpace(configuredUrl) ? TwitchUrlHelper.HostedEmbedBaseUrl : configuredUrl;
    }

    public async Task LoadRouteAsync(TwitchRoute route, bool isDark, bool initialMuted = false)
    {
        ArgumentNullException.ThrowIfNull(route);
        int gen = System.Threading.Interlocked.Increment(ref _loadGeneration);
        _isDisposed = false;
        _isPlaying = false;
        _wasPlayingBeforeSuspend = false;
        _currentRoute = route;
        _lastIsDark = isDark;
        _initialMuted = initialMuted;
        _usedLocalFallbackForCurrentRoute = false;
        StopReadyFallbackTimer();

        if (_isInitializing)
        {
            _pendingRoute = (route, isDark, initialMuted);
            return;
        }

        ErrorPanel.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        SetOccluded(true);

        bool ready = await EnsureWebViewAsync(isDark);
        if (!ready || _isDisposed || gen != System.Threading.Volatile.Read(ref _loadGeneration) || _compositionHost?.CoreWebView2 == null)
        {
            return;
        }

        if (_pendingRoute.HasValue)
        {
            (TwitchRoute queuedRoute, bool queuedDark, bool queuedMuted) = _pendingRoute.Value;
            _pendingRoute = null;
            await LoadRouteAsync(queuedRoute, queuedDark, queuedMuted);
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
        DateTimeOffset? persistedUntil = AppServices.TwitchLocalStore?.GetEmbedUnavailableUntil(configuredUrl);
        if (((s_hostedUnavailableUntilUtc.TryGetValue(configuredUrl, out DateTimeOffset untilUtc) && untilUtc > DateTimeOffset.UtcNow) ||
             (persistedUntil.HasValue && persistedUntil.Value > DateTimeOffset.UtcNow)) &&
            TryNavigateLocalFallback(persistSessionPreference: false))
        {
            return;
        }

        EmbedFallbackChanged?.Invoke(this, false);
        string parentDomain = TwitchUrlHelper.GetParentDomainFromUrl(configuredUrl);
        string targetUrl = TwitchUrlHelper.BuildEmbedShimUrl(configuredUrl, route, parentDomain, isDark, _initialMuted);

        try
        {
            LumiereDiagnosticsLogger.Log($"[TwitchEmbed] Navigating route={route.Kind} channel={route.ChannelLogin} host={parentDomain}");
            _compositionHost.CoreWebView2.Navigate(targetUrl);
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            TryNavigateLocalFallback(persistSessionPreference: true);
        }
    }

    public Task TogglePlayPauseAsync() => ExecuteVoidScriptAsync("window.__lumiereTogglePlay && window.__lumiereTogglePlay()");

    public Task ToggleMuteAsync() => ExecuteVoidScriptAsync("window.__lumiereToggleMute && window.__lumiereToggleMute()");

    public Task SetMutedAsync(bool muted) =>
        ExecuteVoidScriptAsync($"window.__lumiereSetMuted && window.__lumiereSetMuted({(muted ? "true" : "false")})");

    public Task SetVolumeAsync(double volume) =>
        ExecuteVoidScriptAsync($"window.__lumiereSetVolume && window.__lumiereSetVolume({Math.Clamp(volume, 0.0, 1.0).ToString(CultureInfo.InvariantCulture)})");

    public Task SeekAsync(double seconds) =>
        ExecuteVoidScriptAsync($"window.__lumiereSeek && window.__lumiereSeek({Math.Max(0.0, seconds).ToString(CultureInfo.InvariantCulture)})");

    public Task SetQualityAsync(string group)
    {
        string escaped = JsonSerializer.Serialize(group ?? string.Empty);
        return ExecuteVoidScriptAsync($"window.__lumiereSetQuality && window.__lumiereSetQuality({escaped})");
    }

    public Task SetChannelAsync(string login)
    {
        string escaped = JsonSerializer.Serialize((login ?? string.Empty).Trim().ToLowerInvariant());
        return ExecuteVoidScriptAsync($"window.__lumiereSetChannel && window.__lumiereSetChannel({escaped})");
    }

    public Task SetVideoAsync(string videoId, int timestampSeconds = 0)
    {
        string escaped = JsonSerializer.Serialize((videoId ?? string.Empty).Trim());
        return ExecuteVoidScriptAsync($"window.__lumiereSetVideo && window.__lumiereSetVideo({escaped}, {Math.Max(0, timestampSeconds)})");
    }

    public async Task<double?> GetVolumeAsync()
    {
        string? raw = await ExecuteQueryScriptAsync("window.__lumiereGetVolume ? window.__lumiereGetVolume() : null");
        if (double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v))
        {
            return Math.Clamp(v, 0.0, 1.0);
        }
        return null;
    }

    public async Task<string?> GetPlaybackStatsJsonAsync()
    {
        string? raw = await ExecuteQueryScriptAsync("window.__lumiereGetPlaybackStats ? window.__lumiereGetPlaybackStats() : null");
        return string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "null", StringComparison.OrdinalIgnoreCase) ? null : raw.Trim();
    }

    private async Task<string?> ExecuteQueryScriptAsync(string script)
    {
        if (_isDisposed || !_isInitialized || _compositionHost?.CoreWebView2 == null)
        {
            return null;
        }
        try
        {
            return await _compositionHost.CoreWebView2.ExecuteScriptAsync(script).AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(500));
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return null;
        }
    }

    private async Task ExecuteVoidScriptAsync(string script)
    {
        if (_isDisposed || !_isInitialized || _compositionHost?.CoreWebView2 == null)
        {
            return;
        }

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

    public void UpdateTheme(bool isDark)
    {
        _lastIsDark = isDark;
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

    public async Task<double?> TryGetCurrentTimeSecondsAsync()
    {
        if (_isDisposed || !_isInitialized || _compositionHost?.CoreWebView2 == null)
        {
            return null;
        }

        try
        {
            string raw = await _compositionHost.CoreWebView2.ExecuteScriptAsync("window.__lumiereGetCurrentTime ? window.__lumiereGetCurrentTime() : null").AsTask()
                .WaitAsync(TimeSpan.FromMilliseconds(500));
            if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "null", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                double.IsFinite(seconds) && seconds >= 0)
            {
                return seconds;
            }
        }
        catch (TimeoutException) { }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
        }

        return null;
    }

    public void DisposePlayer()
    {
        System.Threading.Interlocked.Increment(ref _loadGeneration);
        _isDisposed = true;
        StopReadyFallbackTimer();
        if (_readyFallbackTimer != null)
        {
            _readyFallbackTimer.Tick -= OnReadyFallbackTimerTick;
            _readyFallbackTimer = null;
        }
        Services.Display.LumenUiBackdropService.Instance.SetEmbeddedCaptureSuppressed(_captureSuppressToken, false);
        _isInitializing = false;
        _isPlaying = false;
        _wasPlayingBeforeSuspend = false;
        _isExternallyOccluded = false;
        _pendingRoute = null;
        _activeHostedBaseUrl = string.Empty;
        CurrentQuality = string.Empty;
        AvailableQualities = [];
        LoadingPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;

        TwitchCompositionWebViewHost? host = _compositionHost;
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
                }
                host.Dispose();
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    private async Task<bool> EnsureWebViewAsync(bool isDark)
    {
        if (_isInitialized && _compositionHost?.CoreWebView2 != null)
        {
            return true;
        }

        if (_isInitializing)
        {
            return false;
        }

        _isInitializing = true;
        try
        {
            var host = new TwitchCompositionWebViewHost(EmbedHostGrid, _hostWindowHandle);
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
                if (ReferenceEquals(_compositionHost, host))
                {
                    _compositionHost = null;
                }
                if (!_isDisposed)
                {
                    LoadingPanel.Visibility = Visibility.Collapsed;
                    ErrorText.Text = "Unable to initialize the Twitch embed player.";
                    ErrorPanel.Visibility = Visibility.Visible;
                }
                return false;
            }

            StreamingWebViewHelper.ConfigureCoreWebView2(host.CoreWebView2, isDark);

            string localEmbedFolder = Path.Combine(AppContext.BaseDirectory, "Assets", "TwitchEmbed");
            if (Directory.Exists(localEmbedFolder))
            {
                host.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    TwitchUrlHelper.LocalEmbedVirtualHost,
                    localEmbedFolder,
                    CoreWebView2HostResourceAccessKind.Allow);
            }

            host.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
            host.CoreWebView2.ContainsFullScreenElementChanged += OnContainsFullScreenElementChanged;
            host.CoreWebView2.ProcessFailed += OnProcessFailed;
            host.CoreWebView2.NewWindowRequested += OnNewWindowRequested;
            host.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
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
                ErrorText.Text = "Unable to initialize the Twitch embed player.";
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
        if (_usedLocalFallbackForCurrentRoute || _isDisposed || _currentRoute == null || _compositionHost?.CoreWebView2 == null)
        {
            return false;
        }

        string localHtml = Path.Combine(AppContext.BaseDirectory, "Assets", "TwitchEmbed", "twitch.html");
        if (!File.Exists(localHtml))
        {
            return false;
        }

        _usedLocalFallbackForCurrentRoute = true;
        if (persistSessionPreference)
        {
            _preferLocalFallback = true;
        }
        EmbedFallbackChanged?.Invoke(this, true);
        string fallbackUrl = TwitchUrlHelper.BuildEmbedShimUrl(
            TwitchUrlHelper.LocalEmbedBaseUrl,
            _currentRoute,
            TwitchUrlHelper.LocalEmbedVirtualHost,
            _lastIsDark,
            _initialMuted);

        try
        {
            _compositionHost.CoreWebView2.Navigate(fallbackUrl);
            return true;
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            return false;
        }
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_isDisposed) return;

        LumiereDiagnosticsLogger.Log($"[TwitchEmbed] NavCompleted ok={args.IsSuccess} http={args.HttpStatusCode} err={args.WebErrorStatus}");
        if (!args.IsSuccess || args.HttpStatusCode >= 400)
        {
            if (StreamingWebViewHelper.IsBenignNavigationCancellation(args.WebErrorStatus) && args.HttpStatusCode < 400)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(_activeHostedBaseUrl))
            {
                if (args.HttpStatusCode == 404)
                {
                    DateTimeOffset until = DateTimeOffset.UtcNow.Add(HostedUnavailableCooldown);
                    s_hostedUnavailableUntilUtc[_activeHostedBaseUrl] = until;
                    AppServices.TwitchLocalStore?.SetEmbedUnavailableUntil(_activeHostedBaseUrl, until);
                }
                else if (args.HttpStatusCode is 403 or >= 500)
                {
                    DateTimeOffset until = DateTimeOffset.UtcNow.Add(HostedErrorCooldown);
                    s_hostedUnavailableUntilUtc[_activeHostedBaseUrl] = until;
                    AppServices.TwitchLocalStore?.SetEmbedUnavailableUntil(_activeHostedBaseUrl, until);
                }
            }

            if (TryNavigateLocalFallback())
            {
                return;
            }

            StopReadyFallbackTimer();
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorText.Text = "Unable to load the Twitch player. Check your connection and retry.";
            ErrorPanel.Visibility = Visibility.Visible;
            _compositionHost?.SetOccluded(true);
            return;
        }

        // Keep LoadingPanel visible until the Twitch Embed SDK emits "ready" (with safety fallback timer)
        // so users don't see a blank dark flash between HTML load and SDK initialization.
        ErrorPanel.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        _compositionHost?.SetOccluded(true);
        StartReadyFallbackTimer();
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_isDisposed) return;
        try
        {
            string msg = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(msg)) return;
            using JsonDocument doc = JsonDocument.Parse(msg);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("type", out JsonElement typeProp) ||
                typeProp.ValueKind != JsonValueKind.String)
            {
                return;
            }

            string msgType = typeProp.GetString()?.ToLowerInvariant() ?? string.Empty;
            int msgGen = System.Threading.Volatile.Read(ref _loadGeneration);
            if (msgType is "ready" or "error" or "offline")
            {
                LumiereDiagnosticsLogger.Log($"[TwitchEmbed] WebMsg type={msgType}");
            }
            switch (msgType)
            {
                case "error":
                    if (!string.IsNullOrWhiteSpace(_activeHostedBaseUrl) && !_usedLocalFallbackForCurrentRoute)
                    {
                        DateTimeOffset until = DateTimeOffset.UtcNow.Add(HostedErrorCooldown);
                        s_hostedUnavailableUntilUtc[_activeHostedBaseUrl] = until;
                        AppServices.TwitchLocalStore?.SetEmbedUnavailableUntil(_activeHostedBaseUrl, until);
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isDisposed || msgGen != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                        StopReadyFallbackTimer();
                        _isPlaying = false;
                        LoadingPanel.Visibility = Visibility.Collapsed;
                        ErrorText.Text = "Twitch Embed SDK could not load. Check network access or retry.";
                        ErrorPanel.Visibility = Visibility.Visible;
                        _compositionHost?.SetOccluded(true);
                    });
                    break;
                case "ready":
                    string activeQuality = doc.RootElement.TryGetProperty("quality", out JsonElement aqEl) && aqEl.ValueKind == JsonValueKind.String
                        ? aqEl.GetString() ?? string.Empty
                        : string.Empty;
                    (string Name, string Group)[] qualities = [];
                    if (doc.RootElement.TryGetProperty("qualities", out JsonElement qsEl) && qsEl.ValueKind == JsonValueKind.Array)
                    {
                        var list = new System.Collections.Generic.List<(string, string)>();
                        foreach (JsonElement item in qsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            string name = item.TryGetProperty("name", out JsonElement nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() ?? string.Empty : string.Empty;
                            string grp = item.TryGetProperty("group", out JsonElement gEl) && gEl.ValueKind == JsonValueKind.String ? gEl.GetString() ?? string.Empty : string.Empty;
                            if (!string.IsNullOrWhiteSpace(grp))
                            {
                                list.Add((string.IsNullOrWhiteSpace(name) ? grp : name, grp));
                            }
                        }
                        qualities = [.. list];
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (_isDisposed || msgGen != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                        StopReadyFallbackTimer();
                        CurrentQuality = activeQuality;
                        AvailableQualities = qualities;
                        LoadingPanel.Visibility = Visibility.Collapsed;
                        ErrorPanel.Visibility = Visibility.Collapsed;
                        _compositionHost?.SetOccluded(_isExternallyOccluded);
                        if (qualities.Length > 0 || !string.IsNullOrEmpty(activeQuality))
                        {
                            QualitiesChanged?.Invoke(this, (activeQuality, qualities));
                        }
                        EmbedReady?.Invoke(this, EventArgs.Empty);
                    });
                    break;
                case "play":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _loadGeneration))
                        {
                            _isPlaying = true;
                            StreamOfflineChanged?.Invoke(this, false);
                            PlayingStateChanged?.Invoke(this, true);
                        }
                    });
                    break;
                case "pause":
                case "ended":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _loadGeneration))
                        {
                            _isPlaying = false;
                            PlayingStateChanged?.Invoke(this, false);
                        }
                    });
                    break;
                case "offline":
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_isDisposed && msgGen == System.Threading.Volatile.Read(ref _loadGeneration))
                        {
                            StopReadyFallbackTimer();
                            LoadingPanel.Visibility = Visibility.Collapsed;
                            _isPlaying = false;
                            PlayingStateChanged?.Invoke(this, false);
                            StreamOfflineChanged?.Invoke(this, true);
                        }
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
            if (_isDisposed) return;
            FullscreenChanged?.Invoke(this, isFull);
        });
    }

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        var kind = args.ProcessFailedKind;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed) return;
            var savedRoute = _currentRoute;
            if (kind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
                or CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                DisposePlayer();
                _currentRoute = savedRoute;
                _isDisposed = false; // Allow Retry() to rebuild controller cleanly
            }
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorText.Text = "The Twitch player process stopped unexpectedly.";
            ErrorPanel.Visibility = Visibility.Visible;
            _compositionHost?.SetOccluded(true);
            ProcessFailedOccurred?.Invoke(this, EventArgs.Empty);
        });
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
        if (!_isDisposed)
        {
            _compositionHost?.RequestSync();
        }
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_currentRoute != null)
            {
                _preferLocalFallback = false;
                string configuredUrl = GetConfiguredHostedBaseUrl();
                s_hostedUnavailableUntilUtc.TryRemove(configuredUrl, out _);
                AppServices.TwitchLocalStore?.SetEmbedUnavailableUntil(configuredUrl, null);
                await LoadRouteAsync(_currentRoute, _lastIsDark);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
    }
}
