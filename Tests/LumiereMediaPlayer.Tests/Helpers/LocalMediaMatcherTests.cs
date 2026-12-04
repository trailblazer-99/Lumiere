using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Tests.Helpers
{
    [TestClass]
    public class LocalMediaMatcherTests
    {
        [TestMethod]
        public void CleanTitleForComparison_RemovesPunctuationAndQualityTokens()
        {
            string raw = "Dune.Part.Two.2024.2160p.UHD.BluRay.x265";
            string cleaned = LocalMediaMatcher.CleanTitleForComparison(raw);

            Assert.AreEqual("dune part two", cleaned);
        }

        [TestMethod]
        public void CleanTitleForComparison_HandlesAmpersandAndApostrophes()
        {
            string raw = "Lock, Stock & Two Smoking Barrels (1998)";
            string cleaned = LocalMediaMatcher.CleanTitleForComparison(raw);

            Assert.AreEqual("lock stock and two smoking barrels", cleaned);
        }

        [TestMethod]
        public void CleanTitleForComparison_StripsSeasonEpisodeTokens()
        {
            string raw = "Severance.S01E01.Good.News.About.Hell.1080p.webrip";
            string cleaned = LocalMediaMatcher.CleanTitleForComparison(raw);

            Assert.AreEqual("severance good news about hell", cleaned);
        }

        [TestMethod]
        public void IsTitleMatch_MatchesEquivalentTitles()
        {
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("Inception", "Inception (2010) [1080p]"));
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("Ted Lasso", "Ted Lasso S03E01"));
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("Interstellar", "interstellar"));
        }

        [TestMethod]
        public void IsTitleMatch_RejectsDifferentTitles()
        {
            Assert.IsFalse(LocalMediaMatcher.IsTitleMatch("The Batman", "Spider-Man"));
            Assert.IsFalse(LocalMediaMatcher.IsTitleMatch("Avatar", "The Matrix"));
            Assert.IsFalse(LocalMediaMatcher.IsTitleMatch(null, "Inception"));
            Assert.IsFalse(LocalMediaMatcher.IsTitleMatch("", ""));
        }

        [TestMethod]
        public void CleanTitleForComparison_StripsMultiDigitEpisodesAndAlternativeFormats()
        {
            Assert.AreEqual("severance", LocalMediaMatcher.CleanTitleForComparison("Severance.S01E12.1080p.mkv"));
            Assert.AreEqual("ted lasso rainbow", LocalMediaMatcher.CleanTitleForComparison("Ted Lasso - 2x15 - Rainbow.mkv"));
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("Ted Lasso", "Ted Lasso - 2x15 - Rainbow.mkv"));
            Assert.AreEqual("breaking bad", LocalMediaMatcher.CleanTitleForComparison("Breaking Bad Season 4 Episode 13"));
        }

        [TestMethod]
        public void IsTitleMatch_MatchesWithAndWithoutArticles()
        {
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("The Dark Knight", "Dark Knight"));
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("Dark Knight", "The Dark Knight (2008)"));
            Assert.IsTrue(LocalMediaMatcher.IsTitleMatch("A Beautiful Mind", "Beautiful Mind"));
        }

        [TestMethod]
        public void MatchesFileOrAncestors_MatchesDeeplyNestedFolderStructures()
        {
            string path1 = @"D:\Media\TV Shows\Severance\Season 1\S01E01.mkv";
            Assert.IsTrue(LocalMediaMatcher.MatchesFileOrAncestors("Severance", path1));

            string path2 = @"D:\Media\Movies\4K\Inception (2010)\Inception.2010.mkv";
            Assert.IsTrue(LocalMediaMatcher.MatchesFileOrAncestors("Inception", path2));
        }

        [TestMethod]
        public void VideoMetadataHelper_CleanTitleAndExtractYear_AccuratelyExtractsYearAndTitle()
        {
            var (title1, year1, isTv1) = VideoMetadataHelper.CleanTitleAndExtractYear("Dune.Part.Two.2024.1080p.mkv", null);
            Assert.AreEqual("Dune Part Two", title1);
            Assert.AreEqual(2024, year1);
            Assert.IsFalse(isTv1);

            var (title2, year2, isTv2) = VideoMetadataHelper.CleanTitleAndExtractYear("1917.mkv", null);
            Assert.AreEqual("1917", title2);
            Assert.IsFalse(isTv2);

            var (title3, year3, isTv3) = VideoMetadataHelper.CleanTitleAndExtractYear("Blade Runner 2049.mkv", null);
            Assert.AreEqual("Blade Runner 2049", title3);
            Assert.IsFalse(isTv3);

            var (title4, year4, isTv4) = VideoMetadataHelper.CleanTitleAndExtractYear("S01E05.mkv", @"D:\TV\Severance\Season 1\S01E05.mkv");
            Assert.AreEqual("Severance", title4);
            Assert.IsTrue(isTv4);

            var (title5, year5, isTv5) = VideoMetadataHelper.CleanTitleAndExtractYear("Inception (2010) [1080p] [BluRay] [YTS.MX].mp4", null);
            Assert.AreEqual("Inception", title5);
            Assert.AreEqual(2010, year5);
            Assert.IsFalse(isTv5);

            var (title6, year6, isTv6) = VideoMetadataHelper.CleanTitleAndExtractYear("Oppenheimer.2023.HDR.2160p.UHD.Remux.mkv", null);
            Assert.AreEqual("Oppenheimer", title6);
            Assert.AreEqual(2023, year6);
            Assert.IsFalse(isTv6);
        }

        [TestMethod]
        public void VideoMetadataHelper_PickBestTmdbMatch_SelectsClosestYearAndTitle()
        {
            var results = new List<LumiereMediaPlayer.Models.Streaming.TmdbMedia>
            {
                new() { Id = 101, Title = "Dune", ReleaseDate = "1984-12-14", VoteAverage = 6.4 },
                new() { Id = 102, Title = "Dune: Part Two", ReleaseDate = "2024-02-27", VoteAverage = 8.5 },
                new() { Id = 103, Title = "Dune", ReleaseDate = "2021-09-15", VoteAverage = 8.0 }
            };

            var best = VideoMetadataHelper.PickBestTmdbMatch(results, "Dune Part Two", 2024);
            Assert.IsNotNull(best);
            Assert.AreEqual(102, best.Id);
        }

        [TestMethod]
        public void VideoMetadataHelper_CleanVideoTitle_StripsYearWithParenthesesAndQualityTags()
        {
            var cleaned1 = VideoMetadataHelper.CleanVideoTitle("The Mandalorian and Grogu (2026) IMAX");
            Assert.AreEqual("The Mandalorian and Grogu", cleaned1);

            var cleaned2 = VideoMetadataHelper.CleanVideoTitle("Ramayana The Legend of Prince Ram.mp4");
            Assert.AreEqual("Ramayana The Legend of Prince Ram", cleaned2);
        }

        [TestMethod]
        public void VideoMetadataHelper_PickBestTmdbMatch_MatchesFuzzySpellingRamayana()
        {
            var results = new List<LumiereMediaPlayer.Models.Streaming.TmdbMedia>
            {
                new() { Id = 84092, Title = "Ramayana: The Legend of Prince Rama", ReleaseDate = "1997-11-03", VoteAverage = 8.1 },
                new() { Id = 656908, Title = "Ramayana: Rise of a Legend", ReleaseDate = "2026-11-05", VoteAverage = 0.0 }
            };

            var best = VideoMetadataHelper.PickBestTmdbMatch(results, "Ramayana The Legend of Prince Ram");
            Assert.IsNotNull(best);
            Assert.AreEqual(84092, best.Id);
        }

        [TestMethod]
        public void VideoMetadataHelper_IsLikelyPersonalOrScreenRecording_CorrectlyIdentifiesRecordings()
        {
            // Screen recording patterns
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Screen Recording 2026-11-22 19-30-00.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Screen_Recording_1.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("ScreenRecording (2).mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("recording_1.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Record_001.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Desktop 2026.11.22 - 19.20.00.01.DVR.mp4"));

            // Tool and camera captures
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("OBS 2026-11-20.mkv"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("bandicam 2026-11-20.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Zoom_0.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("VID_20261122_193000.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("MOV_0123.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("DSC_0045.mov"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("2026-11-20 18-30-00.mkv"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("test_run.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Lumiere 1.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Lumiere_record.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Lumiere Proprties.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Sprint Attack.mp4", @"D:\SteamLibrary\steamapps\common\Jedi Fallen Order\SwGame\Content\Movies\Skill tree\Sprint Attack.mp4"));

            // Folder checks
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("MyGameplay.mp4", @"C:\Users\User\Videos\Captures\MyGameplay.mp4"));
            Assert.IsTrue(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Clip.mp4", @"D:\Recordings\Screen Recordings\Clip.mp4"));

            // Legitimate movies and shows should NOT be flagged
            Assert.IsFalse(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("The Mandalorian and Grogu (2026)"));
            Assert.IsFalse(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Ramayana The Legend of Prince Rama"));
            Assert.IsFalse(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("A Knight of the Seven Kingdoms"));
            Assert.IsFalse(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Inception (2010)"));
            Assert.IsFalse(VideoMetadataHelper.IsLikelyPersonalOrScreenRecording("Severance S01E01"));
        }

        [TestMethod]
        public void VideoMetadataHelper_PickBestTmdbMatch_RejectsLowConfidenceOrRandomMatches()
        {
            var results = new List<LumiereMediaPlayer.Models.Streaming.TmdbMedia>
            {
                new() { Id = 999, Title = "The Screen", ReleaseDate = "2015-01-01", VoteAverage = 5.0 },
                new() { Id = 888, Title = "Recording Reality", ReleaseDate = "2008-05-12", VoteAverage = 4.2 }
            };

            // An arbitrary recording title should not match random movies
            var match = VideoMetadataHelper.PickBestTmdbMatch(results, "Screen Recording 2026-11-22");
            Assert.IsNull(match);

            // A single random movie returned for a generic search should NOT match if confidence is low
            var singleResult = new List<LumiereMediaPlayer.Models.Streaming.TmdbMedia>
            {
                new() { Id = 777, Title = "Presentation", ReleaseDate = "1994-06-01", VoteAverage = 3.0 }
            };
            var matchSingle = VideoMetadataHelper.PickBestTmdbMatch(singleResult, "Team Presentation Notes");
            Assert.IsNull(matchSingle);

            // "Lumiere 1" should NOT match a movie called "Lumiere"
            var lumiereResults = new List<LumiereMediaPlayer.Models.Streaming.TmdbMedia>
            {
                new() { Id = 12345, Title = "Lumiere", ReleaseDate = "2016-01-01", VoteAverage = 6.0 }
            };
            var matchLumiere = VideoMetadataHelper.PickBestTmdbMatch(lumiereResults, "Lumiere 1");
            Assert.IsNull(matchLumiere);
        }

        [TestMethod]
        public async Task FindMatchingMediaAsync_FindsInMemoryMatch()
        {
            var knownItems = new List<MediaItem>
            {
                new() { Id = "1", Title = "Severance S01", SourcePath = @"C:\Videos\Severance.S01E01.1080p.mkv" },
                new() { Id = "2", Title = "The Matrix", SourcePath = @"C:\Videos\The.Matrix.1999.mkv" }
            };

            var match = await LocalMediaMatcher.FindMatchingMediaAsync("Severance", knownItems, new List<string>());

            Assert.IsNotNull(match);
            Assert.AreEqual("1", match.Id);
        }
    }
}
