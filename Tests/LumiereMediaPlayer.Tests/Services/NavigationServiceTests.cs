using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class NavigationServiceTests
{
    [TestMethod]
    public void NavigationService_CanBeConstructed()
    {
        var navService = new NavigationService();
        Assert.IsNotNull(navService);
    }

    [TestMethod]
    public void PageKeys_ValuesAreUniqueAndConsistent()
    {
        var keys = new[]
        {
            PageKeys.Home,
            PageKeys.Music,
            PageKeys.Videos,
            PageKeys.Playlists,
            PageKeys.NowPlaying,
            PageKeys.Settings,
            PageKeys.Lumex,
            PageKeys.StreamMusic,
            PageKeys.StreamMovies,
            PageKeys.StreamTvShows,
            PageKeys.StreamYouTube,
            PageKeys.StreamTwitch
        };

        var hashSet = new System.Collections.Generic.HashSet<string>(keys);
        Assert.AreEqual(keys.Length, hashSet.Count, "All PageKeys constants must be distinct");
    }

    [TestMethod]
    public void IsStreamingSection_RecognizesStreamingPageTypes()
    {
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingMoviesPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingTvShowsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingMusicPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingYouTubePage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingTwitchPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingDetailsPage)));
    }

    [TestMethod]
    public void IsStreamingSection_RecognizesStreamingPageKeys()
    {
        Assert.IsTrue(NavigationService.IsStreamingSection(null, null, PageKeys.StreamMusic));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, null, PageKeys.StreamMovies));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, null, PageKeys.StreamTvShows));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, null, PageKeys.StreamYouTube));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, null, PageKeys.StreamTwitch));
    }

    [TestMethod]
    public void IsStreamingSection_RejectsNonStreamingPagesAndKeys()
    {
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(HomePage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(MusicLibraryPage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(VideoPage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(PlaylistsPage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(NowPlayingPage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(SettingsPage)));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(LumexPage)));

        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Home));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Music));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Videos));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Playlists));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.NowPlaying));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Settings));
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Lumex));

        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, null));
    }

    [TestMethod]
    public void PageKeys_StreamingSubOptionKeys_AreStreamingSections()
    {
        var streamingKeys = new[]
        {
            PageKeys.StreamMusic,
            PageKeys.StreamMovies,
            PageKeys.StreamTvShows,
            PageKeys.StreamYouTube,
            PageKeys.StreamTwitch
        };

        foreach (var key in streamingKeys)
        {
            Assert.IsTrue(NavigationService.IsStreamingSection(null, null, key), $"Key {key} should be recognized as a streaming section");
        }
    }

    [TestMethod]
    public void StressTest_StreamingNavigationSafety_AndItemAttributes()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var mainWindowXamlPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml");
        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var navServiceCsPath = System.IO.Path.Combine(projectRoot, "Services", "NavigationService.cs");

        var xaml = System.IO.File.ReadAllText(mainWindowXamlPath);
        var cs = string.Concat(System.IO.Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(System.IO.File.ReadAllText));
        var navCs = System.IO.File.ReadAllText(navServiceCsPath);

        // Verify child items have SelectsOnInvoked="False" so WinUI 3 doesn't internally crash on selection
        Assert.IsTrue(xaml.Contains("Tag=\"streamMusic\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamMusic\"\n                            SelectsOnInvoked=\"False\""),
                      "streamMusic must declare SelectsOnInvoked=False");
        Assert.IsTrue(xaml.Contains("Tag=\"streamMovies\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamMovies\"\n                            SelectsOnInvoked=\"False\""),
                      "streamMovies must declare SelectsOnInvoked=False");
        Assert.IsTrue(xaml.Contains("Tag=\"streamTvShows\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamTvShows\"\n                            SelectsOnInvoked=\"False\""),
                      "streamTvShows must declare SelectsOnInvoked=False");
        Assert.IsTrue(xaml.Contains("Tag=\"streamYouTube\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamYouTube\"\n                            SelectsOnInvoked=\"False\""),
                      "streamYouTube must declare SelectsOnInvoked=False");
        Assert.IsTrue(xaml.Contains("Tag=\"streamTwitch\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamTwitch\"\n                            SelectsOnInvoked=\"False\""),
                      "streamTwitch must declare SelectsOnInvoked=False");
        Assert.IsTrue(xaml.Contains("Tag=\"streamSports\"\r\n                            SelectsOnInvoked=\"False\"") ||
                      xaml.Contains("Tag=\"streamSports\"\n                            SelectsOnInvoked=\"False\""),
                      "streamSports must declare SelectsOnInvoked=False");

        // Verify SafeSetSelectedItem guards against null to prevent 0xc0000005 crash in Microsoft.UI.Xaml.Controls.dll
        Assert.IsTrue(cs.Contains("if (item == null)"), "SafeSetSelectedItem must guard against null to prevent native WinUI 3 crash");
        Assert.IsTrue(cs.Contains("SafeSetSelectedItem(StreamingNavItem)"), "OnContentFrameNavigated must set StreamingNavItem as active section instead of null");

        // Verify NavigationService does not do premature visual tree traversal in OnFrameNavigated
        Assert.IsFalse(navCs.Contains("Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(page)"),
            "NavigationService must not traverse visual tree in OnFrameNavigated");
    }

    [TestMethod]
    public void Verify_SidebarMicaAltTheming_HasProperOverlayAndDefaultBrushes()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var cs = System.IO.File.ReadAllText(mainWindowCsPath);

        // Sidebar defaultPaneBrush must be Transparent for Mica and MicaAlt so collapsed rail lets desktop backdrop shine through
        Assert.IsTrue(cs.Contains("Brush defaultPaneBrush = (backdrop == AppThemeBackdrop.Mica || backdrop == AppThemeBackdrop.MicaAlt)\r\n                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)") ||
                      cs.Contains("Brush defaultPaneBrush = (backdrop == AppThemeBackdrop.Mica || backdrop == AppThemeBackdrop.MicaAlt)\n                ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)"),
                      "Sidebar defaultPaneBrush must be Transparent for Mica and MicaAlt backdrops");

        // Sidebar overlayPaneBrush must not use the solid dark flyout presenter helper
        Assert.IsFalse(cs.Contains("overlayPaneBrush = ThemeHelper.GetFlyoutPresenterBackground(backdrop, theme)"),
                       "Sidebar overlayPaneBrush must not use generic flyout presenter");

        // Sidebar overlayPaneBrush must be obtained via GetNavigationPaneOverlayBrush
        Assert.IsTrue(cs.Contains("Brush overlayPaneBrush = GetNavigationPaneOverlayBrush(backdrop, theme, isLight);"),
                      "Sidebar overlayPaneBrush must use GetNavigationPaneOverlayBrush");

        // GetNavigationPaneOverlayBrush must handle MicaAlt with neutral smoked-obsidian dark tint (zero accent contamination)
        Assert.IsTrue(cs.Contains("case AppThemeBackdrop.MicaAlt:"),
                      "GetNavigationPaneOverlayBrush must handle MicaAlt");
        Assert.IsTrue(cs.Contains("Color micaAltDark = Microsoft.UI.ColorHelper.FromArgb(255, 20, 20, 24);"),
                      "MicaAlt dark overlay tint must use pure neutral obsidian matching transient shell/app flyouts");

        // Overlay rail in windowed LeftCompact/LeftMinimal must reset SplitView PaneRoot ColumnSpan from OpenInlineLeft's 1 back to splitColCount (2)
        Assert.IsTrue(cs.Contains("Grid.SetColumnSpan(_paneRoot, splitColCount)"),
                      "UpdateNavigationPaneTheming must restore PaneRoot Grid.ColumnSpan so windowed overlay rail is never clipped to CompactPaneLength");

        // Guard against the windowed flash-and-dismiss bug: UpdateTransportBarHeightSpacing must keep navRowSpan independent of isOverlayOpen
        Assert.IsTrue(cs.Contains("int navRowSpan = overlapContentBehindBar ? 2 : 1;"),
                      "UpdateTransportBarHeightSpacing must keep RootNavigationView docked cleanly without RowSpan 1<->2 transitions mid-PaneOpening");

        // Guard overlay elevation chrome (ThemeShadow + LightDismissLayer scrim) and title bar deduplication
        Assert.IsTrue(cs.Contains("ApplyOverlayChrome(") && cs.Contains("_lightDismissLayer"),
                      "UpdateNavigationPaneTheming must apply cached ThemeShadow elevation and LightDismissLayer scrim for windowed overlays");

        // Guard against windowed startup missing-icon regression: clear PaneClipRectangle on closed compact/minimal rails
        Assert.IsTrue(cs.Contains("if (_paneRoot.Clip != null)"),
                      "UpdateNavigationPaneTheming must clear PaneClipRectangle when closed compact/minimal so TranslateX=-208 does not clip rail icons");

        // Verify collapsed rail menu items vertically center between top controls and footer Settings, and revert to Top when open
        Assert.IsTrue(cs.Contains("UpdateCollapsedRailIconAlignment(") &&
                      cs.Contains("shouldCenter ? VerticalAlignment.Center : VerticalAlignment.Top"),
                      "UpdateNavigationPaneTheming must center collapsed compact rail items while keeping expanded/inline rails top-aligned");
    }

    [TestMethod]
    public void Verify_TransportBar_MiniVideoPlayer_Architecture()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var transportXamlPath = System.IO.Path.Combine(projectRoot, "Controls", "TransportBar.xaml");
        var transportCsPath = System.IO.Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs");
        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");

        var xaml = System.IO.File.ReadAllText(transportXamlPath);
        var tcs = System.IO.File.ReadAllText(transportCsPath);
        var mcs = System.IO.File.ReadAllText(mainWindowCsPath);

        // Verify TransportBar.xaml declares MiniVideoPlayer element inside MiniAlbumArt
        Assert.IsTrue(xaml.Contains("x:Name=\"MiniVideoPlayer\""), "TransportBar.xaml must declare MiniVideoPlayer");

        // Verify TransportBar.xaml.cs defines SetMiniVideoPlayer
        Assert.IsTrue(tcs.Contains("public void SetMiniVideoPlayer(MediaPlayer? player)"), "TransportBar.xaml.cs must provide SetMiniVideoPlayer");

        // Verify MainWindow.xaml.cs routes video to TransportControls.SetMiniVideoPlayer when away from VideoPage
        Assert.IsTrue(mcs.Contains("TransportControls?.SetMiniVideoPlayer(_playback.Session.MediaPlayer);"),
            "MainWindow must route session media player to transport bar when away from VideoPage");
        Assert.IsTrue(mcs.Contains("TransportControls?.SetMiniVideoPlayer(null);"),
            "MainWindow must restore poster in transport bar when on VideoPage or during fullscreen");
    }

    [TestMethod]
    public void Verify_StreamingDetailsPage_HasNoInPageBackButton()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var detailsXamlPath = System.IO.Path.Combine(projectRoot, "Pages", "StreamingDetailsPage.xaml");
        var detailsCsPath = System.IO.Path.Combine(projectRoot, "Pages", "StreamingDetailsPage.xaml.cs");

        var xaml = System.IO.File.ReadAllText(detailsXamlPath);
        var cs = System.IO.File.ReadAllText(detailsCsPath);

        // StreamingDetailsPage must not contain an in-page Back button
        Assert.IsFalse(xaml.Contains("x:Name=\"BackButton\""), "StreamingDetailsPage must not contain an in-page BackButton");
        Assert.IsFalse(cs.Contains("OnBackButtonClick"), "StreamingDetailsPage must not contain an OnBackButtonClick handler");
    }

    [TestMethod]
    public void Verify_ThemeHelper_ResourceDictionary_SourceGuards()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var themeHelperCsPath = System.IO.Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs");
        var cs = System.IO.File.ReadAllText(themeHelperCsPath);

        // Verify SetScopedBrush, SetOrCreateBrush, and SetScopedResource guard against Source != null
        Assert.IsTrue(cs.Contains("if (dict == null || dict.Source != null || !visited.Add(dict)) return;"),
            "ThemeHelper.SetScopedBrush and SetScopedResource must guard against Source != null");
        Assert.IsTrue(cs.Contains("if (dictionary.Source != null) return;"),
            "ThemeHelper.SetOrCreateBrush must guard against Source != null");
    }

    [TestMethod]
    public void Verify_ContentDialog_ThemingEnforcement()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var themeHelperCsPath = System.IO.Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs");
        var mediaFlyoutHelperCsPath = System.IO.Path.Combine(projectRoot, "Helpers", "MediaFlyoutHelper.cs");
        var streamingDetailsCsPath = System.IO.Path.Combine(projectRoot, "Pages", "StreamingDetailsPage.xaml.cs");

        var thCs = System.IO.File.ReadAllText(themeHelperCsPath);
        var mfhCs = System.IO.File.ReadAllText(mediaFlyoutHelperCsPath);
        var sdCs = System.IO.File.ReadAllText(streamingDetailsCsPath);

        // 1. ThemeHelper must define ApplyThemeToContentDialog and configure theme + Lumen/standard background
        Assert.IsTrue(thCs.Contains("public static void ApplyThemeToContentDialog(ContentDialog? dialog)"),
            "ThemeHelper must define ApplyThemeToContentDialog");
        Assert.IsTrue(thCs.Contains("dialog.RequestedTheme = effectiveTheme;"),
            "ApplyThemeToContentDialog must set RequestedTheme");
        Assert.IsTrue(thCs.Contains("bgBrush = GetFlyoutPresenterBackground(backdrop, effectiveTheme);") &&
                      thCs.Contains("dialog.Background = bgBrush;"),
            "ApplyThemeToContentDialog must assign dynamic backdrop background");

        // 2. MediaFlyoutHelper.ShowDialogSafeAsync must automatically theme ContentDialogs
        Assert.IsTrue(mfhCs.Contains("ThemeHelper.ApplyThemeToContentDialog(dialog);"),
            "MediaFlyoutHelper.ShowDialogSafeAsync must invoke ThemeHelper.ApplyThemeToContentDialog");

        // 3. StreamingDetailsPage must apply theme to the Filmography dialog and use dynamic theme resources in template
        Assert.IsTrue(sdCs.Contains("ThemeHelper.ApplyThemeToContentDialog(dialog);"),
            "StreamingDetailsPage must explicitly theme the Filmography dialog");
        Assert.IsTrue(sdCs.Contains("TextFillColorPrimaryBrush"),
            "CreateFilmographyItemTemplate must use dynamic theme resource TextFillColorPrimaryBrush for title text");
        Assert.IsTrue(sdCs.Contains("TextFillColorSecondaryBrush"),
            "CreateFilmographyItemTemplate must use dynamic theme resource TextFillColorSecondaryBrush for year text");
    }
    [TestMethod]
    public void Verify_StreamingNavigation_StopsVideoPlayback()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var navServiceCsPath = System.IO.Path.Combine(projectRoot, "Services", "NavigationService.cs");

        var mainCs = string.Concat(System.IO.Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(System.IO.File.ReadAllText));
        var navCs = System.IO.File.ReadAllText(navServiceCsPath);

        // 1. MainWindow must implement StopActiveVideoPlayback method
        Assert.IsTrue(mainCs.Contains("public void StopActiveVideoPlayback()"),
            "MainWindow must implement StopActiveVideoPlayback");
        Assert.IsTrue(mainCs.Contains("_playback?.Stop();"),
            "StopActiveVideoPlayback must call _playback?.Stop()");
        Assert.IsTrue(mainCs.Contains("FloatingVideoContainer.Visibility = Visibility.Collapsed;"),
            "StopActiveVideoPlayback must collapse FloatingVideoContainer");

        // 2. OnContentFrameNavigating must stop active video playback when entering streaming sections
        Assert.IsTrue(mainCs.Contains("if (Services.NavigationService.IsStreamingSection(e.SourcePageType))") &&
                      mainCs.Contains("StopActiveVideoPlayback();"),
            "OnContentFrameNavigating must call StopActiveVideoPlayback when navigating to streaming");

        // 3. NavigationService must stop active video playback when entering streaming sections
        Assert.IsTrue(navCs.Contains("if (IsStreamingSection(pageType))") &&
                      navCs.Contains("App.MainWindowInstance?.StopActiveVideoPlayback();"),
            "NavigationService.NavigateTo must invoke StopActiveVideoPlayback when entering streaming sections");

        // 4. Ensure all streaming destinations are recognized as streaming section
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingMoviesPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingTvShowsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingYouTubePage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingTwitchPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingNetflixPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingPrimeVideoPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, pageKey: PageKeys.StreamNetflix));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, pageKey: PageKeys.StreamPrimeVideo));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingSportsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingMusicPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(StreamingDetailsPage)));
    }
    [TestMethod]
    public void Verify_BackNavigation_TwitchAndSidePane_Integrity()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var twitchCsPath = System.IO.Path.Combine(projectRoot, "Pages", "StreamingTwitchPage.xaml.cs");
        var youTubeCsPath = System.IO.Path.Combine(projectRoot, "Pages", "StreamingYouTubePage.xaml.cs");

        var mainCs = string.Concat(System.IO.Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(System.IO.File.ReadAllText));
        var twitchCs = System.IO.File.ReadAllText(twitchCsPath);
        var ytCs = System.IO.File.ReadAllText(youTubeCsPath);

        // 1. Twitch and YouTube must hook CoreWebView2.HistoryChanged (directly or via StreamingWebViewHost) and trigger UpdateBackButtonState
        var helperCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Helpers", "StreamingWebViewHelper.cs"));
        bool twitchHooksHistory = twitchCs.Contains("CoreWebView2.HistoryChanged += OnWebViewHistoryChanged") ||
                                  (twitchCs.Contains("new StreamingWebViewHost(") && helperCs.Contains("webView.CoreWebView2.HistoryChanged += OnWebViewHistoryChanged"));
        Assert.IsTrue(twitchHooksHistory,
            "StreamingTwitchPage must hook HistoryChanged (directly or via StreamingWebViewHost)");
        Assert.IsTrue(twitchCs.Contains("App.MainWindowInstance?.UpdateBackButtonState()") ||
                      (twitchCs.Contains("new StreamingWebViewHost(") && helperCs.Contains("App.MainWindowInstance?.UpdateBackButtonState()")),
            "StreamingTwitchPage must notify MainWindow.UpdateBackButtonState");
        bool ytHooksHistory = ytCs.Contains("CoreWebView2.HistoryChanged += OnWebViewHistoryChanged") ||
                              (ytCs.Contains("new StreamingWebViewHost(") && helperCs.Contains("webView.CoreWebView2.HistoryChanged += OnWebViewHistoryChanged"));
        Assert.IsTrue(ytHooksHistory,
            "StreamingYouTubePage must hook HistoryChanged (directly or via StreamingWebViewHost)");
        Assert.IsTrue(ytCs.Contains("App.MainWindowInstance?.UpdateBackButtonState()"),
            "StreamingYouTubePage must notify MainWindow.UpdateBackButtonState");

        // 2. MainWindow must implement UpdateBackButtonState method
        Assert.IsTrue(mainCs.Contains("public void UpdateBackButtonState()"),
            "MainWindow must expose UpdateBackButtonState");

        // 3. MainWindow must preserve backstack on regular navigations and record streaming origin page
        Assert.IsTrue(mainCs.Contains("_streamingOriginPage = ContentFrame.CurrentSourcePageType;"),
            "MainWindow must record _streamingOriginPage when navigating into Twitch or YouTube");
        Assert.IsFalse(mainCs.Contains("StreamingTwitchPage)\r\n            {\r\n                NavigateTo(typeof(StreamingMoviesPage));") || mainCs.Contains("StreamingTwitchPage)\n            {\n                NavigateTo(typeof(StreamingMoviesPage));"),
            "MainWindow.NavigateBack must not hardcode redirect Twitch or YouTube to StreamingMoviesPage");

        // 4. UpdateTitleBarInsets must dynamically expand left padding to OpenPaneLength when pane is open
        Assert.IsTrue(mainCs.Contains("AppTitleBarLeftPaddingColumn.Width = new GridLength(RootNavigationView.OpenPaneLength);"),
            "UpdateTitleBarInsets must expand AppTitleBarLeftPaddingColumn to RootNavigationView.OpenPaneLength when open to prevent clipping");
    }

    [TestMethod]
    public void Verify_StreamingCompactFlyout_AlignsBesideIconGrid()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var navCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs");
        var navCs = System.IO.File.ReadAllText(navCsPath);

        Assert.IsTrue(navCs.Contains("private void ShowStreamingCompactFlyout(bool toggleIfOpen)"),
            "MainWindow.Navigation.cs must centralize Streaming compact flyout display in ShowStreamingCompactFlyout");
        Assert.IsTrue(
            navCs.Contains("ShowStreamingCompactFlyout(toggleIfOpen: false)") &&
            navCs.Contains("ShowStreamingCompactFlyout(toggleIfOpen: true)"),
            "Both NavigateForNavItem and OnStreamingNavItemTapped must route through ShowStreamingCompactFlyout");
        Assert.IsTrue(
            navCs.Contains("EnsureMenuItemsHostResolved();") &&
            navCs.Contains("FlyoutPlacementMode.RightEdgeAlignedTop") &&
            navCs.Contains("StreamingCompactFlyout.ShowAt(placementTarget, showOptions)"),
            "ShowStreamingCompactFlyout must align its top edge beside MenuItemsHost (starting from Home) using FlyoutPlacementMode.RightEdgeAlignedTop");
        Assert.IsTrue(
            navCs.Contains("_menuItemsScrollViewer.VerticalOffset") &&
            navCs.Contains("placementTarget = StreamingNavItem") &&
            navCs.Contains("MarkStreamingFlyoutInteractionHandled"),
            "ShowStreamingCompactFlyout must guard against scrolled compact rails, retain StreamingNavItem fallback, and deduplicate Tapped/ItemInvoked calls");

        var mainWindowCsPath = System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var mainWindowCs = System.IO.File.ReadAllText(mainWindowCsPath);
        Assert.IsTrue(
            mainWindowCs.Contains("SyncStreamingMenuItemsForPaneState(paneIsOpen);") &&
            mainWindowCs.Contains("FlyoutBase.SetAttachedFlyout(nviRoot, null);") &&
            !mainWindowCs.Contains("StreamingNavItem.MenuItems.Clear();"),
            "UpdateNavigationPaneTheming must suppress built-in ChildrenFlyout via AttachedFlyout without clearing StreamingNavItem.MenuItems so NavigationViewItemMenuItemsHost never breaks");
    }

    [TestMethod]
    public void Verify_StreamingNavItem_DeterministicHits_And_NoFlyoutHoverAnimations()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml"));
        var navCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        var mainWindowCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs"));

        // 1. StreamingCompactFlyout must not wire hover animations (no icon hover spin or accordion hover zoom).
        Assert.IsFalse(xaml.Contains("OnFlyoutItemPointerEntered"),
            "StreamingCompactFlyout buttons must not attach PointerEntered=\"OnFlyoutItemPointerEntered\"");
        Assert.IsFalse(mainWindowCs.Contains("OnFlyoutItemPointerEntered"),
            "MainWindow.xaml.cs must remove unused OnFlyoutItemPointerEntered hover handler");
        Assert.IsFalse(navCs.Contains("SpringAnimationHelper.SetupStackedAccordionButtons"),
            "OnStreamingCompactFlyoutOpened must not invoke SpringAnimationHelper.SetupStackedAccordionButtons hover spring animation");

        // 2. StreamingNavItem clicks in collapsed mode must bypass NavigationViewItem handled/tap-slop drops and light-dismiss races.
        Assert.IsTrue(
            xaml.Contains("Closed=\"OnStreamingCompactFlyoutClosed\"") &&
            xaml.Contains("helpers:FlyoutHelper.EnableSmoothAnimation=\"False\""),
            "StreamingCompactFlyout must track Closed events and disable deferred smooth-close IsOpen lag");
        Assert.IsTrue(
            xaml.Contains("x:Name=\"StreamingNavIcon\"") &&
            xaml.Contains("IsHitTestVisible=\"False\""),
            "StreamingNavIcon must be IsHitTestVisible=\"False\" so press spin transforms do not disturb pointer hit tracking");
        Assert.IsTrue(
            mainWindowCs.Contains("HookStreamingNavItemHitHandlers();"),
            "OnWindowLoaded must hook StreamingNavItem hit handlers");
        Assert.IsTrue(
            navCs.Contains("private void HookStreamingNavItemHitHandlers()") &&
            navCs.Contains("UIElement.PointerPressedEvent") &&
            navCs.Contains("UIElement.PointerReleasedEvent") &&
            navCs.Contains("handledEventsToo: true") &&
            navCs.Contains("_streamingFlyoutClosedTick") &&
            navCs.Contains("ShowStreamingCompactFlyout(toggleIfOpen: false);"),
            "StreamingNavItem must handle PointerPressed/PointerReleased with handledEventsToo: true and guard light-dismiss reopen races");

        // 3. Collapsed rail search button is removed exclusively when on streaming pages in collapsed state
        Assert.IsTrue(
            navCs.Contains("private void UpdateCollapsedRailSearchVisibility(") &&
            navCs.Contains("bool hideCollapsedSearch = isStreaming && !paneIsOpen;") &&
            navCs.Contains("RootNavigationView.AutoSuggestBox = targetBox;") &&
            navCs.Contains("FindVisualChild<Button>(searchRoot, \"PaneAutoSuggestButton\")") &&
            mainWindowCs.Contains("UpdateCollapsedRailSearchVisibility(paneIsOpen);") &&
            mainWindowCs.Contains("UpdateCollapsedRailSearchVisibility(false);") &&
            mainWindowCs.Contains("UpdateCollapsedRailSearchVisibility(true);"),
            "Collapsed rail search button must be hidden exclusively on collapsed streaming pages and restored elsewhere");
    }

    [TestMethod]
    public void StreamingHierarchy_NavBarOptionSwitches_NeverShowBackButton()
    {
        var hierarchy = new StreamingNavigationHierarchy();
        int stackDepth = 0;

        // Simulate clicking through the array of top-level and Streaming Navigation Bar / Flyout options:
        // Home -> MusicLibrary -> Streaming Movies -> TV Shows -> YouTube -> Twitch -> Music -> Sports
        for (int navStep = 0; navStep < 8; navStep++)
        {
            hierarchy.MarkPendingRootNavigation();
            if (navStep > 0) stackDepth++;
            hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, stackDepth);

            Assert.AreEqual(0, hierarchy.HierarchyDepth, $"Nav-bar switch step {navStep} must reset hierarchical depth to 0.");
            Assert.IsFalse(
                hierarchy.ShouldShowBackButton(
                    isFullscreen: false,
                    isVideoPlaybackActiveOnVideoPage: false,
                    isStreamingSection: true,
                    webViewCanGoBack: false,
                    isExpandedLeftPaneWithoutCompactOverlay: false),
                $"Nav-bar switch step {navStep} must not surface the back button.");
            Assert.IsFalse(
                hierarchy.CanGoBackHierarchically(isStreamingSection: true, webViewCanGoBack: false, frameCanGoBack: stackDepth > 0),
                "Hardware/UI hierarchical back must remain disabled across top-level nav-bar peer transitions.");
        }
    }

    [TestMethod]
    public void StreamingHierarchy_DeepDrillDownAndUnwind_MaintainsHierarchicalBackUntilRoot()
    {
        var hierarchy = new StreamingNavigationHierarchy();
        int stackDepth = 2; // Landed on Movies or Music via nav bar after earlier tabs

        hierarchy.MarkPendingRootNavigation();
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, stackDepth);
        Assert.AreEqual(0, hierarchy.HierarchyDepth);
        Assert.IsFalse(hierarchy.ShouldShowBackButton(false, false, true, false, false));

        // Traverse (n+1) deep: Details 1 -> Details 2 -> Details 3 -> YouTube Trailer (4)
        for (int depth = 1; depth <= 4; depth++)
        {
            stackDepth++;
            hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, stackDepth);
            Assert.AreEqual(depth, hierarchy.HierarchyDepth);
            Assert.IsTrue(hierarchy.ShouldShowBackButton(false, false, true, false, false), $"Back button must appear at depth {depth}.");
            Assert.IsTrue(hierarchy.CanGoBackHierarchically(true, false, true));
        }

        // Internal WebView navigation inside trailer YouTube page adds WebView history
        Assert.IsTrue(hierarchy.ShouldShowBackButton(false, false, true, webViewCanGoBack: true, false));
        Assert.IsTrue(hierarchy.CanGoBackHierarchically(true, webViewCanGoBack: true, frameCanGoBack: true));

        // Unwind Frame steps (4 -> 3 -> 2 -> 1) cleanly keeping Back visible until depth == 0
        for (int depth = 3; depth >= 1; depth--)
        {
            stackDepth--;
            hierarchy.OnNavigated(isBackOrForwardHistoryStep: true, stackDepth);
            Assert.AreEqual(depth, hierarchy.HierarchyDepth);
            Assert.IsTrue(hierarchy.ShouldShowBackButton(false, false, true, false, false), $"Back button must remain visible while unwinding depth {depth}.");
        }

        // Final step (1 -> 0) returns to root hub page and hides Back button again
        stackDepth--;
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: true, stackDepth);
        Assert.AreEqual(0, hierarchy.HierarchyDepth);
        Assert.IsFalse(hierarchy.ShouldShowBackButton(false, false, true, false, false));
        Assert.IsFalse(hierarchy.CanGoBackHierarchically(true, false, frameCanGoBack: stackDepth > 0));

        // Forward navigation restores depth 1 cleanly
        stackDepth++;
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: true, stackDepth);
        Assert.AreEqual(1, hierarchy.HierarchyDepth);
        Assert.IsTrue(hierarchy.ShouldShowBackButton(false, false, true, false, false));
    }

    [TestMethod]
    public void StreamingHierarchy_MidChainNavBarSwitch_ResetsDepth_AndWebViewBackTogglesOnHub()
    {
        var hierarchy = new StreamingNavigationHierarchy();
        hierarchy.MarkPendingRootNavigation();
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, 1);

        // Drill 2 levels deep
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, 2);
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, 3);
        Assert.AreEqual(2, hierarchy.HierarchyDepth);

        // User picks YouTube or Sports from Nav Bar mid-chain -> resets depth to 0 immediately
        hierarchy.MarkPendingRootNavigation();
        hierarchy.OnNavigated(isBackOrForwardHistoryStep: false, 4);
        Assert.AreEqual(0, hierarchy.HierarchyDepth);
        Assert.IsFalse(hierarchy.ShouldShowBackButton(false, false, true, webViewCanGoBack: false, false));

        // Clicking a video inside YouTube/Twitch WebView turns Back on; returning to WebView home turns it off
        Assert.IsTrue(hierarchy.ShouldShowBackButton(false, false, true, webViewCanGoBack: true, false));
        Assert.IsTrue(hierarchy.CanGoBackHierarchically(true, webViewCanGoBack: true, frameCanGoBack: true));
        Assert.IsFalse(hierarchy.ShouldShowBackButton(false, false, true, webViewCanGoBack: false, false));
    }

    [TestMethod]
    public void Verify_HierarchicalStreamingBack_MainWindowAndSubPagesWiring()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";
        var navCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        var mainCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        var navSvcCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Services", "NavigationService.cs"));
        var musicDetailsCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingMusicDetailsPage.xaml.cs"));

        Assert.IsTrue(
            navCs.Contains("internal bool ShouldShowNavigationBackButton()") &&
            navCs.Contains("StreamingNavigationHierarchy") &&
            navCs.Contains("bool isRootNavSwitch = false") &&
            navCs.Contains("ContentFrame.Content is StreamingMusicDetailsPage"),
            "MainWindow.Navigation.cs must wire StreamingNavigationHierarchy, differentiate nav-bar switches, and recognize StreamingMusicDetailsPage.");

        Assert.IsTrue(
            navSvcCs.Contains("MarkPendingRootNavigation()") &&
            navSvcCs.Contains("ClearPendingRootNavigation()"),
            "NavigationService must mark top-level nav switches as hierarchical roots.");

        Assert.IsTrue(
            mainCs.Contains("bool isStreaming = NavigationService.IsStreamingSection(ContentFrame?.CurrentSourcePageType, ContentFrame?.Content);") &&
            mainCs.Contains("UpdateBackButtonState();"),
            "ForceRefreshNavigationViewLayout must preserve Streaming LeftCompact mode and refresh Back button visibility.");

        Assert.IsTrue(
            musicDetailsCs.Contains("Frame.BackStack.Any(entry => entry.SourcePageType == typeof(StreamingMusicPage))"),
            "StreamingMusicDetailsPage credit clicks must unwind multi-level detail stacks cleanly back to StreamingMusicPage.");
    }

    [TestMethod]
    public void Verify_TwitchAndYouTube_FullFillParity_And_NoPaneLeakOnSwitch()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var twitchXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingTwitchPage.xaml"));
        var ytXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingYouTubePage.xaml"));
        var twitchCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingTwitchPage.xaml.cs"));
        var ytCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingYouTubePage.xaml.cs"));
        var helperCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Helpers", "StreamingWebViewHelper.cs"));
        var mainCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        var navCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        var navSvcCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Services", "NavigationService.cs"));

        // 1. Twitch and YouTube preserve full-bleed PageContent bounds and SizeChanged WebView relayout.
        //    Twitch is now a dual-mode Native/Web page (Lumex-style Loaded/Unloaded + NavigationCacheMode.Enabled with repeater detachment and full WebView2 disposal on leave).
        Assert.IsTrue(
            twitchXaml.Contains("Loaded=\"OnPageLoaded\"") &&
            twitchXaml.Contains("Unloaded=\"OnPageUnloaded\"") &&
            twitchCs.Contains("LumenPageSceneHost") &&
            twitchCs.Contains("DetachRepeaters()"),
            "Dual-mode StreamingTwitchPage must attach/detach LumenPageSceneHost and repeaters across Loaded/Unloaded like LumexPage.");
        Assert.IsTrue(
            twitchXaml.Contains("Margin=\"0,48,0,0\"") &&
            ytXaml.Contains("Margin=\"0,48,0,0\"") &&
            twitchXaml.Contains("SizeChanged=\"OnWebViewContainerSizeChanged\"") &&
            ytXaml.Contains("SizeChanged=\"OnWebViewContainerSizeChanged\""),
            "Twitch and YouTube must share identical full-fill PageContent bounds and SizeChanged WebView relayout.");

        // 2. Twitch and YouTube both cache their Native XAML shell while fully disposing WebView2/EmbedPlayer on leave.
        //    Both share WebView2 environment creation, SPA cancellation handling, and conditional fullscreen exit.
        bool sharedHelperContracts = helperCs.Contains("StreamingWebViewHelper.GetOrCreateEnvironmentAsync") &&
                                     helperCs.Contains("StreamingWebViewHelper.IsBenignNavigationCancellation") &&
                                     helperCs.Contains("StreamingWebViewHelper.ShouldExitFullscreenOnDispose()");
        bool twitchUsesSharedWebHost = twitchCs.Contains("new StreamingWebViewHost(") && sharedHelperContracts;
        bool ytUsesSharedWebHost = ytCs.Contains("new StreamingWebViewHost(") && sharedHelperContracts;
        Assert.IsTrue(
            twitchCs.Contains("NavigationCacheMode = NavigationCacheMode.Enabled;") &&
            twitchCs.Contains("DisposeWebView();") &&
            twitchCs.Contains("EmbedPlayer.DisposePlayer();") &&
            ytCs.Contains("NavigationCacheMode = NavigationCacheMode.Enabled;") &&
            ytCs.Contains("WatchEmbedPlayer.DisposePlayer();") &&
            ytCs.Contains("DetachRepeaters();") &&
            (twitchCs.Contains("StreamingWebViewHelper.GetOrCreateEnvironmentAsync()") || twitchUsesSharedWebHost) &&
            (ytCs.Contains("StreamingWebViewHelper.GetOrCreateEnvironmentAsync()") || ytUsesSharedWebHost) &&
            (twitchCs.Contains("StreamingWebViewHelper.IsBenignNavigationCancellation") || twitchUsesSharedWebHost) &&
            (ytCs.Contains("StreamingWebViewHelper.IsBenignNavigationCancellation") || ytUsesSharedWebHost) &&
            (twitchCs.Contains("StreamingWebViewHelper.ShouldExitFullscreenOnDispose()") || twitchUsesSharedWebHost) &&
            (ytCs.Contains("StreamingWebViewHelper.ShouldExitFullscreenOnDispose()") || ytUsesSharedWebHost),
            "Twitch and YouTube must share cached WebView2 environment creation, SPA cancellation handling, and conditional fullscreen exit while tearing down WebView2 on leave.");

        Assert.IsTrue(
            helperCs.Contains("IsStatusBarEnabled = false") &&
            helperCs.Contains("ShouldExitFullscreenOnDispose"),
            "StreamingWebViewHelper must disable status-bar chrome and expose conditional fullscreen check.");

        // 3. Switching Twitch <-> YouTube must never force NavigationView into Left / IsPaneOpen = true when in Streaming
        Assert.IsTrue(
            mainCs.Contains("bool wasStreamingFullScreen = _isStreamingFullScreen;") &&
            mainCs.Contains("else if (flag3 && wasStreamingFullScreen)") &&
            mainCs.Contains("RootNavigationView.PaneDisplayMode = isStreaming") &&
            navSvcCs.Contains("bool isStreaming = IsStreamingSection(pageType);") &&
            navCs.Contains("RootNavigationView.PaneDisplayMode != NavigationViewPaneDisplayMode.Left"),
            "Fullscreen restoration, NavigationService, and OnContentFrameNavigated must preserve LeftCompact and avoid leaking an open 256px drawer on Twitch <-> YouTube switches.");
    }

    [TestMethod]
    public void Verify_TwitchNavIcons_FillBrandColorWhenActive_MatchingYouTube()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var mainXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml"));
        var mainCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        var navCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        var helperCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Helpers", "StreamingWebViewHelper.cs"));

        // Both Twitch navigation icons use PathIcon sized 16x11 (2.5px vertical margin => 16x16 IconBox parity) with TwitchBrandBrush
        Assert.IsTrue(
            mainXaml.Contains("x:Name=\"FlyoutTwitchNavIcon\"") &&
            mainXaml.Contains("x:Name=\"StreamTwitchNavIcon\"") &&
            !mainXaml.Contains("x:Name=\"StreamTwitchNavIcon\"\r\n                                    Glyph=") &&
            mainXaml.Contains("Foreground=\"{StaticResource TwitchBrandBrush}\""),
            "MainWindow.xaml must declare StreamTwitchNavIcon and FlyoutTwitchNavIcon as PathIcons styled with TwitchBrandBrush.");

        // Helper provides EvenOdd outline (inactive) vs solid brand-filled (active) controller geometry
        Assert.IsTrue(
            helperCs.Contains("UpdateTwitchControllerIcon(") &&
            helperCs.Contains("CreateTwitchControllerGeometry(bool isFilled)") &&
            helperCs.Contains("FillRule.EvenOdd") &&
            helperCs.Contains("if (!isFilled)"),
            "StreamingWebViewHelper must provide both outline and solid brand-filled EvenOdd controller geometries.");

        // Both UpdateNavIconsState and UpdateStreamingFlyoutSelection invoke ApplyTwitchNavIcons instead of static outline glyph,
        // and pointer press animation supports IconElement (covering both FontIcon and PathIcon).
        Assert.IsTrue(
            mainCs.Contains("ApplyTwitchNavIcons(isStreamTwitch, twitchBrandBrush, includeStreamNavIcon: true);") &&
            navCs.Contains("ApplyTwitchNavIcons(flag5, twitchBrandBrush, includeStreamNavIcon: false);") &&
            mainCs.Contains("is IconElement { RenderTransform: CompositeTransform renderTransform }") &&
            !mainCs.Contains("StreamTwitchNavIcon.Glyph =") &&
            !mainCs.Contains("FlyoutTwitchNavIcon.Glyph =") &&
            !navCs.Contains("FlyoutTwitchNavIcon.Glyph ="),
            "MainWindow must toggle Twitch nav/flyout icons between outline and solid brand-filled geometry without locking them to an outline glyph.");
    }

    [TestMethod]
    public void Verify_NetflixAndPrimeVideo_TabsAndNavIcons_FullParity()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var netflixXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingNetflixPage.xaml"));
        var primeXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingPrimeVideoPage.xaml"));
        var netflixCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingNetflixPage.xaml.cs"));
        var primeCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingPrimeVideoPage.xaml.cs"));
        var mainXaml = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.xaml"));
        var navCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "MainWindow.Navigation.cs"));

        Assert.IsTrue(
            netflixXaml.Contains("Margin=\"0,48,0,0\"") &&
            primeXaml.Contains("Margin=\"0,48,0,0\"") &&
            netflixXaml.Contains("SizeChanged=\"OnWebViewContainerSizeChanged\"") &&
            primeXaml.Contains("SizeChanged=\"OnWebViewContainerSizeChanged\"") &&
            !netflixXaml.Contains("GlassHost") &&
            !primeXaml.Contains("GlassHost"),
            "Netflix and Prime Video pages must use full-bleed Margin=0,48,0,0 WebView layout without GlassHost.");

        Assert.IsTrue(
            netflixCs.Contains("IStreamingWebViewPage") &&
            primeCs.Contains("IStreamingWebViewPage") &&
            netflixCs.Contains("StreamingWebViewHost") &&
            primeCs.Contains("StreamingWebViewHost"),
            "Netflix and Prime Video pages must implement IStreamingWebViewPage via shared StreamingWebViewHost.");

        Assert.IsTrue(
            mainXaml.Contains("x:Name=\"FlyoutStreamNetflixBtn\"") &&
            mainXaml.Contains("x:Name=\"FlyoutStreamPrimeVideoBtn\"") &&
            mainXaml.Contains("x:Name=\"StreamNetflixNavIcon\"") &&
            mainXaml.Contains("x:Name=\"StreamPrimeVideoNavIcon\"") &&
            navCs.Contains("NavigateToNetflix") &&
            navCs.Contains("NavigateToPrimeVideo"),
            "MainWindow XAML and navigation must wire Netflix and Prime Video tabs cleanly in both sidebar and compact flyout.");
    }

    [TestMethod]
    [DataRow(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/146.0.0.0 Safari/537.36 Edg/146.0.0.0",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/146.0.0.0 Safari/537.36")]
    [DataRow(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/146.0.0.0 EdgW/1.0 Safari/537.36",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/146.0.0.0 Safari/537.36")]
    [DataRow("", "")]
    [DataRow("   ", "")]
    [DataRow(null, "")]
    public void BuildChromeDesktopUserAgent_StripsEdgeTokensCleanly(string? input, string expected)
    {
        Assert.AreEqual(expected, StreamingWebViewHelper.BuildChromeDesktopUserAgent(input));
    }

    [TestMethod]
    [DataRow("netflix.com", true)]
    [DataRow("www.netflix.com", true)]
    [DataRow("help.netflix.com", true)]
    [DataRow("evilnetflix.com", false)]
    [DataRow("primevideo.com", false)]
    [DataRow(null, false)]
    [DataRow("", false)]
    public void IsNetflixHost_ValidatesDomainsStrictly(string? host, bool expected)
    {
        Assert.AreEqual(expected, StreamingWebViewHelper.IsNetflixHost(host));
    }

    [TestMethod]
    public void BuildNetflixEnvironmentArguments_EnablesPlayReadyWhenHealthy_AndDisablesOnFailure()
    {
        Assert.IsNull(StreamingWebViewHelper.BuildNetflixEnvironmentArguments(playReadyAvailable: true));

        string? fallbackArgs = StreamingWebViewHelper.BuildNetflixEnvironmentArguments(playReadyAvailable: false);
        Assert.IsNotNull(fallbackArgs);
        StringAssert.Contains(
            fallbackArgs,
            "--disable-features=msPlayReadyWin10,HardwareSecureDecryption,HardwareSecureDecryptionExperiment");
    }

    [TestMethod]
    public void BuildNetflixCompatibilityScript_MatchesPlayReadyVsWidevineModes()
    {
        string playReadyScript = StreamingWebViewHelper.BuildNetflixCompatibilityScript(useWidevineFallback: false);
        StringAssert.Contains(playReadyScript, "const useWidevineFallback = false;");
        StringAssert.Contains(playReadyScript, "b.brand.indexOf('WebView2') === -1");
        StringAssert.Contains(playReadyScript, "if (!useWidevineFallback)");

        string widevineScript = StreamingWebViewHelper.BuildNetflixCompatibilityScript(useWidevineFallback: true);
        StringAssert.Contains(widevineScript, "const useWidevineFallback = true;");
        StringAssert.Contains(widevineScript, "com.microsoft.playready");
        StringAssert.Contains(widevineScript, "navigator.mediaCapabilities.decodingInfo");
        StringAssert.Contains(widevineScript, "com.widevine.alpha");
        StringAssert.Contains(widevineScript, "SW_SECURE_DECODE");
    }

    [TestMethod]
    [DataRow("""{"sl3000":true,"sl2000":true}""", true, true)]
    [DataRow("""{"sl3000":false,"sl2000":true}""", true, false)]
    [DataRow("""{"sl3000":false,"sl2000":false}""", false, false)]
    [DataRow(null, false, false)]
    [DataRow("not-json", false, false)]
    public void ParsePlayReadyProbeResult_EvaluatesBrokerAndSl3000Cleanly(
        string? json,
        bool expectedAvailable,
        bool expectedSl3000)
    {
        var (available, sl3000) = StreamingWebViewHelper.ParsePlayReadyProbeResult(json);
        Assert.AreEqual(expectedAvailable, available);
        Assert.AreEqual(expectedSl3000, sl3000);
    }

    [TestMethod]
    public void PlayReadyProbeCache_RoundTripsAndInvalidatesOnVersionChange()
    {
        string tempDir = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "lumiere_pr_cache_" + System.Guid.NewGuid().ToString("N"));
        string cachePath = System.IO.Path.Combine(tempDir, "playready-probe.json");
        try
        {
            Assert.IsFalse(StreamingWebViewHelper.TryReadPlayReadyProbeCache(
                cachePath, "158.0.4370.61", "10.0.26300.0", out _));

            StreamingWebViewHelper.WritePlayReadyProbeCache(
                cachePath, "158.0.4370.61", "10.0.26300.0", playReadyAvailable: true, playReadySl3000Supported: true);

            Assert.IsTrue(StreamingWebViewHelper.TryReadPlayReadyProbeCache(
                cachePath, "158.0.4370.61", "10.0.26300.0", out bool available));
            Assert.IsTrue(available);

            // Runtime upgrade or OS change must invalidate cached probe so PlayReady can be re-evaluated.
            Assert.IsFalse(StreamingWebViewHelper.TryReadPlayReadyProbeCache(
                cachePath, "158.0.4370.62", "10.0.26300.0", out _));
            Assert.IsFalse(StreamingWebViewHelper.TryReadPlayReadyProbeCache(
                cachePath, "158.0.4370.61", "10.0.26400.0", out _));
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void Verify_Netflix_UsesIsolatedAdaptiveEnvironment_WithoutAlteringPrimeVideo()
    {
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var netflixCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingNetflixPage.xaml.cs"));
        var primeCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Pages", "StreamingPrimeVideoPage.xaml.cs"));
        var helperCs = System.IO.File.ReadAllText(System.IO.Path.Combine(projectRoot, "Helpers", "StreamingWebViewHelper.cs"));

        Assert.IsTrue(
            netflixCs.Contains("StreamingWebViewHelper.GetOrCreateNetflixEnvironmentAsync") &&
            netflixCs.Contains("StreamingWebViewHelper.ConfigureNetflixCoreWebView2Async"),
            "StreamingNetflixPage must opt into the dedicated Netflix environment and compatibility setup.");

        Assert.IsFalse(
            primeCs.Contains("GetOrCreateNetflixEnvironmentAsync") ||
            primeCs.Contains("ConfigureNetflixCoreWebView2Async"),
            "StreamingPrimeVideoPage must continue using the shared WebView2Data environment untouched.");

        Assert.IsTrue(
            helperCs.Contains("WebView2NetflixData") &&
            helperCs.Contains("ProbePlayReadySupportAsync") &&
            helperCs.Contains("BuildNetflixEnvironmentArguments") &&
            helperCs.Contains("ClearVirtualHostNameToFolderMapping") &&
            helperCs.Contains("EnableTrackingPrevention = false") &&
            helperCs.Contains("AddScriptToExecuteOnDocumentCreatedAsync"),
            "StreamingWebViewHelper must isolate Netflix in WebView2NetflixData, probe PlayReady support without disabling healthy runtimes, clean up temporary probe hosts, and preserve Widevine fallback.");
    }

    [TestMethod]
    public void ShouldSkipFluentPageTopPadding_ExcludesAllWebViewPagesAndVideoPage()
    {
        Assert.IsTrue(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.StreamingYouTubePage)));
        Assert.IsTrue(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.StreamingTwitchPage)));
        Assert.IsTrue(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.StreamingNetflixPage)));
        Assert.IsTrue(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.StreamingPrimeVideoPage)));
        Assert.IsTrue(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.VideoPage)));
        Assert.IsFalse(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.HomePage)));
        Assert.IsFalse(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(
            typeof(LumiereMediaPlayer.Pages.StreamingMoviesPage)));
        Assert.IsFalse(LumiereMediaPlayer.Services.Theme.WindowBackdropManager.ShouldSkipFluentPageTopPadding(null));
    }

    [TestMethod]
    public void ShouldCenterCollapsedRailIcons_CentersBothWindowedAndMaximizedCollapsedRails()
    {
        // Windowed collapsed rail (LeftCompact) and maximized ("fullscreen") collapsed rail (Left)
        Assert.IsTrue(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: false,
            isPaneVisible: true,
            isCompactOrLeftPaneMode: true,
            isMinimalDisplayMode: false,
            viewportHeight: 900.0,
            contentHeight: 350.0));

        // Open pane must remain top-aligned
        Assert.IsFalse(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: true,
            isPaneVisible: true,
            isCompactOrLeftPaneMode: true,
            isMinimalDisplayMode: false,
            viewportHeight: 900.0,
            contentHeight: 350.0));

        // Minimal / hidden pane or overflowing scroll viewport must not center
        Assert.IsFalse(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: false,
            isPaneVisible: true,
            isCompactOrLeftPaneMode: false,
            isMinimalDisplayMode: true,
            viewportHeight: 680.0,
            contentHeight: 350.0));

        Assert.IsFalse(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: false,
            isPaneVisible: true,
            isCompactOrLeftPaneMode: true,
            isMinimalDisplayMode: true,
            viewportHeight: 680.0,
            contentHeight: 350.0));

        Assert.IsFalse(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: false,
            isPaneVisible: false,
            isCompactOrLeftPaneMode: true,
            isMinimalDisplayMode: false,
            viewportHeight: 900.0,
            contentHeight: 350.0));

        Assert.IsFalse(NavigationService.ShouldCenterCollapsedRailIcons(
            isPaneOpen: false,
            isPaneVisible: true,
            isCompactOrLeftPaneMode: true,
            isMinimalDisplayMode: false,
            viewportHeight: 352.0,
            contentHeight: 350.0));

        // Regression check that MainWindow enables centering for both LeftCompact and Left rails and preserves _isNavPaneExpanded
        var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var mainCs = System.IO.File.ReadAllText(System.IO.Path.Combine(dir?.FullName ?? "", "MainWindow.xaml.cs"));
        Assert.IsTrue(
            mainCs.Contains("RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftCompact ||") &&
            mainCs.Contains("RootNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.Left") &&
            mainCs.Contains("NavigationService.ShouldCenterCollapsedRailIcons("),
            "UpdateCollapsedRailIconAlignment must handle both LeftCompact and maximized Left collapsed rails via ShouldCenterCollapsedRailIcons.");
        Assert.IsTrue(
            mainCs.Contains("RootNavigationView.IsPaneOpen != _isNavPaneExpanded") &&
            mainCs.Contains("RootNavigationView.IsPaneOpen = _isNavPaneExpanded;"),
            "Maximized responsive/refresh layout paths must preserve collapsed _isNavPaneExpanded state.");
    }
}
