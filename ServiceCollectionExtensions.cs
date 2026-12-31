using System;
using System.Net;
using System.Net.Http;
using Lumiere.Application.Streaming.Host;
using Lumiere.Application.Streaming.Mesh;
using Lumiere.Application.Streaming.Ports;
using Lumiere.Application.Streaming.Viewer;
using Lumiere.Infrastructure.Streaming.PlaybackBridge;
using Lumiere.Infrastructure.Streaming.Signaling;
using Lumiere.Infrastructure.Streaming.Storage;
using Lumiere.Infrastructure.Streaming.Transcoding;
using Lumiere.Infrastructure.Streaming.Transport;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Hardware;
using LumiereMediaPlayer.Services.Lumex;
using LumiereMediaPlayer.Services.Networking;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.Services.Shell;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.ViewModels.Lumex;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LumiereMediaPlayer;

/// <summary>
/// Configures the application's dependency injection container.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLumiereServices(this IServiceCollection services)
    {
        // ── Logging ──────────────────────────────────────────────────
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
            builder.AddDebug();
            builder.AddProvider(new RollingFileLoggerProvider(minLevel: LogLevel.Information));
        });

        // ── Resilient HTTP Clients (IHttpClientFactory) ──────────────
        RegisterResilientClient(services, "LumiereEspn", TimeSpan.FromSeconds(10), client =>
        {
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.Accept.TryParseAdd("application/json");
        });
        RegisterResilientClient(services, "LumiereLocation", TimeSpan.FromSeconds(5), client =>
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "LumiereMediaPlayer/1.0");
        });
        RegisterResilientClient(services, "LumiereMusicStreaming", TimeSpan.FromSeconds(14));
        RegisterResilientClient(services, "LumiereMusicEnrichment", TimeSpan.FromSeconds(14));
        RegisterResilientClient(services, "LumiereSignaling", TimeSpan.FromSeconds(25));
        RegisterResilientClient(services, "LumiereTwitchAuth", TimeSpan.FromSeconds(15));
        RegisterResilientClient(services, "LumiereTwitchApi", TimeSpan.FromSeconds(15));
        RegisterResilientClient(services, "LumiereYouTubeAuth", TimeSpan.FromSeconds(15));
        RegisterResilientClient(services, "LumiereYouTubeApi", TimeSpan.FromSeconds(15));
        RegisterResilientClient(services, "LumiereLumenArtwork", TimeSpan.FromSeconds(8));
        RegisterResilientClient(services, "LumiereDeepLink", TimeSpan.FromSeconds(6));
        services.AddSingleton<MemoryDiagnosticsService>();
        services.AddSingleton<DiagnosticsBundleService>(sp => new DiagnosticsBundleService(
            sp.GetService<ISettingsService>(),
            logDirectory: null,
            memoryDiagnostics: sp.GetService<MemoryDiagnosticsService>()));

        // ── Core Services (Singletons) ──────────────────────────────
        services.AddSingleton<ConfigService>();
        services.AddSingleton<IConfigService>(sp => sp.GetRequiredService<ConfigService>());

        services.AddSingleton<SettingsService>();
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());

        services.AddSingleton<IPlaybackHistoryStore>(_ => new Services.Storage.JsonPlaybackHistoryStore(HistoryService.GetHistoryFilePath()));
        services.AddSingleton<IMediaCatalogStore>(_ => new Services.Storage.JsonMediaCatalogStore(MediaLibraryService.GetDefaultLibraryCachePath()));
        services.AddSingleton<HistoryService>(sp => new HistoryService(sp.GetRequiredService<IPlaybackHistoryStore>()));
        services.AddSingleton<IHistoryService>(sp => sp.GetRequiredService<HistoryService>());

        services.AddSingleton<PlaybackSession>(sp =>
            new PlaybackSession(Array.Empty<Models.MediaItem>()));
        services.AddSingleton<IPlaybackSession>(sp => sp.GetRequiredService<PlaybackSession>());

        services.AddSingleton<HdrPipelineService>();
        services.AddSingleton<IHdrPipelineService>(sp => sp.GetRequiredService<HdrPipelineService>());

        services.AddSingleton<AdvancedColorDisplayManager>();
        services.AddSingleton<IDisplayManager>(sp => sp.GetRequiredService<AdvancedColorDisplayManager>());

        services.AddSingleton<WatchmodeService>();
        services.AddSingleton<IWatchmodeService>(sp => sp.GetRequiredService<WatchmodeService>());

        services.AddSingleton<MusicStreamingService>();
        services.AddSingleton<IMusicStreamingService>(sp => sp.GetRequiredService<MusicStreamingService>());

        services.AddSingleton<MusicEnrichmentService>();
        services.AddSingleton<IMusicEnrichmentService>(sp => sp.GetRequiredService<MusicEnrichmentService>());

        services.AddSingleton<MusicKeyedProvidersService>();
        services.AddSingleton<IMusicKeyedProvidersService>(sp => sp.GetRequiredService<MusicKeyedProvidersService>());

        services.AddSingleton<MusicApiService>();
        services.AddSingleton<IMusicApiService>(sp => sp.GetRequiredService<MusicApiService>());

        services.AddSingleton<TmdbService>();
        services.AddSingleton<ITmdbService>(sp => sp.GetRequiredService<TmdbService>());

        services.AddSingleton<StreamingLibraryService>();
        services.AddSingleton<IStreamingLibraryService>(sp => sp.GetRequiredService<StreamingLibraryService>());

        services.AddSingleton<TwitchAuthService>();
        services.AddSingleton<ITwitchAuthService>(sp => sp.GetRequiredService<TwitchAuthService>());

        services.AddSingleton<TwitchService>();
        services.AddSingleton<ITwitchService>(sp => sp.GetRequiredService<TwitchService>());

        services.AddSingleton<TwitchThirdPartyEmoteService>();

        services.AddSingleton<TwitchChatService>();
        services.AddSingleton<ITwitchChatService>(sp => sp.GetRequiredService<TwitchChatService>());

        services.AddSingleton<TwitchLocalStore>();
        services.AddSingleton<ITwitchLocalStore>(sp => sp.GetRequiredService<TwitchLocalStore>());

        services.AddSingleton<TwitchLiveMonitorService>();
        services.AddSingleton<ITwitchNotificationService>(sp => sp.GetRequiredService<TwitchLiveMonitorService>());

        services.AddSingleton<YouTubeLocalStore>();
        services.AddSingleton<IYouTubeLocalStore>(sp => sp.GetRequiredService<YouTubeLocalStore>());

        services.AddSingleton<YouTubeQuotaTracker>();
        services.AddSingleton<IYouTubeQuotaTracker>(sp => sp.GetRequiredService<YouTubeQuotaTracker>());

        services.AddSingleton<YouTubeAuthService>(sp => new YouTubeAuthService(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ISettingsService>(),
            quotaTracker: sp.GetRequiredService<IYouTubeQuotaTracker>()));
        services.AddSingleton<IYouTubeAuthService>(sp => sp.GetRequiredService<YouTubeAuthService>());

        services.AddSingleton<YouTubeService>();
        services.AddSingleton<IYouTubeService>(sp => sp.GetRequiredService<YouTubeService>());

        services.AddSingleton<YouTubeLiveChatService>();
        services.AddSingleton<IYouTubeLiveChatService>(sp => sp.GetRequiredService<YouTubeLiveChatService>());

        services.AddSingleton<WatchmodeSyncService>();
        services.AddSingleton<IWatchmodeSyncService>(sp => sp.GetRequiredService<WatchmodeSyncService>());

        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());

        services.AddSingleton<QueueManager>();
        services.AddSingleton<IQueueManager>(sp => sp.GetRequiredService<QueueManager>());

        services.AddSingleton<AudioDspManager>();
        services.AddSingleton<IAudioDspManager>(sp => sp.GetRequiredService<AudioDspManager>());

        services.AddSingleton<FullscreenManager>();
        services.AddSingleton<IFullscreenManager>(sp => sp.GetRequiredService<FullscreenManager>());

        services.AddSingleton<AppleTvLifecycleService>();
        services.AddSingleton<IAppleTvLifecycleService>(sp => sp.GetRequiredService<AppleTvLifecycleService>());

        services.AddSingleton<DialogService>();
        services.AddSingleton<IDialogService>(sp => sp.GetRequiredService<DialogService>());

        services.AddSingleton<FilePickerService>();
        services.AddSingleton<IFilePickerService>(sp => sp.GetRequiredService<FilePickerService>());

        services.AddSingleton<UiDispatcherQueue>();
        services.AddSingleton<IUiDispatcherQueue>(sp => sp.GetRequiredService<UiDispatcherQueue>());

        services.AddSingleton<NativeDisplayHAL>();
        services.AddSingleton<INativeDisplayHAL>(sp => sp.GetRequiredService<NativeDisplayHAL>());

        services.AddSingleton<SearchSuggestionController>();
        services.AddSingleton<ISearchSuggestionController>(sp => sp.GetRequiredService<SearchSuggestionController>());

        services.AddSingleton<VideoSurfaceController>();
        services.AddSingleton<IVideoSurfaceController>(sp => sp.GetRequiredService<VideoSurfaceController>());

        services.AddSingleton<MainWindowShellAdapter>();
        services.AddSingleton<IShellChromeService>(sp => sp.GetRequiredService<MainWindowShellAdapter>());
        services.AddSingleton<IShellNotificationService>(sp => sp.GetRequiredService<MainWindowShellAdapter>());
        services.AddSingleton<IPreviewOverlayController>(sp => sp.GetRequiredService<MainWindowShellAdapter>());

        services.AddSingleton<MediaSettingsBridge>();
        services.AddSingleton<IAudioEffectsController>(sp => sp.GetRequiredService<MediaSettingsBridge>());
        services.AddSingleton<IVideoSettingsBridge>(sp => sp.GetRequiredService<MediaSettingsBridge>());

        // ── Lumex Any-to-Any P2P Mesh & Streaming ────────────────────
        services.AddSingleton<CanonicalShareGuard>();
        services.AddSingleton<ICanonicalShareResolver>(sp => sp.GetRequiredService<CanonicalShareGuard>());
        services.AddSingleton<IChunkFileReader, RandomAccess64FileReader>();
        services.AddSingleton<ITrustedPeerStore, DpapiTrustedPeerStore>();
        services.AddSingleton<IBandwidthLimiter, TokenBucketRateLimiter>();
        services.AddSingleton<IHostPowerGuard, Win32PowerRequestGuard>();
        services.AddSingleton<IHardwareTranscoder, MediaFoundationHardwareTranscoder>();
        services.AddSingleton<IAdaptiveSegmentCache>(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>().Current;
            long capBytes = settings.LumexAdaptiveCacheMaxGb <= 0
                ? 0L
                : (long)settings.LumexAdaptiveCacheMaxGb * 1024L * 1024L * 1024L;
            return new LocalAdaptiveSegmentCache(
                sp.GetRequiredService<IHardwareTranscoder>(),
                settings.LumexAdaptiveCachePath,
                capBytes);
        });
        services.AddSingleton<ILocalHttpStreamBridge, LoopbackRangeHttpServer>();
        services.AddSingleton<IPeerTransport, CompositePeerTransport>();
        services.AddSingleton<ISignalingChannel>(sp =>
        {
            var cfg = sp.GetRequiredService<IConfigService>().Config;
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new LumiereProxySignalingClient(
                factory.CreateClient("LumiereSignaling"),
                cfg.ProxyBaseUrl,
                cfg.ProxyAppToken);
        });
        services.AddSingleton<LumexLocalShareProvider>();
        services.AddSingleton<ILocalShareCatalogProvider>(sp => sp.GetRequiredService<LumexLocalShareProvider>());
        services.AddSingleton<IMediaPosterProvider>(sp => sp.GetRequiredService<LumexLocalShareProvider>());
        services.AddSingleton<IEmbeddedSubtitleExtractor>(_ => new MatroskaSubtitleExtractor());
        services.AddSingleton<HostShareManager>();
        services.AddSingleton<ViewerStreamCoordinator>();
        services.AddSingleton<LumexMeshCoordinator>();
        services.AddSingleton<PeerPlaybackAdapter>();
        services.AddSingleton<IPeerPlaybackAdapter>(sp => sp.GetRequiredService<PeerPlaybackAdapter>());
        services.AddSingleton<LumexViewModel>();
        services.AddSingleton<LumexTelemetryOverlayViewModel>();

        // ── ViewModels (Singletons matching AppServices Lazy singletons) ───
        services.AddSingleton<PlaybackViewModel>();
        services.AddSingleton<AudioSettingsViewModel>();
        services.AddSingleton<VideoHdrSettingsViewModel>();
        services.AddSingleton<StreamingSettingsViewModel>();
        services.AddSingleton<AppearanceSettingsViewModel>();
        services.AddSingleton<GeneralSettingsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<HomeViewModel>();
        services.AddSingleton<MusicLibraryViewModel>();
        services.AddSingleton<NowPlayingViewModel>();
        services.AddSingleton<PlaylistsViewModel>();
        services.AddSingleton<VideoViewModel>();
        services.AddSingleton<QueueViewModel>();
        services.AddSingleton<StreamingMoviesViewModel>();
        services.AddSingleton<StreamingTvShowsViewModel>();
        services.AddSingleton<StreamingMusicViewModel>();
        services.AddSingleton<StreamingSportsViewModel>();
        services.AddSingleton<TwitchViewModel>();
        services.AddSingleton<YouTubeViewModel>();
        // Transient per StreamingDetailsPage so chained Filmography/Similar navigations never share or cancel each other's load state.
        services.AddTransient<StreamingDetailsViewModel>();
        services.AddTransient<StreamingMusicDetailsViewModel>();

        return services;
    }

    private static void RegisterResilientClient(
        IServiceCollection services,
        string name,
        TimeSpan timeout,
        Action<HttpClient>? configureClient = null)
    {
        services.AddHttpClient(name, client =>
        {
            client.Timeout = timeout;
            configureClient?.Invoke(client);
        })
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        })
        .AddHttpMessageHandler(sp => new ResilientHttpHandler(
            logger: sp.GetService<ILogger<ResilientHttpHandler>>()));
    }
}
