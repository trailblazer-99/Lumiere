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

    private bool _isSwiping;

    public async Task OpenFilePickerAndPlay()
    {
        _ = 1;
        try
        {
            FileOpenPicker fileOpenPicker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
                ViewMode = PickerViewMode.List,
                FileTypeFilter =
                {
                    ".mp3", ".mp4", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".alac",
                    ".mkv", ".avi", ".mov", ".wmv", ".webm"
                }
            };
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
        string title = file.DisplayName;
        string artist = string.Empty;
        string album = string.Empty;
        TimeSpan duration = TimeSpan.Zero;
        MediaKind kind = MediaKind.Audio;
        bool flag;
        switch (file.FileType.ToLowerInvariant())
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
        if (flag)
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
            catch
            {
            }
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
            catch
            {
            }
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
        catch
        {
        }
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
        catch
        {
        }
        await MediaLibraryService.AddTrackAsync(item);
        _playback.PlayTrack(item);
        if (kind == MediaKind.Video)
        {
            NavigateToVideos();
        }
    }

    private void OnRootGridDragOver(object sender, DragEventArgs e)
    {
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
                    catch
                    {
                    }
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
    {
        if (string.IsNullOrEmpty(ext))
        {
            return false;
        }
        string text = ext.ToLowerInvariant();
        if (text != null)
        {
            int length = text.Length;
            if (length != 4)
            {
                if (length == 5)
                {
                    char c = text[1];
                    if ((uint)c <= 102u)
                    {
                        if (c != 'a')
                        {
                            if (c == 'f' && text == ".flac")
                            {
                                goto IL_01ae;
                            }
                        }
                        else if (text == ".alac")
                        {
                            goto IL_01ae;
                        }
                    }
                    else if (c != 'o')
                    {
                        if (c == 'w' && text == ".webm")
                        {
                            goto IL_01ae;
                        }
                    }
                    else if (text == ".opus")
                    {
                        goto IL_01ae;
                    }
                }
            }
            else
            {
                switch (text[2])
                {
                    case 'p':
                        break;
                    case 'k':
                        goto IL_00dc;
                    case 'v':
                        goto IL_00f1;
                    case 'o':
                        goto IL_0106;
                    case 'm':
                        goto IL_011b;
                    case 'a':
                        goto IL_013a;
                    case '4':
                        goto IL_0156;
                    case 'g':
                        goto IL_0165;
                    default:
                        goto IL_01b2;
                }
                if (text == ".mp4" || text == ".mp3")
                {
                    goto IL_01ae;
                }
            }
        }
        goto IL_01b2;
    IL_00f1:
        if (text == ".avi")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_0156:
        if (text == ".m4a")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_01b2:
        return false;
    IL_0165:
        if (text == ".ogg")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_00dc:
        if (text == ".mkv")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_011b:
        if (text == ".wmv" || text == ".wma")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_01ae:
        return true;
    IL_0106:
        if (text == ".mov")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    IL_013a:
        if (text == ".wav" || text == ".aac")
        {
            goto IL_01ae;
        }
        goto IL_01b2;
    }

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
            bool flag;
            switch (file.FileType.ToLowerInvariant())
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
            if (flag)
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
                catch
                {
                }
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
                catch
                {
                }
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
            catch
            {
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
                SourcePath = file.Path,
                FileSize = fileSize
            };
            try
            {
                StorageApplicationPermissions.FutureAccessList.AddOrReplace(mediaItem.Id, file);
            }
            catch
            {
            }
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
                    catch
                    {
                    }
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
                    catch
                    {
                    }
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
                catch
                {
                }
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
            if ((object)appWindow != null && appWindow.Presenter?.Kind == AppWindowPresenterKind.FullScreen && !_isStreamingFullScreen && !(ContentFrame?.Content is StreamingYouTubePage) && !(ContentFrame?.Content is StreamingTwitchPage))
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
        if (!_isStreamingFullScreen && !(ContentFrame?.Content is StreamingYouTubePage) && !(ContentFrame?.Content is StreamingTwitchPage))
        {
            _videoControlsTimer.Stop();
        }
    }

    private void OnControlsPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_isStreamingFullScreen && !(ContentFrame?.Content is StreamingYouTubePage) && !(ContentFrame?.Content is StreamingTwitchPage))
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
            catch
            {
            }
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
                content is StreamingMoviesPage ||
                content is StreamingTvShowsPage ||
                content is StreamingDetailsPage ||
                content is StreamingMusicPage ||
                content is StreamingSportsPage ||
                content is StreamingYouTubePage ||
                content is StreamingTwitchPage ||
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
                    if (dependencyObject2 is Control ||
                        dependencyObject2 is ButtonBase ||
                        dependencyObject2 is Slider ||
                        dependencyObject2 is MenuFlyoutItemBase ||
                        dependencyObject2 is TransportBar ||
                        dependencyObject2 is FlyoutPresenter ||
                        dependencyObject2 is MenuFlyoutPresenter ||
                        dependencyObject2 is ScrollViewer ||
                        dependencyObject2 is SelectorBar ||
                        dependencyObject2 is Pivot ||
                        dependencyObject2 is TextBlock ||
                        dependencyObject2 is Image ||
                        dependencyObject2 is Shape ||
                        dependencyObject2 is Panel ||
                        dependencyObject2 is Frame ||
                        dependencyObject2 is Page)
                    {
                        return;
                    }
                    dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
                }
            }
            if (currentPoint.Properties.IsLeftButtonPressed)
            {
                _swipeStartX = currentPoint.Position.X;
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
        catch
        {
        }
        if (e.Handled || !isSwiping || !AppServices.Settings.Current.EnableSwipeNavigation)
        {
            return;
        }
        double num = e.GetCurrentPoint(RootGrid).Position.X - _swipeStartX;
        if (!(Math.Abs(num) > 100.0))
        {
            return;
        }
        if (num > 0.0)
        {
            if (ContentFrame.CanGoBack)
            {
                try
                {
                    ContentFrame.GoBack();
                }
                catch (Exception)
                {
                }
            }
        }
        else if (num < 0.0 && ContentFrame.CanGoForward)
        {
            try
            {
                ContentFrame.GoForward();
            }
            catch (Exception)
            {
            }
        }
    }

    private void OnRootGridPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _isSwiping = false;
        try
        {
            RootGrid.ReleasePointerCapture(e.Pointer);
        }
        catch
        {
        }
    }
}
