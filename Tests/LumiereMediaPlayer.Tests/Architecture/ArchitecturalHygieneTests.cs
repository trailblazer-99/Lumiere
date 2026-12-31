using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Hardware;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;

namespace LumiereMediaPlayer.Tests.Architecture;

[TestClass]
public class ArchitecturalHygieneTests
{
    [TestMethod]
    public void DependencyInjection_CoreServices_ContractsMatch()
    {
        // Assert that ConfigService implements IConfigService
        Assert.IsTrue(typeof(IConfigService).IsAssignableFrom(typeof(ConfigService)),
            "ConfigService must implement IConfigService for DI container contract.");

        Assert.IsTrue(typeof(IDialogService).IsAssignableFrom(typeof(DialogService)),
            "DialogService must implement IDialogService for DI container contract.");

        Assert.IsTrue(typeof(IFilePickerService).IsAssignableFrom(typeof(FilePickerService)),
            "FilePickerService must implement IFilePickerService for DI container contract.");

        Assert.IsTrue(typeof(IUiDispatcherQueue).IsAssignableFrom(typeof(UiDispatcherQueue)),
            "UiDispatcherQueue must implement IUiDispatcherQueue for DI container contract.");

        Assert.IsTrue(typeof(INativeDisplayHAL).IsAssignableFrom(typeof(NativeDisplayHAL)),
            "NativeDisplayHAL must implement INativeDisplayHAL for DI container contract.");

        Assert.IsTrue(typeof(IWatchmodeService).IsAssignableFrom(typeof(WatchmodeService)),
            "WatchmodeService must implement IWatchmodeService for DI container contract.");

        Assert.IsTrue(typeof(IMusicStreamingService).IsAssignableFrom(typeof(MusicStreamingService)),
            "MusicStreamingService must implement IMusicStreamingService for DI container contract.");

        Assert.IsTrue(typeof(IMusicEnrichmentService).IsAssignableFrom(typeof(MusicEnrichmentService)),
            "MusicEnrichmentService must implement IMusicEnrichmentService for DI container contract.");

        Assert.IsTrue(typeof(IMusicApiService).IsAssignableFrom(typeof(MusicApiService)),
            "MusicApiService must implement IMusicApiService for DI container contract.");

        Assert.IsTrue(typeof(IMusicKeyedProvidersService).IsAssignableFrom(typeof(MusicKeyedProvidersService)),
            "MusicKeyedProvidersService must implement IMusicKeyedProvidersService for DI container contract.");

        Assert.IsTrue(typeof(ITmdbService).IsAssignableFrom(typeof(TmdbService)),
            "TmdbService must implement ITmdbService for DI container contract.");

        Assert.IsTrue(typeof(ISearchSuggestionController).IsAssignableFrom(typeof(SearchSuggestionController)),
            "SearchSuggestionController must implement ISearchSuggestionController for DI container contract.");

        Assert.IsTrue(typeof(IVideoSurfaceController).IsAssignableFrom(typeof(VideoSurfaceController)),
            "VideoSurfaceController must implement IVideoSurfaceController for DI container contract.");

        // Assert that AppServices exposes the registered instances without null
        var configProp = typeof(AppServices).GetProperty(nameof(AppServices.Config));
        Assert.IsNotNull(configProp, "AppServices must expose Config.");

        var dialogsProp = typeof(AppServices).GetProperty(nameof(AppServices.Dialogs));
        Assert.IsNotNull(dialogsProp, "AppServices must expose Dialogs.");

        var filePickersProp = typeof(AppServices).GetProperty(nameof(AppServices.FilePickers));
        Assert.IsNotNull(filePickersProp, "AppServices must expose FilePickers.");

        var dispatcherProp = typeof(AppServices).GetProperty(nameof(AppServices.Dispatcher));
        Assert.IsNotNull(dispatcherProp, "AppServices must expose Dispatcher.");

        var halProp = typeof(AppServices).GetProperty(nameof(AppServices.DisplayHAL));
        Assert.IsNotNull(halProp, "AppServices must expose DisplayHAL.");

        var watchmodeProp = typeof(AppServices).GetProperty(nameof(AppServices.WatchmodeService));
        Assert.IsNotNull(watchmodeProp, "AppServices must expose WatchmodeService.");

        var musicProp = typeof(AppServices).GetProperty(nameof(AppServices.MusicStreamingService));
        Assert.IsNotNull(musicProp, "AppServices must expose MusicStreamingService.");

        var musicEnrichProp = typeof(AppServices).GetProperty(nameof(AppServices.MusicEnrichmentService));
        Assert.IsNotNull(musicEnrichProp, "AppServices must expose MusicEnrichmentService.");

        var musicApiProp = typeof(AppServices).GetProperty(nameof(AppServices.MusicApiService));
        Assert.IsNotNull(musicApiProp, "AppServices must expose MusicApiService.");

        var keyedProvidersProp = typeof(AppServices).GetProperty(nameof(AppServices.MusicKeyedProvidersService));
        Assert.IsNotNull(keyedProvidersProp, "AppServices must expose MusicKeyedProvidersService.");

        var tmdbProp = typeof(AppServices).GetProperty(nameof(AppServices.TmdbService));
        Assert.IsNotNull(tmdbProp, "AppServices must expose TmdbService.");

        var searchProp = typeof(AppServices).GetProperty(nameof(AppServices.SearchSuggestionController));
        Assert.IsNotNull(searchProp, "AppServices must expose SearchSuggestionController.");

        var surfaceProp = typeof(AppServices).GetProperty(nameof(AppServices.VideoSurfaceController));
        Assert.IsNotNull(surfaceProp, "AppServices must expose VideoSurfaceController.");

        var streamingDetailsProp = typeof(AppServices).GetProperty(nameof(AppServices.StreamingDetailsViewModel));
        Assert.IsNotNull(streamingDetailsProp, "AppServices must expose StreamingDetailsViewModel.");

        var musicDetailsProp = typeof(AppServices).GetProperty(nameof(AppServices.StreamingMusicDetailsViewModel));
        Assert.IsNotNull(musicDetailsProp, "AppServices must expose StreamingMusicDetailsViewModel.");
    }

