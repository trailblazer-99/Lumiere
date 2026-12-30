using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels.Settings;

/// <summary>
/// Domain ViewModel managing themes, backdrop materials (Mica, Acrylic, Studio),
/// accent colors, presets, and specular / glass overlay styling.
/// </summary>
public partial class AppearanceSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IShellChromeService _shellChrome;
    private readonly EventHandler _settingsChangedHandler;
    private readonly Action _batterySaverStatusChangedHandler;
    private readonly Action _lumenDesktopStatusChangedHandler;
    private readonly DebounceScheduler _customAccentDebounceTimer;
    private readonly DebounceScheduler _lumenSaveDebounceTimer;
    private bool _hasPendingCustomAccentSave;
    private bool _hasPendingLumenSave;
    private bool _isSyncing;
    private volatile bool _isDisposed;

    public ObservableCollection<ThemePreset> ThemePresets { get; } = [];

    [ObservableProperty] public partial AppThemeOption SelectedTheme { get; set; }
    [ObservableProperty] public partial ThemePreset? SelectedThemePreset { get; set; }
    public bool IsSelectedPresetCustom => SelectedThemePreset != null && !SelectedThemePreset.IsBuiltIn;

    [ObservableProperty] public partial AppThemeBackdrop SelectedBackdrop { get; set; }
    public bool IsBackdropStudioSelected => SelectedBackdrop == AppThemeBackdrop.BackdropStudio;
    public bool IsLumenBackdropSelected => SelectedBackdrop == AppThemeBackdrop.Lumen;

    [ObservableProperty] public partial LumenBackgroundMode SelectedLumenBackgroundMode { get; set; }
    [ObservableProperty] public partial double LumenBackgroundSoftness { get; set; }
    [ObservableProperty] public partial string LumenDesktopFallbackMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial string LumenDesktopStatusDetail { get; set; } = "Desktop Acrylic (DWM)";

    public string LumenBackgroundSoftnessText => $"{(int)Math.Round(Math.Clamp(LumenBackgroundSoftness, 0.0, 100.0))}%";

    public bool IsDesktopWallpaperMode =>
        IsLumenBackdropSelected && SelectedLumenBackgroundMode == LumenBackgroundMode.Desktop;

    public bool CanRetryLiveDesktop =>
        IsLumenBackdropSelected &&
        SelectedLumenBackgroundMode == LumenBackgroundMode.LiveDesktop &&
        !string.IsNullOrEmpty(LumenDesktopFallbackMessage);

    [RelayCommand]
    private void RetryLiveDesktop()
    {
        Services.Display.LumenDesktopBackdropService.Instance.RetryLiveDesktop();
        SyncLumenDesktopStatusFromService();
    }

    [RelayCommand]
    private void RefreshWallpaper()
    {
        Services.Display.LumenDesktopBackdropService.Instance.NotifyWallpaperChanged();
        SyncLumenDesktopStatusFromService();
    }

    private void SyncLumenDesktopStatusFromService()
    {
        var svc = Services.Display.LumenDesktopBackdropService.Instance;
        LumenDesktopFallbackMessage = svc.StatusMessage ?? string.Empty;
        LumenDesktopStatusDetail = svc.StatusDetail;
        OnPropertyChanged(nameof(HasLumenDesktopFallbackMessage));
        OnPropertyChanged(nameof(CanRetryLiveDesktop));
    }

    public int SelectedLumenBackgroundModeIndex
    {
        get => (int)SelectedLumenBackgroundMode;
        set
        {
            if (value >= 0 && value <= 7 && (int)SelectedLumenBackgroundMode != value)
            {
                SelectedLumenBackgroundMode = (LumenBackgroundMode)value;
            }
        }
    }

    public string SelectedLumenBackgroundModeDescription => SelectedLumenBackgroundMode switch
    {
        LumenBackgroundMode.Desktop => "Refracts your desktop wallpaper cleanly across the entire window with zero capture overhead.",
        LumenBackgroundMode.LiveDesktop => "Refracts live desktop windows behind Lumière via DXGI Desktop Duplication.",
        LumenBackgroundMode.Mica => "Pairs floating Lumen lenses with a native Windows 11 Mica (Base) window shell.",
        LumenBackgroundMode.MicaAlt => "Pairs floating Lumen lenses with a deeper Mica Alt (BaseAlt) window shell.",
        LumenBackgroundMode.Fluent => "Pairs floating Lumen lenses with a Mica Alt shell and Fluent 2 Layer 1 workspace canvas.",
        LumenBackgroundMode.Solid => "Pairs floating Lumen lenses with a pure opaque matte Dark/Light window base.",
        LumenBackgroundMode.CinematicAdaptive => "Uses Mica Base when idle and auto-dims into a dark cinema room during video playback.",
        _ => "Uses Windows Desktop Acrylic so apps behind Lumière glow softly through the background."
    };

    public bool IsLiveDesktopWarningVisible =>
        IsLumenBackdropSelected && SelectedLumenBackgroundMode == LumenBackgroundMode.LiveDesktop;

    public bool IsLumenBackgroundSoftnessVisible =>
        IsLumenBackdropSelected && Services.Display.LumenDesktopBackdropService.IsDesktopCaptureMode(SelectedLumenBackgroundMode);

    public bool HasLumenDesktopFallbackMessage =>
        IsLumenBackdropSelected && !string.IsNullOrEmpty(LumenDesktopFallbackMessage);

    // ── Studio Modular Properties ──────────────────────────────────
    [ObservableProperty] public partial AppThemeBackdrop StudioWindowBase { get; set; }
    [ObservableProperty] public partial StudioNavRailStyle StudioNavRail { get; set; }
    [ObservableProperty] public partial StudioCanvasStyle StudioCanvas { get; set; }
    [ObservableProperty] public partial StudioTransportBarStyle StudioTransportBar { get; set; }

    public int SelectedStudioWindowBaseIndex
    {
        get => (int)StudioWindowBase <= 3 ? (int)StudioWindowBase : 0;
        set { if (value >= 0 && value <= 3 && (int)StudioWindowBase != value) StudioWindowBase = (AppThemeBackdrop)value; }
    }

    public int SelectedStudioNavRailIndex
    {
        get => (int)StudioNavRail;
        set { if (value >= 0 && (int)StudioNavRail != value) StudioNavRail = (StudioNavRailStyle)value; }
    }

    public int SelectedStudioCanvasIndex
    {
        get => (int)StudioCanvas;
        set { if (value >= 0 && (int)StudioCanvas != value) StudioCanvas = (StudioCanvasStyle)value; }
    }

    public int SelectedStudioTransportBarIndex
    {
        get => (int)StudioTransportBar;
        set { if (value >= 0 && (int)StudioTransportBar != value) StudioTransportBar = (StudioTransportBarStyle)value; }
    }

    [ObservableProperty] public partial AccentColorOption SelectedAccentColor { get; set; }
    [ObservableProperty] public partial Windows.UI.Color CurrentAccentColor { get; set; }
    [ObservableProperty] public partial bool IsCustomAccentExpanded { get; set; }
    [ObservableProperty] public partial bool AlwaysShowTransportBar { get; set; }
    [ObservableProperty] public partial FullscreenControlsScheme SelectedFullscreenControlsScheme { get; set; }
    [ObservableProperty] public partial bool LumenRefraction { get; set; }

    public int SelectedFullscreenControlsSchemeIndex
    {
        get => (int)SelectedFullscreenControlsScheme;
        set
        {
            if (value >= 0 && value <= 2 && (int)SelectedFullscreenControlsScheme != value)
            {
                SelectedFullscreenControlsScheme = (FullscreenControlsScheme)value;
            }
        }
    }
    [ObservableProperty] public partial LumenStylePreset SelectedLumenPreset { get; set; }
    [ObservableProperty] public partial CardOrientation SelectedCardOrientation { get; set; }

    public int SelectedLumenPresetIndex
    {
        get => (int)SelectedLumenPreset;
        set
        {
            if (value >= 0 && value <= 2 && (int)SelectedLumenPreset != value)
            {
                SelectedLumenPreset = (LumenStylePreset)value;
            }
        }
    }

    public string SelectedLumenPresetDescription => SelectedLumenPreset switch
    {
        LumenStylePreset.Balanced => "Crystal-clear refraction with smart adaptive legibility.",
        LumenStylePreset.Frosted => "Soft frosted diffusion and rich tint across glass surfaces.",
        _ => "Pure Win2D Lumen with live light bending, refraction, and specular sheen."
    };

    public int SelectedCardOrientationIndex
    {
        get => (int)SelectedCardOrientation;
        set
        {
            if (value >= 0 && (int)SelectedCardOrientation != value)
            {
                SelectedCardOrientation = (CardOrientation)value;
            }
        }
    }

    public bool IsLumenParametersVisible =>
        SelectedFullscreenControlsScheme == FullscreenControlsScheme.Lumen
        || LumenRefraction
        || SelectedBackdrop == AppThemeBackdrop.Lumen;

    [ObservableProperty] public partial bool IsBatterySaverActive { get; set; }

    public int SelectedThemeIndex
    {
        get => (int)SelectedTheme;
        set { if (value >= 0 && SelectedTheme != (AppThemeOption)value) SelectedTheme = (AppThemeOption)value; }
    }

    public int SelectedBackdropIndex
    {
        get => (int)SelectedBackdrop;
        set { if (value >= 0 && SelectedBackdrop != (AppThemeBackdrop)value) SelectedBackdrop = (AppThemeBackdrop)value; }
    }

    public int SelectedAccentColorIndex
    {
        get => (int)SelectedAccentColor;
        set { if (value >= 0 && SelectedAccentColor != (AccentColorOption)value) SelectedAccentColor = (AccentColorOption)value; }
    }

    public AppearanceSettingsViewModel(ISettingsService settingsService, IShellChromeService? shellChrome = null)
    {
        _settingsService = settingsService;
        _shellChrome = shellChrome
            ?? (App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService)
            ?? new Services.Shell.MainWindowShellAdapter();

        _customAccentDebounceTimer = new DebounceScheduler(
            TimeSpan.FromMilliseconds(200),
            () =>
            {
                _hasPendingCustomAccentSave = false;
                _settingsService.Save();
                ThemeHelper.ApplyAccentColor(AccentColorOption.Custom);
                AccessibilityHelper.Apply(_settingsService.Current);
                _shellChrome.RefreshTransportBarTheme();
            },
            App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue);

        _lumenSaveDebounceTimer = new DebounceScheduler(
            TimeSpan.FromMilliseconds(180),
            () =>
            {
                _hasPendingLumenSave = false;
                _settingsService.Save();
            },
            App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue);

        SyncFromSettings();
        _settingsChangedHandler = (_, _) => App.DispatchToMainUiThread(() =>
        {
            if (!_isDisposed) SyncFromSettings();
        });
        _settingsService.SettingsChanged += _settingsChangedHandler;

        _batterySaverStatusChangedHandler = () =>
        {
            App.MainDispatcher?.TryEnqueue(() =>
            {
                IsBatterySaverActive = ThemeHelper.IsBatterySaverActive;
                if (_shellChrome.IsWindowAttached)
                {
                    _shellChrome.ApplyFullscreenSpecularTheming(_shellChrome.IsFullscreenVideoActive, force: true);
                    _shellChrome.RefreshTransportBarTheme();
                    _shellChrome.ApplyFullscreenSchemeVisuals();
                }
            });
        };
        ThemeHelper.BatterySaverStatusChanged += _batterySaverStatusChangedHandler;

        _lumenDesktopStatusChangedHandler = () => App.DispatchToMainUiThread(() =>
        {
            if (_isDisposed) return;
            SyncLumenDesktopStatusFromService();
        });
        Services.Display.LumenDesktopBackdropService.Instance.StatusChanged += _lumenDesktopStatusChangedHandler;
    }

    public AppearanceSettingsViewModel()
        : this(AppServices.Settings)
    {
    }

    public void Dispose()
    {
        _isDisposed = true;
        _settingsService.SettingsChanged -= _settingsChangedHandler;
        ThemeHelper.BatterySaverStatusChanged -= _batterySaverStatusChangedHandler;
        Services.Display.LumenDesktopBackdropService.Instance.StatusChanged -= _lumenDesktopStatusChangedHandler;
        _customAccentDebounceTimer.Cancel();
        _lumenSaveDebounceTimer.Cancel();
        _customAccentDebounceTimer.Dispose();
        _lumenSaveDebounceTimer.Dispose();
        if (_hasPendingCustomAccentSave || _hasPendingLumenSave)
        {
            _hasPendingCustomAccentSave = false;
            _hasPendingLumenSave = false;
            _settingsService.Save();
        }
    }

    public void SyncFromSettings()
    {
        _isSyncing = true;
        var c = _settingsService.Current;

        SelectedTheme = c.Theme;
        SelectedBackdrop = c.BackdropType;
        StudioWindowBase = c.StudioWindowBase;
        StudioNavRail = c.StudioNavRail;
        StudioCanvas = c.StudioCanvas;
        StudioTransportBar = c.StudioTransportBar;
        SelectedAccentColor = c.AccentColor;

        if (c.AccentColor == AccentColorOption.Custom)
        {
            IsCustomAccentExpanded = true;
            if (!string.IsNullOrEmpty(c.CustomAccentColorHex))
            {
                try
                {
                    CurrentAccentColor = ColorHelper.FromHex(c.CustomAccentColorHex);
                }
                catch
                {
                    CurrentAccentColor = ThemeHelper.GetAccentColor(c.AccentColor);
                }
            }
            else
            {
                CurrentAccentColor = ThemeHelper.GetAccentColor(c.AccentColor);
            }
        }
        else
        {
            IsCustomAccentExpanded = false;
            CurrentAccentColor = ThemeHelper.GetAccentColor(c.AccentColor);
        }

        AlwaysShowTransportBar = c.AlwaysShowTransportBar;
        SelectedFullscreenControlsScheme = c.FullscreenControlsScheme;
        bool isLumenScheme = c.FullscreenControlsScheme == FullscreenControlsScheme.Lumen;
        LumenRefraction = isLumenScheme;
        c.LumenRefraction = isLumenScheme;
        SelectedLumenPreset = c.LumenPreset;
        SelectedLumenBackgroundMode = c.LumenBackgroundMode;
        LumenBackgroundSoftness = Math.Clamp(c.LumenBackgroundSoftness, 0.0, 100.0);
        SyncLumenDesktopStatusFromService();
        SelectedCardOrientation = c.CardOrientation;
        OnPropertyChanged(nameof(SelectedLumenPresetIndex));
        OnPropertyChanged(nameof(SelectedLumenPresetDescription));
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeIndex));
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeDescription));
        OnPropertyChanged(nameof(LumenBackgroundSoftnessText));
        OnPropertyChanged(nameof(IsLumenBackdropSelected));
        OnPropertyChanged(nameof(IsDesktopWallpaperMode));
        OnPropertyChanged(nameof(IsLiveDesktopWarningVisible));
        OnPropertyChanged(nameof(IsLumenBackgroundSoftnessVisible));
        OnPropertyChanged(nameof(HasLumenDesktopFallbackMessage));
        OnPropertyChanged(nameof(CanRetryLiveDesktop));
        OnPropertyChanged(nameof(SelectedCardOrientationIndex));
        IsBatterySaverActive = ThemeHelper.IsBatterySaverActive;

        ThemePresets.Clear();
        foreach (var preset in ThemePreset.GetBuiltInPresets())
        {
            ThemePresets.Add(preset);
        }
        if (c.CustomThemePresets != null)
        {
            foreach (var preset in c.CustomThemePresets)
            {
                ThemePresets.Add(preset);
            }
        }

        ThemePreset? activePreset = null;
        if (!string.IsNullOrEmpty(c.ActiveThemePresetId))
        {
            activePreset = ThemePresets.FirstOrDefault(p => p.Id == c.ActiveThemePresetId);
        }
        if (activePreset == null)
        {
            activePreset = ThemePresets.FirstOrDefault(p => MatchesPreset(p, c));
        }
        SelectedThemePreset = activePreset;

        _isSyncing = false;

        OnPropertyChanged(nameof(SelectedThemeIndex));
        OnPropertyChanged(nameof(SelectedBackdropIndex));
        OnPropertyChanged(nameof(SelectedAccentColorIndex));
        OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
        OnPropertyChanged(nameof(IsLumenParametersVisible));
        OnPropertyChanged(nameof(IsBackdropStudioSelected));
        OnPropertyChanged(nameof(SelectedStudioWindowBaseIndex));
        OnPropertyChanged(nameof(SelectedStudioNavRailIndex));
        OnPropertyChanged(nameof(SelectedStudioCanvasIndex));
        OnPropertyChanged(nameof(SelectedStudioTransportBarIndex));
        OnPropertyChanged(nameof(SelectedThemePreset));
        OnPropertyChanged(nameof(IsSelectedPresetCustom));
    }

    partial void OnSelectedThemeChanged(AppThemeOption value)
    {
        if (_isSyncing) return;
        _settingsService.Current.Theme = value;
        _settingsService.Save();
        if (App.MainWindowContent != null)
        {
            try
            {
                ThemeHelper.ApplyTheme(App.MainWindowContent, value);
                ThemeHelper.ApplyAccentColor(_settingsService.Current.AccentColor);
                AccessibilityHelper.Apply(_settingsService.Current);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        _shellChrome.UpdateTheme();
        OnPropertyChanged(nameof(SelectedThemeIndex));
        UpdateActivePresetMatch();
    }

    partial void OnSelectedThemePresetChanged(ThemePreset? value)
    {
        OnPropertyChanged(nameof(IsSelectedPresetCustom));
        if (_isSyncing) return;

        if (value == null)
        {
            _settingsService.Current.ActiveThemePresetId = null;
            _settingsService.Save();
            return;
        }

        bool wasLumen = _settingsService.Current.BackdropType == AppThemeBackdrop.Lumen;
        _isSyncing = true;
        try
        {
            _settingsService.Current.ActiveThemePresetId = value.Id;
            if (value.BackdropType == AppThemeBackdrop.BackdropStudio)
            {
                if (value.StudioWindowBase.HasValue)
                {
                    StudioWindowBase = value.StudioWindowBase.Value;
                    _settingsService.Current.StudioWindowBase = value.StudioWindowBase.Value;
                }
                if (value.StudioNavRail.HasValue)
                {
                    StudioNavRail = value.StudioNavRail.Value;
                    _settingsService.Current.StudioNavRail = value.StudioNavRail.Value;
                }
                if (value.StudioCanvas.HasValue)
                {
                    StudioCanvas = value.StudioCanvas.Value;
                    _settingsService.Current.StudioCanvas = value.StudioCanvas.Value;
                }
                if (value.StudioTransportBar.HasValue)
                {
                    StudioTransportBar = value.StudioTransportBar.Value;
                    _settingsService.Current.StudioTransportBar = value.StudioTransportBar.Value;
                }
            }
            ThemeHelper.ApplyThemePreset(value);

            SelectedTheme = value.Theme;
            SelectedBackdrop = value.BackdropType;
            SelectedAccentColor = value.AccentColor;
            _settingsService.Current.Theme = value.Theme;
            _settingsService.Current.BackdropType = value.BackdropType;
            _settingsService.Current.AccentColor = value.AccentColor;

            if (value.AccentColor == AccentColorOption.Custom && !string.IsNullOrEmpty(value.CustomAccentColorHex))
            {
                _settingsService.Current.CustomAccentColorHex = value.CustomAccentColorHex;
                try
                {
                    CurrentAccentColor = ColorHelper.FromHex(value.CustomAccentColorHex);
                }
                catch
                {
                    CurrentAccentColor = ThemeHelper.GetAccentColor(value.AccentColor);
                }
                IsCustomAccentExpanded = true;
            }
            else
            {
                CurrentAccentColor = ThemeHelper.GetAccentColor(value.AccentColor);
                IsCustomAccentExpanded = (value.AccentColor == AccentColorOption.Custom);
            }

            _settingsService.Save();

            OnPropertyChanged(nameof(SelectedThemeIndex));
            OnPropertyChanged(nameof(SelectedBackdropIndex));
            OnPropertyChanged(nameof(SelectedAccentColorIndex));
            OnPropertyChanged(nameof(IsBackdropStudioSelected));
            OnPropertyChanged(nameof(IsLumenBackdropSelected));
            OnPropertyChanged(nameof(IsLiveDesktopWarningVisible));
            OnPropertyChanged(nameof(IsLumenBackgroundSoftnessVisible));
            OnPropertyChanged(nameof(HasLumenDesktopFallbackMessage));
            OnPropertyChanged(nameof(IsLumenParametersVisible));
            OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
            OnPropertyChanged(nameof(SelectedStudioWindowBaseIndex));
            OnPropertyChanged(nameof(SelectedStudioNavRailIndex));
            OnPropertyChanged(nameof(SelectedStudioCanvasIndex));
            OnPropertyChanged(nameof(SelectedStudioTransportBarIndex));
        }
        finally
        {
            _isSyncing = false;
        }

        if (wasLumen || value.BackdropType == AppThemeBackdrop.Lumen)
        {
            _ = _shellChrome.ApplyLumenRefractionPreferenceAsync(Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo);
        }
    }

    private static bool MatchesPreset(ThemePreset p, AppSettings c) =>
        p.Theme == c.Theme &&
        p.BackdropType == c.BackdropType &&
        p.AccentColor == c.AccentColor &&
        (p.AccentColor != AccentColorOption.Custom || string.Equals(p.CustomAccentColorHex, c.CustomAccentColorHex, StringComparison.OrdinalIgnoreCase)) &&
        (c.BackdropType != AppThemeBackdrop.BackdropStudio ||
         ((!p.StudioWindowBase.HasValue || p.StudioWindowBase.Value == c.StudioWindowBase) &&
          (!p.StudioNavRail.HasValue || p.StudioNavRail.Value == c.StudioNavRail) &&
          (!p.StudioCanvas.HasValue || p.StudioCanvas.Value == c.StudioCanvas) &&
          (!p.StudioTransportBar.HasValue || p.StudioTransportBar.Value == c.StudioTransportBar)));

    public void UpdateActivePresetMatch()
    {
        if (_isSyncing) return;
        var c = _settingsService.Current;
        var match = ThemePresets.FirstOrDefault(p => MatchesPreset(p, c));

        c.ActiveThemePresetId = match?.Id;
        if (SelectedThemePreset != match)
        {
            _isSyncing = true;
            SelectedThemePreset = match;
            _isSyncing = false;
            OnPropertyChanged(nameof(IsSelectedPresetCustom));
        }
    }

    [RelayCommand]
    public void SavePreset(string? presetName)
    {
        if (!string.IsNullOrWhiteSpace(presetName))
        {
            SaveCurrentAsPreset(presetName);
        }
    }

    public ThemePreset? SaveCurrentAsPreset(string presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName))
            return null;

        string cleanName = presetName.Trim();
        if (ThemePresets.Any(p => p.IsBuiltIn && string.Equals(p.Name, cleanName, StringComparison.OrdinalIgnoreCase)))
        {
            cleanName = $"{cleanName} (Custom)";
        }

        var current = _settingsService.Current;
        bool isStudio = current.BackdropType == AppThemeBackdrop.BackdropStudio;
        current.CustomThemePresets ??= [];

        var existingCustom = ThemePresets.FirstOrDefault(p => !p.IsBuiltIn && string.Equals(p.Name, cleanName, StringComparison.OrdinalIgnoreCase));
        if (existingCustom != null)
        {
            int idx = ThemePresets.IndexOf(existingCustom);
            var updated = new ThemePreset
            {
                Id = existingCustom.Id,
                Name = cleanName,
                Theme = current.Theme,
                BackdropType = current.BackdropType,
                AccentColor = current.AccentColor,
                CustomAccentColorHex = current.CustomAccentColorHex,
                IsBuiltIn = false,
                StudioWindowBase = isStudio ? current.StudioWindowBase : null,
                StudioNavRail = isStudio ? current.StudioNavRail : null,
                StudioCanvas = isStudio ? current.StudioCanvas : null,
                StudioTransportBar = isStudio ? current.StudioTransportBar : null
            };
            int listIdx = current.CustomThemePresets.FindIndex(p => p.Id == existingCustom.Id);
            if (listIdx >= 0) current.CustomThemePresets[listIdx] = updated;
            else current.CustomThemePresets.Add(updated);

            if (idx >= 0) ThemePresets[idx] = updated;
            current.ActiveThemePresetId = updated.Id;
            _isSyncing = true;
            SelectedThemePreset = updated;
            _isSyncing = false;
            _settingsService.Save();
            OnPropertyChanged(nameof(IsSelectedPresetCustom));
            return updated;
        }

        var newPreset = new ThemePreset
        {
            Id = Guid.NewGuid().ToString(),
            Name = cleanName,
            Theme = current.Theme,
            BackdropType = current.BackdropType,
            AccentColor = current.AccentColor,
            CustomAccentColorHex = current.CustomAccentColorHex,
            IsBuiltIn = false,
            StudioWindowBase = isStudio ? current.StudioWindowBase : null,
            StudioNavRail = isStudio ? current.StudioNavRail : null,
            StudioCanvas = isStudio ? current.StudioCanvas : null,
            StudioTransportBar = isStudio ? current.StudioTransportBar : null
        };

        current.CustomThemePresets.Add(newPreset);
        current.ActiveThemePresetId = newPreset.Id;

        ThemePresets.Add(newPreset);
        SelectedThemePreset = newPreset;
        _settingsService.Save();
        OnPropertyChanged(nameof(IsSelectedPresetCustom));

        return newPreset;
    }

    [RelayCommand]
    public void DeletePreset(ThemePreset? preset)
    {
        var target = preset ?? SelectedThemePreset;
        if (target != null)
        {
            DeleteCustomPreset(target);
        }
    }

    public void DeleteCustomPreset(ThemePreset preset)
    {
        if (preset == null || preset.IsBuiltIn)
            return;

        var current = _settingsService.Current;
        bool wasActive = SelectedThemePreset?.Id == preset.Id ||
                         string.Equals(current.ActiveThemePresetId, preset.Id, StringComparison.Ordinal);

        current.CustomThemePresets?.RemoveAll(p => p.Id == preset.Id);
        ThemePresets.Remove(preset);

        if (wasActive)
        {
            var defaultPreset = ThemePresets.FirstOrDefault(p => p.IsBuiltIn)
                             ?? ThemePreset.GetBuiltInPresets().FirstOrDefault();
            SelectedThemePreset = defaultPreset;
        }

        _settingsService.Save();
        OnPropertyChanged(nameof(IsSelectedPresetCustom));
    }

    partial void OnSelectedBackdropChanged(AppThemeBackdrop value)
    {
        if (_isSyncing) return;
        bool wasLumen = _settingsService.Current.BackdropType == AppThemeBackdrop.Lumen;
        _settingsService.Current.BackdropType = value;
        _settingsService.Save();
        _shellChrome.ApplyBackdrop(value);
        if (wasLumen || value == AppThemeBackdrop.Lumen)
        {
            _ = _shellChrome.ApplyLumenRefractionPreferenceAsync(Services.Display.LumenVideoFrameService.IsVideoFrameServerNeededForVideo);
        }
        OnPropertyChanged(nameof(SelectedBackdropIndex));
        OnPropertyChanged(nameof(IsBackdropStudioSelected));
        OnPropertyChanged(nameof(IsLumenBackdropSelected));
        OnPropertyChanged(nameof(IsLiveDesktopWarningVisible));
        OnPropertyChanged(nameof(IsLumenBackgroundSoftnessVisible));
        OnPropertyChanged(nameof(HasLumenDesktopFallbackMessage));
        OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
        OnPropertyChanged(nameof(IsLumenParametersVisible));
        _shellChrome.RefreshTransportBarTheme();
        UpdateActivePresetMatch();
    }

    partial void OnSelectedLumenBackgroundModeChanged(LumenBackgroundMode value)
    {
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeIndex));
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeDescription));
        OnPropertyChanged(nameof(IsDesktopWallpaperMode));
        OnPropertyChanged(nameof(IsLiveDesktopWarningVisible));
        OnPropertyChanged(nameof(IsLumenBackgroundSoftnessVisible));
        if (_isSyncing) return;
        _settingsService.Current.LumenBackgroundMode = value;
        if (_settingsService is SettingsService concreteSettings)
        {
            concreteSettings.SaveImmediate();
        }
        else
        {
            _settingsService.Save();
        }
        _shellChrome.RefreshLumenBackgroundMode();
        SyncLumenDesktopStatusFromService();
    }

    partial void OnLumenBackgroundSoftnessChanged(double value)
    {
        OnPropertyChanged(nameof(LumenBackgroundSoftnessText));
        if (_isSyncing) return;
        double clamped = Math.Clamp(value, 0.0, 100.0);
        _settingsService.Current.LumenBackgroundSoftness = clamped;
        _hasPendingLumenSave = true;
        _lumenSaveDebounceTimer.Schedule();
        _shellChrome.InvalidateLumenBackgroundSoftness();
    }

    partial void OnStudioWindowBaseChanged(AppThemeBackdrop value)
    {
        OnPropertyChanged(nameof(SelectedStudioWindowBaseIndex));
        if (!_isSyncing)
        {
            _settingsService.Current.StudioWindowBase = value;
            _settingsService.Save();
            if (SelectedBackdrop == AppThemeBackdrop.BackdropStudio)
            {
                _shellChrome.ApplyBackdrop(AppThemeBackdrop.BackdropStudio);
                _shellChrome.RefreshMicaThemeAccentSurfaces();
            }
            UpdateActivePresetMatch();
        }
    }

    partial void OnStudioNavRailChanged(StudioNavRailStyle value)
    {
        OnPropertyChanged(nameof(SelectedStudioNavRailIndex));
        if (!_isSyncing)
        {
            _settingsService.Current.StudioNavRail = value;
            _settingsService.Save();
            if (SelectedBackdrop == AppThemeBackdrop.BackdropStudio)
            {
                _shellChrome.RefreshMicaThemeAccentSurfaces();
                _shellChrome.UpdateTransportBarHeightSpacing();
            }
            UpdateActivePresetMatch();
        }
    }

    partial void OnStudioCanvasChanged(StudioCanvasStyle value)
    {
        OnPropertyChanged(nameof(SelectedStudioCanvasIndex));
        if (!_isSyncing)
        {
            _settingsService.Current.StudioCanvas = value;
            _settingsService.Save();
            if (SelectedBackdrop == AppThemeBackdrop.BackdropStudio)
            {
                _shellChrome.ApplyBackdrop(AppThemeBackdrop.BackdropStudio);
            }
            UpdateActivePresetMatch();
        }
    }

    partial void OnStudioTransportBarChanged(StudioTransportBarStyle value)
    {
        OnPropertyChanged(nameof(SelectedStudioTransportBarIndex));
        if (!_isSyncing)
        {
            _settingsService.Current.StudioTransportBar = value;
            _settingsService.Save();
            if (SelectedBackdrop == AppThemeBackdrop.BackdropStudio)
            {
                _shellChrome.UpdateTransportBarHeightSpacing();
                _shellChrome.RefreshTransportBarTheme();
            }
            UpdateActivePresetMatch();
        }
    }

    partial void OnSelectedAccentColorChanged(AccentColorOption value)
    {
        if (_isSyncing) return;
        _settingsService.Current.AccentColor = value;
        if (value == AccentColorOption.Custom)
        {
            IsCustomAccentExpanded = true;
            if (!string.IsNullOrEmpty(_settingsService.Current.CustomAccentColorHex))
            {
                var color = ColorHelper.FromHex(_settingsService.Current.CustomAccentColorHex);
                _isSyncing = true;
                CurrentAccentColor = color;
                _isSyncing = false;
                ThemeHelper.ApplyAccentColor(color);
            }
            else
            {
                _settingsService.Current.CustomAccentColorHex = ColorHelper.ToHex(CurrentAccentColor);
                ThemeHelper.ApplyAccentColor(CurrentAccentColor);
            }
        }
        else
        {
            IsCustomAccentExpanded = false;
            var color = ThemeHelper.GetAccentColor(value);
            _isSyncing = true;
            CurrentAccentColor = color;
            _isSyncing = false;
            ThemeHelper.ApplyAccentColor(value);
        }
        _settingsService.Save();
        AccessibilityHelper.Apply(_settingsService.Current);
        _shellChrome.RefreshTransportBarTheme();
        OnPropertyChanged(nameof(SelectedAccentColorIndex));
        UpdateActivePresetMatch();
    }

    partial void OnCurrentAccentColorChanged(Windows.UI.Color value)
    {
        if (_isSyncing) return;
        var hex = ColorHelper.ToHex(value);
        _settingsService.Current.CustomAccentColorHex = hex;
        _settingsService.Current.AccentColor = AccentColorOption.Custom;
        _isSyncing = true;
        SelectedAccentColor = AccentColorOption.Custom;
        IsCustomAccentExpanded = true;
        _isSyncing = false;

        ThemeHelper.ApplyAccentColor(value);

        _hasPendingCustomAccentSave = true;
        _customAccentDebounceTimer.Schedule();

        OnPropertyChanged(nameof(SelectedAccentColorIndex));
        _shellChrome.RefreshTransportBarTheme();
        UpdateActivePresetMatch();
    }

    partial void OnAlwaysShowTransportBarChanged(bool value)
    {
        if (!_isSyncing)
        {
            _settingsService.Current.AlwaysShowTransportBar = value;
            _settingsService.Save();
            _shellChrome.UpdateTransportBarVisibility();
        }
    }

    partial void OnSelectedFullscreenControlsSchemeChanged(FullscreenControlsScheme value)
    {
        OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
        if (_isSyncing)
        {
            OnPropertyChanged(nameof(IsLumenParametersVisible));
            return;
        }

        _isSyncing = true;
        bool isLumen = value == FullscreenControlsScheme.Lumen;
        _settingsService.Current.FullscreenControlsScheme = value;
        _settingsService.Current.LumenRefraction = isLumen;
        LumenRefraction = isLumen;
        _isSyncing = false;

        OnPropertyChanged(nameof(IsLumenParametersVisible));
        _settingsService.Save();
        ApplyFullscreenSchemeChanges();
    }

    partial void OnLumenRefractionChanged(bool value)
    {
        OnPropertyChanged(nameof(IsLumenParametersVisible));
        if (!_isSyncing)
        {
            _isSyncing = true;
            _settingsService.Current.LumenRefraction = value;
            var nextScheme = value
                ? FullscreenControlsScheme.Lumen
                : (_settingsService.Current.FullscreenControlsScheme == FullscreenControlsScheme.Lumen
                    ? FullscreenControlsScheme.Acrylic
                    : _settingsService.Current.FullscreenControlsScheme);
            _settingsService.Current.FullscreenControlsScheme = nextScheme;
            SelectedFullscreenControlsScheme = nextScheme;
            _isSyncing = false;

            OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
            _settingsService.Save();
            ApplyFullscreenSchemeChanges();
        }
    }

    private void ApplyFullscreenSchemeChanges()
    {
        _shellChrome.ApplyFullscreenSchemeVisuals();
    }

    private void ScheduleLumenSave()
    {
        _hasPendingLumenSave = true;
        _lumenSaveDebounceTimer.Schedule();
    }

    partial void OnSelectedLumenPresetChanged(LumenStylePreset value)
    {
        OnPropertyChanged(nameof(SelectedLumenPresetIndex));
        OnPropertyChanged(nameof(SelectedLumenPresetDescription));
        if (!_isSyncing)
        {
            _settingsService.Current.LumenPreset = value;
            ScheduleLumenSave();
            Services.Display.LumenVideoFrameService.Instance.NotifyParametersChanged(
                Services.Display.LumenParameterChangeKind.All);
            if (SelectedBackdrop == AppThemeBackdrop.Lumen)
            {
                _shellChrome.ApplyLumenPresetVisuals();
            }
        }
    }

    public void SyncLumenFromSettings()
    {
        _isSyncing = true;
        try
        {
            var c = _settingsService.Current;
            SelectedFullscreenControlsScheme = c.FullscreenControlsScheme;
            bool isLumen = c.FullscreenControlsScheme == FullscreenControlsScheme.Lumen || c.LumenRefraction;
            LumenRefraction = isLumen;
            SelectedLumenPreset = c.LumenPreset;
            SelectedLumenBackgroundMode = c.LumenBackgroundMode;
            LumenBackgroundSoftness = Math.Clamp(c.LumenBackgroundSoftness, 0.0, 100.0);
            SyncLumenDesktopStatusFromService();
        }
        finally
        {
            _isSyncing = false;
        }
        OnPropertyChanged(nameof(SelectedFullscreenControlsSchemeIndex));
        OnPropertyChanged(nameof(SelectedLumenPresetIndex));
        OnPropertyChanged(nameof(SelectedLumenPresetDescription));
        OnPropertyChanged(nameof(IsLumenParametersVisible));
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeIndex));
        OnPropertyChanged(nameof(SelectedLumenBackgroundModeDescription));
        OnPropertyChanged(nameof(LumenBackgroundSoftnessText));
        OnPropertyChanged(nameof(IsLumenBackdropSelected));
        OnPropertyChanged(nameof(IsDesktopWallpaperMode));
        OnPropertyChanged(nameof(IsLiveDesktopWarningVisible));
        OnPropertyChanged(nameof(IsLumenBackgroundSoftnessVisible));
        OnPropertyChanged(nameof(HasLumenDesktopFallbackMessage));
        OnPropertyChanged(nameof(CanRetryLiveDesktop));
    }

    partial void OnSelectedCardOrientationChanged(CardOrientation value)
    {
        OnPropertyChanged(nameof(SelectedCardOrientationIndex));
        if (!_isSyncing)
        {
            _settingsService.Current.CardOrientation = value;
            _settingsService.Save();
            _shellChrome.RefreshMiniArtworkAndDimensions();
        }
    }
}
