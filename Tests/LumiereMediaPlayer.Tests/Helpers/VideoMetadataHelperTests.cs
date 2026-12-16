using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Helpers;

[TestClass]
public class VideoMetadataHelperTests
{
    private static Mock<ITmdbService> CreateStarWarsVisionsMock()
    {
        var mock = new Mock<ITmdbService>();

        var showMedia = new TmdbMedia
        {
            Id = 114478,
            Name = "Star Wars: Visions",
            Overview = "An anthology of animated short films celebrating Star Wars.",
            PosterPath = "/visions_poster.jpg",
            BackdropPath = "/visions_backdrop.jpg",
            FirstAirDate = "2021-09-22",
            VoteAverage = 7.8,
            GenreIds = new List<int> { 16, 10765 }
        };

        var tvDetails = new TmdbTvDetails
        {
            Id = 114478,
            Name = "Star Wars: Visions",
            Overview = "An anthology of animated short films celebrating Star Wars.",
            PosterPath = "/visions_poster.jpg",
            BackdropPath = "/visions_backdrop.jpg",
            FirstAirDate = "2021-09-22",
            Genres = new List<TmdbGenre> { new() { Id = 16, Name = "Animation" } },
            CreatedBy = new List<TmdbCreator> { new() { Id = 1, Name = "James Waugh" } },
            Seasons = new List<TmdbTvSeasonSummary>
            {
                new() { Id = 1, SeasonNumber = 1, Name = "Volume 1", EpisodeCount = 9 },
                new() { Id = 2, SeasonNumber = 2, Name = "Volume 2", EpisodeCount = 9 },
                new() { Id = 3, SeasonNumber = 3, Name = "Volume 3", EpisodeCount = 9 }
            }
        };

        var season1 = new TmdbSeasonDetailsResponse
        {
            Id = 1,
            Episodes = new List<TmdbEpisodeSummary>
            {
                new() { Id = 101, SeasonNumber = 1, EpisodeNumber = 1, Name = "The Duel", Overview = "A wandering Ronin protects a village.", StillPath = "/duel_still.jpg", AirDate = "2021-09-22" },
                new() { Id = 105, SeasonNumber = 1, EpisodeNumber = 5, Name = "The Ninth Jedi", Overview = "Sabersmith's daughter flees Jedi hunters.", StillPath = "/ninth_jedi_still.jpg", AirDate = "2021-09-22" },
                new() { Id = 106, SeasonNumber = 1, EpisodeNumber = 6, Name = "T0-B1", Overview = "A droid dreams of becoming a Jedi.", StillPath = "/t0b1_still.jpg", AirDate = "2021-09-22" },
                new() { Id = 108, SeasonNumber = 1, EpisodeNumber = 8, Name = "Lop & Ocho", Overview = "Two sisters clash over imperial rule.", StillPath = "/lop_ocho_still.jpg", AirDate = "2021-09-22" }
            }
        };

        var season2 = new TmdbSeasonDetailsResponse
        {
            Id = 2,
            Episodes = new List<TmdbEpisodeSummary>
            {
                new() { Id = 202, SeasonNumber = 2, EpisodeNumber = 2, Name = "Screecher's Reach", Overview = "Daal explores a haunted cave.", StillPath = "/screecher_still.jpg", AirDate = "2023-05-04" }
            }
        };

        var season3 = new TmdbSeasonDetailsResponse
        {
            Id = 3,
            Episodes = new List<TmdbEpisodeSummary>
            {
                new() { Id = 301, SeasonNumber = 3, EpisodeNumber = 1, Name = "The Duel: Payback", Overview = "The Ronin faces a vengeful Sith.", StillPath = "/duel_payback_still.jpg", AirDate = "2025-10-29" }
            }
        };

        mock.Setup(t => t.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<TmdbMedia>());

        mock.Setup(t => t.SearchTvShowsAsync(It.IsAny<string>(), It.IsAny<int?>()))
            .ReturnsAsync((string q, int? _) =>
                q.Contains("Star Wars Visions", StringComparison.OrdinalIgnoreCase)
                    ? new List<TmdbMedia> { showMedia }
                    : new List<TmdbMedia>());

        mock.Setup(t => t.GetTvFullDetailsAsync(114478, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tvDetails);

        mock.Setup(t => t.GetTvSeasonAsync(114478, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(season1);
        mock.Setup(t => t.GetTvSeasonAsync(114478, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(season2);
        mock.Setup(t => t.GetTvSeasonAsync(114478, 3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(season3);

        mock.Setup(t => t.GetTvEpisodeAsync(114478, 1, 1)).ReturnsAsync(new TmdbEpisode
        {
            Id = 101, SeasonNumber = 1, EpisodeNumber = 1, Name = "The Duel",
            Overview = "A wandering Ronin protects a village.", StillPath = "/duel_still.jpg", AirDate = "2021-09-22",
            Crew = new List<TmdbCrewMember> { new() { Name = "Takanobu Mizuno", Job = "Director" } }
        });
        mock.Setup(t => t.GetTvEpisodeAsync(114478, 1, 5)).ReturnsAsync(new TmdbEpisode
        {
            Id = 105, SeasonNumber = 1, EpisodeNumber = 5, Name = "The Ninth Jedi",
            Overview = "Sabersmith's daughter flees Jedi hunters.", StillPath = "/ninth_jedi_still.jpg", AirDate = "2021-09-22"
        });
        mock.Setup(t => t.GetTvEpisodeAsync(114478, 1, 8)).ReturnsAsync(new TmdbEpisode
        {
            Id = 108, SeasonNumber = 1, EpisodeNumber = 8, Name = "Lop & Ocho",
            Overview = "Two sisters clash over imperial rule.", StillPath = "/lop_ocho_still.jpg", AirDate = "2021-09-22",
            Crew = new List<TmdbCrewMember> { new() { Name = "Yuki Igarashi", Job = "Director" } }
        });
        mock.Setup(t => t.GetTvEpisodeAsync(114478, 3, 1)).ReturnsAsync(new TmdbEpisode
        {
            Id = 301, SeasonNumber = 3, EpisodeNumber = 1, Name = "The Duel: Payback",
            Overview = "The Ronin faces a vengeful Sith.", StillPath = "/duel_payback_still.jpg", AirDate = "2025-10-29"
        });

        mock.Setup(t => t.GetTvShowBackdropAndLogoAsync(114478))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/visions_clean.jpg", "https://image.tmdb.org/t/p/w500/visions_logo.png"));

        return mock;
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_ShowOnlyFilename_FallsBackToTvShowPoster()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-show-only",
            Title = "Star Wars - Visions",
            SourcePath = @"D:\Star Wars - Visions.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_poster.jpg", item.PosterUrl);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_logo.png", item.LogoUrl);
        Assert.AreEqual("Star Wars: Visions", item.OfficialTitle);
        Assert.AreEqual("2021", item.ReleaseYear);
        Assert.IsNull(item.SeriesTitle);
        Assert.IsNull(item.EpisodeTitle);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_ShowAndEpisodeNameFilename_ResolvesShowPosterAndEpisode()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-lop",
            Title = "Star Wars - Visions - Lop & Ocho",
            SourcePath = @"D:\Star Wars - Visions - Lop & Ocho.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_poster.jpg", item.PosterUrl);
        Assert.AreEqual("https://image.tmdb.org/t/p/w780/lop_ocho_still.jpg", item.EpisodeStillUrl);
        Assert.AreEqual("Star Wars: Visions", item.SeriesTitle);
        Assert.AreEqual(1, item.SeasonNumber);
        Assert.AreEqual(8, item.EpisodeNumber);
        Assert.AreEqual("Lop & Ocho", item.EpisodeTitle);
        Assert.AreEqual("Lop & Ocho", item.OfficialTitle);
        Assert.AreEqual("Yuki Igarashi", item.Director);
        Assert.AreEqual("2021", item.ReleaseYear);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_ShowFolderAndBareEpisodeName_PrefersShowOverCoincidentalMovie()
    {
        var mock = CreateStarWarsVisionsMock();
        mock.Setup(t => t.SearchMoviesAsync("The Duel", It.IsAny<int?>()))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 999999, Title = "The Duel", PosterPath = "/wrong_movie.jpg", ReleaseDate = "2016-06-24" }
            });

        var item = new MediaItem
        {
            Id = "visions-folder-duel",
            Title = "The Duel",
            SourcePath = @"D:\Star Wars - Visions\The Duel.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_poster.jpg", item.PosterUrl);
        Assert.AreEqual("Star Wars: Visions", item.SeriesTitle);
        Assert.AreEqual(1, item.SeasonNumber);
        Assert.AreEqual(1, item.EpisodeNumber);
        Assert.AreEqual("The Duel", item.EpisodeTitle);
        mock.Verify(t => t.SearchMoviesAsync("The Duel", It.IsAny<int?>()), Times.Never);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_SeasonSubfolderAndMultiWordEpisode_ResolvesExactSeasonAndEpisode()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-s3e1",
            Title = "The Duel - Payback",
            SourcePath = @"D:\Star Wars - Visions\Season 3\The Duel - Payback.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_poster.jpg", item.PosterUrl);
        Assert.AreEqual("Star Wars: Visions", item.SeriesTitle);
        Assert.AreEqual(3, item.SeasonNumber);
        Assert.AreEqual(1, item.EpisodeNumber);
        Assert.AreEqual("The Duel: Payback", item.EpisodeTitle);
        Assert.AreEqual("2025", item.ReleaseYear);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_DotSeparatedShowAndEpisode_ResolvesViaWordSplit()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-dots",
            Title = "Star.Wars.Visions.The.Ninth.Jedi",
            SourcePath = @"D:\Star.Wars.Visions.The.Ninth.Jedi.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/visions_poster.jpg", item.PosterUrl);
        Assert.AreEqual("Star Wars: Visions", item.SeriesTitle);
        Assert.AreEqual(1, item.SeasonNumber);
        Assert.AreEqual(5, item.EpisodeNumber);
        Assert.AreEqual("The Ninth Jedi", item.EpisodeTitle);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_SeparatorTitleWithSharedWord_ResolvesEpisodeBeforeShowOnlyFallback()
    {
        var mock = new Mock<ITmdbService>();
        var knightShow = new TmdbMedia
        {
            Id = 224372,
            Name = "A Knight of the Seven Kingdoms",
            PosterPath = "/knight_poster.jpg",
            FirstAirDate = "2026-01-18"
        };

        mock.Setup(t => t.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<int?>()))
            .ReturnsAsync(new List<TmdbMedia>());
        mock.Setup(t => t.SearchTvShowsAsync(It.IsAny<string>(), It.IsAny<int?>()))
            .ReturnsAsync((string q, int? _) =>
                q.Contains("Knight of the Seven Kingdoms", StringComparison.OrdinalIgnoreCase)
                    ? new List<TmdbMedia> { knightShow }
                    : new List<TmdbMedia>());
        mock.Setup(t => t.GetTvFullDetailsAsync(224372, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbTvDetails
            {
                Id = 224372,
                Name = "A Knight of the Seven Kingdoms",
                Seasons = new List<TmdbTvSeasonSummary> { new() { SeasonNumber = 1, EpisodeCount = 6 } }
            });
        mock.Setup(t => t.GetTvSeasonAsync(224372, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbSeasonDetailsResponse
            {
                Episodes = new List<TmdbEpisodeSummary>
                {
                    new() { Id = 4, SeasonNumber = 1, EpisodeNumber = 4, Name = "Seven", StillPath = "/seven_still.jpg", AirDate = "2026-02-08" }
                }
            });
        mock.Setup(t => t.GetTvShowBackdropAndLogoAsync(224372))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/knight_bg.jpg", "https://image.tmdb.org/t/p/w500/knight_logo.png"));

        var item = new MediaItem
        {
            Id = "knight-seven",
            Title = "A Knight of the Seven Kingdoms - Seven",
            SourcePath = @"D:\A Knight of the Seven Kingdoms - Seven.mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/knight_poster.jpg", item.PosterUrl);
        Assert.AreEqual("A Knight of the Seven Kingdoms", item.SeriesTitle);
        Assert.AreEqual(1, item.SeasonNumber);
        Assert.AreEqual(4, item.EpisodeNumber);
        Assert.AreEqual("Seven", item.EpisodeTitle);
        Assert.AreEqual("https://image.tmdb.org/t/p/w780/seven_still.jpg", item.EpisodeStillUrl);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_RegularMovieInGenericFolder_UsesMovieSearchWithoutTvFallback()
    {
        var mock = new Mock<ITmdbService>();
        var movie = new TmdbMedia
        {
            Id = 27205,
            Title = "Inception",
            PosterPath = "/inception.jpg",
            ReleaseDate = "2010-07-16"
        };

        mock.Setup(t => t.SearchMoviesAsync("Inception", It.IsAny<int?>()))
            .ReturnsAsync(new List<TmdbMedia> { movie });
        mock.Setup(t => t.GetMovieFullDetailsAsync(27205, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbMovieDetails
            {
                Id = 27205,
                Title = "Inception",
                PosterPath = "/inception.jpg",
                ReleaseDate = "2010-07-16"
            });
        mock.Setup(t => t.GetMovieBackdropAndLogoAsync(27205))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/inception_bg.jpg", "https://image.tmdb.org/t/p/w500/inception_logo.png"));

        var item = new MediaItem
        {
            Id = "inception",
            Title = "Inception (2010)",
            SourcePath = @"D:\Movies\Inception (2010).mkv",
            FileExtension = ".mkv",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsTrue(updated);
        Assert.AreEqual("https://image.tmdb.org/t/p/w500/inception.jpg", item.PosterUrl);
        Assert.AreEqual("Inception", item.OfficialTitle);
        Assert.IsNull(item.SeriesTitle);
        mock.Verify(t => t.SearchTvShowsAsync(It.IsAny<string>(), It.IsAny<int?>()), Times.Never);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_PersonalRecording_NeverQueriesTmdb()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "rec-1",
            Title = "Screen Recording - Lop & Ocho",
            SourcePath = @"C:\Users\Sourav\OneDrive\Videos\Captures\Screen Recording - Lop & Ocho.mp4",
            FileExtension = ".mp4",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsFalse(updated);
        mock.Verify(t => t.SearchMoviesAsync(It.IsAny<string>(), It.IsAny<int?>()), Times.Never);
        mock.Verify(t => t.SearchTvShowsAsync(It.IsAny<string>(), It.IsAny<int?>()), Times.Never);
    }

    [TestMethod]
    public async Task PopulateTmdbDataAsync_AlreadyPopulatedShowOnlyItem_SkipsRedundantFetch()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-cached",
            Title = "Star Wars - Visions",
            SourcePath = @"D:\Star Wars - Visions.mkv",
            PosterUrl = "https://image.tmdb.org/t/p/w500/visions_poster.jpg",
            LogoUrl = "https://image.tmdb.org/t/p/w500/visions_logo.png",
            OfficialTitle = "Star Wars: Visions",
            Director = "James Waugh",
            Description = "An animated anthology of short films.",
            ReleaseYear = "2021",
            Kind = MediaKind.Video
        };

        bool updated = await VideoMetadataHelper.PopulateTmdbDataAsync(item, mock.Object);

        Assert.IsFalse(updated);
        mock.Verify(t => t.SearchTvShowsAsync(It.IsAny<string>(), It.IsAny<int?>()), Times.Never);
    }

    [TestMethod]
    public async Task ResolveInternetMetadataMatchAsync_UnnumberedShowAndEpisode_ReturnsTvShowMatch()
    {
        var mock = CreateStarWarsVisionsMock();
        var item = new MediaItem
        {
            Id = "visions-player",
            Title = "Star Wars - Visions - Lop & Ocho",
            SourcePath = @"D:\Star Wars - Visions - Lop & Ocho.mkv",
            Kind = MediaKind.Video
        };

        var (bestMatch, isTvShow, _) = await VideoMetadataHelper.ResolveInternetMetadataMatchAsync(item, mock.Object);

        Assert.IsNotNull(bestMatch);
        Assert.IsTrue(isTvShow);
        Assert.AreEqual(114478, bestMatch.Id);
    }
}
