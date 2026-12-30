using System;
using System.Linq;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace LumiereMediaPlayer.Pages;

public sealed partial class PlaylistsPage : Page
{
    public PlaylistsViewModel ViewModel { get; } = AppServices.PlaylistsViewModel;

    private Controls.LumenPageSceneHost? _sceneHost;

    public PlaylistsPage()
    {
        InitializeComponent();
        this.NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        _sceneHost = new Controls.LumenPageSceneHost(this, PageGlassUnderlayHost, () => PlaylistsScrollViewer);
        this.Unloaded += (_, _) => _sceneHost?.Detach();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        this.KeyDown -= OnPageKeyDown;
        this.KeyDown += OnPageKeyDown;
        UpdateViewStates();
    }

    protected override void OnNavigatedFrom(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        this.KeyDown -= OnPageKeyDown;
        _sceneHost?.Detach();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistsViewModel.Playlists) or nameof(PlaylistsViewModel.SelectedPlaylist) or nameof(PlaylistsViewModel.IsSelectedPlaylistEmpty))
        {
            DispatcherQueue.TryEnqueue(UpdateViewStates);
        }
    }

    private void UpdateViewStates()
    {
        if (PlaylistsGridViewPanel == null || PlaylistDetailPanel == null || PlaylistEmptyState == null || PlaylistsItemsRepeater == null)
        {
            return;
        }

        bool showDetail = ViewModel.IsDetailViewVisible;
        PlaylistsGridViewPanel.Visibility = showDetail ? Visibility.Collapsed : Visibility.Visible;
        PlaylistDetailPanel.Visibility = showDetail ? Visibility.Visible : Visibility.Collapsed;

        bool hasPlaylists = ViewModel.Playlists.Count > 0;
        PlaylistsItemsRepeater.Visibility = hasPlaylists ? Visibility.Visible : Visibility.Collapsed;
        PlaylistEmptyState.Visibility = hasPlaylists ? Visibility.Collapsed : Visibility.Visible;

        if (DetailTracksBorder != null)
        {
            DetailTracksBorder.Visibility = ViewModel.IsSelectedPlaylistEmpty ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        UpdateViewStates();
        PageContent.Opacity = 1.0;
        _sceneHost?.Attach();
    }

    internal bool TryCloseDetail()
    {
        if (!ViewModel.CloseDetailView()) return false;
        UpdateViewStates();
        return true;
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (MediaFlyoutHelper.IsTextInputFocused(this.XamlRoot, e.OriginalSource)) return;
        if (e.Key == Windows.System.VirtualKey.Escape && TryCloseDetail())
        {
            e.Handled = true;
        }
    }

    private void ShowStatusMessage(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        if (PlaylistsStatusInfoBar == null) return;
        PlaylistsStatusInfoBar.Severity = severity;
        PlaylistsStatusInfoBar.Message = message;
        PlaylistsStatusInfoBar.IsOpen = true;
    }

    private async void OnCreatePlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await MediaFlyoutHelper.ShowNewPlaylistDialogAsync(Enumerable.Empty<MediaItem>(), this.XamlRoot);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnCreatePlaylistClick error: {ex.Message}");
        }
    }

    private void OnOpenPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is Playlist playlist)
        {
            ViewModel.OpenPlaylist(playlist);
            UpdateViewStates();
        }
    }

    private void OnBackToPlaylistsClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CloseDetailView();
        UpdateViewStates();
    }

    private void OnPlayAllInDetailClick(object sender, RoutedEventArgs e)
    {
        var playlist = ViewModel.SelectedPlaylist;
        if (playlist == null) return;
        if (playlist.Tracks.Count == 0)
        {
            ShowStatusMessage($"\"{playlist.Name}\" has no items to play yet.");
            return;
        }
        ViewModel.PlayPlaylistCommand.Execute(playlist);
    }

    private void OnDetailTrackItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MediaItem track)
        {
            ViewModel.PlayTrackInSelectedPlaylist(track);
        }
    }

    private async void OnEditSelectedPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.SelectedPlaylist is { IsEditable: true } playlist)
            {
                await MediaFlyoutHelper.ShowEditPlaylistDialogAsync(playlist, this.XamlRoot);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnEditSelectedPlaylistClick error: {ex.Message}");
        }
    }

    private async void OnDeleteSelectedPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.SelectedPlaylist is { IsEditable: true } playlist)
            {
                bool confirmed = await MediaFlyoutHelper.ConfirmDestructiveAsync(
                    this.XamlRoot,
                    "Delete playlist?",
                    $"Delete \"{playlist.Name}\"? Media files on disk will not be deleted.",
                    "Delete");
                if (!confirmed) return;

                await ViewModel.DeletePlaylistAsync(playlist);
                ViewModel.CloseDetailView();
                UpdateViewStates();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnDeleteSelectedPlaylistClick error: {ex.Message}");
        }
    }

    private async void OnMoveTrackUpClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: MediaItem track })
            {
                await ViewModel.MoveTrackInSelectedPlaylistAsync(track, -1);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnMoveTrackUpClick error: {ex.Message}");
        }
    }

    private async void OnMoveTrackDownClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: MediaItem track })
            {
                await ViewModel.MoveTrackInSelectedPlaylistAsync(track, 1);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnMoveTrackDownClick error: {ex.Message}");
        }
    }

    private async void OnRemoveTrackFromPlaylistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is FrameworkElement { Tag: MediaItem track })
            {
                await ViewModel.RemoveTrackFromSelectedPlaylistAsync(track);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] OnRemoveTrackFromPlaylistClick error: {ex.Message}");
        }
    }

    private void OnPlaylistCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not Playlist playlist) return;

        var flyout = new MenuFlyout();
        FlyoutHelper.SetFollowBackdrop(flyout, true);

        var openItem = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE8E5" } };
        openItem.Click += (_, _) =>
        {
            ViewModel.OpenPlaylist(playlist);
            UpdateViewStates();
        };
        flyout.Items.Add(openItem);

        var playItem = new MenuFlyoutItem { Text = "Play", Icon = new FontIcon { Glyph = "\uE768" } };
        playItem.Click += (_, _) =>
        {
            if (playlist.Tracks.Count == 0)
            {
                ShowStatusMessage($"\"{playlist.Name}\" has no items to play yet.");
                return;
            }
            ViewModel.PlayPlaylistCommand.Execute(playlist);
        };
        flyout.Items.Add(playItem);

        if (playlist.IsEditable)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());

            var editItem = new MenuFlyoutItem { Text = "Edit details...", Icon = new FontIcon { Glyph = "\uE70F" } };
            editItem.Click += async (_, _) =>
            {
                try
                {
                    await MediaFlyoutHelper.ShowEditPlaylistDialogAsync(playlist, this.XamlRoot);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] Edit error: {ex.Message}");
                }
            };
            flyout.Items.Add(editItem);

            var deleteItem = new MenuFlyoutItem
            {
                Text = "Delete",
                Icon = new FontIcon
                {
                    Glyph = "\uE74D",
                    Foreground = ThemeResourceHelper.GetThemeBrush("SystemFillColorCriticalBrush")
                }
            };
            deleteItem.Click += async (_, _) =>
            {
                try
                {
                    bool confirmed = await MediaFlyoutHelper.ConfirmDestructiveAsync(
                        this.XamlRoot,
                        "Delete playlist?",
                        $"Delete \"{playlist.Name}\"? Media files on disk will not be deleted.",
                        "Delete");
                    if (!confirmed) return;

                    await ViewModel.DeletePlaylistAsync(playlist);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PlaylistsPage] Delete error: {ex.Message}");
                }
            };
            flyout.Items.Add(deleteItem);
        }

        flyout.ShowAt(fe, e.GetPosition(fe));
        e.Handled = true;
    }
}
