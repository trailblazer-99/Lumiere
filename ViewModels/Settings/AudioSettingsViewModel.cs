using System;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels.Settings;

/// <summary>
/// Domain ViewModel managing audio presets, volume normalization, sound effects, and DSP processing.
/// </summary>
public partial class AudioSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly EventHandler _settingsChangedHandler;
    private bool _isSyncing;

    [ObservableProperty] public partial EqualizerPreset SelectedEqualizer { get; set; }
    [ObservableProperty] public partial double DefaultVolume { get; set; }
    [ObservableProperty] public partial bool EnableSoundEffects { get; set; }
    [ObservableProperty] public partial bool CrossfadeEnabled { get; set; }
    [ObservableProperty] public partial int CrossfadeDuration { get; set; }
    [ObservableProperty] public partial bool AutoAdvanceToNextTrack { get; set; }
    [ObservableProperty] public partial bool VoiceClarityEnabled { get; set; }
    [ObservableProperty] public partial bool NightModeEnabled { get; set; }
    [ObservableProperty] public partial bool AiEqualizerMatcherEnabled { get; set; }
    [ObservableProperty] public partial string SelectedReverbPreset { get; set; } = "None";

    public int SelectedEqualizerIndex
    {
        get => (int)SelectedEqualizer;
        set { if (value >= 0 && SelectedEqualizer != (EqualizerPreset)value) SelectedEqualizer = (EqualizerPreset)value; }
    }

    public int SelectedReverbPresetIndex
    {
        get
        {
            int idx = Array.FindIndex(AudioDspManager.ReverbPresets,
                p => string.Equals(p, SelectedReverbPreset, StringComparison.OrdinalIgnoreCase));
            return idx >= 0 ? idx : 0;
        }
        set
        {
            if (value >= 0 && value < AudioDspManager.ReverbPresets.Length)
            {
                SelectedReverbPreset = AudioDspManager.ReverbPresets[value];
            }
        }
    }

    public string DefaultVolumeText => $"{(int)DefaultVolume}%";
    public string CrossfadeDurationText => $"{CrossfadeDuration}s";

    public AudioSettingsViewModel(ISettingsService settingsService)
        : this(settingsService, null)
    {
    }

    public AudioSettingsViewModel(ISettingsService settingsService, IUiDispatcherQueue? dispatcherQueue)
    {
        _settingsService = settingsService;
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
    }

    public AudioSettingsViewModel()
        : this(AppServices.Settings)
    {
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= _settingsChangedHandler;
    }

    public void SyncFromSettings()
    {
        _isSyncing = true;
        var c = _settingsService.Current;

        SelectedEqualizer = c.Equalizer;
        DefaultVolume = c.DefaultVolume;
        EnableSoundEffects = c.EnableSoundEffects;
        CrossfadeEnabled = c.CrossfadeEnabled;
        CrossfadeDuration = c.CrossfadeDuration;
        AutoAdvanceToNextTrack = c.AutoAdvanceToNextTrack;
        VoiceClarityEnabled = c.VoiceClarityEnabled;
        NightModeEnabled = c.NightModeEnabled;
        AiEqualizerMatcherEnabled = c.AiEqualizerMatcherEnabled;
        SelectedReverbPreset = AudioDspManager.NormalizeReverbPreset(c.SelectedReverbPreset);

        _isSyncing = false;

        OnPropertyChanged(nameof(SelectedEqualizerIndex));
        OnPropertyChanged(nameof(SelectedReverbPresetIndex));
        OnPropertyChanged(nameof(DefaultVolumeText));
        OnPropertyChanged(nameof(CrossfadeDurationText));
        if (App.MainWindowContent != null)
        {
            try
            {
                Microsoft.UI.Xaml.ElementSoundPlayer.State = c.EnableSoundEffects
                    ? Microsoft.UI.Xaml.ElementSoundPlayerState.On
                    : Microsoft.UI.Xaml.ElementSoundPlayerState.Off;
            }
            catch { }
        }
    }

    partial void OnSelectedEqualizerChanged(EqualizerPreset value)
    {
        if (_isSyncing) return;
        _settingsService.Current.Equalizer = value;
        if (value == EqualizerPreset.Custom)
        {
            _settingsService.Current.CustomEqualizerGains = _settingsService.Current.SavedCustomEqualizerGains;
        }
        else
        {
            _settingsService.Current.CustomEqualizerGains =
                AudioDspManager.FormatGainsCsv(AudioDspManager.GetPresetGainsDb(value));
        }
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedEqualizerIndex));
        try { AppServices.PlaybackViewModel?.Session?.ApplyAudioEffects(); } catch { }
    }

    partial void OnDefaultVolumeChanged(double value)
    {
        if (_isSyncing) return;
        _settingsService.Current.DefaultVolume = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(DefaultVolumeText));
    }

    partial void OnEnableSoundEffectsChanged(bool value)
    {
        if (_isSyncing) return;
        _settingsService.Current.EnableSoundEffects = value;
        _settingsService.Save();
        try
        {
            Microsoft.UI.Xaml.ElementSoundPlayer.State = value ? Microsoft.UI.Xaml.ElementSoundPlayerState.On : Microsoft.UI.Xaml.ElementSoundPlayerState.Off;
        }
        catch { }
    }

    partial void OnCrossfadeEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.CrossfadeEnabled = value;
            _settingsService.Save();
        }
    }

    partial void OnCrossfadeDurationChanged(int value)
    {
        if (_isSyncing) return;
        _settingsService.Current.CrossfadeDuration = value;
        _settingsService.Save();
        OnPropertyChanged(nameof(CrossfadeDurationText));
    }

    partial void OnAutoAdvanceToNextTrackChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutoAdvanceToNextTrack = value;
            _settingsService.Save();
        }
    }

    partial void OnVoiceClarityEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.VoiceClarityEnabled = value;
            _settingsService.Save();
            try { AppServices.PlaybackViewModel?.Session?.ApplyVoiceClarity(value); } catch { }
        }
    }

    partial void OnNightModeEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.NightModeEnabled = value;
            _settingsService.Save();
            try { AppServices.PlaybackViewModel?.Session?.ApplyNightMode(value); } catch { }
        }
    }

    partial void OnAiEqualizerMatcherEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AiEqualizerMatcherEnabled = value;
            _settingsService.Save();
            try
            {
                (AppServices.PlaybackViewModel?.Session as Services.PlaybackSession)?.RefreshAiEqualizerMatch(value);
            }
            catch { }
        }
    }

    partial void OnSelectedReverbPresetChanged(string value)
    {
        if (_isSyncing) return;
        var normalized = AudioDspManager.NormalizeReverbPreset(value);
        _settingsService.Current.SelectedReverbPreset = normalized;
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedReverbPresetIndex));
        try { AppServices.PlaybackViewModel?.Session?.ApplyAudioEffects(); } catch { }
    }
}
