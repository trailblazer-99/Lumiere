using System;
using System.IO;
using System.Linq;
using System.Net;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class Wave4SettingsRemediationTests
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
    public void MediaFormatRegistry_UnifiesAudioVideoSubtitlesAndStreams()
    {
        string[] expectedAudio = [".mp3", ".wav", ".wma", ".m4a", ".flac", ".ogg", ".aac", ".opus", ".alac"];
        string[] expectedVideo = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".ts"];
        string[] expectedSub = [".srt", ".vtt", ".ass", ".ssa", ".sup", ".sub"];

        foreach (var ext in expectedAudio)
        {
            Assert.IsTrue(MediaFormatRegistry.IsAudioExtension(ext), $"Expected audio ext {ext}");
            Assert.IsTrue(MediaFormatRegistry.IsSupportedMediaExtension(ext));
        }

        foreach (var ext in expectedVideo)
        {
            Assert.IsTrue(MediaFormatRegistry.IsVideoExtension(ext), $"Expected video ext {ext}");
            Assert.IsTrue(MediaFormatRegistry.IsSupportedMediaExtension(ext));
        }

        foreach (var ext in expectedSub)
        {
            Assert.IsTrue(MediaFormatRegistry.IsSubtitleExtension(ext), $"Expected subtitle ext {ext}");
        }

        Assert.IsTrue(MediaFormatRegistry.IsStreamExtension(".m3u8"));
        Assert.IsTrue(MediaFormatRegistry.IsSupportedMediaExtension(@"C:\Movies\sample.webm"));
        Assert.IsFalse(MediaFormatRegistry.IsSupportedMediaExtension(".txt"));
    }

    [TestMethod]
    public void PackageManifest_DeclaresLocationCapabilityAndFileAssociations()
    {
        var manifest = File.ReadAllText(Path.Combine(ResolveRepoRoot(), "Package.appxmanifest"));
        StringAssert.Contains(manifest, "<DeviceCapability Name=\"location\" />");
        StringAssert.Contains(manifest, "windows.fileTypeAssociation");
        foreach (var ext in MediaFormatRegistry.AllMediaExtensions)
        {
            StringAssert.Contains(manifest, $"<uap:FileType>{ext}</uap:FileType>");
        }
    }

    [TestMethod]
    public void SettingsService_NormalizeFolderPath_NormalizesTrailingSlashes()
    {
        Assert.AreEqual(@"C:\Music", SettingsService.NormalizeFolderPath(@"C:\Music\"));
        Assert.AreEqual(@"C:\Music", SettingsService.NormalizeFolderPath(@"  C:\Music  "));
        Assert.AreEqual(@"C:\", SettingsService.NormalizeFolderPath(@"C:\"));
    }

    [TestMethod]
    public void AppearanceSettingsViewModel_CustomAccentAndLiquidGlassLatchBehaviors()
    {
        var settings = new AppSettings
        {
            FullscreenControlsScheme = FullscreenControlsScheme.Acrylic,
            LiquidGlassRefraction = true // Legacy stale latch
        };
        var mockService = new Mock<ISettingsService>();
        mockService.SetupGet(s => s.Current).Returns(settings);

        var vm = new AppearanceSettingsViewModel(mockService.Object);
        try
        {
            // Legacy latch must not leak under Acrylic scheme
            Assert.IsFalse(vm.LiquidGlassRefraction);
            Assert.IsFalse(vm.IsLiquidGlassParametersVisible);

            // Choosing Custom with empty hex initializes CustomAccentColorHex
            vm.SelectedAccentColor = AccentColorOption.Custom;
            Assert.IsTrue(vm.IsCustomAccentExpanded);
            Assert.IsFalse(string.IsNullOrWhiteSpace(settings.CustomAccentColorHex));
            mockService.Verify(s => s.Save(), Times.AtLeastOnce);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [TestMethod]
    public void AiAssistantService_AuthErrorAndOllamaModelTagParsing_WorkAccurately()
    {
        Assert.IsTrue(AiAssistantService.IsNonRetryableGeminiAuthStatus(HttpStatusCode.BadRequest));
        Assert.IsTrue(AiAssistantService.IsNonRetryableGeminiAuthStatus(HttpStatusCode.Unauthorized));
        Assert.IsTrue(AiAssistantService.IsNonRetryableGeminiAuthStatus(HttpStatusCode.Forbidden));
        Assert.IsFalse(AiAssistantService.IsNonRetryableGeminiAuthStatus(HttpStatusCode.TooManyRequests));
        Assert.IsFalse(AiAssistantService.IsNonRetryableGeminiAuthStatus(HttpStatusCode.InternalServerError));

        const string tagsJson = """{"models":[{"name":"llama3.2:latest"},{"name":"qwen2.5:7b"}]}""";
        Assert.IsTrue(AiAssistantService.IsOllamaModelInstalled(tagsJson, "llama3.2", out var installed));
        Assert.IsTrue(AiAssistantService.IsOllamaModelInstalled(tagsJson, "qwen2.5:7b", out _));
        Assert.IsFalse(AiAssistantService.IsOllamaModelInstalled(tagsJson, "nonexistent-model", out _));
        Assert.AreEqual(2, installed.Count);
    }

    [TestMethod]
    public void StreamingSettingsViewModel_ExtendedTranslationLanguagesAndStatusFlags()
    {
        var settings = new AppSettings();
        var mockService = new Mock<ISettingsService>();
        mockService.SetupGet(s => s.Current).Returns(settings);
        var dispatcherMock = new Mock<IUiDispatcherQueue>();
        dispatcherMock.SetupGet(d => d.HasThreadAccess).Returns(true);

        var vm = new StreamingSettingsViewModel(mockService.Object, dispatcherMock.Object);
        try
        {
            vm.SelectedAiTranslationLanguageIndex = 10; // Portuguese
            Assert.AreEqual("Portuguese", vm.AiTranslationTargetLanguage);
            vm.SelectedAiTranslationLanguageIndex = 13; // Arabic
            Assert.AreEqual("Arabic", vm.AiTranslationTargetLanguage);

            vm.IsAiConnected = false;
            Assert.IsTrue(vm.HasAiConnectionError);
            Assert.IsFalse(vm.HasAiConnectionSuccess);

            vm.IsAiConnected = true;
            Assert.IsTrue(vm.HasAiConnectionSuccess);
            Assert.IsFalse(vm.HasAiConnectionError);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [TestMethod]
    public void Wave4_SourceWiringContracts_AreInPlace()
    {
        var root = ResolveRepoRoot();

        var mediaLibSrc = File.ReadAllText(Path.Combine(root, "Services", "MediaLibraryService.cs"));
        Assert.IsFalse(mediaLibSrc.Contains("UpdateWatchers();\r\n\r\n                    _ = SynchronizeLibraryMediaAsync();", StringComparison.Ordinal));
        StringAssert.Contains(mediaLibSrc, "MediaFormatRegistry.AllMediaExtensions");

        var gesturesSrc = File.ReadAllText(Path.Combine(root, "MainWindow.Gestures.cs"));
        StringAssert.Contains(gesturesSrc, "HandleHorizontalWheelSwipe");
        StringAssert.Contains(gesturesSrc, "NavigateBack()");
        StringAssert.Contains(gesturesSrc, "NavigateForward()");

        var mainWinSrc = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        StringAssert.Contains(mainWinSrc, "IsHorizontalMouseWheel");

        var settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));
        Assert.IsFalse(settingsXaml.Contains("AutoHideTransportBarInStreaming, Mode=TwoWay}\" IsEnabled=\"{x:Bind ViewModel.AlwaysShowTransportBar", StringComparison.Ordinal));
        StringAssert.Contains(settingsXaml, "OllamaModelName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged");

        var nowPlayingSrc = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml.cs"));
        StringAssert.Contains(nowPlayingSrc, "class LyricLine : System.ComponentModel.INotifyPropertyChanged");
        Assert.IsFalse(nowPlayingSrc.Contains("ApplyLyricsTranslationPreference(triggerAutoTranslate: false);", StringComparison.Ordinal));

        var videoPageXaml = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml"));
        StringAssert.Contains(videoPageXaml, "x:Name=\"AiVideoSearchToggle\"");
    }
}
