using System;
using System.IO;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Display;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class LumenModesAndPerfTests
{
    private static string GetProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate LumiereMediaPlayer.csproj.");
    }

    [TestMethod]
    public void IsSolidWindowBackdrop_CoversSolidStudioAndLumenSolid()
    {
        Assert.IsTrue(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.Solid, AppThemeBackdrop.Mica, LumenBackgroundMode.Acrylic));
        Assert.IsTrue(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.BackdropStudio, AppThemeBackdrop.Solid, LumenBackgroundMode.Acrylic));
        Assert.IsTrue(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.Lumen, AppThemeBackdrop.Mica, LumenBackgroundMode.Solid));
        Assert.IsFalse(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.Lumen, AppThemeBackdrop.Mica, LumenBackgroundMode.Acrylic));
        Assert.IsFalse(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.Lumen, AppThemeBackdrop.Solid, LumenBackgroundMode.Desktop));
        Assert.IsFalse(ThemeChromePolicy.IsSolidWindowBackdrop(AppThemeBackdrop.Mica, AppThemeBackdrop.Solid, LumenBackgroundMode.Solid));
    }

    [TestMethod]
    public void DesktopRotationMapping_MapsAllOrientationsToPanelCoordinates()
    {
        // Panel buffer is 1920x1080 landscape.
        var desktop0 = new LumenDesktopBackdropService.PixelRect(0, 0, 1920, 1080);
        var crop0 = LumenDesktopBackdropService.MapDesktopCropToPanelCrop(desktop0, 100, 50, 400, 300, 0, 1920, 1080);
        Assert.AreEqual(100, crop0.SrcLeft);
        Assert.AreEqual(50, crop0.SrcTop);
        Assert.AreEqual(500, crop0.SrcRight);
        Assert.AreEqual(350, crop0.SrcBottom);

        // 180 deg flip: desktop top-left [0..100, 0..50] -> panel bottom-right [1820..1920, 1030..1080].
        var crop180 = LumenDesktopBackdropService.MapDesktopCropToPanelCrop(desktop0, 0, 0, 100, 50, 180, 1920, 1080);
        Assert.AreEqual(1820, crop180.SrcLeft);
        Assert.AreEqual(1030, crop180.SrcTop);
        Assert.AreEqual(1920, crop180.SrcRight);
        Assert.AreEqual(1080, crop180.SrcBottom);

        // 90 deg CW portrait desktop (1080x1920): desktop [0..200, 0..100] -> panel [0..100, 880..1080].
        var desktop90 = new LumenDesktopBackdropService.PixelRect(0, 0, 1080, 1920);
        var crop90 = LumenDesktopBackdropService.MapDesktopCropToPanelCrop(desktop90, 0, 0, 200, 100, 90, 1920, 1080);
        Assert.AreEqual(0, crop90.SrcLeft);
        Assert.AreEqual(880, crop90.SrcTop);
        Assert.AreEqual(100, crop90.SrcRight);
        Assert.AreEqual(1080, crop90.SrcBottom);

        // 270 deg CW portrait desktop (1080x1920): desktop [0..200, 0..100] -> panel [1820..1920, 0..200].
        var crop270 = LumenDesktopBackdropService.MapDesktopCropToPanelCrop(desktop90, 0, 0, 200, 100, 270, 1920, 1080);
        Assert.AreEqual(1820, crop270.SrcLeft);
        Assert.AreEqual(0, crop270.SrcTop);
        Assert.AreEqual(1920, crop270.SrcRight);
        Assert.AreEqual(200, crop270.SrcBottom);
    }

    [TestMethod]
    public void DesktopCropHelpers_ClearPartialEdgesAndSubrectContainment()
    {
        Assert.IsFalse(LumenDesktopBackdropService.ShouldClearCropBeforePartialCopy(0, 0, 800, 600, 800, 600));
        Assert.IsTrue(LumenDesktopBackdropService.ShouldClearCropBeforePartialCopy(10, 0, 790, 600, 800, 600));
        Assert.IsTrue(LumenDesktopBackdropService.ShouldClearCropBeforePartialCopy(0, 10, 800, 590, 800, 600));
        Assert.IsTrue(LumenDesktopBackdropService.ShouldClearCropBeforePartialCopy(0, 0, 700, 600, 800, 600));

        var outer = new LumenDesktopBackdropService.PixelRect(100, 100, 900, 700);
        Assert.IsTrue(LumenDesktopBackdropService.IsSubrectContained(new(100, 100, 900, 700), outer));
        Assert.IsTrue(LumenDesktopBackdropService.IsSubrectContained(new(200, 200, 500, 400), outer));
        Assert.IsFalse(LumenDesktopBackdropService.IsSubrectContained(new(50, 200, 500, 400), outer));
        Assert.IsFalse(LumenDesktopBackdropService.IsSubrectContained(new(200, 200, 950, 400), outer));

        Assert.AreEqual(1.0f, LumenDesktopBackdropService.ComputeHdrWhiteScaleFromNits(80f), 0.001f);
        Assert.AreEqual(1.0f, LumenDesktopBackdropService.ComputeHdrWhiteScaleFromNits(40f), 0.001f);
        Assert.AreEqual(2.5f, LumenDesktopBackdropService.ComputeHdrWhiteScaleFromNits(200f), 0.001f);

        Assert.IsFalse(LumenDesktopBackdropService.IsFatalDuplicationHresult(0));
        Assert.IsFalse(LumenDesktopBackdropService.IsFatalDuplicationHresult(unchecked((int)0x887A0027))); // WAIT_TIMEOUT
        Assert.IsFalse(LumenDesktopBackdropService.IsFatalDuplicationHresult(unchecked((int)0x887A0026))); // ACCESS_LOST
        Assert.IsTrue(LumenDesktopBackdropService.IsFatalDuplicationHresult(unchecked((int)0x887A0005)));  // DEVICE_REMOVED
        Assert.IsTrue(LumenDesktopBackdropService.IsFatalDuplicationHresult(unchecked((int)0x80070005)));  // E_ACCESSDENIED
    }

    [TestMethod]
    public void GpuAutoSelection_MatchesDisplayAdapterToAvoidCrossAdapterCopies()
    {
        const ulong amdIgpu = 0x1293E;
        const ulong nvidiaDgpu = 0x13220;

        // Auto when display is wired to AMD iGPU and shared device is AMD iGPU -> stay on iGPU (zero cross-adapter).
        Assert.IsFalse(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.Auto, batterySaverOn: false, displayAdapterLuid: amdIgpu, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));

        // Auto when display is wired to dGPU while shared device is iGPU -> promote to dGPU.
        Assert.IsTrue(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.Auto, batterySaverOn: false, displayAdapterLuid: nvidiaDgpu, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));

        // Auto with battery saver or unknown display LUID -> stay on shared device.
        Assert.IsFalse(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.Auto, batterySaverOn: true, displayAdapterLuid: nvidiaDgpu, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));
        Assert.IsFalse(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.Auto, batterySaverOn: false, displayAdapterLuid: 0UL, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));

        // Explicit overrides respected.
        Assert.IsTrue(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.HighPerformance, batterySaverOn: true, displayAdapterLuid: amdIgpu, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));
        Assert.IsFalse(LumenGraphicsDeviceProvider.ShouldPreferDiscreteAdapter(
            GpuPreference.PowerSaving, batterySaverOn: false, displayAdapterLuid: nvidiaDgpu, sharedAdapterLuid: amdIgpu, sharedIsIntegratedOrLowVram: true));
    }

    [TestMethod]
    public void PerfBudgets_ScrollScale_LivePoll_RecyclePool_ClusterSampler()
    {
        Assert.AreEqual(0.5, LumenGeometry.ComputeScrollCaptureScale(isInteractionActive: true, 1.0), 0.001);
        Assert.AreEqual(1.0, LumenGeometry.ComputeScrollCaptureScale(isInteractionActive: false, 1.0), 0.001);

        Assert.AreEqual(33, LumenGeometry.ComputeLiveDesktopPollIntervalMs(0, isActiveDrag: false));
        Assert.AreEqual(16, LumenGeometry.ComputeLiveDesktopPollIntervalMs(0, isActiveDrag: true));
        Assert.AreEqual(66, LumenGeometry.ComputeLiveDesktopPollIntervalMs(6, isActiveDrag: false));
        Assert.AreEqual(100, LumenGeometry.ComputeLiveDesktopPollIntervalMs(12, isActiveDrag: false));

        Assert.AreEqual(2, LumenVideoFrameService.MaxRecyclePoolSurfaces);

        int compactIdle = LumenGeometry.ComputeClusterMaxSamplerOffsetPx(12f, anyPulseActive: false, dipScale: 1.0f, gpuSamplerCap: 96);
        int largePulse = LumenGeometry.ComputeClusterMaxSamplerOffsetPx(28f, anyPulseActive: true, dipScale: 1.25f, gpuSamplerCap: 96);
        Assert.IsTrue(compactIdle < 60, $"Expected compact idle sampler < 60 px, got {compactIdle}.");
        Assert.IsTrue(largePulse > compactIdle, $"Expected pulsed large cluster ({largePulse}) > compact idle ({compactIdle}).");
    }

    [TestMethod]
    public void LumenWaves_KeyContractsPresent()
    {
        var root = GetProjectRoot();
        string desktopCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenDesktopBackdropService.cs"));
        string presenterCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "FrameServerPresenterController.cs"));
        string uiBackdropCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenUiBackdropService.cs"));
        string sceneCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenUiSceneCompositor.cs"));
        string shaderHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "Lumen.hlsl"));
        string clusterHlsl = File.ReadAllText(Path.Combine(root, "Shaders", "LumenCluster.hlsl"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));

        Assert.IsTrue(desktopCs.Contains("D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX"));
        Assert.IsTrue(desktopCs.Contains("DisposeWallpaperResources();"));
        Assert.IsTrue(desktopCs.Contains("LumenLiveDesktopCapture"));
        Assert.IsTrue(presenterCs.Contains("_frameServerPresentLock") && presenterCs.Contains("swapChainToPresent.Present(1)"));
        Assert.IsFalse(uiBackdropCs.Contains("TrySampleRegionPixels"));
        Assert.IsTrue(uiBackdropCs.Contains("MinScrollCaptureIntervalMs = 33"));
        Assert.IsTrue(sceneCs.Contains("MaxThumbnailDim = 384") && sceneCs.Contains("CanvasTextLayout"));
        Assert.IsTrue(shaderHlsl.Contains("rimDispGate") && shaderHlsl.Contains("isCapsuleCorner > 0.99f"));
        Assert.IsTrue(clusterHlsl.Contains("rimDispGate") && clusterHlsl.Contains("maxAxisDist > max(bestDist + mergeK, 15.0f)"));
        Assert.IsTrue(mainCs.Contains("IsCurrentBackdropSolidWindow()"));
    }

    [TestMethod]
    public void LumenLegibilityHelper_PreservesHiddenCheckGlyphOpacity()
    {
        var root = GetProjectRoot();
        string legibilityCs = File.ReadAllText(Path.Combine(root, "Helpers", "LumenLegibilityHelper.cs"));

        Assert.IsTrue(legibilityCs.Contains("public bool HiddenOriginal;"),
            "IconHaloEntry must track whether LumenLegibilityHelper hid the original icon.");
        Assert.IsTrue(legibilityCs.Contains("if (existing.HiddenOriginal)") &&
                      legibilityCs.Contains("if (!allowIconHalo && !hasExistingHalo)"),
            "WalkSubtree and ApplyIconMicroHalo must never force Opacity=1.0 onto hidden template glyphs such as CheckGlyph or RadioCheckGlyph.");
        Assert.IsTrue(legibilityCs.Contains("if (allowIconHalo && fi.Opacity <= 0.01 && !hasExistingHalo)"),
            "WalkSubtree must skip hidden FontIcons so halos are not painted over unchecked menu checkmarks.");
    }
}
