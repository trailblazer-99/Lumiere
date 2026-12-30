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
    private readonly IHdrPipelineService? _hdrPipeline;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly IPreviewOverlayController _previewOverlay;
    private readonly IVideoSettingsBridge _videoBridge;
    private readonly EventHandler _settingsChangedHandler;
    private readonly EventHandler _advancedColorChangedHandler;
    private readonly EventHandler<HdrStateChangedEventArgs> _hdrStateChangedHandler;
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
        _hdrPipeline ?? (App.Services?.GetService(typeof(IHdrPipelineService)) as IHdrPipelineService));

    public VideoHdrSettingsViewModel(ISettingsService settingsService, IDisplayManager displayManager)
        : this(settingsService, displayManager, null)
    {
    }

    public VideoHdrSettingsViewModel(
        ISettingsService settingsService,
        IDisplayManager displayManager,
        IUiDispatcherQueue? dispatcherQueue,
        IPreviewOverlayController? previewOverlay = null,
        IVideoSettingsBridge? videoBridge = null,
        IHdrPipelineService? hdrPipeline = null)
    {
        _settingsService = settingsService;
        _displayManager = displayManager;
        _hdrPipeline = hdrPipeline ?? (App.Services?.GetService(typeof(IHdrPipelineService)) as IHdrPipelineService);
        _dispatcher = dispatcherQueue ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        _previewOverlay = previewOverlay ?? (App.Services?.GetService(typeof(IPreviewOverlayController)) as IPreviewOverlayController) ?? new Services.Shell.MainWindowShellAdapter();
        _videoBridge = videoBridge ?? (App.Services?.GetService(typeof(IVideoSettingsBridge)) as IVideoSettingsBridge) ?? new Services.Shell.MediaSettingsBridge();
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

        _hdrStateChangedHandler = (_, _) =>
        {
            Action notify = () => OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
            if (_dispatcher.HasThreadAccess) notify();
            else _dispatcher.TryEnqueue(notify);
        };
        if (_hdrPipeline != null)
        {
            _hdrPipeline.HdrStateChanged += _hdrStateChangedHandler;
        }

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
        if (_hdrPipeline != null)
        {
            _hdrPipeline.HdrStateChanged -= _hdrStateChangedHandler;
        }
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
            _videoBridge.ReapplyHdrPipeline();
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
        _videoBridge.SetAspectRatio(value);
    }

    partial void OnEnableHoverVideoPreviewChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.EnableHoverVideoPreview = value;
        _settingsService.Save();
        if (!value)
        {
            _previewOverlay.DisableAndReleasePreview();
        }
    }

    partial void OnPreciseSeekThumbnailsChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.PreciseSeekThumbnails = value;
        _settingsService.Save();
        if (!value)
        {
            _videoBridge.ClearSeekThumbnailCache();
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
        _videoBridge.ReapplyHdrPipeline();
    }

    partial void OnSelectedToneMappingModeChanged(ToneMappingMode value)
    {
        if (_isSyncing) return;
        _settingsService.Current.ToneMappingMode = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedToneMappingModeIndex));
        OnPropertyChanged(nameof(ActiveVideoPipelineSummary));
        _videoBridge.ReapplyHdrPipeline();
    }

    partial void OnAutoBoostHdrBrightnessChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.AutoBoostHdrBrightness = value;
        _settingsService.Save();
        _videoBridge.ReapplyHdrPipeline();
    }

    partial void OnShowHdrBadgeChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.ShowHdrBadge = value;
            _settingsService.Save();
            _videoBridge.SetHdrBadgeVisible(value);
        }
    }
}
