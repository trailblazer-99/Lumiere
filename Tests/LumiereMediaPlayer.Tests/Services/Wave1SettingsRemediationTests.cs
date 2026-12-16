using System;
using System.IO;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Playback;
using LumiereMediaPlayer.Services.Search;
using LumiereMediaPlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class Wave1SettingsRemediationTests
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
    public void SearchHistory_RecordAndClear_EnforcesBoundDeduplicatesAndRaisesEvents()
    {
        SearchHistoryService.ClearHistory();
        int changeEvents = 0;
        void Handler(object? _, EventArgs __) => changeEvents++;
        SearchHistoryService.HistoryChanged += Handler;

        try
        {
            SearchHistoryService.RecordQuery(null);
            SearchHistoryService.RecordQuery(" ");
            SearchHistoryService.RecordQuery("a");
            Assert.AreEqual(0, SearchHistoryService.GetRecentQueries().Count);

            for (int i = 1; i <= 18; i++)
            {
                SearchHistoryService.RecordQuery($"Query {i:D2}");
            }

            var items = SearchHistoryService.GetRecentQueries();
            Assert.AreEqual(15, items.Count);
            Assert.AreEqual("Query 18", items[0]);
            Assert.AreEqual("Query 04", items[^1]);

            SearchHistoryService.RecordQuery("  query 05  ");
            items = SearchHistoryService.GetRecentQueries();
            Assert.AreEqual(15, items.Count);
            Assert.AreEqual("query 05", items[0]);

            SearchHistoryService.ClearHistory();
            Assert.AreEqual(0, SearchHistoryService.GetRecentQueries().Count);
            Assert.IsTrue(changeEvents >= 17);
        }
        finally
        {
            SearchHistoryService.HistoryChanged -= Handler;
            SearchHistoryService.ClearHistory();
        }
    }

    [TestMethod]
    public void CaptionState_ResolveCaptionTrackIndex_RespectsManualOverridesAndDefaults()
    {
        Assert.AreEqual(-1, AccessibilityHelper.ResolveCaptionTrackIndex(true, 0, false, -1));
        Assert.AreEqual(0, AccessibilityHelper.ResolveCaptionTrackIndex(true, 2, false, -1));
        Assert.AreEqual(-1, AccessibilityHelper.ResolveCaptionTrackIndex(false, 2, false, -1));

        // Manual Off override wins over CaptionsAlwaysOn = true
        Assert.AreEqual(-1, AccessibilityHelper.ResolveCaptionTrackIndex(true, 2, true, -1));

        // Manual track selection wins over CaptionsAlwaysOn = false
        Assert.AreEqual(1, AccessibilityHelper.ResolveCaptionTrackIndex(false, 3, true, 1));

        // Out-of-bounds manual index falls back to -1
        Assert.AreEqual(-1, AccessibilityHelper.ResolveCaptionTrackIndex(true, 2, true, 5));
    }

    [TestMethod]
    public void PlaybackChapterService_InferSubtitleLanguage_ExtractsIsoCodeAndFallsBack()
    {
        Assert.AreEqual("en", PlaybackChapterService.InferSubtitleLanguage("Inception.en", "Inception"));
        Assert.AreEqual("fr", PlaybackChapterService.InferSubtitleLanguage("Inception_fr", "Inception"));
        Assert.AreEqual("ja", PlaybackChapterService.InferSubtitleLanguage("Inception.cc.ja", "Inception"));
        Assert.AreEqual("en", PlaybackChapterService.InferSubtitleLanguage("Inception", "Inception"));
    }

    [TestMethod]
    public void ThemePreset_ApplyBuiltInPreset_DoesNotClobberCustomAccentAndRespectsActiveDeletionOptionB()
    {
        var appSettings = new AppSettings
        {
            AccentColor = AccentColorOption.Custom,
            CustomAccentColorHex = "#FF12AB34"
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(appSettings);
        var mockDisplay = new Mock<IDisplayManager>();
        mockDisplay.Setup(d => d.DisplayProfileSummary).Returns("Display (SDR)");

        using var vm = new SettingsViewModel(mockSettings.Object, mockDisplay.Object);

        var pristineLight = vm.ThemePresets.First(p => p.Name == "Pristine Light");
        vm.SelectedThemePreset = pristineLight;

        Assert.AreEqual(AccentColorOption.Blue, appSettings.AccentColor);
        Assert.AreEqual("#FF12AB34", appSettings.CustomAccentColorHex);
        Assert.IsFalse(vm.Appearance.IsCustomAccentExpanded);

        // Save custom preset A and preset B (preset B becomes active)
        var customA = vm.SaveCurrentAsPreset("Custom A");
        var customB = vm.SaveCurrentAsPreset("Custom B");
        Assert.IsNotNull(customA);
        Assert.IsNotNull(customB);
        Assert.AreEqual(customB.Id, vm.SelectedThemePreset?.Id);

        int presetsBeforeDuplicate = vm.ThemePresets.Count;
        // Saving with existing custom name updates in-place instead of duplicating
        var updatedCustomA = vm.SaveCurrentAsPreset("custom a");
        Assert.IsNotNull(updatedCustomA);
        Assert.AreEqual(customA.Id, updatedCustomA.Id);
        Assert.AreEqual(presetsBeforeDuplicate, vm.ThemePresets.Count);

        // Built-in preset name is disambiguated to avoid collision
        var builtInCollision = vm.SaveCurrentAsPreset("Pristine Light");
        Assert.IsNotNull(builtInCollision);
        Assert.AreEqual("Pristine Light (Custom)", builtInCollision.Name);
        vm.DeleteCustomPreset(builtInCollision);

        // Re-select customB then delete inactive customA -> customB stays active
        vm.SelectedThemePreset = customB;
        vm.DeleteCustomPreset(updatedCustomA);
        Assert.AreEqual(customB.Id, vm.SelectedThemePreset?.Id);

        // Deleting active customB resets to Windows 11 Fluent (Option B)
        vm.DeleteCustomPreset(customB);
        Assert.AreEqual("Windows 11 Fluent", vm.SelectedThemePreset?.Name);
    }

    [TestMethod]
    public void Wave1Invariants_BrushSafetyResetSeparationAndNoGlobalResourceMutation()
    {
        string root = ResolveRepoRoot();

        string mainWindowCode = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.IsTrue(mainWindowCode.Contains("!ReferenceEquals(defBrush, s_transparentNavBrush)", StringComparison.Ordinal));
        Assert.IsTrue(mainWindowCode.Contains("!ReferenceEquals(expBrush, s_transparentNavBrush)", StringComparison.Ordinal));

        string accessibilityCode = File.ReadAllText(Path.Combine(root, "Helpers", "AccessibilityHelper.cs"));
        Assert.IsFalse(accessibilityCode.Contains("Application.Current.Resources", StringComparison.Ordinal));

        string settingsServiceCode = File.ReadAllText(Path.Combine(root, "Services", "SettingsService.cs"));
        int resetStart = settingsServiceCode.IndexOf("public async System.Threading.Tasks.Task ResetPlaybackHistoryAndCacheAsync()", StringComparison.Ordinal);
        Assert.IsTrue(resetStart >= 0);
        int resetEnd = settingsServiceCode.IndexOf("// ── Helper methods", resetStart, StringComparison.Ordinal);
        string resetBlock = settingsServiceCode.Substring(resetStart, resetEnd - resetStart);
        Assert.IsFalse(resetBlock.Contains("MediaLibraryService.ClearLibrary()", StringComparison.Ordinal));
        Assert.IsTrue(resetBlock.Contains("LastPlayedTrackId", StringComparison.Ordinal));
    }
}
