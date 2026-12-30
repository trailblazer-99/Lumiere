using System;
using Lumiere.Application.Streaming.Mesh;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Diagnostics;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Hardware;
using LumiereMediaPlayer.Services.Lumex;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer;

/// <summary>
/// Static service locator bridge — sources all instances from the DI container.
/// Existing code can continue using <c>AppServices.Xxx</c> without changes while
/// new code uses constructor injection. This class will be removed once all
/// consumers are migrated to DI.
/// </summary>
public static class AppServices
{
    // ── Critical-path services (singletons from DI) ─────────────────
    public static StreamingLibraryService StreamingLibrary
        => App.Services.GetRequiredService<StreamingLibraryService>();

    public static HistoryService History
        => App.Services.GetRequiredService<HistoryService>();

    public static HistoryService HistoryService
        => History;

    public static WatchmodeSyncService WatchmodeSync
        => App.Services.GetRequiredService<WatchmodeSyncService>();

    public static IWatchmodeService WatchmodeService
        => App.Services.GetRequiredService<IWatchmodeService>();

    public static IMusicStreamingService MusicStreamingService
        => App.Services.GetRequiredService<IMusicStreamingService>();

    public static IMusicEnrichmentService MusicEnrichmentService
        => App.Services.GetRequiredService<IMusicEnrichmentService>();

    public static IMusicKeyedProvidersService MusicKeyedProvidersService
        => App.Services.GetRequiredService<IMusicKeyedProvidersService>();

    public static IMusicApiService MusicApiService
        => App.Services.GetRequiredService<IMusicApiService>();

    public static ITmdbService TmdbService
        => App.Services.GetRequiredService<ITmdbService>();

    public static ITwitchAuthService TwitchAuth
        => App.Services.GetRequiredService<ITwitchAuthService>();

    public static ITwitchService TwitchService
        => App.Services.GetRequiredService<ITwitchService>();

    public static ITwitchChatService TwitchChat
        => App.Services.GetRequiredService<ITwitchChatService>();

    public static ITwitchLocalStore TwitchLocalStore
        => App.Services.GetRequiredService<ITwitchLocalStore>();

    private static bool s_twitchNotificationsCreated;
    public static bool IsTwitchNotificationsCreated => s_twitchNotificationsCreated;
    public static ITwitchNotificationService TwitchNotifications
    {
        get
        {
            s_twitchNotificationsCreated = true;
            return App.Services.GetRequiredService<ITwitchNotificationService>();
        }
    }

    public static IYouTubeAuthService YouTubeAuth
        => App.Services.GetRequiredService<IYouTubeAuthService>();

    public static IYouTubeService YouTubeService
        => App.Services.GetRequiredService<IYouTubeService>();

    public static IYouTubeLiveChatService YouTubeLiveChat
        => App.Services.GetRequiredService<IYouTubeLiveChatService>();

    public static IYouTubeLocalStore YouTubeLocalStore
        => App.Services.GetRequiredService<IYouTubeLocalStore>();

    public static MemoryDiagnosticsService MemoryDiagnostics
        => App.Services.GetRequiredService<MemoryDiagnosticsService>();

    public static SettingsService Settings
        => App.Services.GetRequiredService<SettingsService>();

    public static ConfigService Config
        => App.Services.GetRequiredService<ConfigService>();

    public static IConfigService ConfigService
        => App.Services.GetRequiredService<IConfigService>();

    /// <summary>Singleton HDR pipeline service. Call Initialize() after the main window is ready.</summary>
    public static HdrPipelineService HdrPipeline
        => App.Services.GetRequiredService<HdrPipelineService>();

    public static AdvancedColorDisplayManager DisplayManager
        => App.Services.GetRequiredService<AdvancedColorDisplayManager>();

    public static PlaybackSession Playback
        => App.Services.GetRequiredService<PlaybackSession>();

    public static IQueueManager QueueManager
        => App.Services.GetRequiredService<IQueueManager>();

    public static IAudioDspManager AudioDsp
        => App.Services.GetRequiredService<IAudioDspManager>();

    public static INavigationService Navigation
        => App.Services.GetRequiredService<INavigationService>();

    public static IFullscreenManager Fullscreen
        => App.Services.GetRequiredService<IFullscreenManager>();

    public static IAppleTvLifecycleService AppleTvLifecycle
        => App.Services.GetRequiredService<IAppleTvLifecycleService>();

    public static IDialogService Dialogs
        => App.Services.GetRequiredService<IDialogService>();

    public static IFilePickerService FilePickers
        => App.Services.GetRequiredService<IFilePickerService>();

    public static IUiDispatcherQueue Dispatcher
        => App.Services.GetRequiredService<IUiDispatcherQueue>();

    public static INativeDisplayHAL DisplayHAL
        => App.Services.GetRequiredService<INativeDisplayHAL>();

    public static ISearchSuggestionController SearchSuggestionController
        => App.Services.GetRequiredService<ISearchSuggestionController>();

