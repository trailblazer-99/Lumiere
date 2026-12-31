using System;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Controls;

public sealed partial class TransportBar
{
    private void OnMoreMenuOpening(object sender, object e)
    {
        if (MoreIcon != null)
        {
            CancelIconDecayAnimation(MoreIcon);
            MoreIcon.Foreground = IsActiveFullscreenVideo
                ? ThemeHelper.GetFullscreenWhiteBrush()
                : GetAccentForegroundBrush();
        }
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }
        EnsureSubmenuTransparencyListeners();

        bool hasMedia = CurrentTrack != null;
        bool isVideo = hasMedia && CurrentTrack!.IsVideo;

        if (MenuPropertiesItem != null) MenuPropertiesItem.IsEnabled = hasMedia;
        if (MenuEqualiserItem != null) MenuEqualiserItem.IsEnabled = hasMedia;
        if (MenuSpeedSubItem != null)
        {
            MenuSpeedSubItem.IsEnabled = hasMedia;
            try
            {
                double currentRate = AppServices.Playback.MediaPlayer.PlaybackRate;
                foreach (var subItem in MenuSpeedSubItem.Items)
                {
                    if (subItem is ToggleMenuFlyoutItem toggle && toggle.Tag is string s &&
                        double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double rate))
                    {
                        toggle.IsChecked = Math.Abs(rate - currentRate) < 0.05;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (MenuSleepTimerSubItem != null) MenuSleepTimerSubItem.IsEnabled = hasMedia;
        if (MenuCastItem != null) MenuCastItem.IsEnabled = hasMedia;

        if (MenuClipchampItem != null)
        {
            MenuClipchampItem.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            MenuClipchampItem.IsEnabled = isVideo;
        }

        if (MenuVideoSettingsSubItem != null)
        {
            MenuVideoSettingsSubItem.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            MenuVideoSettingsSubItem.IsEnabled = isVideo;
        }

        if (isVideo)
        {
            OnAspectRatioMenuOpening(sender, e);
            OnZoomMenuOpening(sender, e);
        }

        OnAudioDevicesMenuOpening(sender, e);
        UpdateSleepTimerMenuChecks();

        var targetFlyout = sender as MenuFlyout ?? MoreButton?.Flyout as MenuFlyout ?? MoreMenuFlyout;
        FlyoutHelper.ProcessSubMenuItems(targetFlyout?.Items);
        ApplyDarkThemeToMenuFlyout(targetFlyout);
        ApplyMenuFlyoutPresenterTheming(targetFlyout);
    }

    private void OnMoreMenuOpened(object sender, object e)
    {
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        var targetMf = sender as MenuFlyout ?? MoreButton?.Flyout as MenuFlyout ?? MoreMenuFlyout;
        if (IsActiveFullscreenVideo)
        {
            TraverseAndStyleMenuFlyout(targetMf);
            ThemeHelper.StartFullscreenPopupWatcher();
            ThemeHelper.ProcessFullscreenPopups();
        }
        else
        {
            ThemeHelper.ProcessFullscreenPopups();
        }
    }

    private void OnAspectRatioMenuOpening(object sender, object e)
    {
        MenuAspectRatioItem.Items.Clear();
        var current = AppServices.PlaybackViewModel.SelectedAspectRatio;

        foreach (AspectRatioOption option in Enum.GetValues(typeof(AspectRatioOption)))
        {
            string label = option switch
            {
                AspectRatioOption.Auto => "Auto",
                AspectRatioOption.Ratio16x9 => "16:9",
                AspectRatioOption.Ratio4x3 => "4:3",
                AspectRatioOption.Ratio21x9 => "21:9",
                AspectRatioOption.Fill => "Fill",
                _ => option.ToString()
            };

            var item = new ToggleMenuFlyoutItem
            {
                Text = label,
                IsChecked = current == option
            };

            item.Click += (_, _) =>
            {
                AppServices.PlaybackViewModel.SelectedAspectRatio = option;
            };

            MenuAspectRatioItem.Items.Add(item);
        }
        ApplyDarkThemeToMenuItem(MenuAspectRatioItem);
    }

    private void OnZoomMenuOpening(object sender, object e)
    {
        MenuZoomItem.Items.Clear();
        var current = AppServices.PlaybackViewModel.VideoStretch;

        var options = new[]
        {
            (Stretch.Uniform, "Fit"),
            (Stretch.Fill, "Fill"),
            (Stretch.UniformToFill, "Zoom"),
            (Stretch.None, "Original")
        };

        foreach (var option in options)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = option.Item2,
                IsChecked = current == option.Item1
            };

            item.Click += (_, _) =>
            {
                AppServices.PlaybackViewModel.VideoStretch = option.Item1;
            };

            MenuZoomItem.Items.Add(item);
        }
        ApplyDarkThemeToMenuItem(MenuZoomItem);
    }

