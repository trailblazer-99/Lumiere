using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml.Media;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Models.Streaming
{
    public class WatchmodeListResponse
    {
        [JsonPropertyName("titles")]
        public List<WatchmodeTitle> Titles { get; set; } = new();

        [JsonPropertyName("page")]
        public int Page { get; set; }

        [JsonPropertyName("total_pages")]
        public int TotalPages { get; set; }

        [JsonPropertyName("total_results")]
        public int TotalResults { get; set; }
    }

    public class WatchmodeTitle : ObservableObject
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("year")]
        public int? Year { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        // Added property to hold the details object (useful when loading additional poster info)
        private WatchmodeDetails? _details;
        public WatchmodeDetails? Details
        {
            get => _details;
            set
            {
                if (SetProperty(ref _details, value))
                {
                    OnPropertyChanged(nameof(PosterUrl));
                }
            }
        }

        [JsonPropertyName("poster")]
        public string? JsonPoster { get; set; }

        [JsonPropertyName("poster_url")]
        public string? JsonPosterUrl { get; set; }

        public string DisplayTitle => Title ?? string.Empty;
        public string DisplayYear => Year?.ToString() ?? string.Empty;

        [JsonIgnore]
        public string? Overview { get; set; }

        [JsonIgnore]
        public double? VoteAverage { get; set; }

        public string? PosterUrl => Details?.DisplayPoster
            ?? (string.IsNullOrEmpty(JsonPosterUrl) ? null : JsonPosterUrl)
            ?? (string.IsNullOrEmpty(JsonPoster) ? null : JsonPoster);

        public string WatchmodeUrl => $"https://v2.watchmode.com/title/{Id}";
    }

    public class WatchmodeDetails
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("plot_overview")]
        public string? PlotOverview { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("runtime_minutes")]
        public int? RuntimeMinutes { get; set; }

        [JsonPropertyName("year")]
        public int? Year { get; set; }

        [JsonPropertyName("end_year")]
        public int? EndYear { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("us_rating")]
        public string? UsRating { get; set; }

        [JsonPropertyName("genre_names")]
        public List<string>? GenreNames { get; set; }

        [JsonPropertyName("network_names")]
        public List<string>? NetworkNames { get; set; }

        [JsonPropertyName("studio_names")]
        public List<string>? StudioNames { get; set; }

        [JsonPropertyName("user_rating")]
        public double? UserRating { get; set; }

        [JsonPropertyName("critic_score")]
        public int? CriticScore { get; set; }

        [JsonPropertyName("poster")]
        public string? Poster { get; set; }

        [JsonPropertyName("posterLarge")]
        public string? PosterLarge { get; set; }

        [JsonPropertyName("backdrop")]
        public string? Backdrop { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        [JsonPropertyName("trailer")]
        public string? Trailer { get; set; }

        [JsonPropertyName("sources")]
        public List<WatchmodeSource>? Sources { get; set; }

        public string? DisplayPoster => !string.IsNullOrEmpty(PosterLarge) ? PosterLarge : (!string.IsNullOrEmpty(Poster) ? Poster : null);
    }

    public class WatchmodeSource
    {
        [JsonPropertyName("source_id")]
        public int SourceId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("region")]
        public string Region { get; set; } = string.Empty;

        [JsonPropertyName("web_url")]
        public string? WebUrl { get; set; }

        public string? LogoUrl { get; set; }

        [JsonPropertyName("ios_url")]
        public string? IosUrl { get; set; }

        [JsonPropertyName("android_url")]
        public string? AndroidUrl { get; set; }

        [JsonPropertyName("format")]
        public string? Format { get; set; }

        [JsonPropertyName("price")]
        public double? Price { get; set; }
    }

    public class WatchmodeSearchResponse
    {
        [JsonPropertyName("title_results")]
        public List<WatchmodeSearchResult> TitleResults { get; set; } = new();
    }

    public class WatchmodeSearchResult
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("year")]
        public int? Year { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        public string DisplayTitle => Name ?? string.Empty;

        // Convert to WatchmodeTitle
        public WatchmodeTitle ToWatchmodeTitle()
        {
            return new WatchmodeTitle
            {
                Id = this.Id,
                Title = this.Name,
                Year = this.Year,
                ImdbId = this.ImdbId,
                TmdbId = this.TmdbId,
                Type = this.Type
            };
        }
    }

    public class WatchmodeCastCrew
    {
        [JsonPropertyName("person_id")]
        public int PersonId { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; } // Cast or Crew

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }

        [JsonPropertyName("name")]
        public string? Name
        {
            get => FullName;
            set { if (string.IsNullOrEmpty(FullName)) FullName = value; }
        }

        [JsonPropertyName("role")]
        public string? Role { get; set; }

        [JsonPropertyName("episode_count")]
        public int? EpisodeCount { get; set; }

        [JsonPropertyName("order")]
        public int? Order { get; set; }

        [JsonPropertyName("headshot_url")]
        public string? HeadshotUrl { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }

        public string? ProfileImageUrl
        {
            get
            {
                if (!string.IsNullOrEmpty(HeadshotUrl))
                    return HeadshotUrl;
                if (!string.IsNullOrEmpty(ProfilePath))
                {
                    if (ProfilePath.StartsWith("http", System.StringComparison.OrdinalIgnoreCase))
                        return ProfilePath;
                    return $"https://image.tmdb.org/t/p/w185{ProfilePath}";
                }
                return null;
            }
        }

        public bool HasProfileImage => !string.IsNullOrEmpty(ProfileImageUrl);

        public string Initials
        {
            get
            {
                if (string.IsNullOrWhiteSpace(FullName)) return "?";
                var parts = FullName.Trim().Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 1) return parts[0].Substring(0, System.Math.Min(2, parts[0].Length)).ToUpperInvariant();
                return $"{parts[0][0]}{parts[^1][0]}".ToUpperInvariant();
            }
        }

        [JsonIgnore]
        public ImageSource? ProfileImageSource
        {
            get
            {
                if (string.IsNullOrWhiteSpace(ProfileImageUrl)) return null;
                try
                {
                    return ImageBindHelper.SafeImageFromUrl(ProfileImageUrl, 64);
                }
                catch
                {
                    return null;
                }
            }
        }
    }

    public class WatchmodeSeason
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("poster_url")]
        public string? PosterUrl { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("overview")]
        public string? Overview { get; set; }

        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("air_date")]
        public string? AirDate { get; set; }

        [JsonPropertyName("episode_count")]
        public int EpisodeCount { get; set; }
    }

    public class WatchmodeEpisode
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; set; }

        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; set; }

        [JsonPropertyName("season_id")]
        public int SeasonId { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("thumbnail_url")]
        public string? ThumbnailUrl { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("runtime_minutes")]
        public int? RuntimeMinutes { get; set; }

        [JsonPropertyName("overview")]
        public string? Overview { get; set; }
    }

    public class WatchmodeChangeItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        [JsonPropertyName("type")]
        public string? Type { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }

    public class WatchmodeChangesResponse
    {
        [JsonPropertyName("changes")]
        public List<WatchmodeChangeItem> Changes { get; set; } = new();
    }

    public class TmdbSimilarResponse
    {
        [JsonPropertyName("results")]
        public List<TmdbSimilarItem>? Results { get; set; }
    }

    public class TmdbSimilarItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }
    }

    public class TmdbCreditsResponse
    {
        [JsonPropertyName("cast")]
        public List<TmdbCastMember>? Cast { get; set; }

        [JsonPropertyName("crew")]
        public List<TmdbCrewMember>? Crew { get; set; }
    }

    public class TmdbCastMember
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("character")]
        public string? Character { get; set; }

        [JsonPropertyName("order")]
        public int? Order { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }
    }

    public class TmdbCrewMember
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("job")]
        public string? Job { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }
    }

    public class TmdbAggregateCreditsResponse
    {
        [JsonPropertyName("cast")]
        public List<TmdbAggregateCastMember>? Cast { get; set; }

        [JsonPropertyName("crew")]
        public List<TmdbAggregateCrewMember>? Crew { get; set; }
    }

    public class TmdbAggregateCastMember
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("order")]
        public int? Order { get; set; }

        [JsonPropertyName("total_episode_count")]
        public int TotalEpisodeCount { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }

        [JsonPropertyName("roles")]
        public List<TmdbAggregateRole>? Roles { get; set; }
    }

    public class TmdbAggregateRole
    {
        [JsonPropertyName("character")]
        public string? Character { get; set; }

        [JsonPropertyName("episode_count")]
        public int EpisodeCount { get; set; }
    }

    public class TmdbAggregateCrewMember
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("total_episode_count")]
        public int TotalEpisodeCount { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }

        [JsonPropertyName("jobs")]
        public List<TmdbAggregateJob>? Jobs { get; set; }
    }

    public class TmdbAggregateJob
    {
        [JsonPropertyName("job")]
        public string? Job { get; set; }

        [JsonPropertyName("episode_count")]
        public int EpisodeCount { get; set; }
    }

    public class TmdbCollectionRef
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }

        [JsonPropertyName("backdrop_path")]
        public string? BackdropPath { get; set; }
    }

    public class TmdbMovieDetails
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("belongs_to_collection")]
        public TmdbCollectionRef? BelongsToCollection { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("overview")]
        public string? Overview { get; set; }

        [JsonPropertyName("runtime")]
        public int? Runtime { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("vote_average")]
        public double? VoteAverage { get; set; }

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }

        [JsonPropertyName("backdrop_path")]
        public string? BackdropPath { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("vote_count")]
        public int VoteCount { get; set; }

        [JsonPropertyName("genres")]
        public List<TmdbGenre>? Genres { get; set; }

        [JsonPropertyName("production_companies")]
        public List<TmdbCompany>? ProductionCompanies { get; set; }

        [JsonPropertyName("credits")]
        public TmdbCreditsResponse? Credits { get; set; }

        [JsonPropertyName("videos")]
        public TmdbVideosResponse? Videos { get; set; }

        [JsonPropertyName("watch/providers")]
        public TmdbProviderResponse? WatchProviders { get; set; }

        [JsonPropertyName("recommendations")]
        public TmdbResponse<TmdbMedia>? Recommendations { get; set; }

        [JsonPropertyName("release_dates")]
        public TmdbReleaseDatesContainer? ReleaseDates { get; set; }

        [JsonPropertyName("external_ids")]
        public TmdbExternalIds? ExternalIds { get; set; }

        [JsonPropertyName("images")]
        public TmdbImagesResponse? Images { get; set; }
    }

    public class TmdbTvDetails
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("overview")]
        public string? Overview { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("last_air_date")]
        public string? LastAirDate { get; set; }

        [JsonPropertyName("vote_average")]
        public double? VoteAverage { get; set; }

        [JsonPropertyName("vote_count")]
        public int VoteCount { get; set; }

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }

        [JsonPropertyName("backdrop_path")]
        public string? BackdropPath { get; set; }

        [JsonPropertyName("episode_run_time")]
        public List<int>? EpisodeRunTime { get; set; }

        [JsonPropertyName("genres")]
        public List<TmdbGenre>? Genres { get; set; }

        [JsonPropertyName("networks")]
        public List<TmdbNetwork>? Networks { get; set; }

        [JsonPropertyName("production_companies")]
        public List<TmdbCompany>? ProductionCompanies { get; set; }

        [JsonPropertyName("seasons")]
        public List<TmdbTvSeasonSummary>? Seasons { get; set; }

        [JsonPropertyName("credits")]
        public TmdbCreditsResponse? Credits { get; set; }

        [JsonPropertyName("aggregate_credits")]
        public TmdbAggregateCreditsResponse? AggregateCredits { get; set; }

        [JsonPropertyName("videos")]
        public TmdbVideosResponse? Videos { get; set; }

        [JsonPropertyName("watch/providers")]
        public TmdbProviderResponse? WatchProviders { get; set; }

        [JsonPropertyName("recommendations")]
        public TmdbResponse<TmdbMedia>? Recommendations { get; set; }

        [JsonPropertyName("content_ratings")]
        public TmdbContentRatingsContainer? ContentRatings { get; set; }

        [JsonPropertyName("external_ids")]
        public TmdbExternalIds? ExternalIds { get; set; }

        [JsonPropertyName("images")]
        public TmdbImagesResponse? Images { get; set; }

        [JsonPropertyName("created_by")]
        public List<TmdbCreator>? CreatedBy { get; set; }
    }

    public class TmdbCreator
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("profile_path")]
        public string? ProfilePath { get; set; }
    }

    public class TmdbNetwork
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    public class TmdbCompany
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    public class TmdbTvSeasonSummary
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("episode_count")]
        public int EpisodeCount { get; set; }
    }

    public class TmdbSeasonDetailsResponse
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("episodes")]
        public List<TmdbEpisodeSummary>? Episodes { get; set; }
    }

    public class TmdbEpisodeSummary
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("episode_number")]
        public int EpisodeNumber { get; set; }

        [JsonPropertyName("season_number")]
        public int SeasonNumber { get; set; }

        [JsonPropertyName("overview")]
        public string? Overview { get; set; }

        [JsonPropertyName("still_path")]
        public string? StillPath { get; set; }

        [JsonPropertyName("air_date")]
        public string? AirDate { get; set; }

        [JsonPropertyName("runtime")]
        public int? Runtime { get; set; }
    }

    public static class TmdbMappings
    {
        private static string? BuildTmdbHeadshotUrl(string? profilePath)
            => !string.IsNullOrEmpty(profilePath) ? $"https://image.tmdb.org/t/p/w185{profilePath}" : null;

        private static bool IsKeyCrewJob(string? job)
            => job is "Director" or "Writer" or "Producer" or "Screenplay" or "Executive Producer" or "Creator" or "Original Music Composer";

        public static List<WatchmodeCastCrew> MapToWatchmodeCastCrew(this TmdbCreditsResponse credits)
        {
            var results = new List<WatchmodeCastCrew>();
            if (credits.Cast != null)
            {
                foreach (var c in credits.Cast)
                {
                    results.Add(new WatchmodeCastCrew
                    {
                        PersonId = c.Id,
                        Type = "Cast",
                        FullName = c.Name,
                        Role = c.Character,
                        Order = c.Order,
                        ProfilePath = c.ProfilePath,
                        HeadshotUrl = BuildTmdbHeadshotUrl(c.ProfilePath)
                    });
                }
            }

            if (credits.Crew != null)
            {
                foreach (var c in credits.Crew)
                {
                    if (IsKeyCrewJob(c.Job))
                    {
                        results.Add(new WatchmodeCastCrew
                        {
                            PersonId = c.Id,
                            Type = "Crew",
                            FullName = c.Name,
                            Role = c.Job,
                            ProfilePath = c.ProfilePath,
                            HeadshotUrl = BuildTmdbHeadshotUrl(c.ProfilePath)
                        });
                    }
                }
            }

            return results;
        }

        public static List<WatchmodeCastCrew> MapToWatchmodeCastCrew(this TmdbAggregateCreditsResponse credits)
        {
            var results = new List<WatchmodeCastCrew>();
            if (credits.Cast != null)
            {
                // Preserve series regulars across all seasons first (TMDB assigns order < 500 to billed series leads),
                // then rank recurring/guest actors by total episode count descending.
                var rankedCast = credits.Cast
                    .Where(c => c != null && c.Id > 0 && !string.IsNullOrWhiteSpace(c.Name))
                    .OrderBy(c => (c.Order ?? 999) < 500 ? 0 : 1)
                    .ThenBy(c => (c.Order ?? 999) < 500 ? (c.Order ?? 999) : 0)
                    .ThenByDescending(c => c.TotalEpisodeCount)
                    .ThenBy(c => c.Order ?? 999)
                    .ToList();

                var seenCastIds = new HashSet<int>();
                int castOrder = 0;
                foreach (var c in rankedCast)
                {
                    if (!seenCastIds.Add(c.Id)) continue;

                    string? role = null;
                    if (c.Roles != null && c.Roles.Count > 0)
                    {
                        var roleNames = c.Roles
                            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Character))
                            .OrderByDescending(r => r.EpisodeCount)
                            .Select(r => r.Character!.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Take(2)
                            .ToList();
                        if (roleNames.Count > 0)
                        {
                            role = string.Join(" / ", roleNames);
                        }
                    }

                    results.Add(new WatchmodeCastCrew
                    {
                        PersonId = c.Id,
                        Type = "Cast",
                        FullName = c.Name,
                        Role = role,
                        EpisodeCount = c.TotalEpisodeCount > 0 ? c.TotalEpisodeCount : null,
                        Order = castOrder++,
                        ProfilePath = c.ProfilePath,
                        HeadshotUrl = BuildTmdbHeadshotUrl(c.ProfilePath)
                    });
                }
            }

            if (credits.Crew != null)
            {
                var crewEntries = new List<(TmdbAggregateCrewMember Member, string Job, int JobEpisodeCount)>();
                foreach (var cr in credits.Crew)
                {
                    if (cr == null || cr.Id <= 0 || string.IsNullOrWhiteSpace(cr.Name) || cr.Jobs == null) continue;

                    var topJobs = cr.Jobs
                        .Where(j => j != null && IsKeyCrewJob(j.Job))
                        .GroupBy(j => j.Job!.Trim(), StringComparer.OrdinalIgnoreCase)
                        .Select(g => (Job: g.First().Job!.Trim(), EpCount: g.Max(x => x.EpisodeCount)));

                    foreach (var entry in topJobs)
                    {
                        crewEntries.Add((cr, entry.Job, entry.EpCount));
                    }
                }

                int crewOrder = 0;
                foreach (var item in crewEntries
                    .OrderByDescending(e => e.JobEpisodeCount)
                    .ThenByDescending(e => e.Member.TotalEpisodeCount))
                {
                    results.Add(new WatchmodeCastCrew
                    {
                        PersonId = item.Member.Id,
                        Type = "Crew",
                        FullName = item.Member.Name,
                        Role = item.Job,
                        EpisodeCount = item.JobEpisodeCount > 0
                            ? item.JobEpisodeCount
                            : (item.Member.TotalEpisodeCount > 0 ? item.Member.TotalEpisodeCount : null),
                        Order = crewOrder++,
                        ProfilePath = item.Member.ProfilePath,
                        HeadshotUrl = BuildTmdbHeadshotUrl(item.Member.ProfilePath)
                    });
                }
            }

            return results;
        }

        public static List<WatchmodeSeason> MapToWatchmodeSeasons(this TmdbTvDetails tvDetails)
        {
            var results = new List<WatchmodeSeason>();
            if (tvDetails.Seasons == null) return results;

            foreach (var s in tvDetails.Seasons)
            {
                if (s.SeasonNumber > 0)
                {
                    results.Add(new WatchmodeSeason
                    {
                        Id = s.SeasonNumber,
                        Number = s.SeasonNumber,
                        Name = s.Name,
                        EpisodeCount = s.EpisodeCount
                    });
                }
            }
            return results;
        }

        public static List<WatchmodeEpisode> MapToWatchmodeEpisodes(this TmdbSeasonDetailsResponse seasonDetails)
        {
            var results = new List<WatchmodeEpisode>();
            if (seasonDetails.Episodes == null) return results;

            foreach (var e in seasonDetails.Episodes)
            {
                results.Add(new WatchmodeEpisode
                {
                    Id = e.Id > 0 ? e.Id : (e.SeasonNumber * 100 + e.EpisodeNumber),
                    Name = e.Name,
                    EpisodeNumber = e.EpisodeNumber,
                    SeasonNumber = e.SeasonNumber,
                    SeasonId = e.SeasonNumber,
                    TmdbId = e.Id > 0 ? e.Id : null,
                    ThumbnailUrl = !string.IsNullOrEmpty(e.StillPath) ? $"https://image.tmdb.org/t/p/w300{e.StillPath}" : null,
                    ReleaseDate = e.AirDate,
                    RuntimeMinutes = e.Runtime,
                    Overview = e.Overview
                });
            }
            return results;
        }

        public static List<WatchmodeSource> MapToWatchmodeSources(this TmdbProviderRegion region, string regionCode, string? title = null)
        {
            var results = new List<WatchmodeSource>();
            if (region == null) return results;

            int idCounter = 1;

            void AddProviders(IEnumerable<TmdbProvider>? providers, string type)
            {
                if (providers == null) return;
                foreach (var p in providers)
                {
                    string providerName = p.ProviderName ?? "Unknown";
                    if (string.Equals(regionCode, "IN", StringComparison.OrdinalIgnoreCase) &&
                        (providerName.Contains("disney", StringComparison.OrdinalIgnoreCase) ||
                         providerName.Contains("hotstar", StringComparison.OrdinalIgnoreCase)))
                    {
                        providerName = "JioHotstar";
                    }

                    string providerSearchUrl = StreamingProviderHelper.BuildProviderSearchUrl(
                        providerName,
                        title,
                        regionCode,
                        fallbackToGoogle: false);
                    string webUrl = !string.IsNullOrEmpty(providerSearchUrl)
                        ? providerSearchUrl
                        : (region.Link ?? "");

                    int resolvedSourceId = p.ProviderId > 0 ? p.ProviderId : idCounter++;
                    if (string.Equals(regionCode, "IN", StringComparison.OrdinalIgnoreCase) &&
                        (p.ProviderId == 2336 || p.ProviderId == 122 || providerName.Contains("hotstar", StringComparison.OrdinalIgnoreCase)))
                    {
                        resolvedSourceId = 447;
                    }

                    results.Add(new WatchmodeSource
                    {
                        SourceId = resolvedSourceId,
                        Name = providerName,
                        Type = type,
                        Region = regionCode.ToUpperInvariant(),
                        WebUrl = webUrl,
                        LogoUrl = p.LogoUrl
                    });
                }
            }

            AddProviders(region.Flatrate, "sub");
            AddProviders(region.Free, "free");
            AddProviders(region.Ads, "free_with_ads");
            AddProviders(region.Rent, "rent");
            AddProviders(region.Buy, "purchase");

            return results;
        }

        public static WatchmodePersonDetails MapToWatchmodePersonDetails(this TmdbCombinedCreditsResponse credits, string fullName)
        {
            var details = new WatchmodePersonDetails { FullName = fullName };
            var taggedItems = new List<(TmdbCreditItem Item, bool IsCast)>();
            if (credits.Cast != null)
            {
                foreach (var c in credits.Cast)
                {
                    if (c != null) taggedItems.Add((c, true));
                }
            }
            if (credits.Crew != null)
            {
                foreach (var c in credits.Crew)
                {
                    if (c != null) taggedItems.Add((c, false));
                }
            }

            var topTitles = taggedItems
                .Where(entry => ShouldIncludeFilmographyCredit(entry.Item, entry.IsCast, fullName))
                .GroupBy(entry => (
                    entry.Item.Id,
                    MediaType: string.Equals(entry.Item.MediaType, "tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie"))
                .Select(g => g
                    .OrderByDescending(entry => GetCreditRolePriority(entry.Item, entry.IsCast))
                    .First())
                .OrderByDescending(entry => ComputeFilmographyRelevanceScore(entry.Item, entry.IsCast))
                .Take(25)
                .Select(entry =>
                {
                    var x = entry.Item;
                    string year = "";
                    string dateStr = x.ReleaseDate ?? x.FirstAirDate ?? "";
                    if (!string.IsNullOrEmpty(dateStr) && dateStr.Length >= 4)
                        year = dateStr.Substring(0, 4);

                    return new WatchmodeTitle
                    {
                        Id = 0,
                        TmdbId = x.Id,
                        Title = x.Title ?? x.Name ?? "Untitled",
                        Year = int.TryParse(year, out int y) ? y : (int?)null,
                        Type = string.Equals(x.MediaType, "tv", StringComparison.OrdinalIgnoreCase) ? "tv_series" : "movie",
                        JsonPosterUrl = !string.IsNullOrEmpty(x.PosterPath) ? $"https://image.tmdb.org/t/p/w342{x.PosterPath}" : null
                    };
                })
                .ToList();

            details.KnownFor = topTitles;
            return details;
        }

        private static bool ShouldIncludeFilmographyCredit(TmdbCreditItem item, bool isCast, string personFullName)
        {
            string title = (item.Title ?? item.Name ?? string.Empty).Trim();
            if (item.Id <= 0 || string.IsNullOrEmpty(title))
            {
                return false;
            }

            // Exclude broadcast non-scripted TV formats (Talk=10767, News=10763, Reality=10764, Soap=10766)
            if (item.GenreIds != null && item.GenreIds.Any(g => g is 10767 or 10763 or 10764 or 10766))
            {
                return false;
            }

            bool isDocumentary = item.GenreIds?.Contains(99) == true;
            bool isTv = string.Equals(item.MediaType, "tv", StringComparison.OrdinalIgnoreCase);

            if (isCast)
            {
                // People appearing in documentaries as cast or as themselves/guests/hosts on late-night/award shows
                if (isDocumentary || IsSelfOrGuestCharacter(item.Character))
                {
                    return false;
                }

                // Fallback guard for award ceremonies or late-night talk shows missing TMDB Talk/News genre IDs
                if (IsTalkOrAwardShowTitle(title) && (string.IsNullOrWhiteSpace(item.Character) || isTv))
                {
                    return false;
                }

                return true;
            }

            // Crew credits: exclude gratitude/archive mentions and biographical/making-of documentaries about the person
            if (IsNonCreativeCrewRole(item.Department, item.Job))
            {
                return false;
            }

            if (isDocumentary)
            {
                if (isTv || !IsPrimaryDocumentaryCrewJob(item.Job) || IsAboutSubjectTitle(title, personFullName))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsSelfOrGuestCharacter(string? character)
        {
            if (string.IsNullOrWhiteSpace(character))
            {
                return false;
            }

            string c = character.Trim();
            if (c.Equals("self", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("self ", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("self-", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("self/", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("(self)", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("himself", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("himself ", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("himself,", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("herself", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("herself ", StringComparison.OrdinalIgnoreCase) ||
                c.StartsWith("herself,", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("themselves", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("archive footage", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("(archive)", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("guest", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("special guest", StringComparison.OrdinalIgnoreCase) ||
                c.Contains("musical guest", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("host", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("co-host", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("presenter", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("panelist", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("interviewee", StringComparison.OrdinalIgnoreCase) ||
                c.Equals("contestant", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static bool IsTalkOrAwardShowTitle(string title) =>
            title.Contains("Tonight Show", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Late Show", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Late Night", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Daily Show", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Colbert Report", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Jimmy Kimmel", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Graham Norton", StringComparison.OrdinalIgnoreCase) ||
            title.Equals("The View", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Golden Globe", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Academy Awards", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("The Oscars", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Emmy Awards", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("BAFTA", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("Actors on Actors", StringComparison.OrdinalIgnoreCase);

        private static bool IsNonCreativeCrewRole(string? department, string? job)
        {
            if (string.IsNullOrWhiteSpace(job))
            {
                return false;
            }

            if (job.Contains("Thanks", StringComparison.OrdinalIgnoreCase) ||
                job.Contains("Archive", StringComparison.OrdinalIgnoreCase) ||
                job.Contains("In Memory", StringComparison.OrdinalIgnoreCase) ||
                job.Contains("Dedicated", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return string.Equals(department, "Crew", StringComparison.OrdinalIgnoreCase) &&
                   job.Contains("Presenter", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPrimaryDocumentaryCrewJob(string? job)
        {
            if (string.IsNullOrWhiteSpace(job))
            {
                return false;
            }

            return job.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                   job.Equals("Writer", StringComparison.OrdinalIgnoreCase) ||
                   job.Equals("Screenplay", StringComparison.OrdinalIgnoreCase) ||
                   job.Equals("Creator", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAboutSubjectTitle(string title, string personFullName)
        {
            if (!string.IsNullOrWhiteSpace(personFullName) &&
                title.Contains(personFullName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return title.Contains("Making of", StringComparison.OrdinalIgnoreCase) ||
                   title.Contains("Behind the Scenes", StringComparison.OrdinalIgnoreCase) ||
                   title.Contains("Science of", StringComparison.OrdinalIgnoreCase);
        }

        private static int GetCreditRolePriority(TmdbCreditItem item, bool isCast)
        {
            if (!isCast)
            {
                string job = item.Job ?? string.Empty;
                if (job.Equals("Director", StringComparison.OrdinalIgnoreCase) ||
                    job.Equals("Creator", StringComparison.OrdinalIgnoreCase))
                    return 6;
                if (job.Equals("Writer", StringComparison.OrdinalIgnoreCase) ||
                    job.Equals("Screenplay", StringComparison.OrdinalIgnoreCase) ||
                    job.Equals("Story", StringComparison.OrdinalIgnoreCase))
                    return 5;
                if (job.Equals("Producer", StringComparison.OrdinalIgnoreCase) ||
                    job.Equals("Executive Producer", StringComparison.OrdinalIgnoreCase))
                    return 3;
                return 2;
            }

            if (item.Order is <= 4) return 5;
            if (item.EpisodeCount is >= 5) return 4;
            if (item.Order is <= 10) return 3;
            return 1;
        }

        private static double ComputeFilmographyRelevanceScore(TmdbCreditItem item, bool isCast)
        {
            bool isTv = string.Equals(item.MediaType, "tv", StringComparison.OrdinalIgnoreCase);
            double roleScore = GetCreditRolePriority(item, isCast) * 4.5;
            if (isCast && isTv && item.EpisodeCount is > 0 and <= 2 && item.Order is not <= 4)
            {
                roleScore -= 12.0;
            }

            double voteWeight = item.VoteCount > 0
                ? Math.Log10(item.VoteCount + 1.0) * (item.VoteCount >= 50 ? 13.0 : 5.0)
                : 0.0;
            double ratingWeight = item.VoteCount >= 50 ? item.VoteAverage * 1.6 : 0.0;
            double popularityWeight = Math.Min(Math.Max(0.0, item.Popularity), 100.0) * 0.12;
            return roleScore + voteWeight + ratingWeight + popularityWeight;
        }

        public static WatchmodeDetails MapToWatchmodeDetails(this TmdbMovieDetails movie)
        {
            string yearStr = movie.ReleaseDate ?? "";
            int.TryParse(yearStr.Length >= 4 ? yearStr.Substring(0, 4) : "", out int year);

            var studioNames = movie.ProductionCompanies?
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Name!)
                .ToList();

            var genreNames = movie.Genres?
                .Where(g => !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => g.Name)
                .ToList();

            string? usCert = movie.ReleaseDates?.Results?
                .FirstOrDefault(r => string.Equals(r.Iso3166_1, "US", StringComparison.OrdinalIgnoreCase))?
                .ReleaseDates?
                .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.Certification))?
                .Certification;

            return new WatchmodeDetails
            {
                Id = 0,
                TmdbId = movie.Id,
                ImdbId = movie.ExternalIds?.ImdbId ?? movie.ImdbId,
                Title = movie.Title ?? "Unknown Title",
                PlotOverview = movie.Overview,
                Type = "movie",
                RuntimeMinutes = movie.Runtime,
                Year = year > 0 ? year : (int?)null,
                ReleaseDate = movie.ReleaseDate,
                UsRating = usCert,
                GenreNames = genreNames,
                UserRating = movie.VoteAverage,
                Poster = !string.IsNullOrEmpty(movie.PosterPath) ? $"https://image.tmdb.org/t/p/w342{movie.PosterPath}" : null,
                PosterLarge = !string.IsNullOrEmpty(movie.PosterPath) ? $"https://image.tmdb.org/t/p/w780{movie.PosterPath}" : null,
                Backdrop = !string.IsNullOrEmpty(movie.BackdropPath) ? $"https://image.tmdb.org/t/p/w1280{movie.BackdropPath}" : null,
                StudioNames = studioNames,
                Trailer = movie.Videos?.SelectBestTrailerUrl()
            };
        }

        public static WatchmodeDetails MapToWatchmodeDetails(this TmdbTvDetails tv)
        {
            string yearStr = tv.FirstAirDate ?? "";
            int.TryParse(yearStr.Length >= 4 ? yearStr.Substring(0, 4) : "", out int year);
            string endYearStr = tv.LastAirDate ?? "";
            int.TryParse(endYearStr.Length >= 4 ? endYearStr.Substring(0, 4) : "", out int endYear);

            var networkNames = tv.Networks?
                .Where(n => !string.IsNullOrWhiteSpace(n.Name))
                .Select(n => n.Name!)
                .ToList();

            var studioNames = tv.ProductionCompanies?
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Name!)
                .ToList();

            var genreNames = tv.Genres?
                .Where(g => !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => g.Name)
                .ToList();

            string? usCert = tv.ContentRatings?.Results?
                .FirstOrDefault(r => string.Equals(r.Iso3166_1, "US", StringComparison.OrdinalIgnoreCase))?
                .Rating;

            return new WatchmodeDetails
            {
                Id = 0,
                TmdbId = tv.Id,
                ImdbId = tv.ExternalIds?.ImdbId,
                Title = tv.Name ?? "Unknown TV Show",
                PlotOverview = tv.Overview,
                Type = "tv_series",
                RuntimeMinutes = tv.EpisodeRunTime != null && tv.EpisodeRunTime.Count > 0 ? tv.EpisodeRunTime[0] : null,
                Year = year > 0 ? year : (int?)null,
                EndYear = endYear > 0 ? endYear : (int?)null,
                ReleaseDate = tv.FirstAirDate,
                UsRating = usCert,
                GenreNames = genreNames,
                UserRating = tv.VoteAverage,
                Poster = !string.IsNullOrEmpty(tv.PosterPath) ? $"https://image.tmdb.org/t/p/w342{tv.PosterPath}" : null,
                PosterLarge = !string.IsNullOrEmpty(tv.PosterPath) ? $"https://image.tmdb.org/t/p/w780{tv.PosterPath}" : null,
                Backdrop = !string.IsNullOrEmpty(tv.BackdropPath) ? $"https://image.tmdb.org/t/p/w1280{tv.BackdropPath}" : null,
                NetworkNames = networkNames,
                StudioNames = studioNames,
                Trailer = tv.Videos?.SelectBestTrailerUrl()
            };
        }

        public static WatchmodePersonDetails MapToWatchmodePersonDetails(this TmdbPersonDetails person)
        {
            var mapped = person.CombinedCredits?.MapToWatchmodePersonDetails(person.Name ?? "Unknown")
                         ?? new WatchmodePersonDetails { Id = person.Id, FullName = person.Name };
            mapped.Id = person.Id;
            mapped.FullName = string.IsNullOrWhiteSpace(person.Name) ? mapped.FullName : person.Name;
            mapped.HeadshotUrl = !string.IsNullOrEmpty(person.ProfilePath) ? $"https://image.tmdb.org/t/p/w185{person.ProfilePath}" : null;
            mapped.Biography = person.Biography;
            mapped.Birthday = person.Birthday;
            mapped.PlaceOfBirth = person.PlaceOfBirth;
            mapped.KnownForDepartment = person.KnownForDepartment;
            return mapped;
        }

        public static List<WatchmodeRelease> MapToWatchmodeReleases(this TmdbReleaseDatesContainer? container)
        {
            var list = new List<WatchmodeRelease>();
            if (container?.Results == null) return list;

            foreach (var country in container.Results)
            {
                foreach (var r in country.ReleaseDates)
                {
                    list.Add(new WatchmodeRelease
                    {
                        Region = country.Iso3166_1,
                        ReleaseDate = !string.IsNullOrEmpty(r.ReleaseDate) && r.ReleaseDate.Length >= 10 ? r.ReleaseDate.Substring(0, 10) : r.ReleaseDate,
                        Type = r.Type,
                        Platform = !string.IsNullOrEmpty(r.Note) ? r.Note : (!string.IsNullOrEmpty(r.Certification) ? $"Rated {r.Certification}" : null)
                    });
                }
            }
            return list.OrderByDescending(r => r.ReleaseDate).ToList();
        }

        public static List<WatchmodeRelease> MapToWatchmodeReleases(this TmdbContentRatingsContainer? ratings, string? firstAirDate = null)
        {
            var list = new List<WatchmodeRelease>();
            if (ratings?.Results == null) return list;

            foreach (var item in ratings.Results)
            {
                if (string.IsNullOrWhiteSpace(item.Rating)) continue;
                list.Add(new WatchmodeRelease
                {
                    Region = item.Iso3166_1,
                    ReleaseDate = firstAirDate,
                    Type = 4, // TV Broadcast
                    Platform = $"TV Rated {item.Rating}"
                });
            }
            return list;
        }
    }

    public class WatchmodeProviderInfo
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = string.Empty;

        [JsonPropertyName("logo_100px")]
        public string? Logo100px { get; set; }

        [JsonPropertyName("regions")]
        public List<string>? Regions { get; set; }
    }

    public class WatchmodeScores
    {
        [JsonPropertyName("imdb_score")]
        public double? ImdbScore { get; set; }

        [JsonPropertyName("imdb_votes")]
        public int? ImdbVotes { get; set; }

        [JsonPropertyName("tmdb_score")]
        public double? TmdbScore { get; set; }

        [JsonPropertyName("critic_score")]
        public int? CriticScore { get; set; }

        [JsonPropertyName("audience_score")]
        public int? AudienceScore { get; set; }

        [JsonPropertyName("rotten_tomatoes_score")]
        public int? RottenTomatoesScore { get; set; }
    }

    public class WatchmodeRelease
    {
        [JsonPropertyName("type")]
        public int Type { get; set; } // 1 = Theatrical, 2 = Digital, 3 = Physical, 4 = TV Broadcast

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("region")]
        public string? Region { get; set; }

        [JsonPropertyName("platform")]
        public string? Platform { get; set; }

        public string DisplayType => Type switch
        {
            1 => "Theatrical",
            2 => "Digital / Streaming",
            3 => "Physical (Blu-ray/DVD)",
            4 => "TV Broadcast",
            _ => "Release"
        };
    }

    public class WatchmodePersonRawResponse
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }

        [JsonPropertyName("headshot_url")]
        public string? HeadshotUrl { get; set; }

        [JsonPropertyName("tmdb_id")]
        public int? TmdbId { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("known_for")]
        public List<int>? KnownFor { get; set; }
    }

    public class WatchmodePersonDetails
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }

        [JsonPropertyName("headshot_url")]
        public string? HeadshotUrl { get; set; }

        public string? Biography { get; set; }
        public string? Birthday { get; set; }
        public string? PlaceOfBirth { get; set; }
        public string? KnownForDepartment { get; set; }

        [JsonPropertyName("known_for")]
        public List<WatchmodeTitle> KnownFor { get; set; } = new();
    }

    public class WatchmodeNetwork
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("country")]
        public string? Country { get; set; }
    }

    public class WatchmodeGenre
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;
    }

    public class TmdbPersonSearchResponse
    {
        [JsonPropertyName("results")]
        public List<TmdbPersonSearchResult>? Results { get; set; }
    }

    public class TmdbPersonSearchResult
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    public class TmdbCombinedCreditsResponse
    {
        [JsonPropertyName("cast")]
        public List<TmdbCreditItem>? Cast { get; set; }

        [JsonPropertyName("crew")]
        public List<TmdbCreditItem>? Crew { get; set; }
    }

    public class TmdbCreditItem
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("media_type")]
        public string? MediaType { get; set; }

        [JsonPropertyName("release_date")]
        public string? ReleaseDate { get; set; }

        [JsonPropertyName("first_air_date")]
        public string? FirstAirDate { get; set; }

        [JsonPropertyName("popularity")]
        public double Popularity { get; set; }

        [JsonPropertyName("character")]
        public string? Character { get; set; }

        [JsonPropertyName("department")]
        public string? Department { get; set; }

        [JsonPropertyName("job")]
        public string? Job { get; set; }

        [JsonPropertyName("genre_ids")]
        public List<int>? GenreIds { get; set; }

        [JsonPropertyName("vote_count")]
        public int VoteCount { get; set; }

        [JsonPropertyName("vote_average")]
        public double VoteAverage { get; set; }

        [JsonPropertyName("order")]
        public int? Order { get; set; }

        [JsonPropertyName("episode_count")]
        public int? EpisodeCount { get; set; }

        [JsonPropertyName("poster_path")]
        public string? PosterPath { get; set; }
    }

    public class TmdbExternalIds
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("imdb_id")]
        public string? ImdbId { get; set; }

        [JsonPropertyName("tvdb_id")]
        public int? TvdbId { get; set; }
    }
}

