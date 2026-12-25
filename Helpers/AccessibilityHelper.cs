using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.UI;

namespace LumiereMediaPlayer.Helpers;

public enum SoundCueKind
{
    Info,
    Playback,
    Muted,
    Error,
    SleepTimer
}

public static class AccessibilityHelper
{
    private static readonly string[] HighContrastKeys =
    [
        "ApplicationPageBackgroundThemeBrush",
        "CardBackgroundFillColorDefaultBrush",
        "CardBackgroundFillColorSecondaryBrush",
        "LayerFillColorDefaultBrush",
        "LayerFillColorAltBrush",
        "TextFillColorPrimaryBrush",
        "TextFillColorSecondaryBrush",
        "TextFillColorTertiaryBrush",
        "TextOnAccentFillColorPrimaryBrush",
        "TextOnAccentFillColorSecondaryBrush",
        "TextOnAccentFillColorSelectedTextBrush",
        "AccentButtonForeground",
        "AccentButtonForegroundPointerOver",
        "AccentButtonForegroundPressed",
        "AccentButtonBackground",
        "AccentButtonBackgroundPointerOver",
        "AccentButtonBackgroundPressed",
        "CardStrokeColorDefaultBrush",
        "ControlStrokeColorDefaultBrush",
        "ControlStrongStrokeColorDefaultBrush",
        "DividerStrokeColorDefaultBrush",
        "SurfaceStrokeColorDefaultBrush",
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentTextFillColorPrimaryBrush",
        "ToggleSwitchFillOn",
        "SliderTrackValueFill",
        "SliderThumbBackground",
        "SliderThumbBackgroundPointerOver",
        "SliderThumbBackgroundPressed"
    ];

    private static readonly ConditionalWeakTable<FrameworkElement, ElementSnapshot> Snapshots = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> VirtualizedContainerMarkers = new();
    private static readonly ConditionalWeakTable<FrameworkElement, string> InjectedAutomationNames = new();
    private static readonly PointerOrFocusHookState AutoReadState = new();
    private static readonly EventHandler<FocusManagerGotFocusEventArgs> AutoReadGotFocusHandler = OnFocusManagerGotFocus;
    private static bool _wasHighContrast;
    private static bool _wasColorBlind;
    private static ColorBlindMode _lastAppliedColorBlindMode = ColorBlindMode.Off;
    private static bool _hasAppliedTreeModifications;
    private static TransitionCollection? _savedContentFrameTransitions;
    private static bool _hasSavedContentFrameTransitions;

    private sealed class PointerOrFocusHookState
    {
        public bool IsHooked;
        public CancellationTokenSource? PendingCts;
        public WeakReference<UIElement>? LastElement;
        public string? LastAnnouncement;
        public long LastAnnouncementTickMs;
        public readonly object SynthLock = new();
        public SpeechSynthesizer? Synthesizer;
        public MediaPlayer? Player;
        public MediaSource? ActiveSource;
        public SpeechSynthesisStream? ActiveStream;
    }

    [DllImport("user32.dll", SetLastError = false)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    private const uint SPI_GETSCREENREADER = 0x0046;

    private static readonly string[] ColorBlindStatusKeys =
    [
        "SystemFillColorSuccessBrush",
        "SystemFillColorSuccessBackgroundBrush",
        "SystemFillColorCriticalBrush",
        "SystemFillColorCriticalBackgroundBrush",
        "SystemFillColorCautionBrush",
        "SystemFillColorCautionBackgroundBrush",
        "SystemFillColorAttentionBrush"
    ];

    private static readonly string[] ColorBlindAccentKeys =
    [
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentTextFillColorPrimaryBrush",
        "ToggleSwitchFillOn",
        "SliderTrackValueFill",
        "SliderThumbBackground"
    ];

    /// <summary>
    /// Resolves the accent fill color used in High Contrast mode based on light/dark theme polarity.
    /// </summary>
    public static Color ResolveHighContrastAccentColor(bool isDark)
        => isDark ? ColorHelper.FromHex("#FFFF00") : ColorHelper.FromHex("#005A9E");

    /// <summary>
    /// Resolves a readable foreground color to pair with High Contrast accent fills.
    /// </summary>
    public static Color ResolveHighContrastOnAccentColor(bool isDark)
        => isDark ? ColorHelper.FromHex("#000000") : ColorHelper.FromHex("#FFFFFF");

    /// <summary>
    /// Resolves contrast-safe outer and inner keyboard focus ring colors across High Contrast, Light, and Dark themes.
    /// </summary>
    public static (Color Primary, Color Secondary) ResolveFocusVisualColors(bool highContrastMode, bool isDark)
    {
        if (highContrastMode)
        {
            return isDark
                ? (ColorHelper.FromHex("#FFFF00"), ColorHelper.FromHex("#000000"))
                : (ColorHelper.FromHex("#005A9E"), ColorHelper.FromHex("#FFFFFF"));
        }

        return isDark
            ? (ColorHelper.FromHex("#FF8C00"), ColorHelper.FromHex("#FFFFFF"))
            : (ColorHelper.FromHex("#D45500"), ColorHelper.FromHex("#000000"));
    }

    /// <summary>
    /// Caps FontIcon text scaling to 1.25x so fixed-size toolbar and Settings glyphs stay inside their slots.
    /// </summary>
    public static double ResolveFontIconScale(double textScale)
        => double.IsNaN(textScale) || double.IsInfinity(textScale)
            ? 1.0
            : Math.Clamp(textScale, 1.0, 1.25);

    /// <summary>
    /// Determines whether ColorBlindMode may override UI accent brushes (High Contrast keeps precedence when enabled).
    /// </summary>
    public static bool ShouldOverrideAccentWithColorBlind(bool highContrastMode)
        => !highContrastMode;

    /// <summary>
    /// Determines whether applying accessibility requires walking the visual tree rather than root resources alone.
    /// Standard 2px focus highlights use root resources and styles without walking every element on startup.
    /// </summary>
    public static bool ShouldWalkTreeForAccessibility(AppSettings settings, bool effectiveReduceMotion)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Math.Abs(settings.TextScale - 1.0) > 0.01 ||
               settings.LargerClickTargets ||
               settings.ScreenReaderOptimization ||
               effectiveReduceMotion ||
               (settings.KeyboardNavigationHighlight && Math.Clamp(settings.FocusIndicatorThickness, 1, 5) != 2);
    }

