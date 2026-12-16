using System;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels.Settings;

/// <summary>
/// Domain ViewModel managing video aspect ratio, hardware acceleration, GPU selection,
/// HDR10 tone mapping, peak brightness, and display color pipeline.
/// </summary>
public partial class VideoHdrSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IDisplayManager _displayManager;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly EventHandler _settingsChangedHandler;
    private readonly EventHandler _advancedColorChangedHandler;
    private readonly GpuPreference _launchGpuPreference;
    private bool _isSyncing;
    private bool _hasCompletedInitialSync;

    [ObservableProperty] public partial AspectRatioOption DefaultAspectRatio { get; set; }
    [ObservableProperty] public partial bool EnableHoverVideoPreview { get; set; }
    [ObservableProperty] public partial bool PreciseSeekThumbnails { get; set; }
    [ObservableProperty] public partial GpuPreference SelectedGpuPreference { get; set; }
    [ObservableProperty] public partial bool IsGpuRestartNoticeVisible { get; set; }
    [ObservableProperty] public partial string GpuSummaryText { get; set; } = "Detecting graphics adapters...";
    [ObservableProperty] public partial string IntegratedGpuOptionText { get; set; } = "Power saving (Integrated GPU)";
    [ObservableProperty] public partial string DiscreteGpuOptionText { get; set; } = "High performance (Dedicated GPU)";
    [ObservableProperty] public partial bool IsDualGpuDetected { get; set; }

    [ObservableProperty] public partial HdrMode SelectedHdrMode { get; set; }
    [ObservableProperty] public partial ToneMappingMode SelectedToneMappingMode { get; set; }
    [ObservableProperty] public partial bool AutoBoostHdrBrightness { get; set; }
    [ObservableProperty] public partial bool ShowHdrBadge { get; set; }

    public int SelectedAspectRatioIndex
    {
        get => (int)DefaultAspectRatio;
        set { if (value >= 0 && DefaultAspectRatio != (AspectRatioOption)value) DefaultAspectRatio = (AspectRatioOption)value; }
    }

    public int SelectedGpuPreferenceIndex
    {
        get => (int)SelectedGpuPreference;
        set { if (value >= 0 && SelectedGpuPreference != (GpuPreference)value) SelectedGpuPreference = (GpuPreference)value; }
    }

    public int SelectedHdrModeIndex
    {
        get => (int)SelectedHdrMode;
        set { if (value >= 0 && SelectedHdrMode != (HdrMode)value) SelectedHdrMode = (HdrMode)value; }
    }

    public int SelectedToneMappingModeIndex
    {
        get => (int)SelectedToneMappingMode;
        set { if (value >= 0 && SelectedToneMappingMode != (ToneMappingMode)value) SelectedToneMappingMode = (ToneMappingMode)value; }
    }

    public string ActiveDisplayProfileSummary => _displayManager.DisplayProfileSummary;
    public string ActiveVideoPipelineSummary => Services.Display.HdrToneMappingCoordinator.DescribeActiveVideoPipeline(
        _settingsService.Current,
        _displayManager,
        App.Services != null ? AppServices.HdrPipeline : null);

    public VideoHdrSettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager)
        : this(settingsService, displayManager, null)
    {
    }

    public VideoHdrSettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager, IUiDispatcherQueue? dispatcherQueue)
    {
        _settingsService = settingsService;
        _displayManager = displayManager;
        _dispatcher = dispatcherQueue ?? (App.Services != null ? AppServices.Dispatcher : new UiDispatcherQueue());
        _launchGpuPreference = HardwareDetectionService.GetCurrentWindowsGpuPreference();

        SyncFromSettings();
        _settingsChangedHandler = (_, _) =>
        {
            if (_dispatcher.HasThreadAccess)
            {
                SyncFromSettings();
            }
            else
            {
                _dispatcher.TryEnqueue(SyncFromSettings);
            }
        };
        _settingsService.SettingsChanged += _settingsChangedHandler;

        _advancedColorChangedHandler = (_, _) =>
        {
            Action notify = () =>
            {
                OnPropertyChanged(nameof(ActiveDisplayProfileSummary));
                OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
            };
            if (_dispatcher.HasThreadAccess) notify();
            else _dispatcher.TryEnqueue(notify);
        };
        _displayManager.AdvancedColorInfoChanged += _advancedColorChangedHandler;

        _ = AnalyzeHardwareBackgroundAsync();
    }

    public VideoHdrSettingsViewModel(ISettingsService settingsService)
        : this(settingsService, AppServices.DisplayManager, null)
    {
    }

    public VideoHdrSettingsViewModel()
        : this(AppServices.Settings, AppServices.DisplayManager)
    {
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= _settingsChangedHandler;
        _displayManager.AdvancedColorInfoChanged -= _advancedColorChangedHandler;
    }

    public void SyncFromSettings()
    {
        _isSyncing = true;
        var c = _settingsService.Current;

        DefaultAspectRatio = c.DefaultAspectRatio;
        EnableHoverVideoPreview = c.EnableHoverVideoPreview;
        PreciseSeekThumbnails = c.PreciseSeekThumbnails;
        SelectedGpuPreference = c.PreferredGpu;

        SelectedHdrMode = c.HdrMode;
        AutoBoostHdrBrightness = c.AutoBoostHdrBrightness;
        SelectedToneMappingMode = c.ToneMappingMode;
        ShowHdrBadge = c.ShowHdrBadge;
        IsGpuRestartNoticeVisible = c.PreferredGpu != _launchGpuPreference;

        _isSyncing = false;

        bool isSubsequentSync = _hasCompletedInitialSync;
        _hasCompletedInitialSync = true;
        if (isSubsequentSync)
        {
            HardwareDetectionService.ApplyGpuPreferenceToWindows(c.PreferredGpu);
            TryReapplyHdrPipeline();
        }

        OnPropertyChanged(nameof(SelectedAspectRatioIndex));
        OnPropertyChanged(nameof(SelectedGpuPreferenceIndex));
        OnPropertyChanged(nameof(SelectedHdrModeIndex));
        OnPropertyChanged(nameof(SelectedToneMappingModeIndex));
        OnPropertyChanged(nameof(ActiveDisplayProfileSummary));
        OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
    }

    public async System.Threading.Tasks.Task AnalyzeHardwareBackgroundAsync()
    {
        var result = await HardwareDetectionService.AnalyzeHardwareAsync();
        var gpuEnv = result.GpuEnvironment;

        App.MainDispatcher?.TryEnqueue(() =>
        {
            IsDualGpuDetected = gpuEnv.HasDualGpu;
            GpuSummaryText = gpuEnv.Summary;

            if (gpuEnv.IntegratedGpu != null)
            {
                IntegratedGpuOptionText = $"Power saving (Integrated: {gpuEnv.IntegratedGpu.Name}{(gpuEnv.IntegratedGpu.DedicatedMemoryMB > 0 ? $" — {gpuEnv.IntegratedGpu.DedicatedMemoryMB} MB" : "")})";
            }

            if (gpuEnv.DiscreteGpu != null)
            {
                DiscreteGpuOptionText = $"High performance (Dedicated: {gpuEnv.DiscreteGpu.Name}{(gpuEnv.DiscreteGpu.DedicatedMemoryMB > 0 ? $" — {gpuEnv.DiscreteGpu.DedicatedMemoryMB} MB" : "")})";
            }
        });
    }

    partial void OnDefaultAspectRatioChanged(AspectRatioOption value)
    {
        if (_isSyncing) return;
        _settingsService.Current.DefaultAspectRatio = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedAspectRatioIndex));
        if (App.Services != null)
        {
            try
            {
                if (AppServices.PlaybackViewModel != null)
                {
                    AppServices.PlaybackViewModel.SelectedAspectRatio = value;
                }
            }
            catch { }
        }
    }

    partial void OnEnableHoverVideoPreviewChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.EnableHoverVideoPreview = value;
        _settingsService.Save();
        if (!value && App.MainWindowContent != null)
        {
            try
            {
                App.MainWindowInstance?.VideoHoverPreviewControl?.DisableAndReleasePreview();
            }
            catch { }
        }
    }

    partial void OnPreciseSeekThumbnailsChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PreciseSeekThumbnails = value;
        _settingsService.Save();
        if (!value && App.Services != null)
        {
            try
            {
                (AppServices.PlaybackViewModel?.Session as PlaybackSession)?.ClearThumbnailCache();
                AppServices.Playback?.CleanupActiveComposition();
                MemoryTrimHelper.TrimWorkingSetAsync(delayMs: 100, deep: true);
            }
            catch { }
        }
    }

    partial void OnSelectedGpuPreferenceChanged(GpuPreference value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PreferredGpu = value;
        _settingsService.Save();
        HardwareDetectionService.ApplyGpuPreferenceToWindows(value);
        IsGpuRestartNoticeVisible = value != _launchGpuPreference;
        OnPropertyChanged(nameof(SelectedGpuPreferenceIndex));
    }

    partial void OnSelectedHdrModeChanged(HdrMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.HdrMode = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedHdrModeIndex));
        OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
        TryReapplyHdrPipeline();
    }

    partial void OnSelectedToneMappingModeChanged(ToneMappingMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.ToneMappingMode = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedToneMappingModeIndex));
        OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
        TryReapplyHdrPipeline();
    }

    partial void OnAutoBoostHdrBrightnessChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.AutoBoostHdrBrightness = value;
        _settingsService.Save();
        TryReapplyHdrPipeline();
    }

    partial void OnShowHdrBadgeChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ShowHdrBadge = value;
            _settingsService.Save();
            if (App.Services != null)
            {
                try
                {
                    if (AppServices.VideoViewModel != null)
                    {
                        AppServices.VideoViewModel.ShowHdrBadge = value;
                    }
                    AppServices.LumexTelemetryViewModel?.RefreshHdrBadgeVisibility();
                }
                catch { }
            }
        }
    }

    private static void TryReapplyHdrPipeline()
    {
        if (App.Services == null) return;
        try
        {
            Services.Display.LiquidGlassVideoFrameService.Instance.InvalidateFrostedVideoCache();
            var player = AppServices.PlaybackViewModel?.Session?.MediaPlayer;
            if (player == null) return;
            Windows.Media.Playback.MediaPlaybackItem? item = null;
            if (player.Source is Windows.Media.Playback.MediaPlaybackItem mpi) item = mpi;
            else if (player.Source is Windows.Media.Playback.MediaPlaybackList mpl) item = mpl.CurrentItem;
            AppServices.HdrPipeline?.ConfigurePipeline(player, item);
        }
        catch { }
    }
}
