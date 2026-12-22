using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class AccessibilityAndTransportBarTests
{
    private static string GetProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? "";
    }

    [TestMethod]
    public void AccessibilityHelper_Applies_WithoutExceptions_InHeadlessEnvironment()
    {
        var settings = new AppSettings
        {
            HighContrastMode = true,
            TextScale = 1.25,
            ReduceMotion = true,
            ScreenReaderOptimization = true,
            CaptionsAlwaysOn = true,
            VisualNotificationsForSound = true,
            KeyboardNavigationHighlight = true,
            FocusIndicatorThickness = 3,
            AutoReadControls = true,
            LargerClickTargets = true,
            ColorBlindMode = ColorBlindMode.Protanopia
        };

        // In headless / test runner context, Apply must execute gracefully with zero exceptions
        AccessibilityHelper.Apply(settings);

        // Turn all off to verify restoration branch executes gracefully with zero exceptions
        settings.HighContrastMode = false;
        settings.TextScale = 1.0;
        settings.ReduceMotion = false;
        settings.LargerClickTargets = false;
        settings.ColorBlindMode = ColorBlindMode.Off;
        AccessibilityHelper.Apply(settings);
    }

    [TestMethod]
    public void AccessibilityHelper_Exposes_ApplyToPage_Entrypoint()
    {
        var settings = new AppSettings { TextScale = 1.2 };
        // Must handle null safely without crashing
        AccessibilityHelper.ApplyToPage(null, settings);
    }

    [TestMethod]
    public void AccessibilityHelper_SourceCode_Contains_Restore_And_Page_Navigation_Hook()
    {
        var projectRoot = GetProjectRoot();
        var accessibilityCsPath = Path.Combine(projectRoot, "Helpers", "AccessibilityHelper.cs");
        Assert.IsTrue(File.Exists(accessibilityCsPath), $"AccessibilityHelper.cs must exist at {accessibilityCsPath}");

        var content = File.ReadAllText(accessibilityCsPath);
        Assert.IsTrue(content.Contains("ApplyToPage"), "AccessibilityHelper must define ApplyToPage");
        Assert.IsTrue(content.Contains("GetElementAnnouncementName"), "AccessibilityHelper must provide fallback announcement name extraction");
        Assert.IsTrue(content.Contains("ClearValue(FrameworkElement.MinWidthProperty)"), "AccessibilityHelper must restore MinWidth when LargerClickTargets is false");
        Assert.IsTrue(content.Contains("ClearValue(FrameworkElement.MinHeightProperty)"), "AccessibilityHelper must restore MinHeight when LargerClickTargets is false");
        Assert.IsTrue(content.Contains("_wasColorBlind"), "AccessibilityHelper must track and restore accent palette when ColorBlindMode is turned Off");
    }

    [TestMethod]
    public void MainWindow_OnContentFrameNavigated_Hooks_Accessibility_To_Page()
    {
        var projectRoot = GetProjectRoot();
        var mainWindowCsPath = Path.Combine(projectRoot, "MainWindow.xaml.cs");
        Assert.IsTrue(File.Exists(mainWindowCsPath), $"MainWindow.xaml.cs must exist at {mainWindowCsPath}");

        var content = string.Concat(Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(File.ReadAllText));
        Assert.IsTrue(content.Contains("AccessibilityHelper.ApplyToPage"), "MainWindow must apply accessibility settings to newly navigated pages");
    }

    [TestMethod]
    public void TransportBar_Reflects_BackdropType_Unless_Explicitly_Toggled()
    {
        var projectRoot = GetProjectRoot();
        var transportBarCsPath = Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs");
        Assert.IsTrue(File.Exists(transportBarCsPath), $"TransportBar.xaml.cs must exist at {transportBarCsPath}");

        var content = File.ReadAllText(transportBarCsPath);
        Assert.IsFalse(content.Contains("AcrylicTransportBar"), "TransportBar must not depend on the retired AcrylicTransportBar toggle");
        Assert.IsTrue(content.Contains("AppServices.Settings.Current.BackdropType"), "TransportBar must inspect active window BackdropType");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.Mica"), "TransportBar must handle Mica backdrop reflection");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.MicaAlt"), "TransportBar must handle MicaAlt backdrop reflection");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.Acrylic"), "TransportBar must handle Acrylic backdrop reflection");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.Fluent"), "TransportBar must handle Fluent backdrop reflection");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.CinematicAdaptive"), "TransportBar must handle CinematicAdaptive backdrop reflection");
        Assert.IsTrue(content.Contains("AppThemeBackdrop.Solid"), "TransportBar must handle Solid backdrop reflection");
        Assert.IsTrue(content.Contains("ApplyMicaBar"), "TransportBar must implement ApplyMicaBar for authentic Mica reflection");
        Assert.IsTrue(content.Contains("ApplyMicaAltBar"), "TransportBar must implement ApplyMicaAltBar for authentic MicaAlt reflection");
        Assert.IsTrue(content.Contains("ApplyDesktopAcrylicBar"), "TransportBar must implement ApplyDesktopAcrylicBar so DesktopAcrylicBackdrop shines through");
        Assert.IsTrue(content.Contains("ApplyFluentBar"), "TransportBar must implement ApplyFluentBar matching Fluent 2 layered chrome");
        Assert.IsTrue(content.Contains("ApplyCinematicAdaptiveBar"), "TransportBar must implement ApplyCinematicAdaptiveBar matching active/idle cinema surfaces");
    }

    [TestMethod]
    public void TransportBar_Has_Frosted_Acrylic_Background_And_MainWindow_Preserves_Transparency()
    {
        var projectRoot = GetProjectRoot();
        var transportBarXamlPath = Path.Combine(projectRoot, "Controls", "TransportBar.xaml");
        var transportBarCsPath = Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs");
        var mainWindowCsPath = Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var mainWindowXamlPath = Path.Combine(projectRoot, "MainWindow.xaml");

        var transportBarAudioRoutingPath = Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs");
        var lensCsPath = Path.Combine(projectRoot, "Controls", "LiquidGlassRefractionLens.cs");

        var xaml = File.ReadAllText(transportBarXamlPath);
        Assert.IsTrue(xaml.Contains("x:Name=\"BarGrid\"") && xaml.Contains("Background=\"Transparent\""),
            "TransportBar BarGrid must declare transparent background in XAML to avoid opaque black flash on load");
        Assert.IsTrue(xaml.Contains("x:Name=\"LiquidGlassTuneButton\"") &&
                      xaml.Contains("x:Name=\"TunePureCrystalButton\"") &&
                      xaml.Contains("x:Name=\"TuneBalancedButton\"") &&
                      xaml.Contains("x:Name=\"TuneFrostedButton\""),
            "TransportBar must host conditional LiquidGlassTuneButton with Pure Crystal, Balanced, and Frosted preset buttons");
        Assert.IsFalse(xaml.Contains("LiquidGlassBlurSlider") || xaml.Contains("LiquidGlassRefractionSlider"),
            "TransportBar must replace legacy Glassy sliders with Pure Crystal, Balanced, and Frosted presets");
        Assert.IsTrue(xaml.Contains("x:Name=\"LiquidGlassTuneIcon\"") && xaml.Contains("Glyph=\"&#xE81E;\"") && !xaml.Contains("Glyph=\"&#xE7B3;\""),
            "LiquidGlassTuneIcon must use the layer glass glyph (&#xE81E;) instead of the eye glyph");
        Assert.IsTrue(xaml.Contains("x:Name=\"PlayPauseGlassHost\"") && xaml.Contains("x:Name=\"HoverButtonGlassHost\""),
            "TransportBar must declare PlayPauseGlassHost and HoverButtonGlassHost for circle & hover refraction");

        var cs = File.ReadAllText(transportBarCsPath);
        Assert.IsTrue(cs.Contains("ApplyInAppFrostedAcrylic"),
            "TransportBar must implement ApplyInAppFrostedAcrylic");
        Assert.IsTrue(cs.Contains("ThemeHelper.GetUnifiedAcrylicSurfaceBrush") && cs.Contains("ThemeHelper.GetUnifiedAcrylicBorderBrush"),
            "TransportBar must use unified Gaussian Acrylic surface and border brushes across Light/Dark themes");
        Assert.IsFalse(cs.Contains(".ClearValue(Border.CornerRadiusProperty)") || cs.Contains(".ClearValue(Grid.CornerRadiusProperty)"),
            "TransportBar must never call ClearValue(CornerRadiusProperty) on Play/Pause or icon button templates");
        Assert.IsTrue(cs.Contains("RestoreTransportIconButtonChrome"),
            "TransportBar must restore circular pill geometry cleanly via RestoreTransportIconButtonChrome");
        Assert.IsTrue(cs.Contains("UpdatePlayPauseLiquidGlassHost") && cs.Contains("ShowHoverButtonGlass"),
            "TransportBar must wire Liquid Glass refraction for PlayPauseButton and hovered transport buttons");

        var audioRoutingCs = File.ReadAllText(transportBarAudioRoutingPath);
        Assert.IsTrue(audioRoutingCs.Contains("LiquidGlassTuneFlyout?.IsOpen != true") && audioRoutingCs.Contains("SaveImmediate()"),
            "TransportBar Liquid Glass sliders must ignore init ValueChanged before flyout open and flush via SaveImmediate");

        var lensCs = File.ReadAllText(lensCsPath);
        Assert.IsTrue(lensCs.Contains("CanvasEdgeBehavior.Clamp") && !lensCs.Contains("DrawRoundedRectangle("),
            "LiquidGlassRefractionLens must clamp sampling edges and avoid drawing duplicate inner rounded borders");
        Assert.IsTrue(lensCs.Contains("AutoActivateFullscreen"),
            "LiquidGlassRefractionLens must support AutoActivateFullscreen so menus and flyouts refract on their first render pass");
        var lensType = typeof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens);
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens.LensCornerRadius))?.PropertyType,
            "LensCornerRadius must be double so WinUI XAML parser does not throw Single conversion XamlParseException");
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens.BlurScale))?.PropertyType,
            "BlurScale must be double so WinUI XAML parser does not throw Single conversion XamlParseException");
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens.RefractionScale))?.PropertyType,
            "RefractionScale must be double so WinUI XAML parser does not throw Single conversion XamlParseException");

        var stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        Assert.IsTrue(stylesXaml.Contains("AutoActivateFullscreen=\"True\""),
            "Flyout and menu presenter templates must embed auto-activating LiquidGlassRefractionLens from template instantiation");
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"LiquidGlassMenuFlyoutPresenterStyle\"") && stylesXaml.Contains("x:Key=\"LiquidGlassFlyoutPresenterStyle\""),
            "MediaPlayerStyles.xaml must define LiquidGlass menu and flyout presenter styles for Glassy + Acrylic mode");

        var uiBackdropServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LiquidGlassUiBackdropService.cs"));
        Assert.IsTrue(uiBackdropServiceCs.Contains("RenderTargetBitmap") && uiBackdropServiceCs.Contains("CanvasBitmap.CreateFromBytes"),
            "LiquidGlassUiBackdropService must capture in-app UI into a Glassy CanvasBitmap for windowed optical refraction");

        var frameServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LiquidGlassVideoFrameService.cs"));
        Assert.IsTrue(frameServiceCs.Contains("_uiFrontGeneration != currentGen") && frameServiceCs.Contains("sizeHost.ActualWidth"),
            "LiquidGlassVideoFrameService must retire stale frames on generation changes and compute live host video rects on the first pass");

        var themeHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "SystemBackdropFactory.cs"))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "FullscreenPopupTracker.cs"));
        var mainCs = File.ReadAllText(mainWindowCsPath);
        Assert.IsTrue(mainCs.Contains("if (AppServices.Settings.Current.BackdropType == AppThemeBackdrop.Solid)"),
            "MainWindow RootGrid_SizeChanged must only set SolidBackgroundFillColorBaseBrush when backdrop is Solid");
        Assert.IsTrue(mainCs.Contains("ThemeHelper.ApplyMetadataOverlayTheming(FullscreenMetadataOverlay, FullscreenMetadataRefractionHost, isFullscreenVideo: true,") &&
                      themeHelperCs.Contains("overlay.RequestedTheme = ElementTheme.Dark;"),
            "FullscreenMetadataOverlay must apply Dark theme during fullscreen video for legibility over video frames");
        Assert.IsTrue(mainCs.Contains("UpdateFullscreenMetadataGlassState()") && mainCs.Contains("FullscreenBackGlassHost"),
            "MainWindow must wire Liquid Glass lenses for FullscreenMetadataOverlay and FullscreenBackButton");

        var mainXaml = File.ReadAllText(mainWindowXamlPath);
        Assert.IsTrue(mainXaml.Contains("x:Name=\"FullscreenMetadataOverlay\"") && mainXaml.Contains("Background=\"#E610141C\""),
            "FullscreenMetadataOverlay must declare high contrast dark backing in XAML");
        Assert.IsTrue(mainXaml.Contains("x:Name=\"FullscreenMetadataRefractionHost\"") && mainXaml.Contains("x:Name=\"FullscreenBackGlassHost\""),
            "MainWindow.xaml must declare FullscreenMetadataRefractionHost and FullscreenBackGlassHost");
        Assert.IsTrue(mainCs.Contains("OnFullscreenMediaOpened") && mainCs.Contains("FullscreenBackGlassHost.BorderBrush"),
            "MainWindow must keep FullscreenBackGlassHost border & refraction active continuously regardless of hover");

        // Regression guards for Windowed Liquid Glass (Glassy) mode
        var flyoutHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "FlyoutHelper.cs"));
        var backdropMgrCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "WindowBackdropManager.cs"));
        var transportBarXaml = File.ReadAllText(transportBarXamlPath);
        Assert.IsFalse(themeHelperCs.Contains("UpdatePresenterLiquidGlassRefraction(presenter, false);"),
            "ApplyPresenterInstanceTheme must not unconditionally disable LiquidGlassRefractionHost in windowed mode");
        Assert.IsTrue(flyoutHelperCs.Contains("ThemeHelper.UpdatePresenterLiquidGlassRefraction(presenter,") &&
                      cs.Contains("ThemeHelper.UpdatePresenterLiquidGlassRefraction(presenter,"),
            "FlyoutHelper and TransportBar must synchronize presenter LiquidGlassRefractionHost in windowed mode");
        Assert.IsTrue(themeHelperCs.Contains("backdrop == AppThemeBackdrop.LiquidGlass") &&
                      stylesXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />") &&
                      transportBarXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />") &&
                      mainXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />"),
            "Windowed Liquid Glass flyouts must preserve translucent AcrylicBrush surfaces and include CinematicFlyoutPresenterTemplate");
        Assert.IsTrue(lensCs.Contains("ResolveLensOriginInMainRoot") && lensCs.Contains("ClientToScreen"),
            "LiquidGlassRefractionLens must resolve popup origins across XamlRoot boundaries into MainWindow coordinates");
        Assert.IsTrue(backdropMgrCs.Contains("ApplyLiquidGlassSurfaceStyling(") &&
                      backdropMgrCs.Contains("RegisterScrollViewerCapture(") &&
                      mainCs.Contains("UpdateNavigationPaneLiquidGlassLens(") &&
                      mainCs.Contains("UpdateActivePageBottomScrollClearance("),
            "WindowBackdropManager and MainWindow must apply card glass surfaces, scroll capture, nav drawer lens, and transport bar overlap cleanly");

        // Regression guards for ComboBoxes, HoverPreviewPopup, ContentDialog, Netflix card bottom, and Option A/B nav rail
        var comboBoxHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ComboBoxHelper.cs"));
        var scrubberCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.Scrubber.cs"));
        var previewHostXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "VideoHoverPreviewHost.xaml"));
        var previewHostCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        Assert.IsTrue(themeHelperCs.Contains("if (backdrop == AppThemeBackdrop.LiquidGlass)") &&
                      comboBoxHelperCs.Contains("UpdateComboBoxPopupLiquidGlassHost("),
            "ComboBox dropdown popups must render translucent Acrylic and Glassy LiquidGlassRefractionLens in Liquid Glass mode");
        Assert.IsTrue(themeHelperCs.Contains("UpdateContentDialogLiquidGlassHost(") &&
                      transportBarXaml.Contains("x:Name=\"HoverPreviewGlassHost\"") &&
                      cs.Contains("UpdateHoverPreviewLiquidGlassHost(") &&
                      scrubberCs.Contains("UpdateHoverPreviewLiquidGlassHost("),
            "ContentDialog and seekbar HoverPreviewPopup must wire LiquidGlassRefractionLens hosts");
        Assert.IsTrue(previewHostXaml.Contains("x:Name=\"BottomGlassRefractionHost\"") &&
                      previewHostCs.Contains("UpdateBottomGlassRefractionHost(") &&
                      previewHostCs.Contains("CreateLiquidGlassPreviewAcrylicBrush("),
            "VideoHoverPreviewHost Netflix card bottom must apply Glassy optical refraction + lighter Acrylic in compact and expanded modes");
        Assert.IsTrue(mainCs.Contains("IsWindowedOptionARailActive(") &&
                      mainCs.Contains("UpdateSplitViewOptionAPlacement(") &&
                      mainCs.Contains("UpdateNavigationRailItemPills("),
            "Navigation rail must apply Option A overlay refraction when windowed and Option B split rail + glass pills in maximized/fullscreen");

        // Regression guards for MicaAlt canvas, ContentFrameHost non-self capture, GPU frosted sharing, and universal sliders
        Assert.IsTrue(backdropMgrCs.Contains("AppThemeBackdrop.LiquidGlass => new MicaBackdrop") &&
                      backdropMgrCs.Contains("Kind = MicaKind.BaseAlt") &&
                      backdropMgrCs.Contains("sv.ViewChanging +=") &&
                      backdropMgrCs.Contains("NotifyInteractionMoving(") &&
                      backdropMgrCs.Contains("NotifyScrollSettled("),
            "Liquid Glass backdrop must use MicaAlt canvas and use stall-free interaction tracking across scroll transitions");
        Assert.IsTrue(uiBackdropServiceCs.Contains("AcquireFrostedUiSnapshotAndRect") &&
                      uiBackdropServiceCs.Contains("NotifyEnvironmentChanged") &&
                      uiBackdropServiceCs.Contains("NotifyInteractionMoving") &&
                      uiBackdropServiceCs.Contains("SetPixelBytes"),
            "LiquidGlassUiBackdropService must use GPU frosted cache, settle-based interaction notifications, and pooled pixel updates");
        Assert.IsTrue(themeHelperCs.Contains("CreateLiquidGlassAcrylicBrush(") &&
                      themeHelperCs.Contains("CreateLiquidGlassFresnelRimBrush(") &&
                      !themeHelperCs.Contains("FromArgb(64, 0, 0, 0)") &&
                      backdropMgrCs.Contains("ThemeHelper.CreateLiquidGlassFresnelRimBrush"),
            "ThemeHelper and WindowBackdropManager must unify Acrylic pass-through and Light/Dark Fresnel rims");
        Assert.IsTrue(transportBarXaml.Contains("x:Name=\"TunePureCrystalButton\"") &&
                      transportBarXaml.Contains("x:Name=\"TuneBalancedButton\"") &&
                      transportBarXaml.Contains("x:Name=\"TuneFrostedButton\"") &&
                      transportBarXaml.Contains("x:Name=\"PreviousGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"NextGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"ProgressCapsuleGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"RightControlsCapsuleGlassHost\""),
            "TransportBar must expose Pure Crystal/Balanced/Frosted preset toggles and floating droplet/capsule glass hosts");
        Assert.IsTrue(lensCs.Contains("PixelShaderEffect") &&
                      lensCs.Contains("SamplerCoordinateMapping.Offset") &&
                      lensCs.Contains("MaxSamplerOffset") &&
                      lensCs.Contains("IsNestedInGlassSurface") &&
                      themeHelperCs.Contains("passFactor >= 0.96") &&
                      themeHelperCs.Contains("sheen <= 0.01"),
            "LiquidGlassRefractionLens must run a single-pass compiled HLSL PixelShaderEffect with offset sampling, nested clarity, Pass-through, and Sheen support");
        Assert.IsTrue(cs.Contains("UpdateFloatingGlassBarChrome(") &&
                      cs.Contains("LiquidGlassRefractionHost.Visibility = Visibility.Collapsed"),
            "TransportBar must render unobstructed floating circular buttons and capsules rather than a full-width dark bar slab");

        var shaderHlslPath = Path.Combine(projectRoot, "Shaders", "LiquidGlass.hlsl");
        var shaderCsoPath = Path.Combine(projectRoot, "Shaders", "LiquidGlass.cso");
        Assert.IsTrue(File.Exists(shaderHlslPath), $"Compiled shader source must exist at {shaderHlslPath}");
        Assert.IsTrue(File.Exists(shaderCsoPath), $"Compiled D2D pixel shader must exist at {shaderCsoPath}");
        var shaderBytes = File.ReadAllBytes(shaderCsoPath);
        Assert.IsTrue(shaderBytes.Length > 1024, "LiquidGlass.cso bytecode must contain compiled DXBC shader instructions");
        Assert.AreEqual("DXBC", System.Text.Encoding.ASCII.GetString(shaderBytes, 0, 4),
            "LiquidGlass.cso must begin with a valid DXBC bytecode container header");
        using (var embeddedStream = typeof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens).Assembly
            .GetManifestResourceStream("LumiereMediaPlayer.Shaders.LiquidGlass.cso"))
        {
            Assert.IsNotNull(embeddedStream, "LumiereMediaPlayer.Shaders.LiquidGlass.cso must be embedded in the app assembly");
            Assert.AreEqual(shaderBytes.Length, (int)embeddedStream!.Length,
                "Embedded shader resource size must match compiled LiquidGlass.cso");
        }
        var shaderHlsl = File.ReadAllText(shaderHlslPath);
        Assert.IsTrue(shaderHlsl.Contains("D2D_INPUT0_COMPLEX") &&
                      shaderHlsl.Contains("D2D_REQUIRES_SCENE_POSITION") &&
                      shaderHlsl.Contains("D2DSampleInputAtOffset") &&
                      shaderHlsl.Contains("MaterializeProgress") &&
                      shaderHlsl.Contains("DpiScale"),
            "LiquidGlass.hlsl must use complex offset D2D sampling, materialize progression, and DPI-normalized scene coordinates");

        // Regression guards for Apple Liquid Glass -> Windows/Glassy translation architecture
        Assert.IsFalse(backdropMgrCs.Contains("\"MediaCardStyle\"") || backdropMgrCs.Contains("\"MediaCardSecondaryStyle\""),
            "WindowBackdropManager must reserve glass styling for navigation/control chrome and keep media content cards crisp on MicaAlt");
        Assert.IsTrue(transportBarXaml.Contains("x:Name=\"CenterClusterGlassHost\"") &&
                      cs.Contains("EnsureCenterClusterAttached(") &&
                      File.ReadAllText(Path.Combine(projectRoot, "Controls", "LiquidGlassContainerCanvas.cs")).Contains("LiquidGlassCluster.cso"),
            "TransportBar must host a unified GlassEffectContainer (LiquidGlassContainerCanvas) for center droplets");

        var accentProviderCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "SystemAccentProvider.cs"));
        Assert.IsTrue(accentProviderCs.Contains("AdvancedEffectsEnabledChanged") &&
                      accentProviderCs.Contains("IsTransparencyEnabled") &&
                      frameServiceCs.Contains("ResolveEffectiveParameters("),
            "SystemAccentProvider and LiquidGlassVideoFrameService must enforce Windows Reduced Transparency and High Contrast accessibility fallbacks");

        var clusterHlslPath = Path.Combine(projectRoot, "Shaders", "LiquidGlassCluster.hlsl");
        var clusterCsoPath = Path.Combine(projectRoot, "Shaders", "LiquidGlassCluster.cso");
        Assert.IsTrue(File.Exists(clusterHlslPath) && File.Exists(clusterCsoPath), "LiquidGlassCluster shader source and DXBC bytecode must exist");
        var clusterBytes = File.ReadAllBytes(clusterCsoPath);
        Assert.IsTrue(clusterBytes.Length > 1024, "LiquidGlassCluster.cso must contain compiled DXBC shader instructions");
        Assert.AreEqual("DXBC", System.Text.Encoding.ASCII.GetString(clusterBytes, 0, 4),
            "LiquidGlassCluster.cso must begin with a valid DXBC header");
        using (var clusterStream = typeof(LumiereMediaPlayer.Controls.LiquidGlassRefractionLens).Assembly
            .GetManifestResourceStream("LumiereMediaPlayer.Shaders.LiquidGlassCluster.cso"))
        {
            Assert.IsNotNull(clusterStream, "LumiereMediaPlayer.Shaders.LiquidGlassCluster.cso must be embedded in the app assembly");
            Assert.AreEqual(clusterBytes.Length, (int)clusterStream!.Length,
                "Embedded cluster shader resource size must match compiled LiquidGlassCluster.cso");
        }
        var clusterHlsl = File.ReadAllText(clusterHlslPath);
        Assert.IsTrue(clusterHlsl.Contains("PolySmin") && clusterHlsl.Contains("lumaProtect") && clusterHlsl.Contains("BackdropBounds"),
            "LiquidGlassCluster.hlsl must support smooth polynomial container bridging, bounds clipping, and luminance contrast protection");
        Assert.IsTrue(lensCs.Contains("IsOverlappingRect(") && lensCs.Contains("BackdropBounds"),
            "LiquidGlassRefractionLens must check spatial backdrop overlap and pass BackdropBounds to prevent out-of-bounds clamping smears");

        // Regression guards for crash safety, shared Glassy device affinity, and fullscreen .clear buttons
        var containerCanvasCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LiquidGlassContainerCanvas.cs"));
        Assert.IsTrue(frameServiceCs.Contains("_videoBlurScale") &&
                      frameServiceCs.Contains("_frostedLock") &&
                      !frameServiceCs.Contains("transform.Dispose()"),
            "LiquidGlassVideoFrameService must cache ScaleEffect safely outside CreateDrawingSession to avoid native 0xC0000005 Dispose crashes");
        var mainPresenterCs = mainCs + File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "FrameServerPresenterController.cs"));
        Assert.IsTrue(lensCs.Contains("UseSharedDevice = true") &&
                      lensCs.Contains("ReferenceEquals(sourceBitmap.Device, device)") &&
                      containerCanvasCs.Contains("UseSharedDevice = true") &&
                      containerCanvasCs.Contains("RehookTrackedElements()") &&
                      mainCs.Contains("UseSharedDevice = true") &&
                      mainPresenterCs.Contains("CanvasSwapChainPanel") &&
                      mainPresenterCs.Contains("ReferenceEquals(frame.Device, _frameServerVideoSwapChain.Device)"),
            "Glassy Liquid Glass canvases and video swapchain must share a single CanvasDevice and validate device affinity + draw exceptions cleanly");
        Assert.IsTrue(flyoutHelperCs.Contains("SetPresenterTranslationEnabled(") &&
                      flyoutHelperCs.Contains("_translationEnabledPresenters"),
            "FlyoutHelper must track translation enablement before calling StopAnimation(Translation) to avoid ArgumentException");
        Assert.IsTrue(mainCs.Contains("LiquidGlassVariant.Clear") &&
                      mainXaml.Contains("x:Name=\"FullscreenBackButtonContainer\"") &&
                      mainCs.Contains("FullscreenTopBar.Background = glassActive") &&
                      cs.Contains("UpdateRightClusterButtonGlassChrome(") &&
                      cs.Contains("isNestedInRightCapsule"),
            "Fullscreen Liquid Glass controls must use circular .clear droplets, clear top bar scrim, and circular right-cluster chrome");
    }

    [TestMethod]
    public void SettingsPage_Backdrop_ComboBoxes_Have_FollowBackdrop()
    {
        var projectRoot = GetProjectRoot();
        var settingsXamlPath = Path.Combine(projectRoot, "Pages", "SettingsPage.xaml");
        Assert.IsTrue(File.Exists(settingsXamlPath), $"SettingsPage.xaml must exist at {settingsXamlPath}");

        var content = File.ReadAllText(settingsXamlPath);
        Assert.IsTrue(content.Contains("SelectedColorBlindModeIndex, Mode=TwoWay}\" helpers:ComboBoxHelper.FollowBackdrop=\"True\""),
            "ColorBlind ComboBox must have FollowBackdrop=True");
        Assert.IsTrue(content.Contains("x:Name=\"SubtitlesStyleComboBox\"") && content.Contains("helpers:ComboBoxHelper.FollowBackdrop=\"True\""),
            "SubtitlesStyle ComboBox must have FollowBackdrop=True");
    }

    [TestMethod]
    public void SettingsPage_Expanders_Have_Consistent_Header_Padding_And_MinHeight()
    {
        var projectRoot = GetProjectRoot();
        var settingsXamlPath = Path.Combine(projectRoot, "Pages", "SettingsPage.xaml");
        Assert.IsTrue(File.Exists(settingsXamlPath), $"SettingsPage.xaml must exist at {settingsXamlPath}");

        var content = File.ReadAllText(settingsXamlPath);

        // Sizing consistency: Expanders must have Padding="0,12" and MinHeight="60" on their header Grid
        Assert.IsTrue(content.Contains("x:Name=\"AccentColorExpander\""), "SettingsPage must contain AccentColorExpander");
        Assert.IsTrue(content.Contains("x:Name=\"TransportBarExpander\""), "SettingsPage must contain TransportBarExpander");
        Assert.IsTrue(content.Contains("x:Name=\"AiProviderExpander\""), "SettingsPage must contain AiProviderExpander");
        Assert.IsTrue(content.Contains("x:Name=\"KeyboardShortcutsExpander\""), "SettingsPage must contain KeyboardShortcutsExpander");

        // Verify that the redundant Acrylic material toggle has been removed cleanly
        Assert.IsFalse(content.Contains("\"Acrylic material\""), "SettingsPage must not show the retired Acrylic material option");
        Assert.IsFalse(content.Contains("AcrylicTransportBarEffective") || content.Contains("IsAcrylicTransportBarOptionEnabled"),
            "SettingsPage must not bind to retired AcrylicTransportBar properties");
        Assert.IsTrue(content.Contains("<controls:FullscreenSchemeControl CompactLayout=\"False\" />"),
            "SettingsPage must embed modular FullscreenSchemeControl (Acrylic / Transparent / Glassy)");
        var schemeControlXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "FullscreenSchemeControl.xaml"));
        Assert.IsTrue(schemeControlXaml.Contains("x:Name=\"FullAcrylicButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullTransparentButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullGlassyButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactAcrylicButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactTransparentButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactGlassyButton\""),
            "FullscreenSchemeControl must declare both Settings full layout and compact switcher layout for all 3 schemes");
        Assert.IsTrue(schemeControlXaml.Contains("x:Name=\"FullGlassyPresetGrid\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullPresetPureCrystalButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullPresetBalancedButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullPresetFrostedButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactPresetPureCrystalButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactPresetBalancedButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactPresetFrostedButton\""),
            "FullscreenSchemeControl must expose Pure Crystal, Balanced, and Frosted Glassy presets in both Settings and compact layouts");
        Assert.IsFalse(content.Contains("LiquidGlassBlurAmount") ||
                       content.Contains("LiquidGlassRefractionAmount") ||
                       content.Contains("LiquidGlassPassThroughAmount") ||
                       content.Contains("LiquidGlassSheenAmount"),
            "SettingsPage must remove the legacy Glassy blur/refraction/clarity/sheen sliders");
    }

    [TestMethod]
    public void TransportBar_IconTheming_StylesAndControlTemplates_Contain_Pressed_AccentFill()
    {
        var projectRoot = GetProjectRoot();
        var stylesPath = Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml");
        var glassStylesPath = Path.Combine(projectRoot, "Styles", "LiquidGlassStyles.xaml");

        var stylesXaml = File.ReadAllText(stylesPath);
        var glassXaml = File.ReadAllText(glassStylesPath);

        // 1. TransportIconButtonStyle uses modern rounded-square hover/press borders without archaic square PressedShadow
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"TransportIconButtonStyle\""), "MediaPlayerStyles.xaml must define TransportIconButtonStyle");
        Assert.IsTrue(stylesXaml.Contains("x:Name=\"ButtonContentBackground\"") &&
                      stylesXaml.Contains("Width=\"32\"") &&
                      stylesXaml.Contains("Height=\"32\"") &&
                      stylesXaml.Contains("CornerRadius=\"7\""),
            "TransportIconButtonStyle must render sleek 32x32 rounded-square borders on hover/press");
        Assert.IsFalse(stylesXaml.Contains("x:Name=\"PressedShadow\""),
            "TransportIconButtonStyle must remove the archaic square PressedShadow outline");
        Assert.IsTrue(stylesXaml.Contains("Storyboard.TargetName=\"ContentPresenter\" Storyboard.TargetProperty=\"Foreground\""),
            "TransportIconButtonStyle must animate ContentPresenter Foreground in Pressed visual state");
        Assert.IsTrue(stylesXaml.Contains("DiscreteObjectKeyFrame KeyTime=\"0\" Value=\"{ThemeResource AccentFillColorDefaultBrush}\""),
            "ContentPresenter Foreground must transition to AccentFillColorDefaultBrush when pressed");

        // 2. CleanPlayPauseButtonStyle uses squircle InnerCircle Border with transparent rest background and named ContentPresenter
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"CleanPlayPauseButtonStyle\""), "MediaPlayerStyles.xaml must define CleanPlayPauseButtonStyle");
        Assert.IsTrue(stylesXaml.Contains("<Border x:Name=\"InnerCircle\"") &&
                      stylesXaml.Contains("CornerRadius=\"11\"") &&
                      stylesXaml.Contains("Background=\"Transparent\""),
            "CleanPlayPauseButtonStyle must use a squircle InnerCircle Border with Transparent resting fill (no circle)");
        Assert.IsTrue(stylesXaml.Contains("x:Name=\"ContentPresenter\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Foreground=\"{TemplateBinding Foreground}\""),
            "CleanPlayPauseButtonStyle must declare named ContentPresenter with template-bound foreground");

        // 3. GlassIconButtonStyle defines named ContentPresenter and sets Foreground to AccentFillColorDefaultBrush on press
        Assert.IsTrue(glassXaml.Contains("x:Key=\"GlassIconButtonStyle\""), "LiquidGlassStyles.xaml must define GlassIconButtonStyle");
        Assert.IsTrue(glassXaml.Contains("Setter Target=\"ContentPresenter.Foreground\" Value=\"{ThemeResource AccentFillColorDefaultBrush}\""),
            "GlassIconButtonStyle must set ContentPresenter.Foreground to AccentFillColorDefaultBrush in Pressed state");
    }

    [TestMethod]
    public void TransportBar_IconTheming_CodeBehind_WiresClickAnimation_And_ActiveToggles()
    {
        var projectRoot = GetProjectRoot();
        var tbCsPath = Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs");
        var cs = File.ReadAllText(tbCsPath);

        // 1. Theming methods exist
        Assert.IsTrue(cs.Contains("InitializeTransportIconTheming()"), "TransportBar must define InitializeTransportIconTheming");
        Assert.IsTrue(cs.Contains("TriggerIconClickAccent(FontIcon icon, Button? button = null)"), "TransportBar must define TriggerIconClickAccent");
        Assert.IsTrue(cs.Contains("StartIconDecayAnimation"), "TransportBar must define StartIconDecayAnimation for smooth accent transitions");
        Assert.IsTrue(cs.Contains("ShouldIconStayAccent"), "TransportBar must define ShouldIconStayAccent to track active toggles");

        // 2. All 17 transport buttons and icons are registered
        Assert.IsTrue(cs.Contains("RegisterTransportButton(PlayPauseButton, PlayPauseIcon);"), "PlayPause button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(ShuffleButton, ShuffleIcon);"), "Shuffle button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(PreviousButton, PreviousIcon);"), "Previous button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(SkipBackButton, SkipBackIcon);"), "SkipBack button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(ReplayButton, ReplayIcon);"), "Replay button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(StopButton, StopIcon);"), "Stop button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(SkipForwardButton, SkipForwardIcon);"), "SkipForward button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(NextButton, NextIcon);"), "Next button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(RepeatButton, RepeatIcon);"), "Repeat button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(AudioButton, AudioIcon);"), "Audio button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(SubtitlesButton, SubtitlesIcon);"), "Subtitles button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(VolumeButton, VolumeIcon);"), "Volume button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(FlyoutVolumeButton, FlyoutVolumeIcon);"), "FlyoutVolume button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(FullscreenButton, FullscreenIcon);"), "Fullscreen button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(PipButton, PipIcon);"), "Pip button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(TvEpisodeQueueButton, TvEpisodeQueueIcon);"), "TvEpisodeQueue button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(LiquidGlassTuneButton, LiquidGlassTuneIcon);"), "LiquidGlassTune button/icon must be registered");
        Assert.IsTrue(cs.Contains("RegisterTransportButton(MoreButton, MoreIcon);"), "More button/icon must be registered");

        // 3. UpdateShuffleVisual and UpdateRepeatVisual accurately reflect active toggle state with theme accent
        Assert.IsTrue(cs.Contains("ShuffleIcon.Foreground = ThemeResourceHelper.GetThemeBrush(\"AccentFillColorDefaultBrush\")"),
            "UpdateShuffleVisual must apply theme accent brush when enabled");
        Assert.IsTrue(cs.Contains("RepeatIcon.Foreground = accentBrush;"),
            "UpdateRepeatVisual must apply theme accent brush when repeat is All or One");

        // 4. Flyouts stay accented while open
        Assert.IsTrue(cs.Contains("AudioMenuFlyout.Closed +="), "AudioMenuFlyout must restore icon foreground on close");
        Assert.IsTrue(cs.Contains("SubtitlesMenuFlyout.Closed +="), "SubtitlesMenuFlyout must restore icon foreground on close");
        Assert.IsTrue(cs.Contains("MoreMenuFlyout.Closed +="), "MoreMenuFlyout must restore icon foreground on close");
    }

    [TestMethod]
    public void TransportBar_HidesRedundantGlassySwitcherInFullscreen_UsesPopHoverSpring_And_AntiAliasesIconsAndBorders()
    {
        var projectRoot = GetProjectRoot();
        var tbCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        var stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        var springCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "SpringAnimationHelper.cs"));
        var mainXaml = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml"));
        var shaderHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LiquidGlass.hlsl"));
        var clusterHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LiquidGlassCluster.hlsl"));
        var mediaCardXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "MediaCard.xaml"));

        Assert.IsTrue(tbCs.Contains("bool isFullscreen = IsActiveFullscreenVideo || ThemeHelper.IsFullscreenPresentationActive;") &&
                      tbCs.Contains("bool shouldShow = isFeatureOn && !isFullscreen && _currentLayoutState != TransportBarLayoutState.Compact;"),
            "TransportBar must hide redundant LiquidGlassTuneButton in fullscreen where top-right FullscreenSchemeButton hosts the Glassy controls");

        Assert.IsFalse(stylesXaml.Contains("Storyboard.TargetName=\"ButtonScale\""),
            "TransportIconButtonStyle and CleanPlayPauseButtonStyle must not run competing XAML ButtonScale animations alongside SpringAnimationHelper");
        Assert.IsTrue(stylesXaml.Contains("<Style TargetType=\"FontIcon\">") &&
                      stylesXaml.Contains("SymbolThemeFontFamily"),
            "MediaPlayerStyles.xaml must enforce crisp vector SymbolThemeFontFamily and layout rounding globally on FontIcon");

        Assert.IsTrue(springCs.Contains("CompanionTargetProperty") &&
                      springCs.Contains("SetElevatedZIndex") &&
                      tbCs.Contains("SpringAnimationHelper.SetCompanionTarget(button, HoverButtonGlassHost);") &&
                      tbCs.Contains("SnapDip("),
            "SpringAnimationHelper and TransportBar must synchronize forward pop springs with companion glass lenses and snap hover coordinates to physical pixels");

        Assert.IsTrue(mainXaml.Contains("UseLayoutRounding=\"True\"") &&
                      !mediaCardXaml.Contains("BorderThickness=\"2.5\""),
            "MainWindow and cards must use integer pixel-rounded layout & borders for crisp multi-DPI rendering");

        Assert.IsTrue(shaderHlsl.Contains("aaInset") && clusterHlsl.Contains("aaInset"),
            "LiquidGlass shaders must inset SDF bounds for smooth anti-aliasing without quad-edge clipping");
    }

    [TestMethod]
    public void MainWindow_FullscreenTransitions_PreserveFrameContinuityBridgeAcrossModeAndReparent()
    {
        var projectRoot = GetProjectRoot();
        var mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        var frameServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LiquidGlassVideoFrameService.cs"));

        Assert.IsTrue(frameServiceCs.Contains("IsVideoFrameServerNeededForPresentation") &&
                      frameServiceCs.Contains("CloneCurrentUiFrameOnUiThread"),
            "LiquidGlassVideoFrameService must compute target presentation frame-server state and support GPU frame snapshot cloning");

        Assert.IsTrue(mainCs.Contains("CaptureAndAttachTransitionFreezeAsync") &&
                      mainCs.Contains("AttachTransitionFreezeToHost") &&
                      mainCs.Contains("WaitForPlaybackSurfaceReadyAndDismissFreezeAsync"),
            "MainWindow must maintain a continuity freeze frame overlay across fullscreen enter/exit presenter switches, source reloads, and VideoPlayerHost reparenting");

        Assert.IsFalse(mainCs.Contains("_ = ApplyLiquidGlassRefractionPreferenceAsync(LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo, refreshUiTheming: false);") ||
                       mainCs.Contains("_ = ApplyLiquidGlassRefractionPreferenceAsync(LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo);"),
            "Fullscreen enter/exit must overlap frame-server switching with the morph animation rather than deferring an unawaited source reset to finally");
    }

    [TestMethod]
    public void MediaControls_UseSquircles_CenteredHoverGlass_And_StrideAwareMfThumbnails()
    {
        var projectRoot = GetProjectRoot();
        var tbCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        var tbXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        var clusterCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LiquidGlassContainerCanvas.cs"));
        var mfCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "MediaFoundationThumbnailExtractor.cs"));

        Assert.IsTrue(tbCs.Contains("AddSlot(ShuffleButton, 10.0);") &&
                      tbCs.Contains("AddSlot(PreviousButton, 12.0);") &&
                      tbCs.Contains("AddSlot(PlayPauseButton, 14.0, semanticWeight: 1.0);") &&
                      tbXaml.Contains("CornerRadius=\"14\"") &&
                      tbCs.Contains("Math.Min(targetW, targetH) * 0.30"),
            "Transport media control droplets & hover lenses must use squircle corner radii (~0.30 ratio) instead of circles");

        Assert.IsTrue(tbCs.Contains("PlayPauseButton.Resources[\"SubtleFillColorSecondaryBrush\"] = _transparentGlassBrush;") &&
                      clusterCs.Contains("xform.TransformPoint(new Point(ew, eh))"),
            "Glassy Play/Pause hover must suppress InnerCircle gray fill and cluster canvas must transform full scaled bounds symmetrically around button center");

        Assert.IsTrue(mfCs.Contains("IMF2DBuffer") &&
                      mfCs.Contains("MF_MT_DEFAULT_STRIDE") &&
                      mfCs.Contains("MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED") &&
                      mfCs.Contains("DownsampleScanlinesToBgra"),
            "MediaFoundationThumbnailExtractor must read IMF2DBuffer Lock2D pitch and MF_MT_DEFAULT_STRIDE so non-mod16 / hardware-aligned videos never render diagonally sheared");
    }

    [TestMethod]
    public void MainWindow_NavigationIconTheming_AppliesCanonicalGlyphsAndThemeAccentColorWhenSelected()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var xamlPath = Path.Combine(projectRoot, "MainWindow.xaml");
        var csPath = Path.Combine(projectRoot, "MainWindow.xaml.cs");

        var xaml = File.ReadAllText(xamlPath);
        var cs = string.Concat(Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "WindowBoundsPersistenceService.cs"));

        // 1. All side pane navigation icons declare theme accent fill and canonical glyphs evenly in XAML
        Assert.IsTrue(xaml.Contains("x:Name=\"HomeNavIcon\""), "HomeNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"MusicNavIcon\""), "MusicNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"VideoNavIcon\""), "VideoNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"PlaylistsNavIcon\""), "PlaylistsNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"NowPlayingNavIcon\""), "NowPlayingNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamingNavIcon\""), "StreamingNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamMusicNavIcon\""), "StreamMusicNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamMoviesNavIcon\""), "StreamMoviesNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamTvShowsNavIcon\""), "StreamTvShowsNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamYouTubeNavIcon\""), "StreamYouTubeNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamTwitchNavIcon\""), "StreamTwitchNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamSportsNavIcon\""), "StreamSportsNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"SettingsNavAnimatedIcon\""), "SettingsNavAnimatedIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"SearchAnimatedIcon\""), "SearchAnimatedIcon must be declared");

        // 2. All compact flyout navigation icons declare theme accent fill and canonical glyphs
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutMusicNavIcon\""), "FlyoutMusicNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutMoviesNavIcon\""), "FlyoutMoviesNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutTvShowsNavIcon\""), "FlyoutTvShowsNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutYouTubeNavIcon\""), "FlyoutYouTubeNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutTwitchNavIcon\""), "FlyoutTwitchNavIcon must be declared");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutSportsNavIcon\""), "FlyoutSportsNavIcon must be declared");

        // Verify Sports tab glyph F131 in both navigation bar and flyout
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamSportsNavIcon\"") && xaml.Contains("&#xF131;"), "StreamSportsNavIcon must declare glyph F131");
        Assert.IsTrue(xaml.Contains("x:Name=\"FlyoutSportsNavIcon\"") && xaml.Contains("&#xF131;"), "FlyoutSportsNavIcon must declare glyph F131");

        // 3. Code-behind UpdateNavIconsState applies canonical glyph and theme accent brush when selected, neutral when unselected
        Assert.IsTrue(cs.Contains("public void UpdateNavIconsState(string? activeTag = null)"),
            "MainWindow must declare UpdateNavIconsState to update icons with canonical glyph and theme accent color when selected");
        Assert.IsTrue(cs.Contains("HomeNavIcon.Glyph = isHome ? \"\\uEA8A\" : \"\\uE80F\";") || cs.Contains("HomeNavIcon.Glyph = \"\\uE80F\";"), "HomeNavIcon must use solid glyph when selected and canonical outline E80F when unselected");
        Assert.IsTrue(cs.Contains("HomeNavIcon.Foreground = isHome ? accentBrush : neutralBrush;"), "HomeNavIcon must receive accentBrush when selected");
        Assert.IsTrue(cs.Contains("MusicNavIcon.Glyph = isMusic ? \"\\uEC4F\" : \"\\uE8D6\";") || cs.Contains("MusicNavIcon.Glyph = \"\\uE8D6\";"), "MusicNavIcon must use solid glyph when selected and canonical outline E8D6 when unselected");
        Assert.IsTrue(cs.Contains("MusicNavIcon.Foreground = isMusic ? accentBrush : neutralBrush;"), "MusicNavIcon must receive accentBrush when selected");
        Assert.IsTrue(cs.Contains("VideoNavIcon.Glyph = \"\\uE8B2\";"), "VideoNavIcon must retain canonical film reel glyph E8B2 without morphing to camcorder");
        Assert.IsTrue(cs.Contains("VideoNavIcon.Foreground = isVideos ? accentBrush : neutralBrush;"), "VideoNavIcon must receive accentBrush when selected");
        Assert.IsTrue(cs.Contains("PlaylistsNavIcon.Glyph = \"\\uE93C\";"), "PlaylistsNavIcon must retain canonical glyph E93C");
        Assert.IsTrue(cs.Contains("NowPlayingNavIcon.Glyph = \"\\uF5B0\";"), "NowPlayingNavIcon must retain canonical glyph F5B0");
        Assert.IsTrue(cs.Contains("StreamingNavIcon.Glyph = \"\\uE93E\";"), "StreamingNavIcon must retain canonical glyph E93E");
        Assert.IsTrue(cs.Contains("StreamSportsNavIcon.Foreground = isStreamSports ? accentBrush : neutralBrush;"), "StreamSportsNavIcon must receive accentBrush when selected");
        Assert.IsTrue(cs.Contains("FlyoutSportsNavIcon.Foreground = isStreamSports ? accentBrush : neutralBrush;"), "FlyoutSportsNavIcon must receive accentBrush when selected");
        Assert.IsTrue(cs.Contains("FlyoutSportsText.Foreground = isStreamSports ? accentBrush : neutralBrush;"), "FlyoutSportsText must receive accentBrush when selected");

        // 4. Pointer event routing: e.Handled = true removed so clicks bubble cleanly
        Assert.IsTrue(cs.Contains("UpdateNavIconsState(tag);"),
            "OnNavItemPointerPressed must invoke UpdateNavIconsState on press");
    }

    [TestMethod]
    public void MainWindow_StreamingNavigation_CollapsedFlyoutAndSportsRouting()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var xamlPath = Path.Combine(projectRoot, "MainWindow.xaml");
        var csPath = Path.Combine(projectRoot, "MainWindow.xaml.cs");

        var xaml = File.ReadAllText(xamlPath);
        var cs = string.Concat(Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "WindowBoundsPersistenceService.cs"));

        // 1. StreamingNavItem has Tapped handler attached
        Assert.IsTrue(xaml.Contains("x:Name=\"StreamingNavItem\"") && xaml.Contains("Tapped=\"OnStreamingNavItemTapped\""),
            "StreamingNavItem must declare Tapped=\"OnStreamingNavItemTapped\" to reliably open compact flyout");

        // 2. OnStreamingNavItemTapped shows compact flyout aligned beside the compact icon grid when collapsed
        Assert.IsTrue(cs.Contains("private void OnStreamingNavItemTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)"),
            "MainWindow must implement OnStreamingNavItemTapped");
        Assert.IsTrue(
            cs.Contains("ShowStreamingCompactFlyout(") &&
            cs.Contains("StreamingCompactFlyout.ShowAt(placementTarget, showOptions)"),
            "OnStreamingNavItemTapped must show StreamingCompactFlyout via ShowStreamingCompactFlyout");

        // 3. NavigateForNavItem handles sports routing
        Assert.IsTrue(cs.Contains("case \"streamSports\":"),
            "NavigateForNavItem must handle case streamSports");

        // 4. OnContentFrameNavigated handles sports page and flyout selection
        Assert.IsTrue(cs.Contains("activeNavTag = \"streamSports\";"),
            "OnContentFrameNavigated must set activeNavTag = streamSports for StreamingSportsPage");
        Assert.IsTrue(cs.Contains("FlyoutSportsIndicator.Visibility = (current == typeof(StreamingSportsPage))"),
            "UpdateStreamingFlyoutSelection must update FlyoutSportsIndicator");
    }

    [TestMethod]
    public void MainWindow_MiniPlayerAndPip_DeclaresInvariantsAndControlsSymmetrically()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        var projectRoot = dir?.FullName ?? "";

        var xamlPath = Path.Combine(projectRoot, "MainWindow.xaml");
        var csPath = Path.Combine(projectRoot, "MainWindow.xaml.cs");
        var tbCsPath = Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs");

        var xaml = File.ReadAllText(xamlPath);
        var cs = string.Concat(Directory.GetFiles(projectRoot, "MainWindow*.cs").Select(File.ReadAllText))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "WindowBoundsPersistenceService.cs"));
        var tbCs = File.ReadAllText(tbCsPath);

        // 1. MiniPlayer visual layout declarations
        Assert.IsTrue(xaml.Contains("x:Name=\"MiniPlayerGrid\""), "MiniPlayerGrid must be declared in MainWindow.xaml");
        Assert.IsTrue(xaml.Contains("DoubleTapped=\"OnMiniPlayerDoubleTapped\""), "MiniPlayerGrid must support double tap to restore/exit PiP");
        Assert.IsTrue(xaml.Contains("x:Name=\"MiniAudioFallbackIcon\""), "MiniAudioFallbackIcon must be declared for artwork fallback");

        // 2. TransportBar PiP state updates
        Assert.IsTrue(tbCs.Contains("void UpdatePipState()"), "TransportBar must implement UpdatePipState()");
        Assert.IsTrue(tbCs.Contains("Exit Picture in Picture"), "UpdatePipState must toggle tooltip/text between enter and exit PiP");

        // 3. Pointer & gesture disambiguation
        Assert.IsTrue(cs.Contains("IsInteractiveElement(e.OriginalSource as DependencyObject)"),
            "OnMiniPlayerPointerPressed must guard against interactive element clicks to prevent window drag hijacking");
        Assert.IsTrue(cs.Contains("void OnMiniPlayerDoubleTapped"),
            "MainWindow must implement OnMiniPlayerDoubleTapped");

        // 4. Keyboard shortcuts & navigation
        Assert.IsTrue(cs.Contains("case Windows.System.VirtualKey.Escape:") && cs.Contains("AppWindowPresenterKind.CompactOverlay"),
            "Escape key must toggle/exit PiP mode");

        // 5. Volume and Mute updates in PiP mode
        Assert.IsTrue(cs.Contains("nameof(PlaybackViewModel.Volume)") && cs.Contains("UpdateMiniVolumeIcon()"),
            "Volume change must trigger UpdateMiniVolumeIcon in CompactOverlay mode");
        Assert.IsTrue(cs.Contains("nameof(PlaybackViewModel.IsMuted)") && cs.Contains("UpdateMiniVolumeIcon()"),
            "IsMuted change must trigger UpdateMiniVolumeIcon in CompactOverlay mode");

        // 6. Pre-PiP bounds preservation on close
        Assert.IsTrue(cs.Contains("SaveWindowBounds") && (cs.Contains("_prePipWindowSize.HasValue") || cs.Contains("prePipWindowSize is")),
            "SaveWindowBounds must persist pre-pip window bounds when closed in CompactOverlay");
    }

    [TestMethod]
    public void Glassy_RemovesSpecularBorder_AndWindowedTransportBarHeightIs120()
    {
        var projectRoot = GetProjectRoot();
        string themeHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"));
        string transportCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string mainWindowCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string mainWindowXaml = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml"));
        string stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        string queueOverlayXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TvEpisodeQueueOverlay.xaml"));
        string shaderHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LiquidGlass.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LiquidGlassCluster.hlsl"));

        Assert.IsTrue(themeHelperCs.Contains("FullscreenControlsScheme.Glassy => CreateFullscreenTransparentSpecularBackgroundBrush()") &&
                      themeHelperCs.Contains("FullscreenControlsScheme.Glassy => new Thickness(0.0)") &&
                      themeHelperCs.Contains("GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent"),
            "ThemeHelper must suppress XAML specular borders for FullscreenControlsScheme.Glassy while preserving Transparent scheme.");
        Assert.IsTrue(transportCs.Contains("if (ThemeHelper.GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)"),
            "TransportBar must avoid applying FullscreenSpecularBorderBrush styles in fullscreen Glassy menus.");
        Assert.IsTrue(mainWindowCs.Contains("if (!FullscreenSchemeFlyout.IsOpen)") &&
                      !mainWindowCs.Contains("!FullscreenSchemeFlyout.IsOpen && !IsFullscreenLiquidGlassEnabled"),
            "MainWindow must style FullscreenSchemeFlyout without inheriting FullscreenSpecularBorderBrush in Glassy mode.");
        Assert.IsFalse(shaderHlsl.Contains("outerRimThread") || clusterHlsl.Contains("outerRimThread"),
            "Glassy Liquid Glass pixel shaders must not draw a crisp outer white specular border thread.");

        Assert.IsTrue(stylesXaml.Contains("<x:Double x:Key=\"TransportBarHeight\">120</x:Double>"),
            "TransportBarHeight resource must be 120 DIPs.");
        Assert.IsTrue(mainWindowXaml.Contains("x:Name=\"ContentFrameHost\" x:FieldModifier=\"public\" Margin=\"0,0,0,120\"") &&
                      mainWindowCs.Contains("TransportControls.ActualHeight > 10 ? TransportControls.ActualHeight : 120.0;") &&
                      queueOverlayXaml.Contains("Margin=\"0,0,0,120\"") &&
                      queueOverlayXaml.Contains("Margin=\"16,0,16,140\""),
            "MainWindow and TvEpisodeQueueOverlay margins and fallback clearance must synchronize with the 120 DIP TransportBar height.");
    }
}