    private void OnSubtitlesMenuOpening(object sender, object e)
    {
        if (SubtitlesIcon != null)
        {
            CancelIconDecayAnimation(SubtitlesIcon);
            SubtitlesIcon.Foreground = IsActiveFullscreenVideo
                ? ThemeHelper.GetFullscreenWhiteBrush()
                : GetAccentForegroundBrush();
        }
        try
        {
            App.MainWindowInstance?.TvEpisodeQueueOverlay?.Hide();
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        if (SubtitlesMenuFlyout == null) return;

        if (IsActiveFullscreenVideo)
        {
            ThemeHelper.StartFullscreenPopupWatcher();
        }

        SubtitlesMenuFlyout.Items.Clear();

        var playback = AppServices.PlaybackViewModel.Session;
        int activeIndex = playback.GetActiveSubtitleTrackIndex();

        var offItem = new ToggleMenuFlyoutItem
        {
            Text = "Off",
            IsChecked = activeIndex < 0
        };
        offItem.Click += (_, _) =>
        {
            SetExclusiveToggleCheck(SubtitlesMenuFlyout.Items, offItem);
            playback.SetSubtitleTrack(-1);
        };
        SubtitlesMenuFlyout.Items.Add(offItem);

        if (playback.MediaPlayer.Source is MediaPlaybackItem playbackItem)
        {
            var tracks = playbackItem.TimedMetadataTracks;

            for (int i = 0; i < tracks.Count; i++)
            {
                int index = i;
                var track = tracks[i];
                var name = MediaTrackFormatHelper.FormatSubtitleTrack(track, i);

                var trackItem = new ToggleMenuFlyoutItem
                {
                    Text = name,
                    IsChecked = (i == activeIndex)
                };

                trackItem.Click += (_, _) =>
                {
                    SetExclusiveToggleCheck(SubtitlesMenuFlyout.Items, trackItem);
                    playback.SetSubtitleTrack(index);
                };

                SubtitlesMenuFlyout.Items.Add(trackItem);
            }

            // Discover and display external sidecar subtitles
            string? currentPath = AppServices.PlaybackViewModel.CurrentTrack?.SourcePath;
            var externalSubs = MediaTrackFormatHelper.GetSidecarSubtitleFiles(currentPath);
            if (externalSubs.Count > 0)
            {
                SubtitlesMenuFlyout.Items.Add(new MenuFlyoutSeparator());
                var headerItem = new MenuFlyoutItem { Text = "External Subtitles", IsEnabled = false };
                SubtitlesMenuFlyout.Items.Add(headerItem);

                foreach (var extSub in externalSubs)
                {
                    var extItem = new MenuFlyoutItem
                    {
                        Text = extSub.DisplayName
                    };
                    extItem.Click += async (_, _) =>
                    {
                        try
                        {
                            var fileStream = System.IO.File.OpenRead(extSub.FilePath);
                            var subStream = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(fileStream);
                            string videoStem = System.IO.Path.GetFileNameWithoutExtension(currentPath ?? string.Empty);
                            string subStem = System.IO.Path.GetFileNameWithoutExtension(extSub.FilePath);
                            string lang = Services.Playback.PlaybackChapterService.InferSubtitleLanguage(subStem, videoStem);
                            await Services.Playback.PlaybackChapterService.LoadAndActivateExternalSubtitleAsync(
                                playbackItem,
                                subStream,
                                fileStream,
                                System.IO.Path.GetFileName(extSub.FilePath),
                                lang,
                                playback.SetSubtitleTrack);
                        }
                        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                    };
                    SubtitlesMenuFlyout.Items.Add(extItem);
                }
            }
        }

        SubtitlesMenuFlyout.Items.Add(new MenuFlyoutSeparator());

        var chooseFileItem = new MenuFlyoutItem
        {
            Text = "Choose subtitle file"
        };
        chooseFileItem.Click += async (_, _) =>
        {
            try
            {
                await PickAndLoadSubtitleFileAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[TransportBar] PickAndLoadSubtitleFileAsync error: {ex.Message}");
            }
        };
        SubtitlesMenuFlyout.Items.Add(chooseFileItem);

        // Subtitle Delay adjustment submenu
        var delaySubItem = new MenuFlyoutSubItem
        {
            Text = $"Subtitle delay: {(int)(playback.SubtitleDelaySeconds * 1000)} ms"
        };
        var minus500 = new MenuFlyoutItem { Text = "-500 ms" };
        minus500.Click += (_, _) => playback.AdjustSubtitleDelay(-0.5);
        delaySubItem.Items.Add(minus500);

        var minus250 = new MenuFlyoutItem { Text = "-250 ms" };
        minus250.Click += (_, _) => playback.AdjustSubtitleDelay(-0.25);
        delaySubItem.Items.Add(minus250);

        var resetDelay = new MenuFlyoutItem { Text = "Reset (0 ms)" };
        resetDelay.Click += (_, _) => playback.AdjustSubtitleDelay(-playback.SubtitleDelaySeconds);
        delaySubItem.Items.Add(resetDelay);

        var plus250 = new MenuFlyoutItem { Text = "+250 ms" };
        plus250.Click += (_, _) => playback.AdjustSubtitleDelay(0.25);
        delaySubItem.Items.Add(plus250);

        var plus500 = new MenuFlyoutItem { Text = "+500 ms" };
        plus500.Click += (_, _) => playback.AdjustSubtitleDelay(0.5);
        delaySubItem.Items.Add(plus500);

        FlyoutHelper.MakeSubMenuFast(delaySubItem);
        delaySubItem.PointerEntered += OnSubItemPointerEntered;
        SubtitlesMenuFlyout.Items.Add(delaySubItem);

        var stylesSubItem = new MenuFlyoutSubItem
        {
            Text = "Subtitles styles"
        };
        FlyoutHelper.MakeSubMenuFast(stylesSubItem);
        stylesSubItem.PointerEntered += OnSubItemPointerEntered;

        var captionThemes = WindowsCaptionHelper.GetWindowsCaptionThemes();
        foreach (var theme in captionThemes)
        {
            var themeItem = new ToggleMenuFlyoutItem
            {
                Text = theme.Name,
                IsChecked = theme.IsSelected
            };
            string themeId = theme.Id;
            themeItem.Click += (_, _) =>
            {
                SetExclusiveToggleCheck(stylesSubItem.Items, themeItem);
                WindowsCaptionHelper.SetWindowsCaptionTheme(themeId);
            };
            stylesSubItem.Items.Add(themeItem);
        }

        stylesSubItem.Items.Add(new MenuFlyoutSeparator());

        var settingsItem = new MenuFlyoutItem
        {
            Text = "Subtitles settings"
        };
        settingsItem.Click += (_, _) =>
        {
            NavigateToSubtitlesSettings();
        };
        stylesSubItem.Items.Add(settingsItem);

        SubtitlesMenuFlyout.Items.Add(stylesSubItem);
        ApplyDarkThemeToMenuFlyout(SubtitlesMenuFlyout);
        ApplyMenuFlyoutPresenterTheming(SubtitlesMenuFlyout);
    }

    private void OnSubtitlesMenuOpened(object sender, object e)
    {
        if (IsActiveFullscreenVideo)
        {
            TraverseAndStyleMenuFlyout(SubtitlesMenuFlyout);
            ThemeHelper.StartFullscreenPopupWatcher();
            ThemeHelper.ProcessFullscreenPopups();
        }
        else
        {
            ThemeHelper.ProcessFullscreenPopups();
        }
    }

    private async Task PickAndLoadSubtitleFileAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker
            {
                ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.VideosLibrary
            };
            picker.FileTypeFilter.Add(".srt");
            picker.FileTypeFilter.Add(".vtt");
            picker.FileTypeFilter.Add(".ass");
            picker.FileTypeFilter.Add(".ssa");
            picker.FileTypeFilter.Add(".sub");

            FilePickerHelper.Initialize(picker);

            var file = await picker.PickSingleFileAsync();
            if (file != null)
            {
                var playback = AppServices.PlaybackViewModel.Session;
                if (playback.MediaPlayer.Source is MediaPlaybackItem playbackItem)
                {
                    var subStream = await file.OpenReadAsync();
                    string lang = Services.Playback.PlaybackChapterService.InferSubtitleLanguage(
                        System.IO.Path.GetFileNameWithoutExtension(file.Name),
                        System.IO.Path.GetFileNameWithoutExtension(AppServices.PlaybackViewModel.CurrentTrack?.SourcePath ?? string.Empty));
                    await Services.Playback.PlaybackChapterService.LoadAndActivateExternalSubtitleAsync(
                        playbackItem,
                        subStream,
                        extraDisposable: null,
                        file.Name,
                        lang,
                        playback.SetSubtitleTrack);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TransportBar] PickAndLoadSubtitleFileAsync error: {ex.Message}");
        }
    }

