using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Search;

namespace LumiereMediaPlayer.Tests.Services
{
    [TestClass]
    public class SearchSuggestionControllerTests
    {
        private SearchSuggestionController _controller = null!;

        [TestInitialize]
        public void Setup()
        {
            _controller = new SearchSuggestionController();
        }

        [TestMethod]
        public void BuildSuggestions_EmptyOrShortQuery_ReturnsNull()
        {
            Assert.IsNull(_controller.BuildSuggestions(null, false, null, null));
            Assert.IsNull(_controller.BuildSuggestions("", false, null, null));
            Assert.IsNull(_controller.BuildSuggestions(" ", false, null, null));
            Assert.IsNull(_controller.BuildSuggestions("a", false, null, null));
        }

        [TestMethod]
        public void BuildSuggestions_PopulatesMatchingTracksAndPages()
        {
            var tracks = new List<MediaItem>
            {
                new MediaItem { Title = "Bohemian Rhapsody", Artist = "Queen", Album = "A Night at the Opera", Kind = MediaKind.Audio },
                new MediaItem { Title = "Inception Trailer", Artist = "Warner", Kind = MediaKind.Video }
            };

            var playlists = new List<Playlist>
            {
                new Playlist { Name = "Rock Classics", Description = "Greatest rock anthems" }
            };

            var suggestions = _controller.BuildSuggestions("Bohemian", false, tracks, playlists);
            Assert.IsNotNull(suggestions);
            Assert.IsTrue(suggestions.Count > 0);

            var resultItems = suggestions.OfType<SearchResult>().ToList();
            Assert.IsTrue(resultItems.Any(r => r.Title == "Bohemian Rhapsody" && r.Track?.Kind == MediaKind.Audio));
        }

        [TestMethod]
        public void BuildSuggestions_WithAiEnabled_IncludesAiCard()
        {
            var suggestions = _controller.BuildSuggestions("jazz chill", true, null, null);
            Assert.IsNotNull(suggestions);

            var resultItems = suggestions.OfType<SearchResult>().ToList();
            var aiItem = resultItems.FirstOrDefault(r => r.Tag?.StartsWith("ai_search:") == true);
            Assert.IsNotNull(aiItem);
            Assert.IsTrue(aiItem.Title.Contains("jazz chill"));
        }

        [TestMethod]
        public void ResolveSubmission_AiSuggestion_ReturnsAiSearchAction()
        {
            var item = new SearchResult { Tag = "ai_search:ambient study", Title = "Ask AI" };
            var action = _controller.ResolveSubmission(null, item, null);

            Assert.AreEqual(SearchActionType.AiSearch, action.ActionType);
            Assert.AreEqual("ambient study", action.Query);
        }

        [TestMethod]
        public void ResolveSubmission_TrackSuggestion_ReturnsPlayTrackAction()
        {
            var track = new MediaItem { Title = "Song A", Artist = "Artist A" };
            var item = new SearchResult { Track = track, Title = "Song A" };
            var action = _controller.ResolveSubmission(null, item, null);

            Assert.AreEqual(SearchActionType.PlayTrack, action.ActionType);
            Assert.AreSame(track, action.Track);
        }

        [TestMethod]
        public void ResolveSubmission_PageTag_ReturnsSelectNavTagAction()
        {
            var item = new SearchResult { Tag = "settings", Title = "Settings" };
            var action = _controller.ResolveSubmission(null, item, null);

            Assert.AreEqual(SearchActionType.SelectNavTag, action.ActionType);
            Assert.AreEqual("settings", action.Tag);
        }

        [TestMethod]
        public void ResolveSubmission_RawQueryMatchingTrack_ReturnsPlayTrackAction()
        {
            var track = new MediaItem { Title = "Hotel California", Artist = "Eagles" };
            var tracks = new List<MediaItem> { track };
            var action = _controller.ResolveSubmission("hotel", null, tracks);

            Assert.AreEqual(SearchActionType.PlayTrack, action.ActionType);
            Assert.AreSame(track, action.Track);
        }
    }
}
