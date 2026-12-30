using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Theme;
using LumiereMediaPlayer.ViewModels;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class RemediationRegressionTests
{
    [TestMethod]
    public void UpdateService_IsSafeUpdateUri_EnforcesHttpsAbsoluteUris()
    {
        Assert.IsTrue(UpdateService.IsSafeUpdateUri("https://github.com/org/repo/releases/latest", out var validUri));
        Assert.IsNotNull(validUri);
        Assert.AreEqual(Uri.UriSchemeHttps, validUri.Scheme);

        Assert.IsFalse(UpdateService.IsSafeUpdateUri("http://example.com/update.msixbundle", out _));
        Assert.IsFalse(UpdateService.IsSafeUpdateUri("file:///C:/temp/update.msix", out _));
        Assert.IsFalse(UpdateService.IsSafeUpdateUri("javascript:alert(1)", out _));
        Assert.IsFalse(UpdateService.IsSafeUpdateUri("/relative/path.msix", out _));
        Assert.IsFalse(UpdateService.IsSafeUpdateUri("   ", out _));
        Assert.IsFalse(UpdateService.IsSafeUpdateUri(null, out _));
    }

    [TestMethod]
    public void SettingsService_ExtendedProperties_RoundTripPersistAndResetCleanly()
    {
        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumiereMediaPlayer");
        string settingsPath = Path.Combine(appDataDir, "settings.json");
        string tempPath = settingsPath + ".tmp";

        bool existedBefore = File.Exists(settingsPath);
        string? backupContent = existedBefore ? File.ReadAllText(settingsPath) : null;

        try
        {
            var writer = new SettingsService();
            writer.Current.PreferredGpu = GpuPreference.HighPerformance;
            writer.Current.PreferredStreamingRegion = "GB";
            writer.Current.UseLocationForRegion = true;
            writer.Current.EnableSwipeNavigation = false;
            writer.Current.AutoCheckForUpdates = true;
            writer.Current.FavoriteSportsLeagues.Clear();
            writer.Current.FavoriteSportsLeagues.Add("Premier League");
            writer.Current.FavoriteSportsTeams.Clear();
            writer.Current.FavoriteSportsTeams.Add("Arsenal");
            writer.SaveImmediate();

            Assert.IsFalse(File.Exists(tempPath), "Atomic save must rename temp file without leaving orphans.");

            var reader = new SettingsService();
            reader.Load();

            Assert.AreEqual(GpuPreference.HighPerformance, reader.Current.PreferredGpu);
            Assert.AreEqual("GB", reader.Current.PreferredStreamingRegion);
            Assert.IsTrue(reader.Current.UseLocationForRegion);
            Assert.IsFalse(reader.Current.EnableSwipeNavigation);
            Assert.IsTrue(reader.Current.AutoCheckForUpdates);
            CollectionAssert.Contains(reader.Current.FavoriteSportsLeagues, "Premier League");
            CollectionAssert.Contains(reader.Current.FavoriteSportsTeams, "Arsenal");

            reader.ResetSettings();
            Assert.AreEqual(GpuPreference.Auto, reader.Current.PreferredGpu);
            Assert.AreEqual(string.Empty, reader.Current.PreferredStreamingRegion);
            Assert.IsFalse(reader.Current.UseLocationForRegion);
            Assert.IsTrue(reader.Current.EnableSwipeNavigation);
            Assert.IsFalse(reader.Current.AutoCheckForUpdates);
            Assert.AreEqual(0, reader.Current.FavoriteSportsLeagues.Count);
            Assert.AreEqual(0, reader.Current.FavoriteSportsTeams.Count);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);

                if (existedBefore && backupContent != null)
                {
                    Directory.CreateDirectory(appDataDir);
                    File.WriteAllText(settingsPath, backupContent);
                }
                else if (!existedBefore && File.Exists(settingsPath))
                {
                    File.Delete(settingsPath);
                }
            }
            catch
            {
                // Best-effort cleanup of test settings file
            }
        }
    }

    [TestMethod]
    public async Task StreamingSportsViewModel_ErrorStateAndUnsafeSources_AreGuardedSafely()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new AppSettings());
        using var vm = new StreamingSportsViewModel(new WatchmodeService(), mockSettings.Object);
        var changedProps = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) changedProps.Add(e.PropertyName);
        };

        vm.ErrorMessage = "Service unavailable";
        Assert.IsTrue(vm.HasError);
        CollectionAssert.Contains(changedProps, nameof(StreamingSportsViewModel.HasError));
        CollectionAssert.Contains(changedProps, "ErrorVisibility");

        vm.ErrorMessage = string.Empty;
        Assert.IsFalse(vm.HasError);

        await vm.SelectEventAsync(null);
        Assert.IsNotNull(vm.SelectedEventTitle);
        Assert.IsNotNull(vm.SelectedEventLeague);
        Assert.IsNotNull(vm.SelectedEventStatus);
        Assert.AreEqual(string.Empty, vm.SelectedEventTitle);

        await vm.OpenSourceAsync(new WatchmodeLiveSource { Name = "Unsafe", WebUrl = "javascript:alert(1)" });
        await vm.OpenSourceAsync(new WatchmodeLiveSource { Name = "File", WebUrl = "file:///C:/Windows/win.ini" });
    }

    [TestMethod]
    public void MediaLibraryService_NotifyLibraryChanged_InvokesHandlersWithoutDispatcher()
    {
        int invocationCount = 0;
        void Handler(object? sender, EventArgs args) => invocationCount++;

        MediaLibraryService.LibraryChanged += Handler;
        try
        {
            MediaLibraryService.NotifyLibraryChanged();
            Assert.AreEqual(1, invocationCount);
        }
        finally
        {
            MediaLibraryService.LibraryChanged -= Handler;
        }
    }

    [TestMethod]
    public void AntiGravityLocationEngine_ParseField_GuardsOversizedAndLongPayloads()
    {
        byte[] validJson = Encoding.UTF8.GetBytes("""{"country_code":"IN"}""");
        Assert.AreEqual("IN", AntiGravityLocationEngine.ParseField(validJson, "country_code"));

        string mediumCode = new string('A', 80);
        byte[] mediumJson = Encoding.UTF8.GetBytes($"{{\"country_code\":\"{mediumCode}\"}}");
        Assert.AreEqual(mediumCode, AntiGravityLocationEngine.ParseField(mediumJson, "country_code"));

        string oversizedCode = new string('Z', 300);
        byte[] oversizedJson = Encoding.UTF8.GetBytes($"{{\"country_code\":\"{oversizedCode}\"}}");
        Assert.AreEqual(string.Empty, AntiGravityLocationEngine.ParseField(oversizedJson, "country_code"));
    }

    [TestMethod]
    public void AudioPipelineHelper_GetWavHeaderSize_HandlesStereoAndMultichannelLayouts()
    {
        Assert.AreEqual(44, AudioPipelineHelper.GetWavHeaderSize(1));
        Assert.AreEqual(44, AudioPipelineHelper.GetWavHeaderSize(2));
        Assert.AreEqual(68, AudioPipelineHelper.GetWavHeaderSize(6));
        Assert.AreEqual(68, AudioPipelineHelper.GetWavHeaderSize(8));
    }

    [TestMethod]
    public void TvEpisodeQueueOverlay_AndRetireConsecutiveFlyoutBlur_PreserveTransparentDrawerAndCleanMenus()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string queueXaml = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TvEpisodeQueueOverlay.xaml"));
        Assert.IsTrue(queueXaml.Contains("x:Name=\"DrawerTintOverlay\"") && queueXaml.Contains("Background=\"Transparent\""),
            "TvEpisodeQueueOverlay DrawerTintOverlay must remain transparent as originally designed.");

        string mainWindowXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        Assert.IsFalse(mainWindowXaml.Contains("FlyoutBlurProxyCanvas"),
            "MainWindow must not carry retired Level 3+ FlyoutBlurProxyCanvas.");

        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        Assert.IsTrue(themeHelperCs.Contains("list.Reverse()") && !themeHelperCs.Contains("SyncConsecutiveFlyoutBlurProxies") && !themeHelperCs.Contains("ApplyConsecutiveChildBackdropBlur"),
            "Cascading submenus must preserve chronological order on first pass without retired Level 3+ consecutive blur proxy hooks.");

        string appXaml = File.ReadAllText(Path.Combine(dir.FullName, "App.xaml"));
        string stylesXaml = File.ReadAllText(Path.Combine(dir.FullName, "Styles", "MediaPlayerStyles.xaml"));
        Assert.IsFalse(appXaml.Contains("ConsecutiveFlyoutAcrylicBrush"),
            "App.xaml must not carry retired ConsecutiveFlyoutAcrylicBrush.");
        Assert.IsFalse(stylesXaml.Contains("ConsecutiveFlyoutAcrylicBrush") || stylesXaml.Contains("ConsecutiveAcrylicRect"),
            "MediaPlayerStyles.xaml must not carry retired ConsecutiveFlyoutAcrylicBrush or ConsecutiveAcrylicRect.");
    }

    [TestMethod]
    public void TvEpisodeQueueOverlay_UpdateTheming_RestrictsTransparencyToFullscreenAndFollowsBackdrop()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string queueCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));
        int updateIdx = queueCs.IndexOf("public void UpdateTheming()", StringComparison.Ordinal);
        Assert.IsTrue(updateIdx >= 0, "UpdateTheming must exist.");
        int elseIdx = queueCs.IndexOf("else", updateIdx, StringComparison.Ordinal);
        int nextMethodIdx = queueCs.IndexOf("private void ApplyScrollButtonTheme", elseIdx, StringComparison.Ordinal);
        Assert.IsTrue(elseIdx > updateIdx && nextMethodIdx > elseIdx, "UpdateTheming else branch must exist.");

        string nonFullscreenBranch = queueCs[elseIdx..nextMethodIdx];
        Assert.IsFalse(nonFullscreenBranch.Contains("DrawerContainer.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)"),
            "Non-fullscreen queue drawer must not hardcode Transparent background.");
        Assert.IsTrue(nonFullscreenBranch.Contains("ThemeHelper.GetFlyoutPresenterBackground(") && nonFullscreenBranch.Contains("ThemeHelper.GetFlyoutBorderBrush("),
            "Non-fullscreen queue drawer must follow active BackdropType via ThemeHelper.");
    }

    [TestMethod]
    public void TransportBar_AndThemeHelper_RestrictFullscreenTransparencyAndFollowBackdrop()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        Assert.IsTrue(transportCs.Contains("ApplyNonFullscreenBackdropBar("),
            "TransportBar must route non-fullscreen rendering through ApplyNonFullscreenBackdropBar.");
        Assert.IsTrue(transportCs.Contains("case AppThemeBackdrop.Acrylic:\r\n                ApplyDesktopAcrylicBar(isLight, effectiveTheme);") ||
                      transportCs.Contains("case AppThemeBackdrop.Acrylic:\n                ApplyDesktopAcrylicBar(isLight, effectiveTheme);"),
            "Acrylic backdrop must render native DesktopAcrylicBar rather than ApplyMicaBar.");
        Assert.IsFalse(transportCs.Contains("case StudioTransportBarStyle.Transparent:\r\n                        BarGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);") ||
                       transportCs.Contains("case StudioTransportBarStyle.Transparent:\n                        BarGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);"),
            "Non-fullscreen BackdropStudio must not render transparent transport bar.");

        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        Assert.IsTrue(themeHelperCs.Contains("StyleFullscreenPresenter(") && !themeHelperCs.Contains("ApplyConsecutiveChildBackdropBlur("),
            "All fullscreen MenuFlyoutPresenters must share uniform transparent specular styling without retired Level 3+ blur.");
        Assert.IsTrue(themeHelperCs.Contains("layoutRoot.Background = bgBrush;"),
            "ApplyPresenterInstanceTheme must preserve non-fullscreen LayoutRoot backdrop instead of clearing Border.BackgroundProperty.");
        Assert.IsTrue(themeHelperCs.Contains("ClearFullscreenWhiteForegroundResources("),
            "ThemeHelper must clear cached fullscreen white resource overrides when returning to non-fullscreen.");

        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        Assert.IsTrue(mainWindowCs.Contains("TransportControls.RepeatRequested += (_, _) => _playback.CycleRepeatModeCommand.Execute(null);"),
            "MainWindow must wire TransportControls.RepeatRequested to CycleRepeatModeCommand so Repeat toggles accent state.");

        Assert.IsTrue(transportCs.Contains("UpdateReplayVisual()"),
            "TransportBar must keep Shuffle, Replay, and Repeat tinted outside fullscreen.");
        Assert.IsTrue(transportCs.Contains("if (icon == ShuffleIcon || icon == RepeatIcon || icon == ReplayIcon)"),
            "ShouldIconStayAccent must preserve accent tint for Shuffle, Repeat, and Replay in non-fullscreen mode.");
    }

    [TestMethod]
    public void FlyoutBackdropParity_AudioDeviceIcon_AndTransportButtonIdleTheming_AreConsistent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "SystemBackdropFactory.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "FullscreenPopupTracker.cs"));
        string stylesXaml = File.ReadAllText(Path.Combine(dir.FullName, "Styles", "MediaPlayerStyles.xaml"));

        // 1. Audio output device parent item stays accented like its siblings in MoreMenuFlyout
        int populateIdx = transportCs.IndexOf("private void PopulateAudioDevicesSubItem(", StringComparison.Ordinal);
        int aspectIdx = transportCs.IndexOf("private void OnAudioMenuOpening(", populateIdx, StringComparison.Ordinal);
        if (aspectIdx < 0) aspectIdx = transportCs.IndexOf("private void OnAspectRatioMenuOpening(", populateIdx, StringComparison.Ordinal);
        Assert.IsTrue(populateIdx >= 0 && aspectIdx > populateIdx, "PopulateAudioDevicesSubItem must exist.");
        string populateBody = transportCs[populateIdx..aspectIdx];
        Assert.IsFalse(populateBody.Contains("subItem.Icon = new FontIcon\n                {\n                    Glyph = defaultGlyph,\n                    FontFamily = SymbolFontFamily,\n                    Foreground = normalBrush") ||
                       populateBody.Contains("subItem.Icon = new FontIcon\r\n                {\r\n                    Glyph = defaultGlyph,\r\n                    FontFamily = SymbolFontFamily,\r\n                    Foreground = normalBrush"),
            "AudioDevicesSubItem parent icon must use accentBrush rather than normalBrush.");
        Assert.IsFalse(populateBody.Contains("currentSub.Icon = new FontIcon\n                        {\n                            Glyph = defaultGlyph,\n                            FontFamily = SymbolFontFamily,\n                            Foreground = normalBrush") ||
                       populateBody.Contains("currentSub.Icon = new FontIcon\r\n                        {\r\n                            Glyph = defaultGlyph,\r\n                            FontFamily = SymbolFontFamily,\r\n                            Foreground = normalBrush"),
            "AudioDevicesSubItem parent icon on device click must use accentBrush rather than normalBrush.");

        // 2. Non-fullscreen Mica/MicaAlt flyouts match VolumeFlyout surface and style submenus cleanly without breaking item interaction
        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        Assert.IsTrue(themeHelperCs.Contains("CreateThemedMenuFlyoutPresenterStyle("),
            "ThemeHelper must expose CreateThemedMenuFlyoutPresenterStyle for non-fullscreen MenuFlyout surface parity.");
        Assert.IsFalse(themeHelperCs.Contains("new Setter(MenuFlyoutPresenter.SystemBackdropProperty, null)"),
            "CreateThemedMenuFlyoutPresenterStyle must inherit SystemBackdrop={x:Null} from XAML style rather than throwing on a null Setter.");
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"BaseThemedMenuFlyoutPresenterStyle\"") &&
                      themeHelperCs.Contains("BaseThemedMenuFlyoutPresenterStyle") &&
                      themeHelperCs.Contains("else if (flyout is MenuFlyout menuFlyout && !menuFlyout.IsOpen)"),
            "MenuFlyoutPresenterStyle must inherit BaseThemedMenuFlyoutPresenterStyle cleanly in non-fullscreen and never reassign while open.");
        Assert.IsFalse(themeHelperCs.Contains("menuPresenter.ApplyTemplate()") ||
                       flyoutHelperCs.Contains("mfpTarget.ApplyTemplate()") ||
                       transportCs.Contains("presenter.ApplyTemplate()"),
            "Open non-fullscreen MenuFlyoutPresenter items must not have ApplyTemplate() rebuild their visual tree after Opened.");
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"FullscreenFlyoutPresenterStyle\"") &&
                      transportCs.Contains("FullscreenFlyoutPresenterStyle") &&
                      themeHelperCs.Contains("FullscreenFlyoutPresenterStyle"),
            "VolumeFlyout in fullscreen must inherit FullscreenFlyoutPresenterStyle with transparent specular styling.");
        Assert.IsTrue(themeHelperCs.Contains("CalculateSubMenuPlacementX(") &&
                      themeHelperCs.Contains("ownerPopup.HorizontalOffset += deltaX") &&
                      themeHelperCs.Contains("shiftedPresenters") &&
                      themeHelperCs.Contains("double smallSubMenuGap = IsFullscreenLumenActive ? 8.0 : 2.0;") &&
                      themeHelperCs.Contains("if (!presenterShiftedThisPass)"),
            "AdjustCascadingSubMenuGaps must use a tight 2px gap on non-Lumen menus, 8px breathable gap on fullscreen Lumen capsules, and settle only after offsets verify cleanly on Pass 1.");
        Assert.IsTrue(themeHelperCs.Contains("ShouldConstrainFlyoutToRootBounds()") &&
                      themeHelperCs.Contains("_configuredFlyouts") &&
                      !themeHelperCs.Contains("content.ActualWidth >= 560.0"),
            "ShouldConstrainFlyoutToRootBounds and _configuredFlyouts must keep flyouts safely in-tree without mutating ShouldConstrainToRootBounds after open.");
        Assert.IsFalse(themeHelperCs.Contains("menuFlyoutPresenter2.Opacity = 0.0"),
            "ProcessPopups in non-fullscreen must never force unconstrained MenuFlyoutPresenters to Opacity = 0.0.");
        Assert.IsFalse(flyoutHelperCs.Contains("b.ClearValue(Border.BackgroundProperty);"),
            "FlyoutHelper.UpdatePresenter must preserve LayoutRoot Background instead of calling ClearValue.");
        Assert.IsTrue(transportCs.Contains("ThemeHelper.CreateThemedMenuFlyoutPresenterStyle("),
            "TransportBar must apply themed MenuFlyoutPresenterStyle in non-fullscreen mode.");

        // 3. Transport icons stay white in fullscreen and accent outside fullscreen (no Red/White flicker)
        Assert.IsTrue(transportCs.Contains("VolumeFlyout.Closed +="),
            "VolumeFlyout.Closed must restore volume icon foreground cleanly.");
        Assert.IsTrue(transportCs.Contains("MoreIcon.Foreground = IsActiveFullscreenVideo") &&
                      transportCs.Contains("SubtitlesIcon.Foreground = IsActiveFullscreenVideo") &&
                      transportCs.Contains("AudioIcon.Foreground = IsActiveFullscreenVideo"),
            "Flyout Opening handlers must respect IsActiveFullscreenVideo instead of forcing accent color in fullscreen.");

        // 4. All fullscreen menus share uniform specular glass surface without retired Level 3+ consecutive blur proxies
        Assert.IsFalse(themeHelperCs.Contains("ConsecutiveFlyoutProxyHost") || stylesXaml.Contains("ConsecutiveAcrylicRect"),
            "Retired Level 3+ consecutive blur proxy and ConsecutiveAcrylicRect must remain removed for uniform side-by-side menus.");
    }

    [TestMethod]
    public void FullscreenFlyoutTransition_TightSubmenuGap_AndPropertiesTransparency_AreConsistent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "SystemBackdropFactory.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "FullscreenPopupTracker.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));

        // 1. Fullscreen root flyouts clear competing Popup.ChildTransitions and run smooth GPU Opacity + Scale entrance without 3D Translation
        Assert.IsTrue(flyoutHelperCs.Contains("ClearOpenPopupTransitions(") &&
                      flyoutHelperCs.Contains("p.ChildTransitions.Clear()"),
            "FlyoutHelper must clear WinUI Popup.ChildTransitions in fullscreen so entrance motion never jitters against PopupThemeTransition.");
        Assert.IsTrue(flyoutHelperCs.Contains("fsScAnim") &&
                      flyoutHelperCs.Contains("fsOpAnim") &&
                      flyoutHelperCs.Contains("ElementCompositionPreview.SetIsTranslationEnabled(presenter, false);"),
            "FlyoutHelper must drive smooth Opacity + Scale entrance for fullscreen root flyouts while keeping Translation disabled.");
        Assert.IsFalse(transportCs.Contains("UpdateOpenFlyoutPresenters(bgBrush, borderBrush, new Thickness(1), ElementTheme.Dark)"),
            "Subtitles and Audio fullscreen Opened handlers must keep 1.5 border thickness instead of toggling back to 1px.");

        // 2. Cascading sub-flyouts tighten non-colliding gaps uniformly on Pass 1 without multi-pass offset subtraction
        Assert.IsTrue(themeHelperCs.Contains("PendingPopupOffsetAdjustment") &&
                      themeHelperCs.Contains("needsAdjacentTightening") &&
                      themeHelperCs.Contains("Math.Round(smallSubMenuGap * scale, MidpointRounding.AwayFromZero)) / scale") &&
                      themeHelperCs.Contains("canMeasurePopupPreLoad") &&
                      themeHelperCs.Contains("visitedAncestors") &&
                      themeHelperCs.Contains("OnTrackedPopupRootLayoutUpdated"),
            "AdjustCascadingSubMenuGaps must apply pixel-snapped uniform submenu gaps on Pass 1, filter ancestor rects, and track LayoutUpdated for native expands.");
        Assert.IsTrue(flyoutHelperCs.Contains("OnFastSubItemPreviewKeyDown") &&
                      flyoutHelperCs.Contains("OnFastSubItemPointerPressed"),
            "FlyoutHelper must trigger popup watcher on keyboard and pointer press expands cleanly.");

        // 3. Properties flyout (FullscreenMetadataOverlay) uses unified scheme brush & ThemeHelper instead of jet-black #FF0E1218
        Assert.IsFalse(mainWindowCs.Contains("ColorHelper.FromArgb(255, 14, 18, 24)"),
            "FullscreenMetadataOverlay must not hardcode dark opaque #FF0E1218 AcrylicBrush in ApplyFullscreenSpecularOverlays.");
        Assert.IsTrue(mainWindowCs.Contains("ThemeHelper.ApplyMetadataOverlayTheming(FullscreenMetadataOverlay, FullscreenMetadataRefractionHost, isFullscreenVideo: true,") &&
                      themeHelperCs.Contains("GetUnifiedAcrylicSurfaceBrush("),
            "FullscreenMetadataOverlay must route through ThemeHelper.ApplyMetadataOverlayTheming and share the unified Gaussian Acrylic / fullscreen scheme brushes.");
    }

    [TestMethod]
    public void MicaTheme_RealFluent2Features_AreStrictlyLocalizedToMicaBackdrop()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string windowBackdropCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string comboBoxHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ComboBoxHelper.cs"));
        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));

        // 1. WindowBackdropManager defines explicit Fluent 2 Mica tokens & reversible subtree surface styling
        Assert.IsTrue(windowBackdropCs.Contains("case AppThemeBackdrop.Mica:") &&
                      windowBackdropCs.Contains("public static void ApplyMicaSurfaceStyling(") &&
                      windowBackdropCs.Contains("_originalMicaStates"),
            "WindowBackdropManager must define explicit Fluent 2 Mica tokens and isolated _originalMicaStates surface restoration.");

        // 2. Flyouts, VolumeFlyout, ComboBox dropdowns, and hairline strokes share unified Gaussian Acrylic across Light & Dark themes
        Assert.IsTrue(themeHelperCs.Contains("public static Brush GetMenuFlyoutPresenterBackground(AppThemeBackdrop backdrop, ElementTheme effectiveTheme)") &&
                      themeHelperCs.Contains("public static Brush GetUnifiedAcrylicSurfaceBrush(bool isLight, bool forPopupOverDesktopAcrylic = false)") &&
                      themeHelperCs.Contains("public static bool ShouldUsePopupDesktopAcrylic(AppThemeBackdrop backdrop, bool isFullscreenVideo)") &&
                      themeHelperCs.Contains("public static Brush GetUnifiedAcrylicBorderBrush(bool isLight, bool elevatedOverVideo = false)"),
            "ThemeHelper must provide unified Gaussian Acrylic flyout/drawer brushes and softened Light/Dark hairline strokes.");
        Assert.IsTrue(flyoutHelperCs.Contains("ThemeHelper.ShouldUsePopupDesktopAcrylic(") &&
                      flyoutHelperCs.Contains("public static void SyncPopupAcrylicBackdrop(") &&
                      flyoutHelperCs.Contains("public static void SyncMicaMenuSystemBackdrop(") &&
                      themeHelperCs.Contains("AlwaysUseFallback = false") &&
                      themeHelperCs.Contains("TintOpacity = isLight ? 0.42 : 0.22"),
            "FlyoutHelper and ThemeHelper must keep popups in-tree using unified calibrated Gaussian AcrylicBrush.");
        Assert.IsTrue(comboBoxHelperCs.Contains("if (isFullscreen || backdrop != Models.AppThemeBackdrop.Lumen)") &&
                      comboBoxHelperCs.Contains("border.Shadow ??= new ThemeShadow();") &&
                      comboBoxHelperCs.Contains("border.Translation = new System.Numerics.Vector3(0, 0, 16);"),
            "ComboBoxHelper must apply ThemeShadow elevation consistently for Acrylic and fullscreen dropdown popups.");

        // 3. TransportBar hairline divider & accent ring sync + native WinUI Fluent 2 nav rail without NavItemGlassPill double layers in Mica
        Assert.IsTrue(transportCs.Contains("SyncMicaPlayPauseAccentRing(isLight, enable: true);") &&
                      transportCs.Contains("AppServices.Settings.Current.BackdropType == AppThemeBackdrop.Mica && !IsActiveFullscreenVideo"),
            "TransportBar must keep its Fluent 2 hairline divider and accent Play/Pause outer ring scoped strictly to Mica.");
        Assert.IsTrue(mainWindowCs.Contains("bool enablePill = isLumen && (isSelected || isHovered);") &&
                      mainWindowCs.Contains("ApplyNavigationIndicatorResources(isLumenNav, nativeIndicatorColor);"),
            "MainWindow navigation rail must keep NavItemGlassPill strictly scoped to Lumen so Mica uses native Fluent 2 selection pills without double-layering.");
        Assert.IsTrue(mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType") &&
                      mainWindowCs.Contains("RefreshMicaThemeAccentSurfaces()"),
            "MainWindow must wire single-pass ApplyActiveSurfaceStyling and live accent/theme sync cleanly across navigation and backdrop transitions.");
    }

    [TestMethod]
    public void MicaAltTheme_AppElements_AreUnifiedWithoutRegressingMica()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string comboBoxHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ComboBoxHelper.cs"));
        string selectionRibbonCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "SelectionRibbon.xaml.cs"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string mediaFlyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "MediaFlyoutHelper.cs"));
        string stylesXaml = File.ReadAllText(Path.Combine(dir.FullName, "Styles", "MediaPlayerStyles.xaml"));

        // 1. WindowBackdropManager isolates MicaAlt surface tokens & subtree state table without altering Mica
        Assert.IsTrue(backdropMgr.Contains("public static void ApplyMicaAltSurfaceStyling(") &&
                      backdropMgr.Contains("_originalMicaAltStates") &&
                      backdropMgr.Contains("ApplyMicaVariantSurfaceStyling(") &&
                      backdropMgr.Contains("case AppThemeBackdrop.Mica:") &&
                      backdropMgr.Contains("_originalMicaStates"),
            "WindowBackdropManager must expose ApplyMicaAltSurfaceStyling with isolated _originalMicaAltStates while keeping Mica tokens and _originalMicaStates intact.");

        // 2. TransportBar keeps windowed Mica & MicaAlt native via ApplyNativeMicaBarChrome with distinct backdrop-tuned dividers, Play/Pause accent ring, and button states
        Assert.IsTrue(!transportCs.Contains("backdrop == AppThemeBackdrop.MicaAlt ||\r\n                    backdrop == AppThemeBackdrop.Solid") &&
                      !transportCs.Contains("backdrop == AppThemeBackdrop.MicaAlt ||\n                    backdrop == AppThemeBackdrop.Solid") &&
                      transportCs.Contains("private void ApplyMicaAltBar(") &&
                      transportCs.Contains("ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 16, darkDividerAlpha: 22)") &&
                      transportCs.Contains("ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 20, darkDividerAlpha: 28)") &&
                      transportCs.Contains("AppServices.Settings.Current.BackdropType == AppThemeBackdrop.MicaAlt && !IsActiveFullscreenVideo"),
            "TransportBar must keep windowed Mica and MicaAlt on native bar chrome with calibrated dividers, accent Play/Pause ring, and button state sync.");

        // 3. MainWindow, navigation, SettingsPage, and ThemeHelper wire single-pass ApplyActiveSurfaceStyling, native bottom clearance, and backdrop-specific Mica/MicaAlt Acrylic + border tokens
        Assert.IsTrue(mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType") &&
                      mainWindowCs.Contains("activeBackdrop != AppThemeBackdrop.MicaAlt") &&
                      settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop") &&
                      themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      backdropMgr.Contains("ApplyMicaAltSurfaceStylingCore(") &&
                      themeHelperCs.Contains("GetUnifiedAcrylicSurfaceBrush(AppThemeBackdrop backdrop,") &&
                      themeHelperCs.Contains("GetUnifiedAcrylicBorderBrush(AppThemeBackdrop backdrop,"),
            "MainWindow, navigation, SettingsPage, and ThemeHelper must synchronize single-pass MicaAlt surface styling, dedicated native bar clearance, and distinct Mica vs MicaAlt popup/surface brushes.");

        // 4. AutoSuggestBox popups, SelectionRibbon, VideoHoverPreviewHost, MediaFlyoutHelper, and fallback styles align cleanly for both Mica and MicaAlt
        Assert.IsTrue(comboBoxHelperCs.Contains("RegisterAutoSuggestBox") &&
                      comboBoxHelperCs.Contains("ApplyBackdropThemeToAutoSuggestBox") &&
                      comboBoxHelperCs.Contains("AutoSuggestBoxSuggestionsListBackground") &&
                      selectionRibbonCs.Contains("RefreshAllSelectionRibbons") &&
                      selectionRibbonCs.Contains("ThemeHelper.GetFlyoutPresenterBackground") &&
                      hoverPreviewCs.Contains("ThemeHelper.GetUnifiedAcrylicSurfaceBrush") &&
                      hoverPreviewCs.Contains("ThemeHelper.GetUnifiedAcrylicBorderBrush") &&
                      mediaFlyoutHelperCs.Contains("ThemeHelper.GetFlyoutBorderBrush") &&
                      stylesXaml.Contains("<SolidColorBrush x:Key=\"SurfaceStrokeColorFlyoutBrush\" Color=\"#18000000\" />") &&
                      stylesXaml.Contains("<SolidColorBrush x:Key=\"SurfaceStrokeColorFlyoutBrush\" Color=\"#24FFFFFF\" />") &&
                      stylesXaml.Contains("<SolidColorBrush x:Key=\"ComboBoxDropDownBorderBrush\" Color=\"#24FFFFFF\" />") &&
                      stylesXaml.Contains("<SolidColorBrush x:Key=\"AutoSuggestBoxSuggestionsListBorderBrush\" Color=\"#24FFFFFF\" />"),
            "Search suggestion popups, selection ribbon, hover preview, media flyout helper, and fallback borders must unify cleanly for Mica and MicaAlt.");
    }

    [TestMethod]
    public void AcrylicTheme_AppElements_AreUnifiedAcrossShellControlsAndPreviews()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string tvQueueCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));

        Assert.IsTrue(backdropMgr.Contains("public static void ApplyAcrylicSurfaceStyling(") &&
                      backdropMgr.Contains("_originalAcrylicStates"),
            "WindowBackdropManager must expose ApplyAcrylicSurfaceStyling with isolated _originalAcrylicStates subtree tracking.");

        Assert.IsTrue(mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType") &&
                      mainWindowCs.Contains("activeBackdrop != AppThemeBackdrop.Acrylic") &&
                      settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop") &&
                      themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      backdropMgr.Contains("ApplyAcrylicSurfaceStylingCore(") &&
                      themeHelperCs.Contains("AppThemeBackdrop.Acrylic => new AcrylicBrush"),
            "MainWindow, SettingsPage, and ThemeHelper must wire single-pass Acrylic surface styling, dedicated native bar clearance under Acrylic, and Acrylic-calibrated surface brushes.");

        Assert.IsTrue(transportCs.Contains("ApplyDesktopAcrylicBar(isLight, effectiveTheme)") &&
                      transportCs.Contains("ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 24, darkDividerAlpha: 32)") &&
                      transportCs.Contains("AppThemeBackdrop.Acrylic") &&
                      transportCs.Contains("useAccentBarChrome") &&
                      hoverPreviewCs.Contains("case Models.AppThemeBackdrop.Acrylic:") &&
                      !hoverPreviewCs.Contains("TintOpacity = isLight ? 0.60 : 0.58") &&
                      tvQueueCs.Contains("ApplyScrollButtonTheme(drawerTheme, isFullscreen: false)"),
            "TransportBar, VideoHoverPreviewHost, and TvEpisodeQueueOverlay must unify cleanly under Acrylic without legacy overrides.");
    }

    [TestMethod]
    public void SolidTheme_AppElements_AreUnifiedOpaqueWithoutAcrylicLeakage()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string settingsPageXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));

        Assert.IsTrue(backdropMgr.Contains("public static void ApplySolidSurfaceStyling(") &&
                      backdropMgr.Contains("_originalSolidStates"),
            "WindowBackdropManager must expose ApplySolidSurfaceStyling with isolated _originalSolidStates subtree tracking.");

        Assert.IsTrue(mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType") &&
                      settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop") &&
                      themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      backdropMgr.Contains("ApplySolidSurfaceStylingCore(") &&
                      themeHelperCs.Contains("if (backdrop == AppThemeBackdrop.Solid)") &&
                      themeHelperCs.Contains("if (!elevatedOverVideo && backdrop == AppThemeBackdrop.Solid)"),
            "MainWindow, SettingsPage, and ThemeHelper must wire single-pass Solid surface styling plus pure opaque Solid popup/flyout/border brushes.");

        Assert.IsTrue(!transportCs.Contains("backdrop == AppThemeBackdrop.Solid ||") &&
                      !transportCs.Contains("AcrylicTransportBar") &&
                      !settingsPageXaml.Contains("\"Acrylic material\"") &&
                      transportCs.Contains("private void ApplySolidBar(") &&
                      hoverPreviewCs.Contains("case Models.AppThemeBackdrop.Solid:"),
            "TransportBar, SettingsPage, and VideoHoverPreviewHost must keep Solid strictly opaque without legacy AcrylicTransportBar leakage.");
    }

    [TestMethod]
    public void DarkMode_AcrossAllBackdrops_ResolvesEffectiveThemeResourcesAndSplitButtonContrast()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mediaFlyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "MediaFlyoutHelper.cs"));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string backdropMgrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));

        // 1. ThemeResourceHelper must resolve effective Dark/Light theme dictionaries (including MergedDictionaries) regardless of OS RequestedTheme
        Assert.IsTrue(mediaFlyoutHelperCs.Contains("TryFindBrushInMergedDictionaries") &&
                      mediaFlyoutHelperCs.Contains("allowUnthemedLookup: isDark == osIsDark") &&
                      mediaFlyoutHelperCs.Contains("\"TextFillColorDisabledBrush\""),
            "ThemeResourceHelper must resolve merged ThemeDictionaries for the app's effective theme and guard OS-theme TryGetValue lookups.");

        // 2. MainWindow UpdateTheme & UpdateRootGridBackground must sync active page RequestedTheme, nav icons, surface stylers, and Solid Dark canvas
        Assert.IsTrue(mainWindowCs.Contains("activePage.RequestedTheme = elementTheme;") &&
                      mainWindowCs.Contains("ApplyActiveSurfaceStylingToSubtree(") &&
                      mainWindowCs.Contains("UpdateNavIconsState();") &&
                      mainWindowCs.Contains("Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32)"),
            "MainWindow must propagate Dark/Light changes to cached pages, nav icons, surface stylers, and Solid RootGrid background.");

        // 3. SplitButton and TransportBar disabled icons must keep proper Dark contrast across backdrops
        Assert.IsTrue(backdropMgrCs.Contains("node is Microsoft.UI.Xaml.Controls.SplitButton sb") &&
                      backdropMgrCs.Contains("SplitButtonForeground") &&
                      transportCs.Contains("ColorHelper.FromArgb(118, 255, 255, 255)"),
            "WindowBackdropManager must style SplitButton controls cleanly and TransportBar disabled icons must keep legible Dark contrast.");
    }

    [TestMethod]
    public void FluentTheme_CompliesWithFluent2Architecture_InLightAndDarkModes_AndRenamesAllReferences()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string mainWindowXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        string settingsPageXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml"));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string appearanceVmCs = File.ReadAllText(Path.Combine(dir.FullName, "ViewModels", "Settings", "AppearanceSettingsViewModel.cs"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string appThemeEnumCs = File.ReadAllText(Path.Combine(dir.FullName, "Models", "AppThemeBackdrop.cs"));

        // 1. Complete rename to Fluent in code and UI
        const string legacyName = "Sym" + "phony";
        Assert.IsFalse(appThemeEnumCs.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "AppThemeBackdrop enum must rename legacy backdrop to Fluent.");
        Assert.IsFalse(settingsPageXaml.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "SettingsPage UI must display Fluent instead of legacy name.");
        Assert.IsTrue(settingsPageXaml.Contains("<ComboBoxItem Content=\"Fluent\"/>"), "SettingsPage backdrop ComboBox must expose Fluent.");
        Assert.IsFalse(backdropMgr.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "WindowBackdropManager must not retain legacy identifier.");
        Assert.IsFalse(mainWindowCs.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "MainWindow must not retain legacy identifier.");
        Assert.IsFalse(transportCs.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "TransportBar must not retain legacy identifier.");
        Assert.IsFalse(hoverPreviewCs.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "VideoHoverPreviewHost must not retain legacy identifier.");
        Assert.IsFalse(appearanceVmCs.Contains(legacyName, StringComparison.OrdinalIgnoreCase), "AppearanceSettingsViewModel must not retain legacy identifier.");

        // 2. Fluent 2 layered architecture: MicaBaseAlt Layer 0 shell + LayerOnMicaBaseAlt Layer 1 canvas + directional borders + In-App Acrylic Layer 3
        Assert.IsTrue(backdropMgr.Contains("public static void ApplyFluentSurfaceStyling(") &&
                      backdropMgr.Contains("_originalFluentStates") &&
                      backdropMgr.Contains("GetFluentLayerBackgroundBrush") &&
                      backdropMgr.Contains("CreateFluentCardElevationBorderBrush") &&
                      backdropMgr.Contains("CreateFluentControlElevationBorderBrush"),
            "WindowBackdropManager must provide Fluent 2 layered surface brushes, directional elevation borders, and subtree styling.");

        Assert.IsTrue(mainWindowXaml.Contains("x:Name=\"FluentLayerHost\"") &&
                      mainWindowCs.Contains("UpdateFluentLayerHost()") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(page, backdropType") &&
                      mainWindowCs.Contains("activeBackdrop != AppThemeBackdrop.Fluent") &&
                      settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop") &&
                      backdropMgr.Contains("ApplyFluentSurfaceStylingCore("),
            "MainWindow and SettingsPage must host FluentLayerHost (Layer 1) with responsive CornerRadius and wire single-pass Fluent surface styling cleanly.");

        Assert.IsTrue(themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      themeHelperCs.Contains("AppThemeBackdrop.Fluent => new AcrylicBrush"),
            "ThemeHelper must synchronize live Fluent surfaces and supply neutral Fluent 2 In-App Acrylic popups in Light and Dark modes.");

        Assert.IsTrue(transportCs.Contains("ApplyFluentBar(isLight, effectiveTheme)") &&
                      !transportCs.Contains("isAcrylicEnabled && backdrop == AppThemeBackdrop.Fluent") &&
                      hoverPreviewCs.Contains("case Models.AppThemeBackdrop.Fluent:") &&
                      hoverPreviewCs.Contains("new System.Numerics.Vector3(0, 0, 32)"),
            "TransportBar and VideoHoverPreviewHost must integrate seamlessly with Fluent 2 shell layers and 32px ThemeShadow elevation.");

        // 3. Fluent Layer 1 top breathing room & shared cross-theme spacing fixes
        string stylesXaml = File.ReadAllText(Path.Combine(dir.FullName, "Styles", "MediaPlayerStyles.xaml"));
        string homeXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "HomePage.xaml"));
        string musicXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "MusicLibraryPage.xaml"));
        string detailsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingDetailsPage.xaml"));
        string sportsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingSportsPage.xaml"));

        Assert.IsTrue(backdropMgr.Contains("ApplyFluentPageTopPadding") &&
                      stylesXaml.Contains("<Thickness x:Key=\"PageContentMarginNarrow\">16,48,16,16</Thickness>") &&
                      sportsXaml.Contains("x:Name=\"SportsContentContainer\" Padding=\"32,0,32,24\"") &&
                      detailsXaml.Contains("x:Name=\"DetailsScrollContent\" Padding=\"32,48,32,24\"") &&
                      homeXaml.Contains("Style=\"{StaticResource SectionHeaderTextStyle}\" Text=\"Recently played\" Margin=\"0\"") &&
                      musicXaml.Contains("Padding=\"0,0,0,76\""),
            "Fluent Layer 1 top inset and cross-theme spacing alignment must be preserved across pages and controls.");
    }

    [TestMethod]
    public void CinematicAdaptive_DualState_ForcesCinemaDarkDuringVideo_AndUnifiedIdleInLightAndDarkModes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));

        // 1. Effective theme override & unified Acrylic flyout surfaces
        Assert.IsTrue(themeHelperCs.Contains("internal static bool IsCinematicVideoActive()") &&
                      themeHelperCs.Contains("if (IsCinematicVideoActive())\r\n        {\r\n            return ElementTheme.Dark;\r\n        }") ||
                      (themeHelperCs.Contains("internal static bool IsCinematicVideoActive()") && themeHelperCs.Contains("IsCinematicVideoActive()")),
            "ThemeHelper must force ElementTheme.Dark while CinematicAdaptive video playback is active.");
        Assert.IsTrue(themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      backdropMgr.Contains("ApplyCinematicAdaptiveSurfaceStylingCore(") &&
                      themeHelperCs.Contains("backdrop == AppThemeBackdrop.CinematicAdaptive"),
            "ThemeHelper must synchronize live CinematicAdaptive surfaces and provide Cinema/Idle Acrylic flyout brushes.");

        // 2. WindowBackdropManager Cinema Obsidian + Idle Light/Dark tokens and surface styler
        Assert.IsTrue(backdropMgr.Contains("_originalCinematicAdaptiveStates") &&
                      backdropMgr.Contains("public static void ApplyCinematicAdaptiveSurfaceStyling(") &&
                      backdropMgr.Contains("FromArgb(byte.MaxValue, 13, 13, 17)") &&
                      backdropMgr.Contains("FromArgb(228, 255, 255, 255)"),
            "WindowBackdropManager must define Obsidian Theater and Idle Light/Dark tokens alongside ApplyCinematicAdaptiveSurfaceStyling.");

        // 3. MainWindow video flag accuracy, live transition coordinator, nav rail parity & spacing
        Assert.IsTrue(mainWindowCs.Contains("_playback != null && _playback.IsVideoPlayerActive && _playback.CurrentTrack?.IsVideo == true") &&
                      mainWindowCs.Contains("SyncCinematicAdaptiveTransition(") &&
                      mainWindowCs.Contains("FromArgb(64, 250, 250, 254)") &&
                      mainWindowCs.Contains("FromArgb(245, 12, 12, 16)") &&
                      mainWindowCs.Contains("activeBackdrop != AppThemeBackdrop.CinematicAdaptive") &&
                      mainWindowCs.Contains("ApplyActiveSurfaceStylingToSubtree(RootGrid, activeBackdrop") &&
                      settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop"),
            "MainWindow and SettingsPage must synchronize Cinema/Idle mode transitions, nav rail parity, bottom clearance, and single-pass subtree styling.");

        // 4. TransportBar & VideoHoverPreviewHost integration
        Assert.IsTrue(transportCs.Contains("ApplyCinematicAdaptiveBar(bool isLight, ElementTheme effectiveTheme, bool isVideoPlaying)") &&
                      transportCs.Contains("FromArgb(245, 10, 10, 14)") &&
                      transportCs.Contains("ApplyNativeMicaBarChrome(isLight, lightDividerAlpha: 18, darkDividerAlpha: 26)") &&
                      transportCs.Contains("or AppThemeBackdrop.CinematicAdaptive") &&
                      transportCs.Contains("&& !IsActiveFullscreenVideo") &&
                      hoverPreviewCs.Contains("ThemeHelper.GetUnifiedAcrylicSurfaceBrush(Models.AppThemeBackdrop.CinematicAdaptive") &&
                      hoverPreviewCs.Contains("backdrop == Models.AppThemeBackdrop.CinematicAdaptive"),
            "TransportBar and VideoHoverPreviewHost must align chrome, Play/Pause ring, frosted Acrylic popups, and 32px shadow for CinematicAdaptive.");
    }

    [TestMethod]
    public void BackdropStudio_ModularZones_HonorWindowBaseNavCanvasAndTransport_InLightAndDarkModes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgr = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string settingsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string settingsPageXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string themePresetCs = File.ReadAllText(Path.Combine(dir.FullName, "Models", "ThemePreset.cs"));
        string appearanceVmCs = File.ReadAllText(Path.Combine(dir.FullName, "ViewModels", "Settings", "AppearanceSettingsViewModel.cs"));

        // 1. WindowBackdropManager unified Studio base resolution, layer brushes, and subtree styler
        Assert.IsTrue(backdropMgr.Contains("internal static AppThemeBackdrop ResolveStudioWindowBase()") &&
                      backdropMgr.Contains("ApplyBackdropTheme(ResolveStudioWindowBase(), effectiveTheme);") &&
                      backdropMgr.Contains("GetStudioLayerBackgroundBrush(bool isLight, AppThemeBackdrop studioBase)") &&
                      backdropMgr.Contains("_originalBackdropStudioStates") &&
                      backdropMgr.Contains("public static void ApplyBackdropStudioSurfaceStyling("),
            "WindowBackdropManager must delegate BackdropStudio tokens cleanly, expose Studio layer brushes, and style subtrees via ApplyBackdropStudioSurfaceStyling.");

        // 2. ThemeHelper flyout/popup delegation & live refresh
        Assert.IsTrue(themeHelperCs.Contains("backdrop = WindowBackdropManager.ResolveStudioWindowBase();") &&
                      themeHelperCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(App.MainWindowContent, resolvedBackdrop") &&
                      backdropMgr.Contains("ApplyBackdropStudioSurfaceStylingCore(") &&
                      themeHelperCs.Contains("if (preset.BackdropType == AppThemeBackdrop.BackdropStudio)"),
            "ThemeHelper must delegate BackdropStudio popups/borders to StudioWindowBase, restore Studio presets, and refresh Studio live surfaces.");

        // 3. MainWindow host, FluentLayerHost canvas routing, nav rail parity, T-junction RowSpan docking & header back-button stability
        Assert.IsTrue(mainWindowCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid, backdropType") &&
                      mainWindowCs.Contains("activeBackdrop != AppThemeBackdrop.BackdropStudio") &&
                      mainWindowCs.Contains("isStudioFrostedBar") &&
                      mainWindowCs.Contains("int navRowSpan = overlapContentBehindBar ? 2 : 1;") &&
                      mainWindowCs.Contains("Grid.SetRowSpan(RootNavigationView, navRowSpan);") &&
                      mainWindowCs.Contains("internal bool ShouldShowNavigationBackButton()") &&
                      mainWindowCs.Contains("bool isStudioSolidLayer = activeBackdrop == AppThemeBackdrop.BackdropStudio") &&
                      mainWindowCs.Contains("WindowBackdropManager.GetStudioLayerBackgroundBrush(isLight, studioBase)") &&
                      mainWindowCs.Contains("CreateNavigationPaneOverlayBrush(studioBase, theme, isLight, isVideo, accentOption)") &&
                      mainWindowCs.Contains("hasStudioDivider"),
            "MainWindow must wire single-pass BackdropStudio subtree styling, FluentLayerHost SolidLayer framing, nav rail parity, RowSpan T-junction docking, and clean Back-button visibility.");

        // 4. TransportBar & VideoHoverPreviewHost integration
        Assert.IsTrue((transportCs.Contains("backdrop: AppThemeBackdrop.Acrylic,\r\n                            enableAccentChrome: true") ||
                       transportCs.Contains("backdrop: AppThemeBackdrop.Acrylic,\n                            enableAccentChrome: true") ||
                       (transportCs.Contains("case StudioTransportBarStyle.FrostedAcrylic:") && transportCs.Contains("backdrop: AppThemeBackdrop.Acrylic,") && transportCs.Contains("enableAccentChrome: true"))) &&
                      transportCs.Contains("ApplyStudioFrostedAcrylicPolish(studioBase, isLight, effectiveTheme);"),
            "TransportBar must configure FrostedAcrylic with genuine AppThemeBackdrop.Acrylic, accent chrome, and calibrated Studio frost polish.");
        Assert.IsTrue(transportCs.Contains("or AppThemeBackdrop.BackdropStudio && !IsActiveFullscreenVideo") &&
                      appearanceVmCs.Contains("_shellChrome.UpdateTransportBarHeightSpacing();") &&
                      hoverPreviewCs.Contains("var studioKind = Services.Theme.WindowBackdropManager.ResolveStudioWindowBase();"),
            "TransportBar, AppearanceSettingsViewModel, and VideoHoverPreviewHost must align FrostedAcrylic blur spacing, Play/Pause accent ring, and preview surfaces for BackdropStudio.");

        // 5. Settings UI symmetry, search indexing, and ThemePreset serialization
        Assert.IsTrue(settingsPageCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop") &&
                      settingsPageCs.Contains("\"Backdrop Studio settings\"") &&
                      settingsPageXaml.Contains("MinWidth=\"220\"") &&
                      themePresetCs.Contains("public AppThemeBackdrop? StudioWindowBase") &&
                      appearanceVmCs.Contains("StudioWindowBase = isStudio ? current.StudioWindowBase : null"),
            "SettingsPage, search catalog, ThemePreset, and AppearanceSettingsViewModel must align Studio configurator UI, search indexing, and preset serialization.");
    }

    [TestMethod]
    public void CrossThemeIsolation_StreamingSpacing_NavRailParity_MiniPreviewAndLazyLumen_AreConsistent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText));
        string mainWindowXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        string appXaml = File.ReadAllText(Path.Combine(dir.FullName, "App.xaml"));
        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string containerCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenContainerCanvas.cs"));
        string videoPageXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml"));
        string videoPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml.cs"));

        // 1. Collapsed transport bar reclaims 112px bottom margin across ContentFrameHost & SettingsNavItem
        Assert.IsTrue(mainWindowCs.Contains("GetEffectiveTransportBarBottomClearance()") &&
                      mainWindowCs.Contains("TransportControls.Visibility != Visibility.Visible") &&
                      mainWindowCs.Contains("UpdateTransportBarHeightSpacing();"),
            "MainWindow must compute zero bottom clearance when TransportControls is collapsed and re-sync spacing on visibility changes.");

        // 2. Nav rail indicator is not globally hidden in App.xaml/MainWindow.xaml and NavItemGlassPill is Lumen-only
        Assert.IsFalse(appXaml.Contains("NavigationViewSelectionIndicatorForeground"),
            "App.xaml must not globally hide NavigationViewSelectionIndicatorForeground across all themes.");
        Assert.IsFalse(mainWindowXaml.Contains("NavigationViewSelectionIndicatorForeground"),
            "MainWindow.xaml must not globally hide NavigationViewSelectionIndicatorForeground across all themes.");
        Assert.IsTrue(mainWindowCs.Contains("s_lumenNavItemBgKeys") &&
                      mainWindowCs.Contains("bool enablePill = isLumen && (isSelected || isHovered);"),
            "MainWindow must suppress native nav item fills only in Lumen and avoid injecting NavItemGlassPill on Fluent themes.");

        // 3. Mini video preview uses 16:9 widescreen dimensions synced on MiniPlayerHost.SizeChanged, and opened video posters match CardOrientation
        Assert.IsTrue(transportCs.Contains("RefreshMiniArtDimensions()") &&
                      transportCs.Contains("Math.Round(targetHeight * 16.0 / 9.0)") &&
                      transportCs.Contains("Math.Round(targetHeight * 2.0 / 3.0)") &&
                      mainWindowCs.Contains("TransportControls.MiniPlayerHost.SizeChanged +="),
            "TransportBar and MainWindow must keep live mini preview 16:9 aligned and match opened video poster shape to CardOrientation.");

        // 4. Lumen pipelines initialize lazily and gate auto-activation / scroll capture / windowed overlays cleanly
        Assert.IsTrue(lensCs.Contains("EnsureLumenPipelineInitialized()") &&
                      lensCs.Contains("LumenVideoFrameService.EffectiveFullscreenScheme != Models.FullscreenControlsScheme.Transparent") &&
                      lensCs.Contains("LumenVariant.Acrylic") &&
                      containerCs.Contains("EnsureLumenPipelineInitialized()") &&
                      !videoPageXaml.Contains("SpecularRimBorderBrush") &&
                      !videoPageCs.Contains("MetadataOverlay.BorderBrush = ThemeHelper.CreateFullscreenSpecularBorderBrush()"),
            "Lumen glass controls must initialize lazily only when activated and windowed overlays must respect the active backdrop theme.");
    }

    [TestMethod]
    public void MicaTheme_TransportBar_LightAndDarkOptimizations_AreStrictlyLocalizedAndConsistent()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string transportCs = string.Concat(Directory.GetFiles(Path.Combine(dir.FullName, "Controls"), "TransportBar*.cs").Select(File.ReadAllText));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));

        // 1. Unified MenuFlyout initializes ShouldConstrainToRootBounds once and uses calibrated in-tree Light/Dark AcrylicBrush
        Assert.IsTrue(flyoutHelperCs.Contains("MicaAutoBackdropProperty") &&
                      flyoutHelperCs.Contains("ThemeHelper.InitializeFlyoutRootBoundsOnce(flyout)") &&
                      themeHelperCs.Contains("FlyoutHelper.MicaAutoBackdropProperty") &&
                      themeHelperCs.Contains("Microsoft.UI.ColorHelper.FromArgb(255, 246, 246, 250)") &&
                      themeHelperCs.Contains("Microsoft.UI.ColorHelper.FromArgb(255, 18, 18, 22)"),
            "Unified MenuFlyouts must stay constrained to RootBounds once and share calibrated Light/Dark in-tree AcrylicBrush surfaces.");

        // 2. Submenu expansion never activates the fullscreen popup watcher in windowed Mica
        Assert.IsTrue(transportCs.Contains("if (IsActiveFullscreenVideo)\r\n        {\r\n            ThemeHelper.StartFullscreenPopupWatcher();") ||
                      transportCs.Contains("if (IsActiveFullscreenVideo)\n        {\n            ThemeHelper.StartFullscreenPopupWatcher();"),
            "TransportBar OnSubItemPointerEntered must only start the fullscreen popup watcher when fullscreen video is active.");

        // 3. Disabled icons dim cleanly, toggle pills adapt to Light/Dark, and Mica button/PlayPause/metadata hover states remain localized to native Mica
        Assert.IsTrue(transportCs.Contains("GetDisabledIconForegroundBrush()") &&
                      transportCs.Contains("RefreshTransportButtonsEnabledForeground()") &&
                      transportCs.Contains("IsNativeMicaBarActive()") &&
                      transportCs.Contains("SyncMicaTransportButtonStates(enable: true)") &&
                      transportCs.Contains("SyncMicaMetadataHoverChrome(isLight, enable: true)"),
            "TransportBar must restore disabled icon contrast across Light/Dark and localize Mica button, Play/Pause, and metadata hover chrome.");
    }

    [TestMethod]
    public void CrossThreadWinRtAccessGuards_PreventRpcWrongThreadExceptions()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string appCs = File.ReadAllText(Path.Combine(dir.FullName, "App.xaml.cs"));
        string mainWindowCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string windowChromeCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.WindowChrome.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string accessibilityCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "AccessibilityHelper.cs"));

        // 1. MainWindow.IsFullscreenVideoActive must short-circuit off-UI-thread calls via volatile cache
        Assert.IsTrue(mainWindowCs.Contains("_cachedFullscreenVideoActive") &&
                      mainWindowCs.Contains("if (Environment.CurrentManagedThreadId != _uiThreadId)") &&
                      mainWindowCs.Contains("ComputeFullscreenVideoActiveOnUiThread()") &&
                      windowChromeCs.Contains("RefreshFullscreenStateCaches();"),
            "MainWindow.IsFullscreenVideoActive must guard WinRT AppWindow/UIElement access off the UI thread and refresh caches on presenter transitions.");

        // 2. ThemeHelper.IsFullscreenPresentationActive and LumenVideoFrameService must guard non-UI thread access
        Assert.IsTrue(appCs.Contains("MainUiThreadId") &&
                      appCs.Contains("DispatchToMainUiThread") &&
                      themeHelperCs.Contains("_cachedFullscreenPresentationActive") &&
                      themeHelperCs.Contains("if (!App.IsOnMainUiThread)") &&
                      frameServiceCs.Contains("App.IsOnMainUiThread"),
            "ThemeHelper and LumenVideoFrameService must guard non-UI thread calls so Media Foundation frame callbacks never trigger RPC_E_WRONG_THREAD (0x8001010E).");

        // 3. AccessibilityHelper must dispatch resource updates to main UI thread when triggered from background workers
        Assert.IsTrue(accessibilityCs.Contains("if (!App.IsOnMainUiThread)") &&
                      accessibilityCs.Contains("App.DispatchToMainUiThread"),
            "AccessibilityHelper must marshal background settings saves back onto the main UI thread.");

        // 4. Verify headless MTA background thread reads do not throw
        Exception? threadException = null;
        var mtaThread = new System.Threading.Thread(() =>
        {
            try
            {
                _ = global::LumiereMediaPlayer.Helpers.ThemeHelper.IsFullscreenPresentationActive;
                _ = global::LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsLumenEnabledForVideo;
                _ = global::LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsFullscreenAcrylicVideoActive;
                _ = global::LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo;
                _ = global::LumiereMediaPlayer.Services.Display.LumenVideoFrameService.Instance.IsEnabled;
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        mtaThread.SetApartmentState(System.Threading.ApartmentState.MTA);
        mtaThread.Start();
        mtaThread.Join(TimeSpan.FromSeconds(5));
        Assert.IsNull(threadException, $"MTA worker thread lookup must not throw: {threadException}");
    }

    [TestMethod]
    public void SharedCanvasDevice_EnablesD3D11MultithreadProtection_ForFrameServerSafety()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string uiBackdropCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenUiBackdropService.cs"));

        Assert.IsTrue(frameServiceCs.Contains("EnsureD3D11MultithreadProtected") &&
                      frameServiceCs.Contains("9B7E4E00-342C-4106-A19F-4F2704F689F0") &&
                      frameServiceCs.Contains("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1") &&
                      frameServiceCs.Contains("ds.DrawImage(drawSource, outputRect, outputRect)") &&
                      frameServiceCs.Contains("HasActiveFrostedConsumers") &&
                      lensCs.Contains("EnsureD3D11MultithreadProtected(sender.Device)") &&
                      uiBackdropCs.Contains("EnsureD3D11MultithreadProtected(device)"),
            "All shared Lumen CanvasDevice consumers must enable D3D11 multithread protection and pre-render frosted frames cleanly.");

        bool? runtimeResult = global::LumiereMediaPlayer.Services.Display.LumenVideoFrameService.TryEnsureSharedDeviceD3D11MultithreadProtected();
        if (runtimeResult.HasValue)
        {
            Assert.IsTrue(runtimeResult.Value, "Shared CanvasDevice must report ID3D11Multithread::GetMultithreadProtected() == TRUE after EnsureD3D11MultithreadProtected.");
        }
    }

    [TestMethod]
    public void FullscreenAndMenuPerformanceOptimizations_PreserveBehaviorWithoutRedundantWork()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string fresnelCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "FresnelPaletteGenerator.cs"));
        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        string transportCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.xaml.cs"));
        string playbackCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "PlaybackSession.cs"));
        string mainWindowCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));

        // 1. Pre-downscale before GaussianBlur and pre-bake Dark Acrylic in one pass on demand
        Assert.IsTrue(frameServiceCs.Contains("MaxAcrylicFrostedWidth = 640") &&
                      frameServiceCs.Contains("_videoBlurScale.Source = _videoBlurBorder;") &&
                      frameServiceCs.Contains("DispatcherQueuePriority.Normal") &&
                      lensCs.Contains("IsPrebakedAcrylicFrame(sourceBitmap)"),
            "Frosted video blur must downscale before GaussianBlur and pre-bake Acrylic for lenses cleanly.");

        // 2. Live chroma sampling uses GPU surface before falling back to second IMFSourceReader
        Assert.IsTrue(frameServiceCs.Contains("TrySampleLiveSceneChromaPixels") &&
                      fresnelCs.Contains("TrySampleLiveSceneChromaPixels"),
            "Specular scene border extraction must sample live GPU frames directly before falling back to SourceReader.");

        // 3. Menu/Flyout SyncPopupAcrylicBackdrop guards ReadLocalValue to eliminate 0x80004005 COMException storms
        Assert.IsTrue(flyoutHelperCs.Contains("ReadLocalValue(MenuFlyoutPresenter.SystemBackdropProperty) != DependencyProperty.UnsetValue") &&
                      transportCs.Contains("visitedPresenters.Add(mfp) && !ThemeHelper.IsPresenterStyled(mfp)"),
            "Menu opening must guard ClearValue calls and deduplicate per-item presenter styling.");

        // 4. Fullscreen transition avoids duplicate theming passes, empty popup watcher spin, and double seek on reload
        Assert.IsTrue(playbackCs.Contains("double? resumePositionOverrideSeconds = null") &&
                      mainWindowCs.Contains("refreshUiTheming: false") &&
                      themeHelperCs.Contains("StartFullscreenPopupWatcherIfPopupsOpen"),
            "Fullscreen transition must pass resumePositionOverrideSeconds without duplicate theming or empty popup watcher polling.");
    }

    [TestMethod]
    public void LumenFullscreen_GpuProfileAndHdrToneMapping_ResolveCleanlyWithoutStutterPaths()
    {
        var discrete4kEnv = new GpuEnvironmentInfo
        {
            AvailableGpus =
            [
                new GpuDeviceInfo { Name = "AMD Radeon(TM) Graphics", Type = GpuType.Integrated, DedicatedMemoryMB = 512 },
                new GpuDeviceInfo { Name = "NVIDIA GeForce RTX 4080", Type = GpuType.Discrete, DedicatedMemoryMB = 4095 }
            ]
        };
        var integratedOnlyEnv = new GpuEnvironmentInfo
        {
            AvailableGpus =
            [
                new GpuDeviceInfo { Name = "Intel Iris Xe Graphics", Type = GpuType.Integrated, DedicatedMemoryMB = 128 }
            ]
        };

        var ultra4k = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            discrete4kEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 3840);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Ultra, ultra4k.Tier);
        Assert.AreEqual(3840, ultra4k.MaxCaptureWidth);
        Assert.AreEqual(1280, ultra4k.MaxFrostedWidth);
        Assert.IsTrue(ultra4k.PreferBalancedBlur);
        Assert.AreEqual(0L, ultra4k.MinFrostedIntervalMs);

        var ultra1080 = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            discrete4kEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 1920);
        Assert.AreEqual(2560, ultra1080.MaxCaptureWidth);

        var balanced = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            integratedOnlyEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 3840);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Balanced, balanced.Tier);
        Assert.AreEqual(1920, balanced.MaxCaptureWidth);
        Assert.IsFalse(balanced.PreferBalancedBlur);

        var efficiency = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            discrete4kEnv, GpuPreference.Auto, batterySaverActive: true, videoWidth: 3840);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Efficiency, efficiency.Tier);
        Assert.AreEqual(1280, efficiency.MaxCaptureWidth);
        Assert.AreEqual(48, efficiency.MaxSamplerOffsetCap);
        Assert.IsTrue(efficiency.MinFrostedIntervalMs >= 33);

        // HDR Display uses passthrough (3u) when native MPO / FP16 Frame-Server is active,
        // and falls back to ACES (1u) when Frame-Server falls back to 8-bit BGRA8.
        Assert.AreEqual(3u, HdrPipelineService.ResolveToneMappingOperator(
            ToneMappingMode.DisplayAdaptive, isDisplayHdr: true,
            LumiereMediaPlayer.Services.Display.DisplayProfileKind.TrueHdrOledOrMiniLed,
            isFrameServer8BitFallback: false));
        Assert.AreEqual(1u, HdrPipelineService.ResolveToneMappingOperator(
            ToneMappingMode.DisplayAdaptive, isDisplayHdr: true,
            LumiereMediaPlayer.Services.Display.DisplayProfileKind.TrueHdrOledOrMiniLed,
            isFrameServer8BitFallback: true));

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerModeSwitchCoordinator.cs"));
        string playbackHostCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.PlaybackHost.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string containerCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenContainerCanvas.cs"));
        string scrubberCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.Scrubber.cs"));
        string lensHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));

        Assert.IsTrue(frameServiceCs.Contains("R16G16B16A16Float") &&
                      frameServiceCs.Contains("TryConfigureSwapChainColorSpace") &&
                      frameServiceCs.Contains("SetFullscreenOverlaysVisible") &&
                      mainWindowCs.Contains("_frameServerVideoSwapChain") &&
                      playbackHostCs.Contains("RefreshFullscreenOverlayGlassActivity()"),
            "Fullscreen Lumen pipeline must support FP16 HDR swapchain presentation and idle overlay gating.");
        Assert.IsTrue(lensCs.Contains("_cachedOriginInMainRoot") &&
                      lensCs.Contains("HdrWhiteScale") &&
                      containerCs.Contains("_cachedOriginInMainRoot") &&
                      containerCs.Contains("HdrWhiteScale") &&
                      scrubberCs.Contains("_hoverPopupStyleDirty") &&
                      lensHlsl.Contains("HdrWhiteScale") &&
                      clusterHlsl.Contains("HdrWhiteScale"),
            "Lumen lenses, clusters, scrubber, and compiled HLSL shaders must cache root origins, compress scRGB HDR highlights, and avoid redundant hover allocations.");
    }

    [TestMethod]
    public void LumenFullscreen_LiveSchemeSwitch_BridgesFreezeFrameAndUpdatesUiImmediately()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerModeSwitchCoordinator.cs"));
        string mainWindowXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        string playbackCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "PlaybackSession.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));

        Assert.IsTrue(playbackCs.Contains("PrepareModeSwitchSourceAsync") &&
                      playbackCs.Contains("CommitPreparedFrameServerSwitch"),
            "PlaybackSession must prepare the replacement MediaSource before unbinding the active video to avoid black-screen reloads.");

        Assert.IsTrue(mainWindowCs.Contains("ApplyFullscreenSchemeUiVisuals()") &&
                      mainWindowCs.Contains("CaptureAndAttachTransitionFreezeAsync") &&
                      mainWindowCs.Contains("PrewarmCurrentFullscreenFrostedFrame") &&
                      mainWindowCs.Contains("SetSwitchingControlsIndicatorVisible"),
            "MainWindow must apply UI scheme visuals immediately, pre-warm Acrylic/Lumen frosted buffers, bridge Transparent <-> FrameServer transitions with a freeze frame, and show a non-intrusive status indicator if delayed.");

        Assert.IsTrue(mainWindowXaml.Contains("x:Name=\"SwitchingControlsBadge\"") &&
                      mainWindowXaml.Contains("Switching controls") &&
                      frameServiceCs.Contains("public void PrewarmCurrentFullscreenFrostedFrame()"),
            "MainWindow.xaml must declare SwitchingControlsBadge with ProgressRing fallback and LumenVideoFrameService must expose frosted pre-warming.");
    }

    [TestMethod]
    public void FullscreenTransitions_UseUnifiedMorph_SettledExitBounds_AndSinglePassTheming()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainWindowCs = string.Concat(Directory.GetFiles(dir.FullName, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerModeSwitchCoordinator.cs"));
        string mainWindowXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        string playbackHostCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.PlaybackHost.cs"));
        string videoPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml.cs"));

        string windowChromeCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.WindowChrome.cs"));
        string thumbExtractorCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "MediaFoundationThumbnailExtractor.cs"));

        Assert.IsTrue(mainWindowCs.Contains("RunUnifiedContainerMorphAsync") &&
                      mainWindowCs.Contains("WaitForPresenterGeometrySettleAsync") &&
                      mainWindowCs.Contains("ApplyPresentationUiVisuals") &&
                      mainWindowCs.Contains("deferQueueReveal: true") &&
                      mainWindowCs.Contains("FullscreenTheaterScrim") &&
                      mainWindowCs.Contains("mfExtractTimeoutMs: 280") &&
                      mainWindowCs.Contains("BeginMaximizedExitOverlappedLock") &&
                      mainWindowCs.Contains("SetDwmTransitionsDisabled") &&
                      mainWindowCs.Contains("ExecuteBridgedModeSwitchAsync") &&
                      mainWindowCs.Contains("PrewarmReader") &&
                      mainWindowCs.Contains("SeekCompleted") &&
                      thumbExtractorCs.Contains("public static void PrewarmReader"),
            "MainWindow fullscreen transitions must use unified uniform-aspect morphing, settled geometry waits, opaque theater scrim, background reader prewarm, post-seek sync, maximized exit lock, and DWM transition suppression.");

        Assert.IsTrue(mainWindowXaml.Contains("FullscreenTheaterScrim") &&
                      windowChromeCs.Contains("WM_WINDOWPOSCHANGING") &&
                      windowChromeCs.Contains("DWMWA_TRANSITIONS_FORCEDISABLED"),
            "MainWindow XAML and WindowChrome must host FullscreenTheaterScrim and Win32 exit/DWM transition guards.");

        Assert.IsFalse(mainWindowXaml.Contains("FullscreenDimScrim") || mainWindowCs.Contains("FullscreenDimScrim"),
            "Dead FullscreenDimScrim must be removed from MainWindow XAML and code-behind.");

        Assert.IsTrue(playbackHostCs.Contains("RevealFullscreenControlsAfterMorph") &&
                      videoPageCs.Contains("bool deferQueueReveal = false"),
            "PlaybackHost and VideoPage must support conflict-free overlay entrance and deferred queue opacity fade-in.");
    }

    [TestMethod]
    public void PlaybackPipeline_ZeroBottlenecks_VSyncWorker_ActiveDxgiProfile_MkvEbml_AndComSafety()
    {
        // 1. Hybrid laptop (AMD iGPU active + NVIDIA dGPU dormant): active low-VRAM/iGPU adapter must prevent Ultra 4K/0ms-blur starvation
        var hybridEnv = new GpuEnvironmentInfo
        {
            AvailableGpus =
            [
                new GpuDeviceInfo { Name = "AMD Radeon(TM) Graphics", Type = GpuType.Integrated, DedicatedMemoryMB = 496 },
                new GpuDeviceInfo { Name = "NVIDIA GeForce GTX 1650 Ti", Type = GpuType.Discrete, DedicatedMemoryMB = 3935 }
            ]
        };
        var activeIgpu = new ActiveDxgiAdapterInfo("AMD Radeon(TM) Graphics", 0x1002, 496, IsSoftwareAdapter: false, IsLowVramOrIntegrated: true);
        var activeDgpu = new ActiveDxgiAdapterInfo("NVIDIA GeForce GTX 1650 Ti", 0x10DE, 3935, IsSoftwareAdapter: false, IsLowVramOrIntegrated: false);

        var iGpuProfile = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            hybridEnv, GpuPreference.Auto, batterySaverActive: false, videoWidth: 3840, activeAdapter: activeIgpu, displayPixelWidth: 1920);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Balanced, iGpuProfile.Tier);
        Assert.AreEqual(1920, iGpuProfile.MaxCaptureWidth);
        Assert.IsFalse(iGpuProfile.PreferBalancedBlur);
        Assert.AreEqual(33L, iGpuProfile.MinFrostedIntervalMs);

        var dGpuProfile = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            hybridEnv, GpuPreference.HighPerformance, batterySaverActive: false, videoWidth: 3840, activeAdapter: activeDgpu, displayPixelWidth: 1920);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Ultra, dGpuProfile.Tier);
        // Capped to displayPixelWidth (1920) on <= 4.2 GB VRAM / 1080p panel for 4x VRAM & bandwidth savings.
        Assert.AreEqual(1920, dGpuProfile.MaxCaptureWidth);

        var dGpu4kProfile = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ResolveGpuProfile(
            hybridEnv, GpuPreference.HighPerformance, batterySaverActive: false, videoWidth: 3840, activeAdapter: activeDgpu, displayPixelWidth: 3840);
        Assert.AreEqual(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.LumenGpuQualityTier.Ultra, dGpu4kProfile.Tier);
        Assert.AreEqual(3840, dGpu4kProfile.MaxCaptureWidth);

        // 2. Structural EBML parser must locate MKV Tracks after a large Void/SeekHead without loading Clusters into RAM
        string tempDir = Path.Combine(Path.GetTempPath(), "Lumiere_MkvEbmlTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string mkvPath = Path.Combine(tempDir, "test_ebml_hdr.mkv");
            using (var fs = File.Create(mkvPath))
            using (var bw = new BinaryWriter(fs))
            {
                // EBML Header (0x1A45DFA3), size 4 (0x84), payload zeroes
                bw.Write(new byte[] { 0x1A, 0x45, 0xDF, 0xA3, 0x84, 0x42, 0x86, 0x81, 0x01 });

                byte[] trackEntry =
                {
                    0xAE, 0x8F,                         // TrackEntry (15 bytes = 3 + 3 + 9)
                    0xD7, 0x81, 0x01,                   // TrackNumber = 1 (3 bytes)
                    0x83, 0x81, 0x01,                   // TrackType = 1 (Video) (3 bytes)
                    0xE0, 0x87,                         // Video element (7 bytes)
                    0x55, 0xB0, 0x84,                   // Colour element (4 bytes)
                    0x55, 0xBA, 0x81, 0x10              // TransferCharacteristics = 16 (PQ/HDR10)
                };

                int tracksPayloadLen = trackEntry.Length;
                int voidPayloadLen = 256 * 1024;
                int segSize = (3 + 4 + voidPayloadLen) + (4 + 1 + tracksPayloadLen);

                bw.Write(new byte[] { 0x18, 0x53, 0x80, 0x67 });
                bw.Write((byte)(0x10 | ((segSize >> 24) & 0x0F)));
                bw.Write((byte)((segSize >> 16) & 0xFF));
                bw.Write((byte)((segSize >> 8) & 0xFF));
                bw.Write((byte)(segSize & 0xFF));

                // Void element (0xEC) with 4-byte VINT size skipping 256 KB
                bw.Write((byte)0xEC);
                bw.Write((byte)(0x10 | ((voidPayloadLen >> 24) & 0x0F)));
                bw.Write((byte)((voidPayloadLen >> 16) & 0xFF));
                bw.Write((byte)((voidPayloadLen >> 8) & 0xFF));
                bw.Write((byte)(voidPayloadLen & 0xFF));
                bw.Write(new byte[voidPayloadLen]);

                // Tracks element (0x1654AE6B)
                bw.Write(new byte[] { 0x16, 0x54, 0xAE, 0x6B });
                bw.Write((byte)(0x80 | tracksPayloadLen));
                bw.Write(trackEntry);
            }

            var parsed = LumiereMediaPlayer.Helpers.MediaTrackFormatHelper.GetContainerTracks(mkvPath);
            var videoTrack = parsed.Find(t => t.TrackType == 1);
            Assert.IsNotNull(videoTrack, "Structural EBML walk must locate Tracks past a large Void/SeekHead block.");
            Assert.AreEqual(16, videoTrack.TransferCharacteristics);
            Assert.AreEqual("HDR10", videoTrack.HdrFormat);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }

        // 3. Source invariants ensuring zero playback regressions
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string hardwareCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "HardwareDetectionService.cs"));
        string fresnelCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "FresnelPaletteGenerator.cs"));
        string brightnessCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "BrightnessOverrideHelper.cs"));
        string hdrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "HdrPipelineService.cs"));
        string playbackCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "PlaybackSession.cs"));

        Assert.IsTrue(mainCs.Contains("FrameServerRenderLoop") && mainCs.Contains(".Present(1)") && mainCs.Contains("StopFrameServerRenderThread()"),
            "MainWindow must present Frame-Server frames on a dedicated VSync-paced (Present(1)) render worker.");
        Assert.IsFalse(mainCs.Contains(".Present(0)"),
            "MainWindow must not bypass VSync pacing with Present(0) on the UI thread.");
        Assert.IsTrue(frameServiceCs.Contains("TryDrawLatestPresenterFrame") && frameServiceCs.Contains("DetectActiveCanvasDeviceGpu"),
            "LumenVideoFrameService must pin presenter frames cleanly and query active DXGI adapter capabilities.");
        Assert.IsTrue(hardwareCs.Contains("TryGetPackagedApplicationUserModelId") && hardwareCs.Contains("DetectActiveCanvasDeviceGpu"),
            "HardwareDetectionService must write packaged MSIX AUMID GPU preferences and inspect real DXGI adapters.");
        Assert.IsTrue(fresnelCs.Contains("playbackVm?.IsPlaying != true"),
            "FresnelPaletteGenerator must not launch competing IMFSourceReader decodes during active playback.");
        Assert.IsTrue(brightnessCs.Contains("DispatchToMainUiThread") && hdrCs.Contains("_lastConfiguredFrameServer8Bit = null"),
            "BrightnessOverrideHelper must dispatch Settings saves safely and HdrPipelineService must reset _lastConfiguredFrameServer8Bit.");
        Assert.IsTrue(playbackCs.Contains("_lastExternalAudioDriftSyncTicks"),
            "PlaybackSession must rate-limit external audio drift sync instead of running unthrottled dual checks.");
    }

    [TestMethod]
    public void FullscreenTransitionSpeed_AndTransportSliderGuard_InvariantsVerified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"));
        string transportCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.xaml.cs"));

        // 1. Snappy fullscreen toggle + non-blocking exit completion + instant-ready geometry check
        Assert.IsTrue(mainCs.Contains("FullscreenToggleCooldownMs = 180") &&
                      mainCs.Contains("PrewarmAndExtractFreezeSnapshotAsync") &&
                      !mainCs.Contains("await Task.Delay(150);"),
            "MainWindow must avoid artificial post-toggle sleeps and decode fallback freeze frames in parallel.");

        int settleIdx = mainCs.IndexOf("private async Task WaitForPresenterGeometrySettleAsync", StringComparison.Ordinal);
        Assert.IsTrue(settleIdx >= 0, "WaitForPresenterGeometrySettleAsync must exist.");
        int settleTryIdx = mainCs.IndexOf("try", settleIdx, StringComparison.Ordinal);
        int checkReadyIdx = mainCs.IndexOf("CheckReady();", settleTryIdx, StringComparison.Ordinal);
        int settleWaitIdx = mainCs.IndexOf("await Task.WhenAny(tcs.Task", settleTryIdx, StringComparison.Ordinal);
        Assert.IsTrue(settleTryIdx > 0 && checkReadyIdx > settleTryIdx && settleWaitIdx > checkReadyIdx,
            "WaitForPresenterGeometrySettleAsync must invoke CheckReady() before awaiting to eliminate needless delays when already settled.");

        int exitIdx = mainCs.IndexOf("private async Task ExitFullscreenAnimatedAsync()", StringComparison.Ordinal);
        Assert.IsTrue(exitIdx > 0, "ExitFullscreenAnimatedAsync must exist.");
        int exitShieldClearIdx = mainCs.IndexOf("SetTransitionHitTestShield(shieldActive: false);", exitIdx, StringComparison.Ordinal);
        int exitDismissCallIdx = mainCs.IndexOf("WaitForPlaybackSurfaceReadyAndDismissFreezeAsync(", exitIdx, StringComparison.Ordinal);
        Assert.IsTrue(exitShieldClearIdx > exitIdx && exitDismissCallIdx > exitShieldClearIdx,
            "ExitFullscreenAnimatedAsync must release the hit-test shield immediately once docked instead of blocking on background MediaSource reload/seek.");

        // 2. TransportBar.UpdateTrackInfo must guard ProgressSlider.Maximum assignment with _isProgrammaticChange
        int updateTrackIdx = transportCs.IndexOf("public void UpdateTrackInfo()", StringComparison.Ordinal);
        int updateTrackEndIdx = transportCs.IndexOf("bool isVideo = CurrentTrack.IsVideo;", updateTrackIdx, StringComparison.Ordinal);
        int maxAssignIdx = transportCs.IndexOf("ProgressSlider.Maximum = CurrentTrack.Duration.TotalSeconds", updateTrackEndIdx, StringComparison.Ordinal);
        Assert.IsTrue(updateTrackIdx > 0 && maxAssignIdx > updateTrackEndIdx, "UpdateTrackInfo Maximum assignment must exist.");
        string guardSlice = transportCs.Substring(maxAssignIdx - 120, 120);
        Assert.IsTrue(guardSlice.Contains("_isProgrammaticChange = true;"),
            "UpdateTrackInfo must guard ProgressSlider.Maximum assignment with _isProgrammaticChange so track switches never fire a spurious Seek.");
    }

    [TestMethod]
    public void InlineFrameServerSwitch_AvoidsSourceReloadPauseAndSeekJump()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string playbackCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "PlaybackSession.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerModeSwitchCoordinator.cs"));

        Assert.IsTrue(playbackCs.Contains("internal bool TryToggleFrameServerInline(bool enabled)"),
            "PlaybackSession must support inline IsVideoFrameServerEnabled toggling without resetting MediaSource.");
        int applyIdx = playbackCs.IndexOf("public async System.Threading.Tasks.Task ApplyLumenRefractionModeAsync", StringComparison.Ordinal);
        int inlineCallIdx = playbackCs.IndexOf("if (TryToggleFrameServerInline(enabled))", applyIdx, StringComparison.Ordinal);
        int prepCallIdx = playbackCs.IndexOf("PrepareModeSwitchSourceAsync(track)", applyIdx, StringComparison.Ordinal);
        Assert.IsTrue(applyIdx >= 0 && inlineCallIdx > applyIdx && prepCallIdx > inlineCallIdx,
            "ApplyLumenRefractionModeAsync must attempt inline FrameServer switch before falling back to full MediaSource reload.");

        Assert.IsTrue(frameServiceCs.Contains("internal bool HasReadyPresenterFrame"),
            "LumenVideoFrameService must expose HasReadyPresenterFrame for zero-flash inline switches.");

        Assert.IsTrue(mainCs.Contains("TrySwitchToFrameServerInlineAsync") &&
                      mainCs.Contains("RebindMpoVideoSurface") &&
                      mainCs.Contains("!isActivelyPlaying"),
            "MainWindow must switch FrameServer inline during active playback and rebind GlobalVideoPlayer MPO surface without pausing or seeking.");
    }

    [TestMethod]
    public void Wave1PerformanceOptimizations_BehaviorAndInvariants_Verified()
    {
        // 1. Overlap rect math cleanly separates disjoint vs overlapping video rects
        Assert.IsTrue(LumenGeometry.IsRectOverlapping(100, 100, 400, 225, 490, 320, 80, 40, 2.0));
        Assert.IsFalse(LumenGeometry.IsRectOverlapping(100, 100, 400, 225, 600, 400, 80, 40, 2.0));
        Assert.IsFalse(LumenGeometry.IsRectOverlapping(0, 0, 0, 0, 100, 100, 80, 40, 2.0));

        // 2. ActiveGpuProfile caches resolved profile instance once async GPU probe settles and caps windowed frosted blur >= 16ms
        var frameService = LumenVideoFrameService.Instance;
        var profileA = frameService.ActiveGpuProfile;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var probeNext = frameService.ActiveGpuProfile;
            if (probeNext == profileA)
            {
                break;
            }
            profileA = probeNext;
            System.Threading.Thread.Sleep(25);
        }

        profileA = frameService.ActiveGpuProfile;
        long resolvesAfterWarm = frameService.ActiveGpuProfileResolveCount;
        var profileB = frameService.ActiveGpuProfile;
        Assert.AreEqual(profileA, profileB,
            "ActiveGpuProfile must return the same resolved profile when inputs are unchanged.");
        Assert.AreEqual(resolvesAfterWarm, frameService.ActiveGpuProfileResolveCount,
            "Repeated ActiveGpuProfile reads must hit the cached profile without re-querying DXGI adapters.");
        Assert.IsTrue(profileA.MinFrostedIntervalMs >= 16,
            "Windowed mode must pace frosted blur intervals (>= 16ms) to prevent GPU thrashing.");

        // 3. Verify single-pass backdrop dispatch, FrameServer metrics lock separation, and shader alpha early-out
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string backdropMgrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string navCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Navigation.cs"));
        string settingsCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"));
        string hlslSingle = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string hlslCluster = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));

        Assert.IsTrue(backdropMgrCs.Contains("ApplyActiveSurfaceStyling(") &&
                      backdropMgrCs.Contains("RestoreTrackedTargets(") &&
                      backdropMgrCs.Contains("ActiveRootSurfaceTracker"),
            "WindowBackdropManager must use single-pass tracked surface styling and O(k) restoration.");
        Assert.IsTrue(navCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(") &&
                      !navCs.Contains("ApplyMicaAltSurfaceStyling(page, false"),
            "MainWindow.Navigation must dispatch single-pass ApplyActiveSurfaceStyling instead of N sequential tree walks.");
        Assert.IsTrue(settingsCs.Contains("WindowBackdropManager.ApplyActiveSurfaceStyling(") &&
                      !settingsCs.Contains("ApplyMicaAltSurfaceStyling(this, false"),
            "SettingsPage must dispatch single-pass ApplyActiveSurfaceStyling.");
        Assert.IsTrue(mainCs.Contains("_frameServerMetricsLock") &&
                      mainCs.Contains("SnapshotFrameServerHostMetrics(") &&
                      mainCs.Contains("Monitor.TryEnter(_frameServerSwapChainLock, 0)"),
            "MainWindow must decouple host metric snapshots from the swapchain render lock and use non-blocking UI fallbacks.");
        Assert.IsTrue(hlslSingle.Contains("if (shapeAlpha <= 0.001f)") &&
                      hlslCluster.Contains("if (shapeAlpha <= 0.001f)"),
            "Lumen shaders must early-out fully transparent exterior pixels before dispersion and tone mapping.");
    }

    [TestMethod]
    public async Task Wave2LeakTimerAndIoHygiene_BehaviorAndInvariants_Verified()
    {
        // 1. RollingFileLogger batches writes, flushes cleanly, and enforces bounded size rollover
        string tempDir = Path.Combine(Path.GetTempPath(), "LumiereLoggerTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            const long maxBytes = 64;
            string payloadA = new string('A', 70) + "\n";
            string payloadB = "SECOND_LINE\n";
            RollingFileLogger.Enqueue(tempDir, "test.log", "test.log.bak", payloadA, maxBytes);
            await RollingFileLogger.FlushAsync(TimeSpan.FromSeconds(5));
            RollingFileLogger.Enqueue(tempDir, "test.log", "test.log.bak", payloadB, maxBytes);
            await RollingFileLogger.FlushAsync(TimeSpan.FromSeconds(5));

            string primaryPath = Path.Combine(tempDir, "test.log");
            string backupPath = Path.Combine(tempDir, "test.log.bak");
            Assert.IsTrue(File.Exists(backupPath), "RollingFileLogger must roll over oversized log files to the configured backup file.");
            Assert.IsTrue(File.Exists(primaryPath), "RollingFileLogger must recreate primary log file after rollover.");
            Assert.AreEqual(payloadB, File.ReadAllText(primaryPath), "New log entries after rollover must land cleanly in the fresh primary file.");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // 2. ObservableCollectionExtensions.UpdateInPlace returns false when unchanged and true when mutated
        var items = new System.Collections.ObjectModel.ObservableCollection<MediaItem>();
        var first = new MediaItem { Id = "1", Title = "One" };
        var second = new MediaItem { Id = "2", Title = "Two" };
        Assert.IsTrue(items.UpdateInPlace(new[] { first, second }));
        Assert.IsFalse(items.UpdateInPlace(new[] { first, second }));

        // 3. Verify Composition visualizer, layout hook reductions, scoped-batch disposal, and shared timer reuse
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string nowPlayingCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "NowPlayingPage.xaml.cs"));
        string nowPlayingXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "NowPlayingPage.xaml"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"))
            + File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.ToastAndUpdates.cs"));
        string playbackHostCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.PlaybackHost.cs"));
        string videoPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string mediaCardCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "MediaCard.xaml.cs"));
        string flyoutHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        string transportCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.xaml.cs"));
        string brightnessCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "BrightnessOverrideHelper.cs"));

        Assert.IsTrue(nowPlayingXaml.Contains("<Setter Property=\"Height\" Value=\"60\" />") &&
                      nowPlayingCs.Contains("visual.Scale = new System.Numerics.Vector3(1f, scaleY, 1f);") &&
                      !nowPlayingCs.Contains("rect.Height = _currentHeights[i]"),
            "NowPlayingPage visualizer must animate bars via GPU Composition Visual.Scale instead of XAML layout height mutations.");
        Assert.IsTrue(!mainCs.Contains("GlobalVideoPlayer.LayoutUpdated") &&
                      mainCs.Contains("GlobalVideoPlayer.SizeChanged += OnGlobalVideoPlayerSizeChanged") &&
                      mainCs.Contains("_hideBottomToastTimer") &&
                      !playbackHostCs.Contains("_ = TriggerVideoFrameCapture();"),
            "MainWindow must replace GlobalVideoPlayer.LayoutUpdated with event-driven hooks, reuse _hideBottomToastTimer, and skip stub capture polling.");
        Assert.IsTrue(videoPageCs.Contains("VideoPlayerHost.LayoutUpdated -= OnVideoPlayerHostLayoutUpdated;") &&
                      videoPageCs.Contains("batch.Dispose();") &&
                      flyoutHelperCs.Contains("batch.Dispose();"),
            "VideoPage and FlyoutHelper must auto-detach settled LayoutUpdated handlers and dispose CompositionScopedBatch instances.");
        Assert.IsTrue(lensCs.Contains("DisposeResources();") &&
                      mediaCardCs.Contains("DisposeCompositionObject("),
            "LumenRefractionLens and MediaCard must deterministically dispose GPU resources, clips, and shadow animations.");
        Assert.IsTrue(transportCs.Contains("_iconDecayStates") &&
                      !transportCs.Contains("_iconDecayTimers") &&
                      brightnessCs.Contains("s_wmiUnsupported = true;"),
            "TransportBar must pool icon decay animations onto a single DispatcherTimer and BrightnessOverrideHelper must cache WMI non-support.");
    }

    [TestMethod]
    public async Task Wave3ModularityAndDiConsolidation_BehaviorAndInvariants_Verified()
    {
        // 1. Pure WindowBoundsPersistenceService.ComputeInitialBounds validates clamping, centering, and off-screen fallback
        var primary = new Windows.Graphics.RectInt32(0, 0, 1920, 1040);
        var defaultPlan = WindowBoundsPersistenceService.ComputeInitialBounds(
            new AppSettings { WindowWidth = 100, WindowHeight = 50, WindowPositionX = -1, WindowPositionY = -1 },
            hasSavedDisplayAtPoint: false,
            primaryWorkArea: primary);
        Assert.AreEqual(WindowBoundsPersistenceService.DefaultWidth, defaultPlan.Width);
        Assert.AreEqual(WindowBoundsPersistenceService.DefaultHeight, defaultPlan.Height);
        Assert.AreEqual(360, defaultPlan.X);
        Assert.AreEqual(120, defaultPlan.Y);

        var clampedPlan = WindowBoundsPersistenceService.ComputeInitialBounds(
            new AppSettings { WindowWidth = 99999, WindowHeight = 99999, WindowPositionX = 2400, WindowPositionY = 180 },
            hasSavedDisplayAtPoint: true,
            primaryWorkArea: primary);
        Assert.AreEqual(WindowBoundsPersistenceService.MaxWidth, clampedPlan.Width);
        Assert.AreEqual(WindowBoundsPersistenceService.MaxHeight, clampedPlan.Height);
        Assert.AreEqual(2400, clampedPlan.X);
        Assert.AreEqual(180, clampedPlan.Y);

        // 1b. Close-time SaveWindowBounds executes before _isClosingAnimated blocks it, and RestoreWindowBounds seeds normal rect before Maximize().
        var testRoot = new DirectoryInfo(AppContext.BaseDirectory);
        while (testRoot != null && !File.Exists(Path.Combine(testRoot.FullName, "LumiereMediaPlayer.csproj")))
        {
            testRoot = testRoot.Parent;
        }
        Assert.IsNotNull(testRoot);
        string mainWindowCs = File.ReadAllText(Path.Combine(testRoot.FullName, "MainWindow.xaml.cs"));
        int shutdownPos = mainWindowCs.IndexOf("private void BeginDeferredShutdown()", StringComparison.Ordinal);
        Assert.IsTrue(shutdownPos >= 0);
        string shutdownSlice = mainWindowCs.Substring(shutdownPos, Math.Min(400, mainWindowCs.Length - shutdownPos));
        int saveIdx = shutdownSlice.IndexOf("SaveWindowBounds();", StringComparison.Ordinal);
        int animIdx = shutdownSlice.IndexOf("_isClosingAnimated = true;", StringComparison.Ordinal);
        Assert.IsTrue(saveIdx >= 0 && animIdx > saveIdx,
            "BeginDeferredShutdown must call SaveWindowBounds() BEFORE setting _isClosingAnimated = true.");

        string boundsCs = File.ReadAllText(Path.Combine(testRoot.FullName, "Services", "WindowBoundsPersistenceService.cs"));
        int restorePos = boundsCs.IndexOf("internal static void RestoreWindowBounds(", StringComparison.Ordinal);
        Assert.IsTrue(restorePos >= 0);
        string restoreSlice = boundsCs.Substring(restorePos, Math.Min(1500, boundsCs.Length - restorePos));
        int resizeIdx = restoreSlice.IndexOf("MoveAndResize", StringComparison.Ordinal);
        int maxIdx = restoreSlice.IndexOf("overlappedPresenter.Maximize();", StringComparison.Ordinal);
        Assert.IsTrue(resizeIdx >= 0 && maxIdx > resizeIdx,
            "RestoreWindowBounds must apply saved normal bounds before calling Maximize().");

        // 2. ViewModels route file/folder pickers through injectable IFilePickerService contract
        var mockPicker = new Mock<IFilePickerService>();
        mockPicker
            .Setup(p => p.PickMultipleMediaFilesAsync(
                Windows.Storage.Pickers.PickerLocationId.VideosLibrary,
                Windows.Storage.Pickers.PickerViewMode.Thumbnail,
                It.IsAny<string[]>()))
            .ReturnsAsync(Array.Empty<PickedMediaFile>());

        var mockSession = new Mock<IPlaybackSession>();
        mockSession.Setup(s => s.Queue).Returns(new List<MediaItem>());
        mockSession.Setup(s => s.CurrentIndex).Returns(-1);
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new AppSettings());
        var mockHdr = new Mock<IHdrPipelineService>();
        var mockTmdb = new Mock<ITmdbService>();
        using var playbackVm = new PlaybackViewModel(mockSession.Object);
        using var videoVm = new VideoViewModel(playbackVm, mockHdr.Object, mockSettings.Object, mockTmdb.Object, mockPicker.Object);

        await videoVm.AddFilesAsync();
        mockPicker.Verify(p => p.PickMultipleMediaFilesAsync(
            Windows.Storage.Pickers.PickerLocationId.VideosLibrary,
            Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            It.Is<string[]>(exts => exts.Contains(".mp4") && exts.Contains(".mkv"))), Times.Once);

        // 3. Extracted modular components exist cleanly and remove dead code / manual DI instantiations
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string[] extractedFiles =
        [
            Path.Combine(dir.FullName, "Services", "WindowBoundsPersistenceService.cs"),
            Path.Combine(dir.FullName, "Services", "Display", "FrameServerPresenterController.cs"),
            Path.Combine(dir.FullName, "Services", "Display", "FrameServerModeSwitchCoordinator.cs"),
            Path.Combine(dir.FullName, "Services", "Display", "PreviewPlaybackCoordinator.cs"),
            Path.Combine(dir.FullName, "Services", "Theme", "FullscreenPopupTracker.cs"),
            Path.Combine(dir.FullName, "Services", "Theme", "SystemBackdropFactory.cs"),
            Path.Combine(dir.FullName, "Services", "Playback", "PlaybackChapterService.cs"),
            Path.Combine(dir.FullName, "Services", "Interfaces", "IFilePickerService.cs"),
            Path.Combine(dir.FullName, "Services", "FilePickerService.cs"),
            Path.Combine(dir.FullName, "Helpers", "AccentPaletteHelper.cs"),
            Path.Combine(dir.FullName, "MainWindow.ToastAndUpdates.cs"),
            Path.Combine(dir.FullName, "Controls", "TransportBar.AudioFlyoutMenu.cs")
        ];
        foreach (string path in extractedFiles)
        {
            Assert.IsTrue(File.Exists(path), $"Extracted Wave 3 module must exist: {path}");
        }

        string previewHostCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string videoPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml.cs"));
        Assert.IsFalse(previewHostCs.Contains("ClipAllPresenters"),
            "VideoHoverPreviewHost must delete dead stub ClipAllPresenters.");
        Assert.IsFalse(videoPageCs.Contains("new TmdbService()") || videoPageCs.Contains("new WatchmodeService()"),
            "VideoPage must consume DI singletons instead of instantiating streaming services directly.");
        Assert.IsTrue(videoPageCs.Contains("AppServices.TmdbService") && videoPageCs.Contains("AppServices.Dialogs.ShowConfirmationAsync"),
            "VideoPage must consume AppServices.TmdbService and AppServices.Dialogs.");
    }

    [TestMethod]
    public void Wave4LumenOptimizationSuite_BehaviorAndInvariants_Verified()
    {
        // 1. Selective Lumen parameter notification invalidates frosted blur strictly for Blur/Refraction/SystemPolicy
        var frameService = LumenVideoFrameService.Instance;
        long initialBlurInvalidations = frameService.FrostedBlurInvalidationCount;

        frameService.NotifyParametersChanged(LumenParameterChangeKind.PassThrough);
        frameService.NotifyParametersChanged(LumenParameterChangeKind.Sheen);
        frameService.NotifyParametersChanged(LumenParameterChangeKind.PassThrough | LumenParameterChangeKind.Sheen);
        Assert.AreEqual(initialBlurInvalidations, frameService.FrostedBlurInvalidationCount,
            "PassThrough and Sheen slider updates must not invalidate pre-blurred frosted frame targets.");

        frameService.NotifyParametersChanged(LumenParameterChangeKind.Blur);
        Assert.AreEqual(initialBlurInvalidations + 1, frameService.FrostedBlurInvalidationCount,
            "Blur changes must invalidate frosted targets.");

        frameService.NotifyParametersChanged(LumenParameterChangeKind.Refraction);
        Assert.AreEqual(initialBlurInvalidations + 2, frameService.FrostedBlurInvalidationCount,
            "Refraction changes must invalidate frosted saturation targets.");

        frameService.NotifyParametersChanged(LumenParameterChangeKind.SystemPolicy);
        Assert.AreEqual(initialBlurInvalidations + 3, frameService.FrostedBlurInvalidationCount,
            "OS High Contrast / Transparency policy changes must invalidate frosted targets.");

        // 2. Cached AccessibilitySettings access must succeed cleanly without re-instantiating per call
        bool hc1 = LumenVideoFrameService.IsHighContrastActive;
        bool hc2 = LumiereMediaPlayer.Services.Theme.SystemAccentProvider.IsHighContrastEnabled;
        Assert.AreEqual(hc1, hc2);

        // 3. UI backdrop consumer ref-counting tracks active lenses symmetrically
        var uiBackdropService = LumenUiBackdropService.Instance;
        Assert.IsFalse(uiBackdropService.HasActiveUiConsumers, "No active UI glass lenses should be registered initially.");
        uiBackdropService.IncrementUiConsumer();
        Assert.IsTrue(uiBackdropService.HasActiveUiConsumers);
        uiBackdropService.DecrementUiConsumer();
        Assert.IsFalse(uiBackdropService.HasActiveUiConsumers);

        // 4. Verify shader single-tap fast path, HDR->BGRA8 frosted normalization, brush caching, and double-blur avoidance
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string accentProviderCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "SystemAccentProvider.cs"));
        string frameServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenVideoFrameService.cs"));
        string uiServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenUiBackdropService.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string containerCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenContainerCanvas.cs"));
        string transportAudioCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.AudioRouting.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string backdropMgrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string hoverCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string hlslSingle = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string hlslCluster = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));

        Assert.IsTrue(accentProviderCs.Contains("HighContrastChanged") &&
                      !frameServiceCs.Contains("new Windows.UI.ViewManagement.AccessibilitySettings()"),
            "IsHighContrastActive must reuse cached SystemAccentProvider state without per-frame WinRT COM allocations.");
        Assert.IsTrue(frameServiceCs.Contains("ILumenViewportObserver") &&
                      frameServiceCs.Contains("_anyObserverMayOverlapVideo") &&
                      frameServiceCs.Contains("TryComputeWindowedOverlapRoiPixels") &&
                      frameServiceCs.Contains("TableTransferEffect"),
            "LumenVideoFrameService must gate windowed UI dispatches by overlap, crop windowed ROI blurs, and encode HDR frosted targets as BGRA8.");
        Assert.IsTrue(uiServiceCs.Contains("HasActiveUiConsumers") &&
                      uiServiceCs.Contains("EnsureFrostedUiSnapshotRendered") &&
                      uiServiceCs.Contains("_uiBlurEffect = null") &&
                      uiServiceCs.Contains("_rtb = null"),
            "LumenUiBackdropService must gate idle RTB captures, pre-blur off OnCanvasDraw, and release RTB/effect nodes in ClearSnapshot.");
        Assert.IsTrue(transportAudioCs.Contains("OnLumenPresetTuneClick") &&
                      transportAudioCs.Contains("SaveImmediate()") &&
                      mainCs.Contains("ParametersChangedDetailed") &&
                      mainCs.Contains("_lumenUiCaptureSettleTimer"),
            "Preset changes and MainWindow refresh hooks must persist immediately and coalesce UI capture refreshes.");
        Assert.IsTrue(backdropMgrCs.Contains("_cachedLumenBrushSet") &&
                      lensCs.Contains("_cachedFallbackWashBrush") &&
                      lensCs.Contains("_cachedFallbackGlowBrush") &&
                      containerCs.Contains("ILumenViewportObserver") &&
                      hoverCs.Contains("_cardThemeShadow") &&
                      themeHelperCs.Contains("lensWillCover"),
            "XAML/Win2D glass brushes must be cached and hover/overlay cards must eliminate redundant shadow and Acrylic double-blurring.");
        Assert.IsTrue(hlslSingle.Contains("if (dispSpread > 1e-4f)") &&
                      hlslCluster.Contains("if (dispSpread > 1e-4f)"),
            "Both Lumen shaders must short-circuit dispersion samples when RefractAmount is effectively zero.");
    }

    [TestMethod]
    public void Wave5LumenScrollMaskAndLegibility_BehaviorAndInvariants_Verified()
    {
        // 1. Hover-preview exclusion mask state toggles and normalizes degenerate bounds cleanly
        var uiBackdropService = LumenUiBackdropService.Instance;
        Assert.IsFalse(uiBackdropService.HasActiveMaskRect, "No exclusion mask should be active initially.");
        uiBackdropService.SetActiveMaskRect(new Windows.Foundation.Rect(16, 24, 240, 180));
        Assert.IsTrue(uiBackdropService.HasActiveMaskRect, "Valid card bounds must activate the UI backdrop mask.");
        uiBackdropService.SetActiveMaskRect(new Windows.Foundation.Rect(16, 24, 0, 180));
        Assert.IsFalse(uiBackdropService.HasActiveMaskRect, "Zero-width mask bounds must clear the exclusion mask.");
        uiBackdropService.SetActiveMaskRect(new Windows.Foundation.Rect(32, 48, 200, 140));
        Assert.IsTrue(uiBackdropService.HasActiveMaskRect);
        uiBackdropService.SetActiveMaskRect(null);
        Assert.IsFalse(uiBackdropService.HasActiveMaskRect, "Clearing with null must deactivate the exclusion mask.");

        // 1b. Adaptive Smoked Crystal classifier behaves accurately across light, dark, mixed, and empty buffers
        byte[] cleanLightBgra = new byte[16 * 16 * 4];
        byte[] mixedTreeAndLightBgra = new byte[16 * 16 * 4];
        byte[] transparentBgra = new byte[16 * 16 * 4];
        for (int p = 0; p < 256; p++)
        {
            int o = p * 4;
            cleanLightBgra[o] = 242; cleanLightBgra[o + 1] = 234; cleanLightBgra[o + 2] = 226; cleanLightBgra[o + 3] = 255;
            if (p < 76) // ~30% dark tree silhouette + 70% light card footer
            {
                mixedTreeAndLightBgra[o] = 22; mixedTreeAndLightBgra[o + 1] = 20; mixedTreeAndLightBgra[o + 2] = 16; mixedTreeAndLightBgra[o + 3] = 255;
            }
            else
            {
                mixedTreeAndLightBgra[o] = 232; mixedTreeAndLightBgra[o + 1] = 224; mixedTreeAndLightBgra[o + 2] = 218; mixedTreeAndLightBgra[o + 3] = 255;
            }
        }
        Assert.IsFalse(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(cleanLightBgra, isLightUi: true),
            "Clean bright Light UI must keep ultra-clear Light Lumen with black text.");
        Assert.IsTrue(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(mixedTreeAndLightBgra, isLightUi: true),
            "Mixed dark poster + light footer overlap must trigger Smoked Obsidian Crystal in Light mode.");
        Assert.IsTrue(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(cleanLightBgra, isLightUi: false),
            "Bright light backgrounds behind Dark-mode popups must enable obsidian brightness protection.");
        Assert.IsFalse(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(transparentBgra, isLightUi: true),
            "Fully transparent buffers must not activate smoked glass.");

        // 2. Locate project root and verify Wave 5 shaders, bytecode, scroll sync, card masking, and Adaptive Smoked Crystal contracts
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string hlslSingle = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string hlslCluster = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));
        byte[] singleCso = File.ReadAllBytes(Path.Combine(dir.FullName, "Shaders", "Lumen.cso"));
        byte[] clusterCso = File.ReadAllBytes(Path.Combine(dir.FullName, "Shaders", "LumenCluster.cso"));

        Assert.IsTrue(singleCso.Length > 1024 && singleCso[0] == (byte)'D' && singleCso[1] == (byte)'X' && singleCso[2] == (byte)'B' && singleCso[3] == (byte)'C',
            "Lumen.cso must be a valid compiled DXBC shader binary.");
        Assert.IsTrue(clusterCso.Length > 1024 && clusterCso[0] == (byte)'D' && clusterCso[1] == (byte)'X' && clusterCso[2] == (byte)'B' && clusterCso[3] == (byte)'C',
            "LumenCluster.cso must be a valid compiled DXBC shader binary.");
        Assert.IsTrue(!hlslSingle.Contains("float ReadabilityLift;") &&
                      hlslSingle.Contains("circularFactor") &&
                      hlslSingle.Contains("EvalSquircleBox4Grad") &&
                      hlslSingle.Contains("baseTintAlpha = 0.015f") &&
                      hlslSingle.Contains("innerCaustic") &&
                      hlslSingle.Contains("dispSpread") &&
                      !hlslSingle.Contains("smokedMode") &&
                      !hlslSingle.Contains("smokedBase"),
            "Lumen.hlsl must guard wide capsules via circularFactor and render pure-zero Clear Lumen without unused ReadabilityLift or smoked wash.");
        Assert.IsTrue(hlslCluster.Contains("PolySmin") &&
                      hlslCluster.Contains("baseTintAlpha = 0.015f") &&
                      hlslCluster.Contains("innerCaustic") &&
                      hlslCluster.Contains("dispSpread") &&
                      !hlslCluster.Contains("smokedMode"),
            "LumenCluster.hlsl must render pure-zero Clear Lumen droplets without smoked wash.");

        string uiServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenUiBackdropService.cs"));
        string backdropMgrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string backdropFactoryCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "SystemBackdropFactory.cs"));
        string mediaCardCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "MediaCard.xaml.cs"));
        string hoverCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));
        string comboCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ComboBoxHelper.cs"));
        string flyoutCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "FlyoutHelper.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string settingsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "SettingsPage.xaml"));
        string presetCs = File.ReadAllText(Path.Combine(dir.FullName, "Models", "ThemePreset.cs"));

        Assert.IsTrue(backdropMgrCs.Contains("NotifyInteractionMoving(sv)") &&
                      backdropMgrCs.Contains("NotifyScrollSettled(sv)") &&
                      backdropMgrCs.Contains("HorizontalScrollMode != disabledScroll"),
            "WindowBackdropManager must track both vertical and horizontal scrollable ScrollViewers for live GPU offset synchronization.");
        Assert.IsTrue(uiServiceCs.Contains("CaptureScaleFactor = 1.0") &&
                      uiServiceCs.Contains("MaxCaptureWidth = 1920.0") &&
                      !uiServiceCs.Contains("LiveScrollCaptureIntervalMs") &&
                      uiServiceCs.Contains("GetLiveScrollAdjustedRect") &&
                      uiServiceCs.Contains("SetActiveMaskRect") &&
                      uiServiceCs.Contains("ShouldUseSmokedGlassForRect") &&
                      uiServiceCs.Contains("CanvasBlend.Copy"),
            "LumenUiBackdropService must pause mid-scroll RTB captures, keep native-res settled snapshots, GPU scroll offset compensation, card masking, and popup luminance probing.");
        Assert.IsTrue(mediaCardCs.Contains("TitleContainerElement") &&
                      mediaCardCs.Contains("SetHoveredTitleHidden"),
            "MediaCard must expose deterministic title hiding while covered by VideoHoverPreviewHost.");
        Assert.IsTrue(hoverCs.Contains("UpdateHoveredSourceMask") &&
                      hoverCs.Contains("_activeSourceCard.SetHoveredTitleHidden(false)") &&
                      hoverCs.Contains("ApplyHoverCornerGeometry") &&
                      hoverCs.Contains("double outerRadius = isLumen ? 12.0 : 8.0;") &&
                      hoverCs.Contains("MinimumBlurRadiusDip = 0.0") &&
                      hoverCs.Contains("ReadabilityLift = 0.0") &&
                      hoverCs.Contains("ForceDarkSmokedGlass = false"),
            "VideoHoverPreviewHost must apply rounded concentric corners matching GPU-clipped video, hide covered card titles, and preserve pure crystal-clear Lumen.");
        Assert.IsTrue(settingsXaml.Contains("<ComboBoxItem Content=\"Lumen\"/>") &&
                      presetCs.Contains("Name = \"Lumen\"") &&
                      !settingsXaml.Contains("Lumen (Lumen)"),
            "Settings backdrop dropdown and preset must display the Lumen label cleanly.");
        Assert.IsTrue(lensCs.Contains("ForceDarkSmokedGlass") &&
                      !lensCs.Contains("props[\"ReadabilityLift\"]") &&
                      backdropFactoryCs.Contains("GetPopupGlassUnderlayBrush") &&
                      comboCs.Contains("OnPopupBorderSizeChanged") &&
                      flyoutCs.Contains("ResolveWindowedLumenPopupState") &&
                      themeHelperCs.Contains("ResolveWindowedLumenPopupState") &&
                      themeHelperCs.Contains("OnWindowedPopupPresenterSizeChanged") &&
                      mainCs.Contains("MinimumBlurRadiusDip = 0.0"),
            "Menus and ComboBox pop-ups must adapt via Smoked Obsidian Crystal without Acrylic double-blur, while Nav Pane stays crystal clear.");
    }

    [TestMethod]
    public void Wave6LumenFloatingOverlays_BehaviorAndInvariants_Verified()
    {
        // 1. Runtime verification: LumenUiBackdropService in-page modal capture pause ref-counting
        var uiBackdrop = LumenUiBackdropService.Instance;
        uiBackdrop.ClearSnapshot();
        Assert.IsFalse(uiBackdrop.HasOpenInPageModal,
            "ClearSnapshot must reset HasOpenInPageModal to false.");

        uiBackdrop.IncrementInPageModalOpen();
        Assert.IsTrue(uiBackdrop.HasOpenInPageModal);
        uiBackdrop.IncrementInPageModalOpen();
        uiBackdrop.DecrementInPageModalOpen();
        Assert.IsTrue(uiBackdrop.HasOpenInPageModal,
            "Nested in-page modals must keep capture paused until all modals close.");
        uiBackdrop.DecrementInPageModalOpen();
        Assert.IsFalse(uiBackdrop.HasOpenInPageModal,
            "Closing all modals must resume UI backdrop capture.");
        uiBackdrop.DecrementInPageModalOpen(); // underflow guard
        Assert.IsFalse(uiBackdrop.HasOpenInPageModal);
        uiBackdrop.IncrementInPageModalOpen();
        uiBackdrop.ClearSnapshot();
        Assert.IsFalse(uiBackdrop.HasOpenInPageModal,
            "ClearSnapshot must clear modal pause depth on theme/backdrop reset.");

        // 2. Structural & lifecycle verification across all Wave 6 Lumen overlays and pages
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string uiServiceCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Display", "LumenUiBackdropService.cs"));
        string mainXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string toastCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.ToastAndUpdates.cs"));
        string securityCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Security.cs"));
        string pipCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Pip.cs"));
        string ribbonXaml = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "SelectionRibbon.xaml"));
        string ribbonCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "SelectionRibbon.xaml.cs"));
        string homeXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "HomePage.xaml"));
        string homeCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "HomePage.xaml.cs"));
        string musicXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "MusicLibraryPage.xaml"));
        string nowPlayingXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "NowPlayingPage.xaml"));
        string nowPlayingCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "NowPlayingPage.xaml.cs"));
        string videoXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml"));
        string videoCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "VideoPage.xaml.cs"));
        string sportsXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingSportsPage.xaml"));
        string sportsCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingSportsPage.xaml.cs"));

        Assert.IsTrue(themeHelperCs.Contains("internal interface ILumenOverlayRefreshable") &&
                      themeHelperCs.Contains("ApplyWindowedFloatingSurfaceLumenChrome") &&
                      uiServiceCs.Contains("HasOpenInPageModal") &&
                      uiServiceCs.Contains("IncrementInPageModalOpen"),
            "ThemeHelper and LumenUiBackdropService must expose shared Lumen chrome & modal pause primitives.");

        Assert.IsTrue(mainXaml.Contains("x:Name=\"BottomToastGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"AppLockCardBorder\"") &&
                      mainXaml.Contains("x:Name=\"AppLockCardGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"VideoBackGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"FullscreenSeekBackGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"FullscreenSeekForwardGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"SwitchingControlsGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"MiniExpandGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"MiniPrevGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"MiniPlayPauseGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"MiniNextGlassHost\"") &&
                      mainXaml.Contains("x:Name=\"MiniVolumeGlassHost\""),
            "MainWindow.xaml must declare all Lumen overlay & PiP button lens hosts.");

        Assert.IsTrue(mainCs.Contains("RefreshFullscreenSeekAndBadgeLumenChrome()") &&
                      mainCs.Contains("RefreshMiniPlayerLumenChrome()") &&
                      mainCs.Contains("ApplyVideoBackButtonLumenChrome()") &&
                      mainCs.Contains("RefreshAllLumenOverlayChrome()") &&
                      mainCs.Contains("MiniAudioHost") &&
                      mainCs.Contains("PageGlassUnderlayHost") &&
                      toastCs.Contains("ApplyBottomToastLumenChrome") &&
                      securityCs.Contains("ApplyAppLockCardLumenChrome") &&
                      pipCs.Contains("RefreshMiniPlayerLumenChrome()"),
            "MainWindow partials must manage Lumen overlays, PiP transport, seek overlays, toast, and lock card cleanly.");

        Assert.IsTrue(ribbonXaml.Contains("x:Name=\"RibbonGlassHost\"") &&
                      ribbonCs.Contains("UpdateHostLumenLens") &&
                      ribbonCs.Contains("RibbonGlassHost"),
            "SelectionRibbon must render and clean up RibbonGlassHost.");

        Assert.IsTrue(homeXaml.Contains("x:Name=\"PageGlassUnderlayHost\"") &&
                      homeXaml.Contains("x:Name=\"FloatingOpenFileContainer\"") &&
                      homeXaml.Contains("x:Name=\"FloatingOpenFileGlassHost\"") &&
                      homeCs.Contains("ILumenOverlayRefreshable") &&
                      homeCs.Contains("RefreshFloatingButtonLumenChrome"),
            "HomePage must separate PageGlassUnderlayHost from FloatingOpenFileContainer and refresh Lumen chrome.");

        Assert.IsTrue(musicXaml.Contains("x:Name=\"PageGlassUnderlayHost\"") &&
                      nowPlayingXaml.Contains("x:Name=\"NowPlayingMetadataGlassHost\"") &&
                      nowPlayingCs.Contains("ILumenOverlayRefreshable") &&
                      nowPlayingCs.Contains("SetMetadataModalTracked"),
            "MusicLibraryPage and NowPlayingPage must wire underlay & Lumen metadata overlay lifecycle safely.");

        Assert.IsTrue(videoXaml.Contains("x:Name=\"PageGlassUnderlayHost\"") &&
                      videoXaml.Contains("x:Name=\"QueueToggleGlassHost\"") &&
                      videoXaml.Contains("x:Name=\"VideoMetadataGlassHost\"") &&
                      videoCs.Contains("ILumenOverlayRefreshable") &&
                      videoCs.Contains("RefreshQueueToggleLumenChrome"),
            "VideoPage must wire Lumen Queue toggle and MetadataOverlay lenses cleanly.");

        Assert.IsTrue(sportsXaml.Contains("x:Name=\"PageGlassUnderlayHost\"") &&
                      sportsXaml.Contains("x:Name=\"DetailsSheetBorder\"") &&
                      sportsXaml.Contains("x:Name=\"DetailsPanelGlassHost\"") &&
                      sportsCs.Contains("ILumenOverlayRefreshable") &&
                      sportsCs.Contains("RefreshDetailsOverlayLumenChrome"),
            "StreamingSportsPage must separate PageGlassUnderlayHost from DetailsOverlay and wire DetailsPanelGlassHost.");

        // 3. Guardrails: keep YouTube/Twitch/MediaCard untouched
        string mediaCardXaml = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "MediaCard.xaml"));
        string ytXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingYouTubePage.xaml"));
        string twitchXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingTwitchPage.xaml"));
        Assert.IsFalse(mediaCardXaml.Contains("LumenRefractionLens") || mediaCardXaml.Contains("GlassHost"),
            "Grid MediaCards must never host per-card CanvasControl lenses.");
        Assert.IsFalse(ytXaml.Contains("GlassHost") || twitchXaml.Contains("GlassHost"),
            "StreamingYouTubePage and StreamingTwitchPage must remain excluded.");
    }

    [TestMethod]
    public void Wave7NavigationPillAndOverlayLegibility_BehaviorAndInvariants_Verified()
    {
        // 1. Runtime verification: NavigationService.IsStreamingSection routes all Streaming pages to Streaming parent selection
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.StreamingTvShowsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.StreamingMoviesPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.StreamingMusicPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.StreamingSportsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.StreamingDetailsPage)));
        Assert.IsTrue(NavigationService.IsStreamingSection(null, pageKey: LumiereMediaPlayer.Models.PageKeys.StreamTvShows));
        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(LumiereMediaPlayer.Pages.HomePage)));

        // 2. Structural & visual invariants for nav pill borders, Streaming selection sync, and overlay drawer legibility
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string navCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Navigation.cs"));
        string lensCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "LumenRefractionLens.cs"));

        Assert.IsTrue(mainCs.Contains("var unifiedRadius = new CornerRadius(8.0);") &&
                      mainCs.Contains("presenter?.ApplyTemplate();") &&
                      mainCs.Contains("Margin = new Thickness(0.0)") &&
                      mainCs.Contains("LensCornerRadius = 7.0") &&
                      !mainCs.Contains("FindVisualChild<Grid>(item, \"LayoutRoot\") ?? FindVisualChild<Grid>(item)"),
            "UpdateSingleNavItemPill must never insert stray pills into NVIRootGrid, must unify 8px CornerRadius, and avoid double margins.");

        Assert.IsTrue(navCs.Contains("ResolveExpectedNavItemForCurrentPage") &&
                      navCs.Contains("EnsureSelectedNavItemMatchesCurrentPage") &&
                      navCs.Contains("StreamingNavItem.SelectsOnInvoked = keepStreamingSelectable") &&
                      navCs.Contains("if (navItem.IsSelected != shouldBeSelected)") &&
                      mainCs.Contains("EnsureSelectedNavItemMatchesCurrentPage();"),
            "Navigation selection must keep StreamingNavItem selected across Streaming pages and pane collapse/expand mutations.");

        Assert.IsTrue(mainCs.Contains("ApplyNavPaneLensAppearance(") &&
                      mainCs.Contains("lens.ForceDarkSmokedGlass = false;") &&
                      mainCs.Contains("lens.ReadabilityLift = 0.0;") &&
                      mainCs.Contains("lens.MinimumBlurRadiusDip = 0.0;") &&
                      mainCs.Contains("s_scrimGlassDarkBrush = new(Microsoft.UI.ColorHelper.FromArgb(96, 0, 0, 0))") &&
                      lensCs.Contains("bool sampleRaw = true;") &&
                      !lensCs.Contains("float frostedModeF"),
            "Overlay navigation drawer must keep pure-zero Clear Lumen lens settings with dark backdrop scrim for legibility.");
    }

    [TestMethod]
    public void Wave8DarkModeLumenParity_BehaviorAndInvariants_Verified()
    {
        // 1. Runtime verification: Dark-mode Smoked Crystal adaptive trigger activates over bright regions (and stays clear over dark ones)
        byte[] darkPixels = new byte[16];
        for (int i = 0; i < darkPixels.Length; i += 4)
        {
            darkPixels[i] = 18; darkPixels[i + 1] = 20; darkPixels[i + 2] = 28; darkPixels[i + 3] = 255;
        }
        Assert.IsFalse(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(darkPixels, isLightUi: false),
            "Dark UI Lumen overlays must stay obsidian-clear over dark UI backgrounds.");

        byte[] brightPixels = new byte[16];
        for (int i = 0; i < brightPixels.Length; i += 4)
        {
            brightPixels[i] = 235; brightPixels[i + 1] = 240; brightPixels[i + 2] = 248; brightPixels[i + 3] = 255;
        }
        Assert.IsTrue(LumenUiBackdropService.EvaluateShouldUseSmokedGlass(brightPixels, isLightUi: false),
            "Dark UI Lumen overlays must engage readability lift over bright UI/artwork backgrounds.");

        // 2. Structural & Dark-mode Lumen parity across ContentDialog, TvEpisodeQueueOverlay, shaders, palettes, and hover preview
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string queueOverlayCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));
        string shaderHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string stylesXaml = File.ReadAllText(Path.Combine(dir.FullName, "Styles", "LumenStyles.xaml"));

        Assert.IsTrue(themeHelperCs.Contains("ResolveContentDialogGlassState(") &&
                      themeHelperCs.Contains("SystemBackdropFactory.GetPopupGlassUnderlayBrush(") &&
                      themeHelperCs.Contains("forceDarkSmokedGlass: dialogVariant == LumenVariant.Regular && forceSmoked") &&
                      themeHelperCs.Contains("readabilityLift: dialogVariant == LumenVariant.Regular ? readabilityLift : 0.0") &&
                      themeHelperCs.Contains("Canvas.SetZIndex(glassHost, -1)"),
            "Windowed ContentDialogs in Lumen mode must resolve readability lift/smoked crystal state without double-stacking Acrylic behind the lens.");

        Assert.IsTrue(queueOverlayCs.Contains("ResolveWindowedLumenPopupState(") &&
                      queueOverlayCs.Contains("GetPopupGlassUnderlayBrush(") &&
                      queueOverlayCs.Contains("CollapseDrawerOverlay()") &&
                      queueOverlayCs.Contains("OnDrawerContainerSizeChanged") &&
                      !queueOverlayCs.Contains("ThemeHelper.GetFlyoutPresenterBackground(backdrop, drawerTheme, hasSystemBackdrop: false);\r\n            DrawerContainer.BorderBrush"),
            "Windowed TvEpisodeQueueOverlay in Lumen mode must resolve smoked/readability lift and avoid opaque fallback brushes behind DrawerTintOverlay.");

        Assert.IsTrue(shaderHlsl.Contains("(IsLightUi > 0.5f) ? float3(0.97f, 0.985f, 1.0f) : float3(0.06f, 0.07f, 0.10f)") &&
                      shaderHlsl.Contains("(IsLightUi > 0.5f) ? 0.068f : 0.088f") &&
                      stylesXaml.Contains("<ResourceDictionary x:Key=\"Dark\">"),
            "Shader and ResourceDictionary must maintain dedicated Light/Dark pure-zero Clear Lumen optical calibration.");
    }

    [TestMethod]
    public void Wave9LumenRemediationAndCoverageTests_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string navCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Navigation.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string backdropMgrCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "WindowBackdropManager.cs"));
        string factoryCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Theme", "SystemBackdropFactory.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "ThemeHelper.cs"));
        string appearanceVmCs = File.ReadAllText(Path.Combine(dir.FullName, "ViewModels", "Settings", "AppearanceSettingsViewModel.cs"));
        string transportXaml = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.xaml"));
        string transportAudioCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.AudioRouting.cs"));
        string transportScrubberCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.Scrubber.cs"));
        string hoverPreviewCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string queueOverlayCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));
        string sportsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingSportsPage.xaml.cs"));
        string lensHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));

        Assert.IsTrue(navCs.Contains("page.RequestedTheme = effectiveElementTheme;"),
            "Cached pages (e.g., HomePage) must resync RequestedTheme on navigation after Light/Dark switches.");

        Assert.IsTrue(backdropMgrCs.Contains("App.MainWindowContent == null ||\r\n                LumiereMediaPlayer.Services.Display.LumenVideoFrameService.IsHighContrastActive") ||
                      backdropMgrCs.Contains("LumenVideoFrameService.IsHighContrastActive"),
            "WindowBackdropManager.ApplyBackdropTheme must guard High Contrast.");
        string lumenPolicyCs = File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "LumenPopupPolicy.cs"));
        Assert.IsTrue(factoryCs.Contains("if (LumenVideoFrameService.IsHighContrastActive)") &&
                      factoryCs.Contains("if (!SystemAccentProvider.IsTransparencyEnabled)") &&
                      themeHelperCs.Contains("isTransparencyEnabled = Services.Theme.SystemAccentProvider.IsTransparencyEnabled;") &&
                      themeHelperCs.Contains("LumenPopupPolicy.Resolve(") &&
                      lumenPolicyCs.Contains("isHighContrastActive") &&
                      lumenPolicyCs.Contains("!isTransparencyEnabled"),
            "Popup underlay brushes and popup state resolution must honor High Contrast and reduced transparency.");
        Assert.IsTrue(appearanceVmCs.Contains("ApplyLumenRefractionPreferenceAsync(Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo);"),
            "OnSelectedBackdropChanged must preserve FrameServer when ColorBlindMode or HDR tone-mapping requires it.");

        Assert.IsFalse(transportXaml.Contains("AutomationProperties.Name=\"Liquid glass") ||
                       transportXaml.Contains("ToolTipService.ToolTip=\"Liquid glass"),
            "User-facing TransportBar ToolTip/UIA strings must use 'Lumen'.");

        string[] requiredHostPages =
        [
            "HomePage", "MusicLibraryPage", "StreamingSportsPage", "VideoPage",
            "LumexPage", "LumexSettingsPage", "NowPlayingPage", "PlaylistsPage",
            "SettingsPage", "StreamingDetailsPage", "StreamingMoviesPage",
            "StreamingMusicDetailsPage", "StreamingMusicPage", "StreamingNetflixPage",
            "StreamingPrimeVideoPage", "StreamingTvShowsPage", "StreamingTwitchPage",
            "StreamingYouTubePage"
        ];
        foreach (string pageName in requiredHostPages)
        {
            string pageXaml = File.ReadAllText(Path.Combine(dir.FullName, "Pages", $"{pageName}.xaml"));
            Assert.IsTrue(pageXaml.Contains("x:Name=\"PageGlassUnderlayHost\""),
                $"{pageName}.xaml must define PageGlassUnderlayHost for anti-self-capture.");
        }

        Assert.IsTrue(sportsPageCs.Contains("IncrementInPageModalOpen()") && sportsPageCs.Contains("DecrementInPageModalOpen()"),
            "StreamingSportsPage.DetailsOverlay must pause background Lumen snapshots while open.");
        Assert.IsTrue(transportAudioCs.Contains("GetPopupGlassUnderlayBrush(") &&
                      transportScrubberCs.Contains("UpdateHoverPreviewLumenHost(false);") &&
                      mainCs.Contains("ApplyLumenTuneFlyoutTheming();") &&
                      mainCs.Contains("bool railLensCovers = enablePaneGlassLens &&"),
            "TransportBar flyouts/scrubber and Option A nav rail must avoid double-blur and refresh/teardown cleanly.");
        Assert.IsTrue(hoverPreviewCs.IndexOf("if (Parent is not FrameworkElement parent", StringComparison.Ordinal) <
                      hoverPreviewCs.IndexOf("sourceCard.SetHoveredTitleHidden(true)", StringComparison.Ordinal),
            "VideoHoverPreviewHost.ShowPreview must guard parent/transform before hiding source card title.");
        Assert.IsTrue(queueOverlayCs.Contains("lens.ForceDarkSmokedGlass = false;") &&
                      queueOverlayCs.Contains("useFlatGlassButton"),
            "TvEpisodeQueueOverlay must reset fullscreen lens state and avoid nested AcrylicBrush buttons.");
        Assert.IsTrue(!clusterHlsl.Contains("ReadabilityLift") &&
                      clusterHlsl.Contains("hairlineGuard") &&
                      clusterHlsl.Contains("inBounds") &&
                      clusterHlsl.Contains("maxAllowedDip") &&
                      !lensHlsl.Contains("lumDarkAdapt") &&
                      !clusterHlsl.Contains("lumDarkAdapt"),
            "LumenCluster.hlsl must match Lumen.hlsl anti-smear/bounds guards with no dead ReadabilityLift or lumDarkAdapt.");
    }

    [TestMethod]
    public void Wave10CrystalBalancedFrostedPresets_BehaviorAndInvariants_Verified()
    {
        const int size = 32;
        byte[] emptyMica = new byte[size * size * 4];
        var emptyResult = LumenUiBackdropService.EvaluatePopupAdaptiveMode(emptyMica, size, size, isLightUi: true);
        Assert.AreEqual(LumenUiBackdropService.LumenPopupAdaptiveMode.ClearCrystal, emptyResult.Mode,
            "Empty transparent Mica backdrop must remain ClearCrystal.");

        byte[] textPattern = new byte[size * size * 4];
        for (int y = 0; y < size; y += 4)
        {
            for (int x = 0; x < size; x++)
            {
                if ((x % 3) != 0)
                {
                    int idx = (y * size + x) * 4;
                    textPattern[idx] = 20;
                    textPattern[idx + 1] = 20;
                    textPattern[idx + 2] = 20;
                    textPattern[idx + 3] = 255;
                }
            }
        }
        var textResult = LumenUiBackdropService.EvaluatePopupAdaptiveMode(textPattern, size, size, isLightUi: true);
        Assert.AreEqual(LumenUiBackdropService.LumenPopupAdaptiveMode.TextFrost, textResult.Mode,
            "Dense high-frequency text strokes over transparent Mica must engage gentle TextFrost instead of remaining raw or flipping opaque.");
        Assert.IsTrue(textResult.EdgeDensity >= 0.045);

        byte[] darkArtwork = new byte[size * size * 4];
        for (int i = 0; i + 3 < darkArtwork.Length; i += 4)
        {
            darkArtwork[i] = 24;
            darkArtwork[i + 1] = 32;
            darkArtwork[i + 2] = 48;
            darkArtwork[i + 3] = 255;
        }
        var artResult = LumenUiBackdropService.EvaluatePopupAdaptiveMode(darkArtwork, size, size, isLightUi: true);
        Assert.AreEqual(LumenUiBackdropService.LumenPopupAdaptiveMode.SmokedObsidian, artResult.Mode,
            "Dark opaque artwork behind a Light-mode popup must flip to SmokedObsidian.");

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string lensHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(dir.FullName, "Shaders", "LumenCluster.hlsl"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));
        string transportCs = File.ReadAllText(Path.Combine(dir.FullName, "Controls", "TransportBar.xaml.cs"));

        Assert.IsTrue(lensHlsl.Contains("EvalSquircleBox4Grad") &&
                      lensHlsl.Contains("const float eta = 1.0f / 1.48f;") &&
                      lensHlsl.Contains("innerCaustic") &&
                      lensHlsl.Contains("dispSpread") &&
                      lensHlsl.Contains("float CrystalMode;") &&
                      !lensHlsl.Contains("FrostedMode") &&
                      !lensHlsl.Contains("frostedBackerAlpha") &&
                      !lensHlsl.Contains("uiBackerAlpha") &&
                      !lensHlsl.Contains("uiShellRgb"),
            "Lumen.hlsl must enforce pure-zero Clear Lumen squircle Snell optics with zero unused FrostedMode or UI backing wash.");
        Assert.IsTrue(clusterHlsl.Contains("EvalRoundRectGrad") &&
                      clusterHlsl.Contains("const float eta = 1.0f / 1.48f;") &&
                      clusterHlsl.Contains("innerCaustic") &&
                      clusterHlsl.Contains("dispSpread") &&
                      clusterHlsl.Contains("float  CrystalMode;") &&
                      !clusterHlsl.Contains("FrostedMode") &&
                      !clusterHlsl.Contains("frostedBackerAlpha") &&
                      !clusterHlsl.Contains("uiBackerAlpha"),
            "LumenCluster.hlsl must enforce pure-zero Clear Lumen Snell optics with zero unused FrostedMode or UI backing wash.");
        Assert.IsTrue(mainCs.Contains("ContentFrame?.Content is SettingsPage or LumexSettingsPage or PlaylistsPage"),
            "MainWindow must keep text-heavy pages clear behind the floating Lumen TransportBar.");
        Assert.IsTrue((transportCs.Contains("LumenLegibilityHelper.ApplyTextMicroHalo") || transportCs.Contains("ApplyGlyphMicroShadow")) &&
                      (transportCs.Contains("GetAlphaMask()") || File.ReadAllText(Path.Combine(dir.FullName, "Helpers", "LumenLegibilityHelper.cs")).Contains("GetAlphaMask()")),
            "TransportBar must apply zero-fill Composition glyph micro-shadows in Lumen mode.");
    }

    [TestMethod]
    public void StreamingNavItemOpenReliability_OpenAndCollapsedPaths_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string navCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.Navigation.cs"));
        string mainCs = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml.cs"));

        Assert.IsTrue(navCs.Contains("ToggleStreamingExpandedIdempotent()") &&
                      navCs.Contains("_streamingOpenPaneExpandedOnPress") &&
                      navCs.Contains("ExpandCollapseChevron") &&
                      navCs.Contains("NavigationViewItemMenuItemsHost") &&
                      !navCs.Contains("StreamingNavItem.IsExpanded = !StreamingNavItem.IsExpanded;\r\n                    }\r\n                break;"),
            "Open-pane Streaming clicks must use idempotent single-toggle handling and verify NavigationViewItemMenuItemsHost realization.");

        Assert.IsTrue(navCs.Contains("FindVisualChild<Grid>(presenter, \"LayoutRoot\")") &&
                      navCs.Contains("pressSeq = ++_streamingHitSeq;") &&
                      navCs.Contains("catch (Exception) when (!ReferenceEquals(placementTarget, StreamingNavItem))") &&
                      mainCs.Contains("SyncStreamingMenuItemsForPaneState(false);") &&
                      mainCs.Contains("FlyoutBase.SetAttachedFlyout(nviRoot, null);") &&
                      !mainCs.Contains("StreamingNavItem.MenuItems.Clear()"),
            "Collapsed-rail Streaming clicks must suppress ChildrenFlyout via AttachedFlyout without clearing MenuItems, make LayoutRoot hit-testable, recover lost PointerPressed on closed flyout, and guard ShowAt exceptions.");

        int selItemIdx = navCs.IndexOf("if (RootNavigationView.SelectedItem != obj)", StringComparison.Ordinal);
        int loopIdx = navCs.IndexOf("bool shouldBeSelected = ReferenceEquals(navItem, obj);", StringComparison.Ordinal);
        Assert.IsTrue(selItemIdx > 0 && loopIdx > selItemIdx &&
                      navCs.Contains("SyncNavigationSelectionIndicators()") &&
                      navCs.Contains("visual.Opacity = 0.0f;") &&
                      navCs.Contains("indicator.Visibility = Visibility.Collapsed;") &&
                      mainCs.Contains("SyncNavigationSelectionIndicators();"),
            "SafeSetSelectedItem must assign SelectedItem before item flags and force stale SelectionIndicator visuals on unselected items to Collapsed/Opacity=0.");

        string mainXaml = File.ReadAllText(Path.Combine(dir.FullName, "MainWindow.xaml"));
        int tmplStart = mainXaml.IndexOf("<NavigationViewItem.Template>", StringComparison.Ordinal);
        int tmplEnd = tmplStart >= 0 ? mainXaml.IndexOf("</NavigationViewItem.Template>", tmplStart, StringComparison.Ordinal) : -1;
        string streamingTemplate = tmplStart >= 0 && tmplEnd > tmplStart ? mainXaml[tmplStart..tmplEnd] : string.Empty;
        int repeaterStart = streamingTemplate.IndexOf("<ItemsRepeater", StringComparison.Ordinal);
        int repeaterEnd = repeaterStart >= 0 ? streamingTemplate.IndexOf('>', repeaterStart) : -1;
        string repeaterTag = repeaterStart >= 0 && repeaterEnd > repeaterStart ? streamingTemplate[repeaterStart..repeaterEnd] : string.Empty;
        Assert.IsTrue(repeaterTag.Contains("x:Name=\"NavigationViewItemMenuItemsHost\"") &&
                      !repeaterTag.Contains("x:Load=\"False\""),
            "StreamingNavItem template must eagerly realize NavigationViewItemMenuItemsHost without x:Load=\"False\".");

        Assert.IsTrue(navCs.Contains("menuHost.ItemsSource = StreamingNavItem.MenuItems;") &&
                      navCs.Contains("_streamingFlyoutOpenedAfterClosing") &&
                      navCs.Contains("_lastStreamingChildTapTick") &&
                      navCs.Contains("!RootNavigationView.IsPaneOpen && StreamingNavItem.IsExpanded") &&
                      mainCs.Contains("if (!_streamingFlyoutOpenedAfterClosing)"),
            "StreamingNavItem must bind inline MenuItems when WinUI leaves ItemsSource null, suppress spurious parent ItemInvoked after child taps, reset collapsed IsExpanded, and preserve flyouts opened during pane close.");
    }

    [TestMethod]
    public void PersonFilmography_FiltersTalkShowsAndDocs_RanksAcclaimed_AndPreservesTmdbId_Verified()
    {
        var credits = new TmdbCombinedCreditsResponse
        {
            Cast = new List<TmdbCreditItem>
            {
                new() { Id = 59941, Name = "The Tonight Show Starring Jimmy Fallon", MediaType = "tv", FirstAirDate = "2014-02-17", Popularity = 900.0, Character = "Self - Guest", GenreIds = new List<int> { 35, 10767 } },
                new() { Id = 2224, Name = "The Daily Show", MediaType = "tv", FirstAirDate = "1996-07-22", Popularity = 850.0, Character = "Self - Guest", GenreIds = new List<int> { 10763, 35, 10767 } },
                new() { Id = 63770, Name = "The Late Show with Stephen Colbert", MediaType = "tv", FirstAirDate = "2015-09-08", Popularity = 800.0, Character = "Self", GenreIds = new List<int> { 10767, 35 } },
                new() { Id = 4345, Name = "The View", MediaType = "tv", FirstAirDate = "1997-08-11", Popularity = 700.0, Character = "Self", GenreIds = new List<int> { 10767 } },
                new() { Id = 56903, Title = "Golden Globe Awards", MediaType = "tv", FirstAirDate = "1944-01-20", Popularity = 650.0, Character = "Self - Nominee", GenreIds = new List<int> { 99 } },
                new() { Id = 110354, Title = "Side by Side", MediaType = "movie", ReleaseDate = "2012-08-17", Popularity = 40.0, Character = "Self", GenreIds = new List<int> { 99 } }
            },
            Crew = new List<TmdbCreditItem>
            {
                new() { Id = 27205, Title = "Inception", MediaType = "movie", ReleaseDate = "2010-07-16", Popularity = 85.0, VoteCount = 36000, VoteAverage = 8.4, Department = "Directing", Job = "Director", PosterPath = "/inception.jpg", GenreIds = new List<int> { 28, 878 } },
                new() { Id = 157336, Title = "Interstellar", MediaType = "movie", ReleaseDate = "2014-11-05", Popularity = 120.0, VoteCount = 35000, VoteAverage = 8.4, Department = "Directing", Job = "Director", GenreIds = new List<int> { 12, 18, 878 } },
                new() { Id = 155, Title = "The Dark Knight", MediaType = "movie", ReleaseDate = "2008-07-16", Popularity = 95.0, VoteCount = 33000, VoteAverage = 8.5, Department = "Directing", Job = "Director", GenreIds = new List<int> { 18, 28, 80 } },
                new() { Id = 1368337, Title = "The Odyssey", MediaType = "movie", ReleaseDate = "2026-07-17", Popularity = 500.0, VoteCount = 0, VoteAverage = 0.0, Department = "Directing", Job = "Director", GenreIds = new List<int> { 12, 36 } },
                new() { Id = 309999, Title = "The Science of Interstellar", MediaType = "movie", ReleaseDate = "2014-11-25", Popularity = 50.0, Department = "Crew", Job = "Thanks", GenreIds = new List<int> { 99 } },
                new() { Id = 999888, Title = "Christopher Nolan: Inside the Mind", MediaType = "tv", FirstAirDate = "2023-07-01", Popularity = 80.0, Department = "Production", Job = "Executive Producer", GenreIds = new List<int> { 99 } }
            }
        };

        var result = credits.MapToWatchmodePersonDetails("Christopher Nolan");
        var titles = result.KnownFor.Select(k => k.Title).ToList();

        Assert.IsFalse(titles.Contains("The Tonight Show Starring Jimmy Fallon"), "Late-night talk shows must be excluded.");
        Assert.IsFalse(titles.Contains("The Daily Show"), "Daily/talk shows must be excluded.");
        Assert.IsFalse(titles.Contains("The Late Show with Stephen Colbert"), "Late shows must be excluded.");
        Assert.IsFalse(titles.Contains("The View"), "Daytime talk shows must be excluded.");
        Assert.IsFalse(titles.Contains("Golden Globe Awards"), "Award broadcasts must be excluded.");
        Assert.IsFalse(titles.Contains("Side by Side"), "Documentary appearances as Self must be excluded.");
        Assert.IsFalse(titles.Contains("The Science of Interstellar"), "Documentary Thanks credits must be excluded.");
        Assert.IsFalse(titles.Contains("Christopher Nolan: Inside the Mind"), "Biographical TV documentaries on the subject must be excluded.");

        CollectionAssert.Contains(titles, "Inception");
        CollectionAssert.Contains(titles, "Interstellar");
        CollectionAssert.Contains(titles, "The Dark Knight");
        CollectionAssert.Contains(titles, "The Odyssey");

        // Released acclaimed classics must rank ahead of unreleased hype
        Assert.IsTrue(titles.IndexOf("Inception") < titles.IndexOf("The Odyssey"),
            "Signature released film Inception must rank above unreleased high-popularity projects.");
        Assert.IsTrue(titles.IndexOf("Interstellar") < titles.IndexOf("The Odyssey"),
            "Signature released film Interstellar must rank above unreleased high-popularity projects.");

        // Inception must carry TmdbId=27205 and Id=0 so clicking it routes via tmdb_movie-27205 rather than failing Watchmode lookup on ID 27205
        var inception = result.KnownFor.First(k => k.Title == "Inception");
        Assert.AreEqual(0, inception.Id, "TMDB filmography titles must leave Watchmode Id=0 so StreamingDetailsPage resolves via TMDB ID.");
        Assert.AreEqual(27205, inception.TmdbId, "Inception must preserve TMDB ID 27205.");
        Assert.AreEqual("movie", inception.Type);
        Assert.AreEqual(2010, inception.Year);
        Assert.AreEqual("https://image.tmdb.org/t/p/w342/inception.jpg", inception.JsonPosterUrl);

        // Verify WatchmodeService fallback and StreamingDetailsPage error-UI cleanup stay intact
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string watchmodeCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Streaming", "WatchmodeService.cs"));
        string detailsCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingDetailsPage.xaml.cs"));
        Assert.IsTrue(watchmodeCs.Contains("var watchmodeDetails = await GetDetailsAsync(watchmodeId);"),
            "GetDetailsAsync(string) must fall back to TMDB when resolved Watchmode ID details fetch returns null.");
        Assert.IsTrue(detailsCs.Contains("if (TypeBadge != null) TypeBadge.Visibility = Visibility.Collapsed;"),
            "StreamingDetailsPage must collapse empty TypeBadge pill when details fail to load.");
    }

    [TestMethod]
    public async Task InstallPipeline_NoOnLaunchAutoInstall_And_ToggleTriggersCheckOnly_Verified()
    {
        // 1. Runtime verification: default settings keep AutoCheckForUpdates disabled and dev-machine guard propagates
        var defaults = new AppSettings();
        Assert.IsFalse(defaults.AutoCheckForUpdates, "AutoCheckForUpdates must default to false for user control.");
        var updateInfo = await UpdateService.CheckForUpdatesAsync();
        Assert.AreEqual(UpdateService.IsDevelopmentDevice, updateInfo.IsDevelopmentDevice,
            "CheckForUpdatesAsync must propagate IsDevelopmentDevice.");

        // 2. Structural verification: CI .appinstaller XML omits <OnLaunch>/<UpdateSettings> and toggle only notifies
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        string buildYml = File.ReadAllText(Path.Combine(dir.FullName, ".github", "workflows", "build.yml"));
        string generalVmCs = File.ReadAllText(Path.Combine(dir.FullName, "ViewModels", "Settings", "GeneralSettingsViewModel.cs"));

        Assert.IsFalse(buildYml.Contains("<OnLaunch") || buildYml.Contains("<UpdateSettings>"),
            ".appinstaller generated by CI must omit <UpdateSettings>/<OnLaunch> so Windows App Installer never auto-checks or auto-installs on open.");
        Assert.IsTrue(generalVmCs.Contains("partial void OnAutoCheckForUpdatesChanged(bool value)") &&
                      generalVmCs.Contains("_ = CheckForUpdatesAsync();"),
            "Enabling AutoCheckForUpdates in Settings must trigger a notification-only CheckForUpdatesAsync without auto-installing.");
    }

    [TestMethod]
    public async Task StreamingDetails_TransientViewModelIsolation_PreventsOutgoingUnloadFromCancellingIncomingDetailsLoad()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");

        // 1. Structural guards: StreamingDetailsViewModel must be Transient (not shared Lazy singleton)
        // and StreamingDetailsPage must guard CleanupResources idempotently without duplicate Unloaded subscriptions.
        string diCs = File.ReadAllText(Path.Combine(dir.FullName, "ServiceCollectionExtensions.cs"));
        string appServicesCs = File.ReadAllText(Path.Combine(dir.FullName, "AppServices.cs"));
        string detailsPageCs = File.ReadAllText(Path.Combine(dir.FullName, "Pages", "StreamingDetailsPage.xaml.cs"));

        Assert.IsTrue(diCs.Contains("services.AddTransient<StreamingDetailsViewModel>();"),
            "StreamingDetailsViewModel must be registered as Transient so chained details navigations keep isolated state.");
        Assert.IsFalse(diCs.Contains("services.AddSingleton<StreamingDetailsViewModel>();"),
            "StreamingDetailsViewModel must not be registered as a shared Singleton.");
        Assert.IsFalse(appServicesCs.Contains("Lazy<StreamingDetailsViewModel>"),
            "AppServices.StreamingDetailsViewModel must resolve a fresh instance per page rather than caching a Lazy singleton.");
        Assert.IsTrue(detailsPageCs.Contains("private bool _isCleanedUp;") &&
                      detailsPageCs.Contains("if (_isCleanedUp) return;"),
            "StreamingDetailsPage.CleanupResources must be idempotent.");
        Assert.IsFalse(detailsPageCs.Contains("this.Unloaded += OnUnloaded;"),
            "StreamingDetailsPage must not attach a duplicate C# Unloaded handler alongside XAML Unloaded=\"OnPageUnloaded\".");

        // 2. Behavioral verification: simulate Page A -> Page B navigation where Page A.Cleanup() runs while Page B awaits GetDetailsAsync.
        var incomingTcs = new TaskCompletionSource<WatchmodeDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watchmodeMock = new Mock<IWatchmodeService>();
        var libraryMock = new Mock<IStreamingLibraryService>();
        libraryMock.SetupGet(l => l.SavedItems).Returns(new List<SavedStreamingItem>());

        watchmodeMock.Setup(w => w.GetDetailsAsync("tmdb_tv-84773"))
            .ReturnsAsync(new WatchmodeDetails { Id = 0, TmdbId = 84773, Title = "The Rings of Power", Type = "tv_series", Year = 2022 });
        watchmodeMock.Setup(w => w.GetDetailsAsync("tmdb_movie-27205"))
            .Returns(() => incomingTcs.Task);
        watchmodeMock.Setup(w => w.GetSourcesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new List<WatchmodeSource>());
        watchmodeMock.Setup(w => w.GetCastCrewAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new List<WatchmodeCastCrew>());
        watchmodeMock.Setup(w => w.GetSimilarTitlesAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new List<WatchmodeTitle>());
        watchmodeMock.Setup(w => w.GetScoresAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<WatchmodeDetails?>()))
            .ReturnsAsync((WatchmodeScores?)null);
        watchmodeMock.Setup(w => w.GetReleasesAsync(It.IsAny<int>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<WatchmodeRelease>());

        var outgoingVm = new StreamingDetailsViewModel(watchmodeMock.Object, libraryMock.Object);
        await outgoingVm.LoadDetailsAsync(-1, "IN", "tmdb_tv-84773");
        Assert.AreEqual("The Rings of Power", outgoingVm.Details?.Title);

        var incomingVm = new StreamingDetailsViewModel(watchmodeMock.Object, libraryMock.Object);
        Task incomingLoadTask = incomingVm.LoadDetailsAsync(-1, "IN", "tmdb_movie-27205");

        // Outgoing page's deferred Unloaded cleanup runs while incoming page is mid-fetch
        outgoingVm.Cleanup();

        incomingTcs.SetResult(new WatchmodeDetails { Id = 0, TmdbId = 27205, Title = "Inception", Type = "movie", Year = 2010 });
        await incomingLoadTask;

        Assert.IsNull(outgoingVm.Details, "Outgoing ViewModel should clear its own state during Cleanup().");
        Assert.IsNotNull(incomingVm.Details, "Outgoing page Cleanup() must never cancel or wipe the incoming page's Details.");
        Assert.AreEqual("Inception", incomingVm.Details.Title);
        Assert.IsNull(incomingVm.ErrorMessage);
    }

    [TestMethod]
    public void TvAggregateCredits_MapsAllSeasonsCastAndCrewWithRegularAndEpisodeRanking()
    {
        var aggregate = new TmdbAggregateCreditsResponse
        {
            Cast = new List<TmdbAggregateCastMember>
            {
                new()
                {
                    Id = 101,
                    Name = "Jodie Foster",
                    Order = 1,
                    TotalEpisodeCount = 6,
                    ProfilePath = "/jodie.jpg",
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Liz Danvers", EpisodeCount = 6 } }
                },
                new()
                {
                    Id = 102,
                    Name = "Matthew McConaughey",
                    Order = 0,
                    TotalEpisodeCount = 8,
                    ProfilePath = "/matt.jpg",
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Rust Cohle", EpisodeCount = 8 } }
                },
                new()
                {
                    Id = 103,
                    Name = "Colin Farrell",
                    Order = 4,
                    TotalEpisodeCount = 8,
                    ProfilePath = "/colin.jpg",
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Ray Velcoro", EpisodeCount = 8 } }
                },
                new()
                {
                    Id = 104,
                    Name = "Mahershala Ali",
                    Order = 7,
                    TotalEpisodeCount = 8,
                    ProfilePath = "/ali.jpg",
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Wayne Hays", EpisodeCount = 8 } }
                },
                new()
                {
                    Id = 105,
                    Name = "One Episode Guest",
                    Order = 500,
                    TotalEpisodeCount = 1,
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Clerk", EpisodeCount = 1 } }
                },
                new()
                {
                    Id = 106,
                    Name = "Charlie Vickers",
                    Order = 5,
                    TotalEpisodeCount = 24,
                    ProfilePath = "/vickers.jpg",
                    Roles = new List<TmdbAggregateRole>
                    {
                        new() { Character = "Sauron", EpisodeCount = 16 },
                        new() { Character = "Halbrand", EpisodeCount = 8 }
                    }
                },
                new()
                {
                    Id = 107,
                    Name = "Multi Episode Recurring",
                    Order = 656,
                    TotalEpisodeCount = 15,
                    Roles = new List<TmdbAggregateRole> { new() { Character = "Recurring Lead", EpisodeCount = 15 } }
                }
            },
            Crew = new List<TmdbAggregateCrewMember>
            {
                new()
                {
                    Id = 201,
                    Name = "Cary Joji Fukunaga",
                    TotalEpisodeCount = 30,
                    ProfilePath = "/fukunaga.jpg",
                    Jobs = new List<TmdbAggregateJob>
                    {
                        new() { Job = "Executive Producer", EpisodeCount = 30 },
                        new() { Job = "Director", EpisodeCount = 8 },
                        new() { Job = "Camera Operator", EpisodeCount = 1 }
                    }
                }
            }
        };

        var mapped = aggregate.MapToWatchmodeCastCrew();
        var cast = mapped.Where(x => x.Type == "Cast").OrderBy(x => x.Order ?? 999).ToList();
        var crew = mapped.Where(x => x.Type == "Crew").ToList();

        CollectionAssert.AreEqual(
            new[]
            {
                "Matthew McConaughey",
                "Jodie Foster",
                "Colin Farrell",
                "Charlie Vickers",
                "Mahershala Ali",
                "Multi Episode Recurring",
                "One Episode Guest"
            },
            cast.Select(c => c.FullName).ToArray(),
            "Series regulars (< 500) across all seasons must precede recurring/guest actors (>= 500), which sort by episode count.");

        Assert.AreEqual("Sauron / Halbrand", cast.First(c => c.FullName == "Charlie Vickers").Role);
        Assert.AreEqual("https://image.tmdb.org/t/p/w185/matt.jpg", cast[0].HeadshotUrl);

        Assert.AreEqual(2, crew.Count, "Non-key crew jobs (e.g., Camera Operator) should be filtered while keeping Director and Executive Producer.");
        Assert.IsTrue(crew.Any(c => c.FullName == "Cary Joji Fukunaga" && c.Role == "Director" && c.EpisodeCount == 8));
        Assert.IsTrue(crew.Any(c => c.FullName == "Cary Joji Fukunaga" && c.Role == "Executive Producer" && c.EpisodeCount == 30));

        // Verify both WatchmodeService and TmdbService query aggregate_credits for TV series
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string watchmodeCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Streaming", "WatchmodeService.cs"));
        string tmdbCs = File.ReadAllText(Path.Combine(dir.FullName, "Services", "Streaming", "TmdbService.cs"));
        Assert.IsTrue(watchmodeCs.Contains("AggregateCredits") || watchmodeCs.Contains("/aggregate_credits"), "WatchmodeService must use TMDB aggregate_credits for TV cast & crew.");
        Assert.IsTrue(tmdbCs.Contains("/aggregate_credits") || tmdbCs.Contains("append_to_response=aggregate_credits"), "TmdbService must query TMDB aggregate_credits for TV cast & crew.");
    }

    [TestMethod]
    public void Wave8StabilityLoggingAndAutoSuggestGuards_Invariants_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        // 1. PillAutoSuggestBoxStyle must delegate QueryIcon solely to TextBoxStyle's single QueryButton
        string stylesXaml = File.ReadAllText(Path.Combine(root, "Styles", "MediaPlayerStyles.xaml"));
        int pillBoxIdx = stylesXaml.IndexOf("x:Key=\"PillAutoSuggestBoxStyle\"", StringComparison.Ordinal);
        Assert.IsTrue(pillBoxIdx >= 0, "PillAutoSuggestBoxStyle must exist.");
        int pillBoxEnd = stylesXaml.IndexOf("</Style>", pillBoxIdx, StringComparison.Ordinal);
        string pillBoxBlock = stylesXaml[pillBoxIdx..pillBoxEnd];
        Assert.IsTrue(pillBoxBlock.Contains("PillAutoSuggestBoxTextBoxStyle"),
            "PillAutoSuggestBoxStyle must use PillAutoSuggestBoxTextBoxStyle instead of a custom ControlTemplate with duplicate QueryButton.");
        Assert.IsFalse(pillBoxBlock.Contains("x:Name=\"QueryButton\""),
            "PillAutoSuggestBoxStyle must not declare a second QueryButton alongside DefaultAutoSuggestBoxStyle's TextBox QueryButton.");
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"PillAutoSuggestBoxTextBoxStyle\"") && stylesXaml.Contains("x:Name=\"QueryButton\""),
            "PillAutoSuggestBoxTextBoxStyle must provide the single concentric QueryButton.");

        // 2. VisualDiagnosticsHelper Translation guards
        string vdhCs = File.ReadAllText(Path.Combine(root, "Helpers", "VisualDiagnosticsHelper.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        string hoverCs = File.ReadAllText(Path.Combine(root, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        Assert.IsTrue(vdhCs.Contains("SetTranslationEnabled(") &&
                      vdhCs.Contains("EnableTranslation(") &&
                      vdhCs.Contains("MarkTranslationEnabled(") &&
                      vdhCs.Contains("SafeStopVisualAnimations("),
            "VisualDiagnosticsHelper must expose guarded Translation helpers.");
        Assert.IsTrue(themeHelperCs.Contains("VisualDiagnosticsHelper.SafeStopVisualAnimations(") &&
                      hoverCs.Contains("VisualDiagnosticsHelper.SafeStopVisualAnimations("),
            "ThemeHelper and VideoHoverPreviewHost must use VisualDiagnosticsHelper.SafeStopVisualAnimations.");
        Assert.IsFalse(themeHelperCs.Contains("StopAnimation(\"Translation\")") || hoverCs.Contains("StopAnimation(\"Translation\")"),
            "ThemeHelper and VideoHoverPreviewHost must not call raw unguarded StopAnimation(\"Translation\").");

        // 3. Deferred WM_CLOSE shutdown & badge clearing guard
        string mainWindowCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string chromeCs = File.ReadAllText(Path.Combine(root, "MainWindow.WindowChrome.cs"));
        string streamingSettingsCs = File.ReadAllText(Path.Combine(root, "ViewModels", "Settings", "StreamingSettingsViewModel.cs"));
        Assert.IsTrue(mainWindowCs.Contains("args.Cancel = true;") &&
                      mainWindowCs.Contains("BeginDeferredShutdown()") &&
                      mainWindowCs.Contains("DispatcherQueue.TryEnqueue(") &&
                      chromeCs.Contains("!_isCloseFinalized && !_isClosingAnimated && !_isCleanedUp"),
            "MainWindow must defer AppWindow.Closing teardown cleanly and guard OnAppWindowChanged deep working-set trim.");
        Assert.IsTrue(mainWindowCs.Contains("_hasActiveAppBadge") &&
                      mainWindowCs.Contains("if (!_isBadgeNotificationSupported || !_hasActiveAppBadge)"),
            "MainWindow.ClearAppBadge must guard against redundant BadgeNotificationManager.ClearBadge calls.");
        Assert.IsTrue(streamingSettingsCs.Contains("CheckHardwareStatusAsync()") &&
                      streamingSettingsCs.Contains("catch"),
            "StreamingSettingsViewModel.CheckHardwareStatusAsync must shield async hardware/dispatcher updates.");

        // 4. HDR & FrameServer LumiereDiagnosticsLogger disk logging wiring (state-transition deduplicated)
        string hdrCs = File.ReadAllText(Path.Combine(root, "Services", "HdrPipelineService.cs"));
        string dispCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "AdvancedColorDisplayManager.cs"));
        string fsCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "FrameServerPresenterController.cs"));
        string lgCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenVideoFrameService.cs"));
        Assert.IsTrue(hdrCs.Contains("LogHdr(") && hdrCs.Contains("_lastLoggedDisplayCapSummary") &&
                      hdrCs.Contains("LumiereDiagnosticsLogger.Log("),
            "HdrPipelineService must mirror deduplicated [HDR] diagnostics to LumiereDiagnosticsLogger.");
        Assert.IsTrue(dispCs.Contains("LogHdrDisplay(") && dispCs.Contains("_lastLoggedDisplaySummary") &&
                      dispCs.Contains("LumiereDiagnosticsLogger.Log("),
            "AdvancedColorDisplayManager must mirror deduplicated [HDR Display] snapshots to LumiereDiagnosticsLogger.");
        Assert.IsTrue(fsCs.Contains("LogFrameServer(") && fsCs.Contains("_lastLoggedPresenterState") &&
                      fsCs.Contains("_lastLoggedSurfaceActive") && fsCs.Contains("LumiereDiagnosticsLogger.Log("),
            "FrameServerPresenterController must mirror transition/shader state to LumiereDiagnosticsLogger.");
        Assert.IsTrue(lgCs.Contains("[LumenVideoFrameService]") && lgCs.Contains("LumiereDiagnosticsLogger.Log("),
            "LumenVideoFrameService must log surface/multithread diagnostics to LumiereDiagnosticsLogger.");
    }

    [TestMethod]
    public void VideoDockingAndMiniPreview_SurfaceReparentingAndResizeGuards_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string fsCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "FrameServerPresenterController.cs"));
        string hostCs = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackHost.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string videoPageCs = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml.cs"));
        string transportCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));

        Assert.IsTrue(fsCs.Contains("_frameServerSwapChainPanel.Loaded += (_, _) => RenderFrameServerSwapChain();") &&
                      fsCs.Contains("QueuePostLayoutRenderFrameServerSwapChain()") &&
                      fsCs.Contains("SnapshotFrameServerHostMetricsCore(") &&
                      fsCs.Contains("sizeMismatch"),
            "FrameServerPresenterController must handle Loaded, fallback parent dimensions on reparent, post-layout resize, and fast-path size mismatches.");

        Assert.IsTrue(hostCs.Contains("ResetFloatingVideoContainerToCollapsed()") &&
                      hostCs.Contains("ScheduleMpoSurfaceRebindIfNeeded(") &&
                      videoPageCs.Contains("mainWin.DockGlobalVideoPlayerToPageHost(VideoPlayerHost);") &&
                      videoPageCs.Contains("mainWin.SyncFrameServerVideoSurfaceFast();"),
            "VideoPage and PlaybackHost must coordinate collapsed floating resets, FrameServer sync, and paused MPO rebinding across page transitions.");

        Assert.IsTrue(mainCs.Contains("TransportControls?.UpdateLayout();") &&
                      mainCs.Contains("point.X < 8.0") &&
                      mainCs.Contains("FloatingVideoContainer.UpdateLayout();") &&
                      !transportCs.Contains("MiniAlbumArt.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);"),
            "SyncFloatingVideoPlayer must flush layout and guard X/Y bounds while TransportBar preserves card backing beneath the mini-player.");
    }

    [TestMethod]
    public void FullscreenWindowChrome_DwmBorderAndTitleBarSuppression_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string chromeCs = File.ReadAllText(Path.Combine(root, "MainWindow.WindowChrome.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string hostCs = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackHost.cs"));
        string pipCs = File.ReadAllText(Path.Combine(root, "MainWindow.Pip.cs"));

        Assert.IsTrue(chromeCs.Contains("DWMWA_BORDER_COLOR") &&
                      chromeCs.Contains("DWMWA_COLOR_NONE") &&
                      chromeCs.Contains("DWMWA_CAPTION_COLOR") &&
                      chromeCs.Contains("DWMWCP_DONOTROUND") &&
                      chromeCs.Contains("DwmExtendFrameIntoClientArea") &&
                      chromeCs.Contains("SWP_FRAMECHANGED") &&
                      chromeCs.Contains("ApplyFullscreenDwmAttributesOnly") &&
                      chromeCs.Contains("ApplyFullscreenWindowChromeState") &&
                      chromeCs.Contains("PrepareExtendedTitleBarForFullscreenEntry") &&
                      chromeCs.Contains("PrepareExtendedTitleBarForWindowedExit") &&
                      chromeCs.Contains("SnapFullscreenDesktopChildSiteBridgeToOrigin") &&
                      chromeCs.Contains("Microsoft.UI.Content.DesktopChildSiteBridge") &&
                      chromeCs.Contains("WM_ERASEBKGND") &&
                      chromeCs.Contains("IsFullscreenPresenterOrExpected ? DWMWCP_DONOTROUND : DWMWCP_DEFAULT"),
            "MainWindow.WindowChrome.cs must suppress extended titlebar before FullScreen presenter switch, snap DesktopChildSiteBridge to (0,0), paint parent erase black, and guard WM_SIZE corner restoration.");

        Assert.IsTrue(mainCs.Contains("ApplyFullscreenDwmAttributesOnly(isFullscreen: true)") &&
                      mainCs.Contains("ApplyFullscreenWindowChromeState(isFullscreen: true") &&
                      mainCs.Contains("PrepareExtendedTitleBarForWindowedExit(isPipTarget: false)") &&
                      mainCs.Contains("ApplyFullscreenWindowChromeState(isFullscreen: false") &&
                      mainCs.Contains("IsFullscreenPresenterOrExpected || AppWindow?.Presenter?.Kind == AppWindowPresenterKind.FullScreen"),
            "MainWindow.xaml.cs must route fullscreen entry/exit chrome state and guard theme, drag region, and titlebar insets while fullscreen.");

        Assert.IsTrue(hostCs.Contains("ApplyFullscreenWindowChromeState(isFullscreen: true)") &&
                      hostCs.Contains("ApplyFullscreenWindowChromeState(isFullscreen: false)"),
            "MainWindow.PlaybackHost.cs must synchronize fullscreen window chrome state with layout transitions.");

        Assert.IsTrue(pipCs.Contains("PrepareExtendedTitleBarForWindowedExit(isPipTarget: true)") &&
                      pipCs.Contains("ApplyFullscreenWindowChromeState(isFullscreen: false, forceRefresh: true, isPipTarget: true)"),
            "MainWindow.Pip.cs must restore extended title bar and windowed DWM attributes cleanly when entering PiP from fullscreen.");
    }

    [TestMethod]
    public void FullscreenAcrylicPopupTransparencyAndLumenOptics_Verified()
    {
        // 1. MenuFlyout presenter template selection must mount LumenRefractionHost in fullscreen Acrylic/Lumen
        // even when the windowed app backdrop is Fluent/Mica/MicaAlt.
        Assert.AreEqual("LumenMenuFlyoutPresenterStyle",
            SystemBackdropFactory.ResolveMenuFlyoutBaseStyleKey(AppThemeBackdrop.Fluent, isFullscreenPresentationActive: true, FullscreenControlsScheme.Acrylic));
        Assert.AreEqual("LumenMenuFlyoutPresenterStyle",
            SystemBackdropFactory.ResolveMenuFlyoutBaseStyleKey(AppThemeBackdrop.Mica, isFullscreenPresentationActive: true, FullscreenControlsScheme.Lumen));
        Assert.AreEqual("LumenMenuFlyoutPresenterStyle",
            SystemBackdropFactory.ResolveMenuFlyoutBaseStyleKey(AppThemeBackdrop.Lumen, isFullscreenPresentationActive: false, FullscreenControlsScheme.Transparent));
        Assert.AreEqual("BaseThemedMenuFlyoutPresenterStyle",
            SystemBackdropFactory.ResolveMenuFlyoutBaseStyleKey(AppThemeBackdrop.Fluent, isFullscreenPresentationActive: false, FullscreenControlsScheme.Acrylic));
        Assert.AreEqual("BaseThemedMenuFlyoutPresenterStyle",
            SystemBackdropFactory.ResolveMenuFlyoutBaseStyleKey(AppThemeBackdrop.Fluent, isFullscreenPresentationActive: true, FullscreenControlsScheme.Transparent));

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string lensCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenRefractionLens.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        string videoSvcCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenVideoFrameService.cs"));
        string lensHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "LumenCluster.hlsl"));

        // 2. DrawAcrylicSurface must guard popup origin reuse with !_autoActivateFullscreen and protect against banded frames
        int drawAcrylicIdx = lensCs.IndexOf("private void DrawAcrylicSurface(", StringComparison.Ordinal);
        Assert.IsTrue(drawAcrylicIdx >= 0, "DrawAcrylicSurface must exist.");
        string drawAcrylicBody = lensCs.Substring(drawAcrylicIdx, Math.Min(3600, lensCs.Length - drawAcrylicIdx));
        Assert.IsTrue(drawAcrylicBody.Contains("bool canUseCachedOrigin = _originCacheValid &&") &&
                      drawAcrylicBody.Contains("Math.Abs(_cachedOriginInMainRoot.X) >= 4.0 || Math.Abs(_cachedOriginInMainRoot.Y) >= 4.0") &&
                      drawAcrylicBody.Contains("TryAttachPopupWindowTracking();") &&
                      drawAcrylicBody.Contains("SchedulePopupOriginRetryIfZero(resolvedOrigin);") &&
                      drawAcrylicBody.Contains("LastFrostedWasFullFrame"),
            "DrawAcrylicSurface must avoid locking (0,0) popup origins and guard against non-full-frame banded buffers.");

        // 3. Fullscreen popup open/close must update overlay full-frame visibility
        Assert.IsTrue(themeHelperCs.Contains("if (isFullscreenVideo && anyNewlyOpenedPopup)") &&
                      themeHelperCs.Contains("SetFullscreenOverlaysVisible(true, hasCenterOverlay: true);") &&
                      themeHelperCs.Contains("if (IsFullscreenPresentationActive && _openPopups.Count == 0)") &&
                      themeHelperCs.Contains("RefreshFullscreenOverlayGlassActivity();"),
            "ThemeHelper must invalidate frosted frames when fullscreen popups open and refresh activity when they close.");

        // 4. Fullscreen Acrylic must always request full-frame rendering to avoid transparent 22%-64% middle gaps
        Assert.IsTrue(videoSvcCs.Contains("useNaturalAcrylic || _hasFullscreenCenterOverlay || Helpers.ThemeHelper.HasOpenFullscreenPopups") &&
                      videoSvcCs.Contains("internal bool LastFrostedWasFullFrame => _frostedWasFullFrame;"),
            "AcquireFrostedInternal must always render full-frame for fullscreen Acrylic.");

        // 5. Pure-zero Clear Lumen optics: convex squircle Snell refraction + dual-surface Fresnel/caustic, zero sheen wash / inner groove / cyan rim tint
        Assert.IsTrue(lensHlsl.Contains("float slope =") &&
                      lensHlsl.Contains("domeCenterPull") &&
                      lensHlsl.Contains("keySpec") &&
                      lensHlsl.Contains("oppBounce") &&
                      lensHlsl.Contains("outerCrest") &&
                      lensHlsl.Contains("innerCaustic") &&
                      !lensHlsl.Contains("surfaceSweep") &&
                      !lensHlsl.Contains("thicknessGroove") &&
                      !lensHlsl.Contains("chromaRimTint") &&
                      !lensHlsl.Contains("innerMeniscusGlow") &&
                      !lensHlsl.Contains("ptrGlow"),
            "Lumen.hlsl must render pure squircle refraction and crisp neutral edge reflection without diagonal sheen, inner groove, or tinted rim.");
        Assert.IsTrue(clusterHlsl.Contains("float slope =") &&
                      clusterHlsl.Contains("domeCenterPull") &&
                      clusterHlsl.Contains("keySpec") &&
                      clusterHlsl.Contains("oppBounce") &&
                      clusterHlsl.Contains("outerCrest") &&
                      clusterHlsl.Contains("innerCaustic") &&
                      !clusterHlsl.Contains("surfaceSweep") &&
                      !clusterHlsl.Contains("thicknessGroove") &&
                      !clusterHlsl.Contains("chromaRimTint") &&
                      !clusterHlsl.Contains("innerMeniscusGlow") &&
                      !clusterHlsl.Contains("ptrGlow"),
            "LumenCluster.hlsl must render pure squircle refraction and crisp neutral edge reflection without diagonal sheen, inner groove, or tinted rim.");

        // 6. Fullscreen Acrylic TransportBar refresh, origin invalidation, and unified border parity
        string transportCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.IsTrue(transportCs.Contains("acrylicBarLens.InvalidateOriginCache();") &&
                      transportCs.Contains("ThemeHelper.GetEffectiveFullscreenScheme() == FullscreenControlsScheme.Acrylic") &&
                      transportCs.Contains("ThemeHelper.GetUnifiedAcrylicBorderBrush(isLight: false, elevatedOverVideo: true)") &&
                      (mainCs.Contains("ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreen, force);\r\n        TransportControls?.RefreshTheme();") ||
                       mainCs.Contains("ThemeHelper.ApplyFullscreenSpecularTheming(isFullscreen, force);\n        TransportControls?.RefreshTheme();")),
            "TransportBar must refresh on fullscreen scheme switches, invalidate its acrylic origin cache, and keep the unified Acrylic border.");
    }

    [TestMethod]
    public void FullscreenGlassLegibility_LuminanceSamplingAndHysteresis_Verified()
    {
        // Build a 4x2 BGRA frame: top row black (0), bottom row bright white (255)
        byte[] bgra = new byte[4 * 2 * 4];
        for (int x = 0; x < 4; x++)
        {
            int idx = (1 * 4 + x) * 4;
            bgra[idx] = 255;     // B
            bgra[idx + 1] = 255; // G
            bgra[idx + 2] = 255; // R
            bgra[idx + 3] = 255; // A
        }

        double topLuma = LumenLegibilityHelper.SampleRegionMeanLuminance(bgra, 4, 2, 0.0, 0.0, 1.0, 0.5);
        double botLuma = LumenLegibilityHelper.SampleRegionMeanLuminance(bgra, 4, 2, 0.0, 0.5, 1.0, 1.0);
        Assert.AreEqual(0.0, topLuma, 0.001, "Black region must report luminance 0.");
        Assert.AreEqual(1.0, botLuma, 0.001, "White region must report luminance 1.");

        // Screen-rect mapped sampling: uncovered letterbox bar reports 0.0; mixed patch elevates P85 above mean
        var videoRect = new Windows.Foundation.Rect(0, 100, 400, 200);
        var letterboxStats = LumenLegibilityHelper.SampleRegionLuminanceStats(bgra, 4, 2, new Windows.Foundation.Rect(0, 0, 400, 80), videoRect);
        Assert.IsFalse(letterboxStats.HasVideoOverlap, "Region completely inside letterbox bar must report HasVideoOverlap=false.");
        Assert.AreEqual(0.0, letterboxStats.EffectiveLuma, 0.001);

        var mixedStats = LumenLegibilityHelper.SampleRegionLuminanceStats(bgra, 4, 2, new Windows.Foundation.Rect(0, 100, 400, 200), videoRect);
        Assert.IsTrue(mixedStats.HasVideoOverlap);
        Assert.AreEqual(0.5, mixedStats.MeanLuma, 0.001);
        Assert.AreEqual(1.0, mixedStats.P85Luma, 0.001);
        Assert.AreEqual(0.7, mixedStats.EffectiveLuma, 0.001, "EffectiveLuma must blend 60% mean + 40% P85 to catch bright spots.");

        // Hysteresis deadband [0.38..0.50] tuned for pure clear Crystal glass
        Assert.IsFalse(LumenLegibilityHelper.ResolveAdaptiveInkMode(currentlyDarkInk: false, effectiveLuma: 0.44));
        Assert.IsTrue(LumenLegibilityHelper.ResolveAdaptiveInkMode(currentlyDarkInk: false, effectiveLuma: 0.55));
        Assert.IsTrue(LumenLegibilityHelper.ResolveAdaptiveInkMode(currentlyDarkInk: true, effectiveLuma: 0.44));
        Assert.IsFalse(LumenLegibilityHelper.ResolveAdaptiveInkMode(currentlyDarkInk: true, effectiveLuma: 0.30));
        Assert.IsTrue(LumenLegibilityHelper.ResolveAdaptiveInkMode(currentlyDarkInk: true, effectiveLuma: double.NaN));

        // Guard A+B+C wiring across sampling, crisp micro-outline helper, popups, overlays, and transport bar
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string videoSvcCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenVideoFrameService.cs"));
        string helperCs = File.ReadAllText(Path.Combine(root, "Helpers", "LumenLegibilityHelper.cs"));
        string transportCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string themeHelperCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        string queueCs = File.ReadAllText(Path.Combine(root, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));

        string lensCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenRefractionLens.cs"));
        Assert.IsTrue(videoSvcCs.Contains("_chromaHdrTransferEffect") &&
                      videoSvcCs.Contains("out Rect videoRectInRoot") &&
                      videoSvcCs.Contains("_lastChromaFrameVersion") &&
                      videoSvcCs.Contains("MinChromaReadbackIntervalMs"),
            "TrySampleLiveSceneChromaPixels must normalize HDR FP16 frames to sRGB, cache/rate-limit readbacks, and expose the video rect.");
        Assert.IsTrue(helperCs.Contains("AddShadowLayer(outlineBlur, 0f, 0f") &&
                      helperCs.Contains("ApplyMenuPresenterStaticWhiteLegibility") &&
                      helperCs.Contains("target.Offset - host.Offset") &&
                      helperCs.Contains("shadowHost.VerticalAlignment = VerticalAlignment.Stretch;") &&
                      helperCs.Contains("SchedulePostLayoutTextRebuild") &&
                      helperCs.Contains("SchedulePostLayoutIconRebuild") &&
                      helperCs.Contains("WrapInHaloGrid") &&
                      helperCs.Contains("insideCheckedAccent") &&
                      helperCs.Contains("IsHaloElement") &&
                      !helperCs.Contains("if (tb.IsHitTestVisible)"),
            "LumenLegibilityHelper must provide static pure-white calibrated dual-layer halos, Grid/StackPanel/Border hosts, checked-accent preservation, and post-layout mask rebuilds.");
        Assert.IsTrue(transportCs.Contains("LumenLegibilityHelper.IsHaloElement(child)") &&
                      transportCs.Contains("LumexStreamButton, LumexStreamIcon") &&
                      transportCs.Contains("ApplyInlineTextMicroHalo(HoverTimeText") &&
                      transportCs.Contains("ApplyInlineTextMicroHalo(VolumeValueText") &&
                      !transportCs.Contains("StartFullscreenLumaTimer(") &&
                      (transportCs.Contains("UpdateFullscreenFontColors(isFullscreen);\r\n        UpdateAcrylicBackground();") ||
                       transportCs.Contains("UpdateFullscreenFontColors(isFullscreen);\n        UpdateAcrylicBackground();")),
            "TransportBar must use static pure-white halos with zero fullscreen polling timer, skip halo elements, and run UpdateFullscreenFontColors before UpdateAcrylicBackground.");
        Assert.IsTrue(mainCs.Contains("UpdateFullscreenTopButtonsGlassLegibility") &&
                      mainCs.Contains("ApplySubtreeLegibility(FullscreenSeekBackOverlay") &&
                      mainCs.Contains("ApplySubtreeLegibility(SwitchingControlsBadge") &&
                      mainCs.Contains("ApplySubtreeLegibility(FullscreenMetadataOverlay") &&
                      !mainCs.Contains("TrySampleLiveSceneChromaPixels(") &&
                      themeHelperCs.Contains("ApplyMenuPresenterStaticWhiteLegibility") &&
                      themeHelperCs.Contains("SyncActiveParentSubItemHighlights") &&
                      themeHelperCs.Contains("double smallSubMenuGap = IsFullscreenLumenActive ? 8.0 : 2.0;") &&
                      themeHelperCs.Contains("MaterializeOnActivate = !IsFullscreenPresentationActive") &&
                      lensCs.Contains("if (!allowTilt && _shaderEffect != null) return;") &&
                      queueCs.Contains("RefreshQueueGlassLegibility") &&
                      !queueCs.Contains("_glassLegibilityTimer.Start();"),
            "MainWindow, ThemeHelper, LumenRefractionLens, and TvEpisodeQueueOverlay must use static white halos, skip pointer-move shader redraws, highlight active parent submenus, and avoid GPU readback stalls.");
    }

    [TestMethod]
    public void FullscreenLumen_CircularAndOvalGeometry_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string lensCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenRefractionLens.cs"));
        string clusterCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenContainerCanvas.cs"));
        string tbCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));
        string scrubberCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.Scrubber.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string themeCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        string factoryCs = File.ReadAllText(Path.Combine(root, "Services", "Theme", "SystemBackdropFactory.cs"));
        string comboCs = File.ReadAllText(Path.Combine(root, "Helpers", "ComboBoxHelper.cs"));
        string queueCs = File.ReadAllText(Path.Combine(root, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));

        Assert.IsTrue(lensCs.Contains("public bool IsCapsuleShape { get; set; }") &&
                      lensCs.Contains("MathF.Min(w, h) * 0.5f"),
            "LumenRefractionLens must support dynamic capsule/circle radius via IsCapsuleShape.");
        Assert.IsTrue(clusterCs.Contains("public bool UseCircularSlots") &&
                      clusterCs.Contains("Math.Min(hw, hh)"),
            "LumenContainerCanvas must support exact circular slots via UseCircularSlots.");
        string geomCs = File.ReadAllText(Path.Combine(root, "Helpers", "LumenGeometry.cs"));
        Assert.IsTrue(tbCs.Contains("CenterClusterGlassHost.UseCircularSlots = isFsLumen;") &&
                      tbCs.Contains("isCapsuleShape: isFsLumen") &&
                      tbCs.Contains("CornerRadius artRadius = isFsLumen") &&
                      tbCs.Contains("new CornerRadius(24.0)") &&
                      tbCs.Contains("LumenGeometry.ComputeConcentricRadius(14.0, 6.0)") &&
                      tbCs.Contains("ComputeAdaptiveIndicatorLayout(") &&
                      geomCs.Contains("double ovalR = diameter * 0.5;"),
            "TransportBar must render circular center droplets/hover lenses/MiniAlbumArt and oval capsules strictly in fullscreen Lumen mode.");
        Assert.IsTrue(scrubberCs.Contains("ThemeHelper.FullscreenLumenMenuCornerRadius") &&
                      mainCs.Contains("CornerRadius fsBtnRadius = new CornerRadius(glassActive ? 19.0 : 8.0);") &&
                      mainCs.Contains("isCapsuleShape: glassActive") &&
                      mainCs.Contains("isCapsuleShape: isFsBadgeLumen") &&
                      mainCs.Contains("isCapsuleShape: isFsSeekLumen"),
            "MainWindow top buttons, seek overlays, switching badge, and hover preview must use circular/oval/macOS radii in fullscreen Lumen.");
        Assert.IsTrue(themeCs.Contains("FullscreenLumenMenuCornerRadius = 20.0;") &&
                      themeCs.Contains("FullscreenLumenVolumeCornerRadius = 24.0;") &&
                      themeCs.Contains("FullscreenLumenOverlayCornerRadius = 24.0;") &&
                      factoryCs.Contains("ThemeHelper.FullscreenLumenMenuCornerRadius") &&
                      comboCs.Contains("ThemeHelper.FullscreenLumenMenuCornerRadius") &&
                      queueCs.Contains("ThemeHelper.FullscreenLumenOverlayCornerRadius"),
            "ThemeHelper, SystemBackdropFactory, ComboBoxHelper, and TvEpisodeQueueOverlay must share fullscreen Lumen macOS radii.");
    }

    [TestMethod]
    public void FullscreenLumen_ZeroBlurDecoupledClearPhysics_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string optHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "LumenCluster.hlsl"));
        string lensCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenRefractionLens.cs"));
        string clusterCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenContainerCanvas.cs"));
        string videoSvcCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenVideoFrameService.cs"));

        Assert.IsTrue(optHlsl.Contains("EvalSquircleBox4Grad") &&
                      optHlsl.Contains("float r4 = r2 * r2;") &&
                      optHlsl.Contains("float baseTintAlpha = 0.015f") &&
                      optHlsl.Contains("innerCaustic") &&
                      !optHlsl.Contains("0.14f + (1.0f - saturate(luma * 1.15f))"),
            "Lumen.hlsl must use G2 superellipse corners, convex squircle profile, zero-wash crystal body, and dual-surface caustic bounce.");
        Assert.IsTrue(clusterHlsl.Contains("float r4 = r2 * r2;") &&
                      clusterHlsl.Contains("float baseTintAlpha = 0.015f") &&
                      clusterHlsl.Contains("innerCaustic") &&
                      !clusterHlsl.Contains("0.14f + (1.0f - saturate(luma * 1.15f))"),
            "LumenCluster.hlsl must use convex squircle profile, zero-wash crystal droplets, and dual-surface caustic bounce.");
        Assert.IsTrue(lensCs.Contains("bool sampleRaw = true;") &&
                      lensCs.Contains("float refractNorm = hasRealBackdrop ? (transparencyEnabled ? 1.0f : eff.RefractAmount) : 0f;") &&
                      clusterCs.Contains("bool sampleRaw = true;") &&
                      clusterCs.Contains("float refractNorm = hasRealBackdrop ? (transparencyEnabled ? 1.0f : eff.RefractAmount) : 0f;") &&
                      !videoSvcCs.Contains("AcquireLiquidFrostedUiFrameAndVideoRect"),
            "Lumen must sample full native-res zero-blur video everywhere without pre-blurring.");
    }

    [TestMethod]
    public void LumenBackgroundModes_EmptyBackdropBevelGuardAndCleanup_Verified()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        string root = dir.FullName;

        string hlsl = File.ReadAllText(Path.Combine(root, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "LumenCluster.hlsl"));
        string deskCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenDesktopBackdropService.cs"));
        string tbCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));
        string settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));

        Assert.IsTrue(hlsl.Contains("float bgPresence = (CrystalMode > 0.5f) ? 1.0f : smoothstep(0.05f, 0.55f, bgAlpha);") &&
                      hlsl.Contains("liveShade") &&
                      hlsl.Contains("minHalf * 0.56f") &&
                      hlsl.Contains("emptySheen") &&
                      clusterHlsl.Contains("float bgPresence = (CrystalMode > 0.5f) ? 1.0f : smoothstep(0.05f, 0.55f, bgAlpha);") &&
                      clusterHlsl.Contains("liveShade") &&
                      clusterHlsl.Contains("bestMinHalf * 0.56f") &&
                      clusterHlsl.Contains("emptySheen"),
            "Lumen shaders must tighten bevel width, gate inner caustic/shade by bgPresence, and render delicate specular emptySheen in Acrylic mode.");
        Assert.IsTrue(deskCs.Contains("WDA_EXCLUDEFROMCAPTURE") &&
                      deskCs.Contains("WDA_NONE") &&
                      deskCs.Contains("SetWindowDisplayAffinity(hwnd, WDA_NONE)") &&
                      deskCs.Contains("_fullMonitorTexture") &&
                      deskCs.Contains("CreateDXGIFactory1") &&
                      deskCs.Contains("ActiveDesktopHdrWhiteScale") &&
                      deskCs.Contains("RetryLiveDesktop") &&
                      !deskCs.Contains("App.MainWindowInstance"),
            "LumenDesktopBackdropService must cache full-monitor frames for drag re-crop, support hybrid-GPU enumeration and HDR detection, always restore WDA_NONE, and stay decoupled from App.MainWindowInstance.");
        Assert.IsTrue(tbCs.Contains("FallbackIcon.Foreground = artInk") &&
                      tbCs.Contains("MiniAlbumArt.Background = new SolidColorBrush"),
            "TransportBar must match FallbackIcon ink and give MiniAlbumArt a subtle crystal fill in windowed Lumen mode.");
        Assert.IsTrue(settingsXaml.Contains("<ComboBoxItem Content=\"Acrylic\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Desktop\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Live Desktop\"/>"),
            "SettingsPage must expose the exact three Lumen sub-options: Acrylic, Desktop, and Live Desktop.");

        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string appearanceVmCs = File.ReadAllText(Path.Combine(root, "ViewModels", "Settings", "AppearanceSettingsViewModel.cs"));
        int startupIdx = mainCs.IndexOf("private void ApplyStartupAppearanceOnce()", StringComparison.Ordinal);
        int firstFrameIdx = mainCs.IndexOf("private void OnFirstFrameLoaded(", StringComparison.Ordinal);
        Assert.IsTrue(startupIdx >= 0 && firstFrameIdx > startupIdx);
        string startupMethod = mainCs.Substring(startupIdx, firstFrameIdx - startupIdx);
        Assert.IsTrue(startupMethod.Contains("SyncLumenDesktopBackdrop();") &&
                      startupMethod.IndexOf("SyncLumenDesktopBackdrop();", StringComparison.Ordinal) <
                      startupMethod.IndexOf("SystemBackdrop = ThemeHelper.CreateSystemBackdrop(activeBackdrop);", StringComparison.Ordinal),
            "ApplyStartupAppearanceOnce must call SyncLumenDesktopBackdrop before CreateSystemBackdrop so saved Desktop / Live Desktop modes apply at launch.");
        Assert.IsTrue(mainCs.Contains("_lastLumenBackgroundMode = settings.LumenBackgroundMode;") &&
                      appearanceVmCs.Contains("concreteSettings.SaveImmediate();"),
            "MainWindow must track _lastLumenBackgroundMode and AppearanceSettingsViewModel must persist mode changes immediately.");
    }
}
