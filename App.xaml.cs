using System;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace LumiereMediaPlayer;

public partial class App : Application
{
    /// <summary>Gets the application-wide DI service provider.</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    public static FrameworkElement MainWindowContent { get; private set; } = null!;
    public static MainWindow? MainWindowInstance { get; internal set; }
    public static Microsoft.UI.Dispatching.DispatcherQueue? MainDispatcher { get; private set; }
    internal static int MainUiThreadId { get; private set; }

    internal static bool IsOnMainUiThread =>
        MainUiThreadId == 0 || Environment.CurrentManagedThreadId == MainUiThreadId;

    internal static void DispatchToMainUiThread(Action action)
    {
        if (action == null) return;
        var dispatcher = MainDispatcher;
        if (dispatcher != null && !IsOnMainUiThread)
        {
            dispatcher.TryEnqueue(() => action());
            return;
        }
        action();
    }

    private Window? _window;
    private ILogger<App>? _logger;

    public App()
    {
        StartupProfiler.Mark("App.ctor.Start");
        InitializeComponent();
        StartupProfiler.Mark("App.InitComp");

        // ── Build the DI container ──────────────────────────────────
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLumiereServices();
        Services = serviceCollection.BuildServiceProvider();
        StartupProfiler.Mark("App.DI");

        _logger = Services.GetService<ILogger<App>>();

        // First-chance diagnostic logger for COM and native argument exceptions
        int firstChanceComCount = 0;
        int firstChanceArgCount = 0;
        var seenFirstChanceArgSignatures = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
        {
            if (e.Exception is ArgumentException argEx && argEx.HResult == unchecked((int)0x80070057))
            {
                var threadStack = new System.Diagnostics.StackTrace(true);
                string sig = $"{argEx.Message}|{argEx.TargetSite}|{threadStack.GetFrame(1)?.GetMethod()?.Name}|{threadStack.GetFrame(2)?.GetMethod()?.Name}|{threadStack.GetFrame(3)?.GetMethod()?.Name}";
                bool isNewSignature;
                lock (seenFirstChanceArgSignatures)
                {
                    isNewSignature = seenFirstChanceArgSignatures.Add(sig);
                }

                int count = System.Threading.Interlocked.Increment(ref firstChanceArgCount);
                if ((isNewSignature && seenFirstChanceArgSignatures.Count <= 20) || count <= 10)
                {
                    var details = $"[FIRST-CHANCE ArgumentException #{count}] HResult: 0x{argEx.HResult:X8}, Message: {argEx.Message}\nSource: {argEx.Source}\nTargetSite: {argEx.TargetSite}\nThreadStack:\n{threadStack}\n";
                    System.Diagnostics.Debug.WriteLine(details);
                    LogCrash("FirstChance_ArgumentException", argEx.Message, details);
                }
                return;
            }

            if (e.Exception is System.Runtime.InteropServices.COMException comEx)
            {
                int hr = comEx.HResult;
                // Suppress expected internal COM queries (0x80004002 E_NOINTERFACE) and XAML resource mutation busy/fail (0x800F0902)
                if (hr == unchecked((int)0x80004002) || hr == unchecked((int)0x800F0902))
                {
                    return;
                }

                int count = System.Threading.Interlocked.Increment(ref firstChanceComCount);
                if (count <= 30)
                {
                    var threadStack = new System.Diagnostics.StackTrace(false);
                    var details = $"[FIRST-CHANCE COMException #{count}] HResult: 0x{comEx.HResult:X8}, Message: {comEx.Message}\nSource: {comEx.Source}\nTargetSite: {comEx.TargetSite}\nThreadStack:\n{threadStack}\n";
                    System.Diagnostics.Debug.WriteLine(details);
                    var logText = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {details}\n";
                    var dir = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "LumiereMediaPlayer");
                    RollingFileLogger.Enqueue(dir, "com_exceptions.log", "com_exceptions.log.old", logText, MaxLogRolloverBytes);
                }
            }
        };

