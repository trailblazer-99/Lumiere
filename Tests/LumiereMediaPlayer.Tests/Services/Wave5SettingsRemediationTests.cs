using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class Wave5SettingsRemediationTests
{
    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Could not locate repository root.");
        return dir.FullName;
    }

    [TestMethod]
    public void UpdateService_FormatDisplayVersion_AndAutoCheckCooldown_WorkCleanly()
    {
        Assert.AreEqual("1.0.1", UpdateService.FormatDisplayVersion(new Version(1, 0, 1, 0)));
        Assert.AreEqual("1.0.1.143", UpdateService.FormatDisplayVersion(new Version(1, 0, 1, 143)));

        var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
        Assert.IsTrue(UpdateService.ShouldRunScheduledAutoCheck(now, null));
        Assert.IsFalse(UpdateService.ShouldRunScheduledAutoCheck(now, now - TimeSpan.FromHours(11)));
        Assert.IsTrue(UpdateService.ShouldRunScheduledAutoCheck(now, now - TimeSpan.FromHours(13)));
    }

    [TestMethod]
    public void GeneralSettingsViewModel_HydratesLastCheckResult_AndHandlesOfflineFailureCleanly()
    {
        var previousLastCheck = UpdateService.LastCheckResult;
        try
        {
            UpdateService.LastCheckResult = new AppUpdateInfo
            {
                CheckSucceeded = true,
                IsUpdateAvailable = true,
                IsDevelopmentDevice = false,
                CurrentVersion = "1.0.1",
                LatestVersion = "1.0.2",
                ReleaseTitle = "HDR & Polish Update",
                ReleaseNotes = "- Fixed skip interval badges\n- Added release notes dialog",
                DownloadUri = "https://github.com/trailblazer-99/Lumiere/releases/download/v1.0.2/Lumiere.msixbundle"
            };

            var mockSettings = new Mock<ISettingsService>();
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());

            using var vm = new GeneralSettingsViewModel(mockSettings.Object);
            Assert.IsTrue(vm.IsUpdateAvailable);
            Assert.IsTrue(vm.HasReleaseNotes);
            Assert.IsTrue(vm.UpdateStatusText.Contains("v1.0.2", StringComparison.Ordinal));
            Assert.IsTrue(vm.CanCheckForUpdates);
            Assert.IsFalse(vm.CanCancelInstallUpdate);

            vm.ApplyUpdateInfo(new AppUpdateInfo
            {
                CheckSucceeded = false,
                IsDevelopmentDevice = false,
                CurrentVersion = "1.0.1",
                LatestVersion = string.Empty,
                StatusMessage = string.Empty
            });

            Assert.IsFalse(vm.IsUpdateAvailable);
            Assert.IsFalse(vm.IsNoUpdatesAvailable);
            Assert.IsTrue(vm.UpdateStatusText.Contains("Unable to reach update servers", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(vm.UpdateStatusText.Contains("v.", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            UpdateService.LastCheckResult = previousLastCheck;
        }
    }

    [TestMethod]
    public void HardwareDetection_MergeDirectXPreferenceValue_PreservesUnrelatedFlags()
    {
        Assert.AreEqual("GpuPreference=1;", HardwareDetectionService.MergeDirectXPreferenceValue(null, GpuPreference.PowerSaving));
        Assert.AreEqual("GpuPreference=2;", HardwareDetectionService.MergeDirectXPreferenceValue("GpuPreference=1;", GpuPreference.HighPerformance));
        Assert.IsNull(HardwareDetectionService.MergeDirectXPreferenceValue("GpuPreference=2;", GpuPreference.Auto));

        string? merged = HardwareDetectionService.MergeDirectXPreferenceValue("VRROptimizeEnable=1;GpuPreference=1;", GpuPreference.HighPerformance);
        Assert.AreEqual("GpuPreference=2;VRROptimizeEnable=1;", merged);

        string? resetAuto = HardwareDetectionService.MergeDirectXPreferenceValue(merged, GpuPreference.Auto);
        Assert.AreEqual("VRROptimizeEnable=1;", resetAuto);
    }

    [TestMethod]
    public void HdrToneMappingCoordinator_DescribeActiveVideoPipeline_ReportsIdleCurveSelection()
    {
        var mockDm = new Mock<IDisplayManager>();
        mockDm.Setup(d => d.IsHdrActive).Returns(false);
        mockDm.Setup(d => d.IsWcgActive).Returns(false);
        mockDm.Setup(d => d.IsHdrStreamingCapableOnly).Returns(false);
        mockDm.Setup(d => d.CanStreamHdr).Returns(false);
        mockDm.Setup(d => d.SdrWhiteLevelInNits).Returns(80f);

        var adaptiveSettings = new AppSettings { HdrMode = HdrMode.Auto, ToneMappingMode = ToneMappingMode.DisplayAdaptive };
        string adaptiveDesc = HdrToneMappingCoordinator.DescribeActiveVideoPipeline(adaptiveSettings, mockDm.Object, hdrPipeline: null);
        Assert.IsTrue(adaptiveDesc.StartsWith("Native •", StringComparison.Ordinal), $"Expected Native prefix, got: {adaptiveDesc}");
        Assert.IsFalse(adaptiveDesc.Contains("MPO", StringComparison.OrdinalIgnoreCase), $"Unexpected MPO label: {adaptiveDesc}");
        Assert.IsFalse(adaptiveDesc.Contains("when HDR plays", StringComparison.OrdinalIgnoreCase));

        var bt2408Settings = new AppSettings { HdrMode = HdrMode.Auto, ToneMappingMode = ToneMappingMode.Bt2408 };
        string bt2408Desc = HdrToneMappingCoordinator.DescribeActiveVideoPipeline(bt2408Settings, mockDm.Object, hdrPipeline: null);
        Assert.IsTrue(bt2408Desc.Contains("BT.2408 when HDR plays", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SkipIntervalHelper_FormatsDefaultsAndCustomIntervalsConsistently()
    {
        Assert.AreEqual("\uED3C", SkipIntervalHelper.GetSkipBackGlyph(10));
        Assert.IsNull(SkipIntervalHelper.GetSkipBadgeText(10, isForward: false));
        Assert.AreEqual("\uE7A7", SkipIntervalHelper.GetSkipBackGlyph(15));
        Assert.AreEqual("15", SkipIntervalHelper.GetSkipBadgeText(15, isForward: false));
        Assert.AreEqual("Skip back 15 seconds (Ctrl+Left)", SkipIntervalHelper.FormatSkipBackToolTip(15));
        Assert.AreEqual("Seek 15 seconds back", SkipIntervalHelper.FormatMiniBackAutomationName(15));

        Assert.AreEqual("\uED3D", SkipIntervalHelper.GetSkipForwardGlyph(30));
        Assert.IsNull(SkipIntervalHelper.GetSkipBadgeText(30, isForward: true));
        Assert.AreEqual("\uE7A6", SkipIntervalHelper.GetSkipForwardGlyph(45));
        Assert.AreEqual("45", SkipIntervalHelper.GetSkipBadgeText(45, isForward: true));
        Assert.AreEqual("Skip forward 45 seconds (Ctrl+Right)", SkipIntervalHelper.FormatSkipForwardToolTip(45));
        Assert.AreEqual("Seek 45s forward", SkipIntervalHelper.FormatMiniForwardToolTip(45));
    }

    [TestMethod]
    public void MainWindowAndTransportBar_RoutePipAndCompactOverlayThroughSkipIntervalHelper()
    {
        string root = ResolveRepoRoot();
        string mainWindowCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string transportBarCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.xaml.cs"));

        Assert.IsTrue(mainWindowCs.Contains("SkipIntervalHelper.GetConfiguredBackwardSeconds()", StringComparison.Ordinal));
        Assert.IsTrue(mainWindowCs.Contains("SkipIntervalHelper.GetConfiguredForwardSeconds()", StringComparison.Ordinal));
        Assert.IsFalse(mainWindowCs.Contains("PositionSeconds - 10.0", StringComparison.Ordinal));
        Assert.IsFalse(mainWindowCs.Contains("PositionSeconds + 10.0", StringComparison.Ordinal));
        Assert.IsTrue(transportBarCs.Contains("RefreshSkipIntervalVisuals()", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SettingsPageAndCsproj_IncludeLicenseShortcutsAttributionAndWrappingPolish()
    {
        string root = ResolveRepoRoot();
        string csproj = File.ReadAllText(Path.Combine(root, "LumiereMediaPlayer.csproj"));
        string settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));
        string settingsCs = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml.cs"));

        Assert.IsTrue(File.Exists(Path.Combine(root, "LICENSE")));
        Assert.IsTrue(csproj.Contains("<Content Include=\"LICENSE\" />", StringComparison.Ordinal));

        Assert.IsTrue(settingsXaml.Contains("Text=\"Ctrl + R\"", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("Text=\"Ctrl + A\"", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("Text=\"Delete\"", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("Focus Settings search (on Settings page)", StringComparison.Ordinal));

        Assert.IsTrue(settingsXaml.Contains("TMDB", StringComparison.Ordinal) &&
                      settingsXaml.Contains("Watchmode", StringComparison.Ordinal) &&
                      settingsXaml.Contains("MusicBrainz", StringComparison.Ordinal) &&
                      settingsXaml.Contains("LRCLIB", StringComparison.Ordinal) &&
                      settingsXaml.Contains("ESPN", StringComparison.Ordinal) &&
                      settingsXaml.Contains("OpenStreetMap", StringComparison.Ordinal));

        Assert.IsTrue(settingsXaml.Contains("IsEnabled=\"{x:Bind ViewModel.IsDualGpuDetected, Mode=OneWay}\"", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("OnCopyVersionInfoClick", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("OnShowOpenSourceLicensesClick", StringComparison.Ordinal));
        Assert.IsTrue(settingsXaml.Contains("CancelInstallUpdateCommand", StringComparison.Ordinal));
        Assert.IsFalse(Regex.IsMatch(settingsXaml, @"<HyperlinkButton[^>]*MinHeight=""0"""));

        Assert.IsTrue(settingsCs.Contains("OnCopyVersionInfoClick", StringComparison.Ordinal));
        Assert.IsTrue(settingsCs.Contains("OnShowOpenSourceLicensesClick", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SettingsViewModel_NotifiesCanInstallAndCheckProperties_WhenUpdateStateChanges()
    {
        var previousLastCheck = UpdateService.LastCheckResult;
        try
        {
            UpdateService.LastCheckResult = null;
            var mockSettings = new Mock<ISettingsService>();
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());
            var mockDisplay = new Mock<IDisplayManager>();
            mockDisplay.Setup(d => d.DisplayProfileSummary).Returns("Display (SDR)");

            using var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);
            var changed = new List<string>();
            vm.PropertyChanged += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.PropertyName))
                {
                    changed.Add(e.PropertyName);
                }
            };

            Assert.IsFalse(vm.CanInstallUpdate);
            Assert.IsTrue(vm.CanCheckForUpdates);
            Assert.IsFalse(vm.CanCancelInstallUpdate);

            vm.IsCheckingForUpdates = true;
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCheckForUpdates)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanInstallUpdate)));
            Assert.IsFalse(vm.CanCheckForUpdates);
            Assert.IsFalse(vm.CanInstallUpdate);

            changed.Clear();
            vm.ApplyUpdateInfo(new AppUpdateInfo
            {
                CheckSucceeded = true,
                IsUpdateAvailable = true,
                IsDevelopmentDevice = false,
                CurrentVersion = "1.0.1",
                LatestVersion = "1.0.2",
                ReleaseNotes = "Bug fixes",
                DownloadUri = "https://github.com/trailblazer-99/Lumiere/releases/download/v1.0.2/Lumiere.msixbundle"
            });
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.IsUpdateAvailable)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanInstallUpdate)));
            Assert.IsFalse(vm.CanInstallUpdate, "Must remain disabled while check is still finalizing.");

            changed.Clear();
            vm.IsCheckingForUpdates = false;
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCheckForUpdates)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanInstallUpdate)));
            Assert.IsTrue(vm.CanCheckForUpdates);
            Assert.IsTrue(vm.CanInstallUpdate, "Update button must become enabled once check finishes with an update available.");

            changed.Clear();
            vm.IsInstallingUpdate = true;
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCheckForUpdates)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanInstallUpdate)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCancelInstallUpdate)));
            Assert.IsFalse(vm.CanCheckForUpdates);
            Assert.IsFalse(vm.CanInstallUpdate);
            Assert.IsTrue(vm.CanCancelInstallUpdate);

            changed.Clear();
            vm.IsInstallingUpdate = false;
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCheckForUpdates)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanInstallUpdate)));
            Assert.IsTrue(changed.Contains(nameof(SettingsViewModel.CanCancelInstallUpdate)));
            Assert.IsTrue(vm.CanCheckForUpdates);
            Assert.IsTrue(vm.CanInstallUpdate);
            Assert.IsFalse(vm.CanCancelInstallUpdate);
        }
        finally
        {
            UpdateService.LastCheckResult = previousLastCheck;
        }
    }
}
