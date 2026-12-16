using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LumiereMediaPlayer.Models.Streaming
{
    public class TmdbResponse<T>
    {
        [JsonPropertyName("page")]
        public int Page { get; set; } = 1;

        [JsonPropertyName("total_pages")]
        public int TotalPages { get; set; } = 1;

        [JsonPropertyName("total_results")]
        public int TotalResults { get; set; }

        [JsonPropertyName("results")]
        public List<T> Results { get; set; } = new();
    }

    public partial class TmdbMedia : ObservableObject
    {
        [ObservableProperty]
        public partial string? ProviderLogoUrl { get; set; }

        [ObservableProperty]
        public partial bool HasProviderLogo { get; set; }

        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("media_type")]
        public string? MediaType { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; } // For TV Shows

        [JsonPropertyName("overview")]
        public string Overview { get; set; } = string.Empty;

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }

        [JsonPropertyName("backdrop_path")]
        public string? BackdropPath { get; set; }

        [JsonPropertyName("vote_average")]
        public double VoteAverage { get; set; }

        [JsonPropertyName("vote_count")]
        public int VoteCount { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("genre_ids")]
        public List<int> GenreIds { get; set; } = new();

        public string DisplayTitle => !string.IsNullOrEmpty(Title) ? Title : Name ?? string.Empty;
        public string DisplayDate => !string.IsNullOrEmpty(ReleaseDate) ? ReleaseDate : FirstAirDate ?? string.Empty;

        public string DisplayYear
        {
            get
            {
                var date = DisplayDate;
                return (!string.IsNullOrEmpty(date) && date.Length >= 4) ? date.Substring(0, 4) : string.Empty;
            }
        }

        public string? PosterUrl => !string.IsNullOrEmpty(PosterPath) ? $"https://image.tmdb.org/t/p/w342{PosterPath}" : null;
        public string? BackdropUrl => !string.IsNullOrEmpty(BackdropPath) ? $"https://image.tmdb.org/t/p/w1280{BackdropPath}" : null;
        public string? LogoUrl { get; set; }

        public string TmdbUrl => !string.IsNullOrEmpty(Name) ? $"https://www.themoviedb.org/tv/{Id}" : $"https://www.themoviedb.org/movie/{Id}";

        public WatchmodeTitle ToWatchmodeTitle(string? forcedType = null)
        {
            int? parsedYear = null;
            if (!string.IsNullOrEmpty(DisplayYear) && int.TryParse(DisplayYear, out int y)) parsedYear = y;

            string resolvedType = forcedType ?? (!string.IsNullOrEmpty(this.Title) ? "movie" : "tv_series");
            return new WatchmodeTitle
            {
                Id = this.Id,
                Title = this.DisplayTitle,
                Year = parsedYear,
                TmdbId = this.Id,
                Type = resolvedType,
                JsonPosterUrl = this.PosterUrl,
                Overview = this.Overview,
                VoteAverage = this.VoteAverage > 0 ? this.VoteAverage : null
            };
        }
    }

    public class TmdbPerson
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("known_for_department")]
        public string? KnownForDepartment { get; set; }

        [JsonPropertyName("popularity")]
        public double Popularity { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }

        [JsonPropertyName("known_for")]
        public List<TmdbMedia> KnownFor { get; set; } = new();
    }

    public class TmdbPersonDetails
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("biography")]
        public string? Biography { get; set; }

        [JsonPropertyName("birthday")]
        public string? Birthday { get; set; }

        [JsonPropertyName("place_of_birth")]
        public string? PlaceOfBirth { get; set; }

        [JsonPropertyName("known_for_department")]
        public string? KnownForDepartment { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }

        [JsonPropertyName("combined_credits")]
        public TmdbCombinedCreditsResponse? CombinedCredits { get; set; }
    }

    public class TmdbPersonCreditsResponse
    {
        [JsonPropertyName("cast")]
        public List<TmdbMedia> Cast { get; set; } = new();

        [JsonPropertyName("crew")]
        public List<TmdbCrewMedia> Crew { get; set; } = new();
    }

    public class TmdbCrewMedia : TmdbMedia
    {
        [JsonPropertyName("job")]
        public string? Job { get; set; }

        [JsonPropertyName("department")]
        public string? Department { get; set; }
    }

    public class TmdbEpisode
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("overview")]
        public string Overview { get; set; } = string.Empty;

        [JsonPropertyName("air_date")]
        public string? AirDate { get; set; }

        [JsonPropertyName("still_path")]
        public string? StillPath { get; set; }

        [JsonPropertyName("runtime")]
        public int? Runtime { get; set; }

        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; set; }

        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; set; }

        [JsonPropertyName("crew")]
        public List<TmdbCrewMember>? Crew { get; set; }
    }

    public class TmdbGenreResponse
    {
        [JsonPropertyName("genres")]
        public List<TmdbGenre> Genres { get; set; } = new();
    }

    public class TmdbGenre
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }

    public class TmdbProviderResponse
    {
        [JsonPropertyName("results")]
        public Dictionary<string, TmdbProviderRegion> Results { get; set; } = new();
    }

    public class TmdbWatchProvidersCatalogResponse
    {
        [JsonPropertyName("results")]
        public List<TmdbProvider> Results { get; set; } = new();
    }

    public class TmdbProviderRegion
    {
        [JsonPropertyName("link")]
        public string? Link { get; set; }

        [JsonPropertyName("flatrate")]
        public List<TmdbProvider> Flatrate { get; set; } = new();

        [JsonPropertyName("rent")]
        public List<TmdbProvider> Rent { get; set; } = new();

        [JsonPropertyName("buy")]
        public List<TmdbProvider> Buy { get; set; } = new();

        [JsonPropertyName("free")]
        public List<TmdbProvider> Free { get; set; } = new();

        [JsonPropertyName("ads")]
        public List<TmdbProvider> Ads { get; set; } = new();
    }

    public class TmdbProvider
    {
        [JsonPropertyName("provider_id")]
        public int ProviderId { get; set; }

        [JsonPropertyName("provider_name")]
        public string ProviderName { get; set; } = string.Empty;

        [JsonPropertyName("logo_path")]
        public string? LogoPath { get; set; }

        [JsonPropertyName("display_priority")]
        public int DisplayPriority { get; set; }

        public string? LogoUrl => !string.IsNullOrEmpty(LogoPath) ? $"https://image.tmdb.org/t/p/w92{LogoPath}" : null;
    }

    public class TmdbReleaseDatesContainer
    {
        [JsonPropertyName("results")]
        public List<TmdbCountryReleaseDates> Results { get; set; } = new();
    }

    public class TmdbCountryReleaseDates
    {
        [JsonPropertyName("iso_3166_1")]
        public string Iso3166_1 { get; set; } = string.Empty;

        [JsonPropertyName("release_dates")]
        public List<TmdbReleaseDateItem> ReleaseDates { get; set; } = new();
    }

    public class TmdbReleaseDateItem
    {
        [JsonPropertyName("certification")]
        public string? Certification { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("type")]
        public int Type { get; set; }

        [JsonPropertyName("note")]
        public string? Note { get; set; }
    }

    public class TmdbContentRatingsContainer
    {
        [JsonPropertyName("results")]
        public List<TmdbContentRatingItem> Results { get; set; } = new();
    }

    public class TmdbContentRatingItem
    {
        [JsonPropertyName("iso_3166_1")]
        public string Iso3166_1 { get; set; } = string.Empty;

        [JsonPropertyName("rating")]
        public string? Rating { get; set; }
    }

    public class TmdbVideosResponse
    {
        [JsonPropertyName("results")]
        public List<TmdbVideoItem> Results { get; set; } = new();

        public string? SelectBestTrailerUrl()
        {
            if (Results == null || Results.Count == 0) return null;

            var youtube = Results
                .Where(v => !string.IsNullOrWhiteSpace(v.Key) &&
                            string.Equals(v.Site, "YouTube", System.StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (youtube.Count == 0) return null;

            var best = youtube.FirstOrDefault(v => v.Official && string.Equals(v.Type, "Trailer", System.StringComparison.OrdinalIgnoreCase))
                       ?? youtube.FirstOrDefault(v => string.Equals(v.Type, "Trailer", System.StringComparison.OrdinalIgnoreCase))
                       ?? youtube.FirstOrDefault(v => v.Official && string.Equals(v.Type, "Teaser", System.StringComparison.OrdinalIgnoreCase))
                       ?? youtube.FirstOrDefault(v => string.Equals(v.Type, "Teaser", System.StringComparison.OrdinalIgnoreCase))
                       ?? youtube[0];

            return $"https://www.youtube.com/watch?v={best.Key}";
        }
    }

    public class TmdbVideoItem
    {
        [JsonPropertyName("key")]
        public string? Key { get; set; }

        [JsonPropertyName("site")]
        public string? Site { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("official")]
        public bool Official { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    public class TmdbFindResponse
    {
        [JsonPropertyName("movie_results")]
        public List<TmdbMedia> MovieResults { get; set; } = new();

        [JsonPropertyName("tv_results")]
        public List<TmdbMedia> TvResults { get; set; } = new();
    }

    public class TmdbImagesResponse
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("logos")]
        public List<TmdbImageItem> Logos { get; set; } = new();

        [JsonPropertyName("backdrops")]
        public List<TmdbImageItem> Backdrops { get; set; } = new();

        [JsonPropertyName("posters")]
        public List<TmdbImageItem> Posters { get; set; } = new();
    }

    public class TmdbImageItem
    {
        [JsonPropertyName("aspect_ratio")]
        public double AspectRatio { get; set; }

        [JsonPropertyName("file_path")]
        public string? FilePath { get; set; }

        [JsonPropertyName("height")]
        public int Height { get; set; }

        [JsonPropertyName("width")]
        public int Width { get; set; }

        [JsonPropertyName("iso_639_1")]
        public string? Iso639_1 { get; set; }

        public string? BackdropUrl => !string.IsNullOrEmpty(FilePath) ? $"https://image.tmdb.org/t/p/w1280{FilePath}" : null;
        public string? LogoUrl => !string.IsNullOrEmpty(FilePath) ? $"https://image.tmdb.org/t/p/w500{FilePath}" : null;
        public string? Url => BackdropUrl;
    }
}
