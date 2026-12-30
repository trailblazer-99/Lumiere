using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.Helpers;
using Moq;

namespace LumiereMediaPlayer.Tests.ViewModels;

[TestClass]
public class SettingsViewModelTests
{
    [TestMethod]
    public void SettingsViewModel_InitializesPropertiesFromSettings()
    {
        var mockSettings = new Mock<ISettingsService>();
        var appSettings = new AppSettings
        {
            Theme = AppThemeOption.Dark,
            DefaultVolume = 75,
            AutoplayOnLaunch = true,
            DefaultAspectRatio = AspectRatioOption.Ratio16x9
        };
        mockSettings.Setup(s => s.Current).Returns(appSettings);

        var mockDisplay = new Mock<IDisplayManager>();
        mockDisplay.Setup(d => d.DisplayProfileSummary).Returns("HDR10 Enabled (1000 nits)");

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.AreEqual(AppThemeOption.Dark, vm.SelectedTheme);
        Assert.AreEqual(75, vm.DefaultVolume);
        Assert.IsTrue(vm.AutoplayOnLaunch);
        Assert.AreEqual(AspectRatioOption.Ratio16x9, vm.DefaultAspectRatio);
        Assert.AreEqual("HDR10 Enabled (1000 nits)", vm.ActiveDisplayProfileSummary);
    }

