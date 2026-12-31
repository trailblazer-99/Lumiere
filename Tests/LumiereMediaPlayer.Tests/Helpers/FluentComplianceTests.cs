using System;
using System.IO;
using LumiereMediaPlayer.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public sealed class FluentComplianceTests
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

    private static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Lin(byte c)
        {
            double s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return (0.2126 * Lin(r)) + (0.7152 * Lin(g)) + (0.0722 * Lin(b));
    }

    private static double Contrast(double l1, double l2)
        => (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);

    [TestMethod]
    public void TwitchUsernameColor_MeetsWcagAA_OnDarkAndLightChatSurfaces()
    {
        string[] inputs = ["#FFFF00", "#00FF00", "#00FFFF", "#1E90FF", "#9146FF", "#000000", "#FFFFFF", "#333333", "#FF4500", ""];
        double darkBg = RelativeLuminance(0x1E, 0x12, 0x33);
        double lightBg = RelativeLuminance(0xF0, 0xE7, 0xFF);

        foreach (string hex in inputs)
        {
            var (dr, dg, db) = TwitchUrlHelper.AdjustUsernameColorForTheme(hex, isDarkTheme: true);
            double darkRatio = Contrast(RelativeLuminance(dr, dg, db), darkBg);
            Assert.IsTrue(darkRatio >= 4.5, $"Dark mode contrast for '{hex}' was {darkRatio:F2}:1 (< 4.5:1).");

            var (lr, lg, lb) = TwitchUrlHelper.AdjustUsernameColorForTheme(hex, isDarkTheme: false);
            double lightRatio = Contrast(RelativeLuminance(lr, lg, lb), lightBg);
            Assert.IsTrue(lightRatio >= 4.5, $"Light mode contrast for '{hex}' was {lightRatio:F2}:1 (< 4.5:1).");
        }
    }

    [TestMethod]
    public void StreamingPages_ZeroForcedDarkLocks_AndZeroDependentPillAnimations()
    {
        string root = GetProjectRoot();
        foreach (string rel in new[]
        {
            Path.Combine("Pages", "StreamingTwitchPage.xaml"),
            Path.Combine("Pages", "StreamingYouTubePage.xaml"),
            Path.Combine("Controls", "TwitchChatPanel.xaml")
        })
        {
            string xaml = File.ReadAllText(Path.Combine(root, rel));
            Assert.IsFalse(xaml.Contains("RequestedTheme=\"Dark\""), $"{rel} must not force RequestedTheme=\"Dark\".");
        }

        foreach (string rel in new[]
        {
            Path.Combine("Pages", "StreamingTwitchPage.xaml.cs"),
            Path.Combine("Pages", "StreamingYouTubePage.xaml.cs")
        })
        {
            string cs = File.ReadAllText(Path.Combine(root, rel));
            Assert.IsFalse(cs.Contains("EnableDependentAnimation = true"), $"{rel} must not run dependent animations on pill thumbs.");
        }
    }

    [TestMethod]
    public void PipDrawerAndStyleDictionaries_SatisfyFluentContracts()
    {
        string root = GetProjectRoot();

        string ytPipXaml = File.ReadAllText(Path.Combine(root, "Windows", "YouTubePipWindow.xaml"));
        Assert.IsFalse(ytPipXaml.Contains("#FF0F0F0F"));
        Assert.IsFalse(ytPipXaml.Contains("#FF181818"));
        Assert.IsFalse(ytPipXaml.Contains("Foreground=\"#FFFFFFFF\""));

        string ytPipCs = File.ReadAllText(Path.Combine(root, "Windows", "YouTubePipWindow.xaml.cs"));
        Assert.IsTrue(ytPipCs.Contains("ResizeClient"));
        Assert.IsTrue(ytPipCs.Contains("GetDpiForWindow"));

        string twPipCs = File.ReadAllText(Path.Combine(root, "Windows", "TwitchPipWindow.xaml.cs"));
        Assert.IsTrue(twPipCs.Contains("ResizeClient"));
        Assert.IsTrue(twPipCs.Contains("GetDpiForWindow"));

        string secCs = File.ReadAllText(Path.Combine(root, "Controls", "YouTubeSecondaryViewsPanel.xaml.cs"));
        Assert.IsTrue(secCs.Contains("PlaylistVideosRepeater.ItemsSource = null;"));

        string drawerXaml = File.ReadAllText(Path.Combine(root, "Controls", "HybridWebMicroDrawer.xaml"));
        Assert.IsFalse(drawerXaml.Contains("Shadow=\"{x:Null}\""));
        Assert.IsTrue(drawerXaml.Contains("ThemeShadow"));

        foreach (string styleRel in new[]
        {
            Path.Combine("Styles", "YouTubeStyles.xaml"),
            Path.Combine("Styles", "YouTubeTintedControls.xaml"),
            Path.Combine("Styles", "TwitchStyles.xaml"),
            Path.Combine("Styles", "TwitchTintedControls.xaml")
        })
        {
            string xaml = File.ReadAllText(Path.Combine(root, styleRel));
            Assert.IsTrue(xaml.Contains("x:Key=\"Default\""), $"{styleRel} missing Default dictionary.");
            Assert.IsTrue(xaml.Contains("x:Key=\"Light\""), $"{styleRel} missing Light dictionary.");
            Assert.IsTrue(xaml.Contains("x:Key=\"HighContrast\""), $"{styleRel} missing HighContrast dictionary.");
        }
    }

    [TestMethod]
    public void FluentSecondPass_SatisfiesKeyboardA11yAndLifecycleContracts()
    {
        string root = GetProjectRoot();

        string drawerCs = File.ReadAllText(Path.Combine(root, "Controls", "HybridWebMicroDrawer.xaml.cs"));
        Assert.IsTrue(drawerCs.Contains("__lumiere_drawer_escape__"));
        Assert.IsTrue(drawerCs.Contains("WebMessageReceived -= OnWebMessageReceived;"));

        string twEmbedCs = File.ReadAllText(Path.Combine(root, "Controls", "TwitchEmbedPlayerControl.xaml.cs"));
        Assert.IsTrue(twEmbedCs.Contains("_readyFallbackTimer"));
        Assert.IsTrue(twEmbedCs.Contains("StartReadyFallbackTimer()"));

        string ytCommentsCs = File.ReadAllText(Path.Combine(root, "Controls", "YouTubeCommentsPanel.xaml.cs"));
        Assert.IsFalse(ytCommentsCs.Contains("items[idx] = comment;"));
        string ytModelsCs = File.ReadAllText(Path.Combine(root, "Models", "Streaming", "YouTubeModels.cs"));
        Assert.IsTrue(ytModelsCs.Contains("public sealed class YouTubeCommentItem : System.ComponentModel.INotifyPropertyChanged"));

        string twChatXaml = File.ReadAllText(Path.Combine(root, "Controls", "TwitchChatPanel.xaml"));
        Assert.IsTrue(twChatXaml.Contains("GroupName=\"TwitchChatTextSize\""));
        Assert.IsTrue(twChatXaml.Contains("Translation=\"0,0,16\""));
        Assert.IsTrue(twChatXaml.Contains("Translation=\"0,0,24\""));
        string twChatCs = File.ReadAllText(Path.Combine(root, "Controls", "TwitchChatPanel.xaml.cs"));
        Assert.IsTrue(twChatCs.Contains("ContextRequested += OnMessageItemContextRequested;"));
        Assert.IsTrue(twChatCs.Contains("ContextRequested -= OnMessageItemContextRequested;"));

        string ytStyles = File.ReadAllText(Path.Combine(root, "Styles", "YouTubeStyles.xaml"));
        Assert.IsTrue(ytStyles.Contains("Key=\"YouTubeSegmentedOptionStyle\" TargetType=\"RadioButton\""));
        Assert.IsTrue(ytStyles.Contains("Key=\"YouTubeChipButtonStyle\" TargetType=\"ToggleButton\""));

        string ytXaml = File.ReadAllText(Path.Combine(root, "Pages", "StreamingYouTubePage.xaml"));
        Assert.IsFalse(ytXaml.Contains("<Button.ContextFlyout>"));
        Assert.IsTrue(ytXaml.Contains("ContextRequested=\"OnHomeVideoCardContextRequested\""));
        string ytCs = File.ReadAllText(Path.Combine(root, "Pages", "StreamingYouTubePage.xaml.cs"));
        Assert.IsTrue(ytCs.Contains("_accessibilitySettings.HighContrastChanged += OnHighContrastOrEnvironmentChanged;"));
        Assert.IsTrue(ytCs.Contains("_accessibilitySettings.HighContrastChanged -= OnHighContrastOrEnvironmentChanged;"));
        Assert.IsTrue(ytCs.Contains("EnvironmentChanged += OnLumenEnvironmentChanged;"));
        Assert.IsTrue(ytCs.Contains("EnvironmentChanged -= OnLumenEnvironmentChanged;"));
        Assert.IsTrue(ytCs.Contains("_suppressInfoBarClosed"));

        string twXaml = File.ReadAllText(Path.Combine(root, "Pages", "StreamingTwitchPage.xaml"));
        Assert.IsFalse(twXaml.Contains("RightTapped="));
        Assert.IsTrue(twXaml.Contains("ContextRequested=\"OnCardContextRequested\""));
        string twCs = File.ReadAllText(Path.Combine(root, "Pages", "StreamingTwitchPage.xaml.cs"));
        Assert.IsTrue(twCs.Contains("_accessibilitySettings.HighContrastChanged += OnHighContrastChanged;"));
        Assert.IsTrue(twCs.Contains("_accessibilitySettings.HighContrastChanged -= OnHighContrastChanged;"));
        Assert.IsTrue(twCs.Contains("EnvironmentChanged += OnLumenEnvironmentChanged;"));
        Assert.IsTrue(twCs.Contains("EnvironmentChanged -= OnLumenEnvironmentChanged;"));
        Assert.IsTrue(twCs.Contains("Title = \"Twitch Playback Stats\""));
    }
}