    [TestMethod]
    public void ViewModels_WithEventSubscriptions_MustImplementIDisposable()
    {
        var vmAssembly = typeof(HomeViewModel).Assembly;
        var vmTypes = vmAssembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Name.EndsWith("ViewModel"))
            .ToList();

        var disposableVms = vmTypes.Where(t => typeof(IDisposable).IsAssignableFrom(t)).Select(t => t.Name).ToHashSet();

        // ViewModels known to subscribe to external static/service events must implement IDisposable
        var vmsRequiringDisposal = new[]
        {
            nameof(HomeViewModel),
            nameof(StreamingMoviesViewModel),
            nameof(StreamingTvShowsViewModel),
            nameof(StreamingMusicViewModel),
            nameof(StreamingMusicDetailsViewModel),
            nameof(PlaybackViewModel),
            nameof(SettingsViewModel),
            nameof(VideoViewModel),
            nameof(QueueViewModel),
            nameof(MusicLibraryViewModel),
            nameof(PlaylistsViewModel),
            nameof(NowPlayingViewModel),
            nameof(StreamingSportsViewModel),
            nameof(LumiereMediaPlayer.ViewModels.Lumex.LumexViewModel),
            nameof(LumiereMediaPlayer.ViewModels.Lumex.LumexTelemetryOverlayViewModel)
        };

        foreach (var vmName in vmsRequiringDisposal)
        {
            Assert.IsTrue(disposableVms.Contains(vmName),
                $"ViewModel {vmName} subscribes to external/singleton events and MUST implement IDisposable to prevent memory leaks.");
        }

