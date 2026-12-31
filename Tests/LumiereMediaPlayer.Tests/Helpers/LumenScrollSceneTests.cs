using System;
using System.Collections.Generic;
using System.IO;
using LumiereMediaPlayer.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class LumenScrollSceneTests
{
    private static string GetProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate LumiereMediaPlayer.csproj root directory.");
        return dir.FullName;
    }

    [TestMethod]
    public void LumenSceneBudgetHelper_EvictsOldestEntriesWithinBudget()
    {
        var entries = new List<(string Key, long Bytes, long LastUsedTick)>
        {
            ("c", 30, 300),
            ("a", 30, 100),
            ("b", 30, 200)
        };

        var evict = LumenSceneBudgetHelper.SelectEvictionKeys(entries, maxBytes: 50);
        CollectionAssert.AreEqual(new[] { "a", "b" }, evict);

        var none = LumenSceneBudgetHelper.SelectEvictionKeys(entries, maxBytes: 100);
        Assert.AreEqual(0, none.Count);
    }

    [TestMethod]
    public void LumenSceneBudgetHelper_ViewportCullingAndCropMath_Verified()
    {
        Assert.IsTrue(LumenSceneBudgetHelper.IntersectsViewport(10, 50, 150, 225, 1600, 1020));
        Assert.IsFalse(LumenSceneBudgetHelper.IntersectsViewport(10, -400, 150, 225, 1600, 1020));
        Assert.IsFalse(LumenSceneBudgetHelper.IntersectsViewport(10, 1200, 150, 225, 1600, 1020));

        // Wide 16:9 image cropped into square 1:1 card centers horizontally.
        var wideCrop = LumenSceneBudgetHelper.ComputeUniformToFillCrop(1600, 900, 200, 200);
        Assert.AreEqual(350.0, wideCrop.X, 0.1);
        Assert.AreEqual(0.0, wideCrop.Y, 0.1);
        Assert.AreEqual(900.0, wideCrop.Width, 0.1);
        Assert.AreEqual(900.0, wideCrop.Height, 0.1);

        // Tall portrait image cropped into 16:9 card centers vertically.
        var tallCrop = LumenSceneBudgetHelper.ComputeUniformToFillCrop(600, 1000, 160, 90);
        Assert.AreEqual(0.0, tallCrop.X, 0.1);
        Assert.AreEqual(331.25, tallCrop.Y, 0.1);
        Assert.AreEqual(600.0, tallCrop.Width, 0.1);
        Assert.AreEqual(337.5, tallCrop.Height, 0.1);

        Assert.IsTrue(LumenSceneBudgetHelper.IsSafeImageSource("https://image.tmdb.org/t/p/w300/abc.jpg"));
        Assert.IsTrue(LumenSceneBudgetHelper.IsSafeImageSource("ms-appx:///Assets/Icons/logo.png"));
        Assert.IsFalse(LumenSceneBudgetHelper.IsSafeImageSource("javascript:alert(1)"));
        Assert.IsFalse(LumenSceneBudgetHelper.IsSafeImageSource("ftp://example.com/a.jpg"));
    }

    [TestMethod]
    public void LumenScrollScene_ArchitectureAndLifecycleInvariants_Verified()
    {
        string root = GetProjectRoot();
        string typesCs = File.ReadAllText(Path.Combine(root, "Helpers", "LumenScrollSceneTypes.cs"));
        string compCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenUiSceneCompositor.cs"));
        string uiSvcCs = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenUiBackdropService.cs"));
        string homeCs = File.ReadAllText(Path.Combine(root, "Pages", "HomePage.xaml.cs"));

        string compCodeOnly = string.Join(
            "\n",
            Array.FindAll(compCs.Split('\n'), line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.IsFalse(typesCs.Contains("Microsoft.UI.Xaml"),
            "LumenScrollSceneTypes must stay pure and XAML-free.");
        Assert.IsFalse(compCodeOnly.Contains("RenderTargetBitmap") || compCodeOnly.Contains("GetPixelsAsync") || compCodeOnly.Contains("App.MainWindowInstance"),
            "LumenUiSceneCompositor must never use RenderTargetBitmap, GetPixelsAsync, or App.MainWindowInstance.");
        Assert.IsTrue(compCs.Contains("LumenPerf.UiScene") && compCs.Contains("SelectEvictionKeys"),
            "LumenUiSceneCompositor must log telemetry and enforce LRU VRAM eviction.");
        Assert.IsTrue(uiSvcCs.Contains("_sceneCompositor") && uiSvcCs.Contains("reasons=") && !uiSvcCs.Contains("TrySampleRegionPixels"),
            "LumenUiBackdropService must route scene sources, log capture reasons, and drop dead strip probe code.");
        Assert.IsTrue(homeCs.Contains("ILumenScrollSceneSource") &&
                      homeCs.Contains("SetSceneSource(this)") &&
                      homeCs.Contains("ClearSceneSource(this)"),
            "HomePage must register and symmetrically unregister its ILumenScrollSceneSource.");
    }

    [TestMethod]
    public void LumenScrollScene_Wave3Pages_WireSceneHostSymmetrically()
    {
        string root = GetProjectRoot();
        string hostCs = File.ReadAllText(Path.Combine(root, "Controls", "LumenPageSceneHost.cs"));
        Assert.IsTrue(hostCs.Contains("ILumenScrollSceneSource") &&
                      hostCs.Contains("VirtualizationRefreshStepDip") &&
                      hostCs.Contains("ItemsWrapGrid") &&
                      hostCs.Contains("ItemsStackPanel") &&
                      hostCs.Contains("ItemsRepeater") &&
                      hostCs.Contains("FindPreferredScrollViewer"),
            "LumenPageSceneHost must handle virtualized GridView, ListView, ItemsRepeater, and prefer vertical ScrollViewers.");

        string[] wave3Pages =
        {
            "MusicLibraryPage.xaml.cs",
            "LumexPage.xaml.cs",
            "StreamingMoviesPage.xaml.cs",
            "StreamingTvShowsPage.xaml.cs",
            "StreamingMusicPage.xaml.cs",
            "StreamingSportsPage.xaml.cs"
        };
        foreach (string page in wave3Pages)
        {
            string cs = File.ReadAllText(Path.Combine(root, "Pages", page));
            Assert.IsTrue(cs.Contains("LumenPageSceneHost") &&
                          cs.Contains("_sceneHost?.Attach()") &&
                          cs.Contains("_sceneHost?.Detach()"),
                $"{page} must instantiate LumenPageSceneHost and pair Attach() with Detach().");
        }
    }
}
