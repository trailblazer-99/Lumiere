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

        string lumexXaml = File.ReadAllText(Path.Combine(root, "Pages", "LumexPage.xaml"));
        Assert.IsFalse(lumexXaml.Contains("<RadioButton") && lumexXaml.Contains("DefaultButtonStyle"),
            "LumexPage.xaml must never apply Button-targeted styles to RadioButton controls.");
        Assert.IsTrue(lumexXaml.Contains("Text=\"Peer-to-peer media Server\""),
            "LumexPage.xaml must display 'Peer-to-peer media Server' subtitle under Lumex.");
        Assert.IsFalse(lumexXaml.Contains("HardwareEncoderLabel"),
            "LumexPage.xaml must not show the 'Native MF...' hardware encoder banner text.");
        Assert.IsTrue(lumexXaml.Contains("PillAutoSuggestBoxStyle"),
            "LumexPage.xaml must style search using Lumiere's PillAutoSuggestBoxStyle.");
        Assert.IsFalse(lumexXaml.Contains("ShowOnlineOnly") || lumexXaml.Contains("ShowHdrOnly"),
            "LumexPage.xaml must keep search clean without ShowOnlineOnly/ShowHdrOnly chips beside it.");

        string lumexSettingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "LumexSettingsPage.xaml"));
        Assert.IsTrue(lumexSettingsXaml.Contains("HardwareEncoderLabel"),
            "LumexSettingsPage.xaml (+1 settings page) must host hardware encoder diagnostics.");
        Assert.IsTrue(lumexSettingsXaml.Contains("HorizontalContentAlignment=\"Stretch\""),
            "LumexSettingsPage.xaml ScrollViewer must stretch content cleanly without offset or clipping.");
        Assert.IsFalse(lumexSettingsXaml.Contains("MaxWidth=\"1040\""),
            "LumexSettingsPage.xaml PageContent must stretch full width without artificial MaxWidth side gap.");
        Assert.IsTrue(lumexXaml.Contains("HorizontalContentAlignment=\"Stretch\""),
            "LumexPage.xaml ScrollViewer must stretch content cleanly across the viewport.");

        string videoPageXaml = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml"));
        Assert.IsTrue(videoPageXaml.Contains("x:Name=\"LumexPlayerHudBar\"") && videoPageXaml.Contains("x:Name=\"LumexPoolQueueListView\""),
            "VideoPage.xaml must wire LumexPlayerHudBar and LumexPoolQueueListView for peer playback.");
    }

    [TestMethod]
    public async System.Threading.Tasks.Task LumexLocalShareProvider_OnlyPoolsExplicitlyAddedVideos()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lumex_shares_{Guid.NewGuid():N}");
        string storeDir = Path.Combine(tempDir, "store");
        string mediaDir = Path.Combine(tempDir, "media");
        Directory.CreateDirectory(storeDir);
        Directory.CreateDirectory(mediaDir);

        string videoPath = Path.Combine(mediaDir, "shared_movie.mkv");
        string audioPath = Path.Combine(mediaDir, "ignored_song.mp3");
        await File.WriteAllBytesAsync(videoPath, new byte[1024]);
        await File.WriteAllBytesAsync(audioPath, new byte[1024]);

        try
        {
            var guard = new Lumiere.Infrastructure.Streaming.Storage.CanonicalShareGuard();
            var provider = new LumiereMediaPlayer.Services.Lumex.LumexLocalShareProvider(guard, storeDir);
            await provider.LoadAndIndexSharesAsync();

            // Initially empty — never sweeps unrelated local library videos
            Assert.AreEqual(0, provider.GetLocalPoolableLibraryItems().Count);

            await provider.AddSharedFolderAsync(mediaDir);
            var pooled = provider.GetLocalPoolableLibraryItems();
            Assert.AreEqual(1, pooled.Count);
            Assert.AreEqual("shared_movie", pooled[0].Title);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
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
