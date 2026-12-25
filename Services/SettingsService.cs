using LumiereMediaPlayer.Helpers;
using System;
using LumiereMediaPlayer.Models;
using System.IO;
using System.Threading.Tasks;
using Windows.Storage;

namespace LumiereMediaPlayer.Services;

public sealed class SettingsService : ISettingsService
{
    private const string ThemeKey = "Theme";
    private const string FoldersKey = "LibraryFolders";

    // Playback
    private const string AutoplayOnLaunchKey = "AutoplayOnLaunch";
    private const string ResumePlaybackPositionKey = "ResumePlaybackPosition";
    private const string SkipForwardIntervalKey = "SkipForwardInterval";
    private const string SkipBackwardIntervalKey = "SkipBackwardInterval";
    private const string AutoAdvanceToNextTrackKey = "AutoAdvanceToNextTrack";
    private const string RememberLastPlayedTrackKey = "RememberLastPlayedTrack";
    private const string CrossfadeEnabledKey = "CrossfadeEnabled";
    private const string CrossfadeDurationKey = "CrossfadeDuration";

    // Audio
    private const string EqualizerPresetKey = "EqualizerPreset";
    private const string DefaultVolumeKey = "DefaultVolume";
    private const string EnableSoundEffectsKey = "EnableSoundEffects";

    // Video
    private const string DefaultAspectRatioKey = "DefaultAspectRatio";
    private const string EnableHoverVideoPreviewKey = "EnableHoverVideoPreview";
    private const string PreciseSeekThumbnailsKey = "PreciseSeekThumbnails";

    // HDR & Color Pipeline
    private const string HdrModeKey = "HdrMode";
    private const string AutoBoostHdrBrightnessKey = "AutoBoostHdrBrightness";
    private const string ToneMappingModeKey = "ToneMappingMode";
    private const string LegacyPeakBrightnessNitsKey = "PeakBrightnessNits";
    private const string ShowHdrBadgeKey = "ShowHdrBadge";

    // Appearance
    private const string BackdropTypeKey = "BackdropType";
    private const string StudioWindowBaseKey = "StudioWindowBase";
    private const string StudioNavRailKey = "StudioNavRail";
    private const string StudioCanvasKey = "StudioCanvas";
    private const string StudioTransportBarKey = "StudioTransportBar";
    private const string AccentColorKey = "AccentColor";
    private const string CustomAccentColorHexKey = "CustomAccentColorHex";
    private const string ActiveThemePresetIdKey = "ActiveThemePresetId";
    private const string CustomThemePresetsKey = "CustomThemePresets";
    private const string AlwaysShowTransportBarKey = "AlwaysShowTransportBar";
    private const string FullscreenControlsSchemeKey = "FullscreenControlsScheme";
    private const string LiquidGlassRefractionKey = "LiquidGlassRefraction";
    private const string GlassyPresetKey = "GlassyPreset";
    private const string AutoHideTransportBarInStreamingKey = "AutoHideTransportBarInStreaming";
    private const string CardOrientationKey = "CardOrientation";

    // Controls & Interface
    private const string ShowOpenFilesOnHomeKey = "ShowOpenFilesOnHome";
    private const string OpenFilePositionCornerKey = "OpenFilePositionCorner";

    // Window State
    private const string WindowWidthKey = "WindowWidth";
    private const string WindowHeightKey = "WindowHeight";
    private const string WindowIsMaximizedKey = "WindowIsMaximized";
    private const string WindowPositionXKey = "WindowPositionX";
    private const string WindowPositionYKey = "WindowPositionY";

    // Library
    private const string AutomaticLibraryScanKey = "AutomaticLibraryScan";

    // Privacy & Security
    private const string RememberPlaybackPositionPerTrackKey = "RememberPlaybackPositionPerTrack";
    private const string EnableAppLockKey = "EnableAppLock";
    private const string AppLockWhenMinimizedKey = "AppLockWhenMinimized";

    // Accessibility
    private const string HighContrastModeKey = "HighContrastMode";
    private const string TextScaleKey = "TextScale";
    private const string ReduceMotionKey = "ReduceMotion";
    private const string ScreenReaderOptimizationKey = "ScreenReaderOptimization";
    private const string CaptionsAlwaysOnKey = "CaptionsAlwaysOn";
    private const string VisualNotificationsForSoundKey = "VisualNotificationsForSound";
    private const string KeyboardNavigationHighlightKey = "KeyboardNavigationHighlight";
    private const string FocusIndicatorThicknessKey = "FocusIndicatorThickness";
    private const string AutoReadControlsKey = "AutoReadControls";
    private const string LargerClickTargetsKey = "LargerClickTargets";
    private const string ColorBlindModeKey = "ColorBlindMode";

    // AI Features
    private const string AiLyricsTranslationEnabledKey = "AiLyricsTranslationEnabled";
    private const string AiTranslationTargetLanguageKey = "AiTranslationTargetLanguage";
    private const string AiSemanticSearchEnabledKey = "AiSemanticSearchEnabled";
    private const string GeminiApiKeyKey = "GeminiApiKey";
    private const string UseLocalAiKey = "UseLocalAi";
    private const string OllamaModelNameKey = "OllamaModelName";
    private const string AiEqualizerMatcherEnabledKey = "AiEqualizerMatcherEnabled";
    private const string VoiceClarityEnabledKey = "VoiceClarityEnabled";
    private const string NightModeEnabledKey = "NightModeEnabled";

    // Premium General Features Keys
    private const string SleepTimerMinutesKey = "SleepTimerMinutes";
    private const string SleepAtEndOfTrackKey = "SleepAtEndOfTrack";
    private const string CustomEqualizerGainsKey = "CustomEqualizerGains";
    private const string SavedCustomEqualizerGainsKey = "SavedCustomEqualizerGains";
    private const string SelectedReverbPresetKey = "SelectedReverbPreset";

    // Graphics, Navigation, Updates, Streaming & Sports Preferences
    private const string PreferredGpuKey = "PreferredGpu";
    private const string PreferredStreamingRegionKey = "PreferredStreamingRegion";
    private const string UseLocationForRegionKey = "UseLocationForRegion";
    private const string EnableSwipeNavigationKey = "EnableSwipeNavigation";
    private const string CreateShellShortcutsKey = "CreateShellShortcuts";
    private const string AutoCheckForUpdatesKey = "AutoCheckForUpdates";
    private const string UpdateChannelKey = "UpdateChannel";
    private const string FavoriteSportsLeaguesKey = "FavoriteSportsLeagues";
    private const string FavoriteSportsTeamsKey = "FavoriteSportsTeams";
    private const string LumexDisplayNameKey = "LumexDisplayName";
    private const string LumexSharingEnabledKey = "LumexSharingEnabled";
    private const string LumexMaxConcurrentPeersKey = "LumexMaxConcurrentPeers";
    private const string LumexMaxUploadMbpsKey = "LumexMaxUploadMbps";
    private const string LumexAllowLiveTranscodingKey = "LumexAllowLiveTranscoding";
    private const string LumexStunServersKey = "LumexStunServers";
    private const string LumexCustomTurnUrlKey = "LumexCustomTurnUrl";
    private const string LumexCustomTurnUsernameKey = "LumexCustomTurnUsername";
    private string _lastSavedTurnCredential = string.Empty;

