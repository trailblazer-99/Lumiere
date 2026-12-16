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
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly EventHandler _settingsChangedHandler;
    private readonly Microsoft.UI.Xaml.DispatcherTimer? _geminiKeyDebounceTimer;
    private bool _hasPendingGeminiKeySave;
    private bool _isSyncing;

    [ObservableProperty] public partial bool UseLocationForRegion { get; set; }
    [ObservableProperty] public partial string LocationRegionStatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsLocationAccessDenied { get; set; }
    [ObservableProperty] public partial bool HasLocationRegionStatus { get; set; }
    [ObservableProperty] public partial bool AutoHideTransportBarInStreaming { get; set; }
    [ObservableProperty] public partial bool AiLyricsTranslationEnabled { get; set; }
    [ObservableProperty] public partial string AiTranslationTargetLanguage { get; set; } = "Hindi";
    [ObservableProperty] public partial bool AiSemanticSearchEnabled { get; set; }
    [ObservableProperty] public partial string GeminiApiKey { get; set; } = string.Empty;
    [ObservableProperty] public partial bool UseLocalAi { get; set; }
    [ObservableProperty] public partial string OllamaModelName { get; set; } = "llama3.2";
    [ObservableProperty] public partial string AiConnectionStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsTestingAi { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAiConnectionSuccess))]
    [NotifyPropertyChangedFor(nameof(HasAiConnectionError))]
    [NotifyPropertyChangedFor(nameof(HasAiConnectionPending))]
    public partial bool? IsAiConnected { get; set; }

    public bool HasAiConnectionSuccess => IsAiConnected == true;
    public bool HasAiConnectionError => IsAiConnected == false;
    public bool HasAiConnectionPending => IsAiConnected == null && !string.IsNullOrWhiteSpace(AiConnectionStatus);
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
            "English" => 8,
            "Korean" => 9,
            "Portuguese" => 10,
            "Dutch" => 11,
            "Turkish" => 12,
            "Arabic" => 13,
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
                    8 => "English",
                    9 => "Korean",
                    10 => "Portuguese",
                    11 => "Dutch",
                    12 => "Turkish",
                    13 => "Arabic",
                    _ => "Hindi",
                };
            }
        }
    }

    public StreamingSettingsViewModel(ISettingsService settingsService)
        : this(settingsService, null)
    {
    }

    public StreamingSettingsViewModel(ISettingsService settingsService, IUiDispatcherQueue? dispatcherQueue)
    {
        _settingsService = settingsService;
        _dispatcher = dispatcherQueue ?? (App.Services != null ? AppServices.Dispatcher : new UiDispatcherQueue());
        try
        {
            _geminiKeyDebounceTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _geminiKeyDebounceTimer.Tick += (s, e) =>
            {
                _geminiKeyDebounceTimer.Stop();
                _hasPendingGeminiKeySave = false;
                _settingsService.Save();
            };
        }
        catch
        {
            // Headless / unit test environment without UI dispatcher
        }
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

        _ = CheckHardwareStatusAsync();
    }

    public StreamingSettingsViewModel()
        : this(AppServices.Settings)
    {
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= _settingsChangedHandler;
        _geminiKeyDebounceTimer?.Stop();
        if (_hasPendingGeminiKeySave)
        {
            _hasPendingGeminiKeySave = false;
            _settingsService.Save();
        }
    }

    public void SyncFromSettings()
    {
        (_settingsService as Services.SettingsService)?.EnsureSecretsLoaded();
        _isSyncing = true;
        var c = _settingsService.Current;

        UseLocationForRegion = c.UseLocationForRegion;
        if (!c.UseLocationForRegion)
        {
            LocationRegionStatusText = string.Empty;
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = false;
        }
        else if (!string.IsNullOrEmpty(LocationRegionService.Instance.CurrentRegion))
        {
            LocationRegionStatusText = $"Detected region: {LocationRegionService.Instance.CurrentRegion}";
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = true;
        }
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
        try
        {
            var result = await HardwareDetectionService.AnalyzeHardwareAsync();
            App.MainDispatcher?.TryEnqueue(() =>
            {
                try
                {
                    IsLocalAiSupported = result.SupportsLocalAi;
                    if (result.SupportsLocalAi)
                    {
                        LocalAiHardwareSuggestion = $"Hardware analysis: Compatible {(string.IsNullOrWhiteSpace(result.GpuName) ? "System RAM" : result.GpuName)} detected. Local AI inference is recommended for privacy and offline usage.";
                    }
                }
                catch { }
            });
        }
        catch { }
    }

    partial void OnUseLocationForRegionChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.UseLocationForRegion = value;
            _settingsService.Save();
            if (value)
            {
                _ = EnableLocationDetectionAndMonitorAsync();
            }
            else
            {
                LocationRegionService.Instance.StopMonitoring();
                LocationRegionService.Instance.ClearCache();
                LocationRegionStatusText = string.Empty;
                IsLocationAccessDenied = false;
                HasLocationRegionStatus = false;
            }
        }
    }

    private async System.Threading.Tasks.Task EnableLocationDetectionAndMonitorAsync()
    {
        try
        {
            LocationRegionStatusText = "Detecting region from Windows location...";
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = true;

            string region = await LocationRegionService.Instance.RequestAndDetectRegionAsync(forceRefresh: true);
            if (_dispatcher.HasThreadAccess)
            {
                ApplyLocationDetectionOutcome(region, LocationRegionService.Instance.LastAccessDenied);
            }
            else
            {
                _dispatcher.TryEnqueue(() => ApplyLocationDetectionOutcome(region, LocationRegionService.Instance.LastAccessDenied));
            }

            if (!LocationRegionService.Instance.LastAccessDenied)
            {
                await LocationRegionService.Instance.StartMonitoringAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[StreamingSettingsViewModel] EnableLocationDetectionAndMonitorAsync error: {ex.Message}");
        }
    }

    private void ApplyLocationDetectionOutcome(string region, bool accessDenied)
    {
        if (!_settingsService.Current.UseLocationForRegion)
        {
            LocationRegionStatusText = string.Empty;
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = false;
            return;
        }

        if (accessDenied)
        {
            LocationRegionStatusText = "Location permission denied. Enable location access in Windows Privacy Settings.";
            IsLocationAccessDenied = true;
            HasLocationRegionStatus = true;
        }
        else if (!string.IsNullOrWhiteSpace(region))
        {
            LocationRegionStatusText = $"Detected region: {region}";
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = true;
        }
        else
        {
            LocationRegionStatusText = "Unable to detect location yet — using fallback region.";
            IsLocationAccessDenied = false;
            HasLocationRegionStatus = true;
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
            _hasPendingGeminiKeySave = true;
            if (_geminiKeyDebounceTimer != null)
            {
                _geminiKeyDebounceTimer.Stop();
                _geminiKeyDebounceTimer.Start();
            }
            else
            {
                _hasPendingGeminiKeySave = false;
                _settingsService.Save();
            }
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
        if (_hasPendingGeminiKeySave)
        {
            _geminiKeyDebounceTimer?.Stop();
            _hasPendingGeminiKeySave = false;
            _settingsService.Save();
        }
        IsTestingAi = true;
        AiConnectionStatus = "Pinging configured AI pipeline...";
        IsAiConnected = null;
        OnPropertyChanged(nameof(HasAiConnectionPending));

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
            OnPropertyChanged(nameof(HasAiConnectionPending));
        }
    }
}
