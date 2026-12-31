using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace LumiereMediaPlayer.Services.Playback;

/// <summary>
/// Discovers external subtitle sidecars and manages subtitle track selection and timing offsets.
/// </summary>
internal static class PlaybackChapterService
{
    private static readonly HashSet<string> SupportedTextSubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".vtt", ".ass", ".ssa"
    };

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
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var subtitleFiles = new List<string>();

                void TryAddSubtitle(string candidatePath)
                {
                    if (!seenPaths.Add(candidatePath)) return;
                    var ext = Path.GetExtension(candidatePath);
                    if (!SupportedTextSubtitleExtensions.Contains(ext)) return;
                    subtitleFiles.Add(candidatePath);
                }

                bool MatchesVideoStem(string candidatePath)
                {
                    var stem = Path.GetFileNameWithoutExtension(candidatePath);
                    return stem.Equals(videoFileName, StringComparison.OrdinalIgnoreCase) ||
                           stem.StartsWith(videoFileName + ".", StringComparison.OrdinalIgnoreCase) ||
                           stem.StartsWith(videoFileName + " ", StringComparison.OrdinalIgnoreCase) ||
                           stem.StartsWith(videoFileName + "_", StringComparison.OrdinalIgnoreCase) ||
                           stem.StartsWith(videoFileName + "-", StringComparison.OrdinalIgnoreCase);
                }

                foreach (var candidatePath in Directory.EnumerateFiles(directoryName))
                {
                    if (MatchesVideoStem(candidatePath))
                    {
                        TryAddSubtitle(candidatePath);
                    }
                }

                // Also discover sidecars inside Subs\ or Subtitles\ subfolders (common for movie releases).
                bool isSingleVideoFolder = Directory.EnumerateFiles(directoryName)
                    .Count(p => MediaFormatRegistry.IsVideoExtension(Path.GetExtension(p))) <= 1;
                foreach (var subDirName in new[] { "Subs", "Subtitles" })
                {
                    string subDir = Path.Combine(directoryName, subDirName);
                    if (!Directory.Exists(subDir)) continue;

                    var candidates = Directory.EnumerateFiles(subDir)
                        .Where(p => SupportedTextSubtitleExtensions.Contains(Path.GetExtension(p)))
                        .ToList();
                    var matching = candidates.Where(MatchesVideoStem).ToList();
                    var chosen = matching.Count > 0 ? matching : (isSingleVideoFolder ? candidates : new List<string>());
                    foreach (var candidatePath in chosen)
                    {
                        TryAddSubtitle(candidatePath);
                    }
                }

                foreach (var subPath in subtitleFiles)
                {
                    try
                    {
                        var fName = Path.GetFileName(subPath);
                        var subFileStream = File.OpenRead(subPath);
                        var subStream = subFileStream.AsRandomAccessStream();

                        TrackActiveStream(mediaSource, subStream, subFileStream);

                        var language = InferSubtitleLanguage(Path.GetFileNameWithoutExtension(subPath), videoFileName);
                        var timedTextSource = TimedTextSource.CreateFromStream(subStream, language);
                        timedTextSource.Resolved += (_, args) =>
                        {
                            if (args.Error == null && args.Tracks.Count > 0)
                            {
                                args.Tracks[0].Label = fName;
                            }
                        };

                        var dispatcher = App.MainDispatcher;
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

    public static async Task LoadAndActivateExternalSubtitleAsync(
        MediaPlaybackItem playbackItem,
        IRandomAccessStream subStream,
        IDisposable? extraDisposable,
        string label,
        string language,
        Action<int> selectTrack,
        Action<string>? log = null)
    {
        if (playbackItem?.Source == null || subStream == null)
        {
            return;
        }

        // Reuse an already-attached track with the same label instead of duplicating entries.
        for (int i = 0; i < playbackItem.TimedMetadataTracks.Count; i++)
        {
            if (string.Equals(playbackItem.TimedMetadataTracks[i].Label, label, StringComparison.OrdinalIgnoreCase))
            {
                subStream.Dispose();
                extraDisposable?.Dispose();
                selectTrack(i);
                return;
            }
        }

        TrackActiveStream(playbackItem.Source, subStream, extraDisposable);

        var tcs = new TaskCompletionSource<TimedMetadataTrack?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timedTextSource = !string.IsNullOrWhiteSpace(language)
            ? TimedTextSource.CreateFromStream(subStream, language)
            : TimedTextSource.CreateFromStream(subStream);

        timedTextSource.Resolved += (_, args) =>
        {
            if (args.Error == null && args.Tracks.Count > 0)
            {
                var track = args.Tracks[0];
                if (!string.IsNullOrWhiteSpace(label))
                {
                    track.Label = label;
                }
                tcs.TrySetResult(track);
            }
            else
            {
                tcs.TrySetResult(null);
            }
        };

        try
        {
            playbackItem.Source.ExternalTimedTextSources.Add(timedTextSource);
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(3000)).ConfigureAwait(true);
            TimedMetadataTrack? resolvedTrack = completed == tcs.Task ? await tcs.Task.ConfigureAwait(true) : null;

            var tracks = playbackItem.TimedMetadataTracks;
            if (resolvedTrack != null)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (ReferenceEquals(tracks[i], resolvedTrack) ||
                        (!string.IsNullOrWhiteSpace(label) && string.Equals(tracks[i].Label, label, StringComparison.OrdinalIgnoreCase)))
                    {
                        selectTrack(i);
                        return;
                    }
                }
            }

            if (tracks.Count > 0)
            {
                selectTrack(tracks.Count - 1);
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"LoadAndActivateExternalSubtitleAsync error ({label}): {ex.Message}");
        }
    }

    private static void TrackActiveStream(MediaSource mediaSource, IDisposable stream, IDisposable? backingStream)
    {
        if (!mediaSource.CustomProperties.TryGetValue("ActiveStreams", out var strObj) || strObj is not List<IDisposable> activeList)
        {
            activeList = new List<IDisposable>();
            mediaSource.CustomProperties["ActiveStreams"] = activeList;
        }

        lock (activeList)
        {
            activeList.Add(stream);
            if (backingStream != null)
            {
                activeList.Add(backingStream);
            }
        }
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

    public static bool ShouldUseApplicationPresentedSubtitles(MediaPlayer? mediaPlayer) =>
        mediaPlayer?.IsVideoFrameServerEnabled == true;

    public static TimedMetadataTrackPresentationMode ResolveSubtitlePresentationMode(MediaPlayer? mediaPlayer) =>
        ShouldUseApplicationPresentedSubtitles(mediaPlayer)
            ? TimedMetadataTrackPresentationMode.ApplicationPresented
            : TimedMetadataTrackPresentationMode.PlatformPresented;

    public static int GetActiveSubtitleTrackIndex(MediaPlayer? mediaPlayer, ref int selectedSubtitleTrackIndex)
    {
        if (mediaPlayer?.Source is MediaPlaybackItem playbackItem)
        {
            var tracks = playbackItem.TimedMetadataTracks;
            for (int i = 0; i < tracks.Count; i++)
            {
                var mode = tracks.GetPresentationMode((uint)i);
                if (mode is TimedMetadataTrackPresentationMode.PlatformPresented
                    or TimedMetadataTrackPresentationMode.ApplicationPresented)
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
                var activeMode = ResolveSubtitlePresentationMode(mediaPlayer);
                var tracks = playbackItem.TimedMetadataTracks;
                for (uint i = 0; i < tracks.Count; i++)
                {
                    var targetMode = (trackIndex >= 0 && i == (uint)trackIndex)
                        ? activeMode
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
                Display.FrameServerPresenterController.NotifySubtitleTracksChanged();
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