    private static readonly string FallbackSettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LumiereMediaPlayer");
    private static readonly string FallbackSettingsPath = Path.Combine(FallbackSettingsDirectory, "settings.json");
    private readonly object _fileLock = new();
    private readonly object _secretsLock = new();
    private bool _useFileFallback;
    private volatile bool _secretsLoaded;
    private Task? _secretsLoadTask;
    private string? _lastSavedGeminiKey;

    public AppSettings Current { get; private set; } = new();

    public event EventHandler? SettingsChanged;

    public SettingsService()
    {
        Load();
    }

    public void Load()
    {
        Helpers.StartupProfiler.Mark("Settings.LoadStart");
        System.Collections.Generic.IDictionary<string, object>? values = null;
        if (!Helpers.PackageIdentityHelper.IsPackaged)
        {
            _useFileFallback = true;
            values = LoadFromFileFallback();
        }
        else
        {
            try
            {
                values = ApplicationData.Current.LocalSettings.Values;
            }
            catch (InvalidOperationException)
            {
                _useFileFallback = true;
                values = LoadFromFileFallback();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsService.Load] Fallback to file: {ex.Message}");
                _useFileFallback = true;
                values = LoadFromFileFallback();
            }
        }

        var settingsValues = values ?? new System.Collections.Generic.Dictionary<string, object>(StringComparer.Ordinal);
        Helpers.StartupProfiler.Mark("Settings.ReadValues");

        FullscreenControlsScheme loadedScheme = settingsValues.ContainsKey(FullscreenControlsSchemeKey)
            ? ParseFullscreenControlsScheme(settingsValues, FullscreenControlsSchemeKey, FullscreenControlsScheme.Acrylic)
            : (ReadBool(settingsValues, LiquidGlassRefractionKey, false)
                ? FullscreenControlsScheme.Glassy
                : FullscreenControlsScheme.Acrylic);

