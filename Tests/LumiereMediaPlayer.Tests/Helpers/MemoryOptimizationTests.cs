using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class MemoryOptimizationTests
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

    private static MemorySnapshot MakeSnapshot(
        DateTimeOffset ts,
        long privateMb,
        long managedMb = 30,
        long gpuMb = 0,
        string reason = "Periodic")
    {
        return new MemorySnapshot(
            ts,
            reason,
            privateMb * 1024L * 1024L,
            privateMb * 1024L * 1024L,
            privateMb * 1024L * 1024L,
            privateMb * 1024L * 1024L,
            ThreadCount: 20,
            HandleCount: 500,
            UserObjects: 40,
            GdiObjects: 25,
            ManagedHeapBytes: managedMb * 1024L * 1024L,
            TotalCommittedBytes: privateMb * 1024L * 1024L,
            FragmentedBytes: 0,
            TotalAvailableMemoryBytes: 16L * 1024L * 1024L * 1024L,
            HighMemoryLoadThresholdBytes: 14L * 1024L * 1024L * 1024L,
            Gen0Collections: 1,
            Gen1Collections: 0,
            Gen2Collections: 0,
            PauseTimePercentage: 0.1,
            LohSizeBytes: 0,
            PohSizeBytes: 0,
            WebView2ProcessCount: 0,
            WebView2PrivateBytes: 0,
            WebView2WorkingSetBytes: 0,
            EstimatedGpuBytes: gpuMb * 1024L * 1024L,
            Subsystems: Array.Empty<MemorySubsystemStats>());
    }

    [TestMethod]
    public void MemoryBudgetPolicy_ClassifiesHealthyElevatedLeakAndCritical()
    {
        var t0 = DateTimeOffset.UtcNow;

        var healthy = new[]
        {
            MakeSnapshot(t0, 210),
            MakeSnapshot(t0.AddMinutes(1), 212),
            MakeSnapshot(t0.AddMinutes(2), 211)
        };
        Assert.AreEqual(MemoryAlertLevel.Healthy, MemoryBudgetPolicy.Evaluate(healthy).AlertLevel);
        Assert.AreEqual(MemoryTrimTier.None, MemoryBudgetPolicy.Evaluate(healthy).RecommendedTrim);

        var elevated = new[] { MakeSnapshot(t0, 450) };
        Assert.AreEqual(MemoryAlertLevel.Elevated, MemoryBudgetPolicy.Evaluate(elevated).AlertLevel);
        Assert.AreEqual(MemoryTrimTier.Normal, MemoryBudgetPolicy.Evaluate(elevated).RecommendedTrim);

        var leak = Enumerable.Range(0, 7)
            .Select(i => MakeSnapshot(t0.AddMinutes(i), 200 + (i * 6), managedMb: 40 + (i * 5)))
            .ToArray();
        var leakEval = MemoryBudgetPolicy.Evaluate(leak);
        Assert.AreEqual(MemoryAlertLevel.LeakSuspect, leakEval.AlertLevel);
        Assert.IsTrue(leakEval.PrivateSlopeMbPerMin >= 5.5);

        var critical = new[] { MakeSnapshot(t0, 950) };
        Assert.AreEqual(MemoryAlertLevel.Critical, MemoryBudgetPolicy.Evaluate(critical).AlertLevel);
        Assert.AreEqual(MemoryTrimTier.Deep, MemoryBudgetPolicy.Evaluate(critical).RecommendedTrim);
    }

    [TestMethod]
    public void MemoryBudgetPolicy_StartupRampAndPlateau_IsNotLeakSuspect()
    {
        var t0 = DateTimeOffset.UtcNow;
        var samples = new List<MemorySnapshot>
        {
            MakeSnapshot(t0, 80, managedMb: 10, reason: "Startup"),
            MakeSnapshot(t0.AddSeconds(30), 160, managedMb: 25),
            MakeSnapshot(t0.AddSeconds(90), 210, managedMb: 35)
        };
        for (int m = 2; m <= 8; m++)
        {
            samples.Add(MakeSnapshot(t0.AddMinutes(m), 212 + (m % 2), managedMb: 36));
        }

        var eval = MemoryBudgetPolicy.Evaluate(samples);
        Assert.AreNotEqual(MemoryAlertLevel.LeakSuspect, eval.AlertLevel, "Startup warm-up followed by flat plateau must not trigger LeakSuspect.");
    }

    [TestMethod]
    public void MemoryBudgetPolicy_OscillatingSawtooth_BelowPositiveStepRatio_IsNotLeakSuspect()
    {
        var t0 = DateTimeOffset.UtcNow;
        long[] privs = { 200, 210, 205, 220, 212, 230, 220, 235 };
        var samples = privs.Select((p, i) => MakeSnapshot(t0.AddMinutes(i), p, managedMb: 40 + i)).ToArray();
        var eval = MemoryBudgetPolicy.Evaluate(samples);
        Assert.AreNotEqual(MemoryAlertLevel.LeakSuspect, eval.AlertLevel);
    }

    [TestMethod]
    public void MemoryBudgetPolicy_SystemUnderPressure_UsesMemoryLoadBytes()
    {
        var t0 = DateTimeOffset.UtcNow;
        const long gb = 1024L * 1024L * 1024L;

        var lowLoad = MakeSnapshot(t0, 250) with
        {
            TotalCommittedBytes = 15L * gb,
            TotalAvailableMemoryBytes = 16L * gb,
            HighMemoryLoadThresholdBytes = 14L * gb,
            MemoryLoadBytes = 8L * gb
        };
        Assert.AreEqual(MemoryAlertLevel.Healthy, MemoryBudgetPolicy.Evaluate(new[] { lowLoad }).AlertLevel);

        var highLoad = MakeSnapshot(t0, 250) with
        {
            TotalCommittedBytes = 250L * 1024L * 1024L,
            TotalAvailableMemoryBytes = 16L * gb,
            HighMemoryLoadThresholdBytes = 14L * gb,
            MemoryLoadBytes = 15L * gb
        };
        Assert.AreEqual(MemoryAlertLevel.Critical, MemoryBudgetPolicy.Evaluate(new[] { highLoad }).AlertLevel);
        Assert.AreEqual(MemoryTrimTier.Deep, MemoryBudgetPolicy.Evaluate(new[] { highLoad }).RecommendedTrim);
    }

    [TestMethod]
    public void MemoryDiagnosticsService_HonorsIncludeChildProcessesFalse_AndTracksLohFrag()
    {
        int calls = 0;
        bool lastInclude = true;
        using var memDiag = new MemoryDiagnosticsService(
            ringCapacity: 4,
            enableAutoTrim: false,
            enableFileLogging: false,
            childProcessSampler: include =>
            {
                calls++;
                lastInclude = include;
                return include ? (3, 100L * 1024L * 1024L, 120L * 1024L * 1024L) : (0, 0, 0);
            });

        var snap = memDiag.CaptureSnapshot("NavTest", includeChildProcesses: false);
        Assert.AreEqual(1, calls);
        Assert.IsFalse(lastInclude);
        Assert.IsTrue(snap.LohFragmentedBytes >= 0);
        Assert.IsTrue(snap.MemoryLoadBytes >= 0);
    }

    [TestMethod]
    public void MemoryBudgetPolicy_CooldownPreventsAutoTrimThrashing()
    {
        var eval = new MemoryPolicyEvaluation(MemoryAlertLevel.Elevated, MemoryTrimTier.Normal, 0, 0, 1, "test");
        var now = DateTimeOffset.UtcNow;
        Assert.IsFalse(MemoryBudgetPolicy.ShouldAutoTrim(eval, now, now.AddSeconds(-30), TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3)));
        Assert.IsTrue(MemoryBudgetPolicy.ShouldAutoTrim(eval, now, now.AddSeconds(-120), TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3)));
    }

    [TestMethod]
    public async Task MemoryDiagnosticsService_BoundsRingIsolatesFaultsAndBundlesReport()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumiere_memtest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string zipPath = Path.Combine(tempDir, "diag.zip");
        try
        {
            using var memDiag = new MemoryDiagnosticsService(
                logDirectory: tempDir,
                ringCapacity: 4,
                enableAutoTrim: false,
                enableFileLogging: true,
                childProcessSampler: _ => (2, 128L * 1024L * 1024L, 180L * 1024L * 1024L));

            using var okToken = memDiag.RegisterProvider("LumenTest", () => new MemorySubsystemStats("LumenTest", 8L * 1024L * 1024L, 1));
            using var badToken = memDiag.RegisterProvider("Broken", () => throw new InvalidOperationException("boom"));

            for (int i = 0; i < 6; i++)
            {
                memDiag.CaptureSnapshot($"Step{i}");
            }

            MemoryTrendReport trend = memDiag.GetTrendReport();
            Assert.AreEqual(4, trend.SampleCount, "Ring buffer must stay strictly bounded to ringCapacity.");
            Assert.AreEqual(8L * 1024L * 1024L, trend.EstimatedGpuBytes);
            Assert.AreEqual(2, trend.WebView2ProcessCount);

            var bundle = new DiagnosticsBundleService(settingsService: null, logDirectory: tempDir, memoryDiagnostics: memDiag);
            await bundle.ExportBundleAsync(zipPath, "1.0.1-test");

            Assert.IsTrue(File.Exists(zipPath));
            using var zip = ZipFile.OpenRead(zipPath);
            Assert.IsNotNull(zip.GetEntry("memory_report.json"), "Exported diagnostics ZIP must contain memory_report.json.");
            Assert.IsNotNull(zip.GetEntry("logs/memory_profile.log"), "Exported diagnostics ZIP must contain logs/memory_profile.log.");

            using var sr = new StreamReader(zip.GetEntry("memory_report.json")!.Open());
            string json = await sr.ReadToEndAsync();
            Assert.IsTrue(json.Contains("LumenTest"));
            Assert.IsFalse(json.Contains(tempDir, StringComparison.OrdinalIgnoreCase), "Report must not leak local paths.");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void MemoryTrimHelper_DispatchesTiersAndUnregistersCleanly()
    {
        MemoryTrimHelper.ClearCallbacksForTests();
        var seen = new List<MemoryTrimTier>();
        try
        {
            using (MemoryTrimHelper.RegisterTrimAction("TestAction", seen.Add))
            {
                MemoryTrimHelper.Trim(MemoryTrimTier.Light, forceGcIfElevated: false);
                MemoryTrimHelper.Trim(MemoryTrimTier.Normal, forceGcIfElevated: false);
                MemoryTrimHelper.Trim(MemoryTrimTier.Deep, forceGcIfElevated: false);
            }

            MemoryTrimHelper.Trim(MemoryTrimTier.Deep, forceGcIfElevated: false);
            CollectionAssert.AreEqual(
                new[] { MemoryTrimTier.Light, MemoryTrimTier.Normal, MemoryTrimTier.Deep },
                seen);
        }
        finally
        {
            MemoryTrimHelper.ClearCallbacksForTests();
        }
    }

    [TestMethod]
    public void StaticMemoryContracts_NoEmptyWorkingSet_SkillPresent_WebView2TargetLevelPaired()
    {
        string root = GetProjectRoot();
        string skillPath = Path.Combine(root, ".agents", "skills", "lumiere-memory-optimization", "SKILL.md");
        Assert.IsTrue(File.Exists(skillPath), "Persistent memory optimization skill must exist.");

        string trimCs = File.ReadAllText(Path.Combine(root, "Helpers", "MemoryTrimHelper.cs"));
        Assert.IsFalse(trimCs.Contains("psapi.dll"), "MemoryTrimHelper must not P/Invoke psapi!EmptyWorkingSet (Option A).");
        Assert.IsFalse(trimCs.Contains("extern bool EmptyWorkingSet"), "EmptyWorkingSet P/Invoke must be removed.");

        string helperCs = File.ReadAllText(Path.Combine(root, "Helpers", "StreamingWebViewHelper.cs"));
        Assert.IsTrue(helperCs.Contains("MemoryUsageTargetLevel"), "StreamingWebViewHelper must pair TrySuspendAsync with MemoryUsageTargetLevel.");

        foreach (string rel in new[]
        {
            Path.Combine("Controls", "TwitchEmbedPlayerControl.xaml.cs"),
            Path.Combine("Controls", "YouTubeEmbedPlayerControl.xaml.cs"),
            Path.Combine("Pages", "StreamingTwitchPage.xaml.cs")
        })
        {
            string text = File.ReadAllText(Path.Combine(root, rel));
            Assert.IsFalse(text.Contains(".TrySuspendAsync("), $"{rel} must route suspension through StreamingWebViewHelper.TrySuspendLowMemoryAsync.");
            bool usesSharedHelper = text.Contains("TrySuspendLowMemoryAsync") || text.Contains("StreamingWebViewHost");
            Assert.IsTrue(usesSharedHelper, $"{rel} must use shared WebView2 memory target helper.");
        }
    }
}
