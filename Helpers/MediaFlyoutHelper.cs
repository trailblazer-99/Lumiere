using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LumiereMediaPlayer.Helpers;

public static class MediaFlyoutHelper
{
    public static MenuFlyout CreateMediaFlyout(MediaItem item, FrameworkElement? targetElement = null, Action? onRemoved = null)
    {
        var flyout = new MenuFlyout();
        FlyoutHelper.SetFollowBackdrop(flyout, true);

        if (Application.Current?.Resources?.TryGetValue("CinematicMenuFlyoutPresenterStyle", out var styleObj) == true && styleObj is Style cinematicStyle)
        {
            flyout.MenuFlyoutPresenterStyle = cinematicStyle;
        }

        flyout.Opening += (s, e) =>
        {
            ThemeHelper.ApplySystemBackdropToFlyout(flyout);
            ThemeHelper.ApplyDarkThemeToMenuFlyout(flyout);
            ThemeHelper.UpdateFlyoutPresenterInstance(flyout);
        };

        flyout.Opened += (s, e) =>
        {
            ThemeHelper.UpdateFlyoutPresenterInstance(flyout);
        };

        // 1. Play
        var playItem = new MenuFlyoutItem
        {
            Text = "Play",
            Icon = new FontIcon { Glyph = "\uE768" }
        };
        playItem.Click += (s, e) =>
        {
            AppServices.PlaybackViewModel.PlayTrack(item);
        };
        flyout.Items.Add(playItem);

        // 2. Play Next
        var playNextItem = new MenuFlyoutItem
        {
            Text = "Play next",
            Icon = new FontIcon { Glyph = "\uE898" }
        };
        playNextItem.Click += (s, e) =>
        {
            AppServices.PlaybackViewModel.PlayNext(item);
        };
        flyout.Items.Add(playNextItem);

        // 3. Add to Queue
        var addToQueueItem = new MenuFlyoutItem
        {
            Text = "Add to queue",
            Icon = new FontIcon { Glyph = "\uE8E5" }
        };
        addToQueueItem.Click += (s, e) =>
        {
            AppServices.PlaybackViewModel.Enqueue(item);
        };
        flyout.Items.Add(addToQueueItem);

        // 4. Add to Playlist (Submenu)
        var playlistSubMenu = new MenuFlyoutSubItem
        {
            Text = "Add to playlist",
            Icon = new FontIcon { Glyph = "\uE8F4" }
        };
        FlyoutHelper.MakeSubMenuFast(playlistSubMenu);

        var playlists = MediaLibraryService.Playlists;
        if (playlists.Count > 0)
        {
            foreach (var playlist in playlists)
            {
                var plItem = new MenuFlyoutItem
                {
                    Text = playlist.Name,
                    Icon = new FontIcon { Glyph = "\uE93C" }
                };
                var targetPl = playlist;
                plItem.Click += async (s, e) =>
                {
                    try
                    {
                        await MediaLibraryService.AddTracksToPlaylistAsync(targetPl.Id, new[] { item });
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[MediaFlyoutHelper] AddToPlaylist error: {ex.Message}");
                    }
                };
                playlistSubMenu.Items.Add(plItem);
            }
            playlistSubMenu.Items.Add(new MenuFlyoutSeparator());
        }

        var newPlaylistItem = new MenuFlyoutItem
        {
            Text = "New playlist...",
            Icon = new FontIcon { Glyph = "\uE710" }
        };
        newPlaylistItem.Click += async (s, e) =>
        {
            try
            {
                await ShowNewPlaylistDialogAsync(new[] { item }, targetElement?.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MediaFlyoutHelper] NewPlaylist error: {ex.Message}");
            }
        };
        playlistSubMenu.Items.Add(newPlaylistItem);
        flyout.Items.Add(playlistSubMenu);

        // 5. Toggle Favorite
        var favoriteItem = new MenuFlyoutItem
        {
            Text = item.IsFavorite ? "Remove from favorites" : "Add to favorites",
            Icon = new FontIcon
            {
                Glyph = item.IsFavorite ? "\uEB52" : "\uEB51",
                Foreground = item.IsFavorite
                    ? (ThemeResourceHelper.GetThemeBrush("FavoriteIconBrush") ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 59, 92)))
                    : (ThemeResourceHelper.GetThemeBrush("TextFillColorPrimaryBrush") ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White))
            }
        };
        favoriteItem.Click += (s, e) =>
        {
            item.IsFavorite = !item.IsFavorite;
            Services.MediaLibraryService.RequestDebouncedSave();
            Services.MediaLibraryService.NotifyLibraryChanged();
        };
        flyout.Items.Add(favoriteItem);

        // 6. Select / Deselect
        var selectItem = new MenuFlyoutItem
        {
            Text = item.IsSelected ? "Deselect" : "Select",
            Icon = new FontIcon { Glyph = "\uE762" }
        };
        selectItem.Click += (s, e) =>
        {
            item.IsSelected = !item.IsSelected;
            onRemoved?.Invoke();
        };
        flyout.Items.Add(selectItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 6. Show in File Explorer
        if (!string.IsNullOrEmpty(item.SourcePath))
        {
            var explorerItem = new MenuFlyoutItem
            {
                Text = "Open file location",
                Icon = new FontIcon { Glyph = "\uEC50" }
            };
            explorerItem.Click += (s, e) =>
            {
                OpenFileLocation(item.SourcePath);
            };
            flyout.Items.Add(explorerItem);
        }

        // 7. Properties
        var propsItem = new MenuFlyoutItem
        {
            Text = "Properties",
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        propsItem.Click += async (s, e) =>
        {
            try
            {
                await ShowPropertiesDialogAsync(item, targetElement?.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MediaFlyoutHelper] ShowProperties error: {ex.Message}");
            }
        };
        flyout.Items.Add(propsItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 8. Delete / Remove
        var removeItem = new MenuFlyoutItem
        {
            Text = "Remove",
            Icon = new FontIcon
            {
                Glyph = "\uE74D",
                Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush") ?? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 77, 77))
            }
        };
        removeItem.Click += async (s, e) =>
        {
            try
            {
                var xamlRoot = targetElement?.XamlRoot ?? App.MainWindowContent?.XamlRoot;
                bool confirmed = await ConfirmDestructiveAsync(
                    xamlRoot,
                    "Remove item?",
                    $"Remove \"{item.Title}\" from your library and recently played history? The file on disk will not be deleted.");
                if (!confirmed) return;

                await MediaLibraryService.RemoveTrackAsync(item);
                await AppServices.History.RemoveFromHistoryAsync(item);
                onRemoved?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MediaFlyoutHelper] Remove error: {ex.Message}");
            }
        };
        flyout.Items.Add(removeItem);

        return flyout;
    }

    public static void OpenFileLocation(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true
                });
            }
            else if (Directory.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OpenFileLocation] Error: {ex.Message}");
        }
    }

    public static async Task<bool> ShowNewPlaylistDialogAsync(IEnumerable<MediaItem> items, XamlRoot? xamlRoot)
    {
        if (xamlRoot == null) return false;
        var list = items.ToList();

        var inputTextBox = new TextBox
        {
            PlaceholderText = "Playlist Name",
            Text = "My Playlist"
        };

        var descTextBox = new TextBox
        {
            PlaceholderText = "Description (optional)",
            Margin = new Thickness(0, 10, 0, 0)
        };

        var errorText = new TextBlock
        {
            Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush")
                ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 77, 77)),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(inputTextBox);
        panel.Children.Add(descTextBox);
        panel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = "Create New Playlist",
            Content = panel,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary) return;
            string candidate = inputTextBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                errorText.Text = "Please enter a playlist name.";
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (MediaLibraryService.Playlists.Any(p => string.Equals(p.Name?.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                errorText.Text = $"A playlist named \"{candidate}\" already exists.";
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            errorText.Visibility = Visibility.Collapsed;
        };

        var result = await ShowDialogSafeAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            string name = inputTextBox.Text!.Trim();
            string desc = descTextBox.Text?.Trim() ?? string.Empty;
            await MediaLibraryService.CreatePlaylistAsync(name, desc, list);
            return true;
        }
        return false;
    }

    public static async Task<bool> ShowEditPlaylistDialogAsync(Playlist playlist, XamlRoot? xamlRoot)
    {
        if (playlist == null || !playlist.IsEditable || xamlRoot == null) return false;

        var inputTextBox = new TextBox
        {
            PlaceholderText = "Playlist Name",
            Text = playlist.Name ?? string.Empty
        };

        var descTextBox = new TextBox
        {
            PlaceholderText = "Description (optional)",
            Text = playlist.Description ?? string.Empty,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var errorText = new TextBlock
        {
            Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush")
                ?? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 77, 77)),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(inputTextBox);
        panel.Children.Add(descTextBox);
        panel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = "Edit Playlist",
            Content = panel,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };

        dialog.Closing += (_, args) =>
        {
            if (args.Result != ContentDialogResult.Primary) return;
            string candidate = inputTextBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                errorText.Text = "Please enter a playlist name.";
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (MediaLibraryService.Playlists.Any(p =>
                !string.Equals(p.Id, playlist.Id, StringComparison.Ordinal) &&
                string.Equals(p.Name?.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
            {
                errorText.Text = $"A playlist named \"{candidate}\" already exists.";
                errorText.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            errorText.Visibility = Visibility.Collapsed;
        };

        var result = await ShowDialogSafeAsync(dialog);
        if (result == ContentDialogResult.Primary)
        {
            return await MediaLibraryService.RenamePlaylistAsync(
                playlist.Id,
                inputTextBox.Text!.Trim(),
                descTextBox.Text?.Trim() ?? string.Empty);
        }
        return false;
    }

    public static async Task<bool> ConfirmDestructiveAsync(
        XamlRoot? xamlRoot,
        string title,
        string message,
        string primaryButtonText = "Remove")
    {
        if (xamlRoot == null) return false;

        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        };

        return await ShowDialogSafeAsync(dialog) == ContentDialogResult.Primary;
    }

    public static bool IsTextInputFocused(XamlRoot? xamlRoot, object? originalSource)
    {
        if (originalSource is TextBox or AutoSuggestBox or PasswordBox or RichEditBox or ComboBox or NumberBox)
        {
            return true;
        }
        if (xamlRoot == null) return false;
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot);
        return focused is TextBox or AutoSuggestBox or PasswordBox or RichEditBox or ComboBox or NumberBox;
    }

    private static readonly System.Threading.SemaphoreSlim _dialogLock = new(1, 1);
    private static WeakReference<ContentDialog>? _activeDialog;

    public static bool IsDialogOpen => _activeDialog != null && _activeDialog.TryGetTarget(out _);

    public static void RefreshActiveDialog()
    {
        if (_activeDialog != null && _activeDialog.TryGetTarget(out var dialog))
        {
            ThemeHelper.ApplyThemeToContentDialog(dialog);
        }
    }

    public static async Task<ContentDialogResult> ShowDialogSafeAsync(ContentDialog dialog)
    {
        if (dialog == null) return ContentDialogResult.None;

        ThemeHelper.ApplyThemeToContentDialog(dialog);
        _activeDialog = new WeakReference<ContentDialog>(dialog);

        if (!await _dialogLock.WaitAsync(0))
        {
            return ContentDialogResult.None;
        }
        try
        {
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MediaFlyoutHelper.ShowDialogSafeAsync] Error: {ex.Message}");
            return ContentDialogResult.None;
        }
        finally
        {
            _activeDialog = null;
            _dialogLock.Release();
        }
    }

    public static async Task ShowPropertiesDialogAsync(MediaItem item, XamlRoot? xamlRoot)
    {
        if (xamlRoot == null || item == null) return;

        var panel = new StackPanel { Spacing = 12, Width = 380 };

        void AddRow(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lblBlock = new TextBlock
            {
                Text = label,
                Foreground = ThemeResourceHelper.GetThemeBrush("TextFillColorSecondaryBrush"),
                FontSize = 12
            };
            Grid.SetColumn(lblBlock, 0);

            var valBlock = new TextBlock
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                FontSize = 12
            };
            Grid.SetColumn(valBlock, 1);

            row.Children.Add(lblBlock);
            row.Children.Add(valBlock);
            panel.Children.Add(row);
        }

        bool isVideo = item.Kind == MediaKind.Video || item.IsVideo;

        // Separate Genre and Overview/Summary properly
        string? genre = item.Genre;
        string? overview = item.Description;

        // Check if genre accidentally contains a long narrative / synopsis paragraph
        if (!string.IsNullOrEmpty(genre) && (genre.Length > 50 || genre.Contains(". ") || genre.Contains('\n') || genre.StartsWith("The evil", StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(overview))
            {
                overview = genre;
            }
            genre = null;
        }

        // Determine / clean codec
        string? codec = item.Codec;
        if (string.IsNullOrWhiteSpace(codec) || codec.Equals("und", StringComparison.OrdinalIgnoreCase) || codec.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            string source = (item.Title + " " + item.SourcePath).ToLowerInvariant();
            if (source.Contains("x265") || source.Contains("hevc") || source.Contains("h265")) codec = "HEVC (H.265)";
            else if (source.Contains("x264") || source.Contains("h264") || source.Contains("avc")) codec = "AVC (H.264)";
            else if (source.Contains("av1") || source.Contains("av01")) codec = "AV1";
            else if (source.Contains("vp9")) codec = "VP9";
            else codec = null;
        }

        if (isVideo)
        {
            // === Video Specific Properties ===
            AddRow("Title", item.Title);
            if (!string.IsNullOrEmpty(item.Director) && !item.Director.Equals("Movie", StringComparison.OrdinalIgnoreCase) && !item.Director.StartsWith("TV Episode", StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Director", item.Director);
            }
            if (!string.IsNullOrEmpty(item.ReleaseYear)) AddRow("Year", item.ReleaseYear);
            if (!string.IsNullOrEmpty(genre)) AddRow("Genre", genre);
            if (!string.IsNullOrEmpty(overview)) AddRow("Overview", overview);
            if (item.Duration > TimeSpan.Zero) AddRow("Duration", item.DurationText);
            if (item.FileSize > 0) AddRow("File Size", item.FileSizeText);
            if (!string.IsNullOrEmpty(item.Resolution) && !item.Resolution.Equals("0x0", StringComparison.OrdinalIgnoreCase)) AddRow("Resolution", item.Resolution);
            if (!string.IsNullOrEmpty(codec)) AddRow("Codec", codec);
            if (item.FrameRate > 0) AddRow("Frame Rate", item.FrameRateText);
            if (!string.IsNullOrEmpty(item.AspectRatio)) AddRow("Aspect Ratio", item.AspectRatio);
            if (!string.IsNullOrEmpty(item.BitDepth)) AddRow("Bit Depth", item.BitDepth);
            if (!string.IsNullOrEmpty(item.HdrFormat) && !item.HdrFormat.Equals("SDR", StringComparison.OrdinalIgnoreCase)) AddRow("HDR Format", item.HdrFormat);
            if (!string.IsNullOrEmpty(item.AudioFormat) && !item.AudioFormat.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) AddRow("Audio Format", item.AudioFormat);
            if (!string.IsNullOrEmpty(item.AudioTracksSummary) && !item.AudioTracksSummary.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) AddRow("Audio Tracks", item.AudioTracksSummary);
            if (!string.IsNullOrEmpty(item.SubtitlesSummary) && !item.SubtitlesSummary.Equals("None", StringComparison.OrdinalIgnoreCase)) AddRow("Subtitles", item.SubtitlesSummary);
            if (item.Bitrate > 0) AddRow("Bitrate", item.BitrateText);
            if (!string.IsNullOrEmpty(item.ContainerFormat)) AddRow("Container", item.ContainerFormat);
            if (!string.IsNullOrEmpty(item.SourcePath)) AddRow("Location", item.SourcePath);
        }
        else
        {
            // === Audio / Music Specific Properties ===
            AddRow("Title", item.Title);
            if (!string.IsNullOrEmpty(item.Artist) && !item.Artist.Equals("Local File", StringComparison.OrdinalIgnoreCase) && !item.Artist.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Artist", item.Artist);
            }
            if (!string.IsNullOrEmpty(item.Album) && !item.Album.Equals("Local Playback", StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Album", item.Album);
            }
            if (!string.IsNullOrEmpty(item.ReleaseYear)) AddRow("Year", item.ReleaseYear);
            if (!string.IsNullOrEmpty(genre)) AddRow("Genre", genre);
            if (item.Duration > TimeSpan.Zero) AddRow("Duration", item.DurationText);
            if (item.FileSize > 0) AddRow("File Size", item.FileSizeText);
            if (!string.IsNullOrEmpty(item.AudioFormat) && !item.AudioFormat.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Audio Format", item.AudioFormat);
            }
            else if (!string.IsNullOrEmpty(codec))
            {
                AddRow("Codec", codec);
            }
            if (item.Bitrate > 0) AddRow("Bitrate", item.BitrateText);
            if (!string.IsNullOrEmpty(item.BitDepth) && !item.BitDepth.Equals("8-bit", StringComparison.OrdinalIgnoreCase))
            {
                AddRow("Bit Depth", item.BitDepth);
            }
            if (!string.IsNullOrEmpty(item.ContainerFormat)) AddRow("Container", item.ContainerFormat);
            if (!string.IsNullOrEmpty(item.SourcePath)) AddRow("Location", item.SourcePath);
        }

        var dialog = new ContentDialog
        {
            Title = "Media Properties",
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
            CornerRadius = new CornerRadius(8),
            RequestedTheme = ThemeHelper.GetEffectiveElementTheme()
        };
        ThemeHelper.ApplyThemeToContentDialog(dialog);

        try
        {
            await ShowDialogSafeAsync(dialog);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShowPropertiesDialogAsync] Error: {ex.Message}");
        }
    }
}

