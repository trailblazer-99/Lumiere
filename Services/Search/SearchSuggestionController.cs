using System;
using System.Collections.Generic;
using System.Linq;
using LumiereMediaPlayer.Models;

namespace LumiereMediaPlayer.Services.Search
{
    public sealed class SearchSuggestionController : ISearchSuggestionController
    {
        private static readonly (string Title, string Tag, string Icon)[] NavigationTargets = new[]
        {
            ("Home", "home", "\ud83c\udfe0"),
            ("Music Library", "music", "\ud83c\udfb5"),
            ("Videos", "videos", "\ud83c\udfac"),
            ("Playlists", "playlists", "\ud83d\udccb"),
            ("Now Playing", "nowPlaying", "▶\ufe0f"),
            ("Settings", "settings", "⚙\ufe0f"),
            ("Streaming Music", "streamMusic", "\ud83c\udfa7"),
            ("Streaming Movies", "streamMovies", "\ud83c\udf7f"),
            ("Streaming TV Shows", "streamTvShows", "\ud83d\udcfa"),
            ("Lumex", "lumex", "\ud83c\udf10")
        };

        public IReadOnlyList<object>? BuildSuggestions(
            string? query,
            bool aiSearchEnabled,
            IEnumerable<MediaItem>? tracks,
            IEnumerable<Playlist>? playlists)
        {
            string? text = query?.Trim();
            if (string.IsNullOrEmpty(text) || text.Length < 2)
            {
                return null;
            }

            var results = new List<SearchResult>();

            if (aiSearchEnabled && text.Length >= 2)
            {
                results.Add(new SearchResult
                {
                    Title = "✨ Ask AI: \"" + text + "\"",
                    Subtitle = "Semantic search across songs, genres, mood & library",
                    Category = "✨ AI Semantic Search",
                    Tag = "ai_search:" + text
                });
            }

            var trackList = tracks?.ToList() ?? new List<MediaItem>();

            foreach (var item in trackList.Where(t => t.Kind == MediaKind.Audio))
            {
                if ((item.Title != null && item.Title.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                    (item.Artist != null && item.Artist.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                    (item.Album != null && item.Album.Contains(text, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(new SearchResult
                    {
                        Title = item.Title ?? string.Empty,
                        Subtitle = (item.Artist ?? string.Empty) + " · " + (item.Album ?? string.Empty),
                        Category = "\ud83c\udfb5 Music",
                        Track = item
                    });
                }
                if (results.Count >= 25) break;
            }

            foreach (var item in trackList.Where(t => t.Kind == MediaKind.Video))
            {
                if ((item.Title != null && item.Title.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                    (item.Artist != null && item.Artist.Contains(text, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(new SearchResult
                    {
                        Title = item.Title ?? string.Empty,
                        Subtitle = item.Artist ?? string.Empty,
                        Category = "\ud83c\udfac Videos",
                        Track = item
                    });
                }
                if (results.Count >= 30) break;
            }

            if (playlists != null)
            {
                foreach (var playlist in playlists)
                {
                    if ((playlist.Name != null && playlist.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
                        (playlist.Description != null && playlist.Description.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    {
                        results.Add(new SearchResult
                        {
                            Title = playlist.Name ?? string.Empty,
                            Subtitle = $"{playlist.Tracks?.Count ?? 0} tracks",
                            Category = "\ud83d\udccb Playlists",
                            Tag = "playlists"
                        });
                    }
                }
            }

            foreach (var (title, tag, icon) in NavigationTargets)
            {
                if (title.Contains(text, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new SearchResult
                    {
                        Title = title,
                        Subtitle = "Go to page",
                        Category = icon + " Pages",
                        Tag = tag
                    });
                }
            }

            var groupedList = new List<object>();
            foreach (var group in results.GroupBy(r => r.Category))
            {
                groupedList.Add("── " + group.Key + " ──");
                foreach (var item in group.Take(5))
                {
                    groupedList.Add(item);
                }
            }

            return groupedList.Count > 0 ? groupedList : null;
        }

        public SearchActionResult ResolveSubmission(
            string? queryText,
            object? chosenSuggestion,
            IEnumerable<MediaItem>? tracks)
        {
            if (chosenSuggestion is SearchResult result)
            {
                if (result.Tag != null && result.Tag.StartsWith("ai_search:"))
                {
                    return new SearchActionResult
                    {
                        ActionType = SearchActionType.AiSearch,
                        Query = result.Tag.Substring("ai_search:".Length),
                        Tag = result.Tag
                    };
                }

                if (result.Track != null)
                {
                    return new SearchActionResult
                    {
                        ActionType = SearchActionType.PlayTrack,
                        Track = result.Track
                    };
                }

                return new SearchActionResult
                {
                    ActionType = SearchActionType.SelectNavTag,
                    Tag = result.Tag
                };
            }

            if (!string.IsNullOrWhiteSpace(queryText))
            {
                string q = queryText.Trim();
                var matchedTrack = tracks?.FirstOrDefault(t => t.Title != null && t.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
                if (matchedTrack != null)
                {
                    return new SearchActionResult
                    {
                        ActionType = SearchActionType.PlayTrack,
                        Track = matchedTrack
                    };
                }
            }

            return new SearchActionResult { ActionType = SearchActionType.None };
        }
    }
}
