using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = AppServices.SettingsViewModel;

    private Controls.LumenPageSceneHost? _sceneHost;

    public SettingsPage()
    {
        InitializeComponent();
        AppIconHelper.RegisterBrandIcon(SettingsBrandIcon);
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => PageScrollViewer);
        this.Unloaded += (_, _) => _sceneHost?.Detach();
        this.SizeChanged += OnPageSizeChanged;
        if (PageScrollViewer != null)
        {
            PageScrollViewer.SizeChanged += OnPageScrollViewerSizeChanged;
        }
        if (PageContent != null)
        {
            PageContent.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, OnPageContentMarginChanged);
        }
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
        UpdatePageContentWidth();
    }

    private void OnPageScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePageContentWidth();
    }

    private void OnPageContentMarginChanged(DependencyObject sender, DependencyProperty dp)
    {
        UpdatePageContentWidth();
    }

    private bool? _isCompactLayout;

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0 || PageContent == null) return;

        bool isCompact = width < 720.0;
        if (_isCompactLayout != isCompact)
        {
            _isCompactLayout = isCompact;
            PageContent.Spacing = isCompact ? 16 : 24;
        }

        UpdatePageContentWidth();
    }

    /// <summary>
    /// Locks PageContent.Width explicitly inside PageScrollViewer so WinUI 3 always centers the full 1040-DIP
    /// column symmetrically rather than shifting horizontally when child DesiredSize changes (e.g. opening ComboBoxes).
    /// </summary>
    private void UpdatePageContentWidth()
    {
        if (PageContent == null) return;

        double viewportW = 0.0;
        if (PageScrollViewer != null)
        {
            viewportW = PageScrollViewer.ViewportWidth > 0 ? PageScrollViewer.ViewportWidth : PageScrollViewer.ActualWidth;
        }
        if (viewportW <= 0)
        {
            viewportW = this.ActualWidth;
        }
        if (viewportW <= 0) return;

        double sideMargins = PageContent.Margin.Left + PageContent.Margin.Right;
        double targetWidth = Math.Clamp(viewportW - sideMargins, 0.0, 1040.0);
        if (double.IsNaN(PageContent.Width) || Math.Abs(PageContent.Width - targetWidth) > 0.5)
        {
            PageContent.Width = targetWidth;
        }
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        AppIconHelper.ApplyCurrentIcon(SettingsBrandIcon);
        ViewModel.Appearance.SyncLumenFromSettings();
        if (GeminiApiKeyPasswordBox != null)
        {
            _isInitializingPasswordBox = true;
            GeminiApiKeyPasswordBox.Password = ViewModel.GeminiApiKey ?? "";
            _isInitializingPasswordBox = false;
        }
        _ = ViewModel.General.CheckWindowsHelloStatusAsync();

        _ = PopulateSubtitlesStyles();

        if (e.Parameter is string target)
        {
            if (target.Equals("Subtitles", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("Captions", StringComparison.OrdinalIgnoreCase) ||
                target.Equals("Subtitles styles", StringComparison.OrdinalIgnoreCase))
            {
                DispatcherQueue.SafeEnqueueAsync(async () =>
                {
                    try
                    {
                        await Task.Delay(200);
                        if (SubtitlesStyleCard != null)
                        {
                            await ScrollAndHighlightCard(SubtitlesStyleCard);
                        }
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[SettingsPage] Subtitles highlight error: {ex.Message}"); }
                });
            }
            else if (target.Equals("Library", StringComparison.OrdinalIgnoreCase) ||
                     target.Equals("Folders", StringComparison.OrdinalIgnoreCase))
            {
                DispatcherQueue.SafeEnqueueAsync(async () =>
                {
                    try
                    {
                        await Task.Delay(200);
                        if (LibrarySection != null)
                        {
                            await ScrollAndHighlightCard(LibrarySection);
                        }
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[SettingsPage] Library highlight error: {ex.Message}"); }
                });
            }
        }
    }

    private bool _isPopulatingSubtitlesStyles;

    private async Task PopulateSubtitlesStyles()
    {
        try
        {
            if (SubtitlesStyleComboBox == null) return;
            _isPopulatingSubtitlesStyles = true;
            var themes = await Task.Run(() => WindowsCaptionHelper.GetWindowsCaptionThemes());
            SubtitlesStyleComboBox.DisplayMemberPath = "Name";
            SubtitlesStyleComboBox.ItemsSource = themes;
            var selected = themes.FirstOrDefault(t => t.IsSelected) ?? themes.FirstOrDefault();
            SubtitlesStyleComboBox.SelectedItem = selected;
            _isPopulatingSubtitlesStyles = false;
        }
        catch
        {
            _isPopulatingSubtitlesStyles = false;
        }
    }

    private void OnSubtitlesStyleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isPopulatingSubtitlesStyles) return;
        if (SubtitlesStyleComboBox.SelectedItem is CaptionThemeInfo theme)
        {
            WindowsCaptionHelper.SetWindowsCaptionTheme(theme.Id);
        }
    }

    private void OnOpenEqualizerDialogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            App.MainWindowInstance?.OpenEqualiserDialog();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnOpenEqualizerDialogClick error: {ex.Message}");
        }
    }

    private async void OnOpenWindowsCaptionsSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await WindowsCaptionHelper.OpenWindowsCaptionSettings();
            if (App.MainWindowInstance is { } mainWindow)
            {
                void OnWindowReactivated(object s, WindowActivatedEventArgs args)
                {
                    if (args.WindowActivationState == WindowActivationState.Deactivated) return;
                    mainWindow.Activated -= OnWindowReactivated;
                    DispatcherQueue.SafeEnqueueAsync(PopulateSubtitlesStyles);
                }

                mainWindow.Activated -= OnWindowReactivated;
                mainWindow.Activated += OnWindowReactivated;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnOpenWindowsCaptionsSettingsClick error: {ex.Message}");
        }
    }

    private async void OnResetHistoryAndCacheClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await ConfirmSettingsActionAsync(
                "Reset history & cache?",
                "This clears playback history, cached thumbnails/temp files, recent files, and resume positions while keeping your media library folders intact.",
                "Reset history & cache"))
            {
                return;
            }
            await ViewModel.ResetHistoryAndCacheCommand.ExecuteAsync(null);
            App.MainWindowInstance?.ShowBottomToast("History and cache cleared");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnResetHistoryAndCacheClick error: {ex.Message}");
        }
    }

    private async void OnFactoryResetClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await ConfirmSettingsActionAsync(
                "Factory reset Lumière?",
                "This resets all preferences, appearance presets, API keys, and library scan state back to defaults. This cannot be undone.",
                "Factory reset"))
            {
                return;
            }
            ViewModel.FactoryResetCommand.Execute(null);
            if (GeminiApiKeyPasswordBox != null)
            {
                _isInitializingPasswordBox = true;
                GeminiApiKeyPasswordBox.Password = ViewModel.GeminiApiKey ?? "";
                _isInitializingPasswordBox = false;
            }
            App.MainWindowInstance?.ClearSearchSuggestions();
            App.MainWindowInstance?.ShowBottomToast("Settings restored to factory defaults");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnFactoryResetClick error: {ex.Message}");
        }
    }

    private async void OnClearSearchHistoryClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await ConfirmSettingsActionAsync(
                "Clear search history?",
                "This removes all saved search queries across Lumière.",
                "Clear history"))
            {
                return;
            }
            ViewModel.ClearSearchHistoryCommand.Execute(null);
            App.MainWindowInstance?.ClearSearchSuggestions();
            App.MainWindowInstance?.ShowBottomToast("Search history cleared");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnClearSearchHistoryClick error: {ex.Message}");
        }
    }

    private async void OnClearRecentFilesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await ConfirmSettingsActionAsync(
                "Clear recent files?",
                "This removes recently played history, Windows MRU entries, and saved resume positions.",
                "Clear recent files"))
            {
                return;
            }
            await ViewModel.ClearRecentFilesCommand.ExecuteAsync(null);
            App.MainWindowInstance?.ShowBottomToast("Recent files cleared");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnClearRecentFilesClick error: {ex.Message}");
        }
    }

    private async Task<bool> ConfirmSettingsActionAsync(string title, string content, string primaryButtonText)
    {
        if (XamlRoot == null) return false;
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        var result = await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
        return result == ContentDialogResult.Primary;
    }

    private void OnMainWindowActivatedForHelloRefresh(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _ = ViewModel.General.CheckWindowsHelloStatusAsync();
        }
    }

    private async void OnOpenWindowsSignInSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:signinoptions"));
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private System.Threading.CancellationTokenSource? _highlightCts;
    private Border? _highlightedCard;
    private Microsoft.UI.Xaml.Media.Brush? _highlightedCardOriginalBorder;
    private Thickness _highlightedCardOriginalThickness;
    private Microsoft.UI.Xaml.Media.Brush? _highlightedCardOriginalBackground;

    private void RestoreHighlightedCard()
    {
        if (_highlightedCard == null) return;
        try
        {
            _highlightedCard.BorderBrush = _highlightedCardOriginalBorder;
            _highlightedCard.BorderThickness = _highlightedCardOriginalThickness;
            _highlightedCard.Background = _highlightedCardOriginalBackground;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        _highlightedCard = null;
        _highlightedCardOriginalBorder = null;
        _highlightedCardOriginalBackground = null;
    }

    private void ExpandAncestorExpanders(DependencyObject element)
    {
        var chain = new List<Expander>();
        var current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element);
        while (current != null && current != PageContent)
        {
            if (current is Expander exp && !exp.IsExpanded)
            {
                chain.Add(exp);
            }
            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
        }
        if (chain.Count > 0)
        {
            foreach (var exp in chain)
            {
                exp.IsExpanded = true;
            }
            UpdateLayout();
        }
    }

    public async Task ScrollAndHighlightCard(FrameworkElement target)
    {
        if (PageScrollViewer == null || target == null) return;

        System.Threading.CancellationTokenSource? localCts = null;
        try
        {
            _highlightCts?.Cancel();
            _highlightCts?.Dispose();
            _highlightCts = new System.Threading.CancellationTokenSource();
            localCts = _highlightCts;
            var token = localCts.Token;

            RestoreHighlightedCard();

            if (target is Expander directExpander && !directExpander.IsExpanded)
            {
                directExpander.IsExpanded = true;
                UpdateLayout();
            }
            ExpandAncestorExpanders(target);

            if (!target.IsLoaded || target.XamlRoot == null || PageScrollViewer.XamlRoot == null)
            {
                await Task.Delay(50, token);
                UpdateLayout();
            }
            if (!target.IsLoaded || target.XamlRoot == null || PageScrollViewer.XamlRoot == null || token.IsCancellationRequested)
            {
                return;
            }

            var transform = target.TransformToVisual(PageScrollViewer);
            var point = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
            double currentOffset = PageScrollViewer.VerticalOffset;
            double targetOffset = Math.Max(0, currentOffset + point.Y - 90);

            PageScrollViewer.ChangeView(null, targetOffset, null, false);

            if (target is Border borderCard)
            {
                _highlightedCardOriginalBorder = borderCard.BorderBrush;
                _highlightedCardOriginalThickness = borderCard.BorderThickness;
                _highlightedCardOriginalBackground = borderCard.Background;
                _highlightedCard = borderCard;

                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush");
                bool isHighContrast = Services.Theme.SystemAccentProvider.IsHighContrastEnabled ||
                                      AppServices.Settings?.Current?.HighContrastMode == true;

                borderCard.BorderBrush = accentBrush;
                borderCard.BorderThickness = new Thickness(isHighContrast ? 2 : 1.5);
                if (!isHighContrast && accentBrush is Microsoft.UI.Xaml.Media.SolidColorBrush scb)
                {
                    borderCard.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        Windows.UI.Color.FromArgb(32, scb.Color.R, scb.Color.G, scb.Color.B));
                }

                await Task.Delay(2000, token);
                if (!token.IsCancellationRequested && ReferenceEquals(_highlightedCard, borderCard))
                {
                    RestoreHighlightedCard();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] ScrollAndHighlightCard error: {ex.Message}");
        }
    }

    private async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string? folderPath = await AppServices.FilePickers.PickSingleFolderPathAsync(PickerLocationId.MusicLibrary);
            if (!string.IsNullOrEmpty(folderPath))
            {
                ViewModel.AddFolder(folderPath);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
        }
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.CommandParameter is string path)
        {
            ViewModel.RemoveFolderCommand.Execute(path);
        }
    }

    private bool _isInitializingPasswordBox;

    private void OnGeminiApiKeyPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isInitializingPasswordBox || GeminiApiKeyPasswordBox == null) return;
        ViewModel.GeminiApiKey = GeminiApiKeyPasswordBox.Password?.Trim() ?? "";
    }

    private bool _isSearchFocused;
    private bool _isSearchPointerOver;
    private bool _isSearchPageLoaded;
    private bool _isSearchAppearanceHooked;
    private long _searchTextChangedCallbackToken;
    private long _lastSearchEnterAnimTickMs;
    private int _searchEnterAnimVersion;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _searchEnterStoryboard;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _searchStateStoryboard;

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (GeminiApiKeyPasswordBox != null)
            {
                _isInitializingPasswordBox = true;
                GeminiApiKeyPasswordBox.Password = ViewModel.GeminiApiKey ?? "";
                _isInitializingPasswordBox = false;
            }

            if (_allSearchItems.Count == 0)
            {
                InitializeSettingsSearchCatalog();
            }

            PageContent.Opacity = 1.0;
            UpdatePageContentWidth();
            _sceneHost?.Attach();
            Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(this);
            var effectiveTheme = Helpers.ThemeHelper.GetEffectiveElementTheme();
            var activeBackdrop = AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica;
            Services.Theme.WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop, effectiveTheme);
            HookSearchVisualLifecycle();
            ApplySearchBoxVisualState(animate: false);
        }
        catch (System.Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to load SettingsPage: {ex.Message}");
            PageContent.Opacity = 1.0;
        }
    }

    private readonly List<SettingSearchItem> _allSearchItems = new();

    private void InitializeSettingsSearchCatalog()
    {
        _allSearchItems.Clear();

        // 1. Playback
        _allSearchItems.Add(new SettingSearchItem { Title = "Autoplay on launch", Description = "Automatically start playback when the app starts", Section = "Playback", Keywords = "autoplay, auto play, start, launch, boot, startup, begin", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Resume playback position", Description = "Remember where you left off and resume from that location", Section = "Playback", Keywords = "resume, remember, history, progress, position, time, continue, timestamp", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Skip forward interval", Description = "How many seconds to skip when seeking forward", Section = "Playback", Keywords = "skip, forward, jump, seconds, interval, seek, fast forward, 5s, 10s, 15s, 30s, 45s, 60s", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Skip backward interval", Description = "How many seconds to skip when seeking backward", Section = "Playback", Keywords = "skip, backward, back, jump, seconds, interval, seek, rewind, 5s, 10s, 15s, 30s, 45s, 60s", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto-advance to next track", Description = "Automatically play the next track when current one finishes", Section = "Playback", Keywords = "auto advance, next track, autoplay next, playlist, queue, continue, next song", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Remember last played track", Description = "Load the last played track on app startup", Section = "Playback", Keywords = "remember track, last played, startup, resume song, previous track, history", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Crossfade between tracks", Description = "Smoothly blend audio when transitioning between tracks", Section = "Playback", Keywords = "crossfade, blend, transition, smooth, mix, overlap, fade, duration, seconds", TargetElement = PlaybackSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Horizontal swipe navigation", Description = "Swipe left or right across pages to navigate back and forward", Section = "Playback", Keywords = "swipe, gesture, navigation, back, forward, horizontal, touch, trackpad", TargetElement = PlaybackSection });

        // 2. Audio & Output
        _allSearchItems.Add(new SettingSearchItem { Title = "Equalizer preset", Description = "Select an equalizer curve for audio playback", Section = "Audio & Output", Keywords = "equalizer, eq, graphic eq, 10 band, bands, frequency, preset, rock, pop, jazz, classical, bass boost, hip hop, electronic, vocal, custom, flat", TargetElement = AudioSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Reverb environment", Description = "Apply real-time acoustic room reverberation during playback", Section = "Audio & Output", Keywords = "reverb, spatial, acoustic, room, small room, medium room, large room, concert hall, cave, auditorium, echo", TargetElement = AudioSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Default startup volume", Description = "Set the starting volume level for new sessions", Section = "Audio & Output", Keywords = "volume, loudness, sound level, initial volume, default startup volume, percentage, master", TargetElement = AudioSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Play sound effects", Description = "Play sound effects for interactions such as buttons and controls", Section = "Audio & Output", Keywords = "sound effects, audio feedback, button click, ui sounds, chime, element sound player", TargetElement = AudioSection });

        // 3. Video
        _allSearchItems.Add(new SettingSearchItem { Title = "Default aspect ratio", Description = "Choose the default aspect ratio for video playback", Section = "Video", Keywords = "aspect ratio, widescreen, 16:9, 4:3, 21:9, fill, auto, crop, letterbox", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Active display color profile", Description = "Hardware profile and luminance range detected for current screen", Section = "Video", Keywords = "display profile, color profile, monitor, luminance, nits, edid, panel", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Hardware decoding GPU preference", Description = "Choose Integrated or Dedicated GPU for hardware video decoding", Section = "Video", Keywords = "gpu, hardware decoding, hardware acceleration, integrated, dedicated, dxva, nvdec, power saving, high performance", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "HDR mode", Description = "Configure Auto, Forced, or SDR mode for HDR10 & streaming-only displays", Section = "Video", Keywords = "hdr, high dynamic range, auto, force, color, 10bit, bt2020, dci, dual gpu, streaming, native, mpo", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto brightness boost in HDR", Description = "Automatically boost monitor or laptop brightness to 100% when HDR playback starts, and restore when finished", Section = "Video", Keywords = "brightness, auto, hdr, boost, luminance, monitor, screen, 100%", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Tone mapping & color grading", Description = "Display-Adaptive keeps Native hardware playback when supported; custom curves switch to GPU shaders", Section = "Video", Keywords = "tonemap, tone mapping, bt2408, aces, reinhard, clip, luminance, bright, color grading, native, mpo", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Show HDR badge on player", Description = "Display HDR10/HLG badge indicator on the video player", Section = "Video", Keywords = "badge, overlay, indicator, status, hdr10, hlg, dolby vision", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Hover video preview", Description = "Play an elevated animated preview when hovering over a video card", Section = "Video", Keywords = "hover, preview, video preview, card preview, animation, scene", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Precise seekbar thumbnails", Description = "Decode exact video frames when hovering over the seekbar", Section = "Video", Keywords = "seekbar, thumbnails, scrub, scrubbing, preview frames, precise, seek preview, memory", TargetElement = VideoSection });

        // 4. Appearance & Visuals
        _allSearchItems.Add(new SettingSearchItem { Title = "Theme preset", Description = "Quickly switch between curated styles or save your own custom appearance", Section = "Appearance & Visuals", Keywords = "preset, theme preset, curated styles, custom preset, save preset, visual profile", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "App theme", Description = "Switch between Dark, Light, or System default theme", Section = "Appearance & Visuals", Keywords = "theme, dark, light, system, mode, color, appearance, style, dark mode, light mode", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Backdrop type", Description = "Change window material (Mica, Mica Alt, Acrylic, Solid, Fluent, Cinematic Adaptive, Backdrop Studio, Lumen)", Section = "Appearance & Visuals", Keywords = "backdrop, mica, mica alt, acrylic, solid, fluent, cinematic adaptive, backdrop studio, lumen, Lumen, refraction, blur, transparency, glass, material, window background", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Backdrop Studio settings", Description = "Customize Window shell base, Navigation rail, Content surface, and Playback transport bar independently", Section = "Appearance & Visuals", Keywords = "backdrop studio, studio settings, window shell base, navigation rail, content surface, playback transport bar, mica alt tint, frosted acrylic, match window, solid layer, modular", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Accent color", Description = "Sync with System Theme (Windows accent color) or choose a color (Orange, Purple, Blue, Teal, Red, Pink, Custom)", Section = "Appearance & Visuals", Keywords = "accent, color, tint, orange, purple, blue, teal, red, pink, custom color, system default, system theme, windows accent color", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Create Desktop & Start Menu shortcuts", Description = "Automatically create and maintain shortcuts with the current icon theme", Section = "Appearance & Visuals", Keywords = "shortcut, desktop shortcut, start menu, icon, lnk, pin, launcher", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Always show transport bar", Description = "Keep the playback controls bar visible even when no media is loaded", Section = "Appearance & Visuals", Keywords = "always show transport bar, transport bar, bottom bar, playback bar, keep visible", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Transport bar options", Description = "Configure playback controls bar visibility, fullscreen scheme, and streaming auto-hide", Section = "Appearance & Visuals", Keywords = "transport bar, show transport bar, hide transport bar, player bar, bottom bar, playback bar, mini bar, toggle transport bar, transport", TargetElement = TransportBarExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Fullscreen controls scheme", Description = "Choose Acrylic, Transparent (Native playback when Display-Adaptive and filters are off), or Lumen fullscreen scheme", Section = "Appearance & Visuals", Keywords = "fullscreen scheme, fullscreen controls, acrylic, transparent, native, mpo, lumen, Lumen, refraction, fullscreen menu, transport controls", TargetElement = TransportBarExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Lumen style", Description = "Switch between Crystal, Balanced, and Frosted Lumen presets", Section = "Appearance & Visuals", Keywords = "lumen style, crystal, pure crystal, balanced, frosted, glass preset, Lumen, blur, refraction, clarity, sheen, adaptive legibility", TargetElement = TransportBarExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto-hide in Streaming", Description = "Automatically hide playback controls when navigating movies, TV shows, and streaming", Section = "Appearance & Visuals", Keywords = "streaming, auto hide transport bar, hide transport bar in streaming, transport bar, bottom bar, streaming bar, movies, tv shows, youtube, twitch", TargetElement = TransportBarExpander });

        _allSearchItems.Add(new SettingSearchItem { Title = "Show open files button on home page", Description = "Display quick file picker button on the Home screen", Section = "Appearance & Visuals", Keywords = "open files, browse, home page button, picker button, show button, home browse", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Open files button position", Description = "Choose corner position for the open files button on Home", Section = "Appearance & Visuals", Keywords = "open files corner, position, top right, top left, button position, home button, bottom right, bottom left", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Poster & video card layout", Description = "Choose vertical portrait posters (2:3) or widescreen landscape backdrops (16:9)", Section = "Appearance & Visuals", Keywords = "card layout, card orientation, poster, portrait, landscape, widescreen, 2:3, 16:9, home cards", TargetElement = AppearanceSection });

        // 5. Streaming & Region
        _allSearchItems.Add(new SettingSearchItem { Title = "Use Location for Region", Description = "Use Windows location services to automatically detect the streaming region", Section = "Streaming & Region", Keywords = "location, region, streaming, gps, country, detect region, auto region, automatic region, streaming region, geolocation", TargetElement = StreamingSection });

        // 6. Media Library & Files
        _allSearchItems.Add(new SettingSearchItem { Title = "Library folders", Description = "Add or remove local folders to include in your media library", Section = "Media Library & Files", Keywords = "library, folders, scan, folder, add, music, videos, directory, path, watch folder, media folders, remove folder", TargetElement = LibrarySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Automatic library scan on launch", Description = "Automatically check for new media files on startup", Section = "Media Library & Files", Keywords = "scan, refresh, update, library, startup scan, background scan, auto scan", TargetElement = LibrarySection });

        // 7. AI Features
        _allSearchItems.Add(new SettingSearchItem { Title = "AI provider configuration", Description = "Configure Google Gemini cloud API key or local Ollama model connection", Section = "AI Features", Keywords = "ai provider, provider, gemini, ollama, configuration, api key, local ai", TargetElement = AiProviderExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Google Gemini API Key", Description = "Configure direct cloud API key for Google Gemini generative AI", Section = "AI Features", Keywords = "gemini, api key, google gemini, cloud ai, llm key, token, gemini 2.5 flash, generative ai, api, cloud", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Test AI Pipeline Connection", Description = "Ping configured local Ollama or cloud Gemini AI provider to verify latency", Section = "AI Features", Keywords = "test ai, test connection, ping ollama, check gemini, ai latency, model test, verify ai, diagnostics, status, health", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Enable lyrics translation", Description = "Automatically translate synced lyrics on Now Playing using AI", Section = "AI Features", Keywords = "ai lyrics, translation, translate, song lyrics, multilingual, synced lyrics, realtime lyrics", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Translation target language", Description = "Select language for AI lyrics and subtitle translation", Section = "AI Features", Keywords = "target language, language, hindi, spanish, french, german, japanese, chinese, russian, italian, english, korean", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Use Local AI (Ollama)", Description = "Process AI tasks locally on-device for privacy and offline use", Section = "AI Features", Keywords = "ollama, local ai, privacy, offline, on-device, llm, phi, llama, mistral, deepseek", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Ollama Model Name", Description = "Specify the installed Ollama model for AI features", Section = "AI Features", Keywords = "model name, llama3, mistral, gemma, phi3, deepseek, qwen, local model, prompt", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Enable semantic search", Description = "Natural language search in your music and video libraries", Section = "AI Features", Keywords = "semantic search, natural language, ai search, query, smart search, vector, embeddings", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "AI Equalizer Matcher", Description = "Automatically match EQ presets to track genre and acoustics", Section = "AI Features", Keywords = "ai equalizer, eq matcher, smart eq, auto eq, sound profile, genre detection, acoustic tuning", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Voice Clarity Enhancer", Description = "Real-time vocal spectral emphasis for clearer spoken dialogue", Section = "AI Features", Keywords = "voice clarity, dialogue boost, spoken voice, dialogue clarity, speech enhancement, vocal booster, vocals", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Dynamic Volume Leveler (Night Mode)", Description = "Level loud explosions and boost quiet dialogue for night viewing", Section = "AI Features", Keywords = "night mode, volume leveler, dynamic range, quiet dialogue, loud explosions, late night, compression, drc, limiter", TargetElement = AiSection });

        // 8. Privacy & History
        _allSearchItems.Add(new SettingSearchItem { Title = "App lock (Windows Hello / PIN)", Description = "Require Windows Hello biometric recognition or Windows PIN to unlock Lumière", Section = "Privacy & History", Keywords = "app lock, lock, windows hello, pin, biometric, face recognition, fingerprint, password, security, lock app, privacy, authentication, protect, secure", TargetElement = PrivacySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Lock when minimized", Description = "Automatically lock Lumière and pause playback when minimized to protect your media", Section = "Privacy & History", Keywords = "minimize lock, lock on minimize, background lock, auto lock, pause on lock, privacy", TargetElement = PrivacySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Clear data", Description = "Clear search history or recent files", Section = "Privacy & History", Keywords = "clear, delete, reset history, wipe cache, clear recent, remove history, purge data", TargetElement = PrivacySection });

        // 9. Accessibility
        _allSearchItems.Add(new SettingSearchItem { Title = "High contrast mode", Description = "Increase contrast between UI elements for better legibility", Section = "Accessibility", Keywords = "high contrast, contrast, accessibility, black, white, yellow, visibility, legible, vision", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Text scale", Description = "Increase text size proportionally throughout the application", Section = "Accessibility", Keywords = "text scale, font size, zoom, text size, large text, magnification, 100%, 150%, 200%, scale", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Color blind mode", Description = "Color filters and semantic status palettes for Protanopia, Deuteranopia, and Tritanopia", Section = "Accessibility", Keywords = "color blind, protanopia, deuteranopia, tritanopia, daltonism, color vision deficiency, palette, filter", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Screen reader optimization", Description = "Optimize UI automation peer labels for Narrator & NVDA", Section = "Accessibility", Keywords = "screen reader, narrator, jaws, nvda, accessibility, aria, automation, speech, voice", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Focus indicator thickness", Description = "Adjust thickness of focus rectangle borders around controls", Section = "Accessibility", Keywords = "focus indicator, focus border, keyboard focus, outline, thickness, 1px, 2px, 3px, 4px, 5px, border", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Subtitles style", Description = "Select Windows subtitle appearance style preset or configure in Windows Settings", Section = "Accessibility", Keywords = "subtitles, subtitle styles, captions, closed captions, white on black, yellow on blue, large text, small caps, videos, cc, subtitle settings", TargetElement = SubtitlesStyleCard });
        _allSearchItems.Add(new SettingSearchItem { Title = "Captions always on", Description = "Automatically enable captions for all media playback", Section = "Accessibility", Keywords = "captions, closed captions, cc, always on, subtitles, forced captions, deaf, hard of hearing", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Visual notifications for sound", Description = "Flash a visual indicator bar when audio cues play", Section = "Accessibility", Keywords = "visual notifications, sound cues, flash, indicator, audio indicator, deaf, alert flash", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Keyboard navigation highlight", Description = "Show prominent high-visibility focus borders during keyboard navigation", Section = "Accessibility", Keywords = "keyboard navigation, highlight, orange focus, tab navigation, arrows, hotkey focus", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Larger click targets", Description = "Increase touch/click target sizing on buttons and controls to 44px+", Section = "Accessibility", Keywords = "larger click targets, touch, touch friendly, 44px, large buttons, big icons, motor accessibility", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Reduce motion", Description = "Disable animations and smooth visual transitions throughout app", Section = "Accessibility", Keywords = "reduce motion, disable animations, smooth transitions, vestibular, motion sickness, instant", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto-read controls", Description = "Announce UI control labels when focused by keyboard or mouse", Section = "Accessibility", Keywords = "auto read, announce, speak, voice over, control labels, focused item, narrator helper", TargetElement = AccessibilitySection });

        // 10. Keyboard Shortcuts
        _allSearchItems.Add(new SettingSearchItem { Title = "Available keyboard shortcuts", Description = "View all 21 keyboard shortcuts for playback, seeking, volume, library, and fullscreen", Section = "Keyboard Shortcuts", Keywords = "keyboard, shortcuts, hotkeys, space, arrows, media keys, f, m, j, l, ctrl+f, ctrl+p, ctrl+i, ctrl+r, ctrl+a, delete, hotkey table, available keyboard shortcuts", TargetElement = ShortcutsSection });

        // 11. Reset & About
        _allSearchItems.Add(new SettingSearchItem { Title = "Reset settings", Description = "Clear caches or reset all Lumière player preferences to factory defaults", Section = "Reset & About", Keywords = "reset, restore, clear, default, factory reset, wipe preferences, reset settings", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Check for updates", Description = "Check online for new Lumière Media Player versions", Section = "Reset & About", Keywords = "update, version, release, new version, check for updates, upgrade, github, download, release notes, cancel", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Update channel", Description = "Switch between Stable releases and Beta pre-releases", Section = "Reset & About", Keywords = "update channel, channel, stable, beta, pre-release, prerelease, insiders, branch", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Check for updates automatically", Description = "Periodically check for new releases in the background", Section = "Reset & About", Keywords = "auto update, automatic updates, background updates, update check", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Supported formats", Description = "View audio, video, and subtitle extensions recognized by Lumière", Section = "Reset & About", Keywords = "formats, extensions, mp4, mkv, mp3, flac, alac, opus, wav, aac, m4a, avi, webm, hevc, av1, srt, vtt, ass, m3u8", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "API Data Attribution", Description = "Metadata, lyrics, sports, location, and AI data providers", Section = "Reset & About", Keywords = "tmdb, watchmode, api, attribution, itunes, deezer, musicbrainz, lrclib, discogs, genius, listenbrainz, espn, openstreetmap, nominatim, gemini, credits, terms", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "About Lumière Media Player", Description = "Version info, clipboard copy, Store rating link, offline licenses, and repository links", Section = "Reset & About", Keywords = "about, version, copy version, update, license, mit, lgpl, bsd, author, developer, credits, build number, rate", TargetElement = AboutSection });
    }

    private int _searchRevision = 0;

    private async void OnSettingsSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        try
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                var query = sender.Text?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(query))
                {
                    sender.ItemsSource = null;
                    return;
                }

                int currentRevision = System.Threading.Interlocked.Increment(ref _searchRevision);
                var scoredResults = RankSettingsSearchMatches(query);
                var localResults = new System.Collections.ObjectModel.ObservableCollection<SettingSearchItem>(scoredResults);

                if (currentRevision != _searchRevision) return;

                // Second pass: background AI search for better semantic matching (debounced & guarded)
                if (AppServices.Settings.Current.AiSemanticSearchEnabled && query.Length >= 3)
                {
                    sender.ItemsSource = localResults.Count > 0 ? localResults : null;
                    await Task.Delay(350);
                    if (currentRevision != _searchRevision) return;

                    var aiResults = await LumiereMediaPlayer.Services.AiAssistantService.SemanticSearchSettingsAsync(query, _allSearchItems);
                    if (currentRevision == _searchRevision)
                    {
                        DispatcherQueue?.TryEnqueue(() =>
                        {
                            if (currentRevision != _searchRevision) return;
                            if (aiResults != null && aiResults.Count > 0)
                            {
                                foreach (var item in aiResults)
                                {
                                    if (!localResults.Contains(item))
                                    {
                                        localResults.Add(item);
                                    }
                                }
                            }
                            if (localResults.Count == 0 && query.Length >= 2)
                            {
                                localResults.Add(CreateNoMatchSearchItem(query));
                            }
                            sender.ItemsSource = localResults;
                        });
                    }
                    return;
                }

                if (localResults.Count == 0 && query.Length >= 2)
                {
                    localResults.Add(CreateNoMatchSearchItem(query));
                }
                sender.ItemsSource = localResults;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
        }
    }

    private List<SettingSearchItem> RankSettingsSearchMatches(string query)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _allSearchItems
            .Select(item =>
            {
                int score = 0;
                if (string.Equals(item.Title, query, StringComparison.OrdinalIgnoreCase)) score += 300;
                if (ContainsIgnoreCase(item.Title, query)) score += 100;
                if (ContainsIgnoreCase(item.Keywords, query)) score += 60;
                if (ContainsIgnoreCase(item.Description, query)) score += 40;
                if (ContainsIgnoreCase(item.Section, query)) score += 30;

                int matchedTerms = 0;
                foreach (var term in terms)
                {
                    bool termMatched = false;
                    if (ContainsIgnoreCase(item.Title, term)) { score += 25; termMatched = true; }
                    if (ContainsIgnoreCase(item.Keywords, term)) { score += 15; termMatched = true; }
                    if (ContainsIgnoreCase(item.Description, term)) { score += 10; termMatched = true; }
                    if (ContainsIgnoreCase(item.Section, term)) { score += 5; termMatched = true; }
                    if (termMatched) matchedTerms++;
                }

                if (matchedTerms == terms.Length) score += 50;
                return new { Item = item, Score = score, MatchedTerms = matchedTerms };
            })
            .Where(x => x.Score > 0 && x.MatchedTerms > 0)
            .OrderByDescending(x => x.Score)
            .Select(x => x.Item)
            .ToList();
    }

    private static SettingSearchItem CreateNoMatchSearchItem(string query) => new()
    {
        Title = "No matching settings found",
        Description = $"No settings matched \"{query}\"",
        Section = "Search",
        IsPlaceholder = true
    };

    private static bool ContainsIgnoreCase(string source, string query)
    {
        return source.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnSearchKeyboardAcceleratorInvoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender,
        Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (SettingsSearchBox != null)
        {
            SettingsSearchBox.Focus(FocusState.Keyboard);
            args.Handled = true;
        }
    }

    private void OnSettingsSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SettingSearchItem item)
        {
            sender.Text = item.IsPlaceholder ? string.Empty : item.Title;
        }
    }

    private void HookSearchVisualLifecycle()
    {
        _isSearchPageLoaded = true;
        if (_isSearchAppearanceHooked)
            return;

        _isSearchAppearanceHooked = true;
        Unloaded -= OnSettingsSearchHostUnloaded;
        Unloaded += OnSettingsSearchHostUnloaded;

        if (App.MainWindowInstance != null)
        {
            App.MainWindowInstance.Activated -= OnMainWindowActivatedForHelloRefresh;
            App.MainWindowInstance.Activated += OnMainWindowActivatedForHelloRefresh;
        }
        if (ViewModel != null)
            ViewModel.PropertyChanged += OnSettingsViewModelAppearanceChanged;

        if (SettingsSearchBox != null)
        {
            _searchTextChangedCallbackToken = SettingsSearchBox.RegisterPropertyChangedCallback(
                Microsoft.UI.Xaml.Controls.AutoSuggestBox.TextProperty,
                OnSettingsSearchTextDependencyChanged);
        }
    }

    private void OnSettingsSearchHostUnloaded(object sender, RoutedEventArgs e)
    {
        _isSearchPageLoaded = false;
        _isSearchFocused = false;
        _isSearchPointerOver = false;
        _searchEnterAnimVersion++;

        _highlightCts?.Cancel();
        _highlightCts?.Dispose();
        _highlightCts = null;
        RestoreHighlightedCard();

        _searchEnterStoryboard?.Stop();
        _searchEnterStoryboard = null;
        _searchStateStoryboard?.Stop();
        _searchStateStoryboard = null;

        if (_isSearchAppearanceHooked)
        {
            _isSearchAppearanceHooked = false;
            Unloaded -= OnSettingsSearchHostUnloaded;
            if (App.MainWindowInstance != null)
                App.MainWindowInstance.Activated -= OnMainWindowActivatedForHelloRefresh;
            if (ViewModel != null)
                ViewModel.PropertyChanged -= OnSettingsViewModelAppearanceChanged;

            if (SettingsSearchBox != null && _searchTextChangedCallbackToken != 0)
            {
                SettingsSearchBox.UnregisterPropertyChangedCallback(
                    Microsoft.UI.Xaml.Controls.AutoSuggestBox.TextProperty,
                    _searchTextChangedCallbackToken);
                _searchTextChangedCallbackToken = 0;
            }
        }
    }

    private void OnSettingsViewModelAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName.Contains("Theme", StringComparison.Ordinal) ||
            e.PropertyName.Contains("Backdrop", StringComparison.Ordinal) ||
            e.PropertyName.Contains("Accent", StringComparison.Ordinal))
        {
            DispatcherQueue?.TryEnqueue(() => ApplySearchBoxVisualState(animate: false));
        }
    }

    private void OnSettingsSearchTextDependencyChanged(
        Microsoft.UI.Xaml.DependencyObject sender,
        Microsoft.UI.Xaml.DependencyProperty dp)
    {
        ApplySearchBoxVisualState(animate: true);
    }

    private void OnSettingsSearchGotFocus(object sender, RoutedEventArgs e)
    {
        _isSearchFocused = true;
        ApplySearchBoxVisualState(animate: true);
    }

    private void OnSettingsSearchLostFocus(object sender, RoutedEventArgs e)
    {
        _isSearchFocused = IsSearchBoxFocusWithin();
        ApplySearchBoxVisualState(animate: true);
    }

    private void OnSettingsSearchPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _isSearchPointerOver = true;
        ApplySearchBoxVisualState(animate: true);
    }

    private void OnSettingsSearchPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _isSearchPointerOver = false;
        ApplySearchBoxVisualState(animate: true);
    }

    private void OnSettingsSearchActualThemeChanged(Microsoft.UI.Xaml.FrameworkElement sender, object args)
    {
        ApplySearchBoxVisualState(animate: false);
    }

    private void OnSettingsSearchPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            TriggerSearchIconEnterAnimation();
        }
    }

    private bool IsSearchBoxFocusWithin()
    {
        if (SettingsSearchBox?.XamlRoot == null)
            return false;

        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(SettingsSearchBox.XamlRoot)
            as Microsoft.UI.Xaml.DependencyObject;

        while (focused != null)
        {
            if (ReferenceEquals(focused, SettingsSearchBox))
                return true;

            focused = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(focused);
        }

        return false;
    }

    private bool IsSearchBoxDarkTheme()
    {
        var theme = SettingsSearchBox?.ActualTheme ?? ActualTheme;
        if (theme == Microsoft.UI.Xaml.ElementTheme.Default)
            theme = Helpers.ThemeHelper.GetEffectiveElementTheme();

        return theme != Microsoft.UI.Xaml.ElementTheme.Light;
    }

    private double GetTargetSearchHaloOpacity()
    {
        var hasQuery = !string.IsNullOrWhiteSpace(SettingsSearchBox?.Text);
        var isDark = IsSearchBoxDarkTheme();
        if (_isSearchFocused)
            return isDark ? 0.30 : 0.22;
        if (hasQuery)
            return isDark ? 0.16 : 0.12;
        return 0.0;
    }

    private Microsoft.UI.Xaml.Media.Brush? ResolveSearchThemeBrush(string key, bool isDark)
    {
        bool isHighContrast = Services.Theme.SystemAccentProvider.IsHighContrastEnabled || AppServices.Settings?.Current?.HighContrastMode == true;
        if (!isHighContrast &&
            App.MainWindowContent?.Resources is { } winResources &&
            winResources.TryGetValue(key, out var scopedVal) &&
            scopedVal is Microsoft.UI.Xaml.Media.Brush scopedBrush)
        {
            return scopedBrush;
        }

        var appResources = Microsoft.UI.Xaml.Application.Current?.Resources;
        if (appResources != null)
        {
            var themeKey = isHighContrast ? "HighContrast" : (isDark ? "Dark" : "Light");
            if (appResources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj) &&
                dictObj is Microsoft.UI.Xaml.ResourceDictionary themeDict &&
                themeDict.TryGetValue(key, out var themedVal) &&
                themedVal is Microsoft.UI.Xaml.Media.Brush themedBrush)
            {
                return themedBrush;
            }

            if (appResources.TryGetValue(key, out var appVal) && appVal is Microsoft.UI.Xaml.Media.Brush appBrush)
                return appBrush;
        }

        if (Resources.TryGetValue(key, out var pageVal) && pageVal is Microsoft.UI.Xaml.Media.Brush pageBrush)
            return pageBrush;

        return null;
    }

    private void ApplySearchBoxVisualState(bool animate)
    {
        if (SettingsSearchBox == null || SettingsSearchActiveRing == null ||
            SettingsSearchFocusHalo == null || SettingsSearchIdleRing == null)
        {
            return;
        }

        var isDark = IsSearchBoxDarkTheme();
        var hasQuery = !string.IsNullOrWhiteSpace(SettingsSearchBox.Text);
        var reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !Helpers.ThemeHelper.IsAnimationEnabled;

        var accentBrush = ResolveSearchThemeBrush("AccentFillColorDefaultBrush", isDark);
        if (accentBrush != null)
        {
            SettingsSearchActiveRing.Stroke = accentBrush;
            SettingsSearchFocusHalo.Stroke = accentBrush;
        }

        var idleBrush = ResolveSearchThemeBrush("ControlStrongStrokeColorDefaultBrush", isDark)
                     ?? ResolveSearchThemeBrush("ControlStrokeColorDefaultBrush", isDark);
        if (idleBrush != null)
            SettingsSearchIdleRing.Stroke = idleBrush;

        double targetActiveOpacity;
        double targetIdleOpacity;
        double targetActiveThickness;
        var targetHaloOpacity = GetTargetSearchHaloOpacity();
        bool emphasizeIcon;

        if (_isSearchFocused)
        {
            targetActiveOpacity = 1.0;
            targetIdleOpacity = 0.0;
            targetActiveThickness = 2.0;
            emphasizeIcon = true;
        }
        else if (hasQuery)
        {
            targetActiveOpacity = _isSearchPointerOver ? 0.78 : 0.58;
            targetIdleOpacity = 0.0;
            targetActiveThickness = 1.5;
            emphasizeIcon = true;
        }
        else if (_isSearchPointerOver)
        {
            targetActiveOpacity = 0.45;
            targetIdleOpacity = 0.45;
            targetActiveThickness = 1.25;
            emphasizeIcon = true;
        }
        else
        {
            targetActiveOpacity = 0.0;
            targetIdleOpacity = 0.75;
            targetActiveThickness = 1.5;
            emphasizeIcon = false;
        }

        SettingsSearchActiveRing.StrokeThickness = targetActiveThickness;

        if (SettingsSearchAnimatedIcon != null)
        {
            var secondaryBrush = ResolveSearchThemeBrush("TextFillColorSecondaryBrush", isDark);
            if (emphasizeIcon && accentBrush != null)
                SettingsSearchAnimatedIcon.Foreground = accentBrush;
            else if (secondaryBrush != null)
                SettingsSearchAnimatedIcon.Foreground = secondaryBrush;

            var iconState = emphasizeIcon ? "PointerOver" : "Normal";
            Microsoft.UI.Xaml.Controls.AnimatedIcon.SetState(SettingsSearchAnimatedIcon, iconState);
        }

        _searchStateStoryboard?.Stop();
        _searchStateStoryboard = null;

        if (!animate || reduceMotion || !_isSearchPageLoaded)
        {
            SettingsSearchActiveRing.Opacity = targetActiveOpacity;
            SettingsSearchFocusHalo.Opacity = targetHaloOpacity;
            SettingsSearchIdleRing.Opacity = targetIdleOpacity;
            return;
        }

        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var duration = new Microsoft.UI.Xaml.Duration(TimeSpan.FromMilliseconds(160));
        var easing = new Microsoft.UI.Xaml.Media.Animation.CubicEase
        {
            EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
        };

        var activeAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = targetActiveOpacity,
            Duration = duration,
            EasingFunction = easing
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(activeAnim, SettingsSearchActiveRing);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(activeAnim, "Opacity");

        var haloAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = targetHaloOpacity,
            Duration = duration,
            EasingFunction = easing
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(haloAnim, SettingsSearchFocusHalo);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(haloAnim, "Opacity");

        var idleAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            To = targetIdleOpacity,
            Duration = duration,
            EasingFunction = easing
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(idleAnim, SettingsSearchIdleRing);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(idleAnim, "Opacity");

        storyboard.Children.Add(activeAnim);
        storyboard.Children.Add(haloAnim);
        storyboard.Children.Add(idleAnim);

        _searchStateStoryboard = storyboard;
        storyboard.Begin();
    }

    private static void AddSearchIconKeyFrame(
        Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames timeline,
        int milliseconds,
        double value)
    {
        timeline.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
        {
            KeyTime = Microsoft.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
            Value = value,
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
            }
        });
    }

    private void TriggerSearchIconEnterAnimation()
    {
        if (SettingsSearchAnimatedIcon == null)
            return;

        var now = Environment.TickCount64;
        if (now - _lastSearchEnterAnimTickMs < 150)
            return;

        _lastSearchEnterAnimTickMs = now;
        var version = ++_searchEnterAnimVersion;
        var reduceMotion = AppServices.Settings?.Current?.ReduceMotion == true || !Helpers.ThemeHelper.IsAnimationEnabled;

        Microsoft.UI.Xaml.Controls.AnimatedIcon.SetState(SettingsSearchAnimatedIcon, "Pressed");

        if (!reduceMotion && SettingsSearchIconTransform != null)
        {
            _highlightCts?.Cancel();
            _highlightCts?.Dispose();
            _highlightCts = null;
            RestoreHighlightedCard();

            _searchEnterStoryboard?.Stop();

            var scaleXAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            var scaleYAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            var rotateAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();

            AddSearchIconKeyFrame(scaleXAnim, 0, SettingsSearchIconTransform.ScaleX);
            AddSearchIconKeyFrame(scaleXAnim, 75, 0.80);
            AddSearchIconKeyFrame(scaleXAnim, 180, 1.24);
            AddSearchIconKeyFrame(scaleXAnim, 300, 1.0);

            AddSearchIconKeyFrame(scaleYAnim, 0, SettingsSearchIconTransform.ScaleY);
            AddSearchIconKeyFrame(scaleYAnim, 75, 0.80);
            AddSearchIconKeyFrame(scaleYAnim, 180, 1.24);
            AddSearchIconKeyFrame(scaleYAnim, 300, 1.0);

            AddSearchIconKeyFrame(rotateAnim, 0, SettingsSearchIconTransform.Rotation);
            AddSearchIconKeyFrame(rotateAnim, 75, -12.0);
            AddSearchIconKeyFrame(rotateAnim, 180, 12.0);
            AddSearchIconKeyFrame(rotateAnim, 300, 0.0);

            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(scaleXAnim, SettingsSearchIconTransform);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(scaleXAnim, "ScaleX");

            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(scaleYAnim, SettingsSearchIconTransform);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(scaleYAnim, "ScaleY");

            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(rotateAnim, SettingsSearchIconTransform);
            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(rotateAnim, "Rotation");

            var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            storyboard.Children.Add(scaleXAnim);
            storyboard.Children.Add(scaleYAnim);
            storyboard.Children.Add(rotateAnim);

            if (SettingsSearchFocusHalo != null)
            {
                var settleHalo = GetTargetSearchHaloOpacity();
                var peakHalo = Math.Min(0.50, Math.Max(0.36, settleHalo + 0.16));
                var haloAnim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
                AddSearchIconKeyFrame(haloAnim, 0, SettingsSearchFocusHalo.Opacity);
                AddSearchIconKeyFrame(haloAnim, 90, peakHalo);
                AddSearchIconKeyFrame(haloAnim, 300, settleHalo);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(haloAnim, SettingsSearchFocusHalo);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(haloAnim, "Opacity");
                storyboard.Children.Add(haloAnim);
            }

            _searchEnterStoryboard = storyboard;
            storyboard.Begin();
        }

        _ = ResetSearchIconPressedStateAsync(version);
    }

    private async Task ResetSearchIconPressedStateAsync(int version)
    {
        await Task.Delay(210);
        if (!_isSearchPageLoaded || _searchEnterAnimVersion != version || SettingsSearchAnimatedIcon == null)
            return;

        var hasQuery = !string.IsNullOrWhiteSpace(SettingsSearchBox?.Text);
        var settledState = (_isSearchFocused || _isSearchPointerOver || hasQuery) ? "PointerOver" : "Normal";
        Microsoft.UI.Xaml.Controls.AnimatedIcon.SetState(SettingsSearchAnimatedIcon, settledState);
    }

    private void OnSettingsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        TriggerSearchIconEnterAnimation();
        SettingSearchItem? itemToNavigate = null;

        if (args.ChosenSuggestion is SettingSearchItem item)
        {
            if (item.IsPlaceholder)
            {
                sender.Text = string.Empty;
                sender.ItemsSource = null;
                return;
            }
            itemToNavigate = item;
        }
        else if (!string.IsNullOrWhiteSpace(args.QueryText))
        {
            var query = args.QueryText.Trim();
            itemToNavigate = RankSettingsSearchMatches(query).FirstOrDefault();
            if (itemToNavigate == null)
            {
                sender.ItemsSource = new[] { CreateNoMatchSearchItem(query) };
                sender.IsSuggestionListOpen = true;
                return;
            }
        }

        if (itemToNavigate != null)
        {
            sender.Text = itemToNavigate.Title;
            _ = NavigateToSearchItem(itemToNavigate);
        }
    }

    private async Task NavigateToSearchItem(SettingSearchItem item)
    {
        try
        {
            if (item.IsPlaceholder || PageScrollViewer == null) return;

            if (item.TargetElement is Expander targetExpander && !targetExpander.IsExpanded)
            {
                targetExpander.IsExpanded = true;
                UpdateLayout();
            }
            else if (item.TargetElement is FrameworkElement te)
            {
                ExpandAncestorExpanders(te);
            }

            FrameworkElement? target = FindCardByTitle(item.Title) ?? item.TargetElement as FrameworkElement;
            if (target == null) return;

            await ScrollAndHighlightCard(target);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
        }
    }

    private FrameworkElement? FindCardByTitle(string title)
    {
        if (PageContent == null || string.IsNullOrWhiteSpace(title)) return null;
        return FindCardByTitleRecursive(PageContent, title.Trim());
    }

    private FrameworkElement? FindCardByTitleRecursive(DependencyObject parent, string title)
    {
        if (parent == null) return null;
        try
        {
            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is TextBlock tb)
                {
                    var text = tb.Text?.Trim();
                    if (!string.IsNullOrEmpty(text) &&
                        (string.Equals(text, title, StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith(title, StringComparison.OrdinalIgnoreCase) ||
                         title.StartsWith(text, StringComparison.OrdinalIgnoreCase)))
                    {
                        // Traverse upwards to find the enclosing SettingsCard Border or Expander
                        var current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(tb);
                        while (current != null && current != PageContent)
                        {
                            if ((current is Border b && b != PageContent) || current is Expander)
                            {
                                return (FrameworkElement)current;
                            }
                            current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current);
                        }
                        return tb;
                    }
                }

                var found = FindCardByTitleRecursive(child, title);
                if (found != null) return found;
            }
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        return null;
    }

    private void OnSettingsHeaderPointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (SettingsHeaderAnimatedIcon != null)
        {
            Microsoft.UI.Xaml.Controls.AnimatedIcon.SetState(SettingsHeaderAnimatedIcon, "PointerOver");
        }
    }

    private void OnSettingsHeaderPointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (SettingsHeaderAnimatedIcon != null)
        {
            Microsoft.UI.Xaml.Controls.AnimatedIcon.SetState(SettingsHeaderAnimatedIcon, "Normal");
        }
    }

    private void OnSavePresetFlyoutOpened(object sender, object e)
    {
        if (PresetNameTextBox != null)
        {
            PresetNameTextBox.Text = string.Empty;
            PresetNameTextBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnPresetNameTextBoxKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            OnSavePresetClick(sender, e);
            e.Handled = true;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.HasReleaseNotes && XamlRoot != null)
            {
                var contentPanel = new ScrollViewer
                {
                    MaxHeight = 320,
                    Content = new TextBlock
                    {
                        Text = ViewModel.ReleaseNotes,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    }
                };

                string versionLabel = string.IsNullOrWhiteSpace(ViewModel.LatestVersion)
                    ? "the latest version"
                    : $"Lumière v{ViewModel.LatestVersion}";

                var dialog = new ContentDialog
                {
                    Title = $"Install {versionLabel}?",
                    Content = contentPanel,
                    PrimaryButtonText = "Download & install",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                };

                var choice = await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
                if (choice != ContentDialogResult.Primary)
                {
                    return;
                }
            }

            await ViewModel.InstallUpdateCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnInstallUpdateClick error: {ex.Message}");
        }
    }

    private async void OnShowReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (XamlRoot == null || !ViewModel.HasReleaseNotes) return;
            var dialog = new ContentDialog
            {
                Title = string.IsNullOrWhiteSpace(ViewModel.LatestVersion)
                    ? "Release notes"
                    : $"What's new in v{ViewModel.LatestVersion}",
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = new TextBlock
                    {
                        Text = ViewModel.ReleaseNotes,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    }
                },
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            };
            await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnShowReleaseNotesClick error: {ex.Message}");
        }
    }

    private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var shellChrome = App.Services?.GetService(typeof(IShellChromeService)) as IShellChromeService;
            var notifications = App.Services?.GetService(typeof(IShellNotificationService)) as IShellNotificationService;
            var hwnd = shellChrome?.WindowHandle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero) return;

            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop,
                SuggestedFileName = $"Lumiere-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("ZIP archive", [".zip"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            if (ExportDiagnosticsButton != null) ExportDiagnosticsButton.IsEnabled = false;
            try
            {
                var service = App.Services?.GetService(typeof(Services.Diagnostics.DiagnosticsBundleService)) as Services.Diagnostics.DiagnosticsBundleService
                    ?? new Services.Diagnostics.DiagnosticsBundleService(AppServices.Settings);
                string version = Services.UpdateService.GetCurrentPackageDisplayVersion();
                await service.ExportBundleAsync(file.Path, version);
                notifications?.ShowBottomToast("Diagnostics exported", file.Name);
            }
            finally
            {
                if (ExportDiagnosticsButton != null) ExportDiagnosticsButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
            var notifications = App.Services?.GetService(typeof(IShellNotificationService)) as IShellNotificationService;
            notifications?.ShowBottomToast("Export failed", ex.Message, "\ue783");
        }
    }

    private void OnCopyVersionInfoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string info = $"{ViewModel.AppVersionDisplay} • Windows ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}) • {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
            pkg.SetText(info);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            App.MainWindowInstance?.ShowBottomToast("Version info copied", info);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnCopyVersionInfoClick error: {ex.Message}");
        }
    }

    private async void OnShowOpenSourceLicensesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (XamlRoot == null) return;
            string licenseText = await Task.Run(() =>
            {
                try
                {
                    string path = System.IO.Path.Combine(AppContext.BaseDirectory, "LICENSE");
                    if (System.IO.File.Exists(path))
                    {
                        return System.IO.File.ReadAllText(path);
                    }
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
                return "Lumière Media Player License — see https://github.com/trailblazer-99/Lumiere/blob/main/LICENSE";
            });

            string fullNotices =
                "=== Third-Party Libraries ===\n" +
                "• CommunityToolkit.Mvvm (MIT License)\n" +
                "• Microsoft.Extensions.DependencyInjection & Logging (MIT License)\n" +
                "• Microsoft.Graphics.Win2D (MIT License)\n" +
                "• Microsoft.WindowsAppSDK (MIT License)\n" +
                "• NVorbis (MIT License)\n" +
                "• Concentus & Concentus.OggFile (BSD-3-Clause License)\n" +
                "• TagLibSharp (LGPL-2.1 License)\n\n" +
                "=== Lumière License ===\n\n" +
                licenseText;

            var dialog = new ContentDialog
            {
                Title = "Open source licenses",
                Content = new ScrollViewer
                {
                    MaxHeight = 400,
                    Content = new TextBlock
                    {
                        Text = fullNotices,
                        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    }
                },
                CloseButtonText = "Close",
                XamlRoot = XamlRoot
            };
            await MediaFlyoutHelper.ShowDialogSafeAsync(dialog);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnShowOpenSourceLicensesClick error: {ex.Message}");
        }
    }

    private void OnSavePresetClick(object sender, RoutedEventArgs e)
    {
        var name = PresetNameTextBox?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            ViewModel.SaveCurrentAsPreset(name);
            if (PresetNameTextBox != null)
            {
                PresetNameTextBox.Text = string.Empty;
            }
            SavePresetFlyout?.Hide();
        }
    }
}

public sealed class SettingSearchItem
{
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Section { get; init; } = "";
    public string Keywords { get; init; } = "";
    public UIElement? TargetElement { get; init; }
    public bool IsPlaceholder { get; init; }
    public string Subtitle => IsPlaceholder ? Description : $"{Section} • {Description}";

    public override string ToString() => Title;
}

