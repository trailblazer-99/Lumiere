using System;
using System.IO;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class ThemeIsolationTests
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
    public void ThemeSurfaceSnapshot_IsolatesAllWindowedAndFullscreenCombinations()
    {
        var backdrops = Enum.GetValues<AppThemeBackdrop>();
        var lightStates = new[] { true, false };
        var fsSchemes = Enum.GetValues<FullscreenControlsScheme>();
        var fsStates = new[] { false, true };
        var hcStates = new[] { false, true };

        int verifiedCount = 0;
        foreach (var backdrop in backdrops)
        {
            foreach (bool isLight in lightStates)
            {
                foreach (var fsScheme in fsSchemes)
                {
                    foreach (bool isFs in fsStates)
                    {
                        foreach (bool isHc in hcStates)
                        {
                            var snap = new ThemeSurfaceSnapshot(
                                backdrop,
                                LumenBackgroundMode.Acrylic,
                                isLight,
                                fsScheme,
                                isFs,
                                isHc);

                            bool expectedWindowedLumen = !isHc && backdrop == AppThemeBackdrop.Lumen;
                            bool expectedFsLumen = !isHc && isFs && fsScheme == FullscreenControlsScheme.Lumen;

                            Assert.AreEqual(expectedWindowedLumen, snap.IsWindowedLumenChromeActive,
                                $"Windowed Lumen mismatch for ({backdrop}, light={isLight}, {fsScheme}, fs={isFs}, hc={isHc}).");
                            Assert.AreEqual(expectedFsLumen, snap.IsFullscreenLumenActive,
                                $"Fullscreen Lumen mismatch for ({backdrop}, light={isLight}, {fsScheme}, fs={isFs}, hc={isHc}).");
                            Assert.AreEqual(expectedWindowedLumen, snap.IsLumenActiveForSurface(isFullscreenSurface: false));
                            Assert.AreEqual(expectedFsLumen, snap.IsLumenActiveForSurface(isFullscreenSurface: true));

                            // Fullscreen overlay surfaces must never use the Light windowed text palette.
                            Assert.IsFalse(snap.ShouldUseLightTextPalette(isFullscreenSurface: true));
                            Assert.AreEqual(isLight, snap.ShouldUseLightTextPalette(isFullscreenSurface: false));
                            verifiedCount++;
                        }
                    }
                }
            }
        }

        Assert.IsTrue(verifiedCount >= 128, $"Expected >= 128 theme combinations, verified {verifiedCount}.");
    }

    [TestMethod]
    public void ThemeIsolationContracts_RestoreBeforeApply_AndChromeLessExclusion_Verified()
    {
        var root = GetProjectRoot();
        string policyCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeChromePolicy.cs"));
        string stylerCs = File.ReadAllText(Path.Combine(root, "Helpers", "LumenAppTextStyler.cs"));
        string backdropMgr = File.ReadAllText(Path.Combine(root, "Services", "Theme", "WindowBackdropManager.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string themeCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        string comboCs = File.ReadAllText(Path.Combine(root, "Helpers", "ComboBoxHelper.cs"));
        string audioCs = File.ReadAllText(Path.Combine(root, "Controls", "TransportBar.AudioRouting.cs"));
        string queueCs = File.ReadAllText(Path.Combine(root, "Controls", "TvEpisodeQueueOverlay.xaml.cs"));

        // 1. Canonical policy protects CardButtonStyle, SubtleButtonStyle, and effective Transparent backgrounds.
        Assert.IsTrue(policyCs.Contains("\"CardButtonStyle\"") &&
                      policyCs.Contains("\"SubtleButtonStyle\"") &&
                      policyCs.Contains("\"TransportIconButtonStyle\"") &&
                      policyCs.Contains("\"CleanPlayPauseButtonStyle\"") &&
                      policyCs.Contains("\"FluentCarouselNavButtonStyle\"") &&
                      policyCs.Contains("ctrl.Background is SolidColorBrush scb && scb.Color.A == 0"),
            "ThemeChromePolicy must exclude card/subtle/custom buttons using effective Background, not ReadLocalValue.");
        Assert.IsFalse(stylerCs.Contains("ctrl.ReadLocalValue(Control.BackgroundProperty) is SolidColorBrush"),
            "LumenAppTextStyler must never rely on ReadLocalValue for Transparent style-setter detection.");

        // 2. WindowBackdropManager must reuse ThemeChromePolicy.IsChromeLessButton so cards never get boxed in any theme.
        Assert.IsTrue(backdropMgr.Contains("!Helpers.ThemeChromePolicy.IsChromeLessButton(btn)"),
            "WindowBackdropManager must skip CardButtonStyle/SubtleButtonStyle/transparent buttons in all themes.");

        // 3. Strict Restore-Before-Apply ordering in UpdateTheme, ApplyBackdrop, and RefreshMicaLiveSurfaces.
        int updateRestoreIdx = mainCs.IndexOf("Helpers.LumenAppTextStyler.RestoreAll();", mainCs.IndexOf("public void UpdateTheme()", StringComparison.Ordinal), StringComparison.Ordinal);
        int updateApplyIdx = mainCs.IndexOf("ApplyActiveSurfaceStylingToSubtree(RootGrid", mainCs.IndexOf("public void UpdateTheme()", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.IsTrue(updateRestoreIdx > 0 && updateApplyIdx > updateRestoreIdx,
            "UpdateTheme must call LumenAppTextStyler.RestoreAll() strictly BEFORE ApplyActiveSurfaceStylingToSubtree.");

        int applyBackdropPos = mainCs.IndexOf("public void ApplyBackdrop(", StringComparison.Ordinal);
        int applyRestoreIdx = mainCs.IndexOf("Helpers.LumenAppTextStyler.RestoreAll();", applyBackdropPos, StringComparison.Ordinal);
        int applySurfaceIdx = mainCs.IndexOf("WindowBackdropManager.ApplyActiveSurfaceStyling(RootGrid", applyBackdropPos, StringComparison.Ordinal);
        Assert.IsTrue(applyRestoreIdx > applyBackdropPos && applySurfaceIdx > applyRestoreIdx,
            "ApplyBackdrop must call LumenAppTextStyler.RestoreAll() strictly BEFORE WindowBackdropManager.ApplyActiveSurfaceStyling.");

        int refreshMicaPos = themeCs.IndexOf("private static void RefreshMicaLiveSurfaces(", StringComparison.Ordinal);
        int refreshRestoreIdx = themeCs.IndexOf("LumenAppTextStyler.RestoreAll();", refreshMicaPos, StringComparison.Ordinal);
        int refreshApplyIdx = themeCs.IndexOf("WindowBackdropManager.ApplyActiveSurfaceStyling(", refreshMicaPos, StringComparison.Ordinal);
        Assert.IsTrue(refreshRestoreIdx > refreshMicaPos && refreshApplyIdx > refreshRestoreIdx,
            "RefreshMicaLiveSurfaces must call LumenAppTextStyler.RestoreAll() strictly BEFORE ApplyActiveSurfaceStyling.");

        // 4. Fullscreen exit cleans up fullscreen Lumen chrome when returning to a non-Lumen windowed theme.
        int completeFsPos = mainCs.IndexOf("private void CompletePresentationTransition(", StringComparison.Ordinal);
        string completeFsSlice = mainCs.Substring(completeFsPos, Math.Min(1400, mainCs.Length - completeFsPos));
        Assert.IsTrue(completeFsSlice.Contains("steadyMode == PresentationMode.Windowed") &&
                      completeFsSlice.Contains("Helpers.LumenAppTextStyler.RestoreAll();") &&
                      completeFsSlice.Contains("Helpers.ComboBoxHelper.RefreshAllComboBoxes();"),
            "CompletePresentationTransition must restore non-Lumen windowed chrome on exit from fullscreen.");

        // 5. ComboBoxHelper and TvEpisodeQueueOverlay keep windowed vs fullscreen surfaces strictly isolated.
        Assert.IsTrue(
            comboCs.Contains("ThemeChromePolicy.ShouldStyleComboBoxWithLumen(comboBox, out bool isFullscreenCombo)") ||
            (comboCs.Contains("bool isFullscreenCombo = false;") &&
             comboCs.Contains("ThemeChromePolicy.ShouldStyleComboBoxWithLumen(comboBox, out isFullscreenCombo)")),
            "ComboBoxHelper must isolate fullscreen overlay ComboBoxes from background windowed non-Lumen pages.");
        Assert.IsTrue(queueCs.Contains("isFullscreenSurface: true") &&
                      queueCs.Contains("isFullscreenSurface: false") &&
                      queueCs.Contains("isFullscreen ? ThemeHelper.IsFullscreenLumenActive : backdrop == AppThemeBackdrop.Lumen"),
            "TvEpisodeQueueOverlay must isolate fullscreen and windowed Lumen styling.");

        // 6. FlyoutVolumeIcon uses theme ink and gates companion halo strictly on fullscreen video.
        Assert.IsTrue(audioCs.Contains("bool darkInk = ResolveButtonDarkInk(FlyoutVolumeButton);") &&
                      audioCs.Contains("if (_fsGlassLegibilityActive && VolumeFlyout?.IsOpen == true)"),
            "FlyoutVolumeIcon must use ResolveButtonDarkInk and gate ApplyIconMicroHalo on _fsGlassLegibilityActive.");

        // 7. AccessibilityHelper never mutates popup ResourceDictionaries or inserts boxed Thickness/bool structs.
        string a11yCs = File.ReadAllText(Path.Combine(root, "Helpers", "AccessibilityHelper.cs"));
        string desktopSvc = File.ReadAllText(Path.Combine(root, "Services", "Display", "LumenDesktopBackdropService.cs"));
        Assert.IsFalse(a11yCs.Contains("dictionary[\"FocusVisualPrimaryThickness\"]") ||
                       a11yCs.Contains("dictionary[\"FocusVisualSecondaryThickness\"]") ||
                       a11yCs.Contains("ApplyFocusResourcesToDictionary(popup.Resources"),
            "AccessibilityHelper must never write boxed Thickness structs or mutate popup presenter ResourceDictionaries.");
        Assert.IsTrue(desktopSvc.Contains("var dq = App.MainDispatcher;") &&
                      desktopSvc.Contains("!dq.HasThreadAccess"),
            "LumenDesktopBackdropService.RaiseBackdropUpdated must marshal onto App.MainDispatcher.");
    }
}
