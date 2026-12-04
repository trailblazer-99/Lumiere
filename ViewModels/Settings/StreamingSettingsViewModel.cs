using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.ViewModels.Settings;

/// <summary>
/// Domain ViewModel managing streaming features, Watchmode API integration,
/// regional defaults, and AI assistance settings (Gemini and Ollama).
/// </summary>
public partial class StreamingSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly EventHandler _settingsChangedHandler;
    private bool _isSyncing;

    [ObservableProperty] public partial bool UseLocationForRegion { get; set; }
    [ObservableProperty] public partial bool AutoHideTransportBarInStreaming { get; set; }
    [ObservableProperty] public partial bool AiLyricsTranslationEnabled { get; set; }
    [ObservableProperty] public partial string AiTranslationTargetLanguage { get; set; } = "Hindi";
    [ObservableProperty] public partial bool AiSemanticSearchEnabled { get; set; }
    [ObservableProperty] public partial string GeminiApiKey { get; set; } = string.Empty;
    [ObservableProperty] public partial bool UseLocalAi { get; set; }
    [ObservableProperty] public partial string OllamaModelName { get; set; } = "llama3.2";
    [ObservableProperty] public partial string AiConnectionStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsTestingAi { get; set; }
    [ObservableProperty] public partial bool? IsAiConnected { get; set; }
    [ObservableProperty] public partial bool IsLocalAiSupported { get; set; }
    [ObservableProperty] public partial string LocalAiHardwareSuggestion { get; set; } = string.Empty;

    public int SelectedAiTranslationLanguageIndex
    {
        get => AiTranslationTargetLanguage switch
        {
            "Hindi" => 0,
            "Spanish" => 1,
            "French" => 2,
            "German" => 3,
            "Japanese" => 4,
            "Chinese" => 5,
            "Russian" => 6,
            "Italian" => 7,
            _ => 0,
        };
        set
        {
            if (value >= 0)
            {
                AiTranslationTargetLanguage = value switch
                {
                    0 => "Hindi",
                    1 => "Spanish",
                    2 => "French",
                    3 => "German",
                    4 => "Japanese",
                    5 => "Chinese",
                    6 => "Russian",
                    7 => "Italian",
                    _ => "Hindi",
                };
            }
        }
    }

    public StreamingSettingsViewModel(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        SyncFromSettings();
        _settingsChangedHandler = (_, _) => SyncFromSettings();
        _settingsService.SettingsChanged += _settingsChangedHandler;

        _ = CheckHardwareStatusAsync();
    }

    public StreamingSettingsViewModel()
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

        UseLocationForRegion = c.UseLocationForRegion;
        AutoHideTransportBarInStreaming = c.AutoHideTransportBarInStreaming;
        AiLyricsTranslationEnabled = c.AiLyricsTranslationEnabled;
        AiTranslationTargetLanguage = c.AiTranslationTargetLanguage;
        AiSemanticSearchEnabled = c.AiSemanticSearchEnabled;
        GeminiApiKey = c.GeminiApiKey ?? "";
        UseLocalAi = c.UseLocalAi;
        OllamaModelName = c.OllamaModelName ?? "llama3.2";

        _isSyncing = false;

        OnPropertyChanged(nameof(SelectedAiTranslationLanguageIndex));
    }

    public async System.Threading.Tasks.Task CheckHardwareStatusAsync()
    {
        var result = await HardwareDetectionService.AnalyzeHardwareAsync();
        App.MainDispatcher?.TryEnqueue(() =>
        {
            IsLocalAiSupported = result.SupportsLocalAi;
            if (result.SupportsLocalAi)
            {
                LocalAiHardwareSuggestion = $"Hardware analysis: Compatible {(string.IsNullOrWhiteSpace(result.GpuName) ? "System RAM" : result.GpuName)} detected. Local AI inference is recommended for privacy and offline usage.";
            }
        });
    }

    partial void OnUseLocationForRegionChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.UseLocationForRegion = value;
            _settingsService.Save();
            if (value)
            {
                _ = LocationRegionService.Instance.StartMonitoringAsync();
            }
            else
            {
                LocationRegionService.Instance.StopMonitoring();
            }
        }
    }

    partial void OnAutoHideTransportBarInStreamingChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AutoHideTransportBarInStreaming = value;
            _settingsService.Save();
            App.MainWindowInstance?.UpdateTransportBarVisibility();
        }
    }

    partial void OnAiLyricsTranslationEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AiLyricsTranslationEnabled = value;
            _settingsService.Save();
        }
    }

    partial void OnAiTranslationTargetLanguageChanged(string value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AiTranslationTargetLanguage = value;
            _settingsService.Save();
            OnPropertyChanged(nameof(SelectedAiTranslationLanguageIndex));
        }
    }

    partial void OnAiSemanticSearchEnabledChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AiSemanticSearchEnabled = value;
            _settingsService.Save();
        }
    }

    partial void OnGeminiApiKeyChanged(string value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.GeminiApiKey = value;
            _settingsService.Save();
        }
    }

    partial void OnUseLocalAiChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.UseLocalAi = value;
            _settingsService.Save();
        }
    }

    partial void OnOllamaModelNameChanged(string value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.OllamaModelName = value;
            _settingsService.Save();
        }
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task TestAiConnection()
    {
        IsTestingAi = true;
        AiConnectionStatus = "Pinging configured AI pipeline...";
        IsAiConnected = null;

        try
        {
            _settingsService.Current.GeminiApiKey = GeminiApiKey?.Trim() ?? "";
            var (success, message, latency) = await AiAssistantService.TestAiConnectionAsync(GeminiApiKey);
            IsAiConnected = success;
            AiConnectionStatus = success
                ? $"✅ {message}"
                : $"❌ {message}";
        }
        catch (Exception ex)
        {
            IsAiConnected = false;
            AiConnectionStatus = $"❌ Error: {ex.Message}";
        }
        finally
        {
            IsTestingAi = false;
        }
    }
}
