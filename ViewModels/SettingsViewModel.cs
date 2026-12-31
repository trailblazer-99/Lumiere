using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels.Settings;

namespace LumiereMediaPlayer.ViewModels;

/// <summary>
/// Root Settings ViewModel orchestrating domain-specific child viewmodels:
/// Audio, VideoHdr, Streaming, Appearance, and General.
/// Provides full backward-compatible delegation for all XAML bindings.
/// </summary>
public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IDisplayManager _displayManager;

    // ── Child ViewModels ───────────────────────────────────────────
    public AudioSettingsViewModel Audio { get; }
    public VideoHdrSettingsViewModel VideoHdr { get; }
    public StreamingSettingsViewModel Streaming { get; }
    public AppearanceSettingsViewModel Appearance { get; }
    public GeneralSettingsViewModel General { get; }

    public SettingsViewModel(
        ISettingsService settingsService,
        IDisplayManager displayManager,
        AudioSettingsViewModel audio,
        VideoHdrSettingsViewModel videoHdr,
        StreamingSettingsViewModel streaming,
        AppearanceSettingsViewModel appearance,
        GeneralSettingsViewModel general)
    {
        _settingsService = settingsService;
        _displayManager = displayManager;

        Audio = audio;
        VideoHdr = videoHdr;
        Streaming = streaming;
        Appearance = appearance;
        General = general;

        Audio.PropertyChanged += OnChildPropertyChanged;
        VideoHdr.PropertyChanged += OnChildPropertyChanged;
        Streaming.PropertyChanged += OnChildPropertyChanged;
        Appearance.PropertyChanged += OnChildPropertyChanged;
        General.PropertyChanged += OnChildPropertyChanged;
    }

    public SettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager)
        : this(
            settingsService,
            displayManager,
            new AudioSettingsViewModel(settingsService),
            new VideoHdrSettingsViewModel(settingsService, displayManager),
            new StreamingSettingsViewModel(settingsService),
            new AppearanceSettingsViewModel(settingsService),
            new GeneralSettingsViewModel(settingsService))
    {
    }

    public SettingsViewModel(ISettingsService settingsService)
        : this(settingsService, AppServices.DisplayManager)
    {
    }

    public SettingsViewModel()
        : this(AppServices.Settings, AppServices.DisplayManager)
    {
    }

    private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == null) return;

        OnPropertyChanged(e.PropertyName);


    }

    public void Dispose()
    {
        Audio.PropertyChanged -= OnChildPropertyChanged;
        VideoHdr.PropertyChanged -= OnChildPropertyChanged;
        Streaming.PropertyChanged -= OnChildPropertyChanged;
        Appearance.PropertyChanged -= OnChildPropertyChanged;
        General.PropertyChanged -= OnChildPropertyChanged;

        Audio.Dispose();
        VideoHdr.Dispose();
        Streaming.Dispose();
        Appearance.Dispose();
        General.Dispose();
    }

    public void SyncFromSettings()
    {
        Audio.SyncFromSettings();
        VideoHdr.SyncFromSettings();
        Streaming.SyncFromSettings();
        Appearance.SyncFromSettings();
        General.SyncFromSettings();
    }

    // ── Appearance ─────────────────────────────────────────────────
    public AppThemeOption SelectedTheme { get => Appearance.SelectedTheme; set => Appearance.SelectedTheme = value; }
    public int SelectedThemeIndex { get => Appearance.SelectedThemeIndex; set => Appearance.SelectedThemeIndex = value; }
    public ObservableCollection<ThemePreset> ThemePresets => Appearance.ThemePresets;
    public ThemePreset? SelectedThemePreset { get => Appearance.SelectedThemePreset; set => Appearance.SelectedThemePreset = value; }
    public bool IsSelectedPresetCustom => Appearance.IsSelectedPresetCustom;
    public AppThemeBackdrop SelectedBackdrop { get => Appearance.SelectedBackdrop; set => Appearance.SelectedBackdrop = value; }
    public int SelectedBackdropIndex { get => Appearance.SelectedBackdropIndex; set => Appearance.SelectedBackdropIndex = value; }
    public bool IsBackdropStudioSelected => Appearance.IsBackdropStudioSelected;
    public bool IsLumenBackdropSelected => Appearance.IsLumenBackdropSelected;
    public LumenBackgroundMode SelectedLumenBackgroundMode { get => Appearance.SelectedLumenBackgroundMode; set => Appearance.SelectedLumenBackgroundMode = value; }
    public int SelectedLumenBackgroundModeIndex { get => Appearance.SelectedLumenBackgroundModeIndex; set => Appearance.SelectedLumenBackgroundModeIndex = value; }
    public string SelectedLumenBackgroundModeDescription => Appearance.SelectedLumenBackgroundModeDescription;
    public double LumenBackgroundSoftness { get => Appearance.LumenBackgroundSoftness; set => Appearance.LumenBackgroundSoftness = value; }
    public string LumenBackgroundSoftnessText => Appearance.LumenBackgroundSoftnessText;
    public bool IsDesktopWallpaperMode => Appearance.IsDesktopWallpaperMode;
    public bool IsLiveDesktopWarningVisible => Appearance.IsLiveDesktopWarningVisible;
    public bool IsLumenBackgroundSoftnessVisible => Appearance.IsLumenBackgroundSoftnessVisible;
    public string LumenDesktopFallbackMessage => Appearance.LumenDesktopFallbackMessage;
    public string LumenDesktopStatusDetail => Appearance.LumenDesktopStatusDetail;
    public bool HasLumenDesktopFallbackMessage => Appearance.HasLumenDesktopFallbackMessage;
    public bool CanRetryLiveDesktop => Appearance.CanRetryLiveDesktop;
    public IRelayCommand RetryLiveDesktopCommand => Appearance.RetryLiveDesktopCommand;
    public IRelayCommand RefreshWallpaperCommand => Appearance.RefreshWallpaperCommand;
    public AppThemeBackdrop StudioWindowBase { get => Appearance.StudioWindowBase; set => Appearance.StudioWindowBase = value; }
    public int SelectedStudioWindowBaseIndex { get => Appearance.SelectedStudioWindowBaseIndex; set => Appearance.SelectedStudioWindowBaseIndex = value; }
    public StudioNavRailStyle StudioNavRail { get => Appearance.StudioNavRail; set => Appearance.StudioNavRail = value; }
    public int SelectedStudioNavRailIndex { get => Appearance.SelectedStudioNavRailIndex; set => Appearance.SelectedStudioNavRailIndex = value; }
    public StudioCanvasStyle StudioCanvas { get => Appearance.StudioCanvas; set => Appearance.StudioCanvas = value; }
    public int SelectedStudioCanvasIndex { get => Appearance.SelectedStudioCanvasIndex; set => Appearance.SelectedStudioCanvasIndex = value; }
    public StudioTransportBarStyle StudioTransportBar { get => Appearance.StudioTransportBar; set => Appearance.StudioTransportBar = value; }
    public int SelectedStudioTransportBarIndex { get => Appearance.SelectedStudioTransportBarIndex; set => Appearance.SelectedStudioTransportBarIndex = value; }
    public AccentColorOption SelectedAccentColor { get => Appearance.SelectedAccentColor; set => Appearance.SelectedAccentColor = value; }
    public int SelectedAccentColorIndex { get => Appearance.SelectedAccentColorIndex; set => Appearance.SelectedAccentColorIndex = value; }
    public Windows.UI.Color CurrentAccentColor { get => Appearance.CurrentAccentColor; set => Appearance.CurrentAccentColor = value; }
    public bool IsCustomAccentExpanded { get => Appearance.IsCustomAccentExpanded; set => Appearance.IsCustomAccentExpanded = value; }
    public bool AlwaysShowTransportBar { get => Appearance.AlwaysShowTransportBar; set => Appearance.AlwaysShowTransportBar = value; }
    public FullscreenControlsScheme SelectedFullscreenControlsScheme { get => Appearance.SelectedFullscreenControlsScheme; set => Appearance.SelectedFullscreenControlsScheme = value; }
    public int SelectedFullscreenControlsSchemeIndex { get => Appearance.SelectedFullscreenControlsSchemeIndex; set => Appearance.SelectedFullscreenControlsSchemeIndex = value; }
    public bool LumenRefraction { get => Appearance.LumenRefraction; set => Appearance.LumenRefraction = value; }
    public bool IsLumenParametersVisible => Appearance.IsLumenParametersVisible;
    public LumenStylePreset SelectedLumenPreset { get => Appearance.SelectedLumenPreset; set => Appearance.SelectedLumenPreset = value; }
    public int SelectedLumenPresetIndex { get => Appearance.SelectedLumenPresetIndex; set => Appearance.SelectedLumenPresetIndex = value; }
    public string SelectedLumenPresetDescription => Appearance.SelectedLumenPresetDescription;
    public CardOrientation SelectedCardOrientation { get => Appearance.SelectedCardOrientation; set => Appearance.SelectedCardOrientation = value; }
    public int SelectedCardOrientationIndex { get => Appearance.SelectedCardOrientationIndex; set => Appearance.SelectedCardOrientationIndex = value; }

    public bool IsBatterySaverActive { get => Appearance.IsBatterySaverActive; set => Appearance.IsBatterySaverActive = value; }

    public IRelayCommand<string?> SavePresetCommand => Appearance.SavePresetCommand;
    public void SavePreset(string? presetName) => Appearance.SavePreset(presetName);
    public ThemePreset? SaveCurrentAsPreset(string presetName) => Appearance.SaveCurrentAsPreset(presetName);
    public IRelayCommand<ThemePreset?> DeletePresetCommand => Appearance.DeletePresetCommand;
    public void DeletePreset(ThemePreset? preset) => Appearance.DeletePreset(preset);
    public void DeleteCustomPreset(ThemePreset preset) => Appearance.DeleteCustomPreset(preset);

    // ── Audio ──────────────────────────────────────────────────────
    public EqualizerPreset SelectedEqualizer { get => Audio.SelectedEqualizer; set => Audio.SelectedEqualizer = value; }
    public int SelectedEqualizerIndex { get => Audio.SelectedEqualizerIndex; set => Audio.SelectedEqualizerIndex = value; }
    public string SelectedReverbPreset { get => Audio.SelectedReverbPreset; set => Audio.SelectedReverbPreset = value; }
    public int SelectedReverbPresetIndex { get => Audio.SelectedReverbPresetIndex; set => Audio.SelectedReverbPresetIndex = value; }
    public double DefaultVolume { get => Audio.DefaultVolume; set => Audio.DefaultVolume = value; }
    public string DefaultVolumeText => Audio.DefaultVolumeText;
    public bool EnableSoundEffects { get => Audio.EnableSoundEffects; set => Audio.EnableSoundEffects = value; }
    public bool CrossfadeEnabled { get => Audio.CrossfadeEnabled; set => Audio.CrossfadeEnabled = value; }
    public int CrossfadeDuration { get => Audio.CrossfadeDuration; set => Audio.CrossfadeDuration = value; }
    public string CrossfadeDurationText => Audio.CrossfadeDurationText;
    public bool AutoAdvanceToNextTrack { get => Audio.AutoAdvanceToNextTrack; set => Audio.AutoAdvanceToNextTrack = value; }
    public bool VoiceClarityEnabled { get => Audio.VoiceClarityEnabled; set => Audio.VoiceClarityEnabled = value; }
    public bool NightModeEnabled { get => Audio.NightModeEnabled; set => Audio.NightModeEnabled = value; }
    public bool AiEqualizerMatcherEnabled { get => Audio.AiEqualizerMatcherEnabled; set => Audio.AiEqualizerMatcherEnabled = value; }

    // ── Video & HDR ────────────────────────────────────────────────
    public AspectRatioOption DefaultAspectRatio { get => VideoHdr.DefaultAspectRatio; set => VideoHdr.DefaultAspectRatio = value; }
    public int SelectedAspectRatioIndex { get => VideoHdr.SelectedAspectRatioIndex; set => VideoHdr.SelectedAspectRatioIndex = value; }
    public bool EnableHoverVideoPreview { get => VideoHdr.EnableHoverVideoPreview; set => VideoHdr.EnableHoverVideoPreview = value; }
    public bool PreciseSeekThumbnails { get => VideoHdr.PreciseSeekThumbnails; set => VideoHdr.PreciseSeekThumbnails = value; }
    public GpuPreference SelectedGpuPreference { get => VideoHdr.SelectedGpuPreference; set => VideoHdr.SelectedGpuPreference = value; }
    public int SelectedGpuPreferenceIndex { get => VideoHdr.SelectedGpuPreferenceIndex; set => VideoHdr.SelectedGpuPreferenceIndex = value; }
    public string GpuSummaryText { get => VideoHdr.GpuSummaryText; set => VideoHdr.GpuSummaryText = value; }
    public bool IsGpuRestartNoticeVisible => VideoHdr.IsGpuRestartNoticeVisible;
    public string IntegratedGpuOptionText { get => VideoHdr.IntegratedGpuOptionText; set => VideoHdr.IntegratedGpuOptionText = value; }
    public string DiscreteGpuOptionText { get => VideoHdr.DiscreteGpuOptionText; set => VideoHdr.DiscreteGpuOptionText = value; }
    public bool IsDualGpuDetected { get => VideoHdr.IsDualGpuDetected; set => VideoHdr.IsDualGpuDetected = value; }
    public HdrMode SelectedHdrMode { get => VideoHdr.SelectedHdrMode; set => VideoHdr.SelectedHdrMode = value; }
    public int SelectedHdrModeIndex { get => VideoHdr.SelectedHdrModeIndex; set => VideoHdr.SelectedHdrModeIndex = value; }
    public ToneMappingMode SelectedToneMappingMode { get => VideoHdr.SelectedToneMappingMode; set => VideoHdr.SelectedToneMappingMode = value; }
    public int SelectedToneMappingModeIndex { get => VideoHdr.SelectedToneMappingModeIndex; set => VideoHdr.SelectedToneMappingModeIndex = value; }
    public bool AutoBoostHdrBrightness { get => VideoHdr.AutoBoostHdrBrightness; set => VideoHdr.AutoBoostHdrBrightness = value; }
    public bool ShowHdrBadge { get => VideoHdr.ShowHdrBadge; set => VideoHdr.ShowHdrBadge = value; }
    public string ActiveDisplayProfileSummary => VideoHdr.ActiveDisplayProfileSummary;
    public string ActiveVideoPipelineSummary => VideoHdr.ActiveVideoPipelineSummary;

    // ── Streaming & AI ─────────────────────────────────────────────
    public bool UseLocationForRegion { get => Streaming.UseLocationForRegion; set => Streaming.UseLocationForRegion = value; }
    public string LocationRegionStatusText => Streaming.LocationRegionStatusText;
    public bool IsLocationAccessDenied => Streaming.IsLocationAccessDenied;
    public bool HasLocationRegionStatus => Streaming.HasLocationRegionStatus;
    public bool AutoHideTransportBarInStreaming { get => Streaming.AutoHideTransportBarInStreaming; set => Streaming.AutoHideTransportBarInStreaming = value; }
    public bool AiLyricsTranslationEnabled { get => Streaming.AiLyricsTranslationEnabled; set => Streaming.AiLyricsTranslationEnabled = value; }
    public string AiTranslationTargetLanguage { get => Streaming.AiTranslationTargetLanguage; set => Streaming.AiTranslationTargetLanguage = value; }
    public int SelectedAiTranslationLanguageIndex { get => Streaming.SelectedAiTranslationLanguageIndex; set => Streaming.SelectedAiTranslationLanguageIndex = value; }
    public bool AiSemanticSearchEnabled { get => Streaming.AiSemanticSearchEnabled; set => Streaming.AiSemanticSearchEnabled = value; }
    public string GeminiApiKey { get => Streaming.GeminiApiKey; set => Streaming.GeminiApiKey = value; }
    public bool UseLocalAi { get => Streaming.UseLocalAi; set => Streaming.UseLocalAi = value; }
    public string OllamaModelName { get => Streaming.OllamaModelName; set => Streaming.OllamaModelName = value; }
    public string AiConnectionStatus { get => Streaming.AiConnectionStatus; set => Streaming.AiConnectionStatus = value; }
    public bool IsTestingAi { get => Streaming.IsTestingAi; set => Streaming.IsTestingAi = value; }
    public bool? IsAiConnected { get => Streaming.IsAiConnected; set => Streaming.IsAiConnected = value; }
    public bool HasAiConnectionSuccess => Streaming.HasAiConnectionSuccess;
    public bool HasAiConnectionError => Streaming.HasAiConnectionError;
    public bool HasAiConnectionPending => Streaming.HasAiConnectionPending;
    public bool IsLocalAiSupported { get => Streaming.IsLocalAiSupported; set => Streaming.IsLocalAiSupported = value; }
    public string LocalAiHardwareSuggestion { get => Streaming.LocalAiHardwareSuggestion; set => Streaming.LocalAiHardwareSuggestion = value; }
    public IAsyncRelayCommand TestAiConnectionCommand => Streaming.TestAiConnectionCommand;

    // ── General ────────────────────────────────────────────────────
    public bool AutoplayOnLaunch { get => General.AutoplayOnLaunch; set => General.AutoplayOnLaunch = value; }
    public bool ResumePlaybackPosition { get => General.ResumePlaybackPosition; set => General.ResumePlaybackPosition = value; }
    public int SkipForwardInterval { get => General.SkipForwardInterval; set => General.SkipForwardInterval = value; }
    public int SkipBackwardInterval { get => General.SkipBackwardInterval; set => General.SkipBackwardInterval = value; }
    public int SkipForwardIndex { get => General.SkipForwardIndex; set => General.SkipForwardIndex = value; }
    public int SkipBackwardIndex { get => General.SkipBackwardIndex; set => General.SkipBackwardIndex = value; }
    public bool RememberLastPlayedTrack { get => General.RememberLastPlayedTrack; set => General.RememberLastPlayedTrack = value; }
    public bool EnableSwipeNavigation { get => General.EnableSwipeNavigation; set => General.EnableSwipeNavigation = value; }
    public bool CreateShellShortcuts { get => General.CreateShellShortcuts; set => General.CreateShellShortcuts = value; }
    public bool IsDevelopmentDevice => General.IsDevelopmentDevice;
    public bool AutoCheckForUpdates { get => General.AutoCheckForUpdates; set => General.AutoCheckForUpdates = value; }
    public string SelectedUpdateChannel { get => General.SelectedUpdateChannel; set => General.SelectedUpdateChannel = value; }
    public int SelectedUpdateChannelIndex { get => General.SelectedUpdateChannelIndex; set => General.SelectedUpdateChannelIndex = value; }
    public bool ShowOpenFilesOnHome { get => General.ShowOpenFilesOnHome; set => General.ShowOpenFilesOnHome = value; }
    public OpenFileCorner SelectedOpenFilePositionCorner { get => General.SelectedOpenFilePositionCorner; set => General.SelectedOpenFilePositionCorner = value; }
    public int SelectedOpenFilePositionCornerIndex { get => General.SelectedOpenFilePositionCornerIndex; set => General.SelectedOpenFilePositionCornerIndex = value; }
    public bool AutomaticLibraryScan { get => General.AutomaticLibraryScan; set => General.AutomaticLibraryScan = value; }
    public bool RememberPlaybackPositionPerTrack { get => General.RememberPlaybackPositionPerTrack; set => General.RememberPlaybackPositionPerTrack = value; }
    public bool EnableAppLock { get => General.EnableAppLock; set => General.EnableAppLock = value; }
    public bool AppLockWhenMinimized { get => General.AppLockWhenMinimized; set => General.AppLockWhenMinimized = value; }
    public bool IsWindowsHelloAvailable { get => General.IsWindowsHelloAvailable; set => General.IsWindowsHelloAvailable = value; }
    public string WindowsHelloStatusText { get => General.WindowsHelloStatusText; set => General.WindowsHelloStatusText = value; }
    public bool HighContrastMode { get => General.HighContrastMode; set => General.HighContrastMode = value; }
    public double TextScale { get => General.TextScale; set => General.TextScale = value; }
    public string TextScaleText => General.TextScaleText;
    public bool IsBetaChannel => General.IsBetaChannel;
    public string AppVersionDisplay => General.AppVersionDisplay;
    public bool ReduceMotion { get => General.ReduceMotion; set => General.ReduceMotion = value; }
    public bool ScreenReaderOptimization { get => General.ScreenReaderOptimization; set => General.ScreenReaderOptimization = value; }
    public bool CaptionsAlwaysOn { get => General.CaptionsAlwaysOn; set => General.CaptionsAlwaysOn = value; }
    public bool VisualNotificationsForSound { get => General.VisualNotificationsForSound; set => General.VisualNotificationsForSound = value; }
    public bool KeyboardNavigationHighlight { get => General.KeyboardNavigationHighlight; set => General.KeyboardNavigationHighlight = value; }
    public int FocusIndicatorThickness { get => General.FocusIndicatorThickness; set => General.FocusIndicatorThickness = value; }
    public string FocusIndicatorThicknessText => General.FocusIndicatorThicknessText;
    public bool AutoReadControls { get => General.AutoReadControls; set => General.AutoReadControls = value; }
    public bool LargerClickTargets { get => General.LargerClickTargets; set => General.LargerClickTargets = value; }
    public ColorBlindMode SelectedColorBlindMode { get => General.SelectedColorBlindMode; set => General.SelectedColorBlindMode = value; }
    public int SelectedColorBlindModeIndex { get => General.SelectedColorBlindModeIndex; set => General.SelectedColorBlindModeIndex = value; }
    public bool IsCheckingForUpdates { get => General.IsCheckingForUpdates; set => General.IsCheckingForUpdates = value; }
    public bool IsUpdateAvailable { get => General.IsUpdateAvailable; set => General.IsUpdateAvailable = value; }
    public bool IsInstallingUpdate { get => General.IsInstallingUpdate; set => General.IsInstallingUpdate = value; }
    public string InstallButtonText { get => General.InstallButtonText; set => General.InstallButtonText = value; }
    public string UpdateStatusText { get => General.UpdateStatusText; set => General.UpdateStatusText = value; }
    public string LatestVersion { get => General.LatestVersion; set => General.LatestVersion = value; }
    public string ReleaseNotes { get => General.ReleaseNotes; set => General.ReleaseNotes = value; }
    public bool HasReleaseNotes => General.HasReleaseNotes;
    public bool IsNoUpdatesAvailable { get => General.IsNoUpdatesAvailable; set => General.IsNoUpdatesAvailable = value; }
    public IReadOnlyList<string> LibraryFolders { get => General.LibraryFolders; set => General.LibraryFolders = value; }
    public bool HasNoLibraryFolders => General.HasNoLibraryFolders;
    public string SupportedAudioFormatsDisplay => MediaFormatRegistry.AudioDisplaySummary;
    public string SupportedVideoFormatsDisplay => MediaFormatRegistry.VideoDisplaySummary;
    public string SupportedSubtitleFormatsDisplay => MediaFormatRegistry.SubtitleDisplaySummary;
    public bool CanCheckForUpdates => General.CanCheckForUpdates;
    public bool CanInstallUpdate => General.CanInstallUpdate;
    public bool CanCancelInstallUpdate => General.CanCancelInstallUpdate;

    public event Action<string?>? NoUpdatesDetected
    {
        add => General.NoUpdatesDetected += value;
        remove => General.NoUpdatesDetected -= value;
    }

    public IAsyncRelayCommand CheckForUpdatesCommand => General.CheckForUpdatesCommand;
    public IAsyncRelayCommand InstallUpdateCommand => General.InstallUpdateCommand;
    public IRelayCommand CancelInstallUpdateCommand => General.CancelInstallUpdateCommand;
    public void ApplyUpdateInfo(AppUpdateInfo info) => General.ApplyUpdateInfo(info);
    public IRelayCommand<string?> RemoveFolderCommand => General.RemoveFolderCommand;
    public void AddFolder(string path) => General.AddFolder(path);
    public IRelayCommand FactoryResetCommand => General.FactoryResetCommand;
    public IAsyncRelayCommand ResetHistoryAndCacheCommand => General.ResetHistoryAndCacheCommand;
    public IRelayCommand ClearSearchHistoryCommand => General.ClearSearchHistoryCommand;
    public IAsyncRelayCommand ClearRecentFilesCommand => General.ClearRecentFilesCommand;
    public IAsyncRelayCommand OpenWindowsSignInSettingsCommand => General.OpenWindowsSignInSettingsCommand;
}
