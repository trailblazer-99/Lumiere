using System;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Hardware;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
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
            builder.AddDebug();
        });

        // ── Core Services (Singletons) ──────────────────────────────
        services.AddSingleton<ConfigService>();
        services.AddSingleton<IConfigService>(sp => sp.GetRequiredService<ConfigService>());

        services.AddSingleton<SettingsService>();
        services.AddSingleton<ISettingsService>(sp => sp.GetRequiredService<SettingsService>());

        services.AddSingleton<HistoryService>();
        services.AddSingleton<IHistoryService>(sp => sp.GetRequiredService<HistoryService>());

        services.AddSingleton<PlaybackSession>(sp =>
            new PlaybackSession(MediaLibraryService.AudioTracks.Count > 0
                ? MediaLibraryService.AudioTracks
                : Array.Empty<Models.MediaItem>()));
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
        // Transient per StreamingDetailsPage so chained Filmography/Similar navigations never share or cancel each other's load state.
        services.AddTransient<StreamingDetailsViewModel>();
        services.AddTransient<StreamingMusicDetailsViewModel>();

        return services;
    }
}
