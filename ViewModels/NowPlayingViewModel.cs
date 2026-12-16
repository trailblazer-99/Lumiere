using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Controls;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.ViewModels;

public partial class NowPlayingViewModel : ObservableObject, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly PropertyChangedEventHandler _playbackPropertyChangedHandler;
    private MediaItem? _observedTrack;

    [ObservableProperty] public partial string Title { get; set; } = "Nothing playing";
    [ObservableProperty] public partial string RawTitleTooltip { get; set; } = string.Empty;

    [ObservableProperty] public partial string Artist { get; set; } = "Select a track to begin";

    [ObservableProperty] public partial string Album { get; set; } = string.Empty;

    [ObservableProperty] public partial string AccentColor { get; set; } = "#0078D4";
    [ObservableProperty] public partial string? PosterUrl { get; set; }
    [ObservableProperty] public partial string? BackdropUrl { get; set; }
    [ObservableProperty] public partial string? LocationRep { get; set; }
    [ObservableProperty] public partial bool HasLocationRep { get; set; }
    [ObservableProperty] public partial string? SourcePath { get; set; }

    [ObservableProperty] public partial bool IsVideo { get; set; }
    [ObservableProperty] public partial bool IsFilmOrSeries { get; set; }
    [ObservableProperty] public partial string MediaKindBadgeText { get; set; } = "NOW PLAYING";
    [ObservableProperty] public partial string DetailsCardTitle { get; set; } = "Video Details";
    [ObservableProperty] public partial string SubtitleText { get; set; } = "Select a track to begin";
    [ObservableProperty] public partial bool HasSubtitle { get; set; } = true;
    [ObservableProperty] public partial string SecondaryInfoText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasSecondaryInfo { get; set; }
    [ObservableProperty] public partial string DisplayDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasDescription { get; set; }
    [ObservableProperty] public partial bool ShowVideoOverview { get; set; }

    [ObservableProperty] public partial string ResolutionText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasResolution { get; set; }
    [ObservableProperty] public partial string CodecText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasCodec { get; set; }
    [ObservableProperty] public partial string FrameRateDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasFrameRate { get; set; }
    [ObservableProperty] public partial string HdrDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasHdrBadge { get; set; }

    [ObservableProperty] public partial string AudioTracksDisplay { get; set; } = "Default";
    [ObservableProperty] public partial string SubtitlesDisplay { get; set; } = "None";
    [ObservableProperty] public partial bool HasSubtitles { get; set; }
    [ObservableProperty] public partial bool ShowSubtitlesRow { get; set; } = true;
    [ObservableProperty] public partial string FormatDisplay { get; set; } = string.Empty;

    public bool IsAudio => !IsVideo && _playback.CurrentTrack != null;

    public NowPlayingViewModel(PlaybackViewModel playback)
    {
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _playbackPropertyChangedHandler = OnPlaybackPropertyChanged;
        _playback.Session.StateChanged += OnStateChanged;
        _playback.PropertyChanged += _playbackPropertyChangedHandler;
        SyncFromPlayback();
    }

    private void OnStateChanged(object? sender, EventArgs e) => SyncFromPlayback();

    private void OnPlaybackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaybackViewModel.CurrentTrack) or nameof(PlaybackViewModel.IsVideoPlayerActive))
        {
            SyncFromPlayback();
        }
    }

    private void OnObservedTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaItem.Title) or nameof(MediaItem.OfficialTitle) or
            nameof(MediaItem.Artist) or nameof(MediaItem.Album) or
            nameof(MediaItem.PosterUrl) or nameof(MediaItem.BackdropUrl) or nameof(MediaItem.LogoUrl) or
            nameof(MediaItem.Description) or nameof(MediaItem.SeriesTitle) or nameof(MediaItem.EpisodeTitle) or
            nameof(MediaItem.SeasonNumber) or nameof(MediaItem.EpisodeNumber) or
            nameof(MediaItem.Resolution) or nameof(MediaItem.Codec) or nameof(MediaItem.FrameRate) or
            nameof(MediaItem.HdrFormat) or nameof(MediaItem.AudioFormat) or
            nameof(MediaItem.AudioTracksSummary) or nameof(MediaItem.SubtitlesSummary) or
            nameof(MediaItem.ContainerFormat) or nameof(MediaItem.AspectRatio) or nameof(MediaItem.Duration) or
            nameof(MediaItem.Director) or nameof(MediaItem.ReleaseYear) or nameof(MediaItem.Genre) or
            nameof(MediaItem.FileSize) or nameof(MediaItem.FileExtension))
        {
            SyncFromPlayback();
        }
    }

    public void Dispose()
    {
        _playback.Session.StateChanged -= OnStateChanged;
        _playback.PropertyChanged -= _playbackPropertyChangedHandler;
        if (_observedTrack != null)
        {
            _observedTrack.PropertyChanged -= OnObservedTrackPropertyChanged;
            _observedTrack = null;
        }
    }

    public string? ResolveAmbientArtworkUrl(CardOrientation orientation)
    {
        if (_playback.CurrentTrack is not MediaItem track)
        {
            return null;
        }

        var (url, _) = TransportMiniPosterHelper.ResolveArtworkSelection(track, orientation);
        return url ?? track.PosterUrl ?? track.BackdropUrl;
    }

    private static bool IsKnownValue(string? value, params string[] ignoredDefaults)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var ignored in ignoredDefaults)
        {
            if (string.Equals(value.Trim(), ignored, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void SyncFromPlayback()
    {
        var track = _playback.CurrentTrack;
        if (!ReferenceEquals(_observedTrack, track))
        {
            if (_observedTrack != null)
            {
                _observedTrack.PropertyChanged -= OnObservedTrackPropertyChanged;
            }
            _observedTrack = track;
            if (_observedTrack != null)
            {
                _observedTrack.PropertyChanged += OnObservedTrackPropertyChanged;
            }
        }

        if (track is null)
        {
            Title = "Nothing playing";
            RawTitleTooltip = string.Empty;
            Artist = "Select a track to begin";
            Album = string.Empty;
            AccentColor = "#0078D4";
            PosterUrl = null;
            BackdropUrl = null;
            LocationRep = null;
            HasLocationRep = false;
            SourcePath = null;
            IsVideo = false;
            IsFilmOrSeries = false;
            MediaKindBadgeText = "NOW PLAYING";
            DetailsCardTitle = "Video Details";
            SubtitleText = "Select a track to begin";
            HasSubtitle = true;
            SecondaryInfoText = string.Empty;
            HasSecondaryInfo = false;
            DisplayDescription = string.Empty;
            HasDescription = false;
            ShowVideoOverview = false;
            ResolutionText = string.Empty;
            HasResolution = false;
            CodecText = string.Empty;
            HasCodec = false;
            FrameRateDisplay = string.Empty;
            HasFrameRate = false;
            HdrDisplay = string.Empty;
            HasHdrBadge = false;
            AudioTracksDisplay = "Default";
            SubtitlesDisplay = "None";
            HasSubtitles = false;
            ShowSubtitlesRow = true;
            FormatDisplay = string.Empty;
            OnPropertyChanged(nameof(IsAudio));
            return;
        }

        RawTitleTooltip = !string.IsNullOrWhiteSpace(track.SourcePath) ? track.SourcePath : track.Title;
        Artist = track.Artist;
        Album = track.Album;
        AccentColor = track.AccentColor;
        PosterUrl = track.PosterUrl;
        BackdropUrl = track.BackdropUrl;
        LocationRep = track.LocationRep;
        HasLocationRep = track.HasLocationRep;
        SourcePath = track.SourcePath;

        IsVideo = track.IsVideo;
        OnPropertyChanged(nameof(IsAudio));

        if (track.IsVideo)
        {
            bool isFilmOrSeries = VideoMetadataHelper.IsFilmOrSeries(track);
            IsFilmOrSeries = isFilmOrSeries;

            bool isEpisode = track.IsSeries ||
                             !string.IsNullOrWhiteSpace(track.SeriesTitle) ||
                             !string.IsNullOrWhiteSpace(track.EpisodeTitle) ||
                             VideoMetadataHelper.TryCreateEpisodeLookup(track) != null;

            MediaKindBadgeText = isEpisode
                ? "NOW PLAYING · EPISODE"
                : (isFilmOrSeries ? "NOW PLAYING · VIDEO" : "NOW PLAYING · CLIP");

            DetailsCardTitle = isFilmOrSeries ? "Video Details" : "Clip Details";

            // Resolve clean display title for films/series without mutating MediaItem.Title identity
            if (!string.IsNullOrWhiteSpace(track.OfficialTitle))
            {
                Title = track.OfficialTitle.Trim();
            }
            else if (isEpisode && !string.IsNullOrWhiteSpace(track.EpisodeTitle))
            {
                Title = track.EpisodeTitle.Trim();
            }
            else if (isFilmOrSeries)
            {
                string cleaned = VideoMetadataHelper.CleanVideoTitle(track.Title);
                Title = !string.IsNullOrWhiteSpace(cleaned) ? cleaned : track.Title;
            }
            else
            {
                string clipTitle = track.Title;
                if (!string.IsNullOrWhiteSpace(clipTitle) &&
                    !string.IsNullOrWhiteSpace(Path.GetExtension(clipTitle)) &&
                    !string.IsNullOrWhiteSpace(track.SourcePath))
                {
                    clipTitle = Path.GetFileNameWithoutExtension(clipTitle);
                }
                Title = clipTitle;
            }

            string? validDirector = (!VideoMetadataHelper.IsPlaceholderDirector(track.Director) &&
                                     IsKnownValue(track.Director, "Unknown", "Unknown Director"))
                ? track.Director!.Trim()
                : null;

            if (isEpisode)
            {
                string episodeCode = $"S{Math.Max(1, track.SeasonNumber)} E{Math.Max(1, track.EpisodeNumber)}";
                string baseSeries = !string.IsNullOrWhiteSpace(track.SeriesTitle)
                    ? $"{track.SeriesTitle} · {episodeCode}"
                    : $"Season {Math.Max(1, track.SeasonNumber)} · Episode {Math.Max(1, track.EpisodeNumber)}";

                if (!string.IsNullOrWhiteSpace(validDirector))
                {
                    SubtitleText = $"{baseSeries} • Directed by {validDirector}";
                }
                else if (!string.IsNullOrWhiteSpace(track.Artist) &&
                         !string.Equals(track.Artist, track.SeriesTitle, StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(track.Artist, "Unknown Artist", StringComparison.OrdinalIgnoreCase))
                {
                    SubtitleText = $"{baseSeries} • {track.Artist}";
                }
                else
                {
                    SubtitleText = baseSeries;
                }
            }
            else if (isFilmOrSeries && !string.IsNullOrWhiteSpace(validDirector))
            {
                SubtitleText = $"Directed by {validDirector}";
            }
            else if (IsKnownValue(track.Artist, "Unknown Artist", "Unknown") &&
                     !string.Equals(track.Artist, track.Title, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(track.Artist, Title, StringComparison.OrdinalIgnoreCase))
            {
                SubtitleText = track.Artist;
            }
            else
            {
                SubtitleText = IsKnownValue(track.Album, "Unknown Album", "Unknown") ? track.Album : string.Empty;
            }

            HasSubtitle = !string.IsNullOrWhiteSpace(SubtitleText);

            var metaParts = new List<string>(4);
            if (isFilmOrSeries)
            {
                if (IsKnownValue(track.ReleaseYear, "Unknown") && track.ReleaseYear!.Trim().Length == 4)
                    metaParts.Add(track.ReleaseYear.Trim());
                if (IsKnownValue(track.Genre, "Unknown"))
                    metaParts.Add(track.Genre!);
            }
            else
            {
                metaParts.Add("Local Video");
            }
            if (track.Duration.TotalSeconds > 0) metaParts.Add(track.DurationText);
            if (!isFilmOrSeries && track.FileSize > 0) metaParts.Add(track.FileSizeText);
            SecondaryInfoText = string.Join(" • ", metaParts);
            HasSecondaryInfo = !string.IsNullOrWhiteSpace(SecondaryInfoText);

            string? desc = track.Description;
            HasDescription = !string.IsNullOrWhiteSpace(desc);
            ShowVideoOverview = HasDescription || isFilmOrSeries;
            DisplayDescription = HasDescription
                ? desc!.Trim()
                : (isFilmOrSeries ? "Open Online Info or press Ctrl+I for full synopsis and cast." : string.Empty);

            HasResolution = IsKnownValue(track.Resolution, "Unknown", "0x0");
            ResolutionText = HasResolution ? track.Resolution! : string.Empty;

            HasCodec = IsKnownValue(track.Codec, "Unknown", "und");
            CodecText = HasCodec ? track.Codec! : string.Empty;

            HasFrameRate = track.FrameRate > 0.1;
            FrameRateDisplay = HasFrameRate ? track.FrameRateText : string.Empty;

            HasHdrBadge = IsKnownValue(track.HdrFormat, "SDR", "Unknown");
            HdrDisplay = HasHdrBadge ? track.HdrFormat! : string.Empty;

            AudioTracksDisplay = IsKnownValue(track.AudioTracksSummary, "Unknown")
                ? track.AudioTracksSummary!
                : (IsKnownValue(track.AudioFormat, "Unknown") ? track.AudioFormat! : "Default");

            HasSubtitles = IsKnownValue(track.SubtitlesSummary, "Unknown", "None");
            SubtitlesDisplay = HasSubtitles ? track.SubtitlesSummary! : "None";
            ShowSubtitlesRow = isFilmOrSeries || HasSubtitles;

            var fmtParts = new List<string>(4);
            if (IsKnownValue(track.ContainerFormat, "Unknown"))
            {
                fmtParts.Add(track.ContainerFormat!.TrimStart('.'));
            }
            else if (!string.IsNullOrWhiteSpace(track.FileExtension))
            {
                string ext = track.FileExtension.TrimStart('.').ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(ext)) fmtParts.Add($"{ext} Video");
            }
            if (IsKnownValue(track.AspectRatio, "Unknown")) fmtParts.Add(track.AspectRatio!);
            if (IsKnownValue(track.BitrateText, "Unknown") && track.Bitrate > 0) fmtParts.Add(track.BitrateText);
            else if (isFilmOrSeries && track.FileSize > 0) fmtParts.Add(track.FileSizeText);
            FormatDisplay = fmtParts.Count > 0 ? string.Join(" · ", fmtParts) : "Local / Stream Video";
        }
        else
        {
            Title = track.Title;
            IsFilmOrSeries = false;
            MediaKindBadgeText = "NOW PLAYING · AUDIO";
            DetailsCardTitle = "Audio Details";
            SubtitleText = IsKnownValue(track.Artist, "Unknown") ? track.Artist : "Unknown Artist";
            HasSubtitle = !string.IsNullOrWhiteSpace(SubtitleText);
            SecondaryInfoText = IsKnownValue(track.Album, "Unknown")
                ? track.Album
                : (track.Duration.TotalSeconds > 0 ? track.DurationText : string.Empty);
            HasSecondaryInfo = !string.IsNullOrWhiteSpace(SecondaryInfoText);

            DisplayDescription = string.Empty;
            HasDescription = false;
            ShowVideoOverview = false;
            ResolutionText = string.Empty;
            HasResolution = false;
            CodecText = string.Empty;
            HasCodec = false;
            FrameRateDisplay = string.Empty;
            HasFrameRate = false;
            HdrDisplay = string.Empty;
            HasHdrBadge = false;
            AudioTracksDisplay = "Default";
            SubtitlesDisplay = "None";
            HasSubtitles = false;
            ShowSubtitlesRow = true;
            FormatDisplay = string.Empty;
        }
    }
}
