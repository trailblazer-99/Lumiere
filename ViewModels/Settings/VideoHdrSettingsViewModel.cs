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
    private bool _isSyncing;

    [ObservableProperty] public partial AspectRatioOption DefaultAspectRatio { get; set; }
    [ObservableProperty] public partial bool EnableHoverVideoPreview { get; set; }
    [ObservableProperty] public partial bool PreciseSeekThumbnails { get; set; }
    [ObservableProperty] public partial GpuPreference SelectedGpuPreference { get; set; }
    [ObservableProperty] public partial string GpuSummaryText { get; set; } = "Detecting graphics adapters...";
    [ObservableProperty] public partial string IntegratedGpuOptionText { get; set; } = "Power saving (Integrated GPU)";
    [ObservableProperty] public partial string DiscreteGpuOptionText { get; set; } = "High performance (Dedicated GPU)";
    [ObservableProperty] public partial bool IsDualGpuDetected { get; set; }

    [ObservableProperty] public partial HdrMode SelectedHdrMode { get; set; }
    [ObservableProperty] public partial ToneMappingMode SelectedToneMappingMode { get; set; }
    [ObservableProperty] public partial int PeakBrightnessNits { get; set; }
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

    public string PeakBrightnessText => $"{PeakBrightnessNits} nits";
    public string ActiveDisplayProfileSummary => _displayManager.DisplayProfileSummary;

    public VideoHdrSettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager)
        : this(settingsService, displayManager, null)
    {
    }

    public VideoHdrSettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager, IUiDispatcherQueue? dispatcherQueue)
    {
        _settingsService = settingsService;
        _displayManager = displayManager;
        _dispatcher = dispatcherQueue ?? (App.Services != null ? AppServices.Dispatcher : new UiDispatcherQueue());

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
            App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
            {
                OnPropertyChanged(nameof(ActiveDisplayProfileSummary));
            });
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
        PeakBrightnessNits = c.PeakBrightnessNits;
        ShowHdrBadge = c.ShowHdrBadge;

        _isSyncing = false;

        OnPropertyChanged(nameof(SelectedAspectRatioIndex));
        OnPropertyChanged(nameof(SelectedGpuPreferenceIndex));
        OnPropertyChanged(nameof(SelectedHdrModeIndex));
        OnPropertyChanged(nameof(SelectedToneMappingModeIndex));
        OnPropertyChanged(nameof(PeakBrightnessText));
        OnPropertyChanged(nameof(ActiveDisplayProfileSummary));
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
    }

    partial void OnEnableHoverVideoPreviewChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.EnableHoverVideoPreview = value;
        _settingsService.Save();
    }

    partial void OnPreciseSeekThumbnailsChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PreciseSeekThumbnails = value;
        _settingsService.Save();
        if (!value)
        {
            AppServices.Playback?.CleanupActiveComposition();
            MemoryTrimHelper.TrimWorkingSetAsync(delayMs: 100, deep: true);
        }
    }

    partial void OnSelectedGpuPreferenceChanged(GpuPreference value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PreferredGpu = value;
        _settingsService.Save();
        HardwareDetectionService.ApplyGpuPreferenceToWindows(value);
        OnPropertyChanged(nameof(SelectedGpuPreferenceIndex));
    }

    partial void OnSelectedHdrModeChanged(HdrMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.HdrMode = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedHdrModeIndex));
        TryReapplyHdrPipeline();
    }

    partial void OnSelectedToneMappingModeChanged(ToneMappingMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.ToneMappingMode = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedToneMappingModeIndex));
        TryReapplyHdrPipeline();
    }

    partial void OnPeakBrightnessNitsChanged(int value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PeakBrightnessNits = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(PeakBrightnessText));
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
        }
    }

    private static void TryReapplyHdrPipeline()
    {
        try
        {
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
