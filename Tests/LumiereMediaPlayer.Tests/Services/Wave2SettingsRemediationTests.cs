using System;
using System.IO;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class Wave2SettingsRemediationTests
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
    public void AutoplayOnLaunch_DefaultIsFalse()
    {
        var defaults = new AppSettings();
        Assert.IsFalse(defaults.AutoplayOnLaunch);
    }

    [TestMethod]
    public void PlaybackSession_ResolveEffectiveResumePosition_HandlesUnknownNearEndAndInvalid()
    {
        Assert.AreEqual(0.0, PlaybackSession.ResolveEffectiveResumePosition(0.0, 120.0));
        Assert.AreEqual(0.0, PlaybackSession.ResolveEffectiveResumePosition(-5.0, 120.0));
        Assert.AreEqual(0.0, PlaybackSession.ResolveEffectiveResumePosition(double.NaN, 120.0));

        // Duration unknown (0): keep provisional positive position until MediaOpened resolves duration
        Assert.AreEqual(42.5, PlaybackSession.ResolveEffectiveResumePosition(42.5, 0.0), 1e-6);

        // Normal middle position
        Assert.AreEqual(42.5, PlaybackSession.ResolveEffectiveResumePosition(42.5, 120.0), 1e-6);

        // Near end (>= duration - 5s) -> reset to 0
        Assert.AreEqual(0.0, PlaybackSession.ResolveEffectiveResumePosition(116.0, 120.0));
    }

    [TestMethod]
    public void AudioDspManager_ReverbAudioOnly_AndMultiStreamVideoGuard()
    {
        var settings = new AppSettings { SelectedReverbPreset = "Concert Hall" };
        var audioTrack = new MediaItem { SourcePath = @"C:\Music\song.flac", Kind = MediaKind.Audio };
        var videoTrack = new MediaItem { SourcePath = @"C:\Videos\movie.mkv", Kind = MediaKind.Video };

        var audioProfile = AudioDspManager.BuildProfile(settings, audioTrack);
        Assert.AreEqual("Concert Hall", audioProfile.ReverbPreset);
        Assert.IsTrue(audioProfile.HasActiveDsp);

        var videoProfile = AudioDspManager.BuildProfile(settings, videoTrack);
        Assert.AreEqual("None", videoProfile.ReverbPreset);
        Assert.IsFalse(videoProfile.HasActiveDsp);

        // Primary audio track allowed on local video, secondary container tracks bypass single-stream DSP graph
        Assert.IsTrue(AudioDspManager.CanRouteTrackThroughDspGraph(videoTrack, 0));
        Assert.IsFalse(AudioDspManager.CanRouteTrackThroughDspGraph(videoTrack, 1));
    }

    [TestMethod]
    public void AudioSettingsViewModel_PreservesSavedCustomEqCurveAcrossPresetSwitches()
    {
        const string customCurve = "3,2,1,0,-1,-2,0,2,4,5";
        var appSettings = new AppSettings
        {
            Equalizer = EqualizerPreset.Custom,
            CustomEqualizerGains = customCurve,
            SavedCustomEqualizerGains = customCurve
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.SetupGet(s => s.Current).Returns(appSettings);

        var dispatcher = new Mock<IUiDispatcherQueue>();
        dispatcher.Setup(d => d.HasThreadAccess).Returns(true);
        using var vm = new AudioSettingsViewModel(mockSettings.Object, dispatcher.Object);
        vm.SelectedEqualizer = EqualizerPreset.BassBoost;
        Assert.AreEqual("6,5,4,2,0,0,0,0,0,0", appSettings.CustomEqualizerGains);
        Assert.AreEqual(customCurve, appSettings.SavedCustomEqualizerGains);

        vm.SelectedEqualizer = EqualizerPreset.Custom;
        Assert.AreEqual(customCurve, appSettings.CustomEqualizerGains);
    }

    [TestMethod]
    public void VideoAspectLayoutHelper_ComputesUniformBoxesAndFillBehavior()
    {
        var auto = VideoAspectLayoutHelper.ComputeStageBounds(1920, 1080, AspectRatioOption.Auto, fillByDefault: false);
        Assert.IsTrue(double.IsNaN(auto.Width));
        Assert.IsTrue(double.IsNaN(auto.Height));
        Assert.IsFalse(auto.UseFillStretch);

        var fill = VideoAspectLayoutHelper.ComputeStageBounds(1920, 1080, AspectRatioOption.Fill, fillByDefault: false);
        Assert.IsTrue(double.IsNaN(fill.Width));
        Assert.IsTrue(fill.UseFillStretch);

        var box43 = VideoAspectLayoutHelper.ComputeStageBounds(1920, 1080, AspectRatioOption.Ratio4x3, fillByDefault: false);
        Assert.AreEqual(1440.0, box43.Width, 0.5);
        Assert.AreEqual(1080.0, box43.Height, 0.5);
        Assert.IsTrue(box43.UseFillStretch);

        var rect219 = VideoAspectLayoutHelper.ComputeForcedAspectRect(1920, 1080, AspectRatioOption.Ratio21x9);
        Assert.AreEqual(1920.0, rect219.Width, 0.5);
        Assert.AreEqual(822.857, rect219.Height, 0.5);
        Assert.AreEqual(0.0, rect219.X, 0.5);
        Assert.AreEqual((1080.0 - rect219.Height) * 0.5, rect219.Y, 0.5);
    }

    [TestMethod]
    public void MediaFoundationThumbnailExtractor_PreservesSourceAspectRatio()
    {
        var landscape = MediaFoundationThumbnailExtractor.ComputeAspectFitThumbnailSize(1920, 1080, 160, 90);
        Assert.AreEqual((160, 90), landscape);

        var portrait = MediaFoundationThumbnailExtractor.ComputeAspectFitThumbnailSize(1080, 1920, 160, 90);
        Assert.AreEqual((51, 90), portrait);

        var ultrawide = MediaFoundationThumbnailExtractor.ComputeAspectFitThumbnailSize(2560, 1080, 160, 90);
        Assert.AreEqual((160, 68), ultrawide);
    }

    [TestMethod]
    public void Wave2Invariants_VerifiedAcrossSourceFiles()
    {
        string root = ResolveRepoRoot();

        string hoverCode = File.ReadAllText(Path.Combine(root, "Controls", "VideoHoverPreviewHost.xaml.cs"));
        Assert.IsTrue(hoverCode.Contains("EnableHoverVideoPreview == false", StringComparison.Ordinal));
        Assert.IsTrue(hoverCode.Contains("DisableAndReleasePreview()", StringComparison.Ordinal));

        string videoPageCode = File.ReadAllText(Path.Combine(root, "Pages", "VideoPage.xaml.cs"));
        Assert.IsFalse(videoPageCode.Contains("HdrStatusBadge.Visibility =", StringComparison.Ordinal),
            "VideoPage must not overwrite HdrStatusBadge's x:Bind ViewModel.HdrBadgeVisibility binding.");
    }
}