    /// <summary>
    /// Returns a 5x4 color compensation matrix (column-normalized so neutral gray preserves luminance)
    /// for Win2D ColorMatrixEffect video Daltonization, or identity when ColorBlindMode.Off.
    /// </summary>
    public static float[] GetColorBlindCompensationMatrixValues(ColorBlindMode mode) => mode switch
    {
        ColorBlindMode.Protanopia =>
        [
            1.00f, 0.25f, 0.45f, 0.0f,
            0.00f, 0.75f, -0.35f, 0.0f,
            0.00f, 0.00f, 0.90f, 0.0f,
            0.00f, 0.00f, 0.00f, 1.0f,
            0.00f, 0.00f, 0.00f, 0.0f
        ],
        ColorBlindMode.Deuteranopia =>
        [
            0.80f, 0.00f, -0.35f, 0.0f,
            0.20f, 1.00f, 0.50f, 0.0f,
            0.00f, 0.00f, 0.85f, 0.0f,
            0.00f, 0.00f, 0.00f, 1.0f,
            0.00f, 0.00f, 0.00f, 0.0f
        ],
        ColorBlindMode.Tritanopia =>
        [
            0.95f, -0.20f, 0.00f, 0.0f,
            -0.25f, 0.85f, 0.00f, 0.0f,
            0.30f, 0.35f, 1.00f, 0.0f,
            0.00f, 0.00f, 0.00f, 1.0f,
            0.00f, 0.00f, 0.00f, 0.0f
        ],
        _ =>
        [
            1.00f, 0.00f, 0.00f, 0.0f,
            0.00f, 1.00f, 0.00f, 0.0f,
            0.00f, 0.00f, 1.00f, 0.0f,
            0.00f, 0.00f, 0.00f, 1.0f,
            0.00f, 0.00f, 0.00f, 0.0f
        ]
    };

