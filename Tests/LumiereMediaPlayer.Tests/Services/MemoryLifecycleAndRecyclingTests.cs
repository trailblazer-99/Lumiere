using System;
using System.IO;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Display;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class MemoryLifecycleAndRecyclingTests
{
    private static string GetProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        Assert.IsNotNull(dir, "Project root must be located.");
        return dir!.FullName;
    }

    [TestMethod]
    public void ShouldRecycleIdleMediaPlayer_OnlyAllowsRecyclingWhenCompletelyIdleAndAlive()
    {
        Assert.IsTrue(PlaybackSession.ShouldRecycleIdleMediaPlayer(
            hasCurrentTrack: false,
            hasActiveSource: false,
            isChangingSource: false,
            isDisposed: false));

        Assert.IsFalse(PlaybackSession.ShouldRecycleIdleMediaPlayer(
            hasCurrentTrack: true,
            hasActiveSource: false,
            isChangingSource: false,
            isDisposed: false));

        Assert.IsFalse(PlaybackSession.ShouldRecycleIdleMediaPlayer(
            hasCurrentTrack: false,
            hasActiveSource: true,
            isChangingSource: false,
            isDisposed: false));

        Assert.IsFalse(PlaybackSession.ShouldRecycleIdleMediaPlayer(
            hasCurrentTrack: false,
            hasActiveSource: false,
            isChangingSource: true,
            isDisposed: false));

        Assert.IsFalse(PlaybackSession.ShouldRecycleIdleMediaPlayer(
            hasCurrentTrack: false,
            hasActiveSource: false,
            isChangingSource: false,
            isDisposed: true));
    }

    [TestMethod]
    public void ShouldRunCrossfadeTimer_OnlyRunsForPlayingAudioWithAdvanceOrCrossfade()
    {
        Assert.IsTrue(PlaybackSession.ShouldRunCrossfadeTimer(hasCurrentTrack: true, isPlaying: true, isVideo: false, autoAdvanceOrCrossfade: true));
        Assert.IsFalse(PlaybackSession.ShouldRunCrossfadeTimer(hasCurrentTrack: false, isPlaying: true, isVideo: false, autoAdvanceOrCrossfade: true));
        Assert.IsFalse(PlaybackSession.ShouldRunCrossfadeTimer(hasCurrentTrack: true, isPlaying: false, isVideo: false, autoAdvanceOrCrossfade: true));
        Assert.IsFalse(PlaybackSession.ShouldRunCrossfadeTimer(hasCurrentTrack: true, isPlaying: true, isVideo: true, autoAdvanceOrCrossfade: true));
        Assert.IsFalse(PlaybackSession.ShouldRunCrossfadeTimer(hasCurrentTrack: true, isPlaying: true, isVideo: false, autoAdvanceOrCrossfade: false));
    }

    [TestMethod]
    public void ShouldTrimFramesAtNormalTier_TrimsIdleVideoEvenUnderLumenOrAcrylic()
    {
        Assert.IsTrue(LumenVideoFrameService.ShouldTrimFramesAtNormalTier(isLumenEnabled: true, hasActiveVideo: false));
        Assert.IsTrue(LumenVideoFrameService.ShouldTrimFramesAtNormalTier(isLumenEnabled: false, hasActiveVideo: false));
        Assert.IsTrue(LumenVideoFrameService.ShouldTrimFramesAtNormalTier(isLumenEnabled: false, hasActiveVideo: true));
        Assert.IsFalse(LumenVideoFrameService.ShouldTrimFramesAtNormalTier(isLumenEnabled: true, hasActiveVideo: true));
    }

    [TestMethod]
    public void StartupAndDiagnostics_WiringInvariants_Verified()
    {
        string root = GetProjectRoot();
        string appCs = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
        string mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        string ytCs = File.ReadAllText(Path.Combine(root, "Pages", "StreamingYouTubePage.xaml.cs"));
        string twCs = File.ReadAllText(Path.Combine(root, "Pages", "StreamingTwitchPage.xaml.cs"));

        Assert.IsFalse(appCs.Contains("AppServices.LumexViewModel.EnsureInitializedAsync()"),
            "App.xaml.cs must defer LumexMesh / libdatachannel native WebRTC startup until Lumex is opened.");
        Assert.IsTrue(mainCs.Contains("memDiag.Start();") || mainCs.Contains("MemoryDiagnostics.Start();"),
            "MainWindow.OnFirstFrameLoaded must start MemoryDiagnosticsService.");
        Assert.IsTrue(ytCs.Contains("MemoryTrimHelper.RegisterTrimAction(\"StreamingYouTubePage\"") &&
                      twCs.Contains("MemoryTrimHelper.RegisterTrimAction(\"StreamingTwitchPage\""),
            "YouTube and Twitch pages must suspend active WebView2 instances during Deep memory trims.");
    }
}
