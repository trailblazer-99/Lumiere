using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Shell;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Windows.System;

namespace LumiereMediaPlayer.Tests.Architecture;

[TestClass]
public class Phase2And3BehavioralTests
{
    private const double Epsilon = 1e-6;

    // ── GlassyPopupPolicy ───────────────────────────────────────────────────

    [TestMethod]
    public void GlassyPopupPolicy_NonGlassyOrBypassConditions_DisablesAdaptiveGlass()
    {
        var nonGlassyLight = GlassyPopupPolicy.Resolve(
            AppThemeBackdrop.Mica,
            GlassyStylePreset.Balanced,
            isFullscreenPresentationActive: false,
            isHighContrastActive: false,
            isTransparencyEnabled: true,
            appIsLight: true,
            GlassyPopupPolicy.PopupBackdropMode.SmokedObsidian);

        Assert.IsFalse(nonGlassyLight.UseDarkTheme);
        Assert.IsFalse(nonGlassyLight.ForceDarkSmokedGlass);
        Assert.AreEqual(0.0, nonGlassyLight.ReadabilityLift, Epsilon);
        Assert.AreEqual(0.0, nonGlassyLight.MinimumBlurRadiusDip, Epsilon);
        Assert.IsFalse(nonGlassyLight.IsAdaptiveOverride);

        var fullscreen = GlassyPopupPolicy.Resolve(
            AppThemeBackdrop.LiquidGlass,
            GlassyStylePreset.Balanced,
            isFullscreenPresentationActive: true,
            isHighContrastActive: false,
            isTransparencyEnabled: true,
            appIsLight: true,
            GlassyPopupPolicy.PopupBackdropMode.TextFrost);

        Assert.IsTrue(fullscreen.UseDarkTheme, "Fullscreen popups must always resolve to dark theme.");
        Assert.IsFalse(fullscreen.ForceDarkSmokedGlass);
        Assert.AreEqual(0.0, fullscreen.ReadabilityLift, Epsilon);
        Assert.AreEqual(0.0, fullscreen.MinimumBlurRadiusDip, Epsilon);
        Assert.IsFalse(fullscreen.IsAdaptiveOverride);

        var highContrast = GlassyPopupPolicy.Resolve(
            AppThemeBackdrop.LiquidGlass,
            GlassyStylePreset.Frosted,
            isFullscreenPresentationActive: false,
            isHighContrastActive: true,
            isTransparencyEnabled: true,
            appIsLight: false,
            GlassyPopupPolicy.PopupBackdropMode.SmokedObsidian);

        Assert.IsTrue(highContrast.UseDarkTheme);
        Assert.AreEqual(0.0, highContrast.ReadabilityLift, Epsilon);
        Assert.AreEqual(0.0, highContrast.MinimumBlurRadiusDip, Epsilon);

        var reducedTransparency = GlassyPopupPolicy.Resolve(
            AppThemeBackdrop.LiquidGlass,
            GlassyStylePreset.Frosted,
            isFullscreenPresentationActive: false,
            isHighContrastActive: false,
            isTransparencyEnabled: false,
            appIsLight: true,
            GlassyPopupPolicy.PopupBackdropMode.SmokedObsidian);

        Assert.IsFalse(reducedTransparency.UseDarkTheme);
        Assert.AreEqual(0.0, reducedTransparency.ReadabilityLift, Epsilon);
        Assert.AreEqual(0.0, reducedTransparency.MinimumBlurRadiusDip, Epsilon);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GlassyPopupPolicy_CrystalPreset_NeverAppliesLiftOrAdaptiveOverride(bool appIsLight)
    {
        foreach (GlassyPopupPolicy.PopupBackdropMode mode in Enum.GetValues<GlassyPopupPolicy.PopupBackdropMode>())
        {
            var decision = GlassyPopupPolicy.Resolve(
                AppThemeBackdrop.LiquidGlass,
                GlassyStylePreset.Crystal,
                isFullscreenPresentationActive: false,
                isHighContrastActive: false,
                isTransparencyEnabled: true,
                appIsLight,
                mode);

            Assert.AreEqual(!appIsLight, decision.UseDarkTheme);
            Assert.IsFalse(decision.ForceDarkSmokedGlass);
            Assert.AreEqual(0.0, decision.ReadabilityLift, Epsilon);
            Assert.AreEqual(0.0, decision.MinimumBlurRadiusDip, Epsilon);
            Assert.IsFalse(decision.IsAdaptiveOverride);
        }
    }

    [TestMethod]
    [DataRow(true, 0.55)]
    [DataRow(false, 0.45)]
    public void GlassyPopupPolicy_FrostedPreset_AppliesConstantDiffusionAndBlur(bool appIsLight, double expectedLift)
    {
        foreach (GlassyPopupPolicy.PopupBackdropMode mode in Enum.GetValues<GlassyPopupPolicy.PopupBackdropMode>())
        {
            var decision = GlassyPopupPolicy.Resolve(
                AppThemeBackdrop.LiquidGlass,
                GlassyStylePreset.Frosted,
                isFullscreenPresentationActive: false,
                isHighContrastActive: false,
                isTransparencyEnabled: true,
                appIsLight,
                mode);

            Assert.AreEqual(!appIsLight, decision.UseDarkTheme);
            Assert.IsFalse(decision.ForceDarkSmokedGlass);
            Assert.AreEqual(expectedLift, decision.ReadabilityLift, Epsilon);
            Assert.AreEqual(16.0, decision.MinimumBlurRadiusDip, Epsilon);
            Assert.IsFalse(decision.IsAdaptiveOverride);
        }
    }

    [TestMethod]
    [DataRow(true, GlassyPopupPolicy.PopupBackdropMode.ClearCrystal, false, false, 0.0, 0.0, false)]
    [DataRow(true, GlassyPopupPolicy.PopupBackdropMode.TextFrost, false, false, 0.45, 7.5, false)]
    [DataRow(true, GlassyPopupPolicy.PopupBackdropMode.SmokedObsidian, true, true, 0.90, 8.0, true)]
    [DataRow(false, GlassyPopupPolicy.PopupBackdropMode.ClearCrystal, true, false, 0.0, 0.0, false)]
    [DataRow(false, GlassyPopupPolicy.PopupBackdropMode.TextFrost, true, false, 0.38, 7.5, false)]
    [DataRow(false, GlassyPopupPolicy.PopupBackdropMode.SmokedObsidian, true, false, 0.65, 7.5, true)]
    public void GlassyPopupPolicy_BalancedPreset_AdaptsAcrossLightDarkAndProbeModes(
        bool appIsLight,
        GlassyPopupPolicy.PopupBackdropMode probeMode,
        bool expectedDark,
        bool expectedForceSmoked,
        double expectedLift,
        double expectedMinBlur,
        bool expectedAdaptiveOverride)
    {
        var decision = GlassyPopupPolicy.Resolve(
            AppThemeBackdrop.LiquidGlass,
            GlassyStylePreset.Balanced,
            isFullscreenPresentationActive: false,
            isHighContrastActive: false,
            isTransparencyEnabled: true,
            appIsLight,
            probeMode);

        Assert.AreEqual(expectedDark, decision.UseDarkTheme);
        Assert.AreEqual(expectedForceSmoked, decision.ForceDarkSmokedGlass);
        Assert.AreEqual(expectedLift, decision.ReadabilityLift, Epsilon);
        Assert.AreEqual(expectedMinBlur, decision.MinimumBlurRadiusDip, Epsilon);
        Assert.AreEqual(expectedAdaptiveOverride, decision.IsAdaptiveOverride);
    }

    // ── HoverIntentPolicy ───────────────────────────────────────────────────

    [TestMethod]
    public void HoverIntentPolicy_TimingConstantsAndGraceWindowBoundaries_ArePreserved()
    {
        Assert.AreEqual(150, HoverIntentPolicy.LoopIntervalMs);
        Assert.AreEqual(260, HoverIntentPolicy.ExitGraceMs);
        Assert.AreEqual(350, HoverIntentPolicy.VideoStartDelayMs);
        Assert.AreEqual(280, HoverIntentPolicy.WatchdogIntervalMs);
        Assert.AreEqual(45, HoverIntentPolicy.NeighborHandoffDelayMs);
        Assert.AreEqual(120, HoverIntentPolicy.EpisodeHoverDebounceMs);
        Assert.AreEqual(260, HoverIntentPolicy.OpenGraceWindowMs);

        Assert.IsTrue(HoverIntentPolicy.IsWithinOpenGraceWindow(0));
        Assert.IsTrue(HoverIntentPolicy.IsWithinOpenGraceWindow(259.9));
        Assert.IsFalse(HoverIntentPolicy.IsWithinOpenGraceWindow(260));
        Assert.IsFalse(HoverIntentPolicy.IsWithinOpenGraceWindow(500));
    }

    [TestMethod]
    public void HoverIntentPolicy_EvaluateRetentionBeforeHitTest_MatchesEveryStateFlag()
    {
        Assert.AreEqual(false, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(false, false, true, true, true, 0));
        Assert.AreEqual(false, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, true, true, true, true, 0));
        Assert.AreEqual(true, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, false, true, false, false, 1000));
        Assert.AreEqual(true, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, false, false, true, false, 1000));
        Assert.AreEqual(true, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, false, false, false, true, 1000));
        Assert.AreEqual(true, HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, false, false, false, false, 200));
        Assert.IsNull(HoverIntentPolicy.EvaluateRetentionBeforeHitTest(true, false, false, false, false, 260));
    }

    // ── Shell Decoupling & Headless Adapter Safety ──────────────────────────

    [TestMethod]
    public async Task MainWindowShellAdapter_WhenUnattached_IsSafeHeadlessNoOp()
    {
        var adapter = new MainWindowShellAdapter();
        Assert.IsFalse(adapter.IsWindowAttached);
        Assert.AreEqual(IntPtr.Zero, adapter.WindowHandle);
        Assert.IsFalse(adapter.IsFullscreenVideoActive);

        adapter.Detach();
        adapter.UpdateTheme();
        adapter.RefreshTransportBarTheme();
        adapter.RefreshMiniArtworkAndDimensions();
        adapter.UpdateTransportBarVisibility();
        adapter.UpdateTransportBarHeightSpacing();
        adapter.RefreshMicaThemeAccentSurfaces();
        adapter.ApplyBackdrop(AppThemeBackdrop.Mica);
        await adapter.ApplyLiquidGlassRefractionPreferenceAsync(true);
        adapter.ApplyFullscreenSpecularTheming(false, force: true);
        adapter.ApplyFullscreenSchemeVisuals();
        adapter.ApplyGlassyPresetVisuals();
        adapter.ApplyFactoryResetChrome(new AppSettings());
        adapter.ShowBottomToast("Title", "Subtitle");
        adapter.ShowUpdateNotification(new AppUpdateInfo());
        adapter.ClearUpdateNotification();
        adapter.ClosePreview();
        adapter.DisableAndReleasePreview();
    }

    [TestMethod]
    public void HomeViewModel_PlayTrackCommand_ClosesPreviewOverlayAndDelegatesAudioPlayback()
    {
        var mockSession = new Mock<IPlaybackSession>();
        mockSession.Setup(s => s.Queue).Returns(new List<MediaItem>());
        mockSession.Setup(s => s.CurrentIndex).Returns(-1);
        var playback = new PlaybackViewModel(mockSession.Object);

        var mockHistory = new Mock<IHistoryService>();
        mockHistory.Setup(h => h.RecentlyPlayed).Returns(new ObservableCollection<MediaItem>());

        var mockPreview = new Mock<IPreviewOverlayController>();
        var track = new MediaItem { Id = "aud_1", Title = "Midnight Drive", Kind = MediaKind.Audio };

        using var vm = new HomeViewModel(
            playback,
            mockHistory.Object,
            dispatcher: new UiDispatcherQueue(),
            previewOverlay: mockPreview.Object);

        vm.PlayTrackCommand.Execute(track);

        mockPreview.Verify(p => p.ClosePreview(), Times.Once);
        mockSession.Verify(s => s.PlayTrack(track), Times.Once);
    }

    [TestMethod]
    public void AppearanceSettingsViewModel_RoutesChromeChangesThroughIShellChromeService()
    {
        var settings = new AppSettings
        {
            BackdropType = AppThemeBackdrop.Mica,
            GlassyPreset = GlassyStylePreset.Balanced,
            CardOrientation = CardOrientation.Horizontal
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockChrome = new Mock<IShellChromeService>();

        using var vm = new AppearanceSettingsViewModel(mockSettings.Object, mockChrome.Object);

        vm.SelectedBackdrop = AppThemeBackdrop.LiquidGlass;
        mockChrome.Verify(c => c.ApplyBackdrop(AppThemeBackdrop.LiquidGlass), Times.Once);
        mockChrome.Verify(c => c.ApplyLiquidGlassRefractionPreferenceAsync(It.IsAny<bool>()), Times.Once);
        mockChrome.Verify(c => c.RefreshTransportBarTheme(), Times.Once);

        vm.SelectedGlassyPreset = GlassyStylePreset.Frosted;
        mockChrome.Verify(c => c.ApplyGlassyPresetVisuals(), Times.Once);

        vm.SelectedCardOrientation = CardOrientation.Vertical;
        mockChrome.Verify(c => c.RefreshMiniArtworkAndDimensions(), Times.Once);
    }

    [TestMethod]
    public void GeneralSettingsViewModel_FactoryReset_CallsShellChromeFactoryReset()
    {
        var settings = new AppSettings();
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockChrome = new Mock<IShellChromeService>();
        var mockNotifications = new Mock<IShellNotificationService>();

        using var vm = new GeneralSettingsViewModel(mockSettings.Object, mockChrome.Object, mockNotifications.Object);
        vm.FactoryReset();

        mockSettings.Verify(s => s.ResetSettings(), Times.Once);
        mockChrome.Verify(c => c.ApplyFactoryResetChrome(settings), Times.Once);
    }

    [TestMethod]
    public void VideoHdrSettingsViewModel_DisablingHoverPreview_ReleasesPreviewOverlay()
    {
        var settings = new AppSettings { EnableHoverVideoPreview = true };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockDisplay = new Mock<IDisplayManager>();
        mockDisplay.Setup(d => d.DisplayProfileSummary).Returns("SDR");
        var mockPreview = new Mock<IPreviewOverlayController>();

        using var vm = new VideoHdrSettingsViewModel(
            mockSettings.Object,
            mockDisplay.Object,
            new UiDispatcherQueue(),
            mockPreview.Object);

        vm.EnableHoverVideoPreview = false;

        mockSettings.Verify(s => s.Save(), Times.Once);
        mockPreview.Verify(p => p.DisableAndReleasePreview(), Times.Once);
    }

    // ── GlobalShortcutRouter ────────────────────────────────────────────────

    private static GlobalShortcutRouter.ShortcutContext DefaultShortcutCtx(
        bool ctrl = false,
        bool shift = false,
        bool alt = false,
        bool fullscreen = false,
        bool compact = false,
        bool streamingFs = false,
        bool interactiveSpace = false,
        bool arrowNav = false,
        bool hasTrack = false,
        bool isVideo = false,
        bool queueOpen = false)
        => new(ctrl, shift, alt, fullscreen, compact, streamingFs, interactiveSpace, arrowNav, hasTrack, isVideo, queueOpen);

    [TestMethod]
    public void GlobalShortcutRouter_StreamingWebViewFullscreen_OnlyHandlesEscapeAndF11()
    {
        var ctx = DefaultShortcutCtx(fullscreen: true, streamingFs: true, hasTrack: true, isVideo: true);
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ExitStreamingFullscreen, GlobalShortcutRouter.Resolve(VirtualKey.Escape, ctx));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ExitStreamingFullscreen, GlobalShortcutRouter.Resolve(VirtualKey.F11, ctx));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.Space, ctx));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.Left, ctx));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.F, ctx));
    }

    [TestMethod]
    public void GlobalShortcutRouter_FocusGuards_SuppressSpaceAndArrowsWithoutModifiers()
    {
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None,
            GlobalShortcutRouter.Resolve(VirtualKey.Space, DefaultShortcutCtx(interactiveSpace: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None,
            GlobalShortcutRouter.Resolve(VirtualKey.Left, DefaultShortcutCtx(arrowNav: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None,
            GlobalShortcutRouter.Resolve(VirtualKey.Up, DefaultShortcutCtx(arrowNav: true)));
        // Modifiers bypass arrow/space focus guards
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.SeekBackwardConfigured,
            GlobalShortcutRouter.Resolve(VirtualKey.Left, DefaultShortcutCtx(ctrl: true, arrowNav: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.NavigateBack,
            GlobalShortcutRouter.Resolve(VirtualKey.Left, DefaultShortcutCtx(alt: true, arrowNav: true)));
    }

    [TestMethod]
    public void GlobalShortcutRouter_ModifierAndPresentationPrecedence_MatchesContract()
    {
        // Alt shortcuts
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.NavigateBack, GlobalShortcutRouter.Resolve(VirtualKey.Left, DefaultShortcutCtx(alt: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.NavigateForward, GlobalShortcutRouter.Resolve(VirtualKey.Right, DefaultShortcutCtx(alt: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.Left, DefaultShortcutCtx(ctrl: true, alt: true)));

        // Ctrl shortcuts
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.TogglePip, GlobalShortcutRouter.Resolve(VirtualKey.P, DefaultShortcutCtx(ctrl: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.R, DefaultShortcutCtx(ctrl: true, hasTrack: false)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.RestartTrack, GlobalShortcutRouter.Resolve(VirtualKey.R, DefaultShortcutCtx(ctrl: true, hasTrack: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.E, DefaultShortcutCtx(ctrl: true, shift: false)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.TriggerEqualizer, GlobalShortcutRouter.Resolve(VirtualKey.E, DefaultShortcutCtx(ctrl: true, shift: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.TriggerCastToDevice, GlobalShortcutRouter.Resolve(VirtualKey.K, DefaultShortcutCtx(ctrl: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.OpenSettings, GlobalShortcutRouter.Resolve((VirtualKey)188, DefaultShortcutCtx(ctrl: true)));

        // Seek behavior across windowed / PiP / fullscreen
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.SeekForwardConfigured, GlobalShortcutRouter.Resolve(VirtualKey.Right, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.SeekForwardTenSeconds, GlobalShortcutRouter.Resolve(VirtualKey.Right, DefaultShortcutCtx(compact: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.IncrementalSeekForward, GlobalShortcutRouter.Resolve(VirtualKey.Right, DefaultShortcutCtx(fullscreen: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.IncrementalSeekBackward, GlobalShortcutRouter.Resolve(VirtualKey.J, DefaultShortcutCtx(fullscreen: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.IncrementalSeekForward, GlobalShortcutRouter.Resolve(VirtualKey.L, DefaultShortcutCtx(fullscreen: true)));

        // Episode queue requires video or already open queue
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.None, GlobalShortcutRouter.Resolve(VirtualKey.Q, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ToggleEpisodeQueue, GlobalShortcutRouter.Resolve(VirtualKey.Q, DefaultShortcutCtx(isVideo: true)));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ToggleEpisodeQueue, GlobalShortcutRouter.Resolve(VirtualKey.Q, DefaultShortcutCtx(queueOpen: true)));

        // Standard playback / escape
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.TogglePlayPause, GlobalShortcutRouter.Resolve(VirtualKey.Space, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.TogglePlayPause, GlobalShortcutRouter.Resolve(VirtualKey.K, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ToggleMute, GlobalShortcutRouter.Resolve(VirtualKey.M, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.VolumeUp, GlobalShortcutRouter.Resolve(VirtualKey.Up, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.VolumeDown, GlobalShortcutRouter.Resolve(VirtualKey.Down, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.PreviousTrack, GlobalShortcutRouter.Resolve(VirtualKey.P, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.NextTrack, GlobalShortcutRouter.Resolve(VirtualKey.N, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ToggleFullscreen, GlobalShortcutRouter.Resolve(VirtualKey.F, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.ToggleFullscreen, GlobalShortcutRouter.Resolve(VirtualKey.F11, DefaultShortcutCtx()));
        Assert.AreEqual(GlobalShortcutRouter.ShortcutAction.HandleEscape, GlobalShortcutRouter.Resolve(VirtualKey.Escape, DefaultShortcutCtx()));
    }

    // ── NavPillAppearancePolicy ─────────────────────────────────────────────

    [TestMethod]
    public void NavPillAppearancePolicy_ComputesBoundedAlphaAndThemeSpecificRgb()
    {
        var lightSelected = NavPillAppearancePolicy.ComputeWash(isSelected: true, isLightUi: true, passThroughFactor: 0.0, sheenFactor: 1.0);
        var lightHover = NavPillAppearancePolicy.ComputeWash(isSelected: false, isLightUi: true, passThroughFactor: 0.0, sheenFactor: 0.0);
        var darkClearSelected = NavPillAppearancePolicy.ComputeWash(isSelected: true, isLightUi: false, passThroughFactor: 1.0, sheenFactor: 0.0);

        Assert.AreEqual(120, lightSelected.TopA);
        Assert.AreEqual((byte)236, lightSelected.BottomR);
        Assert.AreEqual((byte)242, lightSelected.BottomG);
        Assert.AreEqual((byte)252, lightSelected.BottomB);
        Assert.IsTrue(lightSelected.TopA > lightHover.TopA, "Selected pill must read stronger than hover pill.");
        Assert.AreEqual((byte)32, darkClearSelected.TopA, "Clear selected dark pill must keep its minimum subtle tint.");
        Assert.AreEqual((byte)9, darkClearSelected.BottomA, "Clear selected dark pill bottom alpha must halve base tint.");
        Assert.AreEqual((byte)180, darkClearSelected.BottomR);
        Assert.AreEqual((byte)195, darkClearSelected.BottomG);
        Assert.AreEqual((byte)225, darkClearSelected.BottomB);
    }

    [TestMethod]
    public void AudioSettingsViewModel_SoundEffectsToggle_RoutesThroughIShellChromeService()
    {
        var settings = new AppSettings { EnableSoundEffects = false };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockChrome = new Mock<IShellChromeService>();

        using var vm = new AudioSettingsViewModel(mockSettings.Object, new UiDispatcherQueue(), mockChrome.Object);
        vm.EnableSoundEffects = true;

        Assert.IsTrue(settings.EnableSoundEffects);
        mockSettings.Verify(s => s.Save(), Times.Once);
        mockChrome.Verify(c => c.SetSoundEffectsEnabled(true), Times.Once);
    }

    // ── DebounceScheduler ───────────────────────────────────────────────────

    [TestMethod]
    public async Task DebounceScheduler_CoalescesRapidSchedulesIntoSingleCallback()
    {
        int calls = 0;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scheduler = new DebounceScheduler(TimeSpan.FromMilliseconds(40), () =>
        {
            System.Threading.Interlocked.Increment(ref calls);
            tcs.TrySetResult(true);
        });

        scheduler.Schedule();
        scheduler.Schedule();
        scheduler.Schedule();

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(80);
        Assert.AreEqual(1, calls, "Rapid back-to-back schedules must coalesce into a single invocation.");
    }

    [TestMethod]
    public async Task DebounceScheduler_CancelAndDispose_SuppressPendingCallback()
    {
        int calls = 0;
        using var scheduler = new DebounceScheduler(TimeSpan.FromMilliseconds(40), () =>
        {
            System.Threading.Interlocked.Increment(ref calls);
        });

        scheduler.Schedule();
        scheduler.Cancel();
        await Task.Delay(100);
        Assert.AreEqual(0, calls, "Cancelled debounce must not fire.");

        scheduler.Schedule();
        scheduler.Dispose();
        await Task.Delay(100);
        Assert.AreEqual(0, calls, "Disposed debounce must not fire.");
    }

    // ── NavPaneLayoutPolicy ─────────────────────────────────────────────────

    [TestMethod]
    [DataRow(true, true, NavPaneLayoutPolicy.PaneLayoutMode.LeftCompact)]
    [DataRow(true, false, NavPaneLayoutPolicy.PaneLayoutMode.LeftCompact)]
    [DataRow(false, true, NavPaneLayoutPolicy.PaneLayoutMode.Left)]
    [DataRow(false, false, NavPaneLayoutPolicy.PaneLayoutMode.LeftCompact)]
    public void NavPaneLayoutPolicy_ResolvePaneLayoutMode_MatchesContract(
        bool isStreaming,
        bool isMaximized,
        NavPaneLayoutPolicy.PaneLayoutMode expected)
    {
        Assert.AreEqual(expected, NavPaneLayoutPolicy.ResolvePaneLayoutMode(isStreaming, isMaximized));
    }

    [TestMethod]
    public void NavPaneLayoutPolicy_ShouldShowDetailsOriginFallback_RequiresWindowedCollapsedDetailsWithOrigin()
    {
        Assert.IsTrue(NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(false, false, true, true));
        Assert.IsFalse(NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(true, false, true, true));
        Assert.IsFalse(NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(false, true, true, true));
        Assert.IsFalse(NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(false, false, false, true));
        Assert.IsFalse(NavPaneLayoutPolicy.ShouldShowDetailsOriginFallback(false, false, true, false));
    }

    // ── MediaSettingsBridge Decoupling ──────────────────────────────────────

    [TestMethod]
    public void AudioSettingsViewModel_RoutesDspActionsThroughIAudioEffectsController()
    {
        var settings = new AppSettings();
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockEffects = new Mock<IAudioEffectsController>();

        using var vm = new AudioSettingsViewModel(mockSettings.Object, new UiDispatcherQueue(), audioEffects: mockEffects.Object);
        vm.VoiceClarityEnabled = true;
        vm.NightModeEnabled = true;
        vm.AiEqualizerMatcherEnabled = true;
        vm.SelectedEqualizer = EqualizerPreset.BassBoost;

        mockEffects.Verify(e => e.ApplyVoiceClarity(true), Times.Once);
        mockEffects.Verify(e => e.ApplyNightMode(true), Times.Once);
        mockEffects.Verify(e => e.RefreshAiEqualizerMatch(true), Times.Once);
        mockEffects.Verify(e => e.ApplyAudioEffects(), Times.Once);
    }

    [TestMethod]
    public void VideoHdrSettingsViewModel_RoutesVideoSideEffectsThroughIVideoSettingsBridge()
    {
        var settings = new AppSettings
        {
            DefaultAspectRatio = AspectRatioOption.Auto,
            PreciseSeekThumbnails = true,
            ShowHdrBadge = true,
            HdrMode = HdrMode.Auto
        };
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(settings);
        var mockDisplay = new Mock<IDisplayManager>();
        mockDisplay.Setup(d => d.DisplayProfileSummary).Returns("SDR");
        var mockBridge = new Mock<IVideoSettingsBridge>();

        using var vm = new VideoHdrSettingsViewModel(
            mockSettings.Object,
            mockDisplay.Object,
            new UiDispatcherQueue(),
            videoBridge: mockBridge.Object);

        vm.DefaultAspectRatio = AspectRatioOption.Ratio16x9;
        vm.PreciseSeekThumbnails = false;
        vm.ShowHdrBadge = false;
        vm.SelectedHdrMode = HdrMode.ForceSdr;

        mockBridge.Verify(b => b.SetAspectRatio(AspectRatioOption.Ratio16x9), Times.Once);
        mockBridge.Verify(b => b.ClearSeekThumbnailCache(), Times.Once);
        mockBridge.Verify(b => b.SetHdrBadgeVisible(false), Times.Once);
        mockBridge.Verify(b => b.ReapplyHdrPipeline(), Times.Once);
    }

    // ── Storage Seams (Wave D) ──────────────────────────────────────────────

    [TestMethod]
    public async Task JsonPlaybackHistoryStore_RoundTripsAndHandlesMissingOrCorruptFiles()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lumiere_hist_{Guid.NewGuid():N}");
        string file = System.IO.Path.Combine(tempDir, "playback_history.json");
        try
        {
            var store = new LumiereMediaPlayer.Services.Storage.JsonPlaybackHistoryStore(file);
            Assert.AreEqual(0, (await store.LoadAsync()).Length);

            var items = new[]
            {
                new MediaItem { Id = "h1", Title = "Track A", Kind = MediaKind.Audio },
                new MediaItem { Id = "h2", Title = "Movie B", Kind = MediaKind.Video }
            };
            await store.SaveAsync(items);

            var loaded = await store.LoadAsync();
            Assert.AreEqual(2, loaded.Length);
            Assert.AreEqual("Track A", loaded[0].Title);
            Assert.AreEqual("Movie B", loaded[1].Title);

            await System.IO.File.WriteAllTextAsync(file, "{not-valid-json");
            Assert.AreEqual(0, (await store.LoadAsync()).Length);
        }
        finally
        {
            try { if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task JsonMediaCatalogStore_RoundTripsAndHandlesCorruptFile()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lumiere_cat_{Guid.NewGuid():N}");
        string file = System.IO.Path.Combine(tempDir, "library_cache.json");
        try
        {
            var store = new LumiereMediaPlayer.Services.Storage.JsonMediaCatalogStore(file);
            await store.SaveAsync([new MediaItem { Id = "c1", Title = "Clip 1", Kind = MediaKind.Video }]);

            var loaded = await store.LoadAsync();
            Assert.AreEqual(1, loaded.Count);
            Assert.AreEqual("Clip 1", loaded[0].Title);

            await System.IO.File.WriteAllTextAsync(file, "[broken");
            Assert.AreEqual(0, (await store.LoadAsync()).Count);
        }
        finally
        {
            try { if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task HistoryService_DelegatesLoadAndSaveToInjectedStore()
    {
        var saved = new List<MediaItem>();
        var mockStore = new Mock<IPlaybackHistoryStore>();
        mockStore.Setup(s => s.LoadAsync(It.IsAny<System.Threading.CancellationToken>()))
            .ReturnsAsync([new MediaItem { Id = "inj1", Title = "Injected Song", Kind = MediaKind.Audio }]);
        mockStore.Setup(s => s.SaveAsync(It.IsAny<IReadOnlyList<MediaItem>>(), It.IsAny<System.Threading.CancellationToken>()))
            .Callback<IReadOnlyList<MediaItem>, System.Threading.CancellationToken>((items, _) =>
            {
                saved.Clear();
                saved.AddRange(items);
            })
            .Returns(Task.CompletedTask);

        var service = new HistoryService(mockStore.Object);
        await service.LoadHistoryAsync();
        Assert.AreEqual(1, service.RecentlyPlayed.Count);
        Assert.AreEqual("Injected Song", service.RecentlyPlayed[0].Title);

        await service.SaveHistoryAsync();
        Assert.AreEqual(1, saved.Count);
        Assert.AreEqual("Injected Song", saved[0].Title);
    }

    // ── ViewportScalePolicy ─────────────────────────────────────────────────

    [TestMethod]
    [DataRow(0.0, 1.0)]
    [DataRow(-2.0, 1.0)]
    [DataRow(double.NaN, 1.0)]
    [DataRow(1.5, 1.5)]
    public void ViewportScalePolicy_NormalizeScale_GuardsInvalidValues(double input, double expected)
    {
        Assert.AreEqual(expected, ViewportScalePolicy.NormalizeScale(input), 1e-6);
    }

    [TestMethod]
    public void ViewportScalePolicy_ResolveScaledViewport_UsesDisplayBoundsThenActualThenDefaults()
    {
        var scaled = ViewportScalePolicy.ResolveScaledViewport(2560, 1440, 1280, 720, 1.25);
        Assert.AreEqual(2048.0, scaled.Width, 1e-6);
        Assert.AreEqual(1152.0, scaled.Height, 1e-6);

        var actualFallback = ViewportScalePolicy.ResolveScaledViewport(0, 0, 1024, 768, 2.0);
        Assert.AreEqual(1024.0, actualFallback.Width, 1e-6);
        Assert.AreEqual(768.0, actualFallback.Height, 1e-6);

        var defaults = ViewportScalePolicy.ResolveScaledViewport(0, 0, 0, 0, 0.0, 1920, 1080);
        Assert.AreEqual(1920.0, defaults.Width, 1e-6);
        Assert.AreEqual(1080.0, defaults.Height, 1e-6);
    }
}