    public static void Apply(AppSettings settings)
    {
        if (!App.IsOnMainUiThread)
        {
            App.DispatchToMainUiThread(() => Apply(settings));
            return;
        }

        try
        {
            if (Application.Current is null)
            {
                return;
            }
        }
        catch
        {
            // Headless / unit test runner where WinRT Application statics are uninitialized
            return;
        }

        try
        {
            ApplyResourceSettings(settings);

            bool effectiveReduceMotion = settings.ReduceMotion || !ThemeHelper.IsAnimationEnabled;
            bool isModifiedState = ShouldWalkTreeForAccessibility(settings, effectiveReduceMotion);

            bool needsTreeWalk = isModifiedState || _hasAppliedTreeModifications;

            if (needsTreeWalk && App.MainWindowContent is FrameworkElement root)
            {
                ApplyToElementTree(root, settings);
                _hasAppliedTreeModifications = isModifiedState;
            }

            if (App.MainWindowContent is not null)
            {
                EnsureRootAutoReadHook(settings.AutoReadControls);
                ApplyToOpenPopups(settings, needsTreeWalk);
            }

            if (App.MainWindowInstance is MainWindow mainWindow && mainWindow.ContentFrame != null)
            {
                if (effectiveReduceMotion)
                {
                    if (!_hasSavedContentFrameTransitions)
                    {
                        _savedContentFrameTransitions = mainWindow.ContentFrame.ContentTransitions;
                        _hasSavedContentFrameTransitions = true;
                    }
                    mainWindow.ContentFrame.ContentTransitions = null;
                }
                else if (_hasSavedContentFrameTransitions)
                {
                    mainWindow.ContentFrame.ContentTransitions = _savedContentFrameTransitions;
                    _savedContentFrameTransitions = null;
                    _hasSavedContentFrameTransitions = false;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AccessibilityHelper] Apply error: {ex.Message}");
        }
    }

    public static void ApplyToPopupContent(FrameworkElement? root, AppSettings settings)
    {
        if (root == null || !App.IsOnMainUiThread)
        {
            return;
        }

        try
        {
            ApplyFocusResourcesToDictionary(root.Resources, settings);
            bool effectiveReduceMotion = settings.ReduceMotion || !ThemeHelper.IsAnimationEnabled;
            if (ShouldWalkTreeForAccessibility(settings, effectiveReduceMotion) || _hasAppliedTreeModifications)
            {
                ApplyToElementTree(root, settings);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyToOpenPopups(AppSettings settings, bool walkTree)
    {
        try
        {
            var xamlRoot = App.MainWindowContent?.XamlRoot;
            if (xamlRoot == null)
            {
                return;
            }

            foreach (var popup in FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xamlRoot))
            {
                ApplyFocusResourcesToDictionary(popup.Resources, settings);
                if (popup.Child is FrameworkElement fe)
                {
                    ApplyFocusResourcesToDictionary(fe.Resources, settings);
                    if (walkTree)
                    {
                        ApplyToElementTree(fe, settings);
                    }
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    public static void ApplyToPage(object? page, AppSettings settings)
    {
        if (page == null) return;
        if (!App.IsOnMainUiThread)
        {
            App.DispatchToMainUiThread(() => ApplyToPage(page, settings));
            return;
        }

        if (page is not FrameworkElement fe) return;
        try
        {
            bool effectiveReduceMotion = settings.ReduceMotion || !ThemeHelper.IsAnimationEnabled;
            bool isModifiedState = ShouldWalkTreeForAccessibility(settings, effectiveReduceMotion);

            if (isModifiedState || _hasAppliedTreeModifications)
            {
                ApplyToElementTree(fe, settings);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AccessibilityHelper] ApplyToPage error: {ex.Message}");
        }
    }

    public static int ResolveCaptionTrackIndex(bool captionsAlwaysOn, int trackCount, bool hasManualOverride, int manualTrackIndex)
    {
        if (trackCount <= 0)
        {
            return -1;
        }
        if (hasManualOverride)
        {
            return (manualTrackIndex >= 0 && manualTrackIndex < trackCount) ? manualTrackIndex : -1;
        }
        return captionsAlwaysOn ? 0 : -1;
    }

    public static void ApplyCaptionsPreference(MediaPlayer? player)
    {
        try
        {
            if (player?.Source is not MediaPlaybackItem item)
            {
                return;
            }

            var playback = AppServices.PlaybackViewModel?.Session;
            int manualIndex = playback?.GetActiveSubtitleTrackIndex() ?? -1;
            bool hasManualOverride = (playback as Services.PlaybackSession)?.HasManualSubtitleOverride ?? false;
            int targetIndex = ResolveCaptionTrackIndex(
                AppServices.Settings.Current.CaptionsAlwaysOn,
                item.TimedMetadataTracks.Count,
                hasManualOverride,
                manualIndex);

            if (playback is Services.PlaybackSession concretePlayback)
            {
                concretePlayback.ApplyAutoSubtitleTrack(targetIndex);
            }
            else if (playback != null && targetIndex >= 0)
            {
                playback.SetSubtitleTrack(targetIndex);
            }
            else
            {
                for (uint i = 0; i < item.TimedMetadataTracks.Count; i++)
                {
                    var mode = (targetIndex >= 0 && i == (uint)targetIndex)
                        ? TimedMetadataTrackPresentationMode.PlatformPresented
                        : TimedMetadataTrackPresentationMode.Disabled;
                    item.TimedMetadataTracks.SetPresentationMode(i, mode);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to apply caption preference: {ex.Message}");
        }
    }

    public static void NotifySoundCue(string? label = null, SoundCueKind kind = SoundCueKind.Info)
    {
        if (App.Services == null || !AppServices.Settings.Current.VisualNotificationsForSound)
        {
            return;
        }

        App.MainDispatcher?.TryEnqueue(() =>
        {
            try
            {
                App.MainWindowInstance?.TriggerAccessibleVisualSoundCue(label, kind);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        });
    }

    public static void ApplyFocusResourcesOnly(AppSettings settings)
    {
        if (!App.IsOnMainUiThread)
        {
            App.DispatchToMainUiThread(() => ApplyFocusResourcesOnly(settings));
            return;
        }

        try
        {
            if (App.MainWindowContent is FrameworkElement root)
            {
                ApplyFocusResourcesToDictionary(root.Resources, settings);
            }
            var xamlRoot = App.MainWindowContent?.XamlRoot;
            if (xamlRoot != null)
            {
                foreach (var popup in FlyoutHelper.SafeGetOpenPopupsForXamlRoot(xamlRoot))
                {
                    ApplyFocusResourcesToDictionary(popup.Resources, settings);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyFocusResourcesToDictionary(ResourceDictionary? dictionary, AppSettings settings)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary))
        {
            return;
        }

        if (settings.KeyboardNavigationHighlight)
        {
            var focusThickness = Math.Clamp(settings.FocusIndicatorThickness, 1, 5);
            bool isDark = ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
            var (primary, secondary) = ResolveFocusVisualColors(settings.HighContrastMode, isDark);

            try
            {
                dictionary["UseSystemFocusVisuals"] = true;
                dictionary["FocusVisualPrimaryThickness"] = new Thickness(focusThickness);
                dictionary["FocusVisualSecondaryThickness"] = new Thickness(Math.Max(0, focusThickness - 1));
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            UpdateBrushResource(dictionary, "SystemControlFocusVisualPrimaryBrush", primary, addIfMissing: true);
            UpdateBrushResource(dictionary, "SystemControlFocusVisualSecondaryBrush", secondary, addIfMissing: true);
        }
        else
        {
            try
            {
                dictionary.Remove("UseSystemFocusVisuals");
                dictionary.Remove("FocusVisualPrimaryThickness");
                dictionary.Remove("FocusVisualSecondaryThickness");
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            RemoveBrushResource(dictionary, "SystemControlFocusVisualPrimaryBrush");
            RemoveBrushResource(dictionary, "SystemControlFocusVisualSecondaryBrush");
        }
    }

    private static void ApplyResourceSettings(AppSettings settings)
    {
        if (App.MainWindowContent != null)
        {
            ApplyFocusResourcesToDictionary(App.MainWindowContent.Resources, settings);
        }

        bool highContrastChanged = settings.HighContrastMode != _wasHighContrast;
        if (settings.HighContrastMode)
        {
            _wasHighContrast = true;
            ApplyHighContrastResources();
        }
        else if (_wasHighContrast)
        {
            _wasHighContrast = false;
            ClearHighContrastResources();
            if (App.MainWindowContent is not null)
            {
                ThemeHelper.ApplyTheme(App.MainWindowContent, settings.Theme);
            }
            ThemeHelper.ApplyAccentColor(settings.AccentColor);
        }

        bool isColorBlindActive = settings.ColorBlindMode != ColorBlindMode.Off;
        bool colorBlindChanged = settings.ColorBlindMode != _lastAppliedColorBlindMode;
        bool colorBlindToggled = isColorBlindActive != _wasColorBlind;

        if (isColorBlindActive)
        {
            _wasColorBlind = true;
            _lastAppliedColorBlindMode = settings.ColorBlindMode;
            ApplyColorBlindAccent(settings.ColorBlindMode, settings.HighContrastMode);
        }
        else if (_wasColorBlind)
        {
            _wasColorBlind = false;
            _lastAppliedColorBlindMode = ColorBlindMode.Off;
            ClearColorBlindResources();
            if (!settings.HighContrastMode)
            {
                ThemeHelper.ApplyAccentColor(settings.AccentColor);
            }
        }

        if (highContrastChanged)
        {
            try { App.MainWindowInstance?.UpdateTheme(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            try { ThemeHelper.RefreshThemeBindings(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        else if (colorBlindChanged || colorBlindToggled)
        {
            try { ThemeHelper.RefreshThemeBindings(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        if (colorBlindToggled)
        {
            try
            {
                _ = App.MainWindowInstance?.ApplyLiquidGlassRefractionPreferenceAsync(
                    Services.Display.LiquidGlassVideoFrameService.IsVideoFrameServerNeededForVideo,
                    refreshUiTheming: true);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        else if (colorBlindChanged && isColorBlindActive)
        {
            try { App.MainWindowInstance?.SyncFrameServerVideoSurface(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
    }

    private static void ApplyHighContrastResources()
    {
        var effectiveTheme = ThemeHelper.GetEffectiveElementTheme();
        var dark = effectiveTheme == ElementTheme.Dark;
        var background = dark ? ColorHelper.FromHex("#000000") : ColorHelper.FromHex("#FFFFFF");
        var surface = dark ? ColorHelper.FromHex("#101010") : ColorHelper.FromHex("#FFFFFF");
        var text = dark ? ColorHelper.FromHex("#FFFFFF") : ColorHelper.FromHex("#000000");
        var stroke = dark ? ColorHelper.FromHex("#FFFFFF") : ColorHelper.FromHex("#000000");
        var accent = ResolveHighContrastAccentColor(dark);
        var onAccent = ResolveHighContrastOnAccentColor(dark);

        UpdateBrushResource("ApplicationPageBackgroundThemeBrush", background);
        UpdateBrushResource("CardBackgroundFillColorDefaultBrush", surface);
        UpdateBrushResource("CardBackgroundFillColorSecondaryBrush", surface);
        UpdateBrushResource("LayerFillColorDefaultBrush", surface);
        UpdateBrushResource("LayerFillColorAltBrush", surface);
        UpdateBrushResource("TextFillColorPrimaryBrush", text);
        UpdateBrushResource("TextFillColorSecondaryBrush", text);
        UpdateBrushResource("TextFillColorTertiaryBrush", text);
        UpdateBrushResource("TextOnAccentFillColorPrimaryBrush", onAccent);
        UpdateBrushResource("TextOnAccentFillColorSecondaryBrush", onAccent);
        UpdateBrushResource("TextOnAccentFillColorSelectedTextBrush", onAccent);
        UpdateBrushResource("AccentButtonForeground", onAccent);
        UpdateBrushResource("AccentButtonForegroundPointerOver", onAccent);
        UpdateBrushResource("AccentButtonForegroundPressed", onAccent);
        UpdateBrushResource("AccentButtonBackground", accent);
        UpdateBrushResource("AccentButtonBackgroundPointerOver", accent);
        UpdateBrushResource("AccentButtonBackgroundPressed", accent);
        UpdateBrushResource("CardStrokeColorDefaultBrush", stroke);
        UpdateBrushResource("ControlStrokeColorDefaultBrush", stroke);
        UpdateBrushResource("ControlStrongStrokeColorDefaultBrush", stroke);
        UpdateBrushResource("DividerStrokeColorDefaultBrush", stroke);
        UpdateBrushResource("SurfaceStrokeColorDefaultBrush", stroke);
        UpdateBrushResource("AccentFillColorDefaultBrush", accent);
        UpdateBrushResource("AccentFillColorSecondaryBrush", accent);
        UpdateBrushResource("AccentFillColorTertiaryBrush", accent);
        UpdateBrushResource("AccentTextFillColorPrimaryBrush", accent);
        UpdateBrushResource("ToggleSwitchFillOn", accent);
        UpdateBrushResource("SliderTrackValueFill", accent);
        UpdateBrushResource("SliderThumbBackground", accent);
        UpdateBrushResource("SliderThumbBackgroundPointerOver", accent);
        UpdateBrushResource("SliderThumbBackgroundPressed", accent);
    }

    private static void ApplyColorBlindAccent(ColorBlindMode mode, bool highContrastMode)
    {
        var accent = mode switch
        {
            ColorBlindMode.Protanopia => ColorHelper.FromHex("#0072B2"),
            ColorBlindMode.Deuteranopia => ColorHelper.FromHex("#CC79A7"),
            ColorBlindMode.Tritanopia => ColorHelper.FromHex("#D55E00"),
            _ => ColorHelper.FromHex("#0078D4")
        };

        if (ShouldOverrideAccentWithColorBlind(highContrastMode))
        {
            UpdateBrushResource("AccentFillColorDefaultBrush", accent);
            UpdateBrushResource("AccentFillColorSecondaryBrush", Mix(accent, White, 0.18));
            UpdateBrushResource("AccentFillColorTertiaryBrush", Mix(accent, White, 0.32));
            UpdateBrushResource("AccentTextFillColorPrimaryBrush", accent);
            UpdateBrushResource("ToggleSwitchFillOn", accent);
            UpdateBrushResource("SliderTrackValueFill", accent);
            UpdateBrushResource("SliderThumbBackground", accent);
        }

        // Mutually distinguishable Okabe-Ito status pairs per deficiency
        var (success, critical, caution) = mode switch
        {
            ColorBlindMode.Tritanopia => (
                ColorHelper.FromHex("#009E73"), // Bluish green vs red-orange critical
                ColorHelper.FromHex("#D55E00"),
                ColorHelper.FromHex("#CC79A7")
            ),
            _ => (
                ColorHelper.FromHex("#0072B2"), // Strong Blue vs Vermilion/Orange (avoids Red-Green confusion)
                ColorHelper.FromHex("#D55E00"),
                ColorHelper.FromHex("#F0E442")
            )
        };

        UpdateBrushResource("SystemFillColorSuccessBrush", success);
        UpdateBrushResource("SystemFillColorSuccessBackgroundBrush", Color.FromArgb(40, success.R, success.G, success.B));
        UpdateBrushResource("SystemFillColorCriticalBrush", critical);
        UpdateBrushResource("SystemFillColorCriticalBackgroundBrush", Color.FromArgb(40, critical.R, critical.G, critical.B));
        UpdateBrushResource("SystemFillColorCautionBrush", caution);
        UpdateBrushResource("SystemFillColorCautionBackgroundBrush", Color.FromArgb(40, caution.R, caution.G, caution.B));
        UpdateBrushResource("SystemFillColorAttentionBrush", accent);
    }

    private static void ClearColorBlindResources()
    {
        foreach (var key in ColorBlindStatusKeys)
        {
            RemoveBrushResource(key);
        }

        foreach (var key in ColorBlindAccentKeys)
        {
            RemoveBrushResource(key);
        }
    }

    private static void ApplyToElementTree(FrameworkElement element, AppSettings settings)
    {
        EnsureSnapshotsRecursive(element);
        ApplySettingsRecursive(element, settings);
    }

    private static void EnsureSnapshotsRecursive(FrameworkElement element)
    {
        if (element == null) return;
        Snapshots.GetValue(element, CreateSnapshot);

        try
        {
            var childrenCount = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < childrenCount; i++)
            {
                if (VisualTreeHelper.GetChild(element, i) is FrameworkElement child)
                {
                    EnsureSnapshotsRecursive(child);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplySettingsRecursive(FrameworkElement element, AppSettings settings)
    {
        ApplyElementSettings(element, settings);

        if (element is ListViewBase lvb && !VirtualizedContainerMarkers.TryGetValue(lvb, out _))
        {
            lvb.ContainerContentChanging += OnContainerContentChanging;
            VirtualizedContainerMarkers.Add(lvb, true);
        }
        else if (element is Microsoft.UI.Xaml.Controls.ItemsRepeater ir && !VirtualizedContainerMarkers.TryGetValue(ir, out _))
        {
            ir.ElementPrepared += OnElementPrepared;
            VirtualizedContainerMarkers.Add(ir, true);
        }

        try
        {
            var childrenCount = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < childrenCount; i++)
            {
                if (VisualTreeHelper.GetChild(element, i) is FrameworkElement child)
                {
                    ApplySettingsRecursive(child, settings);
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ApplyElementSettings(FrameworkElement element, AppSettings settings)
    {
        if (element == null) return;
        try
        {
            var snapshot = Snapshots.GetValue(element, CreateSnapshot);

            // 1. Text Scale
            if (element is TextBlock textBlock)
            {
                if (Math.Abs(settings.TextScale - 1.0) > 0.01)
                    textBlock.FontSize = snapshot.FontSize * settings.TextScale;
                else
                    RestoreFontSize(textBlock, TextBlock.FontSizeProperty, snapshot);
            }
            else if (element is FontIcon fontIcon)
            {
                if (Math.Abs(settings.TextScale - 1.0) > 0.01)
                    fontIcon.FontSize = snapshot.FontSize * ResolveFontIconScale(settings.TextScale);
                else
                    RestoreFontSize(fontIcon, FontIcon.FontSizeProperty, snapshot);
            }
            else if (element is Control controlText && (element is TextBox || element is PasswordBox || element is RichEditBox))
            {
                if (Math.Abs(settings.TextScale - 1.0) > 0.01)
                    controlText.FontSize = snapshot.FontSize * settings.TextScale;
                else
                    RestoreFontSize(controlText, Control.FontSizeProperty, snapshot);
            }
            else if (element is RichTextBlock richTextBlock)
            {
                if (Math.Abs(settings.TextScale - 1.0) > 0.01)
                    richTextBlock.FontSize = snapshot.FontSize * settings.TextScale;
                else
                    RestoreFontSize(richTextBlock, RichTextBlock.FontSizeProperty, snapshot);
            }

            // 2. Larger Click Targets (Min 44x44px touch/click target)
            if (element is Control control)
            {
                bool isFullTargetControl = element is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ||
                     element is ToggleSwitch ||
                     element is Slider ||
                     element is ComboBox ||
                     element is TextBox ||
                     element is PasswordBox ||
                     element is RichEditBox ||
                     element is NavigationViewItem;
                bool isHeightOnlyTargetControl = element is ComboBoxItem ||
                     element is MenuFlyoutItemBase ||
                     element is ListViewItem ||
                     element is GridViewItem;

                if (isFullTargetControl || isHeightOnlyTargetControl)
                {
                    if (settings.LargerClickTargets)
                    {
                        if (isFullTargetControl && (double.IsNaN(control.Width) || control.Width < 44))
                            control.MinWidth = Math.Max(snapshot.MinWidth, 44);
                        if (double.IsNaN(control.Height) || control.Height < 44)
                            control.MinHeight = Math.Max(snapshot.MinHeight, 44);
                    }
                    else
                    {
                        if (snapshot.LocalMinWidth == null || snapshot.LocalMinWidth == DependencyProperty.UnsetValue)
                            control.ClearValue(FrameworkElement.MinWidthProperty);
                        else
                            control.MinWidth = snapshot.MinWidth;

                        if (snapshot.LocalMinHeight == null || snapshot.LocalMinHeight == DependencyProperty.UnsetValue)
                            control.ClearValue(FrameworkElement.MinHeightProperty);
                        else
                            control.MinHeight = snapshot.MinHeight;
                    }
                }
            }

            // 3. Focus Indicators & Keyboard Navigation Highlight
            if (element is Control focusControl)
            {
                if (settings.KeyboardNavigationHighlight)
                {
                    focusControl.UseSystemFocusVisuals = true;
                    var focusThickness = Math.Clamp(settings.FocusIndicatorThickness, 1, 5);
                    focusControl.FocusVisualPrimaryThickness = new Thickness(focusThickness);
                    focusControl.FocusVisualSecondaryThickness = new Thickness(Math.Max(0, focusThickness - 1));
                }
                else
                {
                    if (snapshot.LocalUseSystemFocusVisuals == null || snapshot.LocalUseSystemFocusVisuals == DependencyProperty.UnsetValue)
                        focusControl.ClearValue(Control.UseSystemFocusVisualsProperty);
                    else if (snapshot.LocalUseSystemFocusVisuals is bool b)
                        focusControl.UseSystemFocusVisuals = b;

                    if (snapshot.LocalFocusVisualPrimaryThickness == null || snapshot.LocalFocusVisualPrimaryThickness == DependencyProperty.UnsetValue)
                        focusControl.ClearValue(Control.FocusVisualPrimaryThicknessProperty);
                    else if (snapshot.LocalFocusVisualPrimaryThickness is Thickness t1)
                        focusControl.FocusVisualPrimaryThickness = t1;

                    if (snapshot.LocalFocusVisualSecondaryThickness == null || snapshot.LocalFocusVisualSecondaryThickness == DependencyProperty.UnsetValue)
                        focusControl.ClearValue(Control.FocusVisualSecondaryThicknessProperty);
                    else if (snapshot.LocalFocusVisualSecondaryThickness is Thickness t2)
                        focusControl.FocusVisualSecondaryThickness = t2;
                }
            }

            // 4. Reduce Motion (setting or OS animation policy)
            bool effectiveReduceMotion = settings.ReduceMotion || !ThemeHelper.IsAnimationEnabled;
            if (effectiveReduceMotion)
            {
                element.Transitions = null;
                if (element is ItemsControl itemsControl)
                {
                    itemsControl.ItemContainerTransitions = null;
                }
            }
            else
            {
                if (snapshot.LocalTransitions == null || snapshot.LocalTransitions == DependencyProperty.UnsetValue)
                    element.ClearValue(UIElement.TransitionsProperty);
                else
                    element.Transitions = snapshot.Transitions;

                if (element is ItemsControl itemsControl)
                {
                    if (snapshot.LocalItemContainerTransitions == null || snapshot.LocalItemContainerTransitions == DependencyProperty.UnsetValue)
                        itemsControl.ClearValue(ItemsControl.ItemContainerTransitionsProperty);
                    else
                        itemsControl.ItemContainerTransitions = snapshot.ItemContainerTransitions;
                }
            }

            // 5. Screen Reader Optimization
            if (settings.ScreenReaderOptimization)
            {
                ImproveAutomationName(element);
            }
            else
            {
                RevertInjectedAutomationName(element);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ApplyElementSettings] Error: {ex.Message}");
        }
    }

    private static void RestoreFontSize(DependencyObject obj, DependencyProperty property, ElementSnapshot snapshot)
    {
        try
        {
            if (snapshot.LocalFontSize == null || snapshot.LocalFontSize == DependencyProperty.UnsetValue)
                obj.ClearValue(property);
            else
                obj.SetValue(property, snapshot.LocalFontSize);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer == null) return;
        ApplyToElementTree(args.ItemContainer, AppServices.Settings.Current);
    }

    private static void OnElementPrepared(Microsoft.UI.Xaml.Controls.ItemsRepeater sender, Microsoft.UI.Xaml.Controls.ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is FrameworkElement element)
        {
            ApplyToElementTree(element, AppServices.Settings.Current);
        }
    }

    private static ElementSnapshot CreateSnapshot(FrameworkElement element) =>
        new(
            element is TextBlock textBlock ? textBlock.FontSize :
            element is FontIcon fontIcon ? fontIcon.FontSize :
            element is RichTextBlock richTextBlock ? richTextBlock.FontSize :
            element is Control controlText ? controlText.FontSize : 14,
            element is Control control ? control.MinWidth : 0,
            element is Control controlForHeight ? controlForHeight.MinHeight : 0,
            element.Transitions,
            element is ItemsControl itemsControl ? itemsControl.ItemContainerTransitions : null,
            element is TextBlock tb ? tb.ReadLocalValue(TextBlock.FontSizeProperty) :
            element is FontIcon fi ? fi.ReadLocalValue(FontIcon.FontSizeProperty) :
            element is RichTextBlock rtb ? rtb.ReadLocalValue(RichTextBlock.FontSizeProperty) :
            element is Control ctrlTb ? ctrlTb.ReadLocalValue(Control.FontSizeProperty) : null,
            element is Control cWidth ? cWidth.ReadLocalValue(Control.MinWidthProperty) : null,
            element is Control cHeight ? cHeight.ReadLocalValue(Control.MinHeightProperty) : null,
            element is Control cUseFocus ? cUseFocus.ReadLocalValue(Control.UseSystemFocusVisualsProperty) : null,
            element is Control cFocus1 ? cFocus1.ReadLocalValue(Control.FocusVisualPrimaryThicknessProperty) : null,
            element is Control cFocus2 ? cFocus2.ReadLocalValue(Control.FocusVisualSecondaryThicknessProperty) : null,
            element.ReadLocalValue(UIElement.TransitionsProperty),
            element is ItemsControl ic ? ic.ReadLocalValue(ItemsControl.ItemContainerTransitionsProperty) : null);

    private static void ImproveAutomationName(FrameworkElement element)
    {
        if (element is TextBlock ||
            !string.IsNullOrWhiteSpace(AutomationProperties.GetName(element)) ||
            AutomationProperties.GetLabeledBy(element) != null)
        {
            return;
        }

        if (element is not (Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or
                            ToggleSwitch or
                            ComboBox or
                            Slider or
                            TextBox or
                            PasswordBox or
                            RichEditBox or
                            MenuFlyoutItemBase or
                            NavigationViewItem or
                            SelectorItem))
        {
            return;
        }

        string? name = element switch
        {
            Microsoft.UI.Xaml.Controls.Primitives.ButtonBase btn => ExtractTextFromObject(btn.Content),
            ComboBox comboBox => comboBox.Header?.ToString(),
            ToggleSwitch toggleSwitch => toggleSwitch.Header?.ToString(),
            Slider slider => slider.Header?.ToString(),
            TextBox textBox => textBox.Header?.ToString() ?? textBox.PlaceholderText,
            PasswordBox passwordBox => passwordBox.Header?.ToString() ?? passwordBox.PlaceholderText,
            MenuFlyoutItem menuItem => menuItem.Text,
            NavigationViewItem navItem => ExtractTextFromObject(navItem.Content),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(name))
        {
            var tooltip = ToolTipService.GetToolTip(element);
            name = ExtractTextFromObject(tooltip) ?? tooltip?.ToString();
        }

        if (string.IsNullOrWhiteSpace(name) && element is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or ToggleSwitch or ComboBox or Slider)
        {
            name = FindSiblingCardTitle(element);
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            AutomationProperties.SetName(element, name);
            InjectedAutomationNames.Remove(element);
            InjectedAutomationNames.Add(element, name);
        }
    }

    private static void RevertInjectedAutomationName(FrameworkElement element)
    {
        if (InjectedAutomationNames.TryGetValue(element, out string? injectedName))
        {
            if (string.Equals(AutomationProperties.GetName(element), injectedName, StringComparison.Ordinal))
            {
                element.ClearValue(AutomationProperties.NameProperty);
            }
            InjectedAutomationNames.Remove(element);
        }
    }

    private static void EnsureRootAutoReadHook(bool enable)
    {
        try
        {
            if (AutoReadState.IsHooked)
            {
                FocusManager.GotFocus -= AutoReadGotFocusHandler;
                AutoReadState.IsHooked = false;
            }
            if (enable)
            {
                FocusManager.GotFocus += AutoReadGotFocusHandler;
                AutoReadState.IsHooked = true;
            }
            else
            {
                StopAutoReadSpeech();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AccessibilityHelper] RootAutoRead hook error: {ex.Message}");
        }
    }

    private static void StopAutoReadSpeech()
    {
        try
        {
            AutoReadState.PendingCts?.Cancel();
            AutoReadState.PendingCts?.Dispose();
            AutoReadState.PendingCts = null;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try
        {
            if (AutoReadState.Player != null)
            {
                AutoReadState.Player.Pause();
                AutoReadState.Player.Source = null;
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        try { AutoReadState.ActiveSource?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        AutoReadState.ActiveSource = null;
        try { AutoReadState.ActiveStream?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        AutoReadState.ActiveStream = null;
    }

    private static bool IsExternalScreenReaderActive()
    {
        try
        {
            return SystemParametersInfo(SPI_GETSCREENREADER, 0, out bool active, 0) && active;
        }
        catch
        {
            return false;
        }
    }

    private static void OnFocusManagerGotFocus(object? sender, FocusManagerGotFocusEventArgs e)
    {
        if (!AppServices.Settings.Current.AutoReadControls || e.NewFocusedElement is not UIElement element)
        {
            return;
        }

        var announcement = BuildAutoReadAnnouncement(element);
        if (string.IsNullOrWhiteSpace(announcement))
        {
            return;
        }

        long now = Environment.TickCount64;
        if (AutoReadState.LastElement?.TryGetTarget(out var prevEl) == true &&
            ReferenceEquals(prevEl, element) &&
            string.Equals(AutoReadState.LastAnnouncement, announcement, StringComparison.Ordinal) &&
            now - AutoReadState.LastAnnouncementTickMs < 350)
        {
            return;
        }

        AutoReadState.LastElement = new WeakReference<UIElement>(element);
        AutoReadState.LastAnnouncement = announcement;
        AutoReadState.LastAnnouncementTickMs = now;

        StopAutoReadSpeech();
        var cts = new CancellationTokenSource();
        AutoReadState.PendingCts = cts;
        _ = SpeakAutoReadAnnouncementAsync(element, announcement, cts.Token);
    }

    private static async System.Threading.Tasks.Task SpeakAutoReadAnnouncementAsync(
        UIElement element,
        string announcement,
        CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                var peer = FrameworkElementAutomationPeer.FromElement(element)
                           ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
                peer?.RaiseNotificationEvent(
                    AutomationNotificationKind.ActionCompleted,
                    AutomationNotificationProcessing.CurrentThenMostRecent,
                    announcement,
                    "FocusedControl");
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (IsExternalScreenReaderActive())
            {
                return;
            }

            await System.Threading.Tasks.Task.Delay(120, cancellationToken);
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            SpeechSynthesisStream? stream = await System.Threading.Tasks.Task.Run(async () =>
            {
                SpeechSynthesizer synth;
                lock (AutoReadState.SynthLock)
                {
                    AutoReadState.Synthesizer ??= new SpeechSynthesizer();
                    synth = AutoReadState.Synthesizer;
                }
                return await synth.SynthesizeTextToStreamAsync(announcement);
            }, cancellationToken);

            if (stream == null || cancellationToken.IsCancellationRequested ||
                !AppServices.Settings.Current.AutoReadControls)
            {
                stream?.Dispose();
                return;
            }

            App.DispatchToMainUiThread(() =>
            {
                if (cancellationToken.IsCancellationRequested ||
                    !AppServices.Settings.Current.AutoReadControls)
                {
                    stream.Dispose();
                    return;
                }

                try
                {
                    var player = AutoReadState.Player ??= new MediaPlayer
                    {
                        AudioCategory = MediaPlayerAudioCategory.Speech,
                        AutoPlay = false,
                        Volume = 1.0
                    };
                    var prevSource = AutoReadState.ActiveSource;
                    var prevStream = AutoReadState.ActiveStream;

                    var nextSource = MediaSource.CreateFromStream(stream, stream.ContentType);
                    AutoReadState.ActiveSource = nextSource;
                    AutoReadState.ActiveStream = stream;
                    player.Source = nextSource;
                    player.Play();

                    try { prevSource?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    try { prevStream?.Dispose(); } catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                catch
                {
                    stream.Dispose();
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AccessibilityHelper] Auto-read speech failed: {ex.Message}");
        }
    }

    internal static string? BuildAutoReadAnnouncement(UIElement uiElement)
    {
        var label = GetElementAnnouncementName(uiElement);
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        string suffix = uiElement switch
        {
            ToggleSwitch ts => $", toggle switch, {(ts.IsOn ? "on" : "off")}",
            CheckBox cb => $", check box, {(cb.IsChecked == true ? "checked" : cb.IsChecked == false ? "unchecked" : "indeterminate")}",
            RadioButton rb => $", radio button, {(rb.IsChecked == true ? "selected" : "not selected")}",
            ToggleButton tb => $", toggle button, {(tb.IsChecked == true ? "pressed" : "not pressed")}",
            ComboBox cb => FormatComboBoxSuffix(cb),
            Slider sl => $", slider, {Math.Round(sl.Value, 2)}",
            Expander ex => $", section, {(ex.IsExpanded ? "expanded" : "collapsed")}",
            PasswordBox pb => $", password box, {(string.IsNullOrEmpty(pb.Password) ? "empty" : "entered")}",
            TextBox txt => string.IsNullOrWhiteSpace(txt.Text) ? ", text box, empty" : $", text box, {txt.Text.Trim()}",
            AutoSuggestBox asb => string.IsNullOrWhiteSpace(asb.Text) ? ", search box, empty" : $", search box, {asb.Text.Trim()}",
            ButtonBase => ", button",
            NavigationViewItem => ", navigation item",
            _ => string.Empty
        };

        return $"{label.Trim()}{suffix}";
    }

    private static string FormatComboBoxSuffix(ComboBox cb)
    {
        var selectedText = cb.SelectedItem switch
        {
            ComboBoxItem cbi => ExtractTextFromObject(cbi.Content),
            not null => cb.SelectedItem.ToString(),
            null => null
        };
        return string.IsNullOrWhiteSpace(selectedText) ? ", combo box" : $", combo box, {selectedText.Trim()}";
    }

    private static string? GetElementAnnouncementName(UIElement uiElement)
    {
        var name = AutomationProperties.GetName(uiElement);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        if (AutomationProperties.GetLabeledBy(uiElement) is UIElement labeledBy)
        {
            var labeledText = ExtractTextFromObject(labeledBy);
            if (!string.IsNullOrWhiteSpace(labeledText))
            {
                return labeledText;
            }
        }

        if (uiElement is FrameworkElement fe)
        {
            var direct = fe switch
            {
                ButtonBase bb => ExtractTextFromObject(bb.Content),
                ComboBox cb => ExtractTextFromObject(cb.Header) ?? cb.PlaceholderText,
                ToggleSwitch ts => ExtractTextFromObject(ts.Header),
                Slider s => ExtractTextFromObject(s.Header),
                TextBox txt => !string.IsNullOrWhiteSpace(ExtractTextFromObject(txt.Header))
                    ? ExtractTextFromObject(txt.Header)
                    : txt.PlaceholderText,
                AutoSuggestBox asb => !string.IsNullOrWhiteSpace(ExtractTextFromObject(asb.Header))
                    ? ExtractTextFromObject(asb.Header)
                    : asb.PlaceholderText,
                PasswordBox pb => !string.IsNullOrWhiteSpace(ExtractTextFromObject(pb.Header))
                    ? ExtractTextFromObject(pb.Header)
                    : pb.PlaceholderText,
                TextBlock textBlock => textBlock.Text,
                NavigationViewItem nvi => ExtractTextFromObject(nvi.Content),
                Expander ex => ExtractTextFromObject(ex.Header),
                SelectorItem si => ExtractTextFromObject(si.Content),
                _ => null
            };
            if (!string.IsNullOrWhiteSpace(direct))
            {
                return direct;
            }

            if (ToolTipService.GetToolTip(fe) is object tooltip)
            {
                var tipText = ExtractTextFromObject(tooltip);
                if (!string.IsNullOrWhiteSpace(tipText))
                {
                    return tipText;
                }
            }

            var cardTitle = FindSiblingCardTitle(fe);
            if (!string.IsNullOrWhiteSpace(cardTitle))
            {
                return cardTitle;
            }
        }

        return null;
    }

    private static string? ExtractTextFromObject(object? obj) => obj switch
    {
        null => null,
        string s when !string.IsNullOrWhiteSpace(s) => s.Trim(),
        TextBlock tb when !string.IsNullOrWhiteSpace(tb.Text) => tb.Text.Trim(),
        Panel panel => panel.Children.Select(ExtractTextFromObject).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)),
        Border border => ExtractTextFromObject(border.Child),
        ContentControl cc => ExtractTextFromObject(cc.Content),
        _ => obj.ToString()
    };

    private static string? FindSiblingCardTitle(FrameworkElement element)
    {
        try
        {
            DependencyObject? current = VisualTreeHelper.GetParent(element);
            for (int depth = 0; current != null && depth < 5; depth++)
            {
                if (current is Grid grid && grid.ColumnDefinitions.Count >= 2)
                {
                    foreach (var child in grid.Children)
                    {
                        if (ReferenceEquals(child, element) || IsDescendantOf(element, child))
                        {
                            continue;
                        }
                        if (child is StackPanel stack && Grid.GetColumn(stack) == 1)
                        {
                            var title = stack.Children.OfType<TextBlock>().Select(t => t.Text?.Trim()).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                            if (!string.IsNullOrWhiteSpace(title))
                            {
                                return title;
                            }
                        }
                        if (child is TextBlock directTb && !string.IsNullOrWhiteSpace(directTb.Text))
                        {
                            return directTb.Text.Trim();
                        }
                    }
                }
                current = VisualTreeHelper.GetParent(current);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return null;
    }

    private static bool IsDescendantOf(DependencyObject? candidate, DependencyObject root)
    {
        var current = candidate;
        while (current != null)
        {
            if (ReferenceEquals(current, root)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void RemoveResource(string key)
    {
        try
        {
            if (App.MainWindowContent?.Resources is not null && !WindowBackdropManager.IsImmutableDictionary(App.MainWindowContent.Resources))
            {
                App.MainWindowContent.Resources.Remove(key);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void UpdateResource(string key, object value)
    {
        try
        {
            if (App.MainWindowContent != null && !WindowBackdropManager.IsImmutableDictionary(App.MainWindowContent.Resources))
            {
                App.MainWindowContent.Resources[key] = value;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to update accessibility resource '{key}': {ex.Message}");
        }
    }

    private static void UpdateBrushResource(string key, Color color)
    {
        if (App.MainWindowContent != null)
        {
            UpdateBrushResource(App.MainWindowContent.Resources, key, color, addIfMissing: true);
        }
    }

    private static void UpdateBrushResource(ResourceDictionary dictionary, string key, Color color, bool addIfMissing)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary)) return;

        try
        {
            if (dictionary.TryGetValue(key, out var resource))
            {
                dictionary[key] = new SolidColorBrush(color);
            }
            else if (addIfMissing)
            {
                dictionary[key] = new SolidColorBrush(color);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void ClearHighContrastResources()
    {
        if (Application.Current is null) return;
        foreach (var key in HighContrastKeys)
        {
            RemoveBrushResource(key);
        }
    }

    private static void RemoveBrushResource(string key)
    {
        try
        {
            if (App.MainWindowContent?.Resources is not null && !WindowBackdropManager.IsImmutableDictionary(App.MainWindowContent.Resources))
            {
                RemoveBrushResource(App.MainWindowContent.Resources, key);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static void RemoveBrushResource(ResourceDictionary dictionary, string key)
    {
        if (dictionary == null || dictionary.Source != null || WindowBackdropManager.IsImmutableDictionary(dictionary)) return;

        try
        {
            dictionary.Remove(key);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        static byte Blend(byte a, byte b, double amount) =>
            (byte)Math.Clamp(Math.Round(a + ((b - a) * amount)), byte.MinValue, byte.MaxValue);

        return Color.FromArgb(from.A, Blend(from.R, to.R, amount), Blend(from.G, to.G, amount), Blend(from.B, to.B, amount));
    }

    private static Color White => Color.FromArgb(255, 255, 255, 255);
    private static Color Transparent => Color.FromArgb(0, 0, 0, 0);

    private sealed record ElementSnapshot(
        double FontSize,
        double MinWidth,
        double MinHeight,
        TransitionCollection? Transitions,
        TransitionCollection? ItemContainerTransitions,
        object? LocalFontSize = null,
        object? LocalMinWidth = null,
        object? LocalMinHeight = null,
        object? LocalUseSystemFocusVisuals = null,
        object? LocalFocusVisualPrimaryThickness = null,
        object? LocalFocusVisualSecondaryThickness = null,
        object? LocalTransitions = null,
        object? LocalItemContainerTransitions = null);
}
