using System;
using System.IO;
using System.Linq;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Lumex;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Lumex;

[TestClass]
public class LumexArchitectureHygieneTests
{
    [TestMethod]
    public void LumexNavigation_PlacedBelowStreaming_AndNotPartOfStreamingSection()
    {
        string root = GetProjectRoot();
        string mainXaml = File.ReadAllText(Path.Combine(root, "MainWindow.xaml"));

        int streamingCloseIdx = mainXaml.IndexOf("x:Name=\"StreamingNavItem\"", StringComparison.Ordinal);
        int lumexIdx = mainXaml.IndexOf("x:Name=\"NavLumexItem\"", StringComparison.Ordinal);
        int footerIdx = mainXaml.IndexOf("<NavigationView.FooterMenuItems>", StringComparison.Ordinal);

        Assert.IsTrue(streamingCloseIdx > 0, "StreamingNavItem must exist in MainWindow.xaml");
        Assert.IsTrue(lumexIdx > streamingCloseIdx, "NavLumexItem must appear below StreamingNavItem.");
        Assert.IsTrue(footerIdx > lumexIdx, "NavLumexItem must remain inside NavigationView.MenuItems before FooterMenuItems.");

        // Ensure NavLumexItem is outside StreamingNavItem.MenuItems
        int streamingEndIdx = mainXaml.IndexOf("</NavigationViewItem.MenuItems>", streamingCloseIdx, StringComparison.Ordinal);
        Assert.IsTrue(lumexIdx > streamingEndIdx, "NavLumexItem must NOT be nested inside StreamingNavItem.MenuItems.");

        Assert.IsFalse(NavigationService.IsStreamingSection(typeof(LumexPage)), "LumexPage must NOT be treated as a Streaming section.");
        Assert.IsFalse(NavigationService.IsStreamingSection(null, null, PageKeys.Lumex), "PageKeys.Lumex must NOT be treated as a Streaming section.");
    }

    [TestMethod]
    public void LumexViewModels_ImplementIDisposable_AndManifestDeclaresP2pNetworkCapabilities()
    {
        Assert.IsTrue(typeof(IDisposable).IsAssignableFrom(typeof(LumexViewModel)));
        Assert.IsTrue(typeof(IDisposable).IsAssignableFrom(typeof(LumexTelemetryOverlayViewModel)));

        string root = GetProjectRoot();
        string manifest = File.ReadAllText(Path.Combine(root, "Package.appxmanifest"));
        Assert.IsTrue(manifest.Contains("Name=\"internetClientServer\""), "Package.appxmanifest must declare internetClientServer.");
        Assert.IsTrue(manifest.Contains("Name=\"privateNetworkClientServer\""), "Package.appxmanifest must declare privateNetworkClientServer.");

        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.IsTrue(mainCs.Contains("HasActiveConnectionsOrStreams") && mainCs.Contains("PromptCloseWithActivePeersAsync"),
            "MainWindow.OnWindowClosing must prompt before closing when Lumex peers/streams are active.");
    }

    private static string GetProjectRoot()
    {
        var currentDir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        while (currentDir != null)
        {
            if (File.Exists(Path.Combine(currentDir.FullName, "LumiereMediaPlayer.csproj")))
            {
                return currentDir.FullName;
            }
            currentDir = currentDir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate LumiereMediaPlayer.csproj directory.");
    }
}
