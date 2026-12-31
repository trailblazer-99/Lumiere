using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Pages;
using LumiereMediaPlayer.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WinRT.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;

namespace LumiereMediaPlayer;

public sealed partial class MainWindow
{
    private double _swipeStartX;
    private double _swipeStartY;

    private bool _isSwiping;

    public async Task OpenFilePickerAndPlay()
    {
        if (_isLocked) return;
        _ = 1;
        try
        {
            FileOpenPicker fileOpenPicker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
                ViewMode = PickerViewMode.List
            };
            foreach (string ext in MediaFormatRegistry.AllMediaExtensions)
            {
                fileOpenPicker.FileTypeFilter.Add(ext);
            }
            InitializeWithWindow.Initialize(fileOpenPicker, WindowHelper.GetWindowHandle(this));
            StorageFile storageFile = await fileOpenPicker.PickSingleFileAsync();
            if ((object)storageFile != null)
            {
                await PlayLocalFileAsync(storageFile);
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task PlayLocalFileAsync(StorageFile file)
    {
        if (_isLocked) return;
        string title = file.DisplayName;
        string artist = string.Empty;
        string album = string.Empty;
        TimeSpan duration = TimeSpan.Zero;
        MediaKind kind = MediaKind.Audio;
        if (MediaFormatRegistry.IsVideoExtension(file.FileType))
        {
            kind = MediaKind.Video;
            try
            {
                duration = (await file.Properties.GetVideoPropertiesAsync()).Duration;
                if (string.IsNullOrEmpty(title))
                {
                    title = file.Name;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        else
        {
            artist = "Local File";
            album = "Local Playback";
            try
            {
                MusicProperties musicProperties = await file.Properties.GetMusicPropertiesAsync();
                duration = musicProperties.Duration;
                if (!string.IsNullOrEmpty(musicProperties.Title))
                {
                    title = musicProperties.Title;
                }
                if (!string.IsNullOrEmpty(musicProperties.Artist))
                {
                    artist = musicProperties.Artist;
                }
                if (!string.IsNullOrEmpty(musicProperties.Album))
                {
                    album = musicProperties.Album;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (duration == TimeSpan.Zero)
        {
            duration = TimeSpan.FromMinutes(3L);
        }
        long fileSize = 0L;
        try
        {
            fileSize = (long)(await file.GetBasicPropertiesAsync()).Size;
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        MediaItem item = new MediaItem
        {
            Id = Guid.NewGuid().ToString(),
            Title = title,
            Artist = artist,
            Album = album,
            Duration = duration,
            AccentColor = "#FFF76B1C",
            Kind = kind,
            SourcePath = file.Path,
            FileSize = fileSize
        };
        try
        {
            StorageApplicationPermissions.FutureAccessList.AddOrReplace(item.Id, file);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        await MediaLibraryService.AddTrackAsync(item);
        _playback.PlayTrack(item);
        if (kind == MediaKind.Video)
        {
            NavigateToVideos();
        }
    }

    private void OnRootGridDragOver(object sender, DragEventArgs e)
    {
        if (_isLocked)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Play in Lumière";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsContentVisible = true;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }

    private async void OnRootGridDrop(object sender, DragEventArgs e)
    {
        if (_isLocked) return;
        DragOperationDeferral deferral = null;
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                return;
            }
            deferral = e.GetDeferral();
            IReadOnlyList<IStorageItem> readOnlyList = await e.DataView.GetStorageItemsAsync();
            if (readOnlyList == null || readOnlyList.Count == 0)
            {
                return;
            }
            List<StorageFile> mediaFiles = new List<StorageFile>();
            foreach (IStorageItem item in readOnlyList)
            {
                if (item is StorageFile storageFile)
                {
                    if (IsSupportedMediaFile(storageFile.FileType))
                    {
                        mediaFiles.Add(storageFile);
                    }
                }
                else
                {
                    if (!(item is StorageFolder storageFolder))
                    {
                        continue;
                    }
                    try
                    {
                        foreach (StorageFile item2 in await storageFolder.GetFilesAsync())
                        {
                            if (IsSupportedMediaFile(item2.FileType))
                            {
                                mediaFiles.Add(item2);
                            }
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
            }
            if (mediaFiles.Count == 1)
            {
                await PlayLocalFileAsync(mediaFiles[0]);
            }
            else
            {
                if (mediaFiles.Count <= 1)
                {
                    return;
                }
                List<MediaItem> mediaItems = new List<MediaItem>();
                foreach (StorageFile item3 in mediaFiles)
                {
                    MediaItem mediaItem = await CreateMediaItemFromFileAsync(item3);
                    if (mediaItem != null)
                    {
                        mediaItems.Add(mediaItem);
                        await MediaLibraryService.AddTrackAsync(mediaItem);
                    }
                }
                if (mediaItems.Count > 0)
                {
                    _playback.SetQueue(mediaItems);
                }
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            deferral?.Complete();
        }
    }

    private static bool IsSupportedMediaFile(string? ext)
        => MediaFormatRegistry.IsSupportedMediaExtension(ext);

    private async Task<MediaItem?> CreateMediaItemFromFileAsync(StorageFile file)
    {
        _ = 2;
        try
        {
            string title = file.DisplayName;
            string artist = string.Empty;
            string album = string.Empty;
            TimeSpan duration = TimeSpan.Zero;
            MediaKind kind = MediaKind.Audio;
            if (MediaFormatRegistry.IsVideoExtension(file.FileType))
            {
                kind = MediaKind.Video;
                try
                {
                    duration = (await file.Properties.GetVideoPropertiesAsync()).Duration;
                    if (string.IsNullOrEmpty(title))
                    {
                        title = file.Name;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            else
            {
                artist = "Local File";
                album = "Local Playback";
                try
                {
                    MusicProperties musicProperties = await file.Properties.GetMusicPropertiesAsync();
                    duration = musicProperties.Duration;
                    if (!string.IsNullOrEmpty(musicProperties.Title))
                    {
                        title = musicProperties.Title;
                    }
                    if (!string.IsNullOrEmpty(musicProperties.Artist))
                    {
                        artist = musicProperties.Artist;
                    }
                    if (!string.IsNullOrEmpty(musicProperties.Album))
                    {
                        album = musicProperties.Album;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }
            if (duration == TimeSpan.Zero)
            {
                duration = TimeSpan.FromMinutes(3L);
            }
            long fileSize = 0L;
            try
            {
                fileSize = (long)(await file.GetBasicPropertiesAsync()).Size;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            MediaItem mediaItem = new MediaItem
            {
                Id = Guid.NewGuid().ToString(),
                Title = title,
                Artist = artist,
                Album = album,
                Duration = duration,
                AccentColor = "#FFF76B1C",
                Kind = kind,
                SourcePath = file.Path,
                FileSize = fileSize
            };
            try
            {
                StorageApplicationPermissions.FutureAccessList.AddOrReplace(mediaItem.Id, file);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return mediaItem;
        }
        catch
        {
            return null;
        }
    }

    public async void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        _ = 4;
        try
        {
            FolderPicker folderPicker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
                ViewMode = PickerViewMode.List,
                FileTypeFilter = { "*" }
            };
            InitializeWithWindow.Initialize(folderPicker, WindowHelper.GetWindowHandle(this));
            StorageFolder folder = await folderPicker.PickSingleFolderAsync();
            if ((object)folder == null)
            {
                return;
            }
            IReadOnlyList<StorageFile> readOnlyList = await folder.GetFilesAsync();
            List<MediaItem> mediaItems = new List<MediaItem>();
            foreach (StorageFile file in readOnlyList)
            {
                string text = file.FileType.ToLowerInvariant();
                if (text != null)
                {
                    int length = text.Length;
                    if (length != 4)
                    {
                        if (length == 5)
                        {
                            char c = text[1];
                            if (c != 'a')
                            {
                                if (c != 'f')
                                {
                                    if (c == 'o' && text == ".opus")
                                    {
                                        goto IL_0290;
                                    }
                                }
                                else if (text == ".flac")
                                {
                                    goto IL_0290;
                                }
                            }
                            else if (text == ".alac")
                            {
                                goto IL_0290;
                            }
                        }
                    }
                    else
                    {
                        char c = text[2];
                        if ((uint)c <= 97u)
                        {
                            if (c != '4')
                            {
                                if (c == 'a' && (text == ".wav" || text == ".aac"))
                                {
                                    goto IL_0290;
                                }
                            }
                            else if (text == ".m4a")
                            {
                                goto IL_0290;
                            }
                        }
                        else if (c != 'g')
                        {
                            if (c != 'm')
                            {
                                if (c == 'p' && text == ".mp3")
                                {
                                    goto IL_0290;
                                }
                            }
                            else if (text == ".wma")
                            {
                                goto IL_0290;
                            }
                        }
                        else if (text == ".ogg")
                        {
                            goto IL_0290;
                        }
                    }
                }
                bool flag = false;
                goto IL_0298;
            IL_0298:
                bool flag2 = flag;
                switch (text)
                {
                    case ".mp4":
                    case ".mkv":
                    case ".avi":
                    case ".mov":
                    case ".wmv":
                    case ".webm":
                        flag = true;
                        break;
                    default:
                        flag = false;
                        break;
                }
                bool flag3 = flag;
                if (!(flag2 | flag3))
                {
                    continue;
                }
                string title = file.DisplayName;
                string artist = string.Empty;
                string album = string.Empty;
                TimeSpan duration = TimeSpan.Zero;
                MediaKind kind = (flag3 ? MediaKind.Video : MediaKind.Audio);
                if (flag3)
                {
                    try
                    {
                        duration = (await file.Properties.GetVideoPropertiesAsync()).Duration;
                        if (string.IsNullOrEmpty(title))
                        {
                            title = file.Name;
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                else
                {
                    artist = "Local File";
                    album = folder.Name;
                    try
                    {
                        MusicProperties musicProperties = await file.Properties.GetMusicPropertiesAsync();
                        duration = musicProperties.Duration;
                        if (!string.IsNullOrEmpty(musicProperties.Title))
                        {
                            title = musicProperties.Title;
                        }
                        if (!string.IsNullOrEmpty(musicProperties.Artist))
                        {
                            artist = musicProperties.Artist;
                        }
                        if (!string.IsNullOrEmpty(musicProperties.Album))
                        {
                            album = musicProperties.Album;
                        }
                    }
                    catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                }
                if (duration == TimeSpan.Zero)
                {
                    duration = TimeSpan.FromMinutes(3L);
                }
                MediaItem mediaItem = new MediaItem
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = title,
                    Artist = artist,
                    Album = album,
                    Duration = duration,
                    AccentColor = "#FFF76B1C",
                    Kind = kind,
                    SourcePath = file.Path
                };
                try
                {
                    StorageApplicationPermissions.FutureAccessList.AddOrReplace(mediaItem.Id, file);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                mediaItems.Add(mediaItem);
                continue;
            IL_0290:
                flag = true;
                goto IL_0298;
            }
            if (mediaItems.Count <= 0)
            {
                return;
            }
            foreach (MediaItem item in mediaItems)
            {
                await MediaLibraryService.AddTrackAsync(item);
            }
            _playback.SetQueue(mediaItems);
        }
        catch (Exception)
        {
        }
    }

    private void OnRootGridPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!((DateTime.UtcNow - _lastPresenterChangeTime).TotalMilliseconds < 1000.0))
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen && !_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
            {
                ShowVideoControls();
                _videoControlsTimer.Stop();
                _videoControlsTimer.Start();
            }
        }
    }

    private void OnFullscreenPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        AppWindow appWindow = AppWindow;
        bool num = ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen) || _expectedPresenterKind == AppWindowPresenterKind.FullScreen;
        MediaItem currentTrack = _playback.CurrentTrack;
        bool flag = (object)currentTrack != null && currentTrack.IsVideo && _playback.IsVideoPlayerActive;
        if (num && flag && !_isStreamingFullScreen)
        {
            ShowVideoControls();
            _videoControlsTimer.Stop();
            _videoControlsTimer.Start();
        }
    }

    private void OnControlsPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (!_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
        {
            _videoControlsTimer.Stop();
        }
    }

    private void OnControlsPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isStreamingFullScreen && !(ContentFrame?.Content is IStreamingWebViewPage))
        {
            AppWindow appWindow = AppWindow;
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen)
            {
                if (IsFullscreenOverlayFlyoutOpen)
                {
                    // Keep controls visible while flyout is open
                    return;
                }
                _videoControlsTimer.Stop();
                _videoControlsTimer.Start();
            }
        }
    }

    private void OnControlsTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnControlsDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnRootGridPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (VideoHoverPreview != null && VideoHoverPreview.Visibility == Visibility.Visible)
        {
            if (VideoHoverPreview.IsExpanded || VideoHoverPreview.IsFlyoutOpen || VideoHoverPreview.IsElementInsideHost(e.OriginalSource as DependencyObject))
            {
                return;
            }
            try
            {
                Point position = e.GetCurrentPoint(RootGrid).Position;
                if (!VideoHoverPreview.IsPointOverCard(position))
                {
                    VideoHoverPreview.DismissPreview();
                }
                return;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }
        if (e.Handled)
        {
            return;
        }
        PointerPoint currentPoint = e.GetCurrentPoint(RootGrid);
        if (currentPoint.Properties.IsXButton1Pressed)
        {
            NavigateBack();
            e.Handled = true;
        }
        else if (currentPoint.Properties.IsXButton2Pressed)
        {
            NavigateForward();
            e.Handled = true;
        }
        else
        {
            var content = ContentFrame?.Content;
            if (IsFullscreenVideoActive || _isStreamingFullScreen ||
                content is IStreamingWebViewPage ||
                !AppServices.Settings.Current.EnableSwipeNavigation ||
                currentPoint.Position.Y < 48.0)
            {
                return;
            }
            if (e.OriginalSource is DependencyObject dependencyObject)
            {
                DependencyObject? dependencyObject2 = dependencyObject;
                while (dependencyObject2 != null && dependencyObject2 != RootGrid)
                {
                    if (dependencyObject2 is ButtonBase ||
                        dependencyObject2 is Slider ||
                        dependencyObject2 is TextBox ||
                        dependencyObject2 is PasswordBox ||
                        dependencyObject2 is RichEditBox ||
                        dependencyObject2 is ToggleSwitch ||
                        dependencyObject2 is ComboBox ||
                        dependencyObject2 is MenuFlyoutItemBase ||
                        dependencyObject2 is TransportBar ||
                        dependencyObject2 is FlyoutPresenter ||
                        dependencyObject2 is MenuFlyoutPresenter ||
                        dependencyObject2 is SelectorBar ||
                        dependencyObject2 is Pivot ||
                        (dependencyObject2 is TextBlock tb && tb.IsTextSelectionEnabled) ||
                        (dependencyObject2 is ScrollViewer sv &&
                         sv.HorizontalScrollMode != ScrollMode.Disabled &&
                         sv.ScrollableWidth > 1.0))
                    {
                        return;
                    }
                    dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
                }
            }
            if (currentPoint.Properties.IsLeftButtonPressed)
            {
                _swipeStartX = currentPoint.Position.X;
                _swipeStartY = currentPoint.Position.Y;
                _isSwiping = true;
            }
        }
    }

    private void OnRootGridPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        bool isSwiping = _isSwiping;
        _isSwiping = false;
        try
        {
            RootGrid.ReleasePointerCapture(e.Pointer);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        if (e.Handled || !isSwiping || !AppServices.Settings.Current.EnableSwipeNavigation)
        {
            return;
        }
        var pt = e.GetCurrentPoint(RootGrid).Position;
        double dx = pt.X - _swipeStartX;
        double dy = pt.Y - _swipeStartY;
        if (!(Math.Abs(dx) > 100.0 && Math.Abs(dx) > Math.Abs(dy) * 1.5))
        {
            return;
        }
        if (dx > 0.0)
        {
            NavigateBack();
        }
        else if (dx < 0.0)
        {
            NavigateForward();
        }
    }

    private int _horizontalWheelAccum;
    private long _lastHorizontalWheelTickMs;
    private long _lastHorizontalSwipeNavTickMs;

    internal void HandleHorizontalWheelSwipe(PointerRoutedEventArgs e)
    {
        if (e.Handled ||
            IsFullscreenVideoActive ||
            _isStreamingFullScreen ||
            !AppServices.Settings.Current.EnableSwipeNavigation ||
            ContentFrame?.Content is IStreamingWebViewPage)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject src)
        {
            var cur = src;
            while (cur != null && cur != RootGrid)
            {
                if (cur is Slider ||
                    cur is FlyoutPresenter ||
                    cur is MenuFlyoutPresenter ||
                    (cur is ScrollViewer sv &&
                     sv.HorizontalScrollMode != ScrollMode.Disabled &&
                     sv.ScrollableWidth > 1.0))
                {
                    return;
                }
                cur = VisualTreeHelper.GetParent(cur);
            }
        }

        var point = e.GetCurrentPoint(RootGrid);
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastHorizontalWheelTickMs > 300 || Math.Sign(delta) != Math.Sign(_horizontalWheelAccum))
        {
            _horizontalWheelAccum = 0;
        }
        _lastHorizontalWheelTickMs = now;
        _horizontalWheelAccum += delta;

        if (now - _lastHorizontalSwipeNavTickMs < 450 || Math.Abs(_horizontalWheelAccum) < 140)
        {
            return;
        }

        // Precision Touchpad horizontal wheel: pushing left-to-right produces negative delta to scroll back
        int accumulated = _horizontalWheelAccum;
        _horizontalWheelAccum = 0;
        _lastHorizontalSwipeNavTickMs = now;

        if (accumulated < 0)
        {
            NavigateBack();
        }
        else
        {
            NavigateForward();
        }
        e.Handled = true;
    }

    private void OnRootGridPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _isSwiping = false;
        try
        {
            RootGrid.ReleasePointerCapture(e.Pointer);
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}