/// <summary>
/// Provides safe dynamic theme resource lookups across application and window resources.
/// Avoids Direct Cast exceptions and ensures active theme dictionaries (Dark/Light) and
/// backdrop custom brushes are properly resolved.
/// </summary>
public static class ThemeResourceHelper
{
    public static Microsoft.UI.Xaml.Media.Brush GetThemeBrush(string key, Microsoft.UI.Xaml.Media.Brush? fallback = null)
    {
        if (TryGetThemeBrush(key, out var brush))
        {
            return brush;
        }

        if (fallback != null)
        {
            return fallback;
        }

        bool isHighContrast = false;
        try
        {
            isHighContrast = AppServices.Settings?.Current?.HighContrastMode == true ||
                             new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

        if (isHighContrast)
        {
            return key switch
            {
                "AccentFillColorDefaultBrush" or "AccentTextFillColorPrimaryBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent)),
                "SolidBackgroundFillColorBaseBrush" or "CardBackgroundFillColorDefaultBrush" or "CardBackgroundFillColorSecondaryBrush"
                    or "FlyoutPresenterBackground" or "MenuFlyoutPresenterBackground" =>
                    new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black),
                _ => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White)
            };
        }

        bool isDark = ThemeHelper.IsFullscreenPresentationActive || ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
        return key switch
        {
            "TextFillColorPrimaryBrush" or "MenuFlyoutItemForeground" or "SplitButtonForeground" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(228, 0, 0, 0)),
            "TextFillColorDisabledBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(118, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(92, 0, 0, 0)),
            "SolidBackgroundFillColorBaseBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 32, 32, 32) : Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243)),
            "CardBackgroundFillColorDefaultBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 42, 42, 46) : Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255)),
            "CardBackgroundFillColorSecondaryBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 34, 34, 38) : Microsoft.UI.ColorHelper.FromArgb(255, 245, 245, 248)),
            "CardStrokeColorDefaultBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 62, 62, 70) : Microsoft.UI.ColorHelper.FromArgb(255, 218, 218, 224)),
            "SurfaceStrokeColorFlyoutBrush" => ThemeHelper.GetFlyoutBorderBrush(
                AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica,
                isDark ? ElementTheme.Dark : ElementTheme.Light),
            "TextFillColorSecondaryBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(200, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(160, 0, 0, 0)),
            "AccentFillColorDefaultBrush" or "AccentTextFillColorPrimaryBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeHelper.GetAccentPalette(AppServices.Settings?.Current?.AccentColor ?? Models.AccentColorOption.SystemDefault).Default),
            "FavoriteIconBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 59, 92)),
            "SystemFillColorCriticalBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 106, 106) : Microsoft.UI.ColorHelper.FromArgb(255, 219, 0, 0)),
            "YouTubeBrandBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 255, 0, 0)),
            "TwitchBrandBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 145, 70, 255)),
            "HdrStatusGoldBrush" => new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 230, 200, 0)),
            "FlyoutPresenterBackground" or "MenuFlyoutPresenterBackground" =>
                ThemeHelper.GetFlyoutPresenterBackground(AppServices.Settings?.Current?.BackdropType ?? Models.AppThemeBackdrop.Mica, isDark ? ElementTheme.Dark : ElementTheme.Light, hasSystemBackdrop: true),
            _ => new Microsoft.UI.Xaml.Media.SolidColorBrush(isDark ? Microsoft.UI.ColorHelper.FromArgb(255, 255, 255, 255) : Microsoft.UI.ColorHelper.FromArgb(255, 0, 0, 0))
        };
    }

    public static bool TryGetThemeBrush(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Microsoft.UI.Xaml.Media.Brush? brush)
    {
        try
        {
            bool isHighContrast = false;
            try
            {
                isHighContrast = AppServices.Settings?.Current?.HighContrastMode == true ||
                                 new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            bool isDark = ThemeHelper.IsFullscreenPresentationActive || ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
            bool osIsDark = !ThemeHelper.ResolveIsLight(ElementTheme.Default);
            string[] themeKeys = isHighContrast
                ? new[] { "HighContrast", isDark ? "Dark" : "Light", "Default" }
                : (isDark ? new[] { "Dark", "Default" } : new[] { "Light" });

            // 1. Check explicit theme dictionaries before falling back to OS-resolved TryGetValue
            if (App.MainWindowContent != null)
            {
                foreach (var tk in themeKeys)
                {
                    if (App.MainWindowContent.Resources.ThemeDictionaries.TryGetValue(tk, out var wtdObj) &&
                        wtdObj is ResourceDictionary wtd &&
                        TryExtractBrush(wtd, key, out brush))
                    {
                        return true;
                    }
                }
                if (isDark == osIsDark && TryExtractBrush(App.MainWindowContent.Resources, key, out brush))
                {
                    return true;
                }
            }

            // 2. Check active ThemeDictionary and MergedDictionaries (e.g. MediaPlayerStyles.xaml) using effective Dark/Light theme
            if (Application.Current?.Resources != null)
            {
                foreach (var tk in themeKeys)
                {
                    if (Application.Current.Resources.ThemeDictionaries.TryGetValue(tk, out var tdObj) &&
                        tdObj is ResourceDictionary td &&
                        TryExtractBrush(td, key, out brush))
                    {
                        return true;
                    }
                }

                if (TryFindBrushInMergedDictionaries(
                        Application.Current.Resources,
                        key,
                        themeKeys,
                        allowUnthemedLookup: isDark == osIsDark,
                        new HashSet<ResourceDictionary>(),
                        0,
                        out brush))
                {
                    return true;
                }

                // 3. Only check unthemed top-level Lookup when effective theme matches OS RequestedTheme
                if (isDark == osIsDark && TryExtractBrush(Application.Current.Resources, key, out brush))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore any lookup exceptions
        }

        brush = null;
        return false;
    }

    private static bool TryExtractBrush(ResourceDictionary dict, string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Microsoft.UI.Xaml.Media.Brush? brush)
    {
        if (dict.TryGetValue(key, out var val))
        {
            if (val is Microsoft.UI.Xaml.Media.Brush b)
            {
                brush = b;
                return true;
            }
            if (val is Windows.UI.Color c)
            {
                brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(c);
                return true;
            }
        }
        brush = null;
        return false;
    }

    private static bool TryFindBrushInMergedDictionaries(
        ResourceDictionary dict,
        string key,
        string[] themeKeys,
        bool allowUnthemedLookup,
        HashSet<ResourceDictionary> visited,
        int depth,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Microsoft.UI.Xaml.Media.Brush? brush)
    {
        brush = null;
        if (dict == null || depth > 2 || !visited.Add(dict))
        {
            return false;
        }

        try
        {
            foreach (var merged in dict.MergedDictionaries)
            {
                if (merged == null || !visited.Add(merged))
                {
                    continue;
                }

                foreach (var tk in themeKeys)
                {
                    if (merged.ThemeDictionaries.TryGetValue(tk, out var tdObj) &&
                        tdObj is ResourceDictionary td &&
                        TryExtractBrush(td, key, out brush))
                    {
                        return true;
                    }
                }

                if (allowUnthemedLookup && TryExtractBrush(merged, key, out brush))
                {
                    return true;
                }

                if (TryFindBrushInMergedDictionaries(merged, key, themeKeys, allowUnthemedLookup, visited, depth + 1, out brush))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        brush = null;
        return false;
    }

    public static bool TryGetResource<T>(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? resource) where T : class
    {
        try
        {
            bool isDark = ThemeHelper.IsFullscreenPresentationActive || ThemeHelper.GetEffectiveElementTheme() == ElementTheme.Dark;
            bool osIsDark = !ThemeHelper.ResolveIsLight(ElementTheme.Default);
            string[] themeKeys = isDark ? new[] { "Dark", "Default" } : new[] { "Light" };

            if (App.MainWindowContent != null)
            {
                foreach (var tk in themeKeys)
                {
                    if (App.MainWindowContent.Resources.ThemeDictionaries.TryGetValue(tk, out var wtdObj) &&
                        wtdObj is ResourceDictionary wtd &&
                        wtd.TryGetValue(key, out var wb) && wb is T wr)
                    {
                        resource = wr;
                        return true;
                    }
                }
                if (isDark == osIsDark && App.MainWindowContent.Resources.TryGetValue(key, out var winRes) && winRes is T wtr)
                {
                    resource = wtr;
                    return true;
                }
            }

            if (Application.Current?.Resources != null)
            {
                foreach (var tk in themeKeys)
                {
                    if (Application.Current.Resources.ThemeDictionaries.TryGetValue(tk, out var tdObj) &&
                        tdObj is ResourceDictionary td &&
                        td.TryGetValue(key, out var tb) && tb is T tr)
                    {
                        resource = tr;
                        return true;
                    }
                }

                foreach (var merged in Application.Current.Resources.MergedDictionaries)
                {
                    if (merged == null) continue;
                    foreach (var tk in themeKeys)
                    {
                        if (merged.ThemeDictionaries.TryGetValue(tk, out var mtdObj) &&
                            mtdObj is ResourceDictionary mtd &&
                            mtd.TryGetValue(key, out var mtb) && mtb is T mtr)
                        {
                            resource = mtr;
                            return true;
                        }
                    }
                }

                if (isDark == osIsDark && Application.Current.Resources.TryGetValue(key, out var topRes) && topRes is T ar)
                {
                    resource = ar;
                    return true;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        resource = null;
        return false;
    }
}
