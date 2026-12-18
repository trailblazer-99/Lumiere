using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels.Settings;

/// <summary>
/// Domain ViewModel managing application updates, library folders, shell shortcuts,
/// accessibility options, privacy/app lock, and cache/history maintenance.
/// </summary>
public partial class GeneralSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly EventHandler _settingsChangedHandler;
    private readonly Action<AppUpdateInfo> _updateCheckedHandler;
    private readonly Microsoft.UI.Xaml.DispatcherTimer? _textScaleDebounceTimer;
    private readonly Microsoft.UI.Xaml.DispatcherTimer? _focusThicknessDebounceTimer;
    private bool _hasPendingTextScaleSave;
    private bool _hasPendingFocusThicknessSave;
    private bool _isSyncing;
    private volatile bool _isDisposed;
    private string _downloadUri = string.Empty;
    private bool _isApplyingUpdateInfo;
    private bool _suppressNextNoUpdateToast;
    private System.Threading.CancellationTokenSource? _installCts;

    public bool IsDevelopmentDevice => UpdateService.IsDevelopmentDevice;

    [ObservableProperty] public partial bool AutoplayOnLaunch { get; set; }
    [ObservableProperty] public partial bool ResumePlaybackPosition { get; set; }
    [ObservableProperty] public partial int SkipForwardInterval { get; set; }
    [ObservableProperty] public partial int SkipBackwardInterval { get; set; }
    [ObservableProperty] public partial bool RememberLastPlayedTrack { get; set; }
    [ObservableProperty] public partial bool EnableSwipeNavigation { get; set; }
    [ObservableProperty] public partial bool CreateShellShortcuts { get; set; }

    [ObservableProperty] public partial bool AutoCheckForUpdates { get; set; }
    [ObservableProperty] public partial string SelectedUpdateChannel { get; set; } = UpdateService.StableChannelName;
    [ObservableProperty] public partial bool ShowOpenFilesOnHome { get; set; }
    [ObservableProperty] public partial OpenFileCorner SelectedOpenFilePositionCorner { get; set; }

    [ObservableProperty] public partial bool AutomaticLibraryScan { get; set; }
    [ObservableProperty] public partial bool RememberPlaybackPositionPerTrack { get; set; }
    [ObservableProperty] public partial bool EnableAppLock { get; set; }
    [ObservableProperty] public partial bool AppLockWhenMinimized { get; set; }
    [ObservableProperty] public partial bool IsWindowsHelloAvailable { get; set; }
    [ObservableProperty] public partial string WindowsHelloStatusText { get; set; } = string.Empty;

    [ObservableProperty] public partial bool HighContrastMode { get; set; }
    [ObservableProperty] public partial double TextScale { get; set; }
    [ObservableProperty] public partial bool ReduceMotion { get; set; }
    [ObservableProperty] public partial bool ScreenReaderOptimization { get; set; }
    [ObservableProperty] public partial bool CaptionsAlwaysOn { get; set; }
    [ObservableProperty] public partial bool VisualNotificationsForSound { get; set; }
    [ObservableProperty] public partial bool KeyboardNavigationHighlight { get; set; }
    [ObservableProperty] public partial int FocusIndicatorThickness { get; set; }
    [ObservableProperty] public partial bool AutoReadControls { get; set; }
    [ObservableProperty] public partial bool LargerClickTargets { get; set; }
    [ObservableProperty] public partial ColorBlindMode SelectedColorBlindMode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsCheckingForUpdates { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    public partial bool IsUpdateAvailable { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(CanCancelInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelInstallUpdateCommand))]
    public partial bool IsInstallingUpdate { get; set; }

    [ObservableProperty]
    public partial string InstallButtonText { get; set; } = "Update";

    public event Action<string?>? NoUpdatesDetected;

    [ObservableProperty] public partial string UpdateStatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial string LatestVersion { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    public partial string ReleaseNotes { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsNoUpdatesAvailable { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoLibraryFolders))]
    public partial IReadOnlyList<string> LibraryFolders { get; set; } = [];

    public bool HasNoLibraryFolders => LibraryFolders == null || LibraryFolders.Count == 0;
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotes);

    public bool CanCheckForUpdates => !IsCheckingForUpdates && !IsInstallingUpdate;
    public bool CanInstallUpdate => IsUpdateAvailable && !IsCheckingForUpdates && !IsInstallingUpdate;
    public bool CanCancelInstallUpdate => IsInstallingUpdate;

    private static readonly int[] SkipIntervals = [5, 10, 15, 30, 45, 60];

    public int SkipForwardIndex
    {
        get { int idx = Array.IndexOf(SkipIntervals, SkipForwardInterval); return idx >= 0 ? idx : 3; }
        set { if (value >= 0 && value < SkipIntervals.Length) SkipForwardInterval = SkipIntervals[value]; }
    }

    public int SkipBackwardIndex
    {
        get { int idx = Array.IndexOf(SkipIntervals, SkipBackwardInterval); return idx >= 0 ? idx : 1; }
        set { if (value >= 0 && value < SkipIntervals.Length) SkipBackwardInterval = SkipIntervals[value]; }
    }

    public string FocusIndicatorThicknessText => $"{FocusIndicatorThickness}px";
    public string TextScaleText => $"{(int)Math.Round(TextScale * 100)}%";
    public bool IsBetaChannel => UpdateService.IsBetaBuild;
    public string AppTitleDisplay => UpdateService.GetAppDisplayTitle();
    public string AppVersionDisplay => IsBetaChannel
        ? $"Version {UpdateService.GetCurrentPackageDisplayVersion()} (Beta)  •  Built with WinUI 3 & .NET 10"
        : $"Version {UpdateService.GetCurrentPackageDisplayVersion()}  •  Built with WinUI 3 & .NET 10";

    public int SelectedOpenFilePositionCornerIndex
    {
        get => (int)SelectedOpenFilePositionCorner;
        set { if (value >= 0 && SelectedOpenFilePositionCorner != (OpenFileCorner)value) SelectedOpenFilePositionCorner = (OpenFileCorner)value; }
    }

    public int SelectedUpdateChannelIndex
    {
        get => string.Equals(SelectedUpdateChannel, UpdateService.BetaChannelName, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        set
        {
            string next = value == 1 ? UpdateService.BetaChannelName : UpdateService.StableChannelName;
            if (!string.Equals(SelectedUpdateChannel, next, StringComparison.OrdinalIgnoreCase))
            {
                SelectedUpdateChannel = next;
            }
        }
    }

    public int SelectedColorBlindModeIndex
    {
        get => (int)SelectedColorBlindMode;
        set { if (value >= 0 && SelectedColorBlindMode != (ColorBlindMode)value) SelectedColorBlindMode = (ColorBlindMode)value; }
    }

    public GeneralSettingsViewModel(ISettingsService settingsService)
    {
        _settingsService = settingsService;

        try
        {
            _textScaleDebounceTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _textScaleDebounceTimer.Tick += (s, e) =>
            {
                _textScaleDebounceTimer.Stop();
                _hasPendingTextScaleSave = false;
                SaveAndApplyAccessibility();
            };

            _focusThicknessDebounceTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _focusThicknessDebounceTimer.Tick += (s, e) =>
            {
                _focusThicknessDebounceTimer.Stop();
                _hasPendingFocusThicknessSave = false;
                SaveAndApplyAccessibility();
            };
        }
        catch
        {
            // Running in non-UI / unit test execution environment
        }

        SyncFromSettings();
        _settingsChangedHandler = (_, _) => App.DispatchToMainUiThread(() =>
        {
            if (!_isDisposed) SyncFromSettings();
        });
        _settingsService.SettingsChanged += _settingsChangedHandler;

        _ = CheckWindowsHelloStatusAsync();

        UpdateStatusText = IsBetaChannel
            ? $"Current version: v{UpdateService.GetCurrentPackageDisplayVersion()} (Beta)"
            : $"Current version: v{UpdateService.GetCurrentPackageDisplayVersion()}";
        if (UpdateService.LastCheckResult != null)
        {
            ApplyUpdateInfo(UpdateService.LastCheckResult);
        }

        _updateCheckedHandler = info => App.DispatchToMainUiThread(() =>
        {
            if (!_isDisposed) ApplyUpdateInfo(info);
        });
        UpdateService.UpdateChecked += _updateCheckedHandler;
    }

    public GeneralSettingsViewModel()
        : this(AppServices.Settings)
    {
    }

    public void Dispose()
    {
        _isDisposed = true;
        _settingsService.SettingsChanged -= _settingsChangedHandler;
        UpdateService.UpdateChecked -= _updateCheckedHandler;
        _installCts?.Cancel();
        _installCts?.Dispose();
        _installCts = null;
        _textScaleDebounceTimer?.Stop();
        _focusThicknessDebounceTimer?.Stop();
        if (_hasPendingTextScaleSave || _hasPendingFocusThicknessSave)
        {
            _hasPendingTextScaleSave = false;
            _hasPendingFocusThicknessSave = false;
            SaveAndApplyAccessibility();
        }
    }

    public void SyncFromSettings()
    {
        _isSyncing = true;
        var c = _settingsService.Current;

        AutoplayOnLaunch = c.AutoplayOnLaunch;
        ResumePlaybackPosition = c.ResumePlaybackPosition;
        SkipForwardInterval = c.SkipForwardInterval;
        SkipBackwardInterval = c.SkipBackwardInterval;
        RememberLastPlayedTrack = c.RememberLastPlayedTrack;
        EnableSwipeNavigation = c.EnableSwipeNavigation;
        CreateShellShortcuts = c.CreateShellShortcuts;

        ShowOpenFilesOnHome = c.ShowOpenFilesOnHome;
        SelectedOpenFilePositionCorner = c.OpenFilePositionCorner;

        AutomaticLibraryScan = c.AutomaticLibraryScan;
        AutoCheckForUpdates = c.AutoCheckForUpdates;
        SelectedUpdateChannel = UpdateService.NormalizeReleaseChannel(c.UpdateChannel);

        RememberPlaybackPositionPerTrack = c.RememberPlaybackPositionPerTrack;
        EnableAppLock = c.EnableAppLock;
        AppLockWhenMinimized = c.AppLockWhenMinimized;

        HighContrastMode = c.HighContrastMode;
        TextScale = c.TextScale;
        ReduceMotion = c.ReduceMotion;
        ScreenReaderOptimization = c.ScreenReaderOptimization;
        CaptionsAlwaysOn = c.CaptionsAlwaysOn;
        VisualNotificationsForSound = c.VisualNotificationsForSound;
        KeyboardNavigationHighlight = c.KeyboardNavigationHighlight;
        FocusIndicatorThickness = c.FocusIndicatorThickness;
        AutoReadControls = c.AutoReadControls;
        LargerClickTargets = c.LargerClickTargets;
        SelectedColorBlindMode = c.ColorBlindMode;

        LibraryFolders = c.LibraryFolders.ToList();

        _isSyncing = false;

        OnPropertyChanged(nameof(SkipForwardIndex));
        OnPropertyChanged(nameof(SkipBackwardIndex));
        OnPropertyChanged(nameof(SelectedOpenFilePositionCornerIndex));
        OnPropertyChanged(nameof(SelectedUpdateChannelIndex));
        OnPropertyChanged(nameof(SelectedColorBlindModeIndex));
        OnPropertyChanged(nameof(FocusIndicatorThicknessText));
        OnPropertyChanged(nameof(TextScaleText));

        try
        {
            AccessibilityHelper.Apply(c);
        }
        catch
        {
            // Non-UI context or unit testing environment
        }
    }

    public void ApplyUpdateInfo(AppUpdateInfo info)
    {
        if (info == null || _isApplyingUpdateInfo) return;
        _isApplyingUpdateInfo = true;
        try
        {
            ReleaseNotes = info.ReleaseNotes ?? string.Empty;

            if (info.IsDevelopmentDevice)
            {
                IsUpdateAvailable = false;
                if (info.CheckSucceeded && !string.IsNullOrWhiteSpace(info.LatestVersion))
                {
                    IsNoUpdatesAvailable = true;
                    UpdateStatusText = $"Authoring device build (v{info.CurrentVersion}, {info.InstalledChannel}). Latest {info.Channel} release is v{info.LatestVersion}.";
                }
                else
                {
                    IsNoUpdatesAvailable = false;
                    UpdateStatusText = !string.IsNullOrWhiteSpace(info.StatusMessage)
                        ? info.StatusMessage
                        : $"Authoring device build (v{info.CurrentVersion}). Unable to reach update servers.";
                }
                return;
            }

            if (!info.CheckSucceeded && string.IsNullOrWhiteSpace(info.LatestVersion))
            {
                IsUpdateAvailable = false;
                IsNoUpdatesAvailable = false;
                UpdateStatusText = !string.IsNullOrWhiteSpace(info.StatusMessage)
                    ? info.StatusMessage
                    : (string.IsNullOrWhiteSpace(info.CurrentVersion)
                        ? "Unable to reach update servers. Please try again later."
                        : $"Unable to reach update servers (Current version: v{info.CurrentVersion}).");
                return;
            }

            if (info.IsUpdateAvailable)
            {
                IsUpdateAvailable = true;
                IsNoUpdatesAvailable = false;
                InstallButtonText = info.IsChannelSwitch ? $"Switch to {info.Channel}" : "Update";
                string version = info.LatestVersion ?? string.Empty;
                if (!string.IsNullOrEmpty(version) && !version.StartsWith('v') && !version.StartsWith('V'))
                {
                    version = $"v{version}";
                }
                if (info.IsChannelSwitch)
                {
                    UpdateStatusText = info.IsDowngradeRequired && !string.IsNullOrWhiteSpace(info.StatusMessage)
                        ? info.StatusMessage
                        : (!string.IsNullOrWhiteSpace(info.ReleaseTitle)
                            ? $"Switch to {info.Channel}: {version} — {info.ReleaseTitle}"
                            : $"Switch to {info.Channel}: {version}");
                }
                else
                {
                    UpdateStatusText = !string.IsNullOrWhiteSpace(info.ReleaseTitle)
                        ? $"{version} — {info.ReleaseTitle}"
                        : version;
                }
                LatestVersion = info.LatestVersion ?? string.Empty;
                _downloadUri = info.DownloadUri ?? string.Empty;
                App.MainWindowInstance?.ShowUpdateNotification(info);
            }
            else if (info.CheckSucceeded || !string.IsNullOrEmpty(info.LatestVersion))
            {
                IsUpdateAvailable = false;
                IsNoUpdatesAvailable = true;
                UpdateStatusText = string.IsNullOrWhiteSpace(info.LatestVersion) && !string.IsNullOrWhiteSpace(info.StatusMessage)
                    ? info.StatusMessage
                    : $"No Updates: You're on the latest version (v{info.CurrentVersion}).";
                App.MainWindowInstance?.ClearUpdateNotification();
            }
        }
        finally
        {
            _isApplyingUpdateInfo = false;
        }
    }

    public async System.Threading.Tasks.Task CheckWindowsHelloStatusAsync()
    {
        var availability = await WindowsHelloHelper.CheckAvailabilityAsync();
        App.MainDispatcher?.TryEnqueue(() =>
        {
            IsWindowsHelloAvailable = (availability == Windows.Security.Credentials.UI.UserConsentVerifierAvailability.Available);
            WindowsHelloStatusText = WindowsHelloHelper.GetAvailabilityDescription(availability);
        });
    }

    partial void OnAutoCheckForUpdatesChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutoCheckForUpdates = value;
            _settingsService.Save();
            if (value && !_isDisposed && !IsDevelopmentDevice && App.MainDispatcher != null)
            {
                _suppressNextNoUpdateToast = true;
                _ = CheckForUpdatesAsync();
            }
        }
    }

    partial void OnSelectedUpdateChannelChanged(string value)
    {
        OnPropertyChanged(nameof(SelectedUpdateChannelIndex));
        if (_isSyncing) return;

        string normalized = UpdateService.NormalizeReleaseChannel(value);
        if (!string.Equals(SelectedUpdateChannel, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _isSyncing = true;
            SelectedUpdateChannel = normalized;
            _isSyncing = false;
            OnPropertyChanged(nameof(SelectedUpdateChannelIndex));
        }

        _settingsService.Current.UpdateChannel = normalized;
        _settingsService.Save();

        if (!_isDisposed && !IsCheckingForUpdates && !IsInstallingUpdate && App.MainDispatcher != null)
        {
            _suppressNextNoUpdateToast = true;
            _ = CheckForUpdatesAsync();
        }
    }

    partial void OnAutoplayOnLaunchChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutoplayOnLaunch = value;
            _settingsService.Save();
        }
    }

    partial void OnResumePlaybackPositionChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ResumePlaybackPosition = value;
            _settingsService.Current.RememberPlaybackPositionPerTrack = value;
            _settingsService.Save();
            RememberPlaybackPositionPerTrack = value;
        }
    }

    partial void OnSkipForwardIntervalChanged(int value)
    {
        if (_isSyncing) return;
        _settingsService.Current.SkipForwardInterval = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SkipForwardIndex));
    }

    partial void OnSkipBackwardIntervalChanged(int value)
    {
        if (_isSyncing) return;
        _settingsService.Current.SkipBackwardInterval = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SkipBackwardIndex));
    }

    partial void OnRememberLastPlayedTrackChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.RememberLastPlayedTrack = value;
            _settingsService.Save();
            if (!value)
            {
                try
                {
                    var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings;
                    localSettings.Values.Remove("LastPlayedTrackId");
                    localSettings.Values.Remove("LastPlayedTrackFallback");
                }
                catch { }
            }
        }
    }

    partial void OnEnableSwipeNavigationChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.EnableSwipeNavigation = value;
            _settingsService.Save();
        }
    }

    partial void OnCreateShellShortcutsChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.CreateShellShortcuts = value;
        _settingsService.Save();
        if (value)
        {
            AppIconHelper.UpdateAppIcon(forceShortcutSync: true);
        }
        else
        {
            AppIconHelper.RemoveShellShortcuts();
        }
    }

    partial void OnShowOpenFilesOnHomeChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ShowOpenFilesOnHome = value;
            _settingsService.Save();
        }
    }

    partial void OnSelectedOpenFilePositionCornerChanged(OpenFileCorner value)
    {
        if (_isSyncing) return;
        _settingsService.Current.OpenFilePositionCorner = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedOpenFilePositionCornerIndex));
        OnPropertyChanged(nameof(SelectedUpdateChannelIndex));
    }

    partial void OnAutomaticLibraryScanChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutomaticLibraryScan = value;
            _settingsService.Save();
        }
    }

    partial void OnRememberPlaybackPositionPerTrackChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.RememberPlaybackPositionPerTrack = value;
            _settingsService.Save();
        }
    }

    partial void OnEnableAppLockChanged(bool value)
    {
        if (_isSyncing) return;

        var hwnd = App.MainWindowInstance != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindowInstance) : IntPtr.Zero;
        if (value)
        {
            _ = VerifyAndEnableAppLockAsync(hwnd);
        }
        else if (App.MainWindowInstance != null)
        {
            _ = VerifyAndDisableAppLockAsync(hwnd);
        }
        else
        {
            _settingsService.Current.EnableAppLock = false;
            _settingsService.Save();
            WindowsHelloStatusText = "App Lock is disabled.";
        }
    }

    private async System.Threading.Tasks.Task VerifyAndEnableAppLockAsync(IntPtr hwnd)
    {
        try
        {
            var result = await WindowsHelloHelper.RequestVerificationAsync(hwnd, "Verify your identity to enable Lumière App Lock");
            if (result == Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified)
            {
                _settingsService.Current.EnableAppLock = true;
                _settingsService.Save();
                WindowsHelloStatusText = "App Lock is active. Authentication is required to unlock Lumière.";
            }
            else
            {
                _isSyncing = true;
                EnableAppLock = false;
                _isSyncing = false;
                _settingsService.Current.EnableAppLock = false;
                _settingsService.Save();
                if (result == Windows.Security.Credentials.UI.UserConsentVerificationResult.Canceled)
                {
                    WindowsHelloStatusText = "Authentication canceled. App Lock remains off.";
                }
                else
                {
                    var avail = await WindowsHelloHelper.CheckAvailabilityAsync();
                    WindowsHelloStatusText = $"{WindowsHelloHelper.GetAvailabilityDescription(avail)}. App Lock remains off.";
                }
            }
        }
        catch (Exception ex)
        {
            _isSyncing = true;
            EnableAppLock = false;
            _isSyncing = false;
            _settingsService.Current.EnableAppLock = false;
            _settingsService.Save();
            WindowsHelloStatusText = $"Authentication error: {ex.Message}";
        }
    }

    private async System.Threading.Tasks.Task VerifyAndDisableAppLockAsync(IntPtr hwnd)
    {
        try
        {
            var availability = await WindowsHelloHelper.CheckAvailabilityAsync();
            if (availability != Windows.Security.Credentials.UI.UserConsentVerifierAvailability.Available)
            {
                _settingsService.Current.EnableAppLock = false;
                _settingsService.Save();
                WindowsHelloStatusText = $"{WindowsHelloHelper.GetAvailabilityDescription(availability)}. App Lock disabled.";
                return;
            }

            var result = await WindowsHelloHelper.RequestVerificationAsync(hwnd, "Verify your identity to disable Lumière App Lock");
            if (result == Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified)
            {
                _settingsService.Current.EnableAppLock = false;
                _settingsService.Save();
                WindowsHelloStatusText = "App Lock is disabled.";
            }
            else
            {
                _isSyncing = true;
                EnableAppLock = true;
                _isSyncing = false;
                _settingsService.Current.EnableAppLock = true;
                _settingsService.Save();
                WindowsHelloStatusText = result == Windows.Security.Credentials.UI.UserConsentVerificationResult.Canceled
                    ? "Authentication canceled. App Lock remains active."
                    : "Authentication failed. App Lock remains active.";
            }
        }
        catch (Exception ex)
        {
            _isSyncing = true;
            EnableAppLock = true;
            _isSyncing = false;
            WindowsHelloStatusText = $"Authentication error: {ex.Message}";
        }
    }

    partial void OnAppLockWhenMinimizedChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AppLockWhenMinimized = value;
            _settingsService.Save();
        }
    }

    partial void OnHighContrastModeChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.HighContrastMode = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnTextScaleChanged(double value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.TextScale = value;
            OnPropertyChanged(nameof(TextScaleText));
            _hasPendingTextScaleSave = true;
            if (_textScaleDebounceTimer != null)
            {
                _textScaleDebounceTimer.Stop();
                _textScaleDebounceTimer.Start();
            }
            else
            {
                _hasPendingTextScaleSave = false;
                SaveAndApplyAccessibility();
            }
        }
    }

    partial void OnReduceMotionChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ReduceMotion = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnScreenReaderOptimizationChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ScreenReaderOptimization = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnCaptionsAlwaysOnChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.CaptionsAlwaysOn = value;
            _settingsService.Save();
            if (App.MainWindowContent != null)
            {
                try
                {
                    var session = AppServices.PlaybackViewModel?.Session;
                    (session as Services.PlaybackSession)?.ClearManualSubtitleOverride();
                    AccessibilityHelper.ApplyCaptionsPreference(session?.MediaPlayer);
                }
                catch { }
            }
        }
    }

    partial void OnVisualNotificationsForSoundChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.VisualNotificationsForSound = value;
            _settingsService.Save();
            if (value)
            {
                AccessibilityHelper.NotifySoundCue("Visual sound alerts enabled", SoundCueKind.Info);
            }
        }
    }

    partial void OnKeyboardNavigationHighlightChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.KeyboardNavigationHighlight = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnFocusIndicatorThicknessChanged(int value)
    {
        if (_isSyncing) return;
        _settingsService.Current.FocusIndicatorThickness = value;
        OnPropertyChanged(nameof(FocusIndicatorThicknessText));
        AccessibilityHelper.ApplyFocusResourcesOnly(_settingsService.Current);
        _hasPendingFocusThicknessSave = true;
        if (_focusThicknessDebounceTimer != null)
        {
            _focusThicknessDebounceTimer.Stop();
            _focusThicknessDebounceTimer.Start();
        }
        else
        {
            _hasPendingFocusThicknessSave = false;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnAutoReadControlsChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutoReadControls = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnLargerClickTargetsChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.LargerClickTargets = value;
            SaveAndApplyAccessibility();
        }
    }

    partial void OnSelectedColorBlindModeChanged(ColorBlindMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.ColorBlindMode = value;
        SaveAndApplyAccessibility();
        OnPropertyChanged(nameof(SelectedColorBlindModeIndex));
    }

    private void SaveAndApplyAccessibility()
    {
        try
        {
            _settingsService.Save();
            AccessibilityHelper.Apply(_settingsService.Current);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error applying accessibility: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    public async System.Threading.Tasks.Task CheckForUpdatesAsync()
    {
        if (!CanCheckForUpdates) return;
        bool suppressNoUpdateToast = _suppressNextNoUpdateToast;
        _suppressNextNoUpdateToast = false;
        IsCheckingForUpdates = true;
        IsNoUpdatesAvailable = false;
        UpdateStatusText = "Checking for updates...";
        IsUpdateAvailable = false;

        try
        {
            var info = await UpdateService.CheckForUpdatesAsync(SelectedUpdateChannel);
            if (info.CheckSucceeded && _settingsService.Current.AutoCheckForUpdates)
            {
                UpdateService.RecordAutoCheckUtc();
            }

            if (!info.CheckSucceeded && !info.IsDevelopmentDevice && string.IsNullOrEmpty(info.LatestVersion))
            {
                ApplyUpdateInfo(info);
                return;
            }

            if (info.IsDevelopmentDevice)
            {
                ApplyUpdateInfo(info);
                if (!suppressNoUpdateToast)
                {
                    NotifyDevelopmentDevice(info.CurrentVersion, info.LatestVersion);
                }
            }
            else if (info.IsUpdateAvailable)
            {
                ApplyUpdateInfo(info);
                NotifyUpdateAvailable(info);
            }
            else if (info.CheckSucceeded || !string.IsNullOrEmpty(info.LatestVersion))
            {
                ApplyUpdateInfo(info);
                if (!suppressNoUpdateToast)
                {
                    NotifyNoUpdatesAvailable(info.CurrentVersion);
                }
            }
            else if (!string.IsNullOrEmpty(info.CurrentVersion))
            {
                IsNoUpdatesAvailable = false;
                UpdateStatusText = $"Unable to reach update server (Current version: v{info.CurrentVersion}).";
            }
            else
            {
                IsNoUpdatesAvailable = false;
                UpdateStatusText = "Failed to check for updates. Try again later.";
            }
        }
        catch (Exception ex)
        {
            IsNoUpdatesAvailable = false;
            UpdateStatusText = $"Update check failed: {ex.Message}";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private void NotifyNoUpdatesAvailable(string? currentVersion)
    {
        App.MainDispatcher?.TryEnqueue(() =>
        {
            NoUpdatesDetected?.Invoke(currentVersion);
            App.MainWindowInstance?.ShowBottomToast("No updates", string.IsNullOrEmpty(currentVersion) ? "You're on the latest version" : $"You're on the latest version (v{currentVersion})");
        });
    }

    private void NotifyUpdateAvailable(AppUpdateInfo info)
    {
        App.MainDispatcher?.TryEnqueue(() =>
        {
            App.MainWindowInstance?.ShowBottomToast(
                info.IsChannelSwitch ? $"Switch to {info.Channel}" : "Update available",
                $"v{info.LatestVersion} is available to install",
                "\uE896");
        });
    }

    private void NotifyDevelopmentDevice(string? currentVersion, string? latestVersion)
    {
        App.MainDispatcher?.TryEnqueue(() =>
        {
            App.MainWindowInstance?.ShowBottomToast("Authoring Device", string.IsNullOrWhiteSpace(latestVersion) ? $"Local dev build v{currentVersion} active" : $"Local dev build active (Remote: v{latestVersion})", "\uE7BE");
        });
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    public async System.Threading.Tasks.Task InstallUpdateAsync()
    {
        if (!IsUpdateAvailable || IsCheckingForUpdates || IsInstallingUpdate) return;
        IsInstallingUpdate = true;
        InstallButtonText = "Downloading...";
        UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
            ? "Downloading update package..."
            : $"Downloading v{LatestVersion}...";

        _installCts?.Dispose();
        _installCts = new System.Threading.CancellationTokenSource();
        var ct = _installCts.Token;

        try
        {
            var progress = new Progress<double>(percent =>
            {
                if (percent < 100.0)
                {
                    InstallButtonText = $"Downloading {percent:F0}%...";
                    UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
                        ? $"Downloading update ({percent:F0}%)..."
                        : $"Downloading v{LatestVersion} ({percent:F0}%)...";
                }
                else
                {
                    InstallButtonText = "Installing...";
                    UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
                        ? "Launching Windows App Installer..."
                        : $"Launching installer for v{LatestVersion}...";
                }
            });

            var result = await UpdateService.InstallUpdateDetailedAsync(_downloadUri, progress, ct);
            ApplyInstallResult(result);
        }
        catch (OperationCanceledException)
        {
            ApplyInstallResult(new UpdateInstallResult
            {
                Succeeded = false,
                Outcome = UpdateInstallOutcome.Cancelled
            });
        }
        catch (Exception ex)
        {
            InstallButtonText = "Update";
            UpdateStatusText = $"Update failed: {ex.Message}";
        }
        finally
        {
            _installCts?.Dispose();
            _installCts = null;
            IsInstallingUpdate = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelInstallUpdate))]
    public void CancelInstallUpdate()
    {
        if (!IsInstallingUpdate) return;
        InstallButtonText = "Cancelling...";
        try
        {
            _installCts?.Cancel();
        }
        catch { }
    }

    internal void ApplyInstallResult(UpdateInstallResult result)
    {
        if (result == null)
        {
            InstallButtonText = "Update";
            UpdateStatusText = "Update failed. Please try again.";
            return;
        }

        switch (result.Outcome)
        {
            case UpdateInstallOutcome.InstalledInApp:
                InstallButtonText = "Installing...";
                UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
                    ? "Installing update..."
                    : $"Installing v{LatestVersion}...";
                break;

            case UpdateInstallOutcome.InstallerLaunched:
                InstallButtonText = "Update";
                UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
                    ? result.StatusMessage
                    : $"Windows App Installer opened for v{LatestVersion} — click Update to finish installing.";
                break;

            case UpdateInstallOutcome.BrowserFallbackLaunched:
                InstallButtonText = "Update";
                UpdateStatusText = result.StatusMessage;
                break;

            case UpdateInstallOutcome.Cancelled:
                InstallButtonText = "Update";
                UpdateStatusText = string.IsNullOrEmpty(LatestVersion)
                    ? "Update cancelled."
                    : $"v{LatestVersion} (Update cancelled)";
                break;

            default:
                InstallButtonText = "Update";
                UpdateStatusText = string.IsNullOrWhiteSpace(result.StatusMessage)
                    ? "Update failed. Please try again."
                    : result.StatusMessage;
                break;
        }
    }

    [RelayCommand]
    public void RemoveFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _settingsService.RemoveLibraryFolder(path);
        SyncFromSettings();
    }

    public void AddFolder(string path)
    {
        _settingsService.AddLibraryFolder(path);
        SyncFromSettings();
    }

    [RelayCommand]
    public void FactoryReset()
    {
        _settingsService.ResetSettings();
        SyncFromSettings();
        if (App.MainWindowContent != null && App.MainWindowInstance is MainWindow mainWindow)
        {
            try
            {
                AppIconHelper.RemoveShellShortcuts();
                ThemeHelper.ApplyTheme(App.MainWindowContent, _settingsService.Current.Theme);
                ThemeHelper.ApplyAccentColor(_settingsService.Current.AccentColor);
                AccessibilityHelper.Apply(_settingsService.Current);
                mainWindow.ApplyBackdrop(_settingsService.Current.BackdropType);
                _ = mainWindow.ApplyLiquidGlassRefractionPreferenceAsync(Services.Display.LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo);
                mainWindow.UpdateTheme();
                mainWindow.UpdateTransportBarVisibility();
                AppServices.PlaybackViewModel?.Session?.ApplyAudioEffects();
                try
                {
                    var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
                    if (player != null)
                    {
                        Windows.Media.Playback.MediaPlaybackItem? item = player.Source as Windows.Media.Playback.MediaPlaybackItem
                            ?? (player.Source as Windows.Media.Playback.MediaPlaybackList)?.CurrentItem;
                        AppServices.HdrPipeline?.ConfigurePipeline(player, item);
                    }
                }
                catch { }
                Microsoft.UI.Xaml.ElementSoundPlayer.State = _settingsService.Current.EnableSoundEffects
                    ? Microsoft.UI.Xaml.ElementSoundPlayerState.On
                    : Microsoft.UI.Xaml.ElementSoundPlayerState.Off;
            }
            catch { }
        }
    }

    [RelayCommand]
    public async System.Threading.Tasks.Task ResetHistoryAndCache()
    {
        await _settingsService.ResetPlaybackHistoryAndCacheAsync();
        SyncFromSettings();
    }

    [RelayCommand]
    public void ClearSearchHistory()
    {
        Services.Search.SearchHistoryService.ClearHistory();
    }

    [RelayCommand]
    public async System.Threading.Tasks.Task ClearRecentFilesAsync()
    {
        try
        {
            if (AppServices.HistoryService != null)
            {
                await AppServices.HistoryService.ClearHistoryAsync();
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[SettingsViewModel.ClearHistory] {ex.Message}"); }

        try
        {
            Windows.Storage.AccessCache.StorageApplicationPermissions.MostRecentlyUsedList.Clear();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[SettingsViewModel.ClearHistory] {ex.Message}"); }

        try
        {
            var s = Windows.Storage.ApplicationData.Current.LocalSettings;
            var keysToRemove = new List<string>();
            foreach (var pair in s.Values)
            {
                if (pair.Key.StartsWith("Recent_", StringComparison.Ordinal) ||
                    pair.Key.StartsWith("TrackPos_", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "LastPlayedTrackId", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "LastPlayedTrackFallback", StringComparison.Ordinal))
                {
                    keysToRemove.Add(pair.Key);
                }
            }
            foreach (var key in keysToRemove)
                s.Values.Remove(key);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[SettingsViewModel.ClearHistory] {ex.Message}"); }
    }

    [RelayCommand]
    public async System.Threading.Tasks.Task OpenWindowsSignInSettings()
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:signinoptions"));
        }
        catch { }
    }
}