        // ── Unhandled exception handlers ────────────────────────────
        this.UnhandledException += (s, e) =>
        {
            var ex = e.Exception;
            var callerStack = new System.Diagnostics.StackTrace(true);
            var details = ex != null
                ? $"Type: {ex.GetType().FullName}\nHResult: 0x{ex.HResult:X8}\nMessage: {ex.Message}\nStackTrace:\n{ex.StackTrace}\nInnerException: {ex.InnerException}\nCallerStack:\n{callerStack}"
                : $"No Exception Object\nCallerStack:\n{callerStack}";

            _logger?.LogCritical(ex, "Unhandled UI exception: {Message}", e.Message);
            LumiereMediaPlayer.Services.Diagnostics.LumiereDiagnosticsLogger.Log($"[App.UnhandledException] {e.Message} | {details}");
            LogCrash("UI", e.Message, details);

            // Guard against masking catastrophic failures (unrecoverable layout cycle, heap corruption, access violation, OOM)
            // that cause permanent black-screen "zombie" states where the window stops drawing and hangs.
            bool isCatastrophic = ex is OutOfMemoryException
                || ex is AccessViolationException
                || ex is LayoutCycleException
                || (ex != null && (ex.HResult == unchecked((int)0x80004005) || ex.HResult == unchecked((int)0x88980800))
                    && ex.Message?.Contains("layout cycle", StringComparison.OrdinalIgnoreCase) == true)
                || (ex != null && ((uint)ex.HResult == 0xC0000374 || ex.Message?.Contains("heap corruption", StringComparison.OrdinalIgnoreCase) == true));

            if (isCatastrophic)
            {
                e.Handled = false;
                TerminateProcessCleanly();
                return;
            }

            // For transient recoverable COMExceptions (RPC disconnected, E_UNEXPECTED, E_FAIL) or UI exceptions,
            // allow the WinUI compositor to recover gracefully on subsequent dispatch frames.
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            var details = ex != null
                ? $"Type: {ex.GetType().FullName}\nHResult: 0x{ex.HResult:X8}\nMessage: {ex.Message}\nStackTrace:\n{ex.StackTrace}\nInnerException: {ex.InnerException}"
                : (e.ExceptionObject?.ToString() ?? "No Exception Object");

            _logger?.LogCritical("Unhandled AppDomain exception: {Exception}", details);
            LogCrash("AppDomain", "Unhandled Domain Exception", details);
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            e.SetObserved();
            var ex = e.Exception;
            var callerStack = new System.Diagnostics.StackTrace(true);
            var details = ex != null
                ? $"Type: {ex.GetType().FullName}\nHResult: 0x{ex.HResult:X8}\nMessage: {ex.Message}\nStackTrace:\n{ex.StackTrace}\nInnerException: {ex.InnerException}\nCallerStack:\n{callerStack}"
                : $"No Exception Object\nCallerStack:\n{callerStack}";

            _logger?.LogWarning(ex, "Unobserved task exception");
            LogCrash("Task", "Unobserved Task Exception", details);
        };
    }

    private const long MaxLogRolloverBytes = 2 * 1024 * 1024;
    private static readonly object _startupCtsLock = new();
    private static System.Threading.CancellationTokenSource? _startupCts = new();

    public static void CancelBackgroundTasks()
    {
        try
        {
            (Services?.GetService(typeof(Services.Streaming.ITwitchNotificationService)) as Services.Streaming.ITwitchNotificationService)?.Stop();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

        System.Threading.CancellationTokenSource? ctsToDispose;
        lock (_startupCtsLock)
        {
            ctsToDispose = _startupCts;
            _startupCts = null;
        }

        try
        {
            ctsToDispose?.Cancel();
            ctsToDispose?.Dispose();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ClearWindowReferences()
    {
        CancelBackgroundTasks();
        (Services?.GetService(typeof(LumiereMediaPlayer.Services.Shell.MainWindowShellAdapter)) as LumiereMediaPlayer.Services.Shell.MainWindowShellAdapter)?.Detach();
        MainWindowInstance = null;
        MainWindowContent = null!;
    }

    private static int _terminateProcessOnce;

    /// <summary>
    /// Gracefully stops native WebRTC/Lumex networking, flushes logs, and exits cleanly
    /// without re-entrantly tearing down WinUI CoreMessagingXP dispatchers.
    /// </summary>
    public static void TerminateProcessCleanly()
    {
        if (Interlocked.Exchange(ref _terminateProcessOnce, 1) != 0)
        {
            return;
        }

        LumiereMediaPlayer.Services.Diagnostics.LumiereDiagnosticsLogger.Log("[App.TerminateProcessCleanly] Initiating deferred graceful shutdown.");

        Task.Run(async () =>
        {
            try
            {
                if (Services != null)
                {
                    await AppServices.MemoryDiagnostics.ShutdownAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try
            {
                if (Services != null)
                {
                    await AppServices.LumexMesh.ShutdownAsync(TimeSpan.FromMilliseconds(350)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try
            {
                Lumiere.Infrastructure.Streaming.Transport.LibDataChannelPeerTransport.ShutdownNativeRuntime();
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try
            {
                await Task.Delay(150).ConfigureAwait(false);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try
            {
                await RollingFileLogger.FlushAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            try
            {
                Environment.Exit(0);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    public static void LogCrash(string category, string? message, string details)
    {
        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        var logEntry = $"[{timestamp}] [{category}] {message}\n{details}\n\n";
        System.Diagnostics.Debug.WriteLine(logEntry);

        try
        {
            string[] candidateDirs = [
                System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "LumiereMediaPlayer"),
                System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "LumiereMediaPlayer")
            ];

            foreach (var dir in candidateDirs)
            {
                RollingFileLogger.Enqueue(dir, "crash.txt", "crash.bak.txt", logEntry, MaxLogRolloverBytes);
            }

            if (string.Equals(category, "UI", StringComparison.Ordinal))
            {
                RollingFileLogger.FlushAsync(TimeSpan.FromMilliseconds(150)).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            StartupProfiler.Mark("OnLaunched.Start");
            MainDispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            MainUiThreadId = Environment.CurrentManagedThreadId;
            if (MainDispatcher != null && AppServices.Dispatcher is LumiereMediaPlayer.Services.UiDispatcherQueue uiDispatcher)
            {
                uiDispatcher.Initialize(MainDispatcher);
            }

            // Kick off history load immediately in parallel so it's ready when HomePage renders
            var historyLoadTask = AppServices.History.LoadHistoryAsync();
            StartupProfiler.Mark("OnLaunched.History");

            StartupProfiler.Mark("OnLaunched.PreMainWin");
            var mainWindow = new MainWindow();
            StartupProfiler.Mark("MainWin.Total");
            _window = mainWindow;
            MainWindowInstance = mainWindow;
            MainWindowContent = (FrameworkElement)_window.Content;

            // Activate window immediately so UI renders without synchronous delays on the critical path
            _window.Activate();
            StartupProfiler.Mark("Window.Activate");

            void OnFirstCompositionRender(object? _, object __)
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnFirstCompositionRender;
                StartupProfiler.MarkFirstFrameAndFlushAsync();
                try
                {
                    var memDiag = AppServices.MemoryDiagnostics;
                    memDiag.RegisterProvider("ImageBindHelper", ImageBindHelper.GetMemoryStats);
                    memDiag.RegisterProvider("ColorHelperCache", () =>
                        new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("ColorHelperCache", ColorHelper.CacheCount * 160L, ColorHelper.CacheCount));
                    memDiag.RegisterProvider("MediaTrackFormatCache", () =>
                    {
                        var (count, est) = MediaTrackFormatHelper.GetCacheStats();
                        return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("MediaTrackFormatCache", est, count);
                    });
                    memDiag.RegisterProvider("TwitchChatCache", () =>
                    {
                        var (img, brush) = LumiereMediaPlayer.Controls.TwitchChatPanel.TryGetSharedCacheStats();
                        return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("TwitchChatCache", (img * 64L * 1024L) + (brush * 160L), img + brush, $"img={img},brush={brush}");
                    });
                    memDiag.RegisterProvider("YouTubeImageCache", () =>
                    {
                        if (!TwitchDecodedImageConverter.IsYouTubeInitialized)
                        {
                            return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("YouTubeImageCache", 0, 0);
                        }
                        var yt = TwitchDecodedImageConverter.SharedYouTube;
                        return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("YouTubeImageCache", yt.EstimatedBytes, yt.CacheCount);
                    });
                    memDiag.RegisterProvider("TwitchImageCache", () =>
                    {
                        if (!TwitchDecodedImageConverter.IsTwitchInitialized)
                        {
                            return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("TwitchImageCache", 0, 0);
                        }
                        var tw = TwitchDecodedImageConverter.SharedTwitch;
                        return new LumiereMediaPlayer.Services.Diagnostics.MemorySubsystemStats("TwitchImageCache", tw.EstimatedBytes, tw.CacheCount);
                    });
                    memDiag.Start();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
            }
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnFirstCompositionRender;

            // Apply accessibility settings lazily after first window activation to avoid blocking first frame
            MainDispatcher?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { AccessibilityHelper.Apply(AppServices.Settings.Current); } catch (Exception ex) { _logger?.LogWarning(ex, "Failed to apply accessibility settings"); }
            });

            System.Threading.CancellationToken token;
            lock (_startupCtsLock)
            {
                token = _startupCts?.Token ?? System.Threading.CancellationToken.None;
            }

            // Background initialization after window is visible on screen
            _ = Task.Run(async () =>
            {
                try
                {
                    if (token.IsCancellationRequested) return;

                    // Load encrypted vault credentials asynchronously off launch critical path
                    AppServices.Settings.EnsureSecretsLoaded();

                    // Fast local disk operations
                    await historyLoadTask;
                    if (token.IsCancellationRequested) return;

                    await LumiereMediaPlayer.Services.MediaLibraryService.LoadLibraryAsync();
                    if (token.IsCancellationRequested) return;

                    MainDispatcher?.TryEnqueue(() =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            _ = (AppServices.PlaybackViewModel?.Session as LumiereMediaPlayer.Services.PlaybackSession)?.RestoreStartupPlaybackAsync();
                        }
                    });

                    // Option A memory policy: defer LumexMesh / libdatachannel native WebRTC startup
                    // until the user opens Lumex or initiates a peer share/stream.

                    // Only initialize Twitch live polling when notifications are explicitly enabled.
                    try
                    {
                        if (AppServices.Settings.Current.TwitchGoLiveNotificationsEnabled)
                        {
                            var twitchNotif = AppServices.TwitchNotifications;
                            twitchNotif.ChannelActivationRequested -= OnTwitchToastActivation;
                            twitchNotif.ChannelActivationRequested += OnTwitchToastActivation;
                            twitchNotif.Start();
                        }
                        AppServices.Settings.SettingsChanged += (_, _) =>
                        {
                            try
                            {
                                bool enabled = AppServices.Settings.Current.TwitchGoLiveNotificationsEnabled;
                                if (enabled)
                                {
                                    var tn = AppServices.TwitchNotifications;
                                    tn.ChannelActivationRequested -= OnTwitchToastActivation;
                                    tn.ChannelActivationRequested += OnTwitchToastActivation;
                                    tn.Start();
                                }
                                else if (AppServices.IsTwitchNotificationsCreated)
                                {
                                    AppServices.TwitchNotifications.Stop();
                                }
                            }
                            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx, isExpected: true); }
                        };
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }

                    AudioPipelineHelper.CleanupTempTranscodedFiles();

                    // Ensure Windows DXGI UserGpuPreferences matches saved GPU preference (including MSIX AUMID)
                    try
                    {
                        var prefGpu = AppServices.Settings.Current.PreferredGpu;
                        if (prefGpu != LumiereMediaPlayer.Models.GpuPreference.Auto ||
                            HardwareDetectionService.GetCurrentWindowsGpuPreference() != LumiereMediaPlayer.Models.GpuPreference.Auto)
                        {
                            HardwareDetectionService.ApplyGpuPreferenceToWindows(prefGpu);
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                    // Non-critical network sync deferred slightly to prevent network/socket contention
                    await Task.Delay(1500);
                    if (token.IsCancellationRequested) return;

                    await AppServices.WatchmodeSync.SyncLibraryAsync();
                    if (token.IsCancellationRequested) return;

                    if (AppServices.Settings.Current.AutomaticLibraryScan)
                    {
                        await Task.Delay(2500);
                        if (token.IsCancellationRequested) return;

                        await LumiereMediaPlayer.Services.MediaLibraryService.ScanAllLibraryFoldersAsync(token);
                    }

                    // User-controlled background update check: startup check (with 12h cooldown + metered-network skip) + 12h periodic check
                    await TryRunBackgroundUpdateCheckAsync(mainWindow, token);
                    _ = RunPeriodicUpdateChecksAsync(mainWindow, token);
                }
                catch (OperationCanceledException)
                {
                    // Clean cancellation on app exit
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Background initialization failed");
                }
            }, token);
        }
        catch (Exception ex)
        {
            _logger?.LogCritical(ex, "OnLaunched failed");
            LogCrash("OnLaunched", ex.Message, ex.ToString());
            // Do not call Activate() on a corrupt/failed window instance
        }
    }

    private static void OnTwitchToastActivation(object? sender, string channelLogin)
    {
        if (string.IsNullOrWhiteSpace(channelLogin)) return;
        DispatchToMainUiThread(() =>
        {
            try
            {
                var mw = MainWindowInstance;
                if (mw != null)
                {
                    mw.Activate();
                    mw.NavigateToTwitch($"https://www.twitch.tv/{Uri.EscapeDataString(channelLogin.Trim())}");
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex, isExpected: true); }
        });
    }

    private string? _lastToastNotifiedUpdateVersion;

    private async Task TryRunBackgroundUpdateCheckAsync(MainWindow mainWindow, CancellationToken token)
    {
        if (!AppServices.Settings.Current.AutoCheckForUpdates ||
            UpdateService.IsDevelopmentDevice ||
            UpdateService.IsMeteredConnection() ||
            !UpdateService.ShouldRunScheduledAutoCheck())
        {
            return;
        }

        await Task.Delay(4000, token);
        if (token.IsCancellationRequested) return;

        var updateInfo = await UpdateService.CheckForUpdatesAsync(AppServices.Settings.Current.UpdateChannel, token);
        if (updateInfo.CheckSucceeded)
        {
            UpdateService.RecordAutoCheckUtc();
        }

        if (updateInfo.IsUpdateAvailable && !updateInfo.IsDevelopmentDevice)
        {
            MainDispatcher?.TryEnqueue(() =>
            {
                mainWindow.ShowUpdateNotification(updateInfo);
                if (!string.Equals(_lastToastNotifiedUpdateVersion, updateInfo.LatestVersion, StringComparison.OrdinalIgnoreCase))
                {
                    _lastToastNotifiedUpdateVersion = updateInfo.LatestVersion;
                    mainWindow.ShowBottomToast(
                        "Update available",
                        $"v{updateInfo.LatestVersion} is available to install",
                        "\uE896");
                }
            });
        }
    }

    private async Task RunPeriodicUpdateChecksAsync(MainWindow mainWindow, CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(12));
            while (await timer.WaitForNextTickAsync(token))
            {
                await TryRunBackgroundUpdateCheckAsync(mainWindow, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean exit on shutdown
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Periodic background update loop terminated unexpectedly");
        }
    }
}
