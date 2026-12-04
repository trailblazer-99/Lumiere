using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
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

    public SettingsPage()
    {
        InitializeComponent();
        AppIconHelper.RegisterBrandIcon(SettingsBrandIcon);
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        this.SizeChanged += OnPageSizeChanged;
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private bool? _isCompactLayout;

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0 || PageContent == null) return;

        bool isCompact = width < 720.0;
        if (_isCompactLayout == isCompact) return;
        _isCompactLayout = isCompact;

        PageContent.Margin = isCompact ? new Thickness(16, 0, 16, 24) : new Thickness(32, 0, 32, 24);
        PageContent.Spacing = isCompact ? 16 : 24;
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        AppIconHelper.ApplyCurrentIcon(SettingsBrandIcon);
        AppIconHelper.RegisterBrandIcon(SettingsBrandIcon);
        ViewModel.Appearance.SyncLiquidGlassFromSettings();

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

    private async void OnOpenWindowsCaptionsSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await WindowsCaptionHelper.OpenWindowsCaptionSettings();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnOpenWindowsCaptionsSettingsClick error: {ex.Message}");
        }
    }

    private async void OnOpenWindowsSignInSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:signinoptions"));
        }
        catch { }
    }

    public async Task ScrollAndHighlightCard(FrameworkElement target)
    {
        try
        {
            if (PageScrollViewer == null || target == null || !target.IsLoaded || target.XamlRoot == null || PageScrollViewer.XamlRoot == null) return;

            var transform = target.TransformToVisual(PageScrollViewer);
            var point = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
            double currentOffset = PageScrollViewer.VerticalOffset;
            double targetOffset = Math.Max(0, currentOffset + point.Y - 90);

            PageScrollViewer.ChangeView(null, targetOffset, null, false);

            if (target is Border borderCard)
            {
                var originalBorder = borderCard.BorderBrush;
                var originalThickness = borderCard.BorderThickness;
                var originalBackground = borderCard.Background;

                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush");
                var accentColor = accentBrush is Microsoft.UI.Xaml.Media.SolidColorBrush scb
                    ? scb.Color
                    : Windows.UI.Color.FromArgb(255, 255, 140, 0);

                var glowBackground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(40, accentColor.R, accentColor.G, accentColor.B));

                borderCard.BorderBrush = accentBrush;
                borderCard.BorderThickness = new Thickness(2);
                borderCard.Background = glowBackground;

                await Task.Delay(2000);

                borderCard.BorderBrush = originalBorder;
                borderCard.BorderThickness = originalThickness;
                borderCard.Background = originalBackground;
            }
        }
        catch { }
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
            Helpers.ComboBoxHelper.ApplyBackdropToVisualTree(this);
            var effectiveTheme = Helpers.ThemeHelper.GetEffectiveElementTheme();
            var activeBackdrop = AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica;
            Services.Theme.WindowBackdropManager.ApplyActiveSurfaceStyling(this, activeBackdrop, effectiveTheme);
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

        // 2. Audio & Output
        _allSearchItems.Add(new SettingSearchItem { Title = "Equalizer preset", Description = "Adjust 10-band frequency levels and audio EQ presets", Section = "Audio & Output", Keywords = "equalizer, eq, graphic eq, 10 band, bands, frequency, preset, rock, pop, jazz, classical, acoustic, flat", TargetElement = AudioSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Default startup volume", Description = "Set the starting volume level for new sessions", Section = "Audio & Output", Keywords = "volume, loudness, sound level, initial volume, default startup volume, percentage, master", TargetElement = AudioSection });

        // 3. Video
        _allSearchItems.Add(new SettingSearchItem { Title = "HDR mode", Description = "Configure Auto, Forced, or SDR mode for HDR10 & streaming-only displays", Section = "Video", Keywords = "hdr, high dynamic range, auto, force, color, 10bit, bt2020, dci, dual gpu, streaming", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto brightness boost in HDR", Description = "Automatically boost monitor or laptop brightness to 100% when HDR playback starts, and restore when finished", Section = "Video", Keywords = "brightness, auto, hdr, boost, luminance, monitor, screen, 100%", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Tone-mapping mode", Description = "Choose ACES, Reinhard, or Hable tone-mapping operator", Section = "Video", Keywords = "tonemap, tone mapping, aces, reinhard, hable, luminance, bright", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Real-time HDR decoding", Description = "Direct GPU decoding and MPO shared-surface rendering", Section = "Video", Keywords = "decode, realtime, latency, gpu, hardware, mpo, dual gpu", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Show HDR badge on player", Description = "Display HDR10 badge indicator during playback", Section = "Video", Keywords = "badge, overlay, indicator, status, hdr10, hlg, dolby vision", TargetElement = VideoSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Hardware acceleration", Description = "Use GPU video decoding (DXVA2, D3D11VA, NVDEC)", Section = "Video", Keywords = "gpu, decode, acceleration, dxva, nvdec, vce, intel", TargetElement = VideoSection });

        // 4. Appearance & Visuals
        _allSearchItems.Add(new SettingSearchItem { Title = "App theme", Description = "Switch between Dark, Light, or System default theme", Section = "Appearance & Visuals", Keywords = "theme, dark, light, system, mode, color, appearance, style, dark mode, light mode", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Backdrop type", Description = "Change window material (Mica, Mica Alt, Acrylic, Solid, Fluent, Cinematic Adaptive, Backdrop Studio, Glassy)", Section = "Appearance & Visuals", Keywords = "backdrop, mica, mica alt, acrylic, solid, fluent, cinematic adaptive, backdrop studio, glassy, liquid glass, refraction, blur, transparency, glass, material, window background", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Backdrop Studio settings", Description = "Customize Window shell base, Navigation rail, Content surface, and Playback transport bar independently", Section = "Appearance & Visuals", Keywords = "backdrop studio, studio settings, window shell base, navigation rail, content surface, playback transport bar, mica alt tint, frosted acrylic, match window, solid layer, modular", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Accent color", Description = "Sync with System Theme (Windows accent color) or choose a color (Orange, Purple, Blue, Teal, Red, Pink, Custom)", Section = "Appearance & Visuals", Keywords = "accent, color, tint, orange, purple, blue, teal, red, pink, custom color, system default, system theme, windows accent color", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Playback transport bar", Description = "Configure playback controls bar visibility, fullscreen scheme, and streaming auto-hide", Section = "Appearance & Visuals", Keywords = "transport bar, show transport bar, hide transport bar, player bar, bottom bar, playback bar, mini bar, toggle transport bar, transport", TargetElement = TransportBarExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Fullscreen controls scheme", Description = "Choose Acrylic, Transparent, or Glassy fullscreen scheme and tune blur, refraction, pass-through clarity, and sheen", Section = "Appearance & Visuals", Keywords = "fullscreen scheme, fullscreen controls, acrylic, transparent, glassy, liquid glass, refraction, blur strength, refraction strength, pass through, pass-through clarity, specular sheen, fullscreen menu, transport controls", TargetElement = TransportBarExpander });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto-hide transport bar in Streaming", Description = "Automatically hide playback controls when navigating movies, TV shows, and streaming", Section = "Appearance & Visuals", Keywords = "streaming, auto hide transport bar, hide transport bar in streaming, transport bar, bottom bar, streaming bar, movies, tv shows, youtube, twitch", TargetElement = TransportBarExpander });

        _allSearchItems.Add(new SettingSearchItem { Title = "Show open files button on home page", Description = "Display quick file picker button on the Home screen", Section = "Appearance & Visuals", Keywords = "open files, browse, home page button, picker button, show button, home browse", TargetElement = AppearanceSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Open files button position", Description = "Choose corner position for the open files button on Home", Section = "Appearance & Visuals", Keywords = "open files corner, position, top right, top left, button position, home button, bottom right, bottom left", TargetElement = AppearanceSection });

        // 5. Streaming & Region
        _allSearchItems.Add(new SettingSearchItem { Title = "Use Location for Region", Description = "Use Windows location services to automatically detect the streaming region", Section = "Streaming & Region", Keywords = "location, region, streaming, gps, country, detect region, auto region, automatic region, streaming region, geolocation", TargetElement = StreamingSection });

        // 6. Media Library & Files
        _allSearchItems.Add(new SettingSearchItem { Title = "Library folders", Description = "Add or remove local folders to include in your media library", Section = "Media Library & Files", Keywords = "library, folders, scan, folder, add, music, videos, directory, path, watch folder, media folders, remove folder", TargetElement = LibrarySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Automatic library scan on launch", Description = "Automatically check for new media files on startup", Section = "Media Library & Files", Keywords = "scan, refresh, update, library, startup scan, background scan, auto scan", TargetElement = LibrarySection });

        // 6. AI Features
        _allSearchItems.Add(new SettingSearchItem { Title = "Google Gemini API Key", Description = "Configure direct cloud API key for Google Gemini generative AI", Section = "AI Features", Keywords = "gemini, api key, google gemini, cloud ai, llm key, token, gemini 2.0 flash, generative ai, api, cloud", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Test AI Pipeline Connection", Description = "Ping configured local Ollama or cloud Gemini AI provider to verify latency", Section = "AI Features", Keywords = "test ai, test connection, ping ollama, check gemini, ai latency, model test, verify ai, diagnostics, status, health", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Enable lyrics translation", Description = "Automatically translate synced lyrics using AI", Section = "AI Features", Keywords = "ai lyrics, translation, translate, song lyrics, multilingual, synced lyrics, realtime lyrics", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Translation target language", Description = "Select language for AI lyrics and subtitle translation", Section = "AI Features", Keywords = "target language, language, english, spanish, french, german, japanese, chinese, hindi, korean, italian, russian", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Use Local AI (Ollama)", Description = "Process AI tasks locally on-device for privacy and offline use", Section = "AI Features", Keywords = "ollama, local ai, privacy, offline, on-device, llm, phi, llama, mistral, deepseek", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Ollama Model Name", Description = "Specify the installed Ollama model for AI features", Section = "AI Features", Keywords = "model name, llama3, mistral, gemma, phi3, deepseek, qwen, local model, prompt", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Enable semantic search", Description = "Natural language search in your music and video libraries", Section = "AI Features", Keywords = "semantic search, natural language, ai search, query, smart search, vector, embeddings", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "AI Equalizer Matcher", Description = "Automatically match EQ presets to track genre and acoustics", Section = "AI Features", Keywords = "ai equalizer, eq matcher, smart eq, auto eq, sound profile, genre detection, acoustic tuning", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Voice Clarity Enhancer", Description = "Hardware-accelerated dialogue boost for clearer vocals", Section = "AI Features", Keywords = "voice clarity, dialogue boost, spoken voice, dialogue clarity, speech enhancement, vocal booster, vocals", TargetElement = AiSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Dynamic Volume Leveler (Night Mode)", Description = "Level loud explosions and boost quiet dialogue for night viewing", Section = "AI Features", Keywords = "night mode, volume leveler, dynamic range, quiet dialogue, loud explosions, late night, compression, drc", TargetElement = AiSection });

        // 7. Privacy & History
        _allSearchItems.Add(new SettingSearchItem { Title = "App lock (Windows Hello / PIN)", Description = "Require Windows Hello biometric recognition or Windows PIN to unlock Lumière", Section = "Privacy & History", Keywords = "app lock, lock, windows hello, pin, biometric, face recognition, fingerprint, password, security, lock app, privacy, authentication, protect, secure", TargetElement = PrivacySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Lock when minimized", Description = "Automatically lock Lumière and pause playback when minimized to protect your media", Section = "Privacy & History", Keywords = "minimize lock, lock on minimize, background lock, auto lock, pause on lock, privacy", TargetElement = PrivacySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Clear data", Description = "Clear search history or recent files", Section = "Privacy & History", Keywords = "clear, delete, reset history, wipe cache, clear recent, remove history, purge data", TargetElement = PrivacySection });

        // 8. Accessibility
        _allSearchItems.Add(new SettingSearchItem { Title = "High contrast mode", Description = "Increase contrast between UI elements for better legibility", Section = "Accessibility", Keywords = "high contrast, contrast, accessibility, black, white, yellow, visibility, legible, vision", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Text scale", Description = "Increase text size proportionally throughout the application", Section = "Accessibility", Keywords = "text scale, font size, zoom, text size, large text, magnification, 100%, 150%, 200%, scale", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Color blind mode", Description = "Color filters for Protanopia, Deuteranopia, and Tritanopia", Section = "Accessibility", Keywords = "color blind, protanopia, deuteranopia, tritanopia, daltonism, color vision deficiency, palette", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Screen reader optimization", Description = "Optimize UI automation peer labels for Narrator & NVDA", Section = "Accessibility", Keywords = "screen reader, narrator, jaws, nvda, accessibility, aria, automation, speech, voice", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Focus indicator thickness", Description = "Adjust thickness of focus rectangle borders around controls", Section = "Accessibility", Keywords = "focus indicator, focus border, keyboard focus, outline, thickness, 1px, 2px, 3px, 4px, 5px, border", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Subtitles style", Description = "Select Windows subtitle appearance style preset or configure in Windows Settings", Section = "Accessibility", Keywords = "subtitles, subtitle styles, captions, closed captions, white on black, yellow on blue, large text, small caps, videos, cc, subtitle settings", TargetElement = SubtitlesStyleCard });
        _allSearchItems.Add(new SettingSearchItem { Title = "Captions always on", Description = "Automatically enable captions for all media playback", Section = "Accessibility", Keywords = "captions, closed captions, cc, always on, subtitles, forced captions, deaf, hard of hearing", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Visual notifications for sound", Description = "Flash visual indicators when audio cues play", Section = "Accessibility", Keywords = "visual notifications, sound cues, flash, screen flash, audio indicator, deaf, alert flash", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Keyboard navigation highlight", Description = "Show prominent high-visibility focus borders during keyboard navigation", Section = "Accessibility", Keywords = "keyboard navigation, highlight, orange focus, tab navigation, arrows, hotkey focus", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Larger click targets", Description = "Increase touch/click target sizing on buttons and controls to 44px+", Section = "Accessibility", Keywords = "larger click targets, touch, touch friendly, 44px, large buttons, big icons, motor accessibility", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Reduce motion", Description = "Disable animations and smooth visual transitions throughout app", Section = "Accessibility", Keywords = "reduce motion, disable animations, smooth transitions, vestibular, motion sickness, instant", TargetElement = AccessibilitySection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Auto-read controls", Description = "Announce UI control labels when focused by keyboard or mouse", Section = "Accessibility", Keywords = "auto read, announce, speak, voice over, control labels, focused item, narrator helper", TargetElement = AccessibilitySection });

        // 9. Keyboard Shortcuts
        _allSearchItems.Add(new SettingSearchItem { Title = "Available keyboard shortcuts", Description = "View keyboard controls for playback, seeking, volume, and fullscreen", Section = "Keyboard Shortcuts", Keywords = "keyboard, shortcuts, hotkeys, space, arrows, media keys, f, m, j, l, hotkey table, available keyboard shortcuts", TargetElement = ShortcutsSection });

        // 10. Reset & About
        _allSearchItems.Add(new SettingSearchItem { Title = "Check for updates", Description = "Check online for new Lumière Media Player versions", Section = "Reset & About", Keywords = "update, version, release, new version, check for updates, upgrade, github, download", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Reset settings", Description = "Restore all Lumière player preferences to factory defaults", Section = "Reset & About", Keywords = "reset, restore, clear, default, factory reset, wipe preferences, reset settings", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "Supported formats", Description = "View audio and video file extensions recognized by Lumière", Section = "Reset & About", Keywords = "formats, extensions, mp4, mkv, mp3, flac, wav, aac, m4a, avi, webm, hevc, av1", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "API Data Attribution", Description = "Metadata and streaming availability provided by TMDB & Watchmode", Section = "Reset & About", Keywords = "tmdb, watchmode, api, attribution, license, credits, terms", TargetElement = AboutSection });
        _allSearchItems.Add(new SettingSearchItem { Title = "About Lumière Media Player", Description = "Version info, license, and system hardware specifications", Section = "Reset & About", Keywords = "about, version, update, license, author, developer, credits, build number", TargetElement = AboutSection });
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

                var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                // Score-based search ranking
                var scoredResults = _allSearchItems
                    .Select(item =>
                    {
                        int score = 0;

                        // Exact phrase matches (highest priority)
                        if (ContainsIgnoreCase(item.Title, query)) score += 100;
                        if (ContainsIgnoreCase(item.Keywords, query)) score += 60;
                        if (ContainsIgnoreCase(item.Description, query)) score += 40;
                        if (ContainsIgnoreCase(item.Section, query)) score += 30;

                        // Per-term matches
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

                        // Bonus for matching all terms
                        if (matchedTerms == terms.Length) score += 50;

                        return new { Item = item, Score = score, MatchedTerms = matchedTerms };
                    })
                    .Where(x => x.Score > 0 && x.MatchedTerms > 0)
                    .OrderByDescending(x => x.Score)
                    .Select(x => x.Item)
                    .ToList();

                var localResults = new System.Collections.ObjectModel.ObservableCollection<SettingSearchItem>(scoredResults);

                if (currentRevision != _searchRevision) return;
                sender.ItemsSource = localResults;

                // Second pass: background AI search for better semantic matching (debounced & guarded)
                if (AppServices.Settings.Current.AiSemanticSearchEnabled && query.Length >= 3)
                {
                    await Task.Delay(350);
                    if (currentRevision != _searchRevision) return;

                    var aiResults = await LumiereMediaPlayer.Services.AiAssistantService.SemanticSearchSettingsAsync(query, _allSearchItems);
                    if (currentRevision == _searchRevision && aiResults != null && aiResults.Count > 0)
                    {
                        DispatcherQueue?.TryEnqueue(() =>
                        {
                            if (currentRevision == _searchRevision)
                            {
                                foreach (var item in aiResults)
                                {
                                    if (!localResults.Contains(item))
                                    {
                                        localResults.Add(item);
                                    }
                                }
                            }
                        });
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error: {ex.Message}");
        }
    }

    private static bool ContainsIgnoreCase(string source, string query)
    {
        return source.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnSettingsSearchSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is SettingSearchItem item)
        {
            sender.Text = item.Title;
            _ = NavigateToSearchItem(item);
        }
    }

    private void OnSettingsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        SettingSearchItem? itemToNavigate = null;

        if (args.ChosenSuggestion is SettingSearchItem item)
        {
            itemToNavigate = item;
        }
        else if (!string.IsNullOrWhiteSpace(args.QueryText))
        {
            var query = args.QueryText.Trim();
            itemToNavigate = _allSearchItems.FirstOrDefault(i =>
                string.Equals(i.Title, query, StringComparison.OrdinalIgnoreCase) ||
                ContainsIgnoreCase(i.Title, query) ||
                ContainsIgnoreCase(i.Keywords, query));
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
            if (PageScrollViewer == null) return;

            FrameworkElement? target = FindCardByTitle(item.Title) ?? item.TargetElement as FrameworkElement;
            if (target == null || !target.IsLoaded || target.XamlRoot == null || PageScrollViewer.XamlRoot == null) return;

            // Calculate position of target element relative to PageScrollViewer
            var transform = target.TransformToVisual(PageScrollViewer);
            var point = transform.TransformPoint(new Windows.Foundation.Point(0, 0));

            // Center the specific card nicely in viewport (offset by ~90px from top)
            double currentOffset = PageScrollViewer.VerticalOffset;
            double targetOffset = Math.Max(0, currentOffset + point.Y - 90);

            PageScrollViewer.ChangeView(null, targetOffset, null, false);

            // Highlight ONLY this specific setting card with accent border & background glow
            if (target is Border borderCard)
            {
                var originalBorder = borderCard.BorderBrush;
                var originalThickness = borderCard.BorderThickness;
                var originalBackground = borderCard.Background;

                var accentBrush = ThemeResourceHelper.GetThemeBrush("AccentFillColorDefaultBrush");
                var accentColor = accentBrush is Microsoft.UI.Xaml.Media.SolidColorBrush scb
                    ? scb.Color
                    : Windows.UI.Color.FromArgb(255, 255, 140, 0);

                var glowBackground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(40, accentColor.R, accentColor.G, accentColor.B));

                borderCard.BorderBrush = accentBrush;
                borderCard.BorderThickness = new Thickness(2);
                borderCard.Background = glowBackground;

                // Keep highlight on ONLY this exact card for 2 seconds then smoothly restore
                await Task.Delay(2000);

                borderCard.BorderBrush = originalBorder;
                borderCard.BorderThickness = originalThickness;
                borderCard.Background = originalBackground;
            }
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
        catch { }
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
    public string Subtitle => $"{Section} • {Description}";

    public override string ToString() => Title;
}

