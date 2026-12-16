using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using LumiereMediaPlayer.ViewModels.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class SettingsAndDspWiringTests
{
    private sealed class ImmediateDispatcherQueue : IUiDispatcherQueue
    {
        public bool HasThreadAccess => true;
        public bool TryEnqueue(Action action)
        {
            action();
            return true;
        }
        public System.Threading.Tasks.Task EnqueueAsync(Action action)
        {
            action();
            return System.Threading.Tasks.Task.CompletedTask;
        }
        public System.Threading.Tasks.Task<T> EnqueueAsync<T>(Func<T> func)
            => System.Threading.Tasks.Task.FromResult(func());
        public System.Threading.Tasks.Task<T> EnqueueAsync<T>(Func<System.Threading.Tasks.Task<T>> asyncFunc)
            => asyncFunc();
    }

    private static string GetProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LumiereMediaPlayer.csproj")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? string.Empty;
    }

    [TestMethod]
    public void AudioDspManager_PresetCurves_GainConversion_Reverb_And_Limiter_AreValidAndDistinct()
    {
        var rock = AudioDspManager.GetPresetGainsDb(EqualizerPreset.Rock);
        var flat = AudioDspManager.GetPresetGainsDb(EqualizerPreset.Flat);
        Assert.AreEqual(AudioDspManager.BandCount, rock.Length);
        Assert.AreEqual(AudioDspManager.BandCount, flat.Length);
        Assert.IsTrue(rock[0] > 0f && rock[9] > 0f);
        CollectionAssert.AreEqual(new float[10], flat);

        // Gain dB -> XAudio2 linear multiplier [0.126, 7.94], 0dB == 1.0
        Assert.AreEqual(1.0, AudioDspManager.DbToLinearGain(0.0), 1e-6);
        Assert.IsTrue(AudioDspManager.DbToLinearGain(12.0) > 3.9 && AudioDspManager.DbToLinearGain(12.0) <= 7.94);
        Assert.IsTrue(AudioDspManager.DbToLinearGain(-12.0) >= 0.126 && AudioDspManager.DbToLinearGain(-12.0) < 0.26);
        Assert.AreEqual(1.0, AudioDspManager.DbToLinearGain(double.NaN), 1e-6);

        // CSV parsing clamps extreme out-of-range inputs cleanly
        var parsed = AudioDspManager.ParseCustomGainsDb("-99, 6, invalid, 18, -3");
        Assert.AreEqual(-12f, parsed[0]);
        Assert.AreEqual(6f, parsed[1]);
        Assert.AreEqual(0f, parsed[2]);
        Assert.AreEqual(12f, parsed[3]);
        Assert.AreEqual(-3f, parsed[4]);

        // Limiter bounds match xapofx.h (Loudness 1..1800, Release 1..20)
        var (loudness, release) = AudioDspManager.GetNightModeLimiterParameters(true);
        Assert.IsTrue(loudness is >= 1 and <= 1800 && loudness < 1000);
        Assert.IsTrue(release is >= 1 and <= 20);

        // Every Reverb preset except "None" is enabled and Auditorium differs from Cave and Concert Hall
        var noneRev = AudioDspManager.GetReverbParameters("None");
        var auditorium = AudioDspManager.GetReverbParameters("Auditorium");
        var hall = AudioDspManager.GetReverbParameters("Concert Hall");
        var cave = AudioDspManager.GetReverbParameters("Cave");
        Assert.IsFalse(noneRev.IsEnabled);
        Assert.IsTrue(auditorium.IsEnabled && hall.IsEnabled && cave.IsEnabled);
        Assert.AreNotEqual(auditorium.DecayTime, hall.DecayTime);
        Assert.AreNotEqual(auditorium.RoomSize, cave.RoomSize);
    }

    [TestMethod]
    public void AudioDspManager_BuildProfile_And_TrackEligibility_WorkAsExpected()
    {
        var settings = new AppSettings();
        Assert.IsFalse(AudioDspManager.BuildProfile(settings).HasActiveDsp);

        settings.Equalizer = EqualizerPreset.Custom;
        settings.CustomEqualizerGains = "0,0,0,0,0,0,0,0,0,0";
        Assert.IsFalse(AudioDspManager.BuildProfile(settings).HasActiveDsp);

        settings.VoiceClarityEnabled = true;
        Assert.IsTrue(AudioDspManager.BuildProfile(settings).HasActiveDsp);

        settings.VoiceClarityEnabled = false;
        settings.NightModeEnabled = true;
        Assert.IsTrue(AudioDspManager.BuildProfile(settings).HasActiveDsp);

        settings.NightModeEnabled = false;
        settings.SelectedReverbPreset = "Small Room";
        Assert.IsTrue(AudioDspManager.BuildProfile(settings).HasActiveDsp);

        // Adaptive HLS & Lumex loopback streams bypass dual AudioGraph routing safely
        Assert.IsFalse(AudioDspManager.CanRouteTrackThroughDspGraph(new MediaItem { Album = "Lumex P2P", SourcePath = "http://127.0.0.1:9000/stream.mp4" }));
        Assert.IsFalse(AudioDspManager.CanRouteTrackThroughDspGraph(new MediaItem { SourcePath = "https://example.com/live/master.m3u8" }));
        Assert.IsTrue(AudioDspManager.CanRouteTrackThroughDspGraph(new MediaItem { SourcePath = @"C:\Music\track.flac" }));
        Assert.IsTrue(AudioDspManager.CanRouteTrackThroughDspGraph(new MediaItem { SourcePath = @"C:\Videos\movie.mkv", Kind = MediaKind.Video }));
    }

    [TestMethod]
    public void ColorBlindCompensationMatrices_PreserveGrayLuminance_AndIdentityForOff()
    {
        var off = AccessibilityHelper.GetColorBlindCompensationMatrixValues(ColorBlindMode.Off);
        Assert.AreEqual(20, off.Length);
        Assert.AreEqual(1f, off[0]);
        Assert.AreEqual(1f, off[5]);
        Assert.AreEqual(1f, off[10]);
        Assert.AreEqual(1f, off[15]);

        foreach (var mode in new[] { ColorBlindMode.Protanopia, ColorBlindMode.Deuteranopia, ColorBlindMode.Tritanopia })
        {
            var m = AccessibilityHelper.GetColorBlindCompensationMatrixValues(mode);
            Assert.AreEqual(20, m.Length);
            Assert.AreEqual(1f, m[15], 1e-4f);
            // Column sums (white RGB -> RGB preservation) must stay balanced at ~1.0
            Assert.AreEqual(1.0f, m[0] + m[4] + m[8], 0.02f, $"R column sum drifted for {mode}");
            Assert.AreEqual(1.0f, m[1] + m[5] + m[9], 0.02f, $"G column sum drifted for {mode}");
            Assert.AreEqual(1.0f, m[2] + m[6] + m[10], 0.02f, $"B column sum drifted for {mode}");
        }
    }

    [TestMethod]
    public void SettingsViewModels_BindReverb_TextScale_Version_And_LanguageExtensions()
    {
        var settings = new AppSettings();
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.SetupGet(s => s.Current).Returns(settings);
        var dispatcher = new ImmediateDispatcherQueue();

        var audioVm = new AudioSettingsViewModel(mockSettings.Object, dispatcher)
        {
            SelectedEqualizer = EqualizerPreset.BassBoost,
            SelectedReverbPresetIndex = 4 // Concert Hall
        };

        Assert.AreEqual("6,5,4,2,0,0,0,0,0,0", settings.CustomEqualizerGains);
        Assert.AreEqual("Concert Hall", settings.SelectedReverbPreset);
        Assert.AreEqual("Concert Hall", audioVm.SelectedReverbPreset);

        var streamingVm = new StreamingSettingsViewModel(mockSettings.Object, dispatcher);
        streamingVm.SelectedAiTranslationLanguageIndex = 8;
        Assert.AreEqual("English", settings.AiTranslationTargetLanguage);
        streamingVm.SelectedAiTranslationLanguageIndex = 9;
        Assert.AreEqual("Korean", settings.AiTranslationTargetLanguage);

        var generalVm = new GeneralSettingsViewModel(mockSettings.Object)
        {
            TextScale = 1.25
        };
        Assert.AreEqual("125%", generalVm.TextScaleText);
        Assert.IsFalse(generalVm.AppVersionDisplay.StartsWith("Version 1.0  ", StringComparison.Ordinal),
            "AppVersionDisplay should reflect package/assembly version rather than hardcoded 1.0");
    }

    [TestMethod]
    public void DisconnectedControlsAndSettingsWiring_VerifiedAcrossSourceFiles()
    {
        var root = GetProjectRoot();
        Assert.IsFalse(string.IsNullOrEmpty(root));

        var settingsServiceCs = File.ReadAllText(Path.Combine(root, "Services", "SettingsService.cs"));
        Assert.IsTrue(settingsServiceCs.Contains("CreateShellShortcutsKey"));
        Assert.IsTrue(settingsServiceCs.Contains("LumexTurnCredential"));
        Assert.IsTrue(settingsServiceCs.Contains("LumexCustomTurnUsernameKey"));
        Assert.IsTrue(settingsServiceCs.Contains("Helpers.SecureStorageHelper.DeleteSecret(\"LumexTurnCredential\")"));

        var nowPlayingCs = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml.cs"));
        Assert.IsTrue(nowPlayingCs.Contains("AiLyricsTranslationEnabled"));
        Assert.IsTrue(nowPlayingCs.Contains("TranslateLoadedLyricsAsync"));

        var settingsXaml = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml"));
        Assert.IsTrue(settingsXaml.Contains("IsEnabled=\"{x:Bind ViewModel.CrossfadeEnabled, Mode=OneWay}\""));
        Assert.IsTrue(settingsXaml.Contains("SelectedReverbPresetIndex"));
        Assert.IsTrue(settingsXaml.Contains("EnableSwipeNavigation"));
        Assert.IsTrue(settingsXaml.Contains("TextScaleText"));
        Assert.IsTrue(settingsXaml.Contains("AppVersionDisplay"));
        Assert.IsTrue(settingsXaml.Contains("ms-windows-store://review/?ProductId=9NV07HCWPJLN"));
        Assert.IsTrue(settingsXaml.Contains("Key=\"F\" Modifiers=\"Control\""));
        Assert.IsFalse(settingsXaml.Contains("PeakBrightnessNits"));

        var settingsCs = File.ReadAllText(Path.Combine(root, "Pages", "SettingsPage.xaml.cs"));
        Assert.IsFalse(settingsCs.Contains("Real-time HDR decoding"));
        Assert.IsTrue(settingsCs.Contains("Reverb environment"));
        Assert.IsTrue(settingsCs.Contains("Horizontal swipe navigation"));

        var gesturesCs = File.ReadAllText(Path.Combine(root, "MainWindow.Gestures.cs"));
        Assert.IsFalse(gesturesCs.Contains("dependencyObject2 is Page"));
        Assert.IsFalse(gesturesCs.Contains("dependencyObject2 is Frame"));
        Assert.IsTrue(gesturesCs.Contains("Math.Abs(dy) * 1.5"));
    }

    [TestMethod]
    public void TransportBar_MiniPosterSelection_And_Dimensions_ReflectCardOrientation()
    {
        var videoWithBoth = new MediaItem
        {
            Id = "v1",
            Kind = MediaKind.Video,
            PosterUrl = "https://example.com/poster_2x3.jpg",
            BackdropUrl = "https://example.com/backdrop_16x9.jpg"
        };
        var audioWithPoster = new MediaItem
        {
            Id = "a1",
            Kind = MediaKind.Audio,
            PosterUrl = "https://example.com/album.jpg",
            BackdropUrl = "https://example.com/banner.jpg"
        };

        var (horizUrl, horizEmbedded) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ResolveArtworkSelection(
            videoWithBoth, CardOrientation.Horizontal);
        Assert.AreEqual("https://example.com/backdrop_16x9.jpg", horizUrl);
        Assert.IsFalse(horizEmbedded);

        var (vertUrl, vertEmbedded) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ResolveArtworkSelection(
            videoWithBoth, CardOrientation.Vertical);
        Assert.AreEqual("https://example.com/poster_2x3.jpg", vertUrl);
        Assert.IsFalse(vertEmbedded);

        var (audioUrl, _) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ResolveArtworkSelection(
            audioWithPoster, CardOrientation.Horizontal);
        Assert.AreEqual("https://example.com/album.jpg", audioUrl);

        // Static poster reflects selected orientation when video is on screen (isMiniVideoActive == false)
        var (wVert, hVert) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ComputeDimensions(
            48.0, isMiniVideoActive: false, isVideoTrack: true, CardOrientation.Vertical);
        Assert.AreEqual(32.0, wVert);
        Assert.AreEqual(48.0, hVert);

        var (wHoriz, hHoriz) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ComputeDimensions(
            48.0, isMiniVideoActive: false, isVideoTrack: true, CardOrientation.Horizontal);
        Assert.AreEqual(85.0, wHoriz);
        Assert.AreEqual(48.0, hHoriz);

        // Live mini-preview always uses 16:9 regardless of CardOrientation, and audio stays 1:1
        var (wLive, _) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ComputeDimensions(
            48.0, isMiniVideoActive: true, isVideoTrack: true, CardOrientation.Vertical);
        Assert.AreEqual(85.0, wLive);

        var (wAudio, hAudio) = LumiereMediaPlayer.Controls.TransportMiniPosterHelper.ComputeDimensions(
            48.0, isMiniVideoActive: false, isVideoTrack: false, CardOrientation.Horizontal);
        Assert.AreEqual(48.0, wAudio);
        Assert.AreEqual(48.0, hAudio);
    }

    [TestMethod]
    public void MiniPreview_SettingsNavigation_And_FrameServerSync_AreProperlyWired()
    {
        var root = GetProjectRoot();
        Assert.IsFalse(string.IsNullOrEmpty(root));

        var navCs = File.ReadAllText(Path.Combine(root, "MainWindow.Navigation.cs"));
        int settingsStart = navCs.IndexOf("public void NavigateToSettingsPage(", StringComparison.Ordinal);
        int settingsEnd = navCs.IndexOf("private void NavigateToHome(", StringComparison.Ordinal);
        Assert.IsTrue(settingsStart > 0 && settingsEnd > settingsStart);
        var settingsNavBody = navCs.Substring(settingsStart, settingsEnd - settingsStart);
        Assert.IsFalse(settingsNavBody.Contains("IsVideoPlayerActive = false"),
            "Opening Settings must not turn off IsVideoPlayerActive and kill the transport bar mini-preview");

        var mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        int syncStart = mainCs.IndexOf("private void SyncFloatingVideoPlayer(", StringComparison.Ordinal);
        Assert.IsTrue(syncStart > 0);
        var syncBody = mainCs.Substring(syncStart);
        Assert.IsTrue(syncBody.Contains("GlobalVideoPlayer.SetMediaPlayer(_playback.Session.MediaPlayer)"));
        Assert.IsTrue(syncBody.Contains("SyncFrameServerVideoSurfaceFast()"));
    }

    [TestMethod]
    public void NowPlayingViewModel_AdaptsCleanlyBetweenIdleAudioMovieAndEpisode()
    {
        var sessionMock = new Mock<IPlaybackSession>();
        var queue = new System.Collections.Generic.List<MediaItem>();
        sessionMock.SetupGet(s => s.Queue).Returns(queue);
        MediaItem? activeTrack = null;
        sessionMock.SetupGet(s => s.CurrentTrack).Returns(() => activeTrack);

        using var playbackVm = new PlaybackViewModel(sessionMock.Object);
        using var npVm = new NowPlayingViewModel(playbackVm);

        // Idle
        Assert.IsFalse(npVm.IsVideo);
        Assert.IsFalse(npVm.IsAudio);
        Assert.AreEqual("NOW PLAYING", npVm.MediaKindBadgeText);

        // Audio track
        activeTrack = new MediaItem
        {
            Id = "song1",
            Kind = MediaKind.Audio,
            Title = "Midnight City",
            Artist = "M83",
            Album = "Hurry Up, We're Dreaming",
            Duration = TimeSpan.FromMinutes(4),
            PosterUrl = "https://example.com/album.jpg"
        };
        sessionMock.Raise(s => s.StateChanged += null, EventArgs.Empty);

        Assert.IsFalse(npVm.IsVideo);
        Assert.IsTrue(npVm.IsAudio);
        Assert.AreEqual("NOW PLAYING · AUDIO", npVm.MediaKindBadgeText);
        Assert.AreEqual("M83", npVm.SubtitleText);
        Assert.AreEqual("Hurry Up, We're Dreaming", npVm.SecondaryInfoText);
        Assert.IsFalse(npVm.HasResolution);
        Assert.IsFalse(npVm.HasHdrBadge);

        // Movie video track
        activeTrack = new MediaItem
        {
            Id = "movie1",
            Kind = MediaKind.Video,
            Title = "Interstellar",
            Director = "Christopher Nolan",
            ReleaseYear = "2014",
            Genre = "Sci-Fi",
            Duration = TimeSpan.FromMinutes(169),
            PosterUrl = "https://example.com/interstellar_poster.jpg",
            BackdropUrl = "https://example.com/interstellar_backdrop.jpg",
            Resolution = "3840x2160",
            Codec = "HEVC",
            FrameRate = 23.976,
            HdrFormat = "HDR10",
            AudioTracksSummary = "English 5.1 DTS-HD",
            SubtitlesSummary = "English, Spanish"
        };
        sessionMock.Raise(s => s.StateChanged += null, EventArgs.Empty);

        Assert.IsTrue(npVm.IsVideo);
        Assert.IsFalse(npVm.IsAudio);
        Assert.AreEqual("NOW PLAYING · VIDEO", npVm.MediaKindBadgeText);
        Assert.IsTrue(npVm.SubtitleText.Contains("Christopher Nolan"));
        Assert.IsTrue(npVm.SecondaryInfoText.Contains("2014") && npVm.SecondaryInfoText.Contains("Sci-Fi"));
        Assert.AreEqual("3840x2160", npVm.ResolutionText);
        Assert.IsTrue(npVm.HasResolution);
        Assert.AreEqual("HEVC", npVm.CodecText);
        Assert.IsTrue(npVm.HasHdrBadge);
        Assert.AreEqual("HDR10", npVm.HdrDisplay);
        Assert.AreEqual("English 5.1 DTS-HD", npVm.AudioTracksDisplay);
        Assert.AreEqual("English, Spanish", npVm.SubtitlesDisplay);
        Assert.AreEqual("https://example.com/interstellar_backdrop.jpg",
            npVm.ResolveAmbientArtworkUrl(CardOrientation.Horizontal));
        Assert.AreEqual("https://example.com/interstellar_poster.jpg",
            npVm.ResolveAmbientArtworkUrl(CardOrientation.Vertical));

        // TV Episode track
        activeTrack = new MediaItem
        {
            Id = "ep1",
            Kind = MediaKind.Video,
            Title = "Chapter 1",
            SeriesTitle = "The Mandalorian",
            SeasonNumber = 1,
            EpisodeNumber = 1,
            EpisodeTitle = "Chapter 1",
            PosterUrl = "https://example.com/mando.jpg"
        };
        sessionMock.Raise(s => s.StateChanged += null, EventArgs.Empty);

        Assert.IsTrue(npVm.IsVideo);
        Assert.AreEqual("NOW PLAYING · EPISODE", npVm.MediaKindBadgeText);
        Assert.IsTrue(npVm.SubtitleText.Contains("The Mandalorian") && npVm.SubtitleText.Contains("S1 E1"));
    }

    [TestMethod]
    public void NowPlayingPage_VideoTheaterStage_And_MainWindowUnifiedDocking_AreWired()
    {
        var root = GetProjectRoot();
        Assert.IsFalse(string.IsNullOrEmpty(root));

        var npXaml = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml"));
        Assert.IsTrue(npXaml.Contains("x:Name=\"NowPlayingVideoStagePanel\""));
        Assert.IsTrue(npXaml.Contains("x:Name=\"NowPlayingVideoContainer\""));
        Assert.IsTrue(npXaml.Contains("x:Name=\"NowPlayingVideoHost\""));
        Assert.IsTrue(npXaml.Contains("x:Name=\"VideoPosterCard\""));
        Assert.IsTrue(npXaml.Contains("x:Name=\"VideoDetailsCard\""));

        var npCs = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml.cs"));
        Assert.IsTrue(npCs.Contains("IVideoStagePage"));
        Assert.IsTrue(npCs.Contains("RenderVideoMetadataOverlayAsync"));
        Assert.IsTrue(npCs.Contains("UndockGlobalVideoPlayerToFloatingContainer"));

        var hostCs = File.ReadAllText(Path.Combine(root, "MainWindow.PlaybackHost.cs"));
        Assert.IsTrue(hostCs.Contains("ActiveVideoStagePage"));
        Assert.IsTrue(hostCs.Contains("DockGlobalVideoPlayerToPageHost"));
    }

    [TestMethod]
    public async Task VideoMetadataHelper_PopulateTmdbDataAsync_ResolvesRealDirectorAndHealsPlaceholder()
    {
        var tmdbMock = new Mock<ITmdbService>();
        tmdbMock.Setup(t => t.SearchMoviesAsync("The Mandalorian and Grogu", null))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new TmdbMedia
                {
                    Id = 123456,
                    Title = "The Mandalorian and Grogu",
                    ReleaseDate = "2026-05-22",
                    PosterPath = "/mando_poster.jpg",
                    BackdropPath = "/mando_backdrop.jpg",
                    Overview = "The evil Empire has fallen.",
                    GenreIds = new List<int> { 28, 12, 878 }
                }
            });
        tmdbMock.Setup(t => t.GetMovieFullDetailsAsync(123456, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbMovieDetails
            {
                Id = 123456,
                Title = "The Mandalorian and Grogu",
                ReleaseDate = "2026-05-22",
                Overview = "Din Djarin and Grogu embark on a New Republic mission.",
                PosterPath = "/mando_poster.jpg",
                BackdropPath = "/mando_backdrop.jpg",
                Genres = new List<TmdbGenre>
                {
                    new TmdbGenre { Id = 28, Name = "Action" },
                    new TmdbGenre { Id = 878, Name = "Science Fiction" }
                },
                Credits = new TmdbCreditsResponse
                {
                    Crew = new List<TmdbCrewMember>
                    {
                        new TmdbCrewMember { Id = 1, Name = "Jon Favreau", Job = "Director" },
                        new TmdbCrewMember { Id = 2, Name = "Ludwig Goransson", Job = "Original Music Composer" }
                    }
                }
            });
        tmdbMock.Setup(t => t.GetMovieBackdropAndLogoAsync(123456))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/mando_clean.jpg", "https://image.tmdb.org/t/p/w500/mando_logo.png"));

        var staleMovie = new MediaItem
        {
            Id = "stale-movie",
            Kind = MediaKind.Video,
            Title = "The.Mandalorian.and.Grogu.2026.IMAX.2160p.UHD.BluRay.x265",
            SourcePath = @"D:\Movies\The Mandalorian and Grogu (2026) IMAX (2160p UHD BluRay x265).mkv",
            PosterUrl = "https://image.tmdb.org/t/p/w500/old_poster.jpg",
            LogoUrl = "https://image.tmdb.org/t/p/w500/old_logo.png",
            Director = "Movie",
            ReleaseYear = "2026"
        };

        bool populated = await VideoMetadataHelper.PopulateTmdbDataAsync(staleMovie, tmdbMock.Object);
        Assert.IsTrue(populated);
        Assert.AreEqual("The Mandalorian and Grogu", staleMovie.OfficialTitle);
        Assert.AreEqual("Jon Favreau", staleMovie.Director);
        Assert.AreEqual("Action, Science Fiction", staleMovie.Genre);
        Assert.AreEqual("Din Djarin and Grogu embark on a New Republic mission.", staleMovie.Description);
        Assert.AreEqual("2026", staleMovie.ReleaseYear);

        tmdbMock.Setup(t => t.SearchTvShowsAsync("A Knight of the Seven Kingdoms", null))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new TmdbMedia
                {
                    Id = 224372,
                    Name = "A Knight of the Seven Kingdoms",
                    FirstAirDate = "2026-01-18",
                    PosterPath = "/knight_poster.jpg",
                    Overview = "Ser Duncan the Tall and Egg."
                }
            });
        tmdbMock.Setup(t => t.GetTvEpisodeAsync(224372, 1, 1))
            .ReturnsAsync(new TmdbEpisode
            {
                Id = 9001,
                Name = "The Hedge Knight",
                SeasonNumber = 1,
                EpisodeNumber = 1,
                AirDate = "2026-01-18",
                Overview = "Dunk attends the tourney at Ashford.",
                Crew = new List<TmdbCrewMember>
                {
                    new TmdbCrewMember { Id = 10, Name = "Owen Harris", Job = "Director" }
                }
            });
        tmdbMock.Setup(t => t.GetTvFullDetailsAsync(224372, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbTvDetails
            {
                Id = 224372,
                Name = "A Knight of the Seven Kingdoms",
                Genres = new List<TmdbGenre> { new TmdbGenre { Id = 18, Name = "Drama" } },
                CreatedBy = new List<TmdbCreator> { new TmdbCreator { Id = 20, Name = "George R. R. Martin" } }
            });
        tmdbMock.Setup(t => t.GetTvShowBackdropAndLogoAsync(224372))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/knight_bg.jpg", "https://image.tmdb.org/t/p/w500/knight_logo.png"));

        var staleEpisode = new MediaItem
        {
            Id = "stale-ep",
            Kind = MediaKind.Video,
            Title = "A Knight of the Seven Kingdoms S01E01",
            SourcePath = @"D:\Shows\A Knight of the Seven Kingdoms\S01E01.mkv",
            Director = "TV Episode S01E01"
        };

        bool epPopulated = await VideoMetadataHelper.PopulateTmdbDataAsync(staleEpisode, tmdbMock.Object);
        Assert.IsTrue(epPopulated);
        Assert.AreEqual("The Hedge Knight", staleEpisode.OfficialTitle);
        Assert.AreEqual("A Knight of the Seven Kingdoms", staleEpisode.SeriesTitle);
        Assert.AreEqual("Owen Harris", staleEpisode.Director);
        Assert.AreEqual("Drama", staleEpisode.Genre);
    }

    [TestMethod]
    public void NowPlayingViewModel_SuppressesPlaceholderDirectorAndAdaptsPersonalClips()
    {
        var sessionMock = new Mock<IPlaybackSession>();
        sessionMock.SetupGet(s => s.Queue).Returns(new List<MediaItem>());
        MediaItem? activeTrack = new MediaItem
        {
            Id = "stale-film",
            Kind = MediaKind.Video,
            Title = "The Mandalorian and Grogu (2026) IMAX (2160p UHD BluRay x265",
            Director = "Movie",
            ReleaseYear = "2026",
            Genre = "Action"
        };
        sessionMock.SetupGet(s => s.CurrentTrack).Returns(() => activeTrack);

        using var playbackVm = new PlaybackViewModel(sessionMock.Object);
        using var npVm = new NowPlayingViewModel(playbackVm);

        Assert.AreEqual("The Mandalorian and Grogu", npVm.Title);
        Assert.IsTrue(npVm.IsFilmOrSeries);
        Assert.IsFalse(npVm.SubtitleText.Contains("Movie", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(npVm.HasSubtitle);
        Assert.AreEqual("NOW PLAYING · VIDEO", npVm.MediaKindBadgeText);
        Assert.AreEqual("Video Details", npVm.DetailsCardTitle);

        activeTrack = new MediaItem
        {
            Id = "screen-rec",
            Kind = MediaKind.Video,
            Title = "Screen Recording 2026-04-05 18-00-00",
            SourcePath = @"C:\Users\User\Videos\Screen Recording 2026-04-05 18-00-00.mp4",
            FileExtension = ".mp4",
            ReleaseYear = "MP4",
            ContainerFormat = "MPEG-4 (.mp4)",
            Duration = TimeSpan.FromSeconds(85),
            FileSize = 15 * 1024 * 1024,
            SubtitlesSummary = "None"
        };
        sessionMock.Raise(s => s.StateChanged += null, EventArgs.Empty);

        Assert.IsTrue(npVm.IsVideo);
        Assert.IsFalse(npVm.IsFilmOrSeries);
        Assert.AreEqual("NOW PLAYING · CLIP", npVm.MediaKindBadgeText);
        Assert.AreEqual("Clip Details", npVm.DetailsCardTitle);
        Assert.IsFalse(npVm.HasSubtitle);
        Assert.IsFalse(npVm.ShowVideoOverview);
        Assert.IsFalse(npVm.ShowSubtitlesRow);
        Assert.IsTrue(npVm.SecondaryInfoText.Contains("Local Video"));
        Assert.IsFalse(npVm.SecondaryInfoText.Contains("MP4"));

        activeTrack.SubtitlesSummary = "1 Stream (SRT)";
        Assert.IsTrue(npVm.ShowSubtitlesRow);
        Assert.AreEqual("1 Stream (SRT)", npVm.SubtitlesDisplay);
    }

    [TestMethod]
    public void NowPlayingPage_Layout_BadgeAbovePoster_StreamAudioSubtitlesOrder_And_NoFps()
    {
        var root = GetProjectRoot();
        Assert.IsFalse(string.IsNullOrEmpty(root));

        var npXaml = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml"));
        int badgeIdx = npXaml.IndexOf("x:Name=\"MediaKindBadgeBorder\"", StringComparison.Ordinal);
        int headerGridIdx = npXaml.IndexOf("x:Name=\"NowPlayingHeaderGrid\"", StringComparison.Ordinal);
        int posterIdx = npXaml.IndexOf("x:Name=\"VideoPosterCard\"", StringComparison.Ordinal);
        Assert.IsTrue(badgeIdx > 0 && headerGridIdx > badgeIdx && posterIdx > headerGridIdx,
            "NOW PLAYING badge must sit aligned above NowPlayingHeaderGrid and VideoPosterCard");

        int detailsIdx = npXaml.IndexOf("x:Name=\"VideoDetailsCard\"", StringComparison.Ordinal);
        int streamIdx = npXaml.IndexOf("Text=\"Stream\"", detailsIdx, StringComparison.Ordinal);
        int audioIdx = npXaml.IndexOf("Text=\"Audio\"", detailsIdx, StringComparison.Ordinal);
        int subtitlesIdx = npXaml.IndexOf("Text=\"Subtitles\"", detailsIdx, StringComparison.Ordinal);
        Assert.IsTrue(streamIdx > detailsIdx && audioIdx > streamIdx && subtitlesIdx > audioIdx,
            "VideoDetailsCard rows must follow Stream -> Audio -> Subtitles order");

        Assert.IsFalse(npXaml.Contains("FrameRateDisplay"),
            "FPS badge must not be rendered on NowPlayingPage");

        Assert.IsTrue(npXaml.Contains("x:Name=\"NowPlayingVideoContainer\"") &&
                      npXaml.Contains("CornerRadius=\"12\"") &&
                      npXaml.Contains("CornerRadius=\"13\"") &&
                      npXaml.Contains("CornerRadius=\"10\""),
            "NowPlayingPage must preserve soft rounded Fluent 2 corner radii (12/10/8/capsule)");

        var npCs = File.ReadAllText(Path.Combine(root, "Pages", "NowPlayingPage.xaml.cs"));
        Assert.IsTrue(npCs.Contains("EnsureOnlineVideoDetailsAsync"));
        Assert.IsTrue(npCs.Contains("ApplyFullscreenButtonContrast"));
        Assert.IsTrue(npCs.Contains("if (!ViewModel.IsFilmOrSeries)"));

        var mainCs = File.ReadAllText(Path.Combine(root, "MainWindow.xaml.cs"));
        Assert.IsFalse(mainCs.Contains("layoutRoot?.ClearValue(Grid.CornerRadiusProperty)"),
            "MainWindow must never clear LayoutRoot's CornerRadius TemplateBinding on NavigationViewItem");
    }
}