    [TestMethod]
    public void SettingsViewModel_ThemeChange_UpdatesProperty()
    {
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new AppSettings());
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        vm.SelectedTheme = AppThemeOption.Light;
        Assert.AreEqual(AppThemeOption.Light, vm.SelectedTheme);
    }

    [TestMethod]
    public void SettingsViewModel_EnableHoverVideoPreview_InitializesAndToggles()
    {
        var appSettings = new AppSettings { EnableHoverVideoPreview = true };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.IsTrue(vm.EnableHoverVideoPreview);
        vm.EnableHoverVideoPreview = false;
        Assert.IsFalse(vm.EnableHoverVideoPreview);
        Assert.IsFalse(appSettings.EnableHoverVideoPreview);
    }

    [TestMethod]
    public void SettingsViewModel_BackdropSolid_UpdatesPropertyAndIndex()
    {
        var appSettings = new AppSettings { BackdropType = AppThemeBackdrop.Mica };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.AreEqual(AppThemeBackdrop.Mica, vm.SelectedBackdrop);
        Assert.AreEqual((int)AppThemeBackdrop.Mica, vm.SelectedBackdropIndex);

        vm.SelectedBackdrop = AppThemeBackdrop.Solid;
        Assert.AreEqual(AppThemeBackdrop.Solid, vm.SelectedBackdrop);
        Assert.AreEqual((int)AppThemeBackdrop.Solid, vm.SelectedBackdropIndex);
        Assert.AreEqual(AppThemeBackdrop.Solid, appSettings.BackdropType);

        vm.SelectedBackdropIndex = (int)AppThemeBackdrop.Acrylic;
        Assert.AreEqual(AppThemeBackdrop.Acrylic, vm.SelectedBackdrop);
        Assert.AreEqual(AppThemeBackdrop.Acrylic, appSettings.BackdropType);
    }

    [TestMethod]
    public void SettingsViewModel_CompositeBackdropThemes_ToggleStudioVisibilityAndSyncProperties()
    {
        var appSettings = new AppSettings
        {
            BackdropType = AppThemeBackdrop.Mica,
            AlwaysShowTransportBar = true
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        // Initially Mica (0): studio is not selected
        Assert.IsFalse(vm.IsBackdropStudioSelected);

        // Index 4: Fluent
        vm.SelectedBackdropIndex = 4;
        Assert.AreEqual(AppThemeBackdrop.Fluent, vm.SelectedBackdrop);
        Assert.AreEqual(AppThemeBackdrop.Fluent, appSettings.BackdropType);
        Assert.IsFalse(vm.IsBackdropStudioSelected);

        // Index 5: Cinematic Adaptive
        vm.SelectedBackdropIndex = 5;
        Assert.AreEqual(AppThemeBackdrop.CinematicAdaptive, vm.SelectedBackdrop);
        Assert.AreEqual(AppThemeBackdrop.CinematicAdaptive, appSettings.BackdropType);
        Assert.IsFalse(vm.IsBackdropStudioSelected);

        // Index 6: Backdrop Studio
        vm.SelectedBackdropIndex = 6;
        Assert.AreEqual(AppThemeBackdrop.BackdropStudio, vm.SelectedBackdrop);
        Assert.AreEqual(AppThemeBackdrop.BackdropStudio, appSettings.BackdropType);
        Assert.IsTrue(vm.IsBackdropStudioSelected);
        Assert.IsFalse(vm.IsLumenParametersVisible);

        // Index 7: Lumen
        vm.SelectedBackdropIndex = 7;
        Assert.AreEqual(AppThemeBackdrop.Lumen, vm.SelectedBackdrop);
        Assert.AreEqual(AppThemeBackdrop.Lumen, appSettings.BackdropType);
        Assert.IsFalse(vm.IsBackdropStudioSelected);
        Assert.IsTrue(vm.IsLumenParametersVisible);

        // Studio Window Base
        vm.SelectedStudioWindowBaseIndex = (int)AppThemeBackdrop.Acrylic;
        Assert.AreEqual(AppThemeBackdrop.Acrylic, vm.StudioWindowBase);
        Assert.AreEqual(AppThemeBackdrop.Acrylic, appSettings.StudioWindowBase);

        // Studio Nav Rail
        vm.SelectedStudioNavRailIndex = (int)StudioNavRailStyle.Solid;
        Assert.AreEqual(StudioNavRailStyle.Solid, vm.StudioNavRail);
        Assert.AreEqual(StudioNavRailStyle.Solid, appSettings.StudioNavRail);

        // Studio Canvas
        vm.SelectedStudioCanvasIndex = (int)StudioCanvasStyle.Transparent;
        Assert.AreEqual(StudioCanvasStyle.Transparent, vm.StudioCanvas);
        Assert.AreEqual(StudioCanvasStyle.Transparent, appSettings.StudioCanvas);

        // Studio Transport Bar
        vm.SelectedStudioTransportBarIndex = (int)StudioTransportBarStyle.Solid;
        Assert.AreEqual(StudioTransportBarStyle.Solid, vm.StudioTransportBar);
        Assert.AreEqual(StudioTransportBarStyle.Solid, appSettings.StudioTransportBar);
    }

    [TestMethod]
    public void SettingsViewModel_SaveCustomPreset_CapturesAndRestoresBackdropStudioZones()
    {
        var appSettings = new AppSettings
        {
            Theme = AppThemeOption.Dark,
            BackdropType = AppThemeBackdrop.BackdropStudio,
            StudioWindowBase = AppThemeBackdrop.Acrylic,
            StudioNavRail = StudioNavRailStyle.Solid,
            StudioCanvas = StudioCanvasStyle.Transparent,
            StudioTransportBar = StudioTransportBarStyle.Solid
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        var savedPreset = vm.Appearance.SaveCurrentAsPreset("Custom Studio Dark");
        Assert.IsNotNull(savedPreset);
        Assert.AreEqual(AppThemeBackdrop.BackdropStudio, savedPreset.BackdropType);
        Assert.AreEqual(AppThemeBackdrop.Acrylic, savedPreset.StudioWindowBase);
        Assert.AreEqual(StudioNavRailStyle.Solid, savedPreset.StudioNavRail);
        Assert.AreEqual(StudioCanvasStyle.Transparent, savedPreset.StudioCanvas);
        Assert.AreEqual(StudioTransportBarStyle.Solid, savedPreset.StudioTransportBar);

        // Mutate Studio settings and switch away, then restore via SelectedThemePreset
        vm.SelectedStudioWindowBaseIndex = (int)AppThemeBackdrop.Mica;
        vm.SelectedStudioNavRailIndex = (int)StudioNavRailStyle.MicaAltTint;
        vm.SelectedStudioCanvasIndex = (int)StudioCanvasStyle.SolidLayer;
        vm.SelectedStudioTransportBarIndex = (int)StudioTransportBarStyle.FrostedAcrylic;
        vm.SelectedBackdropIndex = (int)AppThemeBackdrop.Mica;

        vm.Appearance.SelectedThemePreset = savedPreset;

        Assert.AreEqual(AppThemeBackdrop.BackdropStudio, appSettings.BackdropType);
        Assert.AreEqual(AppThemeBackdrop.Acrylic, appSettings.StudioWindowBase);
        Assert.AreEqual(StudioNavRailStyle.Solid, appSettings.StudioNavRail);
        Assert.AreEqual(StudioCanvasStyle.Transparent, appSettings.StudioCanvas);
        Assert.AreEqual(StudioTransportBarStyle.Solid, appSettings.StudioTransportBar);
    }

    [TestMethod]
    public void SettingsViewModel_SettingsInitialization_SucceedsWithoutPrism()
    {
        var appSettings = new AppSettings
        {
            AlwaysShowTransportBar = true
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.IsTrue(vm.AlwaysShowTransportBar);
    }

    [TestMethod]
    public void SettingsViewModel_GpuPreference_InitializesAndUpdates()
    {
        var appSettings = new AppSettings
        {
            PreferredGpu = GpuPreference.HighPerformance
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.AreEqual(GpuPreference.HighPerformance, vm.SelectedGpuPreference);
        Assert.AreEqual(2, vm.SelectedGpuPreferenceIndex);

        // Switch to PowerSaving (iGPU)
        vm.SelectedGpuPreferenceIndex = (int)GpuPreference.PowerSaving;
        Assert.AreEqual(GpuPreference.PowerSaving, vm.SelectedGpuPreference);
        Assert.AreEqual(GpuPreference.PowerSaving, appSettings.PreferredGpu);
        mockSettings.Verify(s => s.Save(), Times.AtLeastOnce);

        // Switch to Auto
        vm.SelectedGpuPreferenceIndex = (int)GpuPreference.Auto;
        Assert.AreEqual(GpuPreference.Auto, vm.SelectedGpuPreference);
        Assert.AreEqual(GpuPreference.Auto, appSettings.PreferredGpu);
    }

    [TestMethod]
    public async System.Threading.Tasks.Task HardwareDetection_DetectGpuEnvironment_ReturnsActiveAdapters()
    {
        var env = await HardwareDetectionService.DetectGpuEnvironmentAsync();
        Assert.IsNotNull(env);
        Assert.IsNotNull(env.AvailableGpus);

        // On dual GPU machines, summary indicates dual GPU
        if (env.HasDualGpu)
        {
            StringAssert.Contains(env.Summary, "Dual GPU");
        }
    }

    [TestMethod]
    public void HardwareDetection_ApplyGpuPreferenceToWindows_UpdatesAndReadsRegistry()
    {
        try
        {
            HardwareDetectionService.ApplyGpuPreferenceToWindows(GpuPreference.PowerSaving);
            var readPref = HardwareDetectionService.GetCurrentWindowsGpuPreference();
            Assert.AreEqual(GpuPreference.PowerSaving, readPref);

            HardwareDetectionService.ApplyGpuPreferenceToWindows(GpuPreference.HighPerformance);
            readPref = HardwareDetectionService.GetCurrentWindowsGpuPreference();
            Assert.AreEqual(GpuPreference.HighPerformance, readPref);
        }
        finally
        {
            // Reset to Auto (clean state)
            HardwareDetectionService.ApplyGpuPreferenceToWindows(GpuPreference.Auto);
            var resetPref = HardwareDetectionService.GetCurrentWindowsGpuPreference();
            Assert.AreEqual(GpuPreference.Auto, resetPref);
        }
    }



    [TestMethod]
    public void SettingsViewModel_CardOrientation_InitializesAndToggles()
    {
        var appSettings = new AppSettings { CardOrientation = CardOrientation.Horizontal };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        Assert.AreEqual(CardOrientation.Horizontal, vm.SelectedCardOrientation);
        Assert.AreEqual(1, vm.SelectedCardOrientationIndex);

        vm.SelectedCardOrientationIndex = 0;
        Assert.AreEqual(CardOrientation.Vertical, vm.SelectedCardOrientation);
        Assert.AreEqual(0, vm.SelectedCardOrientationIndex);
        Assert.AreEqual(CardOrientation.Vertical, appSettings.CardOrientation);

        vm.SelectedCardOrientation = CardOrientation.Horizontal;
        Assert.AreEqual(CardOrientation.Horizontal, vm.SelectedCardOrientation);
        Assert.AreEqual(1, vm.SelectedCardOrientationIndex);
        Assert.AreEqual(CardOrientation.Horizontal, appSettings.CardOrientation);
    }

    [TestMethod]
    public void SettingsViewModel_LumenRefraction_DefaultsFalse_AndPersistsOnToggle()
    {
        var appSettings = new AppSettings();
        Assert.IsFalse(appSettings.LumenRefraction, "LumenRefraction must default to false to preserve MPO HDR passthrough.");

        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.IsFalse(vm.LumenRefraction);

        var changedProps = new System.Collections.Generic.List<string?>();
        vm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);

        vm.LumenRefraction = true;
        Assert.IsTrue(appSettings.LumenRefraction);
        Assert.IsTrue(vm.LumenRefraction);
        Assert.IsTrue(changedProps.Contains(nameof(vm.LumenRefraction)));
        mockSettings.Verify(s => s.Save(), Times.AtLeastOnce);

        // Lumen style presets default to Crystal, persist cleanly, migrate legacy PureCrystal, and map to calibrated optical tuples
        Assert.AreEqual(LumenStylePreset.Crystal, vm.SelectedLumenPreset);
        Assert.AreEqual(0, vm.SelectedLumenPresetIndex);
        Assert.AreEqual((0.0, 100.0, 100.0, 85.0), LumiereMediaPlayer.Services.Display.LumenVideoFrameService.GetPresetParameters(LumenStylePreset.Crystal));
        Assert.AreEqual((0.0, 100.0, 100.0, 85.0), LumiereMediaPlayer.Services.Display.LumenVideoFrameService.GetPresetParameters(LumenStylePreset.Balanced));
        Assert.AreEqual((0.0, 100.0, 100.0, 85.0), LumiereMediaPlayer.Services.Display.LumenVideoFrameService.GetPresetParameters(LumenStylePreset.Frosted));
        Assert.AreEqual(LumenStylePreset.Crystal, LumiereMediaPlayer.Services.SettingsService.ParseLumenPresetValue("PureCrystal", LumenStylePreset.Frosted));
        Assert.AreEqual(LumenStylePreset.Balanced, LumiereMediaPlayer.Services.SettingsService.ParseLumenPresetValue("Balanced", LumenStylePreset.Crystal));

        vm.SelectedLumenPreset = LumenStylePreset.Balanced;
        Assert.AreEqual(LumenStylePreset.Balanced, appSettings.LumenPreset);
        Assert.AreEqual(1, vm.SelectedLumenPresetIndex);
        Assert.IsTrue(vm.SelectedLumenPresetDescription.Contains("legibility", StringComparison.OrdinalIgnoreCase));

        vm.SelectedLumenPresetIndex = 2;
        Assert.AreEqual(LumenStylePreset.Frosted, appSettings.LumenPreset);
        Assert.AreEqual(LumenStylePreset.Frosted, vm.SelectedLumenPreset);
        Assert.IsTrue(vm.SelectedLumenPresetDescription.Contains("frosted", StringComparison.OrdinalIgnoreCase));

        Assert.AreEqual(0.0, LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ScaleBlurPercentToRadius(0.0), 0.001);
        Assert.AreEqual(24.0, LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ScaleBlurPercentToRadius(100.0), 0.001);
        Assert.AreEqual(0.0, LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ScaleRefractionPercentToDisplacement(0.0), 0.001);
        Assert.AreEqual(64.0, LumiereMediaPlayer.Services.Display.LumenVideoFrameService.ScaleRefractionPercentToDisplacement(100.0), 0.001);

        vm.LumenRefraction = false;
        Assert.IsFalse(appSettings.LumenRefraction);
        Assert.IsFalse(vm.LumenRefraction);

        // External update (e.g. from TransportBar Lumen style flyout) syncs cleanly without extra Save calls
        mockSettings.Invocations.Clear();
        appSettings.LumenRefraction = true;
        appSettings.LumenPreset = LumenStylePreset.Crystal;
        vm.Appearance.SyncLumenFromSettings();
        Assert.IsTrue(vm.LumenRefraction);
        Assert.AreEqual(LumenStylePreset.Crystal, vm.SelectedLumenPreset);
        Assert.AreEqual(0, vm.SelectedLumenPresetIndex);
        mockSettings.Verify(s => s.Save(), Times.Never);
    }

    [TestMethod]
    public void LumenGeometry_OptionARailBevel_SuppressesLeftEdgeAndLimitsCenterSqueeze()
    {
        int w = 48;
        int h = 360;
        byte[] railMap = LumiereMediaPlayer.Helpers.LumenGeometry.GenerateDisplacementMapBytes(
            w,
            h,
            0f,
            12f,
            12f,
            0f,
            LumiereMediaPlayer.Helpers.LensBevelEdges.OptionARail);
        Assert.AreEqual(w * h * 4, railMap.Length);

        // Top-left square corner & left docked edge should stay near neutral horizontally
        int topLeftIdx = (2 * w + 2) * 4;
        int leftMidIdx = ((h / 2) * w + 1) * 4;
        Assert.IsTrue(Math.Abs(railMap[topLeftIdx + 2] - 128) <= 6,
            $"OptionARail top-left square corner must suppress X clamp displacement, got {railMap[topLeftIdx + 2]}");
        Assert.IsTrue(Math.Abs(railMap[leftMidIdx + 2] - 128) <= 6,
            $"OptionARail left edge must suppress outward X clamp displacement, got {railMap[leftMidIdx + 2]}");

        // Right curved glass rim should bend inward (<128 since normal points right -> dx negative)
        int rightMidIdx = ((h / 2) * w + (w - 2)) * 4;
        Assert.IsTrue(railMap[rightMidIdx + 2] < 118,
            $"OptionARail right rim should displace inward (<118), got {railMap[rightMidIdx + 2]}");
    }

    [TestMethod]
    public void LumenGeometry_ComputeVideoRenderRect_AndDisplacementMap_AreValid()
    {
        // Uniform 16:9 inside 4:3 host should letterbox vertically with equal top/bottom margins
        var letterbox = LumiereMediaPlayer.Helpers.LumenGeometry.ComputeVideoRenderRect(
            1200, 900, 1920, 1080, LumiereMediaPlayer.Helpers.LumenStretchMode.Uniform);
        Assert.AreEqual(1200.0, letterbox.Width, 0.5);
        Assert.AreEqual(675.0, letterbox.Height, 0.5);
        Assert.AreEqual(0.0, letterbox.X, 0.5);
        Assert.AreEqual(112.5, letterbox.Y, 0.5);

        // Displacement map center pixel (neutral interior) should sit near 128, top-left rim should bend inward (>128)
        int w = 120;
        int h = 100;
        byte[] map = LumiereMediaPlayer.Helpers.LumenGeometry.GenerateDisplacementMapBytes(w, h, 8f, topEdgeOnly: false);
        Assert.AreEqual(w * h * 4, map.Length);

        int centerIdx = ((h / 2) * w + (w / 2)) * 4;
        Assert.IsTrue(Math.Abs(map[centerIdx + 2] - 128) <= 4, $"Center Red X must stay near neutral 128, got {map[centerIdx + 2]}");
        Assert.IsTrue(Math.Abs(map[centerIdx + 1] - 128) <= 4, $"Center Green Y must stay near neutral 128, got {map[centerIdx + 1]}");

        int leftEdgeIdx = ((h / 2) * w + 1) * 4;
        Assert.IsTrue(map[leftEdgeIdx + 2] > 140, $"Left bevel rim should produce positive inward X displacement (>140), got {map[leftEdgeIdx + 2]}");

        // Top-edge transport strip must produce downward meniscus curvature near top row and neutral (128) near bottom
        byte[] barMap = LumiereMediaPlayer.Helpers.LumenGeometry.GenerateDisplacementMapBytes(200, 90, 0f, topEdgeOnly: true);
        int topRowMid = (1 * 200 + 100) * 4;
        int bottomRowMid = (75 * 200 + 100) * 4;
        Assert.AreEqual(128, barMap[topRowMid + 2]);
        Assert.IsTrue(barMap[topRowMid + 1] > 160, $"Top edge strip should displace downward at top border, got {barMap[topRowMid + 1]}");
        Assert.AreEqual(128, barMap[bottomRowMid + 1]);

        // Concentric corner radius & smooth-min bridging math
        Assert.AreEqual(7.0, LumiereMediaPlayer.Helpers.LumenGeometry.ComputeConcentricRadius(8.0, 1.0), 0.001);
        Assert.AreEqual(2.0, LumiereMediaPlayer.Helpers.LumenGeometry.ComputeConcentricRadius(3.0, 5.0), 0.001);
        Assert.AreEqual(0.0, LumiereMediaPlayer.Helpers.LumenGeometry.ComputeConcentricRadius(0.0, 1.0), 0.001);
        float exactMin = LumiereMediaPlayer.Helpers.LumenGeometry.SmoothMin(4f, 10f, 0f);
        Assert.AreEqual(4.0f, exactMin, 0.001f);
        float bridgedMid = LumiereMediaPlayer.Helpers.LumenGeometry.SmoothMin(0f, 0f, 8f);
        Assert.AreEqual(-2.0f, bridgedMid, 0.001f);

        // Policy Identity variant & null-safe parameter resolution
        var identityParams = LumiereMediaPlayer.Services.Display.LumenVideoFrameService.Instance
            .ResolveEffectiveParameters(LumiereMediaPlayer.Helpers.LumenVariant.Identity, 1.0);
        Assert.AreEqual(0f, identityParams.RefractAmount);
        Assert.AreEqual(0f, identityParams.Sheen);
        Assert.AreEqual(LumiereMediaPlayer.Helpers.LumenVariant.Identity, identityParams.Variant);
    }

    [TestMethod]
    public void SettingsViewModel_FullscreenSchemeDefaultsToAcrylic()
    {
        var appSettings = new AppSettings();
        Assert.AreEqual(FullscreenControlsScheme.Acrylic, appSettings.FullscreenControlsScheme,
            "FullscreenControlsScheme must default to Gaussian-blurred Acrylic.");
        Assert.AreEqual(3, Enum.GetValues<FullscreenControlsScheme>().Length,
            "Fullscreen controls must support strictly 3 schemes: Acrylic, Transparent, and Lumen.");
        Assert.AreEqual(0, (int)FullscreenControlsScheme.Acrylic);
        Assert.AreEqual(1, (int)FullscreenControlsScheme.Transparent);
        Assert.AreEqual(2, (int)FullscreenControlsScheme.Lumen);
    }

    [TestMethod]
    public void SettingsViewModel_FullscreenControlsScheme_IsolatesLumen_FromAcrylicAndTransparent()
    {
        var appSettings = new AppSettings
        {
            BackdropType = AppThemeBackdrop.Mica
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.AreEqual(FullscreenControlsScheme.Acrylic, vm.SelectedFullscreenControlsScheme);
        Assert.AreEqual(0, vm.SelectedFullscreenControlsSchemeIndex);
        Assert.IsFalse(vm.IsLumenParametersVisible);

        // Switching to Transparent disables Lumen refraction and preserves MPO passthrough
        vm.SelectedFullscreenControlsSchemeIndex = 1;
        Assert.AreEqual(FullscreenControlsScheme.Transparent, vm.SelectedFullscreenControlsScheme);
        Assert.AreEqual(FullscreenControlsScheme.Transparent, appSettings.FullscreenControlsScheme);
        Assert.IsFalse(appSettings.LumenRefraction);
        Assert.IsFalse(vm.IsLumenParametersVisible);

        // Switching to Lumen enables LumenRefraction and reveals tuning parameters
        vm.SelectedFullscreenControlsScheme = FullscreenControlsScheme.Lumen;
        Assert.AreEqual(2, vm.SelectedFullscreenControlsSchemeIndex);
        Assert.AreEqual(FullscreenControlsScheme.Lumen, appSettings.FullscreenControlsScheme);
        Assert.IsTrue(appSettings.LumenRefraction);
        Assert.IsTrue(vm.IsLumenParametersVisible);
        // Without initialized App.Services DI container, EffectiveFullscreenScheme falls back safely to default Acrylic without throwing
        Assert.AreEqual(FullscreenControlsScheme.Acrylic, LumiereMediaPlayer.Services.Display.LumenVideoFrameService.EffectiveFullscreenScheme);

        // Returning to Acrylic turns off Lumen optical refraction cleanly
        vm.SelectedFullscreenControlsSchemeIndex = 0;
        Assert.AreEqual(FullscreenControlsScheme.Acrylic, vm.SelectedFullscreenControlsScheme);
        Assert.IsFalse(appSettings.LumenRefraction);
        Assert.IsFalse(vm.IsLumenParametersVisible);
    }

    [TestMethod]
    public void SettingsService_ParseFullscreenControlsSchemeValue_MigratesLegacyWin2DToLumen()
    {
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue("Win2D", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue("Glassy", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue("Liquid", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue(3, FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue("win2d", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue("Lumen", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Lumen,
            SettingsService.ParseFullscreenControlsSchemeValue(2, FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Transparent,
            SettingsService.ParseFullscreenControlsSchemeValue("Transparent", FullscreenControlsScheme.Acrylic));
        Assert.AreEqual(FullscreenControlsScheme.Acrylic,
            SettingsService.ParseFullscreenControlsSchemeValue("Unknown", FullscreenControlsScheme.Acrylic));
    }

    [TestMethod]
    public void SettingsViewModel_LumenBackgroundMode_DefaultsToAcrylic_AndTogglesSubOptions()
    {
        var appSettings = new AppSettings { BackdropType = AppThemeBackdrop.Mica };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockShell = new Mock<IShellChromeService>();
        var mockDisplay = new Mock<IDisplayManager>();

        var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
        Assert.AreEqual(LumenBackgroundMode.Acrylic, appSettings.LumenBackgroundMode);
        Assert.AreEqual(LumenBackgroundMode.Acrylic, vm.SelectedLumenBackgroundMode);
        Assert.AreEqual(0, vm.SelectedLumenBackgroundModeIndex);
        Assert.IsFalse(vm.IsLumenBackdropSelected);
        Assert.IsFalse(vm.IsLiveDesktopWarningVisible);
        Assert.IsFalse(vm.IsLumenBackgroundSoftnessVisible);

        vm.SelectedBackdrop = AppThemeBackdrop.Lumen;
        Assert.IsTrue(vm.IsLumenBackdropSelected);
        Assert.IsFalse(vm.IsLiveDesktopWarningVisible);
        Assert.IsFalse(vm.IsLumenBackgroundSoftnessVisible);

        vm.SelectedLumenBackgroundModeIndex = 1; // Desktop
        Assert.AreEqual(LumenBackgroundMode.Desktop, vm.SelectedLumenBackgroundMode);
        Assert.AreEqual(LumenBackgroundMode.Desktop, appSettings.LumenBackgroundMode);
        Assert.IsTrue(vm.IsLumenBackgroundSoftnessVisible);
        Assert.IsTrue(vm.IsDesktopWallpaperMode);
        Assert.IsFalse(vm.IsLiveDesktopWarningVisible);

        vm.SelectedLumenBackgroundModeIndex = 2; // Live Desktop
        Assert.AreEqual(LumenBackgroundMode.LiveDesktop, vm.SelectedLumenBackgroundMode);
        Assert.AreEqual(LumenBackgroundMode.LiveDesktop, appSettings.LumenBackgroundMode);
        Assert.IsTrue(vm.IsLumenBackgroundSoftnessVisible);
        Assert.IsFalse(vm.IsDesktopWallpaperMode);
        Assert.IsTrue(vm.IsLiveDesktopWarningVisible);

        vm.LumenBackgroundSoftness = 42.0;
        Assert.AreEqual(42.0, appSettings.LumenBackgroundSoftness, 0.001);
        Assert.AreEqual("42%", vm.LumenBackgroundSoftnessText);
        Assert.AreEqual(90, LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DxgiRotationToDegrees(2));
        Assert.AreEqual(180, LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DxgiRotationToDegrees(3));
        Assert.AreEqual(270, LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DxgiRotationToDegrees(4));
        Assert.AreEqual(0, LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DxgiRotationToDegrees(1));
        mockSettings.Verify(s => s.Save(), Times.AtLeastOnce);
        _ = mockShell;
    }

    [TestMethod]
    public void LumenDesktopBackdropService_WallpaperPlacementAndCropMath_Verified()
    {
        var mon = new LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.PixelRect(0, 0, 1920, 1080);

        // Fill: 16:9 image on 1920x1080 at client offset (200, 100), DPI 1.0
        var fillRect = LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.ComputeWallpaperPlacementRect(
            3840, 2160, mon, 0, 0, 1920, 1080, 200, 100, 1.0,
            LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DesktopWallpaperPosition.Fill);
        Assert.AreEqual(-200.0, fillRect.X, 0.01);
        Assert.AreEqual(-100.0, fillRect.Y, 0.01);
        Assert.AreEqual(1920.0, fillRect.Width, 0.01);
        Assert.AreEqual(1080.0, fillRect.Height, 0.01);

        // Fit: tall 1000x2000 image centered horizontally on 1920x1080 at DPI 1.0
        var fitRect = LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.ComputeWallpaperPlacementRect(
            1000, 2000, mon, 0, 0, 1920, 1080, 0, 0, 1.0,
            LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.DesktopWallpaperPosition.Fit);
        Assert.AreEqual(540.0, fitRect.Width, 0.01);
        Assert.AreEqual(1080.0, fitRect.Height, 0.01);
        Assert.AreEqual(690.0, fitRect.X, 0.01);

        // Crop box: window partially overhanging right edge of monitor
        var crop = LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.ComputeLiveDesktopCropBox(
            mon, clientLeftPx: 1500, clientTopPx: 100, clientWidthPx: 800, clientHeightPx: 600);
        Assert.IsFalse(crop.IsEmpty);
        Assert.AreEqual(1500, crop.SrcLeft);
        Assert.AreEqual(1920, crop.SrcRight);
        Assert.AreEqual(420, crop.Width);
        Assert.AreEqual(600, crop.Height);
        Assert.AreEqual(0, crop.DstX);
        Assert.AreEqual(0, crop.DstY);

        // Off-monitor window produces empty crop
        var empty = LumiereMediaPlayer.Services.Display.LumenDesktopBackdropService.ComputeLiveDesktopCropBox(
            mon, clientLeftPx: 2000, clientTopPx: 0, clientWidthPx: 500, clientHeightPx: 500);
        Assert.IsTrue(empty.IsEmpty);
    }
}



