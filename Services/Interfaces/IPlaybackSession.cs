using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Interface for playback session.
/// </summary>
public interface IPlaybackSession : IDisposable
{
    MediaPlayer MediaPlayer { get; }
    IReadOnlyList<MediaItem> Queue { get; }
    MediaItem? CurrentTrack { get; }
    int CurrentIndex { get; }
    bool IsPlaying { get; }
    double PositionSeconds { get; }
    double Volume { get; set; }
    bool IsMuted { get; set; }
    bool IsShuffleEnabled { get; set; }
    PlaybackRepeatMode RepeatMode { get; set; }
    string? ExternalAudioTrackPath { get; }

    bool HasActiveComposition { get; }
    IReadOnlyList<(TimeSpan Time, Microsoft.UI.Xaml.Media.ImageSource Image)> VideoThumbnailCache { get; }
    void TrimThumbnailCache(int targetCount = 0);

    event EventHandler? StateChanged;
    event EventHandler<double>? VariableSeekRequested;

    void ToggleMute();
    int GetActiveSubtitleTrackIndex();
    void SetSubtitleTrack(int trackIndex);
    Task SetExternalAudioTrackAsync(string? filePath);
    void TogglePlayPause();
    void Play();
    void Pause();
    void PlayTrack(MediaItem track);
    void PlayStream(Uri streamUri, string title, string? subtitle = null, string? thumbnail = null);
    void PlayPeerStream(
        Uri streamUri,
        string title,
        string peerSubtitle,
        string? codec = null,
        string? resolution = null,
        string? hdrFormat = null,
        long fileSizeBytes = 0,
        uint bitrate = 0,
        TimeSpan duration = default,
        IReadOnlyList<(Uri SubtitleUri, string Language, string Title)>? sidecarSubtitles = null,
        string? posterUrl = null,
        string? backdropUrl = null,
        string? logoUrl = null,
        string? releaseYear = null,
        string? lumexPeerId = null,
        Guid? lumexVirtualMediaId = null,
        string? seriesTitle = null,
        int seasonNumber = 0,
        int episodeNumber = 0,
        string? episodeTitle = null,
        double? resumePositionOverrideSeconds = null,
        double streamStartOffsetSeconds = 0.0);
    void SetQueue(IEnumerable<MediaItem> items, int startIndex = 0);
    void AddToQueue(MediaItem track);
    void RemoveFromQueueAt(int index);
    void MoveQueueItem(int oldIndex, int newIndex);
    void ReorderQueue(IEnumerable<MediaItem> items);
    double SubtitleDelaySeconds { get; set; }
    void AdjustSubtitleDelay(double deltaSeconds);
    void Enqueue(MediaItem track);
    void EnqueueRange(IEnumerable<MediaItem> tracks);
    void PlayNext(MediaItem track);
    void PlayNextRange(IEnumerable<MediaItem> tracks);
    void PlayQueueItemAt(int index);
    void Previous();
    void Next();
    void ToggleShuffle();
    void CycleRepeatMode();
    void Seek(double seconds);
    void SaveCurrentResumePosition();
    void SetVolume(double volume);
    void Stop();

    void ApplyAudioEffects();
    void SetAudioDevice(Windows.Devices.Enumeration.DeviceInformation? device);
    void CancelThumbnailPrefetch();
    void CleanupActiveComposition();
    void ApplyVoiceClarity(bool enabled);
    void ApplyNightMode(bool enabled);
    void StartSleepTimer(int minutes, bool stopAtEnd);

    void AddCachedThumbnail(TimeSpan time, Microsoft.UI.Xaml.Media.ImageSource image);
    void PrefetchVideoThumbnails(MediaItem track);
    Task<Windows.Storage.Streams.IRandomAccessStreamWithContentType?> GetExactThumbnailAsync(double seconds);
    Task<Microsoft.UI.Xaml.Media.ImageSource?> GetExactThumbnailImageAsync(double seconds);
    Microsoft.UI.Xaml.Media.ImageSource? GetCachedThumbnail(double seconds, double maxToleranceSeconds = 120.0);
}
