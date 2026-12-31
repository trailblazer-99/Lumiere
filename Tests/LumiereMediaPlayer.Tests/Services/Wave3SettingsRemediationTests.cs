using System;
using System.IO;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class Wave3SettingsRemediationTests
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
    public void HighContrast_AccentAndOnAccentColors_PreserveReadableContrast()
    {
        var darkAccent = AccessibilityHelper.ResolveHighContrastAccentColor(isDark: true);
        var darkOnAccent = AccessibilityHelper.ResolveHighContrastOnAccentColor(isDark: true);
        Assert.AreEqual(255, darkAccent.R);
        Assert.AreEqual(255, darkAccent.G);
        Assert.AreEqual(0, darkAccent.B);
        Assert.AreEqual(0, darkOnAccent.R);
        Assert.AreEqual(0, darkOnAccent.G);
        Assert.AreEqual(0, darkOnAccent.B);

        var lightAccent = AccessibilityHelper.ResolveHighContrastAccentColor(isDark: false);
        var lightOnAccent = AccessibilityHelper.ResolveHighContrastOnAccentColor(isDark: false);
        Assert.AreEqual(0, lightAccent.R);
        Assert.AreEqual(90, lightAccent.G);
        Assert.AreEqual(158, lightAccent.B);
        Assert.AreEqual(255, lightOnAccent.R);
        Assert.AreEqual(255, lightOnAccent.G);
        Assert.AreEqual(255, lightOnAccent.B);

        Assert.IsFalse(AccessibilityHelper.ShouldOverrideAccentWithColorBlind(highContrastMode: true));
        Assert.IsTrue(AccessibilityHelper.ShouldOverrideAccentWithColorBlind(highContrastMode: false));
    }

    [TestMethod]
    public void FocusVisual_LightDarkAndHighContrastColors_AvoidWhiteOnLight()
    {
        var (lightPrimary, lightSecondary) = AccessibilityHelper.ResolveFocusVisualColors(highContrastMode: false, isDark: false);
        Assert.AreEqual(0, lightSecondary.R);
        Assert.AreEqual(0, lightSecondary.G);
        Assert.AreEqual(0, lightSecondary.B);
        Assert.IsTrue(lightPrimary.R > 180 && lightPrimary.B == 0);

        var (darkPrimary, darkSecondary) = AccessibilityHelper.ResolveFocusVisualColors(highContrastMode: false, isDark: true);
        Assert.AreEqual(255, darkSecondary.R);
        Assert.AreEqual(255, darkSecondary.G);
        Assert.AreEqual(255, darkSecondary.B);
        Assert.AreEqual(255, darkPrimary.R);
        Assert.AreEqual(140, darkPrimary.G);

        var (hcDarkPrimary, hcDarkSecondary) = AccessibilityHelper.ResolveFocusVisualColors(highContrastMode: true, isDark: true);
        Assert.AreEqual(255, hcDarkPrimary.R);
        Assert.AreEqual(255, hcDarkPrimary.G);
        Assert.AreEqual(0, hcDarkPrimary.B);
        Assert.AreEqual(0, hcDarkSecondary.R);
    }

    [TestMethod]
    public void FontIconScale_IsCappedAt125Percent()
    {
        Assert.AreEqual(1.0, AccessibilityHelper.ResolveFontIconScale(double.NaN), 1e-6);
        Assert.AreEqual(1.0, AccessibilityHelper.ResolveFontIconScale(0.75), 1e-6);
        Assert.AreEqual(1.15, AccessibilityHelper.ResolveFontIconScale(1.15), 1e-6);
        Assert.AreEqual(1.25, AccessibilityHelper.ResolveFontIconScale(1.5), 1e-6);
        Assert.AreEqual(1.25, AccessibilityHelper.ResolveFontIconScale(2.0), 1e-6);
    }

    [TestMethod]
    public void ShouldWalkTreeForAccessibility_SkipsDefaultStandardBaseline()
    {
        var defaults = new AppSettings();
        Assert.IsFalse(AccessibilityHelper.ShouldWalkTreeForAccessibility(defaults, effectiveReduceMotion: false));

        Assert.IsTrue(AccessibilityHelper.ShouldWalkTreeForAccessibility(defaults, effectiveReduceMotion: true));

        var customThickness = new AppSettings { FocusIndicatorThickness = 4 };
        Assert.IsTrue(AccessibilityHelper.ShouldWalkTreeForAccessibility(customThickness, effectiveReduceMotion: false));

        var scaled = new AppSettings { TextScale = 1.5 };
        Assert.IsTrue(AccessibilityHelper.ShouldWalkTreeForAccessibility(scaled, effectiveReduceMotion: false));

        var largeTargets = new AppSettings { LargerClickTargets = true };
        Assert.IsTrue(AccessibilityHelper.ShouldWalkTreeForAccessibility(largeTargets, effectiveReduceMotion: false));

        var sr = new AppSettings { ScreenReaderOptimization = true };
        Assert.IsTrue(AccessibilityHelper.ShouldWalkTreeForAccessibility(sr, effectiveReduceMotion: false));
    }

    [TestMethod]
    public void WindowsCaptionHelper_DefaultResetClearsStaleValuesAndBroadcastsClosedCaptioning()
    {
        Assert.IsTrue(WindowsCaptionHelper.ShouldDeleteCaptionPropertyValue(null));
        Assert.IsFalse(WindowsCaptionHelper.ShouldDeleteCaptionPropertyValue(0xFFFFFF));

        var root = ResolveRepoRoot();
        var captionHelperSrc = File.ReadAllText(Path.Combine(root, "Helpers", "WindowsCaptionHelper.cs"));
        StringAssert.Contains(captionHelperSrc, "DeleteValue(dstProp, throwOnMissingValue: false)");
        StringAssert.Contains(captionHelperSrc, "\"ClosedCaptioning\"");
        StringAssert.Contains(captionHelperSrc, "Task.Run(BroadcastCaptionSettingChange)");
        StringAssert.Contains(captionHelperSrc, "NotifyCaptionStyleChanged();");
    }

    [TestMethod]
    public void WindowsCaptionHelper_ResolvesAllStyleEnums_AndOverlayAppliesLive()
    {
        Assert.AreEqual(((byte)255, (byte)255, (byte)255), WindowsCaptionHelper.ResolveCaptionColor(1, isForeground: true));
        Assert.AreEqual(((byte)0, (byte)0, (byte)0), WindowsCaptionHelper.ResolveCaptionColor(2, isForeground: false));
        Assert.AreEqual(((byte)255, (byte)255, (byte)0), WindowsCaptionHelper.ResolveCaptionColor(6, isForeground: true));
        Assert.AreEqual(((byte)0, (byte)0, (byte)255), WindowsCaptionHelper.ResolveCaptionColor(5, isForeground: false));
        Assert.AreEqual(((byte)255, (byte)255, (byte)255), WindowsCaptionHelper.ResolveCaptionColor(0, isForeground: true));
        Assert.AreEqual(((byte)0, (byte)0, (byte)0), WindowsCaptionHelper.ResolveCaptionColor(0, isForeground: false));

        Assert.AreEqual(1.0, WindowsCaptionHelper.ResolveCaptionOpacity(1, 0.75), 1e-6);
        Assert.AreEqual(0.75, WindowsCaptionHelper.ResolveCaptionOpacity(2, 1.0), 1e-6);
        Assert.AreEqual(0.25, WindowsCaptionHelper.ResolveCaptionOpacity(3, 1.0), 1e-6);
        Assert.AreEqual(0.0, WindowsCaptionHelper.ResolveCaptionOpacity(4, 1.0), 1e-6);
        Assert.AreEqual(0.75, WindowsCaptionHelper.ResolveCaptionOpacity(0, 0.75), 1e-6);

        Assert.AreEqual(0.5, WindowsCaptionHelper.ResolveCaptionSizeScale(1), 1e-6);
        Assert.AreEqual(1.0, WindowsCaptionHelper.ResolveCaptionSizeScale(2), 1e-6);
        Assert.AreEqual(1.5, WindowsCaptionHelper.ResolveCaptionSizeScale(3), 1e-6);
        Assert.AreEqual(2.0, WindowsCaptionHelper.ResolveCaptionSizeScale(4), 1e-6);

        Assert.AreEqual("Courier New", WindowsCaptionHelper.ResolveCaptionFontFamily(1));
        Assert.AreEqual("Segoe UI", WindowsCaptionHelper.ResolveCaptionFontFamily(4));
        Assert.AreEqual("Segoe Script", WindowsCaptionHelper.ResolveCaptionFontFamily(6));
        Assert.IsTrue(WindowsCaptionHelper.IsSmallCapsFontStyle(7));
        Assert.IsFalse(WindowsCaptionHelper.IsSmallCapsFontStyle(4));

        var root = ResolveRepoRoot();
        string overlaySrc = File.ReadAllText(Path.Combine(root, "Controls", "FrameServerSubtitleOverlay.cs"));
        StringAssert.Contains(overlaySrc, "WindowsCaptionHelper.GetCurrentCaptionStyle()");
        StringAssert.Contains(overlaySrc, "ApplyCaptionStyle()");
    }

    [TestMethod]
    public void GeneralSettingsViewModel_DisposeFlushesPendingTextScaleAndFocusSaves()
    {
        var settings = new AppSettings();
        var mockService = new Mock<ISettingsService>();
        mockService.SetupGet(s => s.Current).Returns(settings);

        var vm = new GeneralSettingsViewModel(mockService.Object);
        vm.TextScale = 1.35;
        vm.FocusIndicatorThickness = 4;
        vm.VisualNotificationsForSound = true;
        vm.Dispose();

        Assert.AreEqual(1.35, settings.TextScale, 1e-6);
        Assert.AreEqual(4, settings.FocusIndicatorThickness);
        Assert.IsTrue(settings.VisualNotificationsForSound);
        mockService.Verify(s => s.Save(), Times.AtLeastOnce);
    }

    [TestMethod]
    public void Wave3_AccessibilityAndReduceMotionGuards_AreWiredCleanlyAcrossTargets()
    {
        var root = ResolveRepoRoot();

        var accessSrc = File.ReadAllText(Path.Combine(root, "Helpers", "AccessibilityHelper.cs"));
        StringAssert.Contains(accessSrc, "if (element is TextBlock ||",
            "ScreenReaderOptimization must immediately skip live TextBlock elements in ImproveAutomationName.");
        StringAssert.Contains(accessSrc, "InjectedAutomationNames");
        StringAssert.Contains(accessSrc, "ApplyLumenRefractionPreferenceAsync");
        StringAssert.Contains(accessSrc, "MenuFlyoutItemBase");

        var settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));
        StringAssert.Contains(settingsXaml, "IsEnabled=\"{x:Bind ViewModel.KeyboardNavigationHighlight, Mode=OneWay}\"");
        StringAssert.Contains(settingsXaml, "MinWidth=\"42\"");
        StringAssert.Contains(settingsXaml, "MinWidth=\"36\"");

        string[] transitionGuardedPages =
        [
            Path.Combine("Pages", "StreamingMoviesPage.xaml.cs"),
            Path.Combine("Pages", "StreamingTvShowsPage.xaml.cs"),
            Path.Combine("Pages", "StreamingMusicPage.xaml.cs"),
            Path.Combine("Pages", "StreamingMusicDetailsPage.xaml.cs")
        ];
        foreach (var relPath in transitionGuardedPages)
        {
            var src = File.ReadAllText(Path.Combine(root, relPath));
            Assert.IsFalse(src.Contains("new DrillInNavigationTransitionInfo()", StringComparison.Ordinal),
                $"{relPath} must route detail transitions through ThemeHelper.GetDetailNavigationTransition().");
        }

        var playbackSrc = File.ReadAllText(Path.Combine(root, "Services", "PlaybackSession.cs"));
        StringAssert.Contains(playbackSrc, "SoundCueKind.Playback");
        StringAssert.Contains(playbackSrc, "SoundCueKind.Error");
        StringAssert.Contains(playbackSrc, "SoundCueKind.Muted");
        StringAssert.Contains(playbackSrc, "SoundCueKind.SleepTimer");
    }

    [TestMethod]
    public void MediaPlayerStyles_DefinesFocusVisualThicknessesWithoutDuplicatesAcrossAllThemes()
    {
        var root = ResolveRepoRoot();
        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(root, "Styles", "MediaPlayerStyles.xaml"));
        var xNs = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var rootElem = doc.Root!;

        // Check root-level keys have no duplicates and include FocusVisual*Thickness
        var rootKeys = rootElem.Elements()
            .Select(e => e.Attribute(xNs + "Key")?.Value)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToList();
        Assert.AreEqual(rootKeys.Count, rootKeys.Distinct(StringComparer.Ordinal).Count(),
            "MediaPlayerStyles.xaml root ResourceDictionary must not contain duplicate x:Key entries.");
        CollectionAssert.Contains(rootKeys, "FocusVisualPrimaryThickness");
        CollectionAssert.Contains(rootKeys, "FocusVisualSecondaryThickness");

        var themeDicts = rootElem.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary.ThemeDictionaries")?
            .Elements()
            .Where(e => e.Name.LocalName == "ResourceDictionary")
            .ToList();
        Assert.IsNotNull(themeDicts);
        Assert.IsTrue(themeDicts.Count >= 4);

        foreach (var dict in themeDicts)
        {
            string themeKey = dict.Attribute(xNs + "Key")?.Value ?? "(unknown)";
            var keys = dict.Elements()
                .Select(e => e.Attribute(xNs + "Key")?.Value)
                .Where(k => !string.IsNullOrEmpty(k))
                .ToList();
            Assert.AreEqual(keys.Count, keys.Distinct(StringComparer.Ordinal).Count(),
                $"ThemeDictionary '{themeKey}' in MediaPlayerStyles.xaml must not contain duplicate x:Key entries.");
            Assert.IsTrue(keys.Contains("FocusVisualPrimaryThickness"),
                $"ThemeDictionary '{themeKey}' must define FocusVisualPrimaryThickness.");
            Assert.IsTrue(keys.Contains("FocusVisualSecondaryThickness"),
                $"ThemeDictionary '{themeKey}' must define FocusVisualSecondaryThickness.");
        }
    }

    [TestMethod]
    public void SettingsPage_PreventsComboBoxShrinkAndCenteringDriftAcrossAllOptions()
    {
        var root = ResolveRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));
        var cs = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml.cs"));
        var comboHelperCs = File.ReadAllText(Path.Combine(root, "Helpers", "ComboBoxHelper.cs"));

        StringAssert.Contains(xaml, "x:Name=\"PageContent\" Margin=\"32,0,32,24\" Spacing=\"24\" MaxWidth=\"1040\" HorizontalAlignment=\"Center\"");
        Assert.IsFalse(xaml.Contains("x:Name=\"PageContent\" Margin=\"32,0,32,24\" Spacing=\"24\" MaxWidth=\"1040\" HorizontalAlignment=\"Stretch\""),
            "PageContent must not use HorizontalAlignment=\"Stretch\" with MaxWidth=\"1040\" inside PageScrollViewer.");
        StringAssert.Contains(xaml, "MinWidth=\"240\" VerticalAlignment=\"Center\"\r\n                                  SelectedIndex=\"{x:Bind ViewModel.SelectedCardOrientationIndex");
        StringAssert.Contains(xaml, "Grid.Column=\"2\" MinWidth=\"210\" VerticalAlignment=\"Center\" SelectedIndex=\"{x:Bind ViewModel.SelectedColorBlindModeIndex");
        StringAssert.Contains(xaml, "Grid.Column=\"2\" MinWidth=\"195\" VerticalAlignment=\"Center\" SelectedIndex=\"{x:Bind ViewModel.SelectedHdrModeIndex");
        StringAssert.Contains(xaml, "Grid.Column=\"2\" MinWidth=\"210\" VerticalAlignment=\"Center\" SelectedIndex=\"{x:Bind ViewModel.SelectedToneMappingModeIndex");
        StringAssert.Contains(xaml, "Grid.Column=\"1\" MinWidth=\"250\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" SelectedIndex=\"{x:Bind ViewModel.SelectedStudioCanvasIndex");

        StringAssert.Contains(cs, "private void UpdatePageContentWidth()");
        StringAssert.Contains(cs, "PageScrollViewer.SizeChanged += OnPageScrollViewerSizeChanged;");
        StringAssert.Contains(cs, "FrameworkElement.MarginProperty");

        StringAssert.Contains(comboHelperCs, "LockComboBoxWidthWhileOpen(cb);");
        StringAssert.Contains(comboHelperCs, "RestoreComboBoxWidthOnClose(cb);");
        StringAssert.Contains(comboHelperCs, "comboBox.Resources[\"ComboBoxDropDownBackground\"] = bgBrush;");
        StringAssert.Contains(comboHelperCs, "comboBox.Resources[\"ComboBoxDropDownBorderBrush\"] = borderBrush;");
        StringAssert.Contains(comboHelperCs, "new System.Numerics.Vector3(0, 0, 16)");
    }

    [TestMethod]
    public void LightFluentContrast_TokensAndBrushesAreReinforcedAcrossPopupsAndControls()
    {
        var root = ResolveRepoRoot();
        var backdropMgrCs = File.ReadAllText(Path.Combine(root, "Services", "Theme", "WindowBackdropManager.cs"));
        var themeHelperCs = File.ReadAllText(Path.Combine(root, "Helpers", "ThemeHelper.cs"));
        var stylesXaml = File.ReadAllText(Path.Combine(root, "Styles", "MediaPlayerStyles.xaml"));

        StringAssert.Contains(backdropMgrCs, "Microsoft.UI.ColorHelper.FromArgb(128, 255, 255, 255)");
        StringAssert.Contains(backdropMgrCs, "Microsoft.UI.ColorHelper.FromArgb(179, 255, 255, 255)");
        StringAssert.Contains(backdropMgrCs, "SetScopedBrush(\"ComboBoxItemBackgroundSelected\"");
        StringAssert.Contains(backdropMgrCs, "SetScopedBrush(\"ComboBoxItemBackgroundPointerOver\"");
        StringAssert.Contains(themeHelperCs, "TintOpacity = isLight ? 0.90 : 0.72");
        StringAssert.Contains(themeHelperCs, "AppThemeBackdrop.Fluent => (byte)(isLight ? 46 : 32)");
        StringAssert.Contains(stylesXaml, "<SolidColorBrush x:Key=\"ComboBoxDropDownBorderBrush\" Color=\"#2C000000\" />");
        StringAssert.Contains(stylesXaml, "<SolidColorBrush x:Key=\"ComboBoxItemBackgroundSelected\" Color=\"#12000000\" />");
    }
}
