using System;
using System.Collections.Generic;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services.Search
{
    public sealed class SearchResult
    {
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string Tag { get; init; } = string.Empty;
        public MediaItem? Track { get; init; }

        public override string ToString() => Title;
    }

    public enum SearchActionType
    {
        None,
        PlayTrack,
        AiSearch,
        SelectNavTag
    }

    public sealed class SearchActionResult
    {
        public SearchActionType ActionType { get; init; } = SearchActionType.None;
        public MediaItem? Track { get; init; }
        public string? Tag { get; init; }
        public string? Query { get; init; }
    }

    public interface ISearchSuggestionController
    {
        IReadOnlyList<object>? BuildSuggestions(
            string? query,
            bool aiSearchEnabled,
            IEnumerable<MediaItem>? tracks,
            IEnumerable<Playlist>? playlists);

        SearchActionResult ResolveSubmission(
            string? queryText,
            object? chosenSuggestion,
            IEnumerable<MediaItem>? tracks);
    }
}
