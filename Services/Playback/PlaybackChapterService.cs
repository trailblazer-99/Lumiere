using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace LumiereMediaPlayer.Services.Playback;

/// <summary>
/// Discovers external subtitle sidecars and manages subtitle track selection and timing offsets.
/// </summary>
internal static class PlaybackChapterService
{
    public static void AttachExternalSubtitlesAsync(MediaSource mediaSource, string playablePath, Action<string>? log = null)
    {
        if (mediaSource == null || string.IsNullOrWhiteSpace(playablePath))
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                var directoryName = Path.GetDirectoryName(playablePath);
                if (string.IsNullOrEmpty(directoryName) || !Directory.Exists(directoryName))
                {
                    return;
                }

                var videoFileName = Path.GetFileNameWithoutExtension(playablePath);
                var subtitleFiles = new List<string>();
                foreach (var candidatePath in Directory.EnumerateFiles(directoryName))
                {
                    var ext = Path.GetExtension(candidatePath);
                    if (!ext.Equals(".srt", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var stem = Path.GetFileNameWithoutExtension(candidatePath);
                    if (stem.Equals(videoFileName, StringComparison.OrdinalIgnoreCase) ||
                        stem.StartsWith(videoFileName + ".", StringComparison.OrdinalIgnoreCase) ||
                        stem.StartsWith(videoFileName + " ", StringComparison.OrdinalIgnoreCase) ||
                        stem.StartsWith(videoFileName + "_", StringComparison.OrdinalIgnoreCase))
                    {
                        subtitleFiles.Add(candidatePath);
                    }
                }

                foreach (var subPath in subtitleFiles)
                {
                    try
                    {
                        var fName = Path.GetFileName(subPath);
                        var subFileStream = File.OpenRead(subPath);
                        var subStream = subFileStream.AsRandomAccessStream();

                        if (!mediaSource.CustomProperties.TryGetValue("ActiveStreams", out var strObj) || strObj is not List<IDisposable> activeList)
                        {
                            activeList = new List<IDisposable>();
                            mediaSource.CustomProperties["ActiveStreams"] = activeList;
                        }

                        lock (activeList)
                        {
                            activeList.Add(subStream);
                            activeList.Add(subFileStream);
                        }

                        var language = InferSubtitleLanguage(Path.GetFileNameWithoutExtension(subPath), videoFileName);
                        var timedTextSource = TimedTextSource.CreateFromStream(subStream, language);
                        timedTextSource.Resolved += (_, args) =>
                        {
                            if (args.Error == null && args.Tracks.Count > 0)
                            {
                                args.Tracks[0].Label = fName;
                            }
                        };

                        var dispatcher = App.MainDispatcher ?? App.MainWindowInstance?.DispatcherQueue;
                        dispatcher?.TryEnqueue(() =>
                        {
                            try
                            {
                                mediaSource.ExternalTimedTextSources.Add(timedTextSource);
                            }
                            catch (Exception ex)
                            {
                                log?.Invoke($"Adding external timed text source failed: {ex.Message}");
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        log?.Invoke($"Processing subtitle file failed: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to scan for subtitles: {ex.Message}");
            }
        });
    }

    internal static string InferSubtitleLanguage(string subtitleStem, string videoStem)
    {
        if (!string.IsNullOrWhiteSpace(subtitleStem) &&
            !string.IsNullOrWhiteSpace(videoStem) &&
            subtitleStem.Length > videoStem.Length + 1 &&
            subtitleStem.StartsWith(videoStem, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = subtitleStem.Substring(videoStem.Length).TrimStart('.', '_', '-', ' ');
            var lastToken = suffix.Split('.', '_', '-', ' ')[^1].Trim();
            if (lastToken.Length is >= 2 and <= 3 && lastToken.All(char.IsLetter))
            {
                return lastToken.ToLowerInvariant();
            }
        }
        return "en";
    }

    public static int GetActiveSubtitleTrackIndex(MediaPlayer? mediaPlayer, ref int selectedSubtitleTrackIndex)
    {
        if (mediaPlayer?.Source is MediaPlaybackItem playbackItem)
        {
            var tracks = playbackItem.TimedMetadataTracks;
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks.GetPresentationMode((uint)i) == TimedMetadataTrackPresentationMode.PlatformPresented)
                {
                    selectedSubtitleTrackIndex = i;
                    return i;
                }
            }
        }

        return selectedSubtitleTrackIndex;
    }

    public static void SetSubtitleTrack(MediaPlayer? mediaPlayer, int trackIndex, ref int selectedSubtitleTrackIndex, Action<string>? log = null)
    {
        selectedSubtitleTrackIndex = trackIndex;
        try
        {
            if (mediaPlayer?.Source is MediaPlaybackItem playbackItem)
            {
                var tracks = playbackItem.TimedMetadataTracks;
                for (uint i = 0; i < tracks.Count; i++)
                {
                    var targetMode = (trackIndex >= 0 && i == (uint)trackIndex)
                        ? TimedMetadataTrackPresentationMode.PlatformPresented
                        : TimedMetadataTrackPresentationMode.Disabled;

                    try
                    {
                        if (tracks.GetPresentationMode(i) != targetMode)
                        {
                            tracks.SetPresentationMode(i, targetMode);
                        }
                    }
                    catch (Exception exTrack)
                    {
                        log?.Invoke($"SetSubtitleTrack presentation mode error for track {i}: {exTrack.Message}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"SetSubtitleTrack error: {ex.Message}");
        }
    }

    public static void AdjustSubtitleDelay(MediaPlayer? mediaPlayer, int selectedSubtitleTrackIndex, double deltaSeconds)
    {
        try
        {
            if (mediaPlayer?.Source is MediaPlaybackItem playbackItem &&
                selectedSubtitleTrackIndex >= 0 &&
                selectedSubtitleTrackIndex < playbackItem.TimedMetadataTracks.Count)
            {
                var track = playbackItem.TimedMetadataTracks[selectedSubtitleTrackIndex];
                foreach (var cue in track.Cues)
                {
                    if (cue is TimedTextCue textCue)
                    {
                        var newStart = textCue.StartTime + TimeSpan.FromSeconds(deltaSeconds);
                        if (newStart < TimeSpan.Zero)
                        {
                            newStart = TimeSpan.Zero;
                        }
                        textCue.StartTime = newStart;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PlaybackChapterService] AdjustSubtitleDelay failed: {ex.Message}");
        }
    }
}