        Current = new AppSettings
        {
            Theme = ParseEnum(settingsValues, ThemeKey, AppThemeOption.Default),
            LibraryFolders = settingsValues.TryGetValue(FoldersKey, out var fj) && fj is string fjStr
                ? DeserializeFolders(fjStr)
                : [],

            // Playback
            AutoplayOnLaunch = ReadBool(settingsValues, AutoplayOnLaunchKey, false),
            ResumePlaybackPosition = ReadBool(settingsValues, ResumePlaybackPositionKey, true),
            SkipForwardInterval = ReadInt(settingsValues, SkipForwardIntervalKey, 30),
            SkipBackwardInterval = ReadInt(settingsValues, SkipBackwardIntervalKey, 10),
            AutoAdvanceToNextTrack = ReadBool(settingsValues, AutoAdvanceToNextTrackKey, true),
            RememberLastPlayedTrack = ReadBool(settingsValues, RememberLastPlayedTrackKey, true),
            CrossfadeEnabled = ReadBool(settingsValues, CrossfadeEnabledKey, false),
            CrossfadeDuration = ReadInt(settingsValues, CrossfadeDurationKey, 3),

            // Audio
            Equalizer = ParseEnum(settingsValues, EqualizerPresetKey, EqualizerPreset.Flat),
            DefaultVolume = ReadDouble(settingsValues, DefaultVolumeKey, 100.0),
            EnableSoundEffects = ReadBool(settingsValues, EnableSoundEffectsKey, true),

            // Video
            DefaultAspectRatio = ParseEnum(settingsValues, DefaultAspectRatioKey, AspectRatioOption.Auto),
            EnableHoverVideoPreview = ReadBool(settingsValues, EnableHoverVideoPreviewKey, true),
            PreciseSeekThumbnails = ReadBool(settingsValues, PreciseSeekThumbnailsKey, true),

            // HDR & Color Pipeline
            HdrMode = ParseEnum(settingsValues, HdrModeKey, HdrMode.Auto),
            AutoBoostHdrBrightness = ReadBool(settingsValues, AutoBoostHdrBrightnessKey, true),
            ToneMappingMode = ParseEnum(settingsValues, ToneMappingModeKey, ToneMappingMode.DisplayAdaptive),
            ShowHdrBadge = ReadBool(settingsValues, ShowHdrBadgeKey, true),

            // Appearance
            BackdropType = ParseEnum(settingsValues, BackdropTypeKey, AppThemeBackdrop.Mica),
            StudioWindowBase = ParseEnum(settingsValues, StudioWindowBaseKey, AppThemeBackdrop.Mica),
            StudioNavRail = ParseEnum(settingsValues, StudioNavRailKey, StudioNavRailStyle.MicaAltTint),
            StudioCanvas = ParseEnum(settingsValues, StudioCanvasKey, StudioCanvasStyle.SolidLayer),
            StudioTransportBar = ParseEnum(settingsValues, StudioTransportBarKey, StudioTransportBarStyle.FrostedAcrylic),
            AccentColor = ParseEnum(settingsValues, AccentColorKey, AccentColorOption.SystemDefault),
            CustomAccentColorHex = settingsValues.TryGetValue(CustomAccentColorHexKey, out var cHex) && cHex is string sHex ? sHex : null,
            ActiveThemePresetId = settingsValues.TryGetValue(ActiveThemePresetIdKey, out var atp) && atp is string sAtp ? sAtp : null,
            CustomThemePresets = settingsValues.TryGetValue(CustomThemePresetsKey, out var ctp) && ctp is string sCtp
                ? DeserializeCustomThemePresets(sCtp)
                : [],
            AlwaysShowTransportBar = ReadBool(settingsValues, AlwaysShowTransportBarKey, false),
            FullscreenControlsScheme = loadedScheme,
            LiquidGlassRefraction = loadedScheme == FullscreenControlsScheme.Glassy,
            GlassyPreset = ParseGlassyPreset(settingsValues, GlassyPresetKey, GlassyStylePreset.Crystal),
            AutoHideTransportBarInStreaming = ReadBool(settingsValues, AutoHideTransportBarInStreamingKey, true),
            CardOrientation = ParseEnum(settingsValues, CardOrientationKey, CardOrientation.Vertical),

            // Controls & Interface
            ShowOpenFilesOnHome = ReadBool(settingsValues, ShowOpenFilesOnHomeKey, true),
            OpenFilePositionCorner = ParseEnum(settingsValues, OpenFilePositionCornerKey, OpenFileCorner.TopRight),

            // Window State
            WindowWidth = ReadDouble(settingsValues, WindowWidthKey, 1200.0),
            WindowHeight = ReadDouble(settingsValues, WindowHeightKey, 800.0),
            WindowIsMaximized = ReadBool(settingsValues, WindowIsMaximizedKey, false),
            WindowPositionX = ReadInt(settingsValues, WindowPositionXKey, -1),
            WindowPositionY = ReadInt(settingsValues, WindowPositionYKey, -1),

            // Library
            AutomaticLibraryScan = ReadBool(settingsValues, AutomaticLibraryScanKey, true),

            // Privacy & Security
            RememberPlaybackPositionPerTrack = ReadBool(settingsValues, RememberPlaybackPositionPerTrackKey, true),
            EnableAppLock = ReadBool(settingsValues, EnableAppLockKey, false),
            AppLockWhenMinimized = ReadBool(settingsValues, AppLockWhenMinimizedKey, false),

            // Accessibility
            HighContrastMode = ReadBool(settingsValues, HighContrastModeKey, false),
            TextScale = ReadDouble(settingsValues, TextScaleKey, 1.0),
            ReduceMotion = ReadBool(settingsValues, ReduceMotionKey, false),
            ScreenReaderOptimization = ReadBool(settingsValues, ScreenReaderOptimizationKey, false),
            CaptionsAlwaysOn = ReadBool(settingsValues, CaptionsAlwaysOnKey, false),
            VisualNotificationsForSound = ReadBool(settingsValues, VisualNotificationsForSoundKey, false),
            KeyboardNavigationHighlight = ReadBool(settingsValues, KeyboardNavigationHighlightKey, true),
            FocusIndicatorThickness = ReadInt(settingsValues, FocusIndicatorThicknessKey, 2),
            AutoReadControls = ReadBool(settingsValues, AutoReadControlsKey, false),
            LargerClickTargets = ReadBool(settingsValues, LargerClickTargetsKey, false),
            ColorBlindMode = ParseEnum(settingsValues, ColorBlindModeKey, ColorBlindMode.Off),

            // AI Features
            AiLyricsTranslationEnabled = ReadBool(settingsValues, AiLyricsTranslationEnabledKey, false),
            AiTranslationTargetLanguage = settingsValues.TryGetValue(AiTranslationTargetLanguageKey, out var aiLang) && aiLang is string sAiLang ? sAiLang : "Hindi",
            AiSemanticSearchEnabled = ReadBool(settingsValues, AiSemanticSearchEnabledKey, false),
            UseLocalAi = ReadBool(settingsValues, UseLocalAiKey, false),
            OllamaModelName = settingsValues.TryGetValue(OllamaModelNameKey, out var oModel) && oModel is string sOModel ? sOModel : "llama3.2",
            AiEqualizerMatcherEnabled = ReadBool(settingsValues, AiEqualizerMatcherEnabledKey, false),
            VoiceClarityEnabled = ReadBool(settingsValues, VoiceClarityEnabledKey, false),
            NightModeEnabled = ReadBool(settingsValues, NightModeEnabledKey, false),

            // Premium Features
            SleepTimerMinutes = ReadInt(settingsValues, SleepTimerMinutesKey, 0),
            SleepAtEndOfTrack = ReadBool(settingsValues, SleepAtEndOfTrackKey, false),
            CustomEqualizerGains = settingsValues.TryGetValue(CustomEqualizerGainsKey, out var eqGains) && eqGains is string sEqGains ? sEqGains : "0,0,0,0,0,0,0,0,0,0",
            SavedCustomEqualizerGains = settingsValues.TryGetValue(SavedCustomEqualizerGainsKey, out var savedEqGains) && savedEqGains is string sSavedEqGains
                ? sSavedEqGains
                : (ParseEnum(settingsValues, EqualizerPresetKey, EqualizerPreset.Flat) == EqualizerPreset.Custom &&
                   settingsValues.TryGetValue(CustomEqualizerGainsKey, out var legacyCustom) &&
                   legacyCustom is string sLegacyCustom
                    ? sLegacyCustom
                    : "0,0,0,0,0,0,0,0,0,0"),
            SelectedReverbPreset = settingsValues.TryGetValue(SelectedReverbPresetKey, out var reverb) && reverb is string sReverb ? sReverb : "None",

            // Graphics, Navigation, Updates, Streaming & Sports Preferences
            PreferredGpu = ParseEnum(settingsValues, PreferredGpuKey, GpuPreference.Auto),
            PreferredStreamingRegion = settingsValues.TryGetValue(PreferredStreamingRegionKey, out var psr) && psr is string sPsr ? sPsr : string.Empty,
            UseLocationForRegion = ReadBool(settingsValues, UseLocationForRegionKey, false),
            EnableSwipeNavigation = ReadBool(settingsValues, EnableSwipeNavigationKey, true),
            CreateShellShortcuts = ReadBool(settingsValues, CreateShellShortcutsKey, false),
            AutoCheckForUpdates = ReadBool(settingsValues, AutoCheckForUpdatesKey, false),
            UpdateChannel = settingsValues.TryGetValue(UpdateChannelKey, out var uch) && uch is string sUch ? sUch : string.Empty,
            FavoriteSportsLeagues = settingsValues.TryGetValue(FavoriteSportsLeaguesKey, out var fsl) && fsl is string sFsl ? DeserializeFolders(sFsl) : [],
            FavoriteSportsTeams = settingsValues.TryGetValue(FavoriteSportsTeamsKey, out var fst) && fst is string sFst ? DeserializeFolders(sFst) : [],
            LumexDisplayName = settingsValues.TryGetValue(LumexDisplayNameKey, out var ldn) && ldn is string sLdn ? sLdn : string.Empty,
            LumexSharingEnabled = ReadBool(settingsValues, LumexSharingEnabledKey, true),
            LumexMaxConcurrentPeers = ReadInt(settingsValues, LumexMaxConcurrentPeersKey, 3),
            LumexMaxUploadMbps = ReadInt(settingsValues, LumexMaxUploadMbpsKey, 0),
            LumexAllowLiveTranscoding = ReadBool(settingsValues, LumexAllowLiveTranscodingKey, true),
            LumexStunServers = settingsValues.TryGetValue(LumexStunServersKey, out var lstun) && lstun is string sLstun && !string.IsNullOrWhiteSpace(sLstun) ? sLstun : "stun.l.google.com:19302, stun.cloudflare.com:3478",
            LumexCustomTurnUrl = settingsValues.TryGetValue(LumexCustomTurnUrlKey, out var lturn) && lturn is string sLturn ? sLturn : string.Empty,
            LumexCustomTurnUsername = settingsValues.TryGetValue(LumexCustomTurnUsernameKey, out var luser) && luser is string sLuser ? sLuser : string.Empty,
        };

