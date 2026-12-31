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
        var lensCsPath = Path.Combine(projectRoot, "Controls", "LumenRefractionLens.cs");

        var xaml = File.ReadAllText(transportBarXamlPath);
        Assert.IsTrue(xaml.Contains("x:Name=\"BarGrid\"") && xaml.Contains("Background=\"Transparent\""),
            "TransportBar BarGrid must declare transparent background in XAML to avoid opaque black flash on load");
        Assert.IsTrue(xaml.Contains("x:Name=\"LumenTuneButton\"") &&
                      xaml.Contains("x:Name=\"TuneCrystalButton\"") &&
                      xaml.Contains("x:Name=\"TuneBalancedButton\"") &&
                      xaml.Contains("x:Name=\"TuneFrostedButton\""),
            "TransportBar must host conditional LumenTuneButton with Crystal, Balanced, and Frosted preset buttons");
        Assert.IsFalse(xaml.Contains("LumenBlurSlider") || xaml.Contains("LumenRefractionSlider"),
            "TransportBar must replace legacy Lumen sliders with Crystal, Balanced, and Frosted presets");
        Assert.IsTrue(xaml.Contains("x:Name=\"LumenTuneIcon\"") && xaml.Contains("Glyph=\"&#xE81E;\"") && !xaml.Contains("Glyph=\"&#xE7B3;\""),
            "LumenTuneIcon must use the layer glass glyph (&#xE81E;) instead of the eye glyph");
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
        Assert.IsTrue(cs.Contains("UpdatePlayPauseLumenHost") && cs.Contains("ShowHoverButtonGlass"),
            "TransportBar must wire Lumen refraction for PlayPauseButton and hovered transport buttons");

        var audioRoutingCs = File.ReadAllText(transportBarAudioRoutingPath);
        Assert.IsTrue(audioRoutingCs.Contains("LumenTuneFlyout?.IsOpen != true") && audioRoutingCs.Contains("SaveImmediate()"),
            "TransportBar Lumen sliders must ignore init ValueChanged before flyout open and flush via SaveImmediate");

        var lensCs = File.ReadAllText(lensCsPath);
        Assert.IsTrue(lensCs.Contains("CanvasEdgeBehavior.Clamp") &&
                      lensCs.Contains("DrawReducedTransparencyFallback(") &&
                      lensCs.Split("DrawRoundedRectangle(").Length == 2,
            "LumenRefractionLens must clamp sampling edges and only call DrawRoundedRectangle inside the reduced-transparency fallback");
        Assert.IsTrue(lensCs.Contains("AutoActivateFullscreen"),
            "LumenRefractionLens must support AutoActivateFullscreen so menus and flyouts refract on their first render pass");
        var lensType = typeof(LumiereMediaPlayer.Controls.LumenRefractionLens);
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LumenRefractionLens.LensCornerRadius))?.PropertyType,
            "LensCornerRadius must be double so WinUI XAML parser does not throw Single conversion XamlParseException");
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LumenRefractionLens.BlurScale))?.PropertyType,
            "BlurScale must be double so WinUI XAML parser does not throw Single conversion XamlParseException");
        Assert.AreEqual(typeof(double), lensType.GetProperty(nameof(LumiereMediaPlayer.Controls.LumenRefractionLens.RefractionScale))?.PropertyType,
            "RefractionScale must be double so WinUI XAML parser does not throw Single conversion XamlParseException");

        var stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        Assert.IsTrue(stylesXaml.Contains("AutoActivateFullscreen=\"True\""),
            "Flyout and menu presenter templates must embed auto-activating LumenRefractionLens from template instantiation");
        Assert.IsTrue(stylesXaml.Contains("x:Key=\"LumenMenuFlyoutPresenterStyle\"") && stylesXaml.Contains("x:Key=\"LumenFlyoutPresenterStyle\""),
            "MediaPlayerStyles.xaml must define Lumen menu and flyout presenter styles for Lumen + Acrylic mode");

        var uiBackdropServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenUiBackdropService.cs"));
        Assert.IsTrue(uiBackdropServiceCs.Contains("RenderTargetBitmap") && uiBackdropServiceCs.Contains("CanvasBitmap.CreateFromBytes"),
            "LumenUiBackdropService must capture in-app UI into a Lumen CanvasBitmap for windowed optical refraction");

        var frameServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenVideoFrameService.cs"));
        Assert.IsTrue(frameServiceCs.Contains("_uiFrontGeneration != currentGen") && frameServiceCs.Contains("sizeHost.ActualWidth"),
            "LumenVideoFrameService must retire stale frames on generation changes and compute live host video rects on the first pass");

        var themeHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "SystemBackdropFactory.cs"))
            + File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "FullscreenPopupTracker.cs"));
        var mainCs = File.ReadAllText(mainWindowCsPath);
        Assert.IsTrue(mainCs.Contains("if (IsCurrentBackdropSolidWindow())"),
            "MainWindow RootGrid_SizeChanged must only set solid background when backdrop is Solid (including Studio/Lumen + Solid)");
        Assert.IsTrue(mainCs.Contains("ThemeHelper.ApplyMetadataOverlayTheming(FullscreenMetadataOverlay, FullscreenMetadataRefractionHost, isFullscreenVideo: true,") &&
                      themeHelperCs.Contains("overlay.RequestedTheme = ElementTheme.Dark;"),
            "FullscreenMetadataOverlay must apply Dark theme during fullscreen video for legibility over video frames");
        Assert.IsTrue(mainCs.Contains("UpdateFullscreenMetadataGlassState()") && mainCs.Contains("FullscreenBackGlassHost"),
            "MainWindow must wire Lumen lenses for FullscreenMetadataOverlay and FullscreenBackButton");

        var mainXaml = File.ReadAllText(mainWindowXamlPath);
        Assert.IsTrue(mainXaml.Contains("x:Name=\"FullscreenMetadataOverlay\"") && mainXaml.Contains("Background=\"#E610141C\""),
            "FullscreenMetadataOverlay must declare high contrast dark backing in XAML");
        Assert.IsTrue(mainXaml.Contains("x:Name=\"FullscreenMetadataRefractionHost\"") && mainXaml.Contains("x:Name=\"FullscreenBackGlassHost\""),
            "MainWindow.xaml must declare FullscreenMetadataRefractionHost and FullscreenBackGlassHost");
        Assert.IsTrue(mainCs.Contains("OnFullscreenMediaOpened") && mainCs.Contains("FullscreenBackGlassHost.BorderBrush"),
            "MainWindow must keep FullscreenBackGlassHost border & refraction active continuously regardless of hover");

        // Regression guards for Windowed Lumen (Lumen) mode
        var flyoutHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "FlyoutHelper.cs"));
        var backdropMgrCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "WindowBackdropManager.cs"));
        var transportBarXaml = File.ReadAllText(transportBarXamlPath);
        Assert.IsFalse(themeHelperCs.Contains("UpdatePresenterLumenRefraction(presenter, false);"),
            "ApplyPresenterInstanceTheme must not unconditionally disable LumenRefractionHost in windowed mode");
        Assert.IsTrue(flyoutHelperCs.Contains("ThemeHelper.UpdatePresenterLumenRefraction(presenter,") &&
                      cs.Contains("ThemeHelper.UpdatePresenterLumenRefraction(presenter,"),
            "FlyoutHelper and TransportBar must synchronize presenter LumenRefractionHost in windowed mode");
        Assert.IsTrue(themeHelperCs.Contains("backdrop == AppThemeBackdrop.Lumen") &&
                      stylesXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />") &&
                      transportBarXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />") &&
                      mainXaml.Contains("<Setter Property=\"Template\" Value=\"{StaticResource CinematicFlyoutPresenterTemplate}\" />"),
            "Windowed Lumen flyouts must preserve translucent AcrylicBrush surfaces and include CinematicFlyoutPresenterTemplate");
        Assert.IsTrue(lensCs.Contains("ResolveLensOriginInMainRoot") && lensCs.Contains("ClientToScreen"),
            "LumenRefractionLens must resolve popup origins across XamlRoot boundaries into MainWindow coordinates");
        Assert.IsTrue(backdropMgrCs.Contains("ApplyLumenSurfaceStyling(") &&
                      backdropMgrCs.Contains("RegisterScrollViewerCapture(") &&
                      mainCs.Contains("UpdateNavigationPaneLumenLens(") &&
                      mainCs.Contains("UpdateActivePageBottomScrollClearance("),
            "WindowBackdropManager and MainWindow must apply card glass surfaces, scroll capture, nav drawer lens, and transport bar overlap cleanly");

        // Regression guards for ComboBoxes, HoverPreviewPopup, ContentDialog, Netflix card bottom, and Option A/B nav rail
        var comboBoxHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ComboBoxHelper.cs"));
        var scrubberCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.Scrubber.cs"));
        var previewHostXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "VideoHoverPreviewHost.xaml"));
        var previewHostCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        Assert.IsTrue(themeHelperCs.Contains("if (backdrop == AppThemeBackdrop.Lumen)") &&
                      comboBoxHelperCs.Contains("UpdateComboBoxPopupLumenHost("),
            "ComboBox dropdown popups must render translucent Acrylic and Lumen LumenRefractionLens in Lumen mode");
        Assert.IsTrue(themeHelperCs.Contains("UpdateContentDialogLumenHost(") &&
                      transportBarXaml.Contains("x:Name=\"HoverPreviewGlassHost\"") &&
                      cs.Contains("UpdateHoverPreviewLumenHost(") &&
                      scrubberCs.Contains("UpdateHoverPreviewLumenHost("),
            "ContentDialog and seekbar HoverPreviewPopup must wire LumenRefractionLens hosts");
        Assert.IsTrue(previewHostXaml.Contains("x:Name=\"BottomGlassRefractionHost\"") &&
                      previewHostCs.Contains("UpdateBottomGlassRefractionHost(") &&
                      previewHostCs.Contains("CreateLumenPreviewAcrylicBrush("),
            "VideoHoverPreviewHost Netflix card bottom must apply Lumen optical refraction + lighter Acrylic in compact and expanded modes");
        Assert.IsTrue(mainCs.Contains("IsWindowedOptionARailActive(") &&
                      mainCs.Contains("UpdateSplitViewOptionAPlacement(") &&
                      mainCs.Contains("UpdateNavigationRailItemPills("),
            "Navigation rail must apply Option A overlay refraction when windowed and Option B split rail + glass pills in maximized/fullscreen");

        // Regression guards for MicaAlt canvas, ContentFrameHost non-self capture, GPU frosted sharing, and universal sliders
        Assert.IsTrue(backdropMgrCs.Contains("AppThemeBackdrop.Lumen => CreateLumenSystemBackdrop()") &&
                      backdropMgrCs.Contains("new DesktopAcrylicBackdrop()") &&
                      backdropMgrCs.Contains("sv.ViewChanging +=") &&
                      backdropMgrCs.Contains("NotifyInteractionMoving(") &&
                      backdropMgrCs.Contains("NotifyScrollSettled("),
            "Lumen backdrop must route Acrylic/Desktop/Live Desktop through CreateLumenSystemBackdrop and use stall-free interaction tracking across scroll transitions");
        Assert.IsTrue(uiBackdropServiceCs.Contains("AcquireFrostedUiSnapshotAndRect") &&
                      uiBackdropServiceCs.Contains("NotifyEnvironmentChanged") &&
                      uiBackdropServiceCs.Contains("NotifyInteractionMoving") &&
                      uiBackdropServiceCs.Contains("SetPixelBytes"),
            "LumenUiBackdropService must use GPU frosted cache, settle-based interaction notifications, and pooled pixel updates");
        Assert.IsTrue(themeHelperCs.Contains("CreateLumenAcrylicBrush(") &&
                      themeHelperCs.Contains("CreateLumenFresnelRimBrush(") &&
                      !themeHelperCs.Contains("FromArgb(64, 0, 0, 0)") &&
                      backdropMgrCs.Contains("ThemeHelper.CreateLumenFresnelRimBrush"),
            "ThemeHelper and WindowBackdropManager must unify Acrylic pass-through and Light/Dark Fresnel rims");
        Assert.IsTrue(transportBarXaml.Contains("x:Name=\"TuneCrystalButton\"") &&
                      transportBarXaml.Contains("x:Name=\"TuneBalancedButton\"") &&
                      transportBarXaml.Contains("x:Name=\"TuneFrostedButton\"") &&
                      transportBarXaml.Contains("x:Name=\"PreviousGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"NextGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"ProgressCapsuleGlassHost\"") &&
                      transportBarXaml.Contains("x:Name=\"RightControlsCapsuleGlassHost\""),
            "TransportBar must expose Crystal/Balanced/Frosted preset toggles and floating droplet/capsule glass hosts");
        Assert.IsTrue(lensCs.Contains("PixelShaderEffect") &&
                      lensCs.Contains("SamplerCoordinateMapping.Offset") &&
                      lensCs.Contains("MaxSamplerOffset") &&
                      lensCs.Contains("IsNestedInGlassSurface") &&
                      themeHelperCs.Contains("passFactor >= 0.96") &&
                      themeHelperCs.Contains("sheen <= 0.01"),
            "LumenRefractionLens must run a single-pass compiled HLSL PixelShaderEffect with offset sampling, nested clarity, Pass-through, and Sheen support");
        Assert.IsTrue(cs.Contains("UpdateFloatingGlassBarChrome(") &&
                      cs.Contains("LumenRefractionHost.Visibility = Visibility.Collapsed"),
            "TransportBar must render unobstructed floating circular buttons and capsules rather than a full-width dark bar slab");

        var shaderHlslPath = Path.Combine(projectRoot, "Shaders", "Lumen.hlsl");
        var shaderCsoPath = Path.Combine(projectRoot, "Shaders", "Lumen.cso");
        Assert.IsTrue(File.Exists(shaderHlslPath), $"Compiled shader source must exist at {shaderHlslPath}");
        Assert.IsTrue(File.Exists(shaderCsoPath), $"Compiled D2D pixel shader must exist at {shaderCsoPath}");
        var shaderBytes = File.ReadAllBytes(shaderCsoPath);
        Assert.IsTrue(shaderBytes.Length > 1024, "Lumen.cso bytecode must contain compiled DXBC shader instructions");
        Assert.AreEqual("DXBC", System.Text.Encoding.ASCII.GetString(shaderBytes, 0, 4),
            "Lumen.cso must begin with a valid DXBC bytecode container header");
        using (var embeddedStream = typeof(LumiereMediaPlayer.Controls.LumenRefractionLens).Assembly
            .GetManifestResourceStream("LumiereMediaPlayer.Shaders.Lumen.cso"))
        {
            Assert.IsNotNull(embeddedStream, "LumiereMediaPlayer.Shaders.Lumen.cso must be embedded in the app assembly");
            Assert.AreEqual(shaderBytes.Length, (int)embeddedStream!.Length,
                "Embedded shader resource size must match compiled Lumen.cso");
        }
        var shaderHlsl = File.ReadAllText(shaderHlslPath);
        Assert.IsTrue(shaderHlsl.Contains("D2D_INPUT0_COMPLEX") &&
                      shaderHlsl.Contains("D2D_REQUIRES_SCENE_POSITION") &&
                      shaderHlsl.Contains("D2DSampleInputAtOffset") &&
                      shaderHlsl.Contains("MaterializeProgress") &&
                      shaderHlsl.Contains("DpiScale"),
            "Lumen.hlsl must use complex offset D2D sampling, materialize progression, and DPI-normalized scene coordinates");

        // Regression guards for Apple Lumen -> Windows/Lumen translation architecture
        Assert.IsFalse(backdropMgrCs.Contains("\"MediaCardStyle\"") || backdropMgrCs.Contains("\"MediaCardSecondaryStyle\""),
            "WindowBackdropManager must reserve glass styling for navigation/control chrome and keep media content cards crisp on MicaAlt");
        Assert.IsTrue(transportBarXaml.Contains("x:Name=\"CenterClusterGlassHost\"") &&
                      cs.Contains("EnsureCenterClusterAttached(") &&
                      File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs")).Contains("LumenCluster.cso"),
            "TransportBar must host a unified GlassEffectContainer (LumenContainerCanvas) for center droplets");

        var accentProviderCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "SystemAccentProvider.cs"));
        Assert.IsTrue(accentProviderCs.Contains("AdvancedEffectsEnabledChanged") &&
                      accentProviderCs.Contains("IsTransparencyEnabled") &&
                      frameServiceCs.Contains("ResolveEffectiveParameters("),
            "SystemAccentProvider and LumenVideoFrameService must enforce Windows Reduced Transparency and High Contrast accessibility fallbacks");

        var clusterHlslPath = Path.Combine(projectRoot, "Shaders", "LumenCluster.hlsl");
        var clusterCsoPath = Path.Combine(projectRoot, "Shaders", "LumenCluster.cso");
        Assert.IsTrue(File.Exists(clusterHlslPath) && File.Exists(clusterCsoPath), "LumenCluster shader source and DXBC bytecode must exist");
        var clusterBytes = File.ReadAllBytes(clusterCsoPath);
        Assert.IsTrue(clusterBytes.Length > 1024, "LumenCluster.cso must contain compiled DXBC shader instructions");
        Assert.AreEqual("DXBC", System.Text.Encoding.ASCII.GetString(clusterBytes, 0, 4),
            "LumenCluster.cso must begin with a valid DXBC header");
        using (var clusterStream = typeof(LumiereMediaPlayer.Controls.LumenRefractionLens).Assembly
            .GetManifestResourceStream("LumiereMediaPlayer.Shaders.LumenCluster.cso"))
        {
            Assert.IsNotNull(clusterStream, "LumiereMediaPlayer.Shaders.LumenCluster.cso must be embedded in the app assembly");
            Assert.AreEqual(clusterBytes.Length, (int)clusterStream!.Length,
                "Embedded cluster shader resource size must match compiled LumenCluster.cso");
        }
        var clusterHlsl = File.ReadAllText(clusterHlslPath);
        Assert.IsTrue(clusterHlsl.Contains("PolySmin") && clusterHlsl.Contains("inBounds") && clusterHlsl.Contains("BackdropBounds") && clusterHlsl.Contains("ToneMapSample"),
            "LumenCluster.hlsl must support smooth polynomial container bridging, bounds clipping, and HDR tone mapping");
        Assert.IsTrue(lensCs.Contains("IsOverlappingRect(") && lensCs.Contains("BackdropBounds"),
            "LumenRefractionLens must check spatial backdrop overlap and pass BackdropBounds to prevent out-of-bounds clamping smears");

        // Regression guards for crash safety, shared Lumen device affinity, and fullscreen .clear buttons
        var containerCanvasCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs"));
        Assert.IsTrue(frameServiceCs.Contains("_videoBlurScale") &&
                      frameServiceCs.Contains("_frostedLock") &&
                      !frameServiceCs.Contains("transform.Dispose()"),
            "LumenVideoFrameService must cache ScaleEffect safely outside CreateDrawingSession to avoid native 0xC0000005 Dispose crashes");
        var mainPresenterCs = mainCs + File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "FrameServerPresenterController.cs"));
        Assert.IsTrue(lensCs.Contains("LumenGraphicsDeviceProvider.GetDevice()") &&
                      lensCs.Contains("ReferenceEquals(sourceBitmap.Device, device)") &&
                      containerCanvasCs.Contains("LumenGraphicsDeviceProvider.GetDevice()") &&
                      containerCanvasCs.Contains("RehookTrackedElements()") &&
                      mainCs.Contains("LumenGraphicsDeviceProvider.GetDevice()") &&
                      mainPresenterCs.Contains("CanvasSwapChainPanel") &&
                      mainPresenterCs.Contains("ReferenceEquals(frame.Device, _frameServerVideoSwapChain.Device)"),
            "Lumen canvases and video swapchain must share a single LumenGraphicsDeviceProvider CanvasDevice and validate device affinity + draw exceptions cleanly");
        Assert.IsTrue(flyoutHelperCs.Contains("SetPresenterTranslationEnabled(") &&
                      flyoutHelperCs.Contains("_translationEnabledPresenters"),
            "FlyoutHelper must track translation enablement before calling StopAnimation(Translation) to avoid ArgumentException");
        Assert.IsTrue(mainCs.Contains("LumenVariant.Clear") &&
                      mainXaml.Contains("x:Name=\"FullscreenBackButtonContainer\"") &&
                      mainCs.Contains("FullscreenTopBar.Background = glassActive") &&
                      cs.Contains("UpdateRightClusterButtonGlassChrome(") &&
                      cs.Contains("RightHoverIndicatorCanvas"),
            "Fullscreen Lumen controls must use circular .clear droplets, clear top bar scrim, and circular right-cluster chrome");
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
            "SettingsPage must embed modular FullscreenSchemeControl (Acrylic / Transparent / Lumen)");
        var schemeControlXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "FullscreenSchemeControl.xaml"));
        Assert.IsTrue(schemeControlXaml.Contains("x:Name=\"FullAcrylicButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullTransparentButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"FullLumenButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactAcrylicButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactTransparentButton\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactLumenButton\""),
            "FullscreenSchemeControl must declare both Settings full layout and compact switcher layout for all 3 schemes");
        Assert.IsTrue(schemeControlXaml.Contains("x:Name=\"FullPipelineStatusText\"") &&
                      schemeControlXaml.Contains("x:Name=\"CompactPipelineStatusText\""),
            "FullscreenSchemeControl must display live pipeline status in both full and compact layouts");
        Assert.IsFalse(schemeControlXaml.Contains("FullLumenPresetGrid") ||
                       schemeControlXaml.Contains("CompactPresetPanel") ||
                       schemeControlXaml.Contains("FullLiquidButton"),
            "FullscreenSchemeControl must expose only the 3 canonical schemes (Acrylic / Transparent / Lumen) with no legacy Liquid or preset rows.");
        Assert.IsFalse(content.Contains("LumenBlurAmount") ||
                       content.Contains("LumenRefractionAmount") ||
                       content.Contains("LumenPassThroughAmount") ||
                       content.Contains("LumenSheenAmount"),
            "SettingsPage must remove the legacy Lumen blur/refraction/clarity/sheen sliders");
    }

    [TestMethod]
    public void TransportBar_IconTheming_StylesAndControlTemplates_Contain_Pressed_AccentFill()
    {
        var projectRoot = GetProjectRoot();
        var stylesPath = Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml");
        var glassStylesPath = Path.Combine(projectRoot, "Styles", "LumenStyles.xaml");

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
        Assert.IsTrue(glassXaml.Contains("x:Key=\"GlassIconButtonStyle\""), "LumenStyles.xaml must define GlassIconButtonStyle");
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
        Assert.IsTrue(cs.Contains("RegisterTransportButton(LumenTuneButton, LumenTuneIcon);"), "LumenTune button/icon must be registered");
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
    public void TransportBar_HidesRedundantLumenSwitcherInFullscreen_UsesPopHoverSpring_And_AntiAliasesIconsAndBorders()
    {
        var projectRoot = GetProjectRoot();
        var tbCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        var stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        var springCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "SpringAnimationHelper.cs"));
        var mainXaml = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml"));
        var shaderHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "Lumen.hlsl"));
        var clusterHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LumenCluster.hlsl"));
        var mediaCardXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "MediaCard.xaml"));

        Assert.IsTrue(tbCs.Contains("bool isFullscreen = IsActiveFullscreenVideo || ThemeHelper.IsFullscreenPresentationActive;") &&
                      tbCs.Contains("bool shouldShow = isFeatureOn && !isFullscreen && _currentLayoutState != TransportBarLayoutState.Compact;"),
            "TransportBar must hide redundant LumenTuneButton in fullscreen where top-right FullscreenSchemeButton hosts the Lumen controls");

        Assert.IsFalse(stylesXaml.Contains("Storyboard.TargetName=\"ButtonScale\""),
            "TransportIconButtonStyle and CleanPlayPauseButtonStyle must not run competing XAML ButtonScale animations alongside SpringAnimationHelper");
        Assert.IsTrue(stylesXaml.Contains("<Style TargetType=\"FontIcon\">") &&
                      stylesXaml.Contains("SymbolThemeFontFamily"),
            "MediaPlayerStyles.xaml must enforce crisp vector SymbolThemeFontFamily and layout rounding globally on FontIcon");

        Assert.IsTrue(springCs.Contains("CompanionTargetProperty") &&
                      springCs.Contains("SetElevatedZIndex") &&
                      tbCs.Contains("SpringAnimationHelper.SetCompanionTarget(button, targetIndicator);") &&
                      tbCs.Contains("SnapDip("),
            "SpringAnimationHelper and TransportBar must synchronize forward pop springs with companion glass lenses and snap hover coordinates to physical pixels");

        Assert.IsTrue(mainXaml.Contains("UseLayoutRounding=\"True\"") &&
                      !mediaCardXaml.Contains("BorderThickness=\"2.5\""),
            "MainWindow and cards must use integer pixel-rounded layout & borders for crisp multi-DPI rendering");

        Assert.IsTrue(shaderHlsl.Contains("aaInset") && clusterHlsl.Contains("aaInset"),
            "Lumen shaders must inset SDF bounds for smooth anti-aliasing without quad-edge clipping");
    }

    [TestMethod]
    public void MainWindow_FullscreenTransitions_PreserveFrameContinuityBridgeAcrossModeAndReparent()
    {
        var projectRoot = GetProjectRoot();
        var mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        var frameServiceCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenVideoFrameService.cs"));

        Assert.IsTrue(frameServiceCs.Contains("IsVideoFrameServerNeededForPresentation") &&
                      frameServiceCs.Contains("CloneCurrentUiFrameOnUiThread"),
            "LumenVideoFrameService must compute target presentation frame-server state and support GPU frame snapshot cloning");

        Assert.IsTrue(mainCs.Contains("CaptureAndAttachTransitionFreezeAsync") &&
                      mainCs.Contains("AttachTransitionFreezeToHost") &&
                      mainCs.Contains("WaitForPlaybackSurfaceReadyAndDismissFreezeAsync"),
            "MainWindow must maintain a continuity freeze frame overlay across fullscreen enter/exit presenter switches, source reloads, and VideoPlayerHost reparenting");

        Assert.IsFalse(mainCs.Contains("_ = ApplyLumenRefractionPreferenceAsync(LumenVideoFrameService.IsVideoFrameServerNeededForVideo, refreshUiTheming: false);") ||
                       mainCs.Contains("_ = ApplyLumenRefractionPreferenceAsync(LumenVideoFrameService.IsVideoFrameServerNeededForVideo);"),
            "Fullscreen enter/exit must overlap frame-server switching with the morph animation rather than deferring an unawaited source reset to finally");
    }

    [TestMethod]
    public void MediaControls_UseSquircles_CenteredHoverGlass_And_StrideAwareMfThumbnails()
    {
        var projectRoot = GetProjectRoot();
        var tbCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        var tbXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        var clusterCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs"));
        var mfCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "MediaFoundationThumbnailExtractor.cs"));

        var geomCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenGeometry.cs"));
        Assert.IsTrue(tbCs.Contains("AddSlot(ShuffleButton, 10.0);") &&
                      tbCs.Contains("AddSlot(PreviousButton, 12.0);") &&
                      tbCs.Contains("AddSlot(PlayPauseButton, 14.0, semanticWeight: 1.0);") &&
                      tbXaml.Contains("CornerRadius=\"14\"") &&
                      geomCs.Contains("Math.Min(targetW, targetH) * 0.30"),
            "Transport media control droplets & hover lenses must use squircle corner radii (~0.30 ratio) instead of circles");

        Assert.IsTrue(tbCs.Contains("PlayPauseButton.Resources[\"SubtleFillColorSecondaryBrush\"] = _transparentGlassBrush;") &&
                      clusterCs.Contains("xform.TransformPoint(new Point(ew, eh))"),
            "Lumen Play/Pause hover must suppress InnerCircle gray fill and cluster canvas must transform full scaled bounds symmetrically around button center");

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
    public void Lumen_RemovesSpecularBorder_AndWindowedTransportBarHeightIs120()
    {
        var projectRoot = GetProjectRoot();
        string themeHelperCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"));
        string transportCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string mainWindowCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string mainWindowXaml = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml"));
        string stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        string queueOverlayXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TvEpisodeQueueOverlay.xaml"));
        string shaderHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "LumenCluster.hlsl"));

        Assert.IsTrue(themeHelperCs.Contains("FullscreenControlsScheme.Lumen => CreateFullscreenTransparentSpecularBackgroundBrush()") &&
                      themeHelperCs.Contains("FullscreenControlsScheme.Lumen => new Thickness(0.0)") &&
                      themeHelperCs.Contains("GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent"),
            "ThemeHelper must suppress XAML specular borders for FullscreenControlsScheme.Lumen while preserving Transparent scheme.");
        Assert.IsTrue(transportCs.Contains("if (ThemeHelper.GetEffectiveFullscreenScheme() != FullscreenControlsScheme.Transparent)"),
            "TransportBar must avoid applying FullscreenSpecularBorderBrush styles in fullscreen Lumen menus.");
        Assert.IsTrue(mainWindowCs.Contains("if (!FullscreenSchemeFlyout.IsOpen)") &&
                      !mainWindowCs.Contains("!FullscreenSchemeFlyout.IsOpen && !IsFullscreenLumenEnabled"),
            "MainWindow must style FullscreenSchemeFlyout without inheriting FullscreenSpecularBorderBrush in Lumen mode.");
        Assert.IsFalse(shaderHlsl.Contains("outerRimThread") || clusterHlsl.Contains("outerRimThread"),
            "Lumen Lumen pixel shaders must not draw a crisp outer white specular border thread.");

        Assert.IsTrue(stylesXaml.Contains("<x:Double x:Key=\"TransportBarHeight\">120</x:Double>"),
            "TransportBarHeight resource must be 120 DIPs.");
        Assert.IsTrue(mainWindowXaml.Contains("x:Name=\"ContentFrameHost\" x:FieldModifier=\"public\" Margin=\"0,0,0,120\"") &&
                      mainWindowCs.Contains("TransportControls.ActualHeight > 10 ? TransportControls.ActualHeight : 120.0;") &&
                      queueOverlayXaml.Contains("Margin=\"0,0,0,120\"") &&
                      queueOverlayXaml.Contains("Margin=\"16,0,16,140\""),
            "MainWindow and TvEpisodeQueueOverlay margins and fallback clearance must synchronize with the 120 DIP TransportBar height.");
    }

    [TestMethod]
    public void LumenGeometry_ComputeAdaptiveIndicatorLayout_HarmonizesShapeAndSpace()
    {
        // Windowed capsule start (Volume on left end of right capsule): outer-left hugs capsule, inner-right stays tailored.
        var start = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            buttonWidth: 36, buttonHeight: 36, contentWidth: 16, contentHeight: 16,
            spacingBefore: 0, spacingAfter: 8, outerCapsuleRadius: 21, outerCapsulePadding: 3,
            TransportIndicatorRole.CapsuleStart, isFullscreenLumen: false);
        Assert.AreEqual(start.TopLeftRadius, start.BottomLeftRadius, 0.001);
        Assert.AreEqual(start.TopRightRadius, start.BottomRightRadius, 0.001);
        Assert.IsTrue(start.TopLeftRadius > start.TopRightRadius,
            $"CapsuleStart outer-left radius ({start.TopLeftRadius}) must exceed inner-right radius ({start.TopRightRadius}).");

        // Windowed capsule end (More '...' wide ellipsis on right end): wider than 1:1 icon & hugs right arc concentrically.
        var endWide = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            buttonWidth: 40, buttonHeight: 36, contentWidth: 22, contentHeight: 12,
            spacingBefore: 8, spacingAfter: 0, outerCapsuleRadius: 21, outerCapsulePadding: 3,
            TransportIndicatorRole.CapsuleEnd, isFullscreenLumen: false);
        Assert.IsTrue(endWide.Width > start.Width + 4.0,
            $"Wide ellipsis end indicator ({endWide.Width}) should elongate beyond square icon ({start.Width}).");
        Assert.IsTrue(endWide.TopRightRadius > endWide.TopLeftRadius,
            $"CapsuleEnd outer-right radius ({endWide.TopRightRadius}) must exceed inner-left radius ({endWide.TopLeftRadius}).");

        // Windowed compound icon (SkipBack10 26x22) elongates subtly without exceeding neighbor spacing.
        var skip = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            buttonWidth: 40, buttonHeight: 36, contentWidth: 26, contentHeight: 22,
            spacingBefore: 12, spacingAfter: 12, outerCapsuleRadius: 11, outerCapsulePadding: 1,
            TransportIndicatorRole.CapsuleMiddle, isFullscreenLumen: false);
        Assert.IsTrue(skip.Width > skip.Height,
            $"Compound SkipBack indicator should be wider ({skip.Width}) than tall ({skip.Height}).");
        Assert.IsTrue(skip.Width <= 48.0, "Adaptive indicator must not expand into neighboring buttons.");

        // Metadata card hugs full bounds concentrically.
        var meta = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            buttonWidth: 220, buttonHeight: 56, contentWidth: 200, contentHeight: 48,
            spacingBefore: 0, spacingAfter: 0, outerCapsuleRadius: 14, outerCapsulePadding: 1,
            TransportIndicatorRole.MetadataCard, isFullscreenLumen: false);
        Assert.AreEqual(220.0, meta.Width, 0.001);
        Assert.AreEqual(56.0, meta.Height, 0.001);
        Assert.AreEqual(13.0, meta.TopLeftRadius, 0.001);

        // Fullscreen Lumen strictly preserves circular/stadium-oval geometry.
        var fsBtn = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            buttonWidth: 36, buttonHeight: 36, contentWidth: 16, contentHeight: 16,
            spacingBefore: 0, spacingAfter: 8, outerCapsuleRadius: 999, outerCapsulePadding: 3,
            TransportIndicatorRole.CapsuleStart, isFullscreenLumen: true);
        double halfMin = Math.Min(fsBtn.Width, fsBtn.Height) * 0.5;
        Assert.AreEqual(halfMin, fsBtn.TopLeftRadius, 0.001);
        Assert.AreEqual(halfMin, fsBtn.TopRightRadius, 0.001);
        Assert.AreEqual(halfMin, fsBtn.BottomRightRadius, 0.001);
        Assert.AreEqual(halfMin, fsBtn.BottomLeftRadius, 0.001);
    }

    [TestMethod]
    public void TransportBar_LumenAudit_Invariants_ArePreserved()
    {
        var projectRoot = GetProjectRoot();
        string tbarXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        string tbarCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string audioCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs"));
        string scrubberCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.Scrubber.cs"));
        string backdropFactoryCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "SystemBackdropFactory.cs"));
        string lumenHlsl = File.ReadAllText(Path.Combine(projectRoot, "Shaders", "Lumen.hlsl"));

        // Adaptive hover indicator layers sit strictly ABOVE glass hosts and BELOW button panels.
        Assert.IsTrue(tbarXaml.IndexOf("MetadataCapsuleGlassHost", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("MetadataHoverIndicator", StringComparison.Ordinal) &&
                      tbarXaml.IndexOf("MetadataHoverIndicator", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("x:Name=\"TrackMetadataButton\"", StringComparison.Ordinal));
        Assert.IsTrue(tbarXaml.IndexOf("CenterClusterGlassHost", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("CenterHoverIndicatorCanvas", StringComparison.Ordinal) &&
                      tbarXaml.IndexOf("CenterHoverIndicatorCanvas", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("x:Name=\"CenterControlsPanel\"", StringComparison.Ordinal));
        Assert.IsTrue(tbarXaml.IndexOf("RightControlsCapsuleGlassHost", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("RightHoverIndicatorCanvas", StringComparison.Ordinal) &&
                      tbarXaml.IndexOf("RightHoverIndicatorCanvas", StringComparison.Ordinal) <
                      tbarXaml.IndexOf("x:Name=\"RightControlsPanel\"", StringComparison.Ordinal));

        // MiniAlbumArt background preserved on resize, disabled state respected, windowed Lumen ink guarded.
        Assert.IsTrue(tbarCs.Contains("ApplyMiniAlbumArtBackground(IsLumenIconChromeActive)"));
        Assert.IsTrue(tbarCs.Contains("IsLumenIconChromeActive"));
        Assert.IsTrue(tbarCs.Contains("isDisabled: disabled"));
        Assert.IsTrue(tbarCs.Contains("ComputeAdaptiveIndicatorLayout"));
        Assert.IsTrue(audioCs.Contains("isWindowedLumen ? ThemeHelper.GetLumenBorderThickness()"));
        Assert.IsTrue(scrubberCs.Contains("popupBorder.BorderThickness = ThemeHelper.GetLumenBorderThickness();"));
        Assert.IsTrue(backdropFactoryCs.Contains("LumenUiBackdropService.Instance.HasUiSnapshot"));
        Assert.IsTrue(lumenHlsl.Contains("isThinStrip") && lumenHlsl.Contains("stripSlabDip"),
            "Lumen.hlsl must refine bevel/dip on thin elongated strips to prevent vertical poster smear.");

        int playPauseIdx = tbarCs.IndexOf("private void UpdatePlayPauseLumenHost(bool shouldActivate)", StringComparison.Ordinal);
        int elseIdx = tbarCs.IndexOf("        else", playPauseIdx, StringComparison.Ordinal);
        Assert.IsTrue(playPauseIdx >= 0 && elseIdx > playPauseIdx);
        string activeBranch = tbarCs.Substring(playPauseIdx, elseIdx - playPauseIdx);
        Assert.IsFalse(activeBranch.Contains("SyncMicaTransportButtonStates"),
            "UpdatePlayPauseLumenHost(true) must not invoke SyncMicaTransportButtonStates and clobber Lumen button sizes or hidden hover borders.");
    }

    [TestMethod]
    public void MiniPlayerVideo_IsExcludedFromBackdropSelfRefraction()
    {
        // Docked mini-player thumbnail must never act as a glass lens backdrop.
        Assert.IsFalse(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ShouldTreatVideoRectAsBackdrop(
            isMiniPlayerDocked: true, isFullscreenPresentation: false, videoWidth: 85, videoHeight: 48, lensWidth: 220));
        // Transition safety: tiny foreground thumbnail smaller than its host capsule is also excluded.
        Assert.IsFalse(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ShouldTreatVideoRectAsBackdrop(
            isMiniPlayerDocked: false, isFullscreenPresentation: false, videoWidth: 85, videoHeight: 48, lensWidth: 220));
        // Large inline windowed video and fullscreen presentation remain valid backdrops.
        Assert.IsTrue(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ShouldTreatVideoRectAsBackdrop(
            isMiniPlayerDocked: false, isFullscreenPresentation: false, videoWidth: 1280, videoHeight: 720, lensWidth: 220));
        Assert.IsTrue(LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ShouldTreatVideoRectAsBackdrop(
            isMiniPlayerDocked: false, isFullscreenPresentation: true, videoWidth: 1920, videoHeight: 1080, lensWidth: 220));

        var projectRoot = GetProjectRoot();
        string lensCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenRefractionLens.cs"));
        string clusterCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string playbackHostCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.PlaybackHost.cs"));
        Assert.IsTrue(lensCs.Contains("ShouldTreatVideoRectAsBackdrop(") &&
                      lensCs.Contains("videoService.IsMiniPlayerDocked") &&
                      clusterCs.Contains("videoService.IsMiniPlayerDocked"));
        Assert.IsTrue(mainCs.Contains("LumenVideoFrameService.Instance.IsMiniPlayerDocked = true;") &&
                      mainCs.Contains("LumenVideoFrameService.Instance.IsMiniPlayerDocked = false;") &&
                      playbackHostCs.Contains("LumenVideoFrameService.Instance.IsMiniPlayerDocked = false;"));

        string presenterCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "FrameServerPresenterController.cs"));
        Assert.IsTrue(presenterCs.Contains("CanvasGeometry.CreateRoundedRectangle(") &&
                      presenterCs.Contains("ds.CreateLayer(1.0f, _miniClipGeometry)") &&
                      presenterCs.Contains("useRoundedMiniClip ? Colors.Transparent : Colors.Black") &&
                      presenterCs.Contains("MiniPlayerIsLightTheme"),
            "FrameServerPresenterController must GPU-clip docked mini-video SwapChain frames to concentric rounded corners with transparent background and thread-safe bezel tint.");
    }

    [TestMethod]
    public void LumenSmoothnessAndGpuPipeline_HelpersAndGuards_Verified()
    {
        // Half-res scroll capture while dragging/momentum, crisp 1.0x when settled.
        Assert.AreEqual(0.5, LumenGeometry.ComputeScrollCaptureScale(isInteractionActive: true, baseScale: 1.0), 0.001);
        Assert.AreEqual(1.0, LumenGeometry.ComputeScrollCaptureScale(isInteractionActive: false, baseScale: 1.0), 0.001);
        Assert.AreEqual(0.375, LumenGeometry.ComputeScrollCaptureScale(isInteractionActive: true, baseScale: 0.75), 0.001);

        // Pointer-move throttle requires BOTH elapsed >= 16ms AND distance >= 1.5 DIP (regression guard for && bug).
        Assert.IsFalse(LumenGeometry.ShouldAllowPointerMoveInvalidate(dx: 5.0f, dy: 0.0f, elapsedMs: 4));
        Assert.IsFalse(LumenGeometry.ShouldAllowPointerMoveInvalidate(dx: 1.0f, dy: 0.0f, elapsedMs: 32));
        Assert.IsTrue(LumenGeometry.ShouldAllowPointerMoveInvalidate(dx: 2.0f, dy: 0.0f, elapsedMs: 16));

        // Windowed Light-mode ink probe ignores duplicate RawVersion scroll-pan notifications and debounces active scroll.
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(currentRawVersion: 0, lastSampledRawVersion: -1, isInteractionActive: false, elapsedSinceLastSampleMs: 500));
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(currentRawVersion: 5, lastSampledRawVersion: 5, isInteractionActive: false, elapsedSinceLastSampleMs: 500));
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(currentRawVersion: 6, lastSampledRawVersion: 5, isInteractionActive: true, elapsedSinceLastSampleMs: 90));
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(currentRawVersion: 6, lastSampledRawVersion: 5, isInteractionActive: true, elapsedSinceLastSampleMs: 200));
        Assert.IsTrue(LumenGeometry.ShouldSampleTransportInk(currentRawVersion: 6, lastSampledRawVersion: 5, isInteractionActive: false, elapsedSinceLastSampleMs: 10));

        // Adaptive DXGI Desktop Duplication polling: 30 Hz steady, 16 ms during active drag, gentle idle backoff.
        Assert.AreEqual(33, LumenGeometry.ComputeLiveDesktopPollIntervalMs(0));
        Assert.AreEqual(16, LumenGeometry.ComputeLiveDesktopPollIntervalMs(0, isActiveDrag: true));
        Assert.AreEqual(33, LumenGeometry.ComputeLiveDesktopPollIntervalMs(3));
        Assert.AreEqual(66, LumenGeometry.ComputeLiveDesktopPollIntervalMs(6));
        Assert.AreEqual(100, LumenGeometry.ComputeLiveDesktopPollIntervalMs(12));

        // Thin scrubber strip gets tight Direct2D MaxSamplerOffset while normal cards/capsules keep full headroom.
        int stripOffset = LumenGeometry.ComputeMaxSamplerOffsetPx(1400f, 30f, 1.25f, 0f, 96);
        int cardOffset = LumenGeometry.ComputeMaxSamplerOffsetPx(360f, 220f, 1.25f, 0f, 96);
        Assert.IsTrue(stripOffset < 40, $"Expected tight thin-strip sampler offset, got {stripOffset}");
        Assert.IsTrue(cardOffset >= 60, $"Expected generous card sampler offset, got {cardOffset}");

        // Source guards ensuring regressions cannot quietly return.
        var projectRoot = GetProjectRoot();
        string uiSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenUiBackdropService.cs"));
        string desktopSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenDesktopBackdropService.cs"));
        string lensCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenRefractionLens.cs"));
        string tbarCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string springCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "SpringAnimationHelper.cs"));
        string hwCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "HardwareDetectionService.cs"));

        Assert.IsTrue(!uiSvc.Contains("_stripProbeTarget") && uiSvc.Contains("ClampLiveScrollDelta"));
        Assert.IsTrue(desktopSvc.Contains("ComputeLiveDesktopPollIntervalMs") && desktopSvc.Contains("useCropCopy"));
        Assert.IsTrue(lensCs.Contains("ShouldAllowPointerMoveInvalidate") && lensCs.Contains("ComputeMaxSamplerOffsetPx"));
        Assert.IsTrue(tbarCs.Contains("ApplyLumenLegibilityPass(darkInkOnBright: false") && tbarCs.Contains("s_indicatorDarkHoverFill") && tbarCs.Contains("AnimateGlideTranslation"));
        Assert.IsTrue(springCs.Contains("AnimateGlideTranslation") && springCs.Contains("SetIsTranslationEnabled"));
        Assert.IsTrue(hwCs.Contains("EnsurePackagedGpuPreferenceSynced"));
    }

    [TestMethod]
    public void LumiereRecordFixes_QueueDifferentiation_PreviewGate_And_StaleBleedGuards_Verified()
    {
        // TV Shows get episode picker; standalone movies (even if a TV show sits elsewhere in queue) stay hidden;
        // multi-video folders/playlists get Video Queue without season filtering.
        Assert.AreEqual(MediaQueueOverlayKind.TvShowEpisodes,
            LumenGeometry.ResolveMediaQueueOverlayKind(isCurrentVideo: true, isCurrentSeriesItem: true, hasMultipleVideosInQueue: false));
        Assert.AreEqual(MediaQueueOverlayKind.None,
            LumenGeometry.ResolveMediaQueueOverlayKind(isCurrentVideo: true, isCurrentSeriesItem: false, hasMultipleVideosInQueue: false));
        Assert.AreEqual(MediaQueueOverlayKind.VideoFolderQueue,
            LumenGeometry.ResolveMediaQueueOverlayKind(isCurrentVideo: true, isCurrentSeriesItem: false, hasMultipleVideosInQueue: true));
        Assert.AreEqual(MediaQueueOverlayKind.None,
            LumenGeometry.ResolveMediaQueueOverlayKind(isCurrentVideo: false, isCurrentSeriesItem: true, hasMultipleVideosInQueue: true));

        // Adaptive drawer width avoids 1440px empty horizontal bands for 1-2 items.
        Assert.AreEqual(560.0, LumenGeometry.ComputeQueueDrawerMaxWidth(1, 1600.0), 0.1);
        Assert.AreEqual(680.0, LumenGeometry.ComputeQueueDrawerMaxWidth(2, 1600.0), 0.1);
        Assert.AreEqual(900.0, LumenGeometry.ComputeQueueDrawerMaxWidth(3, 1600.0), 0.1);
        Assert.AreEqual(1180.0, LumenGeometry.ComputeQueueDrawerMaxWidth(8, 1600.0), 0.1);
        Assert.AreEqual(768.0, LumenGeometry.ComputeQueueDrawerMaxWidth(8, 800.0), 0.1);

        var projectRoot = GetProjectRoot();
        string frameSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenVideoFrameService.cs"));
        string navCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string chromeCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.WindowChrome.cs"));
        string previewPresenter = File.ReadAllText(Path.Combine(projectRoot, "Controls", "RoundedVideoPreviewPresenter.cs"));
        string hoverCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        string queueXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TvEpisodeQueueOverlay.xaml"));
        string queueCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));
        string tbarXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        string tbarAudio = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs"));

        Assert.IsTrue(frameSvc.Contains("if (hitPool)") && frameSvc.Contains("_perfSurfaceAllocCount++"),
            "LumenVideoFrameService must check _recyclePool before logging allocations.");
        Assert.IsTrue(navCs.Contains("ClearSnapshot()"),
            "MainWindow.Navigation must clear stale UI snapshots on page navigation.");
        Assert.IsTrue(previewPresenter.Contains("HasRenderedFirstFrame") &&
                      previewPresenter.Contains("FirstFrameRendered") &&
                      hoverCs.Contains("HasRenderedFirstFrame"),
            "Hover preview must wait for a real decoded SwapChain frame before fading over the poster.");
        Assert.IsTrue(mainCs.Contains("foreach (var navItem in EnumerateAllNavigationViewItems())") &&
                      mainCs.Contains("navItem.Foreground = targetFg;"),
            "All nav items including custom-templated StreamingNavItem and NavLumexItem must share unified manual-theme Foreground.");
        Assert.IsTrue(chromeCs.Contains("TitleBarHeightOption.Collapsed"),
            "Fullscreen chrome must collapse AppWindow TitleBar height so caption buttons hide cleanly.");
        Assert.IsTrue(queueXaml.Contains("HorizontalAlignment=\"Center\"") &&
                      !queueXaml.Contains("RequestedTheme=\"Dark\"") &&
                      queueCs.Contains("ClassifyMediaQueueOverlay") &&
                      queueCs.Contains("ComputeQueueDrawerMaxWidth"),
            "Queue overlay must be centered, theme-aware, content-fitted, and differentiate TV shows from video queues.");
        Assert.IsFalse(tbarXaml.Contains("Pure Win2D Lumen") || tbarAudio.Contains("Pure Win2D Lumen"),
            "TransportBar Lumen popup must not contain outdated Win2D/specular sheen copy.");
        Assert.IsTrue(tbarXaml.Contains("Lumen background") && tbarAudio.Contains("LumenBackgroundMode.LiveDesktop"));
    }

    [TestMethod]
    public void TransportBar_ExitFullscreen_PreservesStopAndReplayButtonsInWideWindow()
    {
        var projectRoot = GetProjectRoot();
        string tbCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string playbackHostCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.PlaybackHost.cs"));

        Assert.IsTrue(tbCs.Contains("internal static bool ShouldHideWindowedOnlyButtons(") &&
                      tbCs.Contains("presentationMode == PresentationMode.TransitioningToWindowed") &&
                      tbCs.Contains("internal void RefreshResponsiveLayout()"),
            "TransportBar must guard Wide Stop/Replay visibility against stale FullScreen Presenter.Kind during TransitioningToWindowed and expose RefreshResponsiveLayout().");

        Assert.IsTrue(tbCs.Contains("bool hideWindowedOnlyButtons = ShouldHideWindowedOnlyButtons(") &&
                      tbCs.Contains("StopButton.Visibility = hideWindowedOnlyButtons ? Visibility.Collapsed : Visibility.Visible;") &&
                      tbCs.Contains("ReplayButton.Visibility = hideWindowedOnlyButtons ? Visibility.Collapsed : Visibility.Visible;"),
            "Wide responsive layout must use ShouldHideWindowedOnlyButtons instead of raw IsActiveFullscreenVideo.");

        Assert.IsTrue(playbackHostCs.Contains("TransportControls.RefreshResponsiveLayout();"),
            "MoveTransportControlsToNormalLayout must reconcile responsive layout when docking back into windowed row.");

        Assert.IsTrue(mainCs.Contains("CompletePresentationTransition(PresentationMode.Windowed, false);\r\n            TransportControls?.RefreshResponsiveLayout();") ||
                      mainCs.Contains("CompletePresentationTransition(PresentationMode.Windowed, false);\n            TransportControls?.RefreshResponsiveLayout();"),
            "ExitFullscreenAnimatedAsync must refresh responsive layout after transitioning back to PresentationMode.Windowed.");
    }

    [TestMethod]
    public void LumenScrollSmoothness_AdaptiveScale_ClampDelta_AndVSyncSync_Verified()
    {
        // 1. Adaptive rolling capture scale keeps crisp detail on capable GPUs and degrades gracefully.
        Assert.AreEqual(1.0, LumenGeometry.ComputeAdaptiveScrollCaptureScale(false, 1.0, 45.0), 0.001);
        Assert.AreEqual(1.0, LumenGeometry.ComputeAdaptiveScrollCaptureScale(true, 1.0, 12.0), 0.001);
        Assert.AreEqual(1.0, LumenGeometry.ComputeAdaptiveScrollCaptureScale(true, 1.0, 14.0), 0.001);
        Assert.AreEqual(0.75, LumenGeometry.ComputeAdaptiveScrollCaptureScale(true, 1.0, 20.0), 0.001);
        Assert.AreEqual(0.50, LumenGeometry.ComputeAdaptiveScrollCaptureScale(true, 1.0, 32.0), 0.001);
        Assert.AreEqual(0.50, LumenGeometry.ComputeAdaptiveScrollCaptureScale(true, 1.0, 0.0), 0.001);

        // 2. Clamped live scroll delta prevents blanking cliffs and non-finite shifts.
        Assert.AreEqual(180.0, LumenGeometry.ClampLiveScrollDelta(450.0, 180.0), 0.001);
        Assert.AreEqual(-180.0, LumenGeometry.ClampLiveScrollDelta(-450.0, 180.0), 0.001);
        Assert.AreEqual(42.5, LumenGeometry.ClampLiveScrollDelta(42.5, 180.0), 0.001);
        Assert.AreEqual(0.0, LumenGeometry.ClampLiveScrollDelta(double.NaN, 180.0), 0.001);

        // 3. Light-mode synchronous ink readback is deferred during active scrolling.
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(5, 4, isInteractionActive: true, elapsedSinceLastSampleMs: 500));
        Assert.IsTrue(LumenGeometry.ShouldSampleTransportInk(5, 4, isInteractionActive: false, elapsedSinceLastSampleMs: 0));
        Assert.IsFalse(LumenGeometry.ShouldSampleTransportInk(5, 5, isInteractionActive: false, elapsedSinceLastSampleMs: 500));

        // 4. Structural invariants across capture service, scroll hooks, and lens guards.
        var projectRoot = GetProjectRoot();
        string backdropCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenUiBackdropService.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string mgrCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "WindowBackdropManager.cs"));
        string lensCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenRefractionLens.cs"));
        string clusterCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs"));

        Assert.IsFalse(backdropCs.Contains("> 320.0") && backdropCs.Contains("return (null, default);"),
            "LumenUiBackdropService must clamp stale scroll shift instead of returning null past 320 DIP.");
        Assert.IsTrue(backdropCs.Contains("CompositionTarget.Rendering += OnCompositionRendering;") &&
                      backdropCs.Contains("CompositionTarget.Rendering -= OnCompositionRendering;"),
            "LumenUiBackdropService must symmetrically attach and detach CompositionTarget.Rendering.");
        int renderIdx = backdropCs.IndexOf("await _rtb.RenderAsync(", StringComparison.Ordinal);
        int postSampleIdx = backdropCs.IndexOf("capturedSv != null && capturedSv.IsLoaded", StringComparison.Ordinal);
        Assert.IsTrue(renderIdx >= 0 && postSampleIdx > renderIdx,
            "LumenUiBackdropService must sample ScrollViewer offset after RenderAsync completes.");
        Assert.IsTrue(backdropCs.Contains("ComputeScrollCaptureScale") &&
                      backdropCs.Contains("ClampLiveScrollDelta") &&
                      backdropCs.Contains("renderMs=") &&
                      backdropCs.Contains("uploadMs="),
            "LumenUiBackdropService must use 0.50x scroll scale, clamped delta, and split perf telemetry.");
        Assert.IsTrue(mainCs.Contains("FindScrollableAncestor(e.OriginalSource as DependencyObject)"),
            "MainWindow wheel handler must resolve the active scrollable ScrollViewer.");
        Assert.IsTrue(mgrCs.Contains("sv.HorizontalScrollMode != disabledScroll"),
            "WindowBackdropManager must track both vertical and horizontal scrollable ScrollViewers.");
        Assert.IsTrue(lensCs.Contains("IsEffectivelyHiddenInTree(this)") &&
                      clusterCs.Contains("IsEffectivelyHiddenInTree(this)"),
            "Both LumenRefractionLens and LumenContainerCanvas must skip hidden UI snapshot redraws.");
    }

    [TestMethod]
    public void FullscreenVideoPolish_TransitionFreeze_ExitStall_AndDedup_Verified()
    {
        var projectRoot = GetProjectRoot();
        string videoSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenVideoFrameService.cs"));
        string uiSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenUiBackdropService.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string navCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.Navigation.cs"));
        string lensCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenRefractionLens.cs"));
        string clusterCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenContainerCanvas.cs"));
        string hdrCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "HdrPipelineService.cs"));
        string presenterCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "FrameServerPresenterController.cs"));

        Assert.IsTrue(videoSvc.Contains("public void BeginFullscreenTransition()") &&
                      videoSvc.Contains("public void CompleteFullscreenTransition(bool isFullscreen)") &&
                      videoSvc.Contains("MaxRecyclePoolSurfaces = 2") &&
                      videoSvc.Contains("_recyclePool.Count < MaxRecyclePoolSurfaces"),
            "LumenVideoFrameService must freeze capture dimensions during fullscreen transitions and cap warm pool surfaces to <= 2.");
        Assert.IsTrue(uiSvc.Contains("public void BeginFullscreenTransition()") &&
                      uiSvc.Contains("public void SetSuppressUiCapture(bool suppress)") &&
                      uiSvc.Contains("TriggerCaptureOnDispatcher(\"vsyncRender\")") &&
                      uiSvc.Contains("MinScrollCaptureIntervalMs = 33"),
            "LumenUiBackdropService must suppress exit/VideoPage captures, tag reasons, and pace scroll captures.");
        Assert.IsTrue(mainCs.Contains("LumenVideoFrameService.Instance.BeginFullscreenTransition();") &&
                      mainCs.Contains("LumenUiBackdropService.Instance.BeginFullscreenTransition();") &&
                      mainCs.Contains("LumenVideoFrameService.Instance.CompleteFullscreenTransition(isFullscreen: true);") &&
                      mainCs.Contains("LumenVideoFrameService.Instance.CompleteFullscreenTransition(isFullscreen: false);") &&
                      navCs.Contains("SetSuppressUiCapture(false)"),
            "MainWindow must pair transition hooks symmetrically and clear VideoPage suppression on navigation.");
        Assert.IsTrue(lensCs.Contains("_lastInvalidatedVideoFrameVersion") &&
                      lensCs.Contains("unique=") &&
                      clusterCs.Contains("_lastInvalidatedVideoFrameVersion"),
            "LumenRefractionLens and LumenContainerCanvas must deduplicate unchanged video FrameVersion invalidations.");
        Assert.IsTrue(hdrCs.Contains("mfOp={toneMapOperatorIndex}") &&
                      presenterCs.Contains("shaderOp={shaderParams.ToneOperator:F0}"),
            "HDR tone-mapping logs must distinguish mfOp and shaderOp clearly.");
    }

    [TestMethod]
    public void FullscreenUiAndSmartQueue_FixesAndInvariants_Verified()
    {
        // 1. Standalone films must not default to Season 1 / Episode 1.
        var movie = new MediaItem { Title = "The Odyssey", Kind = MediaKind.Video };
        Assert.AreEqual(0, movie.SeasonNumber);
        Assert.AreEqual(0, movie.EpisodeNumber);

        // 2. Smart classifier distinguishes standalone film, TV show, duology/trilogy/collection, and folder/explicit queue.
        Assert.AreEqual(MediaQueueOverlayKind.None, LumenGeometry.ClassifyMediaQueueOverlay(true, false, false, false));
        Assert.AreEqual(MediaQueueOverlayKind.TvShowEpisodes, LumenGeometry.ClassifyMediaQueueOverlay(true, true, false, false));
        Assert.AreEqual(MediaQueueOverlayKind.FilmCollection, LumenGeometry.ClassifyMediaQueueOverlay(true, false, true, false));
        Assert.AreEqual(MediaQueueOverlayKind.VideoFolderQueue, LumenGeometry.ClassifyMediaQueueOverlay(true, false, false, true));
        Assert.AreEqual(MediaQueueOverlayKind.None, LumenGeometry.ClassifyMediaQueueOverlay(false, true, true, true));

        Assert.AreEqual("EPISODES", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.TvShowEpisodes, 8));
        Assert.AreEqual("DUOLOGY", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.FilmCollection, 2));
        Assert.AreEqual("TRILOGY", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.FilmCollection, 3));
        Assert.AreEqual("COLLECTION", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.FilmCollection, 5));
        Assert.AreEqual("FOLDER QUEUE", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.VideoFolderQueue, 4, areFromSameFolder: true));
        Assert.AreEqual("QUEUE", LumenGeometry.ResolveQueueKindBadge(MediaQueueOverlayKind.VideoFolderQueue, 4, areFromSameFolder: false));

        // 3. Fullscreen Lumen hover indicators stay strictly circular and inset >= 2.5px inside glass rims.
        var skipBackLayout = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            36.0, 36.0, 26.0, 22.0, 12.0, 12.0, 999.0, 1.0, TransportIndicatorRole.CapsuleMiddle, isFullscreenLumen: true);
        Assert.AreEqual(31.0, skipBackLayout.Width, 0.01);
        Assert.AreEqual(31.0, skipBackLayout.Height, 0.01);
        Assert.AreEqual(15.5, skipBackLayout.TopLeftRadius, 0.01);

        var heroLayout = LumenGeometry.ComputeAdaptiveIndicatorLayout(
            48.0, 48.0, 16.0, 16.0, 12.0, 12.0, 999.0, 1.0, TransportIndicatorRole.Hero, isFullscreenLumen: true);
        Assert.AreEqual(42.0, heroLayout.Width, 0.01);
        Assert.AreEqual(42.0, heroLayout.Height, 0.01);
        Assert.AreEqual(21.0, heroLayout.TopLeftRadius, 0.01);

        var projectRoot = GetProjectRoot();
        string playbackCs = File.ReadAllText(Path.Combine(projectRoot, "Services", "PlaybackSession.cs"));
        string legibilityCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenLegibilityHelper.cs"));
        string tbarXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        string tbarAudio = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs"));
        string tbarFlyout = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioFlyoutMenu.cs"));
        string comboCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ComboBoxHelper.cs"));
        string themeCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"));
        string watchmodeCs = File.ReadAllText(Path.Combine(projectRoot, "Models", "Streaming", "WatchmodeModels.cs"));
        string queueCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));
        string videoVmCs = File.ReadAllText(Path.Combine(projectRoot, "ViewModels", "VideoViewModel.cs"));

        Assert.IsTrue(playbackCs.Contains("_requestedPlaybackPlaying") && playbackCs.Contains("[Playback.Toggle]"),
            "PlaybackSession must reflect explicit Play/Pause immediately and log toggle actions.");
        Assert.IsTrue(legibilityCs.Contains("entry.GlyphText.Margin = icon.Margin") &&
                      legibilityCs.Contains("allowIconHalo: false") &&
                      legibilityCs.Contains("container.Offset = Vector3.Zero;"),
            "LumenLegibilityHelper must mirror icon margin, prevent popup icon duplication, and eliminate Visual.Offset drift.");
        Assert.IsFalse(tbarXaml.Contains("RadioMenuFlyoutItem") ||
                       tbarAudio.Contains("RadioMenuFlyoutItem") ||
                       tbarFlyout.Contains("RadioMenuFlyoutItem"),
            "Player menus must use ToggleMenuFlyoutItem checkmarks instead of RadioMenuFlyoutItem dots.");
        Assert.IsTrue(comboCs.Contains("StyleComboBoxPopupItems") && comboCs.Contains("concentricPill"),
            "ComboBoxHelper must apply concentric pill clipping and hide crowding Pill bars in fullscreen Lumen.");
        Assert.IsTrue(themeCs.Contains("ApplyMenuItemIconAndCornerTheme") &&
                      themeCs.Contains("new CornerRadius(13.0)") &&
                      themeCs.Contains("icon.ClearValue(IconElement.ForegroundProperty)"),
            "ThemeHelper must unify concentric 13px menu rows and set white icons in Lumen while clearing local value for other themes.");
        Assert.IsTrue(watchmodeCs.Contains("belongs_to_collection") &&
                      !queueCs.Contains("currentTrack.SeasonNumber > 0") &&
                      !videoVmCs.Contains("current.SeasonNumber > 0"),
            "TMDB collection metadata must be parsed and queue/video classifiers must never rely on bare SeasonNumber > 0.");
    }

    [TestMethod]
    public void LumenBackgroundCombinations_AllEightModesWiredAndPersisted_Verified()
    {
        Assert.AreEqual(0, (int)LumenBackgroundMode.Acrylic);
        Assert.AreEqual(1, (int)LumenBackgroundMode.Desktop);
        Assert.AreEqual(2, (int)LumenBackgroundMode.LiveDesktop);
        Assert.AreEqual(3, (int)LumenBackgroundMode.Mica);
        Assert.AreEqual(4, (int)LumenBackgroundMode.MicaAlt);
        Assert.AreEqual(5, (int)LumenBackgroundMode.Fluent);
        Assert.AreEqual(6, (int)LumenBackgroundMode.Solid);
        Assert.AreEqual(7, (int)LumenBackgroundMode.CinematicAdaptive);

        var projectRoot = GetProjectRoot();
        string desktopSvc = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenDesktopBackdropService.cs"));
        string backdropMgr = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "WindowBackdropManager.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string playbackHostCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.PlaybackHost.cs"));
        string appearanceVm = File.ReadAllText(Path.Combine(projectRoot, "ViewModels", "Settings", "AppearanceSettingsViewModel.cs"));
        string settingsXaml = File.ReadAllText(Path.Combine(projectRoot, "Pages", "SettingsPage.xaml"));
        string tbarXaml = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml"));
        string tbarAudio = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs"));

        Assert.IsTrue(desktopSvc.Contains("public static bool IsDesktopCaptureMode(LumenBackgroundMode mode)") &&
                      desktopSvc.Contains("IsDesktopCaptureMode(mode)") &&
                      !desktopSvc.Contains("mode != LumenBackgroundMode.Acrylic"),
            "LumenDesktopBackdropService must activate only for Desktop and LiveDesktop.");
        Assert.IsTrue(backdropMgr.Contains("LumenBackgroundMode.Mica => new MicaBackdrop { Kind = MicaKind.Base }") &&
                      backdropMgr.Contains("LumenBackgroundMode.MicaAlt => new MicaBackdrop { Kind = MicaKind.BaseAlt }") &&
                      backdropMgr.Contains("LumenBackgroundMode.Fluent => new MicaBackdrop { Kind = MicaKind.BaseAlt }") &&
                      backdropMgr.Contains("LumenBackgroundMode.CinematicAdaptive => new MicaBackdrop { Kind = MicaKind.Base }") &&
                      backdropMgr.Contains("LumenBackgroundMode.Solid => null") &&
                      backdropMgr.Contains("ThemeChromePolicy.IsSolidWindowBackdrop("),
            "WindowBackdropManager must map all 8 LumenBackgroundMode values and apply DWMSBT_NONE for Lumen + Solid via ThemeChromePolicy.");
        Assert.IsTrue(mainCs.Contains("IsCinematicAdaptiveActive()") &&
                      mainCs.Contains("LumenDesktopBackdropService.IsDesktopCaptureMode(mode)") &&
                      mainCs.Contains("bool isLumenFluent = activeBackdrop == AppThemeBackdrop.Lumen") &&
                      mainCs.Contains("Helpers.ThemeChromePolicy.IsSolidWindowBackdrop(backdropType") &&
                      playbackHostCs.Contains("if (IsCinematicAdaptiveActive())"),
            "MainWindow must wire Solid, Fluent, and CinematicAdaptive Lumen combinations cleanly.");
        Assert.IsTrue(appearanceVm.Contains("value >= 0 && value <= 7") &&
                      appearanceVm.Contains("IsDesktopCaptureMode(SelectedLumenBackgroundMode)"),
            "AppearanceSettingsViewModel must accept indices 0..7 and gate Softness strictly to desktop capture modes.");
        Assert.IsTrue(settingsXaml.Contains("<ComboBoxItem Content=\"Mica\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Mica Alt\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Fluent\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Solid\"/>") &&
                      settingsXaml.Contains("<ComboBoxItem Content=\"Cinematic Adaptive\"/>"),
            "SettingsPage must list all 8 Lumen background combinations in exact enum order.");
        Assert.IsTrue(tbarXaml.Contains("x:Name=\"TuneMicaButton\"") &&
                      tbarXaml.Contains("x:Name=\"TuneMicaAltButton\"") &&
                      tbarXaml.Contains("x:Name=\"TuneFluentButton\"") &&
                      tbarXaml.Contains("x:Name=\"TuneSolidButton\"") &&
                      tbarXaml.Contains("x:Name=\"TuneCinemaButton\"") &&
                      tbarAudio.Contains("\"CinematicAdaptive\" => LumenBackgroundMode.CinematicAdaptive"),
            "TransportBar LumenTuneFlyout must expose 1-click toggle pills for all 8 modes.");
        Assert.IsTrue(appearanceVm.Contains("_shellChrome.InvalidateLumenBackgroundSoftness();") &&
                      mainCs.Contains("OnLumenSoftnessRenderingTick") &&
                      mainCs.Contains("UnhookLumenSoftnessAnimation();"),
            "LumenBackgroundSoftness must animate smoothly on CanvasControl without invoking full ApplyBackdrop re-themes.");
    }

    [TestMethod]
    public void LumenGlobalThemeColoredText_AllModesAndCleanRestore_Verified()
    {
        var projectRoot = GetProjectRoot();
        string legibilityCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenLegibilityHelper.cs"));
        string stylerCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenAppTextStyler.cs"));
        string backdropMgr = File.ReadAllText(Path.Combine(projectRoot, "Services", "Theme", "WindowBackdropManager.cs"));
        string themeCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"));
        string tbarCs = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.xaml.cs"));
        string sceneHost = File.ReadAllText(Path.Combine(projectRoot, "Controls", "LumenPageSceneHost.cs"));
        string sceneComp = File.ReadAllText(Path.Combine(projectRoot, "Services", "Display", "LumenUiSceneCompositor.cs"));
        string mainCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.xaml.cs"));
        string navCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.Navigation.cs"));

        Assert.IsTrue(legibilityCs.Contains("ActiveEdgeStyle { get; set; } = LumenEdgeStyle.TightDualHalo;"),
            "LumenLegibilityHelper must default to soft TightDualHalo instead of harsh 4-way black double-vision outlines.");
        Assert.IsFalse(stylerCs.Contains("ApplyInlineTextMicroHalo") ||
                       stylerCs.Contains("EnsureStringButtonTemplate") ||
                       stylerCs.Contains("ApplyIconForeground"),
            "LumenAppTextStyler must keep native theme-colored text and icons without forcing white/black-edge overlays or ContentTemplate swaps.");
        Assert.IsTrue(stylerCs.Contains("public static void ApplyOrRestore") &&
                      stylerCs.Contains("public static void RestoreAll()") &&
                      stylerCs.Contains("ThemeChromePolicy.IsSolidAccentButton(node)"),
            "LumenAppTextStyler must keep translucent glass control chrome and clean restore.");
        Assert.IsFalse(backdropMgr.Contains("SetScopedBrush(\"TextFillColorPrimaryBrush\", pureWhite, themeKey)") ||
                       backdropMgr.Contains("controlFg = new SolidColorBrush(Colors.White);"),
            "WindowBackdropManager must not override Lumen text brushes to pure white in Light theme.");
        Assert.IsTrue(backdropMgr.Contains("Color primaryText = flag ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White;") &&
                      backdropMgr.Contains("controlFg = new SolidColorBrush(isLight ? Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0) : Colors.White);"),
            "WindowBackdropManager must supply theme-colored primary and control text brushes in Lumen (Light dark ink, Dark white ink).");
        Assert.IsTrue(themeCs.Contains("if (isFullscreen)\r\n") || themeCs.Contains("if (isFullscreen)\n"),
            "ThemeHelper must only force white menu icons in fullscreen video mode.");
        Assert.IsTrue(themeCs.Contains("icon.ClearValue(IconElement.ForegroundProperty)") &&
                      themeCs.Contains("bool enablePresenterLegibility = !Services.Display.LumenVideoFrameService.IsHighContrastActive &&\r\n                    IsFullscreenLumenActive;") ||
                      themeCs.Contains("bool enablePresenterLegibility = !Services.Display.LumenVideoFrameService.IsHighContrastActive &&\n                    IsFullscreenLumenActive;"),
            "Windowed Lumen flyouts must use native theme-colored text without forced white presenter halos.");
        Assert.IsTrue(tbarCs.Contains("bool isFullscreenLumen = enable &&") &&
                      tbarCs.Contains("ApplyLumenLegibilityPass(darkInkOnBright: false, isFullscreen: true);"),
            "TransportBar must only apply white micro-halo legibility during fullscreen Lumen video.");
        string stylesXaml = File.ReadAllText(Path.Combine(projectRoot, "Styles", "MediaPlayerStyles.xaml"));
        string tbarAudio = File.ReadAllText(Path.Combine(projectRoot, "Controls", "TransportBar.AudioRouting.cs"));
        Assert.IsTrue(stylesXaml.Contains("BorderThickness=\"1\" />\r\n                        <ContentPresenter x:Name=\"ContentPresenter\"") ||
                      stylesXaml.Contains("BorderThickness=\"1\" />\n                        <ContentPresenter x:Name=\"ContentPresenter\""),
            "TransportIconButtonStyle must keep ContentPresenter as a sibling of ButtonContentBackground so hiding chrome opacity in Lumen never hides icon glyphs.");
        Assert.IsTrue(tbarAudio.Contains("if (_fsGlassLegibilityActive)\r\n                {\r\n                    LumenLegibilityHelper.ApplyIconMicroHalo(VolumeButton") ||
                      tbarAudio.Contains("if (_fsGlassLegibilityActive)\n                {\n                    LumenLegibilityHelper.ApplyIconMicroHalo(VolumeButton"),
            "VolumeIcon must not create a companion halo glyph outside fullscreen Lumen video.");
        Assert.IsTrue(tbarCs.Contains("return !IsActiveFullscreenVideo && ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Light;"),
            "Windowed Lumen transport icons must match the active Light/Dark theme ink color.");
        Assert.IsFalse(sceneHost.Contains("useWhiteLumenText") ||
                       sceneComp.Contains("Color.FromArgb(235, 0, 0, 0)"),
            "Win2D scroll mirror must render exact native theme-colored text without black edge casing.");
        Assert.IsTrue(mainCs.Contains("LumenAppTextStyler.ApplyOrRestore(RootGrid, enable: true, isFullscreenSurface: false)") &&
                      mainCs.Contains("LumenAppTextStyler.RestoreAll()") &&
                      navCs.Contains("LumenAppTextStyler.ApplyOrRestore(loadedPage, enable: true)"),
            "MainWindow and navigation must keep translucent Lumen control chrome synchronized and cleanly restored on exit.");
    }

    [TestMethod]
    public void LumenContentPresenterOutlines_AndTranslucentControlChrome_Verified()
    {
        var projectRoot = GetProjectRoot();
        string legibilityCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenLegibilityHelper.cs"));
        string stylerCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "LumenAppTextStyler.cs"));
        string comboCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ComboBoxHelper.cs"));
        string flyoutCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "FlyoutHelper.cs"));
        string themeCs = File.ReadAllText(Path.Combine(projectRoot, "Helpers", "ThemeHelper.cs"));
        string navCs = File.ReadAllText(Path.Combine(projectRoot, "MainWindow.Navigation.cs"));

        Assert.IsTrue(legibilityCs.Contains("VisualTreeHelper.GetParent(textBlock) is ContentPresenter cp") &&
                      legibilityCs.Contains("entry.UsesCrossContainerOffset = true;") &&
                      legibilityCs.Contains("TryGetRelativeOffset(textBlock, shadowHost"),
            "LumenLegibilityHelper must keep ContentPresenter shadow-host alignment support for fullscreen video overlays.");
        Assert.IsFalse(legibilityCs.Contains("if (createdHost && entry.WrapperGrid == null)"),
            "ApplyInlineTextMicroHalo must not overwrite matching Grid ShadowHost alignment.");
        Assert.IsFalse(legibilityCs.Contains("VerticalAlignment = textBlock.VerticalAlignment,\n                Margin = textBlock.Margin,") ||
                       legibilityCs.Contains("VerticalAlignment = textBlock.VerticalAlignment,\r\n                Margin = textBlock.Margin,"),
            "EnsureTextShadowHost Grid branch must never copy VerticalAlignment onto an empty 0x0 Border.");
        Assert.IsTrue(legibilityCs.Contains("compositor.CreateExpressionAnimation(\"target.Offset - host.Offset\")") &&
                      !legibilityCs.Contains("bool sameBox ="),
            "BuildCrispHaloVisual must always align shadow containers via target.Offset - host.Offset or TransformToVisual.");

        Assert.IsTrue(stylerCs.Contains("public static void ApplyLumenControlChrome") &&
                      stylerCs.Contains("InjectPresenterControlBrushes") &&
                      stylerCs.Contains("ComboBoxDropDownGlyphForeground") &&
                      stylerCs.Contains("ToggleButtonBackground") &&
                      stylerCs.Contains("RestoreControlChrome(ctrl)"),
            "LumenAppTextStyler must style ComboBox/Button/ToggleButton chrome cleanly in Lumen with theme-colored text and restore originals on exit.");
        Assert.IsTrue(comboCs.Contains("LumenAppTextStyler.ApplyLumenControlChrome(comboBox, isLumenCombo, isFullscreenCombo);") &&
                      flyoutCs.Contains("LumenAppTextStyler.ApplyOrRestore(presenter, enable: enableLumen, isFullscreenSurface: false);") &&
                      themeCs.Contains("LumenAppTextStyler.ApplyOrRestore(presenter, enable: windowedLumen, isFullscreenSurface: false);") &&
                      themeCs.Contains("LumenAppTextStyler.ApplyOrRestore(presenter, enable: false);") &&
                      navCs.Contains("HookPageLoadedLumenRefresh(page);"),
            "ComboBoxHelper, FlyoutHelper, ThemeHelper, and MainWindow.Navigation must apply and restore translucent Lumen chrome across loaded pages, tabs, and popups.");
    }
}