        var mainCs = File.ReadAllText(Path.Combine(GetProjectRoot(), "MainWindow.xaml.cs"));
        Assert.IsTrue(mainCs.Contains("PresentationModeStateMachine"),
            "MainWindow.xaml.cs must coordinate presentation transitions through PresentationModeStateMachine.");
    }

    [TestMethod]
    public void ZeroRogueAsyncVoid_InCoreBusinessLogic()
    {
        var appAssembly = typeof(NavigationService).Assembly;
        var nonUiTypes = appAssembly.GetTypes()
            .Where(t => t.IsClass &&
                        !t.IsDefined(typeof(CompilerGeneratedAttribute), false) &&
                        !t.Name.StartsWith("<>") &&
                        !t.Name.EndsWith("Page") &&
                        !t.Name.EndsWith("Window") &&
                        t.Namespace != null &&
                        !t.Namespace.Contains("Pages") &&
                        !t.Namespace.Contains("Controls"))
            .ToList();

        var rogueAsyncVoidMethods = nonUiTypes
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(m => m.ReturnType == typeof(void) &&
                        !m.IsDefined(typeof(CompilerGeneratedAttribute), false) &&
                        !m.Name.StartsWith("<") &&
                        m.GetCustomAttribute<AsyncStateMachineAttribute>() != null)
            .Select(m => $"{m.DeclaringType?.Name}.{m.Name}")
            .ToList();

        Assert.AreEqual(0, rogueAsyncVoidMethods.Count,
            $"Found rogue async void method(s) in non-UI classes (must return Task): {string.Join(", ", rogueAsyncVoidMethods)}");
    }

    [TestMethod]
    public void MediaItem_UnifiedIdentityContract_Preserved()
    {
        var item1 = new MediaItem { Title = "Song", Artist = "Artist", FilePath = @"C:\Music\song.mp3" };
        var item2 = new MediaItem { Title = "Song", Artist = "Artist", FilePath = @"C:\Music\song.mp3" };

        Assert.AreEqual(item1, item2, "MediaItems with identical IdentityKey must be equal.");
        Assert.AreEqual(item1.GetHashCode(), item2.GetHashCode(), "MediaItems with identical IdentityKey must produce identical hash codes.");
    }

    [TestMethod]
    public void VideoPage_VideoPlayerContainer_MustHaveTransparentBackground()
    {
        var root = GetProjectRoot();
        var videoPageXaml = Path.Combine(root, "Pages", "VideoPage.xaml");
        Assert.IsTrue(File.Exists(videoPageXaml), "Pages/VideoPage.xaml must exist.");

        var content = File.ReadAllText(videoPageXaml);
        var match = System.Text.RegularExpressions.Regex.Match(
            content,
            @"<(?<tag>Border|Grid)\s+[^>]*x:Name=""VideoPlayerContainer""[^>]*>",
            System.Text.RegularExpressions.RegexOptions.Singleline);

        Assert.IsTrue(match.Success, "VideoPlayerContainer must exist in Pages/VideoPage.xaml.");

        var elementDef = match.Value;
        Assert.IsTrue(elementDef.Contains("Background=\"Transparent\""),
            $"VideoPlayerContainer in VideoPage.xaml MUST have Background=\"Transparent\" to prevent occluding the underlying FloatingVideoContainer swapchain surface in windowed mode. Found: {elementDef}");
    }

    [TestMethod]
    public void VideoViewModel_PlaybackSubscription_MonitorsActiveAndCurrentTrack()
    {
        var root = GetProjectRoot();
        var videoVmCs = Path.Combine(root, "ViewModels", "VideoViewModel.cs");
        Assert.IsTrue(File.Exists(videoVmCs), "ViewModels/VideoViewModel.cs must exist.");

        var content = File.ReadAllText(videoVmCs);
        Assert.IsTrue(content.Contains("IsVideoPlayerActive"),
            "VideoViewModel must monitor IsVideoPlayerActive changes.");
        Assert.IsTrue(content.Contains("CurrentTrack"),
            "VideoViewModel must monitor CurrentTrack changes to ensure video UI updates when tracks change.");
    }

    [TestMethod]
    public void MainWindow_FloatingVideoContainer_LayeringAndResetGuards()
    {
        var root = GetProjectRoot();
        var mainWindowXaml = Path.Combine(root, "MainWindow.xaml");
        var mainWindowCs = Path.Combine(root, "MainWindow.xaml.cs");
        Assert.IsTrue(File.Exists(mainWindowXaml), "MainWindow.xaml must exist.");
        Assert.IsTrue(File.Exists(mainWindowCs), "MainWindow.xaml.cs must exist.");

        var xamlContent = File.ReadAllText(mainWindowXaml);
        Assert.IsTrue(xamlContent.Contains("x:Name=\"FullscreenVideoContainer\""),
            "MainWindow.xaml must define FullscreenVideoContainer.");

        var csContent = File.ReadAllText(mainWindowCs);
        Assert.IsTrue(csContent.Contains("FloatingVideoContainer"),
            "MainWindow.xaml.cs must instantiate and manage FloatingVideoContainer.");
        Assert.IsTrue(csContent.Contains("Canvas.SetZIndex(FloatingVideoContainer"),
            "MainWindow.xaml.cs must manage Canvas.ZIndex for FloatingVideoContainer.");
        Assert.IsTrue(csContent.Contains("visual.StopAnimation(\"Offset\")"),
            "MainWindow.xaml.cs must reset composition Offset animations to prevent lingering fullscreen transform offsets in windowed mode.");
        Assert.IsTrue(csContent.Contains("visual.StopAnimation(\"Scale\")"),
            "MainWindow.xaml.cs must reset composition Scale animations to prevent lingering fullscreen transform scales in windowed mode.");
    }

    [TestMethod]
    public void MainWindow_VideoPage_UpperLeftShiftGuard_EnsuresCoordinateFallbackAndLayoutSettlement()
    {
        var root = GetProjectRoot();
        var mainWindowCs = Path.Combine(root, "MainWindow.xaml.cs");
        var videoPageCs = Path.Combine(root, "Pages", "VideoPage.xaml.cs");
        Assert.IsTrue(File.Exists(mainWindowCs), "MainWindow.xaml.cs must exist.");
        Assert.IsTrue(File.Exists(videoPageCs), "Pages/VideoPage.xaml.cs must exist.");

        var mainContent = string.Concat(Directory.GetFiles(root, "MainWindow*.cs").Select(File.ReadAllText));
        Assert.IsTrue(mainContent.Contains("VisualDiagnosticsHelper.ValidateVideoHostIntegrity"),
            "MainWindow.xaml.cs must call VisualDiagnosticsHelper.ValidateVideoHostIntegrity to guarantee native VideoPlayerHost docking without margin tracking.");
        Assert.IsFalse(mainContent.Contains("FloatingVideoContainer.Margin = new Microsoft.UI.Xaml.Thickness(posX"),
            "MainWindow.xaml.cs must NOT float FloatingVideoContainer via manual margin tracking over VideoPage.");
        Assert.IsTrue(mainContent.Contains("SyncFloatingVideoPlayer(force: true)"),
            "MainWindow.xaml.cs must use force: true on layout changed events to bypass transient transition flags.");

        var videoPageContent = File.ReadAllText(videoPageCs);
        Assert.IsTrue(videoPageContent.Contains("OnVideoPlayerHostLayoutUpdated"),
            "Pages/VideoPage.xaml.cs must hook LayoutUpdated on VideoPlayerHost to notify when position settles after EntranceThemeTransition.");

        var videoPageXaml = Path.Combine(root, "Pages", "VideoPage.xaml");
        Assert.IsTrue(File.Exists(videoPageXaml), "Pages/VideoPage.xaml must exist.");
        var xamlContent = File.ReadAllText(videoPageXaml);
        Assert.IsFalse(xamlContent.Contains("<EntranceThemeTransition"),
            "Pages/VideoPage.xaml must not place EntranceThemeTransition on PageContent to prevent transient translation displacement on VideoPlayerHost.");
    }

    [TestMethod]
    public void VisualDiagnosticsHelper_ValidateAndClampDockCoordinates_DetectsAnomaliesAndAppliesFallback()
    {
        // Case 1: Uninitialized (0, 0) coordinates from unsettled visual tree
        var result1 = LumiereMediaPlayer.Helpers.VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(0, 0, 80, 150);
        Assert.AreEqual(80.0, result1.X, "Fallback X must be applied when X < 48.");
        Assert.AreEqual(150.0, result1.Y, "Fallback Y must be applied when Y < 48.");

        // Case 2: Negative coordinates from incomplete layout animation
        var result2 = LumiereMediaPlayer.Helpers.VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(-20, 200, 100, 150);
        Assert.AreEqual(100.0, result2.X, "Fallback X must be applied when X < 48.");
        Assert.AreEqual(150.0, result2.Y, "Fallback Y must be applied when any coordinate triggers anomaly.");

        // Case 3: Valid settled coordinates
        var result3 = LumiereMediaPlayer.Helpers.VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(120, 180, 80, 150);
        Assert.AreEqual(120.0, result3.X, "Valid settled X must be preserved.");
        Assert.AreEqual(180.0, result3.Y, "Valid settled Y must be preserved.");

        // Case 4: Narrow mode settled coordinates (e.g. Y = 45.0, X = 81.0) must not be corrupted
        var result4 = LumiereMediaPlayer.Helpers.VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(81, 45, 80, 150);
        Assert.AreEqual(81.0, result4.X, "Valid narrow mode X must be preserved.");
        Assert.AreEqual(45.0, result4.Y, "Valid narrow mode Y (45.0) must be preserved and not clamped to 150.");

        // Case 5: Minimal navigation pane mode settled coordinates (e.g. X = 17.0, Y = 45.0) must not be corrupted
        var result5 = LumiereMediaPlayer.Helpers.VisualDiagnosticsHelper.ValidateAndClampDockCoordinates(17, 45, 80, 150);
        Assert.AreEqual(17.0, result5.X, "Valid minimal mode X (17.0) must be preserved.");
        Assert.AreEqual(45.0, result5.Y, "Valid minimal mode Y (45.0) must be preserved.");
    }

    [TestMethod]
    public void DirectDockingPresentationArchitecture_GuaranteesNativeLayoutAndOcclusionImmunity()
    {
        var root = GetProjectRoot();
        var mainWindowCs = Path.Combine(root, "MainWindow.xaml.cs");
        var videoPageCs = Path.Combine(root, "Pages", "VideoPage.xaml.cs");
        var archDoc = Path.Combine(root, "docs", "ARCHITECTURE.md");

        Assert.IsTrue(File.Exists(mainWindowCs), "MainWindow.xaml.cs must exist.");
        Assert.IsTrue(File.Exists(videoPageCs), "Pages/VideoPage.xaml.cs must exist.");
        Assert.IsTrue(File.Exists(archDoc), "docs/ARCHITECTURE.md must exist.");

        var mainContent = string.Concat(Directory.GetFiles(root, "MainWindow*.cs").Select(File.ReadAllText));
        var videoPageContent = File.ReadAllText(videoPageCs);
        var archContent = File.ReadAllText(archDoc);

        // Verify ARCHITECTURE.md contract
        Assert.IsTrue(archContent.Contains("Direct Docking Presentation Architecture"),
            "ARCHITECTURE.md must document Direct Docking Presentation Architecture.");

        // Verify MainWindow.xaml.cs windowed docking into VideoPlayerHost
        Assert.IsTrue(mainContent.Contains("host.Children.Insert(0, GlobalVideoPlayer);"),
            "MainWindow.xaml.cs must dock GlobalVideoPlayer directly into VideoPlayerHost at index 0 during library browsing.");

        // Verify MainWindow.xaml.cs fullscreen exit reparenting into VideoPlayerHost
        Assert.IsTrue(mainContent.Contains("hostPanel.Children.Insert(0, GlobalVideoPlayer);"),
            "MainWindow.xaml.cs must dock GlobalVideoPlayer back into VideoPlayerHost upon exiting fullscreen.");

        // Verify VideoPage.xaml.cs OnNavigatedFrom restores GlobalVideoPlayer to FloatingVideoContainer
        Assert.IsTrue(videoPageContent.Contains("mainWin.FloatingVideoContainer.Children.Add(mainWin.GlobalVideoPlayer)"),
            "Pages/VideoPage.xaml.cs must safely return GlobalVideoPlayer to FloatingVideoContainer when navigating away from VideoPage.");
    }

    [TestMethod]
    public void MainWindow_NavigationIcons_CanonicalGlyphsFlushedWithThemeColor_AndPaneSmoothTrackingGuard()
    {
        var root = GetProjectRoot();
        var mainWindowCs = Path.Combine(root, "MainWindow.xaml.cs");
        var mainWindowXaml = Path.Combine(root, "MainWindow.xaml");
        Assert.IsTrue(File.Exists(mainWindowCs), "MainWindow.xaml.cs must exist.");
        Assert.IsTrue(File.Exists(mainWindowXaml), "MainWindow.xaml must exist.");

        var csContent = File.ReadAllText(mainWindowCs);
        var xamlContent = File.ReadAllText(mainWindowXaml);

        // Verify solid/outline glyph mappings in UpdateNavIconsState (solid when selected without swapping unrelated symbols)
        Assert.IsTrue(csContent.Contains("HomeNavIcon.Glyph = isHome ? \"\\uEA8A\" : \"\\uE80F\";") || csContent.Contains("HomeNavIcon.Glyph = \"\\uE80F\";"),
            "UpdateNavIconsState must retain HomeNavIcon canonical glyph (\\uE80F) without glyph swapping.");
        Assert.IsTrue(csContent.Contains("HomeNavIcon.Foreground = isHome ? accentBrush : neutralBrush;"),
            "UpdateNavIconsState must flush HomeNavIcon with theme accentBrush when selected and neutralBrush when unselected.");
        Assert.IsTrue(csContent.Contains("VideoNavIcon.Glyph = \"\\uE8B2\";"),
            "UpdateNavIconsState must retain VideoNavIcon canonical film reel glyph (\\uE8B2) without morphing to camcorder.");
        Assert.IsTrue(csContent.Contains("StreamingNavIcon.Glyph = \"\\uE93E\";"),
            "UpdateNavIconsState must maintain StreamingNavIcon canonical glyph (\\uE93E).");

        // Verify smooth transition tracking on pane expand / collapse
        Assert.IsTrue(csContent.Contains("StartPaneTransitionTracking(250);"),
            "MainWindow.xaml.cs must trigger StartPaneTransitionTracking during pane opening/closing to prevent visual clipping or jumping.");
        Assert.IsTrue(csContent.Contains("SyncFloatingVideoPlayer(force: true);"),
            "MainWindow.xaml.cs must force-sync video player during layout settling.");

        // Verify unselected icons start with neutral primary brush in XAML
        Assert.IsTrue(xamlContent.Contains("x:Name=\"HomeNavIcon\""),
            "MainWindow.xaml must declare HomeNavIcon.");
        Assert.IsTrue(xamlContent.Contains("x:Name=\"VideoNavIcon\""),
            "MainWindow.xaml must declare VideoNavIcon.");
    }

    [TestMethod]
    public void MainWindow_MiniPreview_TransportBarDockGuard_PreventsTopLeftDrift()
    {
        var root = GetProjectRoot();
        var mainWindowCs = Path.Combine(root, "MainWindow.xaml.cs");
        Assert.IsTrue(File.Exists(mainWindowCs), "MainWindow.xaml.cs must exist.");

        var csContent = File.ReadAllText(mainWindowCs);

        // Verify SyncFloatingVideoPlayer guards against anomalous (0, 0) / top-left coordinates
        Assert.IsTrue(csContent.Contains("minExpectedY = Math.Max(100.0, rootHeight - 200.0);"),
            "SyncFloatingVideoPlayer must calculate minExpectedY to detect unsettled layout coordinates.");
        Assert.IsTrue(csContent.Contains("isAnomalous = double.IsNaN(point.X) || double.IsNaN(point.Y) ||"),
            "SyncFloatingVideoPlayer must detect anomalous coordinates before setting FloatingVideoContainer Margin.");
        Assert.IsTrue(csContent.Contains("fallbackY = Math.Max(0.0, rootHeight - barHeight"),
            "SyncFloatingVideoPlayer must calculate a deterministic bottom-dock fallback when coordinates are unsettled.");

        // Verify ExitFullscreenAnimatedAsync targets TransportControls.MiniPlayerHost rather than hardcoded (80, 49)
        Assert.IsTrue(csContent.Contains("TransportControls?.MiniPlayerHost is FrameworkElement miniHost"),
            "ExitFullscreenAnimatedAsync must target TransportControls.MiniPlayerHost when exiting fullscreen outside VideoPage.");
    }

    [TestMethod]
    public async System.Threading.Tasks.Task HardwareHAL_And_UiDispatcher_ContractsAndFallbackBehavior()
    {
        // 1. UiDispatcherQueue headless fallback
        var dispatcher = new UiDispatcherQueue();
        Assert.IsTrue(dispatcher.HasThreadAccess);

        int counter = 0;
        await dispatcher.EnqueueAsync(() => counter++);
        Assert.AreEqual(1, counter);

        string result = await dispatcher.EnqueueAsync(() => "Hello Dispatcher");
        Assert.AreEqual("Hello Dispatcher", result);

        // 2. DialogService headless fallback without XamlRoot
        var dialogService = new DialogService();
        bool confirmed = await dialogService.ShowConfirmationAsync("Test", "Prompt");
        Assert.IsFalse(confirmed, "Headless dialog service must return false safely when no XamlRoot is mounted.");

        // 3. NativeDisplayHAL lifecycle and queries
        using var hal = new NativeDisplayHAL();
        Assert.IsTrue(hal.IsBrightnessControlSupported);
        Assert.IsFalse(hal.IsBrightnessOverridden);
        Assert.IsTrue(hal.GetDisplayCount() >= 1);
        Assert.IsFalse(string.IsNullOrEmpty(hal.GetGpuAdapterDescription()));
    }

    [TestMethod]
    public void VideoPlayerContainer_UsesCleanSharpCorners_WithoutMpoBleed()
    {
        var root = GetProjectRoot();
        string videoPageXaml = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml"));
        string videoPageCs = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml.cs"));
        string mainWindowCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string hoverPreviewXaml = File.ReadAllText(Path.Combine(root, "Controls", "VideoHoverPreviewHost.xaml"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(root, "Controls", "VideoHoverPreviewHost.xaml.cs"));

        Assert.IsTrue(videoPageXaml.Contains("x:Name=\"VideoPlayerContainer\"") &&
                      videoPageXaml.Contains("CornerRadius=\"0\"") &&
                      !videoPageXaml.Contains("CornerRadius=\"{StaticResource LargeCornerRadius}\"") &&
                      videoPageXaml.Contains("x:Name=\"VideoListBorder\"") &&
                      !videoPageXaml.Contains("CornerRadius=\"{StaticResource CardCornerRadiusFull}\""),
            "VideoPlayerContainer, VideoPlayerHost, and VideoListBorder must use sharp 0px corners to match cleanly without hardware MPO bleed.");

        string roundedPresenterCs = File.ReadAllText(Path.Combine(root, "Controls", "RoundedVideoPreviewPresenter.cs"));
        Assert.IsTrue(hoverPreviewXaml.Contains("x:Name=\"CardBorder\"") &&
                      hoverPreviewXaml.Contains("x:Name=\"MediaContainerBorder\"") &&
                      hoverPreviewXaml.Contains("x:Name=\"PreviewVideoPlayer\"") &&
                      hoverPreviewXaml.Contains("x:Name=\"PreviewVideoSwapChainPanel\"") &&
                      hoverPreviewXaml.Contains("x:Name=\"CardOuterStrokeBorder\"") &&
                      hoverPreviewCs.Contains("ApplyHoverCornerGeometry();") &&
                      hoverPreviewCs.Contains("double outerRadius = isLumen ? 12.0 : 8.0;") &&
                      hoverPreviewCs.Contains("_roundedPreviewPresenter?.SetTopCornerRadius((float)innerRadius);") &&
                      roundedPresenterCs.Contains("CanvasAlphaMode.Premultiplied") &&
                      roundedPresenterCs.Contains("CreateTopRoundedRectGeometry(") &&
                      roundedPresenterCs.Contains("ds.CreateLayer(1.0f, _clipGeometry)") &&
                      roundedPresenterCs.Contains("IsVideoFrameServerEnabled = true") &&
                      hoverPreviewCs.Contains("resolvedPreviewBackdrop") &&
                      hoverPreviewCs.Contains("? Models.AppThemeBackdrop.MicaAlt") &&
                      !hoverPreviewCs.Contains("GetUnifiedAcrylicSurfaceBrush(Models.AppThemeBackdrop.Fluent") &&
                      !hoverPreviewCs.Contains("useElevatedShadow = backdrop == Models.AppThemeBackdrop.Fluent"),
            "VideoHoverPreviewHost must GPU-clip rounded top video corners via RoundedVideoPreviewPresenter matching concentric card radii (12px Lumen, 8px Fluent), while preserving MicaAlt frosted acrylic without Fluent opaque tint/shadow.");

        Assert.IsTrue(videoPageCs.Contains("VideoPlayerContainer.CornerRadius = new CornerRadius(0);") &&
                      videoPageCs.Contains("VideoPlayerHost.CornerRadius = new CornerRadius(0);") &&
                      mainWindowCs.Contains("return (new Rect(targetX, targetY, targetW, targetH), 0f, true);"),
            "VideoPage presentation transitions and MainWindow dock bounds must preserve flush 0px corners.");
    }

    [TestMethod]
    public void MusicProviderKeys_StayStrictlyInLumiereProxy_NeverInSettingsUi()
    {
        var root = GetProjectRoot();
        string proxyCs = File.ReadAllText(Path.Combine(root, "LumiereProxy", "LumiereProxy.cs"));
        string settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));

        // LumiereProxy must own all music provider routes and server-side secrets
        string[] requiredRoutesAndEnvVars =
        {
            "case \"spotify\":",
            "case \"youtube\":",
            "case \"tidal\":",
            "case \"discogs\":",
            "case \"genius\":",
            "SPOTIFY_CLIENT_ID",
            "SPOTIFY_CLIENT_SECRET",
            "YOUTUBE_API_KEY",
            "TIDAL_CLIENT_ID",
            "TIDAL_CLIENT_SECRET",
            "DISCOGS_TOKEN",
            "GENIUS_ACCESS_TOKEN"
        };

        foreach (string token in requiredRoutesAndEnvVars)
        {
            Assert.IsTrue(proxyCs.Contains(token, StringComparison.Ordinal),
                $"LumiereProxy.cs must define '{token}' so music provider secrets remain server-side.");
        }

        // Settings UI must only ask the user for Gemini AI key, never music provider keys
        Assert.IsTrue(settingsXaml.Contains("GeminiApiKeyPasswordBox", StringComparison.Ordinal));
        string[] forbiddenClientUiTokens =
        {
            "SPOTIFY_CLIENT",
            "TIDAL_CLIENT",
            "YOUTUBE_API_KEY",
            "DISCOGS_TOKEN",
            "GENIUS_ACCESS_TOKEN",
            "MUSIC_CLIENT_ID"
        };

        foreach (string forbidden in forbiddenClientUiTokens)
        {
            Assert.IsFalse(settingsXaml.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"SettingsPage.xaml must never expose music key '{forbidden}' to the user.");
        }
    }

    [TestMethod]
    public void ArchitectureDebtRatchet_NeverRegresses()
    {
        var root = GetProjectRoot();
        // Baseline ratcheted down after Wave E — only ever ratchet these DOWN.
        const int MaxMainWindowInViewModels = 0;
        const int MaxMainWindowInServices = 22;
        const int MaxAppServicesInViewModels = 13;
        const int MaxWinUiInViewModels = 11;
        const int MaxWinUiInServices = 98;
        const int MaxEmptyCatchesInProd = 85;
        const int MaxNewHttpClientsInProd = 4;

        AssertRegexCountAtMost(root, "ViewModels", @"App\.MainWindowInstance", MaxMainWindowInViewModels, "Use shell interfaces / IUiDispatcherQueue instead of App.MainWindowInstance in ViewModels.");
        AssertRegexCountAtMost(root, "Services", @"App\.MainWindowInstance", MaxMainWindowInServices, "Use IShellChromeService / App.MainDispatcher instead of App.MainWindowInstance in Services.");
        AssertRegexCountAtMost(root, "ViewModels", @"AppServices\.", MaxAppServicesInViewModels, "Use constructor injection instead of AppServices in ViewModels.");
        AssertRegexCountAtMost(root, "ViewModels", @"Microsoft\.UI\.Xaml", MaxWinUiInViewModels, "Keep WinUI XAML types out of ViewModels.");
        AssertRegexCountAtMost(root, "Services", @"Microsoft\.UI\.Xaml", MaxWinUiInServices, "Keep WinUI XAML types out of Services.");
        AssertRegexCountAtMost(root, ".", @"catch\s*(\([^)]*\))?\s*\{\s*\}", MaxEmptyCatchesInProd, "Use ExceptionTelemetry.LogSwallowed or handle explicitly instead of empty catch {}.", excludeTestsAndBuild: true);
        AssertRegexCountAtMost(root, ".", @"\bnew\s+HttpClient\b", MaxNewHttpClientsInProd, "Use IHttpClientFactory with ResilientHttpHandler instead of new HttpClient.", excludeTestsAndBuild: true);
    }

    private static void AssertRegexCountAtMost(
        string root,
        string relativeSubDir,
        string pattern,
        int maxAllowed,
        string guidance,
        bool excludeTestsAndBuild = false)
    {
        string targetDir = Path.Combine(root, relativeSubDir);
        Assert.IsTrue(Directory.Exists(targetDir), $"Directory not found: {targetDir}");

        var regex = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.Compiled);
        int count = 0;

        foreach (string file in Directory.EnumerateFiles(targetDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
                rel.Contains("/AppX/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("web/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("website/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (excludeTestsAndBuild && rel.StartsWith("Tests/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string line in File.ReadLines(file))
            {
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }
                if (regex.IsMatch(line))
                {
                    count++;
                }
            }
        }

        Assert.IsTrue(count <= maxAllowed,
            $"Architecture ratchet regression in '{relativeSubDir}' for /{pattern}/: found {count}, max allowed is {maxAllowed}. {guidance}");
    }

    private static string GetProjectRoot()
    {
        var currentDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (currentDir != null)
        {
            if (File.Exists(Path.Combine(currentDir.FullName, "LumiereMediaPlayer.csproj")))
            {
                return currentDir.FullName;
            }
            currentDir = currentDir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate LumiereMediaPlayer.csproj directory.");
    }
}