        if (settingsValues.TryGetValue(GeminiApiKeyKey, out var legacyKey) && legacyKey is string sLegacyKey && !string.IsNullOrWhiteSpace(sLegacyKey))
        {
            Current.GeminiApiKey = sLegacyKey;
            Helpers.SecureStorageHelper.SaveSecret(GeminiApiKeyKey, sLegacyKey);
            settingsValues.Remove(GeminiApiKeyKey);
        }
        _lastSavedGeminiKey = Current.GeminiApiKey ?? string.Empty;
        _lastSavedTurnCredential = Current.LumexTurnCredential ?? string.Empty;
        Helpers.StartupProfiler.Mark("Settings.LoadEnd");
    }

    /// <summary>
    /// Loads encrypted vault credentials once without blocking UI startup.
    /// </summary>
    public void EnsureSecretsLoaded()
    {
        if (_secretsLoaded)
        {
            return;
        }

        lock (_secretsLock)
        {
            if (_secretsLoaded)
            {
                return;
            }

            var secrets = Helpers.SecureStorageHelper.GetSecrets("LumexTurnCredential", "GeminiApiKey");
            if (secrets.TryGetValue("LumexTurnCredential", out var storedTurnCred) && !string.IsNullOrEmpty(storedTurnCred))
            {
                if (string.IsNullOrEmpty(Current.LumexTurnCredential))
                {
                    Current.LumexTurnCredential = storedTurnCred;
                }
                _lastSavedTurnCredential = storedTurnCred;
            }

            if (secrets.TryGetValue("GeminiApiKey", out var storedGeminiKey) && !string.IsNullOrEmpty(storedGeminiKey))
            {
                if (string.IsNullOrEmpty(Current.GeminiApiKey))
                {
                    Current.GeminiApiKey = storedGeminiKey;
                }
                _lastSavedGeminiKey = storedGeminiKey;
            }

            _secretsLoaded = true;
        }
    }

    public Task EnsureSecretsLoadedAsync()
    {
        if (_secretsLoaded)
        {
            return Task.CompletedTask;
        }

        lock (_secretsLock)
        {
            return _secretsLoadTask ??= Task.Run(EnsureSecretsLoaded);
        }
    }

    private Microsoft.UI.Xaml.DispatcherTimer? _saveDebounceTimer;

    public void Save()
    {
        if (App.MainDispatcher != null && App.MainDispatcher.HasThreadAccess)
        {
            if (_saveDebounceTimer == null)
            {
                _saveDebounceTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _saveDebounceTimer.Tick += (s, e) =>
                {
                    _saveDebounceTimer.Stop();
                    ExecuteSave();
                };
            }
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
        else
        {
            ExecuteSave();
        }
    }

    public void SaveImmediate()
    {
        _saveDebounceTimer?.Stop();
        ExecuteSave();
    }

    private System.Collections.Generic.Dictionary<string, object> LoadFromFileFallback()
    {
        var propSet = new System.Collections.Generic.Dictionary<string, object>(StringComparer.Ordinal);
        try
        {
            string? json = null;
            lock (_fileLock)
            {
                if (File.Exists(FallbackSettingsPath))
                {
                    json = File.ReadAllText(FallbackSettingsPath);
                }
            }

            if (!string.IsNullOrEmpty(json))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    switch (prop.Value.ValueKind)
                    {
                        case System.Text.Json.JsonValueKind.True:
                            propSet[prop.Name] = true;
                            break;
                        case System.Text.Json.JsonValueKind.False:
                            propSet[prop.Name] = false;
                            break;
                        case System.Text.Json.JsonValueKind.String:
                            propSet[prop.Name] = prop.Value.GetString() ?? string.Empty;
                            break;
                        case System.Text.Json.JsonValueKind.Number:
                            if (prop.Value.TryGetInt32(out int iVal))
                            {
                                propSet[prop.Name] = iVal;
                            }
                            else if (prop.Value.TryGetDouble(out double dVal))
                            {
                                propSet[prop.Name] = dVal;
                            }
                            break;
                        default:
                            propSet[prop.Name] = prop.Value.GetRawText();
                            break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.LoadFromFileFallback] Error: {ex.Message}");
        }

        return propSet;
    }

    private void ExecuteSave()
    {
        EnsureSecretsLoaded();

        string currentTurnCred = Current.LumexTurnCredential ?? string.Empty;
        if (!string.Equals(_lastSavedTurnCredential, currentTurnCred, StringComparison.Ordinal))
        {
            Helpers.SecureStorageHelper.SaveSecret("LumexTurnCredential", currentTurnCred);
            _lastSavedTurnCredential = currentTurnCred;
        }

        string currentGeminiKey = Current.GeminiApiKey ?? string.Empty;
        if (!string.Equals(_lastSavedGeminiKey, currentGeminiKey, StringComparison.Ordinal))
        {
            Helpers.SecureStorageHelper.SaveSecret("GeminiApiKey", currentGeminiKey);
            _lastSavedGeminiKey = currentGeminiKey;
        }

        if (_useFileFallback)
        {
            SaveToFileFallback();
        }
        else
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings;
                if (s?.Values != null)
                {
                    SaveToPropertySet(s.Values);
                }
                else
                {
                    _useFileFallback = true;
                    SaveToFileFallback();
                }
            }
            catch (InvalidOperationException)
            {
                _useFileFallback = true;
                SaveToFileFallback();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SettingsService.ExecuteSave] Error: {ex.Message}");
                _useFileFallback = true;
                SaveToFileFallback();
            }
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveToPropertySet(Windows.Foundation.Collections.IPropertySet values)
    {
        values[ThemeKey] = Current.Theme.ToString();
        values[FoldersKey] = System.Text.Json.JsonSerializer.Serialize(Current.LibraryFolders);

        // Playback
        values[AutoplayOnLaunchKey] = Current.AutoplayOnLaunch;
        values[ResumePlaybackPositionKey] = Current.ResumePlaybackPosition;
        values[SkipForwardIntervalKey] = Current.SkipForwardInterval;
        values[SkipBackwardIntervalKey] = Current.SkipBackwardInterval;
        values[AutoAdvanceToNextTrackKey] = Current.AutoAdvanceToNextTrack;
        values[RememberLastPlayedTrackKey] = Current.RememberLastPlayedTrack;
        values[CrossfadeEnabledKey] = Current.CrossfadeEnabled;
        values[CrossfadeDurationKey] = Current.CrossfadeDuration;

        // Audio
        values[EqualizerPresetKey] = Current.Equalizer.ToString();
        values[DefaultVolumeKey] = Current.DefaultVolume;
        values[EnableSoundEffectsKey] = Current.EnableSoundEffects;

        // Video
        values[DefaultAspectRatioKey] = Current.DefaultAspectRatio.ToString();
        values[EnableHoverVideoPreviewKey] = Current.EnableHoverVideoPreview;
        values[PreciseSeekThumbnailsKey] = Current.PreciseSeekThumbnails;

        // HDR & Color Pipeline
        values[HdrModeKey] = Current.HdrMode.ToString();
        values[AutoBoostHdrBrightnessKey] = Current.AutoBoostHdrBrightness;
        values[ToneMappingModeKey] = Current.ToneMappingMode.ToString();
        values.Remove(LegacyPeakBrightnessNitsKey);
        values[ShowHdrBadgeKey] = Current.ShowHdrBadge;

        // Appearance
        values[BackdropTypeKey] = Current.BackdropType.ToString();
        values[StudioWindowBaseKey] = Current.StudioWindowBase.ToString();
        values[StudioNavRailKey] = Current.StudioNavRail.ToString();
        values[StudioCanvasKey] = Current.StudioCanvas.ToString();
        values[StudioTransportBarKey] = Current.StudioTransportBar.ToString();
        values[AccentColorKey] = Current.AccentColor.ToString();
        if (Current.CustomAccentColorHex != null) values[CustomAccentColorHexKey] = Current.CustomAccentColorHex;
        else values.Remove(CustomAccentColorHexKey);
        if (Current.ActiveThemePresetId != null) values[ActiveThemePresetIdKey] = Current.ActiveThemePresetId;
        else values.Remove(ActiveThemePresetIdKey);
        values[CustomThemePresetsKey] = System.Text.Json.JsonSerializer.Serialize(Current.CustomThemePresets);
        values[AlwaysShowTransportBarKey] = Current.AlwaysShowTransportBar;
        values[FullscreenControlsSchemeKey] = Current.FullscreenControlsScheme.ToString();
        values[LiquidGlassRefractionKey] = Current.FullscreenControlsScheme == FullscreenControlsScheme.Glassy;
        values[GlassyPresetKey] = Current.GlassyPreset.ToString();
        values[AutoHideTransportBarInStreamingKey] = Current.AutoHideTransportBarInStreaming;
        values[CardOrientationKey] = Current.CardOrientation.ToString();

        // Controls & Interface
        values[ShowOpenFilesOnHomeKey] = Current.ShowOpenFilesOnHome;
        values[OpenFilePositionCornerKey] = Current.OpenFilePositionCorner.ToString();

        // Window State
        values[WindowWidthKey] = Current.WindowWidth;
        values[WindowHeightKey] = Current.WindowHeight;
        values[WindowIsMaximizedKey] = Current.WindowIsMaximized;
        values[WindowPositionXKey] = Current.WindowPositionX;
        values[WindowPositionYKey] = Current.WindowPositionY;

        // Library
        values[AutomaticLibraryScanKey] = Current.AutomaticLibraryScan;

        // Privacy & Security
        values[RememberPlaybackPositionPerTrackKey] = Current.RememberPlaybackPositionPerTrack;
        values[EnableAppLockKey] = Current.EnableAppLock;
        values[AppLockWhenMinimizedKey] = Current.AppLockWhenMinimized;

        // Accessibility
        values[HighContrastModeKey] = Current.HighContrastMode;
        values[TextScaleKey] = Current.TextScale;
        values[ReduceMotionKey] = Current.ReduceMotion;
        values[ScreenReaderOptimizationKey] = Current.ScreenReaderOptimization;
        values[CaptionsAlwaysOnKey] = Current.CaptionsAlwaysOn;
        values[VisualNotificationsForSoundKey] = Current.VisualNotificationsForSound;
        values[KeyboardNavigationHighlightKey] = Current.KeyboardNavigationHighlight;
        values[FocusIndicatorThicknessKey] = Current.FocusIndicatorThickness;
        values[AutoReadControlsKey] = Current.AutoReadControls;
        values[LargerClickTargetsKey] = Current.LargerClickTargets;
        values[ColorBlindModeKey] = Current.ColorBlindMode.ToString();

        // AI Features
        values[AiLyricsTranslationEnabledKey] = Current.AiLyricsTranslationEnabled;
        values[AiTranslationTargetLanguageKey] = Current.AiTranslationTargetLanguage;
        values[AiSemanticSearchEnabledKey] = Current.AiSemanticSearchEnabled;
        values.Remove(GeminiApiKeyKey); // Never persist plaintext in LocalSettings
        values[UseLocalAiKey] = Current.UseLocalAi;
        values[OllamaModelNameKey] = Current.OllamaModelName;
        values[AiEqualizerMatcherEnabledKey] = Current.AiEqualizerMatcherEnabled;
        values[VoiceClarityEnabledKey] = Current.VoiceClarityEnabled;
        values[NightModeEnabledKey] = Current.NightModeEnabled;

        // Premium Features
        values[SleepTimerMinutesKey] = Current.SleepTimerMinutes;
        values[SleepAtEndOfTrackKey] = Current.SleepAtEndOfTrack;
        values[CustomEqualizerGainsKey] = Current.CustomEqualizerGains;
        values[SavedCustomEqualizerGainsKey] = Current.SavedCustomEqualizerGains;
        values[SelectedReverbPresetKey] = Current.SelectedReverbPreset;

        // Graphics, Navigation, Updates, Streaming & Sports Preferences
        values[PreferredGpuKey] = Current.PreferredGpu.ToString();
        values[PreferredStreamingRegionKey] = Current.PreferredStreamingRegion ?? string.Empty;
        values[UseLocationForRegionKey] = Current.UseLocationForRegion;
        values[EnableSwipeNavigationKey] = Current.EnableSwipeNavigation;
        values[CreateShellShortcutsKey] = Current.CreateShellShortcuts;
        values[AutoCheckForUpdatesKey] = Current.AutoCheckForUpdates;
        values[UpdateChannelKey] = Current.UpdateChannel ?? string.Empty;
        values[FavoriteSportsLeaguesKey] = System.Text.Json.JsonSerializer.Serialize(Current.FavoriteSportsLeagues);
        values[FavoriteSportsTeamsKey] = System.Text.Json.JsonSerializer.Serialize(Current.FavoriteSportsTeams);
        values[LumexDisplayNameKey] = Current.LumexDisplayName ?? string.Empty;
        values[LumexSharingEnabledKey] = Current.LumexSharingEnabled;
        values[LumexMaxConcurrentPeersKey] = Current.LumexMaxConcurrentPeers;
        values[LumexMaxUploadMbpsKey] = Current.LumexMaxUploadMbps;
        values[LumexAllowLiveTranscodingKey] = Current.LumexAllowLiveTranscoding;
        values[LumexStunServersKey] = Current.LumexStunServers ?? string.Empty;
        values[LumexCustomTurnUrlKey] = Current.LumexCustomTurnUrl ?? string.Empty;
        values[LumexCustomTurnUsernameKey] = Current.LumexCustomTurnUsername ?? string.Empty;
    }

    private void SaveToFileFallback()
    {
        try
        {
            var dict = new Dictionary<string, object>
            {
                [ThemeKey] = Current.Theme.ToString(),
                [FoldersKey] = System.Text.Json.JsonSerializer.Serialize(Current.LibraryFolders),

                // Playback
                [AutoplayOnLaunchKey] = Current.AutoplayOnLaunch,
                [ResumePlaybackPositionKey] = Current.ResumePlaybackPosition,
                [SkipForwardIntervalKey] = Current.SkipForwardInterval,
                [SkipBackwardIntervalKey] = Current.SkipBackwardInterval,
                [AutoAdvanceToNextTrackKey] = Current.AutoAdvanceToNextTrack,
                [RememberLastPlayedTrackKey] = Current.RememberLastPlayedTrack,
                [CrossfadeEnabledKey] = Current.CrossfadeEnabled,
                [CrossfadeDurationKey] = Current.CrossfadeDuration,

                // Audio
                [EqualizerPresetKey] = Current.Equalizer.ToString(),
                [DefaultVolumeKey] = Current.DefaultVolume,
                [EnableSoundEffectsKey] = Current.EnableSoundEffects,

                // Video
                [DefaultAspectRatioKey] = Current.DefaultAspectRatio.ToString(),
                [EnableHoverVideoPreviewKey] = Current.EnableHoverVideoPreview,
                [PreciseSeekThumbnailsKey] = Current.PreciseSeekThumbnails,

                // HDR & Color Pipeline
                [HdrModeKey] = Current.HdrMode.ToString(),
                [AutoBoostHdrBrightnessKey] = Current.AutoBoostHdrBrightness,
                [ToneMappingModeKey] = Current.ToneMappingMode.ToString(),
                [ShowHdrBadgeKey] = Current.ShowHdrBadge,

                // Appearance
                [BackdropTypeKey] = Current.BackdropType.ToString(),
                [StudioWindowBaseKey] = Current.StudioWindowBase.ToString(),
                [StudioNavRailKey] = Current.StudioNavRail.ToString(),
                [StudioCanvasKey] = Current.StudioCanvas.ToString(),
                [StudioTransportBarKey] = Current.StudioTransportBar.ToString(),
                [AccentColorKey] = Current.AccentColor.ToString(),
                [CustomAccentColorHexKey] = Current.CustomAccentColorHex ?? string.Empty,
                [ActiveThemePresetIdKey] = Current.ActiveThemePresetId ?? string.Empty,
                [CustomThemePresetsKey] = System.Text.Json.JsonSerializer.Serialize(Current.CustomThemePresets),
                [AlwaysShowTransportBarKey] = Current.AlwaysShowTransportBar,
                [FullscreenControlsSchemeKey] = Current.FullscreenControlsScheme.ToString(),
                [LiquidGlassRefractionKey] = Current.FullscreenControlsScheme == FullscreenControlsScheme.Glassy,
                [GlassyPresetKey] = Current.GlassyPreset.ToString(),
                [AutoHideTransportBarInStreamingKey] = Current.AutoHideTransportBarInStreaming,
                [CardOrientationKey] = Current.CardOrientation.ToString(),

                // Controls & Interface
                [ShowOpenFilesOnHomeKey] = Current.ShowOpenFilesOnHome,
                [OpenFilePositionCornerKey] = Current.OpenFilePositionCorner.ToString(),

                // Window State
                [WindowWidthKey] = Current.WindowWidth,
                [WindowHeightKey] = Current.WindowHeight,
                [WindowIsMaximizedKey] = Current.WindowIsMaximized,
                [WindowPositionXKey] = Current.WindowPositionX,
                [WindowPositionYKey] = Current.WindowPositionY,

                // Library
                [AutomaticLibraryScanKey] = Current.AutomaticLibraryScan,

                // Privacy & Security
                [RememberPlaybackPositionPerTrackKey] = Current.RememberPlaybackPositionPerTrack,
                [EnableAppLockKey] = Current.EnableAppLock,
                [AppLockWhenMinimizedKey] = Current.AppLockWhenMinimized,

                // Accessibility
                [HighContrastModeKey] = Current.HighContrastMode,
                [TextScaleKey] = Current.TextScale,
                [ReduceMotionKey] = Current.ReduceMotion,
                [ScreenReaderOptimizationKey] = Current.ScreenReaderOptimization,
                [CaptionsAlwaysOnKey] = Current.CaptionsAlwaysOn,
                [VisualNotificationsForSoundKey] = Current.VisualNotificationsForSound,
                [KeyboardNavigationHighlightKey] = Current.KeyboardNavigationHighlight,
                [FocusIndicatorThicknessKey] = Current.FocusIndicatorThickness,
                [AutoReadControlsKey] = Current.AutoReadControls,
                [LargerClickTargetsKey] = Current.LargerClickTargets,
                [ColorBlindModeKey] = Current.ColorBlindMode.ToString(),

                // AI Features
                [AiLyricsTranslationEnabledKey] = Current.AiLyricsTranslationEnabled,
                [AiTranslationTargetLanguageKey] = Current.AiTranslationTargetLanguage,
                [AiSemanticSearchEnabledKey] = Current.AiSemanticSearchEnabled,
                [UseLocalAiKey] = Current.UseLocalAi,
                [OllamaModelNameKey] = Current.OllamaModelName,
                [AiEqualizerMatcherEnabledKey] = Current.AiEqualizerMatcherEnabled,
                [VoiceClarityEnabledKey] = Current.VoiceClarityEnabled,
                [NightModeEnabledKey] = Current.NightModeEnabled,

                // Premium Features
                [SleepTimerMinutesKey] = Current.SleepTimerMinutes,
                [SleepAtEndOfTrackKey] = Current.SleepAtEndOfTrack,
                [CustomEqualizerGainsKey] = Current.CustomEqualizerGains,
                [SavedCustomEqualizerGainsKey] = Current.SavedCustomEqualizerGains,
                [SelectedReverbPresetKey] = Current.SelectedReverbPreset,

                // Graphics, Navigation, Updates, Streaming & Sports Preferences
                [PreferredGpuKey] = Current.PreferredGpu.ToString(),
                [PreferredStreamingRegionKey] = Current.PreferredStreamingRegion ?? string.Empty,
                [UseLocationForRegionKey] = Current.UseLocationForRegion,
                [EnableSwipeNavigationKey] = Current.EnableSwipeNavigation,
                [CreateShellShortcutsKey] = Current.CreateShellShortcuts,
                [AutoCheckForUpdatesKey] = Current.AutoCheckForUpdates,
                [UpdateChannelKey] = Current.UpdateChannel ?? string.Empty,
                [FavoriteSportsLeaguesKey] = System.Text.Json.JsonSerializer.Serialize(Current.FavoriteSportsLeagues),
                [FavoriteSportsTeamsKey] = System.Text.Json.JsonSerializer.Serialize(Current.FavoriteSportsTeams),
                [LumexDisplayNameKey] = Current.LumexDisplayName ?? string.Empty,
                [LumexSharingEnabledKey] = Current.LumexSharingEnabled,
                [LumexMaxConcurrentPeersKey] = Current.LumexMaxConcurrentPeers,
                [LumexMaxUploadMbpsKey] = Current.LumexMaxUploadMbps,
                [LumexAllowLiveTranscodingKey] = Current.LumexAllowLiveTranscoding,
                [LumexStunServersKey] = Current.LumexStunServers ?? string.Empty,
                [LumexCustomTurnUrlKey] = Current.LumexCustomTurnUrl ?? string.Empty,
                [LumexCustomTurnUsernameKey] = Current.LumexCustomTurnUsername ?? string.Empty
            };

            var json = System.Text.Json.JsonSerializer.Serialize(dict, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            lock (_fileLock)
            {
                Directory.CreateDirectory(FallbackSettingsDirectory);
                var tmpPath = FallbackSettingsPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, FallbackSettingsPath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.SaveToFileFallback] Error: {ex.Message}");
        }
    }

    public void SetTheme(AppThemeOption theme)
    {
        Current.Theme = theme;
        Save();
    }

    public static string NormalizeFolderPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try
        {
            string full = Path.GetFullPath(path.Trim());
            string root = Path.GetPathRoot(full) ?? string.Empty;
            return full.Length > root.Length
                ? Path.TrimEndingDirectorySeparator(full)
                : full;
        }
        catch
        {
            return path.Trim();
        }
    }

    public void AddLibraryFolder(string path) => AddLibraryFolder(path, skipBackgroundScan: false);

    public void AddLibraryFolder(string path, bool skipBackgroundScan)
    {
        string normalized = NormalizeFolderPath(path);
        if (string.IsNullOrWhiteSpace(normalized)) return;

        if (!Current.LibraryFolders.Any(p => string.Equals(NormalizeFolderPath(p), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            Current.LibraryFolders.Add(normalized);
            Save();
            MediaLibraryService.StartWatchingDirectory(normalized);
            if (!skipBackgroundScan)
            {
                _ = Task.Run(() => MediaLibraryService.ScanFolderPathAsync(normalized));
            }
        }
    }

    public void RemoveLibraryFolder(string path)
    {
        string normalized = NormalizeFolderPath(path);
        if (string.IsNullOrWhiteSpace(normalized)) return;

        Current.LibraryFolders.RemoveAll(p =>
            string.Equals(NormalizeFolderPath(p), normalized, StringComparison.OrdinalIgnoreCase));
        Save();
        MediaLibraryService.StopWatchingDirectory(normalized);
        _ = MediaLibraryService.RemoveTracksUnderFolderAsync(normalized, Current.LibraryFolders.ToList());
    }

    public void ResetSettings()
    {
        try
        {
            var s = ApplicationData.Current.LocalSettings;
            if (s?.Values != null)
            {
                // Remove all known keys
                string[] allKeys =
                [
                    ThemeKey, FoldersKey,
                    AutoplayOnLaunchKey, ResumePlaybackPositionKey, SkipForwardIntervalKey, SkipBackwardIntervalKey,
                    AutoAdvanceToNextTrackKey, RememberLastPlayedTrackKey,
                    CrossfadeEnabledKey, CrossfadeDurationKey,
                    EqualizerPresetKey, DefaultVolumeKey,
                    DefaultAspectRatioKey, EnableHoverVideoPreviewKey, PreciseSeekThumbnailsKey,
                    HdrModeKey, AutoBoostHdrBrightnessKey, ToneMappingModeKey, LegacyPeakBrightnessNitsKey, ShowHdrBadgeKey,
                    BackdropTypeKey, StudioWindowBaseKey, StudioNavRailKey, StudioCanvasKey, StudioTransportBarKey,
                    AccentColorKey, CustomAccentColorHexKey, ActiveThemePresetIdKey, CustomThemePresetsKey,
                    AlwaysShowTransportBarKey, "AcrylicTransportBar", "GlobalAcrylicDefaultMigratedV1", FullscreenControlsSchemeKey, LiquidGlassRefractionKey, GlassyPresetKey, "LiquidGlassBlurAmount", "LiquidGlassRefractionAmount", "LiquidGlassPassThroughAmount", "LiquidGlassSheenAmount", AutoHideTransportBarInStreamingKey, CardOrientationKey,
                    ShowOpenFilesOnHomeKey, OpenFilePositionCornerKey,
                    EnableSoundEffectsKey, AutomaticLibraryScanKey,
                    RememberPlaybackPositionPerTrackKey, EnableAppLockKey, AppLockWhenMinimizedKey,
                    HighContrastModeKey, TextScaleKey, ReduceMotionKey,
                    ScreenReaderOptimizationKey, CaptionsAlwaysOnKey, VisualNotificationsForSoundKey,
                    KeyboardNavigationHighlightKey, FocusIndicatorThicknessKey, AutoReadControlsKey,
                    LargerClickTargetsKey, ColorBlindModeKey,
                    AiLyricsTranslationEnabledKey, AiTranslationTargetLanguageKey, AiSemanticSearchEnabledKey, GeminiApiKeyKey,
                    UseLocalAiKey, OllamaModelNameKey,
                    AiEqualizerMatcherEnabledKey, VoiceClarityEnabledKey, NightModeEnabledKey,
                    SleepTimerMinutesKey, SleepAtEndOfTrackKey, CustomEqualizerGainsKey, SavedCustomEqualizerGainsKey, SelectedReverbPresetKey,
                    PreferredGpuKey, PreferredStreamingRegionKey, UseLocationForRegionKey, EnableSwipeNavigationKey,
                    CreateShellShortcutsKey, AutoCheckForUpdatesKey, FavoriteSportsLeaguesKey, FavoriteSportsTeamsKey,
                    LumexDisplayNameKey, LumexSharingEnabledKey, LumexMaxConcurrentPeersKey, LumexMaxUploadMbpsKey,
                    LumexAllowLiveTranscodingKey, LumexStunServersKey, LumexCustomTurnUrlKey, LumexCustomTurnUsernameKey
                ];

                foreach (var key in allKeys)
                {
                    s.Values.Remove(key);
                }

                var dynamicKeys = new System.Collections.Generic.List<string>();
                foreach (var pair in s.Values)
                {
                    if (pair.Key.StartsWith("TrackPos_", StringComparison.Ordinal) ||
                        pair.Key.StartsWith("Search_", StringComparison.Ordinal) ||
                        pair.Key.StartsWith("Recent_", StringComparison.Ordinal) ||
                        string.Equals(pair.Key, "LastPlayedTrackId", StringComparison.Ordinal) ||
                        string.Equals(pair.Key, "LastPlayedTrackFallback", StringComparison.Ordinal))
                    {
                        dynamicKeys.Add(pair.Key);
                    }
                }
                foreach (var key in dynamicKeys)
                {
                    s.Values.Remove(key);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.ResetSettings] Error: {ex.Message}");
        }

        Services.Search.SearchHistoryService.ClearHistory();
        try { if (AppServices.HistoryService != null) _ = AppServices.HistoryService.ClearHistoryAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        try { Windows.Storage.AccessCache.StorageApplicationPermissions.MostRecentlyUsedList.Clear(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        Helpers.SecureStorageHelper.DeleteSecret("GeminiApiKey");
        _lastSavedGeminiKey = string.Empty;
        Helpers.SecureStorageHelper.DeleteSecret("LumexTurnCredential");
        _lastSavedTurnCredential = string.Empty;

        lock (_fileLock)
        {
            if (File.Exists(FallbackSettingsPath))
            {
                try { File.Delete(FallbackSettingsPath); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }

        Load();
        Save();
        MediaLibraryService.ClearLibrary();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async System.Threading.Tasks.Task ResetPlaybackHistoryAndCacheAsync()
    {
        try
        {
            var tempFolder = ApplicationData.Current.TemporaryFolder;
            var files = await tempFolder.GetFilesAsync();
            foreach (var file in files)
            {
                try { await file.DeleteAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            var folders = await tempFolder.GetFoldersAsync();
            foreach (var folder in folders)
            {
                try { await folder.DeleteAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            var cacheFolder = ApplicationData.Current.LocalCacheFolder;
            var files = await cacheFolder.GetFilesAsync();
            foreach (var file in files)
            {
                try { await file.DeleteAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            var folders = await cacheFolder.GetFoldersAsync();
            foreach (var folder in folders)
            {
                try { await folder.DeleteAsync(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            var localSettings = ApplicationData.Current.LocalSettings;
            var keysToRemove = new System.Collections.Generic.List<string>();
            foreach (var pair in localSettings.Values)
            {
                if (pair.Key.StartsWith("TrackPos_", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "LastPlayedTrackId", StringComparison.Ordinal) ||
                    string.Equals(pair.Key, "LastPlayedTrackFallback", StringComparison.Ordinal))
                {
                    keysToRemove.Add(pair.Key);
                }
            }
            foreach (var key in keysToRemove)
            {
                localSettings.Values.Remove(key);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            if (AppServices.HistoryService != null)
            {
                await AppServices.HistoryService.ClearHistoryAsync();
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            Windows.Storage.AccessCache.StorageApplicationPermissions.MostRecentlyUsedList.Clear();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Helper methods ─────────────────────────────────────────────────

    private static bool ReadBool(System.Collections.Generic.IDictionary<string, object> s, string key, bool defaultValue) =>
        s.TryGetValue(key, out var v) && v is bool b ? b : defaultValue;

    private static int ReadInt(System.Collections.Generic.IDictionary<string, object> s, string key, int defaultValue) =>
        s.TryGetValue(key, out var v) && (v is int i || (v is double d && (i = (int)d) == i)) ? (v is int val ? val : (int)(double)v) : defaultValue;

    private static double ReadDouble(System.Collections.Generic.IDictionary<string, object> s, string key, double defaultValue)
    {
        if (!s.TryGetValue(key, out var v) || v is null) return defaultValue;
        if (v is double d) return d;
        if (v is int i) return i;
        if (v is float f) return f;
        if (v is long l) return l;
        if (v is string str && double.TryParse(str, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return defaultValue;
    }

    private static T ParseEnum<T>(System.Collections.Generic.IDictionary<string, object> s, string key, T defaultValue) where T : struct, Enum
    {
        if (s.TryGetValue(key, out var v) && v is string str && Enum.TryParse<T>(str, out var result))
            return result;
        return defaultValue;
    }

    private static GlassyStylePreset ParseGlassyPreset(
        System.Collections.Generic.IDictionary<string, object> s,
        string key,
        GlassyStylePreset defaultValue) =>
        ParseGlassyPresetValue(s.TryGetValue(key, out var v) ? v : null, defaultValue);

    internal static GlassyStylePreset ParseGlassyPresetValue(
        object? v,
        GlassyStylePreset defaultValue)
    {
        if (v is string str)
        {
            if (string.Equals(str, "PureCrystal", StringComparison.OrdinalIgnoreCase))
            {
                return GlassyStylePreset.Crystal;
            }
            if (Enum.TryParse<GlassyStylePreset>(str, ignoreCase: true, out var result))
            {
                return result;
            }
        }
        return defaultValue;
    }

    private static FullscreenControlsScheme ParseFullscreenControlsScheme(
        System.Collections.Generic.IDictionary<string, object> s,
        string key,
        FullscreenControlsScheme defaultValue) =>
        ParseFullscreenControlsSchemeValue(s.TryGetValue(key, out var v) ? v : null, defaultValue);

    internal static FullscreenControlsScheme ParseFullscreenControlsSchemeValue(
        object? v,
        FullscreenControlsScheme defaultValue)
    {
        if (v is string str)
        {
            if (string.Equals(str, "Win2D", StringComparison.OrdinalIgnoreCase))
            {
                return FullscreenControlsScheme.Glassy;
            }
            if (Enum.TryParse<FullscreenControlsScheme>(str, ignoreCase: true, out var result))
            {
                return result;
            }
        }
        else if (v is int intVal && Enum.IsDefined(typeof(FullscreenControlsScheme), intVal))
        {
            return (FullscreenControlsScheme)intVal;
        }
        return defaultValue;
    }

    private static List<string> DeserializeFolders(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (System.Text.Json.JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.DeserializeFolders] JSON error: {ex.Message}");
            return [];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.DeserializeFolders] Unexpected error: {ex.Message}");
            return [];
        }
    }

    private static List<ThemePreset> DeserializeCustomThemePresets(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<ThemePreset>>(json) ?? [];
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsService.DeserializeCustomThemePresets] Error: {ex.Message}");
            return [];
        }
    }
}
