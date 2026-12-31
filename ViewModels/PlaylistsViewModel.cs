using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.ViewModels;

public partial class PlaylistsViewModel : ObservableObject, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly IUiDispatcherQueue _dispatcher;
    private readonly EventHandler _libraryChangedHandler;

    [ObservableProperty]
    public partial Playlist? SelectedPlaylist { get; set; }

    public ObservableCollection<MediaItem> SelectedPlaylistTracks { get; } = new();

    public bool IsDetailViewVisible => SelectedPlaylist != null;
    public bool IsGridViewVisible => SelectedPlaylist == null;
    public bool IsSelectedPlaylistEditable => SelectedPlaylist?.IsEditable == true;
    public string SelectedPlaylistTitle => SelectedPlaylist?.Name ?? string.Empty;
    public string SelectedPlaylistDescription => SelectedPlaylist?.Description ?? string.Empty;
    public string SelectedPlaylistCountLabel => SelectedPlaylist?.TrackCountLabel ?? string.Empty;
    public bool SelectedPlaylistHasDescription => !string.IsNullOrWhiteSpace(SelectedPlaylist?.Description);
    public bool IsSelectedPlaylistEmpty => SelectedPlaylist != null && SelectedPlaylistTracks.Count == 0;

    public PlaylistsViewModel(PlaybackViewModel playback, IUiDispatcherQueue? dispatcher = null)
    {
        _playback = playback;
        _dispatcher = dispatcher ?? (App.Services?.GetService(typeof(IUiDispatcherQueue)) as IUiDispatcherQueue) ?? new UiDispatcherQueue();
        _libraryChangedHandler = (s, e) =>
        {
            if (!_dispatcher.HasThreadAccess)
            {
                _dispatcher.TryEnqueue(RefreshFromLibrary);
                return;
            }
            RefreshFromLibrary();
        };
        MediaLibraryService.LibraryChanged += _libraryChangedHandler;
    }

    public void Dispose()
    {
        MediaLibraryService.LibraryChanged -= _libraryChangedHandler;
    }

    public IReadOnlyList<Playlist> Playlists => MediaLibraryService.Playlists;

    private void RefreshFromLibrary()
    {
        OnPropertyChanged(nameof(Playlists));
        if (SelectedPlaylist != null)
        {
            var refreshed = MediaLibraryService.Playlists.FirstOrDefault(p => string.Equals(p.Id, SelectedPlaylist.Id, StringComparison.Ordinal));
            SelectedPlaylist = refreshed;
            SyncSelectedPlaylistTracks();
        }
    }

    partial void OnSelectedPlaylistChanged(Playlist? value)
    {
        SyncSelectedPlaylistTracks();
        OnPropertyChanged(nameof(IsDetailViewVisible));
        OnPropertyChanged(nameof(IsGridViewVisible));
        OnPropertyChanged(nameof(IsSelectedPlaylistEditable));
        OnPropertyChanged(nameof(SelectedPlaylistTitle));
        OnPropertyChanged(nameof(SelectedPlaylistDescription));
        OnPropertyChanged(nameof(SelectedPlaylistCountLabel));
        OnPropertyChanged(nameof(SelectedPlaylistHasDescription));
        OnPropertyChanged(nameof(IsSelectedPlaylistEmpty));
    }

    private void SyncSelectedPlaylistTracks()
    {
        SelectedPlaylistTracks.Clear();
        if (SelectedPlaylist != null)
        {
            foreach (var track in SelectedPlaylist.Tracks)
            {
                SelectedPlaylistTracks.Add(track);
            }
        }
        OnPropertyChanged(nameof(SelectedPlaylistCountLabel));
        OnPropertyChanged(nameof(IsSelectedPlaylistEmpty));
    }

    public void OpenPlaylist(Playlist? playlist)
    {
        if (playlist == null) return;
        SelectedPlaylist = playlist;
    }

    public bool CloseDetailView()
    {
        if (SelectedPlaylist == null) return false;
        SelectedPlaylist = null;
        return true;
    }

    [RelayCommand]
    private void PlayPlaylist(Playlist? playlist)
    {
        if (playlist is null || playlist.Tracks.Count == 0)
        {
            return;
        }

        _playback.SetQueue(playlist.Tracks, 0);
    }

    public void PlayTrackInSelectedPlaylist(MediaItem? track)
    {
        if (SelectedPlaylist == null || track == null || SelectedPlaylist.Tracks.Count == 0) return;
        var list = SelectedPlaylist.Tracks.ToList();
        int idx = list.FindIndex(t => ReferenceEquals(t, track) || (!string.IsNullOrEmpty(track.Id) && t.Id == track.Id));
        _playback.SetQueue(list, Math.Max(0, idx));
    }

    public Task<bool> DeletePlaylistAsync(Playlist? playlist)
    {
        if (playlist == null || !playlist.IsEditable) return Task.FromResult(false);
        return MediaLibraryService.DeletePlaylistAsync(playlist.Id);
    }

    public Task<bool> RemoveTrackFromSelectedPlaylistAsync(MediaItem? track)
    {
        if (SelectedPlaylist == null || track == null) return Task.FromResult(false);
        return MediaLibraryService.RemoveTrackFromPlaylistAsync(SelectedPlaylist.Id, track);
    }

    public Task<bool> MoveTrackInSelectedPlaylistAsync(MediaItem? track, int delta)
    {
        if (SelectedPlaylist == null || track == null || !SelectedPlaylist.IsEditable) return Task.FromResult(false);
        var list = SelectedPlaylist.Tracks.ToList();
        int oldIndex = list.FindIndex(t => ReferenceEquals(t, track) || (!string.IsNullOrEmpty(track.Id) && t.Id == track.Id));
        if (oldIndex < 0) return Task.FromResult(false);
        int newIndex = oldIndex + delta;
        if (newIndex < 0 || newIndex >= list.Count) return Task.FromResult(false);
        return MediaLibraryService.MoveTrackInPlaylistAsync(SelectedPlaylist.Id, oldIndex, newIndex);
    }
}