    private void NavigateToSubtitlesSettings()
    {
        try
        {
            if (App.MainWindowInstance is MainWindow mainWindow)
            {
                mainWindow.NavigateToSettingsPage("Subtitles");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TransportBar] NavigateToSubtitlesSettings error: {ex.Message}");
        }
    }

    private void UpdateSleepTimerMenuChecks()
    {
        try
        {
            var settings = AppServices.Settings.Current;
            SleepOffItem.IsChecked = settings.SleepTimerMinutes == 0 && !settings.SleepAtEndOfTrack;
            Sleep15Item.IsChecked = settings.SleepTimerMinutes == 15;
            Sleep30Item.IsChecked = settings.SleepTimerMinutes == 30;
            Sleep60Item.IsChecked = settings.SleepTimerMinutes == 60;
            SleepEndItem.IsChecked = settings.SleepAtEndOfTrack;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
    }

    private void OnSleepTimerItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item && item.Tag is string tagStr)
        {
            var session = AppServices.PlaybackViewModel.Session;
            if (tagStr == "end")
            {
                session.StartSleepTimer(0, true);
            }
            else if (int.TryParse(tagStr, out int mins))
            {
                session.StartSleepTimer(mins, false);
            }
            UpdateSleepTimerMenuChecks();
        }
    }
}