    public static IVideoSurfaceController VideoSurfaceController
        => App.Services.GetRequiredService<IVideoSurfaceController>();

    public static PlaybackViewModel PlaybackViewModel
        => App.Services.GetRequiredService<PlaybackViewModel>();

    public static LumexMeshCoordinator LumexMesh
        => App.Services.GetRequiredService<LumexMeshCoordinator>();

    public static IPeerPlaybackAdapter LumexPlayback
        => App.Services.GetRequiredService<IPeerPlaybackAdapter>();

    public static LumexViewModel LumexViewModel
        => App.Services.GetRequiredService<LumexViewModel>();

    public static LumexTelemetryOverlayViewModel LumexTelemetryViewModel
        => App.Services.GetRequiredService<LumexTelemetryOverlayViewModel>();

    // ── Deferred ViewModels ─────────────────────────────────────────
    // These use Lazy<T> to preserve the original behavior where each
    // ViewModel is constructed once on first access.

    private static readonly Lazy<HomeViewModel> _homeViewModel = new(()
        => App.Services.GetRequiredService<HomeViewModel>());
    public static HomeViewModel HomeViewModel => _homeViewModel.Value;

    private static readonly Lazy<MusicLibraryViewModel> _musicLibraryViewModel = new(()
        => App.Services.GetRequiredService<MusicLibraryViewModel>());
    public static MusicLibraryViewModel MusicLibraryViewModel => _musicLibraryViewModel.Value;

    private static readonly Lazy<NowPlayingViewModel> _nowPlayingViewModel = new(()
        => App.Services.GetRequiredService<NowPlayingViewModel>());
    public static NowPlayingViewModel NowPlayingViewModel => _nowPlayingViewModel.Value;

    private static readonly Lazy<SettingsViewModel> _settingsViewModel = new(()
        => App.Services.GetRequiredService<SettingsViewModel>());
    public static SettingsViewModel SettingsViewModel => _settingsViewModel.Value;

    private static readonly Lazy<PlaylistsViewModel> _playlistsViewModel = new(()
        => App.Services.GetRequiredService<PlaylistsViewModel>());
    public static PlaylistsViewModel PlaylistsViewModel => _playlistsViewModel.Value;

    private static readonly Lazy<VideoViewModel> _videoViewModel = new(()
        => App.Services.GetRequiredService<VideoViewModel>());
    public static VideoViewModel VideoViewModel => _videoViewModel.Value;

    private static readonly Lazy<QueueViewModel> _queueViewModel = new(()
        => App.Services.GetRequiredService<QueueViewModel>());
    public static QueueViewModel QueueViewModel => _queueViewModel.Value;

    private static readonly Lazy<StreamingMoviesViewModel> _streamingMoviesViewModel = new(()
        => App.Services.GetRequiredService<StreamingMoviesViewModel>());
    public static StreamingMoviesViewModel StreamingMoviesViewModel => _streamingMoviesViewModel.Value;

    private static readonly Lazy<StreamingTvShowsViewModel> _streamingTvShowsViewModel = new(()
        => App.Services.GetRequiredService<StreamingTvShowsViewModel>());
    public static StreamingTvShowsViewModel StreamingTvShowsViewModel => _streamingTvShowsViewModel.Value;

    private static readonly Lazy<StreamingMusicViewModel> _streamingMusicViewModel = new(()
        => App.Services.GetRequiredService<StreamingMusicViewModel>());
    public static StreamingMusicViewModel StreamingMusicViewModel => _streamingMusicViewModel.Value;

    private static readonly Lazy<StreamingSportsViewModel> _streamingSportsViewModel = new(()
        => App.Services.GetRequiredService<StreamingSportsViewModel>());
    public static StreamingSportsViewModel StreamingSportsViewModel => _streamingSportsViewModel.Value;

    private static readonly Lazy<TwitchViewModel> _twitchViewModel = new(()
        => App.Services.GetRequiredService<TwitchViewModel>());
    public static TwitchViewModel TwitchViewModel => _twitchViewModel.Value;

    private static readonly Lazy<YouTubeViewModel> _youTubeViewModel = new(()
        => App.Services.GetRequiredService<YouTubeViewModel>());
    public static YouTubeViewModel YouTubeViewModel => _youTubeViewModel.Value;

    // Transient per page so StreamingDetailsPage -> StreamingDetailsPage navigations keep isolated load state.
    public static StreamingDetailsViewModel StreamingDetailsViewModel
        => App.Services is { } services
            ? services.GetRequiredService<StreamingDetailsViewModel>()
            : new StreamingDetailsViewModel();

    // Transient per page so chained Artist -> Album -> Track navigations isolate load state.
    public static StreamingMusicDetailsViewModel StreamingMusicDetailsViewModel
        => App.Services is { } services
            ? services.GetRequiredService<StreamingMusicDetailsViewModel>()
            : new StreamingMusicDetailsViewModel();
}
