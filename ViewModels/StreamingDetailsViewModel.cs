using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.ViewModels
{
    public partial class StreamingDetailsViewModel : ObservableObject
    {
        private readonly IWatchmodeService _watchmodeService;
        private readonly IStreamingLibraryService _streamingLibrary;
        private readonly ITmdbService? _tmdbService;

        [ObservableProperty]
        public partial int WatchmodeId { get; set; }

        [ObservableProperty]
        public partial string TitleIdFallback { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string SelectedRegion { get; set; } = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CurrentTitleType))]
        [NotifyPropertyChangedFor(nameof(HasTrailer))]
        public partial WatchmodeDetails? Details { get; set; }

        [ObservableProperty]
        public partial List<WatchmodeCastCrew> Cast { get; set; } = new();

        [ObservableProperty]
        public partial List<WatchmodeCastCrew> Crew { get; set; } = new();

        [ObservableProperty]
        public partial List<WatchmodeSeason> Seasons { get; set; } = new();

        [ObservableProperty]
        public partial List<WatchmodeEpisode> Episodes { get; set; } = new();

        [ObservableProperty]
        public partial List<WatchmodeSource> Sources { get; set; } = new();

        [ObservableProperty]
        public partial List<WatchmodeTitle> SimilarTitles { get; set; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasScores))]
        public partial WatchmodeScores? Scores { get; set; }

        [ObservableProperty]
        public partial List<WatchmodeRelease> Releases { get; set; } = new();

        [ObservableProperty]
        public partial MediaItem? LocalMatch { get; set; }

        [ObservableProperty]
        public partial GroupedStreamingSources GroupedSources { get; set; } = new();

        [ObservableProperty]
        public partial List<QualityBadgeDescriptor> QualityBadges { get; set; } = new();

        [ObservableProperty]
        public partial bool IsLoading { get; set; }

        [ObservableProperty]
        public partial string? ErrorMessage { get; set; }

        [ObservableProperty]
        public partial bool IsSaved { get; set; }

        [ObservableProperty]
        public partial string SavedWatchlistCategory { get; set; } = string.Empty;

        public string? CurrentTitleType => Details?.Type;

        public bool HasScores =>
            Scores != null &&
            ((Scores.RottenTomatoesScore ?? 0) > 0 ||
             (Scores.ImdbScore ?? 0) > 0 ||
             (Scores.CriticScore ?? 0) > 0 ||
             (Scores.AudienceScore ?? 0) > 0);

        public bool HasTrailer => !string.IsNullOrEmpty(Details?.Trailer);

        public StreamingDetailsViewModel()
            : this(ResolveDefaultWatchmodeService(), AppServices.StreamingLibrary, ResolveDefaultTmdbService())
        {
        }

        private static IWatchmodeService ResolveDefaultWatchmodeService()
        {
            try
            {
                if (App.Services?.GetService(typeof(IWatchmodeService)) is IWatchmodeService svc)
                {
                    return svc;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new WatchmodeService();
        }

        private static ITmdbService ResolveDefaultTmdbService()
        {
            try
            {
                if (App.Services?.GetService(typeof(ITmdbService)) is ITmdbService svc)
                {
                    return svc;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return new TmdbService();
        }

        private long _loadRequestVersion;

        public StreamingDetailsViewModel(IWatchmodeService watchmodeService, IStreamingLibraryService streamingLibrary)
            : this(watchmodeService, streamingLibrary, null)
        {
        }

        [ActivatorUtilitiesConstructor]
        public StreamingDetailsViewModel(IWatchmodeService watchmodeService, IStreamingLibraryService streamingLibrary, ITmdbService? tmdbService)
        {
            _watchmodeService = watchmodeService;
            _streamingLibrary = streamingLibrary;
            _tmdbService = tmdbService;
        }

        private sealed class LoadedBundle
        {
            public WatchmodeDetails? Details { get; set; }
            public List<WatchmodeCastCrew> CastCrew { get; set; } = new();
            public List<WatchmodeSeason> Seasons { get; set; } = new();
            public List<WatchmodeEpisode> Episodes { get; set; } = new();
            public List<WatchmodeSource> Sources { get; set; } = new();
            public List<WatchmodeTitle> SimilarTitles { get; set; } = new();
            public WatchmodeScores? Scores { get; set; }
            public List<WatchmodeRelease> Releases { get; set; } = new();
            public TmdbProviderResponse? TmdbWatchProviders { get; set; }
        }

        public async Task LoadDetailsAsync(int watchmodeId, string region = "", string titleIdFallback = "", string mediaTypeHint = "")
        {
            long reqVer = Interlocked.Increment(ref _loadRequestVersion);
            WatchmodeId = watchmodeId;
            TitleIdFallback = titleIdFallback;
            SelectedRegion = region;
            IsLoading = true;
            ErrorMessage = null;

            try
            {
                if (string.IsNullOrWhiteSpace(SelectedRegion))
                {
                    SelectedRegion = await RegionHelper.GetCurrentRegionAsync();
                }
                else
                {
                    SelectedRegion = RegionHelper.NormalizeIsoRegion(SelectedRegion);
                }

                // Resolve "search:{type}:{title}" or bare raw title strings passed from local media / external links
                if (WatchmodeId <= 0 && !string.IsNullOrWhiteSpace(TitleIdFallback) &&
                    !TitleIdFallback.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase) &&
                    !TitleIdFallback.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = await ResolveSearchQueryToIdAsync(TitleIdFallback);
                    if (reqVer != Volatile.Read(ref _loadRequestVersion)) return;

                    if (resolved.WatchmodeId > 0)
                    {
                        WatchmodeId = resolved.WatchmodeId;
                        mediaTypeHint = resolved.MediaTypeHint;
                    }
                    else if (!string.IsNullOrEmpty(resolved.TmdbKey))
                    {
                        TitleIdFallback = resolved.TmdbKey;
                        mediaTypeHint = resolved.MediaTypeHint;
                    }
                    else
                    {
                        ErrorMessage = "Failed to load details.";
                        return;
                    }
                }

                LoadedBundle? bundle;
                if (WatchmodeId > 0)
                {
                    bundle = await LoadByWatchmodeIdAsync(WatchmodeId, mediaTypeHint, reqVer);
                }
                else if (!string.IsNullOrWhiteSpace(TitleIdFallback))
                {
                    bundle = await LoadByFallbackIdAsync(TitleIdFallback, mediaTypeHint, reqVer);
                }
                else
                {
                    ErrorMessage = "No title specified.";
                    return;
                }

                if (reqVer != Volatile.Read(ref _loadRequestVersion))
                {
                    LumiereDiagnosticsLogger.Log($"[StreamingDetailsViewModel] LoadDetailsAsync superseded (WatchmodeId={WatchmodeId}, TitleIdFallback={TitleIdFallback}).");
                    return;
                }

                if (bundle?.Details == null)
                {
                    LumiereDiagnosticsLogger.Log($"[StreamingDetailsViewModel] LoadDetailsAsync failed: Details resolved to null (WatchmodeId={WatchmodeId}, TitleIdFallback={TitleIdFallback}).");
                    ErrorMessage = "Failed to load details.";
                    return;
                }

                Details = bundle.Details;
                Seasons = bundle.Seasons;
                Episodes = bundle.Episodes;
                Sources = bundle.Sources;
                Scores = bundle.Scores;

                // Ensure regional sources when Watchmode bundle lacked active region (always query Watchmode /sources/ before TMDB fallback)
                if (Sources == null || !Sources.Any(s => string.Equals(s.Region, SelectedRegion, StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        string lookupId = WatchmodeId > 0
                            ? WatchmodeId.ToString()
                            : (Details.TmdbId.HasValue && Details.TmdbId.Value > 0
                                ? $"tmdb_{(IsTvMediaType(Details.Type) ? "tv" : "movie")}-{Details.TmdbId.Value}"
                                : TitleIdFallback);

                        var regionalSources = await _watchmodeService.GetSourcesAsync(lookupId, SelectedRegion, Details.Title ?? string.Empty);
                        if (reqVer != Volatile.Read(ref _loadRequestVersion)) return;
                        if (regionalSources != null && regionalSources.Count > 0)
                        {
                            Sources = regionalSources;
                        }

                        if ((Sources == null || !Sources.Any(s => string.Equals(s.Region, SelectedRegion, StringComparison.OrdinalIgnoreCase))) &&
                            bundle.TmdbWatchProviders?.Results != null &&
                            bundle.TmdbWatchProviders.Results.TryGetValue(SelectedRegion.ToUpperInvariant(), out var regionalObj) &&
                            regionalObj != null)
                        {
                            var tmdbFallback = regionalObj.MapToWatchmodeSources(SelectedRegion.ToUpperInvariant(), Details.Title);
                            if (tmdbFallback.Count > 0)
                            {
                                Sources = MergeFallbackSources(Sources, tmdbFallback);
                            }
                        }
                    }
                    catch (Exception reloadEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to reload regional sources with full details: {reloadEx.Message}");
                    }
                }

                int regionalCount = Sources?.Count(s => string.Equals(s.Region, SelectedRegion, StringComparison.OrdinalIgnoreCase)) ?? 0;
                int directUrlCount = Sources?.Count(s =>
                    string.Equals(s.Region, SelectedRegion, StringComparison.OrdinalIgnoreCase) &&
                    !StreamingProviderHelper.IsPlaceholderOrInvalidUrl(s.WebUrl) &&
                    !s.WebUrl!.Contains("/search", StringComparison.OrdinalIgnoreCase) &&
                    !s.WebUrl.Contains("explore?search_query", StringComparison.OrdinalIgnoreCase)) ?? 0;
                LumiereDiagnosticsLogger.Log(
                    $"[StreamingDetailsViewModel] Sources resolved for '{Details.Title}' (WatchmodeId={WatchmodeId}, TmdbId={Details.TmdbId}, Region={SelectedRegion}): Total={Sources?.Count ?? 0}, ActiveRegion={regionalCount}, DirectWebUrls={directUrlCount}");

                var rawCast = bundle.CastCrew;
                if (Details.TmdbId.HasValue && Details.TmdbId.Value > 0 && (rawCast.Count == 0 || rawCast.All(c => string.IsNullOrEmpty(c.ProfileImageUrl))))
                {
                    try
                    {
                        var tmdbCredits = await _watchmodeService.GetCastCrewAsync(0, Details.TmdbId.Value, Details.Type);
                        if (reqVer != Volatile.Read(ref _loadRequestVersion)) return;
                        if (tmdbCredits != null && tmdbCredits.Count > 0)
                        {
                            rawCast = tmdbCredits;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to enrich cast: {ex.Message}");
                    }
                }

                Cast = rawCast
                    .Where(c => string.Equals(c.Type, "Cast", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Type, "Actor", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(c => c.Order ?? 999)
                    .Take(50)
                    .ToList();

                Crew = rawCast
                    .Where(c => !(string.Equals(c.Type, "Cast", StringComparison.OrdinalIgnoreCase) || string.Equals(c.Type, "Actor", StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(GetCrewPriority)
                    .ThenBy(c => c.Order ?? 999)
                    .Take(50)
                    .ToList();

                if (bundle.SimilarTitles.Count > 0)
                {
                    bool isTv = IsTvMediaType(Details.Type);
                    SimilarTitles = bundle.SimilarTitles.Where(t =>
                    {
                        if (string.IsNullOrEmpty(t.Type)) return true;
                        bool itemTv = IsTvMediaType(t.Type);
                        return isTv ? itemTv : !itemTv;
                    }).ToList();
                }
                else
                {
                    SimilarTitles = new List<WatchmodeTitle>();
                }

                Releases = bundle.Releases.OrderByDescending(r => r.ReleaseDate).ToList();
                UpdateGroupedSources();
                UpdateLibraryStatus();
                await CheckLocalMediaAsync(Details.Title);
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Failed to load details: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task<(int WatchmodeId, string TmdbKey, string MediaTypeHint)> ResolveSearchQueryToIdAsync(string rawFallback)
        {
            string expectedType = string.Empty;
            string query = rawFallback.Trim();

            if (query.StartsWith("search:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = query.Split(':', 3, StringSplitOptions.TrimEntries);
                if (parts.Length == 3)
                {
                    expectedType = parts[1].ToLowerInvariant();
                    query = parts[2];
                }
            }

            if (string.IsNullOrWhiteSpace(query)) return (0, string.Empty, string.Empty);

            if (_tmdbService != null)
            {
                if (expectedType == "tv")
                {
                    var tvMatches = await _tmdbService.SearchTvShowsAsync(query);
                    var first = tvMatches.FirstOrDefault();
                    if (first != null && first.Id > 0) return (0, $"tmdb_tv-{first.Id}", "tv");
                }
                else if (expectedType == "movie")
                {
                    var movieMatches = await _tmdbService.SearchMoviesAsync(query);
                    var first = movieMatches.FirstOrDefault();
                    if (first != null && first.Id > 0) return (0, $"tmdb_movie-{first.Id}", "movie");
                }
                else
                {
                    var multi = await _tmdbService.SearchMultiMediaAsync(query);
                    var first = multi.FirstOrDefault(m =>
                        (string.Equals(m.MediaType, "movie", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(m.MediaType, "tv", StringComparison.OrdinalIgnoreCase)) &&
                        m.Id > 0);
                    if (first != null)
                    {
                        bool isTv = string.Equals(first.MediaType, "tv", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(first.Title);
                        return (0, isTv ? $"tmdb_tv-{first.Id}" : $"tmdb_movie-{first.Id}", isTv ? "tv" : "movie");
                    }
                }
            }

            var wmResults = await _watchmodeService.SearchAsync(query, expectedType == "tv" ? "tv_series" : expectedType);
            var firstWm = wmResults?.FirstOrDefault(r => r.Id > 0);
            if (firstWm != null)
            {
                return (firstWm.Id, string.Empty, IsTvMediaType(firstWm.Type) ? "tv" : "movie");
            }

            return (0, string.Empty, string.Empty);
        }

        private async Task<LoadedBundle?> LoadByWatchmodeIdAsync(int watchmodeId, string mediaTypeHint, long reqVer)
        {
            var fetchedDetails = await SafeFetchAsync(() => _watchmodeService.GetDetailsWithSourcesAsync(watchmodeId, SelectedRegion), (WatchmodeDetails?)null);

            if (fetchedDetails == null || reqVer != Volatile.Read(ref _loadRequestVersion))
            {
                return null;
            }

            bool isMovie = IsMovieMediaType(fetchedDetails.Type, mediaTypeHint);
            string resolvedType = fetchedDetails.Type ?? (isMovie ? "movie" : "tv_series");
            int? tmdbId = fetchedDetails.TmdbId > 0 ? fetchedDetails.TmdbId : null;

            if (_tmdbService != null && tmdbId.HasValue)
            {
                return await PopulateFromTmdbWithWatchmodeSupplementAsync(
                    tmdbId.Value,
                    !isMovie,
                    fetchedDetails,
                    watchmodeId,
                    reqVer);
            }

            var castTask = SafeFetchAsync(() => _watchmodeService.GetCastCrewAsync(watchmodeId, tmdbId, resolvedType), new List<WatchmodeCastCrew>());
            var seasonsTask = isMovie ? Task.FromResult(new List<WatchmodeSeason>()) : SafeFetchAsync(() => _watchmodeService.GetSeasonsAsync(watchmodeId), new List<WatchmodeSeason>());
            var episodesTask = isMovie ? Task.FromResult(new List<WatchmodeEpisode>()) : SafeFetchAsync(() => _watchmodeService.GetEpisodesAsync(watchmodeId), new List<WatchmodeEpisode>());
            var sourcesTask = (fetchedDetails.Sources != null && fetchedDetails.Sources.Count > 0)
                ? Task.FromResult(fetchedDetails.Sources)
                : SafeFetchAsync(() => _watchmodeService.GetSourcesAsync(watchmodeId, SelectedRegion, fetchedDetails.Title ?? string.Empty), new List<WatchmodeSource>());
            var similarTask = SafeFetchAsync(() => _watchmodeService.GetSimilarTitlesAsync(watchmodeId, tmdbId, resolvedType), new List<WatchmodeTitle>());
            var scoresTask = SafeFetchAsync(() => _watchmodeService.GetScoresAsync(watchmodeId, tmdbId, fetchedDetails), (WatchmodeScores?)null);
            var releasesTask = SafeFetchAsync(() => _watchmodeService.GetReleasesAsync(watchmodeId, tmdbId, resolvedType), new List<WatchmodeRelease>());

            await Task.WhenAll(castTask, seasonsTask, episodesTask, sourcesTask, similarTask, scoresTask, releasesTask);

            return new LoadedBundle
            {
                Details = fetchedDetails,
                CastCrew = (await castTask) ?? new List<WatchmodeCastCrew>(),
                Seasons = (await seasonsTask) ?? new List<WatchmodeSeason>(),
                Episodes = (await episodesTask) ?? new List<WatchmodeEpisode>(),
                Sources = (await sourcesTask) ?? new List<WatchmodeSource>(),
                SimilarTitles = (await similarTask) ?? new List<WatchmodeTitle>(),
                Scores = await scoresTask,
                Releases = (await releasesTask) ?? new List<WatchmodeRelease>()
            };
        }

        private async Task<LoadedBundle?> LoadByFallbackIdAsync(string fallbackId, string mediaTypeHint, long reqVer)
        {
            int parsedTmdbId = -1;
            string knownMediaType = mediaTypeHint;

            if (fallbackId.StartsWith("tmdb_tv-", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(fallbackId.AsSpan(8), out parsedTmdbId);
                knownMediaType = "tv";
            }
            else if (fallbackId.StartsWith("tmdb_movie-", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(fallbackId.AsSpan(11), out parsedTmdbId);
                knownMediaType = "movie";
            }
            else if (fallbackId.StartsWith("tmdb_", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(fallbackId.AsSpan(5), out parsedTmdbId);
            }

            if (_tmdbService != null && parsedTmdbId > 0)
            {
                bool isTv = IsTvMediaType(knownMediaType);
                return await LoadTmdbFirstWithOptionalWatchmodeAsync(parsedTmdbId, isTv, string.IsNullOrEmpty(knownMediaType), reqVer);
            }

            // Mock-compatible / non-TMDB fallback path (used by IMDb IDs or unit tests with IWatchmodeService mocks)
            var fetchedDetails = await SafeFetchAsync(() => _watchmodeService.GetDetailsAsync(fallbackId), (WatchmodeDetails?)null);
            if (reqVer != Volatile.Read(ref _loadRequestVersion) || fetchedDetails == null)
            {
                return null;
            }

            int effectiveTmdbId = parsedTmdbId > 0 ? parsedTmdbId : (fetchedDetails.TmdbId ?? fetchedDetails.Id);
            bool isMovie = IsMovieMediaType(fetchedDetails.Type, knownMediaType);
            string resolvedType = fetchedDetails.Type ?? knownMediaType;

            if (fetchedDetails.Id > 0)
            {
                WatchmodeId = fetchedDetails.Id;
                var castTask = SafeFetchAsync(() => _watchmodeService.GetCastCrewAsync(WatchmodeId, effectiveTmdbId, resolvedType), new List<WatchmodeCastCrew>());
                var seasonsTask = isMovie ? Task.FromResult(new List<WatchmodeSeason>()) : SafeFetchAsync(() => _watchmodeService.GetSeasonsAsync(WatchmodeId), new List<WatchmodeSeason>());
                var episodesTask = isMovie ? Task.FromResult(new List<WatchmodeEpisode>()) : SafeFetchAsync(() => _watchmodeService.GetEpisodesAsync(WatchmodeId), new List<WatchmodeEpisode>());
                var sourcesTask = (fetchedDetails.Sources != null && fetchedDetails.Sources.Count > 0)
                    ? Task.FromResult(fetchedDetails.Sources)
                    : SafeFetchAsync(() => _watchmodeService.GetSourcesAsync(WatchmodeId, SelectedRegion, fetchedDetails.Title ?? string.Empty), new List<WatchmodeSource>());
                var similarTask = SafeFetchAsync(() => _watchmodeService.GetSimilarTitlesAsync(WatchmodeId, effectiveTmdbId, resolvedType), new List<WatchmodeTitle>());
                var scoresTask = SafeFetchAsync(() => _watchmodeService.GetScoresAsync(WatchmodeId, effectiveTmdbId, fetchedDetails), (WatchmodeScores?)null);
                var releasesTask = SafeFetchAsync(() => _watchmodeService.GetReleasesAsync(WatchmodeId, effectiveTmdbId, resolvedType), new List<WatchmodeRelease>());

                await Task.WhenAll(castTask, seasonsTask, episodesTask, sourcesTask, similarTask, scoresTask, releasesTask);
                return new LoadedBundle
                {
                    Details = fetchedDetails,
                    CastCrew = (await castTask) ?? new List<WatchmodeCastCrew>(),
                    Seasons = (await seasonsTask) ?? new List<WatchmodeSeason>(),
                    Episodes = (await episodesTask) ?? new List<WatchmodeEpisode>(),
                    Sources = (await sourcesTask) ?? new List<WatchmodeSource>(),
                    SimilarTitles = (await similarTask) ?? new List<WatchmodeTitle>(),
                    Scores = await scoresTask,
                    Releases = (await releasesTask) ?? new List<WatchmodeRelease>()
                };
            }

            var fbCastTask = SafeFetchAsync(() => _watchmodeService.GetCastCrewAsync(0, effectiveTmdbId, knownMediaType), new List<WatchmodeCastCrew>());
            var fbSourcesTask = SafeFetchAsync(() => _watchmodeService.GetSourcesAsync(fallbackId, SelectedRegion, fetchedDetails.Title ?? string.Empty), new List<WatchmodeSource>());
            var fbSimilarTask = SafeFetchAsync(() => _watchmodeService.GetSimilarTitlesAsync(0, effectiveTmdbId, knownMediaType), new List<WatchmodeTitle>());
            var fbScoresTask = SafeFetchAsync(() => _watchmodeService.GetScoresAsync(0, effectiveTmdbId, fetchedDetails), (WatchmodeScores?)null);
            var fbReleasesTask = SafeFetchAsync(() => _watchmodeService.GetReleasesAsync(0, effectiveTmdbId, knownMediaType), new List<WatchmodeRelease>());

            await Task.WhenAll(fbCastTask, fbSourcesTask, fbSimilarTask, fbScoresTask, fbReleasesTask);
            return new LoadedBundle
            {
                Details = fetchedDetails,
                CastCrew = (await fbCastTask) ?? new List<WatchmodeCastCrew>(),
                Sources = (await fbSourcesTask) ?? new List<WatchmodeSource>(),
                SimilarTitles = (await fbSimilarTask) ?? new List<WatchmodeTitle>(),
                Scores = await fbScoresTask,
                Releases = (await fbReleasesTask) ?? new List<WatchmodeRelease>()
            };
        }

        private async Task<LoadedBundle?> LoadTmdbFirstWithOptionalWatchmodeAsync(int tmdbId, bool tryTvFirst, bool tryAlternativeTypeOnMiss, long reqVer)
        {
            if (_tmdbService == null) return null;

            string fallbackType = tryTvFirst ? "tv" : "movie";
            Task<int> resolveWmTask = SafeFetchAsync(() => _watchmodeService.ResolveWatchmodeIdAsync($"tmdb_{fallbackType}-{tmdbId}"), -1);

            TmdbTvDetails? tvFull = null;
            TmdbMovieDetails? movieFull = null;

            if (tryTvFirst)
            {
                tvFull = await SafeFetchAsync(() => _tmdbService.GetTvFullDetailsAsync(tmdbId), (TmdbTvDetails?)null);
                if (tvFull == null && tryAlternativeTypeOnMiss)
                {
                    movieFull = await SafeFetchAsync(() => _tmdbService.GetMovieFullDetailsAsync(tmdbId), (TmdbMovieDetails?)null);
                }
            }
            else
            {
                movieFull = await SafeFetchAsync(() => _tmdbService.GetMovieFullDetailsAsync(tmdbId), (TmdbMovieDetails?)null);
                if (movieFull == null && tryAlternativeTypeOnMiss)
                {
                    tvFull = await SafeFetchAsync(() => _tmdbService.GetTvFullDetailsAsync(tmdbId), (TmdbTvDetails?)null);
                }
            }

            if (reqVer != Volatile.Read(ref _loadRequestVersion)) return null;

            bool isTv = tvFull != null;
            WatchmodeDetails? tmdbDetails = isTv ? tvFull!.MapToWatchmodeDetails() : movieFull?.MapToWatchmodeDetails();

            int resolvedWmId = await resolveWmTask;
            if (resolvedWmId <= 0 && tmdbDetails != null && !string.IsNullOrWhiteSpace(tmdbDetails.Title))
            {
                resolvedWmId = await SafeFetchAsync(
                    () => _watchmodeService.ResolveWatchmodeIdAsync($"tmdb_{(isTv ? "tv" : "movie")}-{tmdbId}", tmdbDetails.Title),
                    -1);
            }

            WatchmodeDetails? wmDetails = null;
            if (resolvedWmId > 0)
            {
                WatchmodeId = resolvedWmId;
                wmDetails = await SafeFetchAsync(() => _watchmodeService.GetDetailsWithSourcesAsync(resolvedWmId, SelectedRegion), (WatchmodeDetails?)null);
            }

            if (reqVer != Volatile.Read(ref _loadRequestVersion)) return null;

            var mergedDetails = MergeWatchmodeAndTmdbDetails(wmDetails, tmdbDetails);
            if (mergedDetails == null) return null;

            return await PopulateBundleFromLoadedModelsAsync(tmdbId, isTv, movieFull, tvFull, mergedDetails, resolvedWmId, reqVer);
        }

        private async Task<LoadedBundle?> PopulateFromTmdbWithWatchmodeSupplementAsync(
            int tmdbId,
            bool isTv,
            WatchmodeDetails wmDetails,
            int watchmodeId,
            long reqVer)
        {
            if (_tmdbService == null) return null;

            TmdbMovieDetails? movieFull = isTv ? null : await SafeFetchAsync(() => _tmdbService.GetMovieFullDetailsAsync(tmdbId), (TmdbMovieDetails?)null);
            TmdbTvDetails? tvFull = isTv ? await SafeFetchAsync(() => _tmdbService.GetTvFullDetailsAsync(tmdbId), (TmdbTvDetails?)null) : null;

            if (reqVer != Volatile.Read(ref _loadRequestVersion)) return null;

            WatchmodeDetails? tmdbDetails = isTv ? tvFull?.MapToWatchmodeDetails() : movieFull?.MapToWatchmodeDetails();
            var mergedDetails = MergeWatchmodeAndTmdbDetails(wmDetails, tmdbDetails) ?? wmDetails;

            return await PopulateBundleFromLoadedModelsAsync(tmdbId, isTv, movieFull, tvFull, mergedDetails, watchmodeId, reqVer);
        }

        private async Task<LoadedBundle> PopulateBundleFromLoadedModelsAsync(
            int tmdbId,
            bool isTv,
            TmdbMovieDetails? movieFull,
            TmdbTvDetails? tvFull,
            WatchmodeDetails mergedDetails,
            int watchmodeId,
            long reqVer)
        {
            var castCrew = isTv
                ? (tvFull?.AggregateCredits?.MapToWatchmodeCastCrew() ?? tvFull?.Credits?.MapToWatchmodeCastCrew() ?? new List<WatchmodeCastCrew>())
                : (movieFull?.Credits?.MapToWatchmodeCastCrew() ?? new List<WatchmodeCastCrew>());

            var similar = (isTv ? tvFull?.Recommendations?.Results : movieFull?.Recommendations?.Results)?
                .Where(m => !string.IsNullOrEmpty(m.DisplayTitle))
                .Select(m => m.ToWatchmodeTitle(isTv ? "tv_series" : "movie"))
                .ToList() ?? new List<WatchmodeTitle>();

            var releases = isTv
                ? tvFull?.ContentRatings?.MapToWatchmodeReleases(tvFull.FirstAirDate) ?? new List<WatchmodeRelease>()
                : movieFull?.ReleaseDates?.MapToWatchmodeReleases() ?? new List<WatchmodeRelease>();

            var seasons = isTv ? (tvFull?.MapToWatchmodeSeasons() ?? new List<WatchmodeSeason>()) : new List<WatchmodeSeason>();

            Task<List<WatchmodeEpisode>> episodesTask = (isTv && seasons.Count > 0 && _tmdbService != null)
                ? LoadInitialTvEpisodesAsync(tmdbId, seasons, reqVer)
                : Task.FromResult(new List<WatchmodeEpisode>());

            Task<WatchmodeScores?> scoresTask = watchmodeId > 0
                ? SafeFetchAsync(() => _watchmodeService.GetScoresAsync(watchmodeId, tmdbId, mergedDetails), (WatchmodeScores?)null)
                : Task.FromResult<WatchmodeScores?>(new WatchmodeScores
                {
                    TmdbScore = mergedDetails.UserRating,
                    CriticScore = mergedDetails.CriticScore
                });

            await Task.WhenAll(episodesTask, scoresTask);

            var sources = BuildInitialSources(mergedDetails);
            var tmdbWatchProviders = isTv ? tvFull?.WatchProviders : movieFull?.WatchProviders;

            return new LoadedBundle
            {
                Details = mergedDetails,
                CastCrew = castCrew,
                Seasons = seasons,
                Episodes = await episodesTask,
                Sources = sources,
                SimilarTitles = similar,
                Scores = await scoresTask,
                Releases = releases,
                TmdbWatchProviders = tmdbWatchProviders
            };
        }

        private static WatchmodeDetails? MergeWatchmodeAndTmdbDetails(WatchmodeDetails? wm, WatchmodeDetails? tmdb)
        {
            if (wm == null) return tmdb;
            if (tmdb == null) return wm;

            if (string.IsNullOrWhiteSpace(wm.PlotOverview)) wm.PlotOverview = tmdb.PlotOverview;
            if (string.IsNullOrWhiteSpace(wm.Trailer)) wm.Trailer = tmdb.Trailer;
            if (string.IsNullOrWhiteSpace(wm.UsRating)) wm.UsRating = tmdb.UsRating;
            if (string.IsNullOrWhiteSpace(wm.Backdrop)) wm.Backdrop = tmdb.Backdrop;
            if (string.IsNullOrWhiteSpace(wm.PosterLarge)) wm.PosterLarge = tmdb.PosterLarge;
            if (string.IsNullOrWhiteSpace(wm.Poster)) wm.Poster = tmdb.Poster;
            if (!wm.UserRating.HasValue || wm.UserRating <= 0) wm.UserRating = tmdb.UserRating;
            if (!wm.RuntimeMinutes.HasValue || wm.RuntimeMinutes <= 0) wm.RuntimeMinutes = tmdb.RuntimeMinutes;
            if (!wm.Year.HasValue || wm.Year <= 0) wm.Year = tmdb.Year;
            if (!wm.TmdbId.HasValue || wm.TmdbId <= 0) wm.TmdbId = tmdb.TmdbId;
            if (string.IsNullOrWhiteSpace(wm.ImdbId)) wm.ImdbId = tmdb.ImdbId;
            if (wm.GenreNames == null || wm.GenreNames.Count == 0) wm.GenreNames = tmdb.GenreNames;
            if (wm.NetworkNames == null || wm.NetworkNames.Count == 0) wm.NetworkNames = tmdb.NetworkNames;
            if (wm.StudioNames == null || wm.StudioNames.Count == 0) wm.StudioNames = tmdb.StudioNames;
            return wm;
        }

        private List<WatchmodeSource> BuildInitialSources(WatchmodeDetails details)
        {
            // Keep Watchmode sources only; if the active region is absent, LoadDetailsAsync queries
            // Watchmode /title/{id}/sources/ before any TMDB provider search-URL fallback runs.
            return details.Sources ?? new List<WatchmodeSource>();
        }

        private static List<WatchmodeSource> MergeFallbackSources(List<WatchmodeSource>? existing, List<WatchmodeSource> regionalFallback)
        {
            if (existing == null || existing.Count == 0)
            {
                return regionalFallback;
            }

            var merged = new List<WatchmodeSource>(regionalFallback);
            merged.AddRange(existing.Where(ws =>
                regionalFallback.All(rf => !string.Equals(ws.Region, rf.Region, StringComparison.OrdinalIgnoreCase))));
            return merged;
        }

        private async Task<List<WatchmodeEpisode>> LoadInitialTvEpisodesAsync(int tmdbId, List<WatchmodeSeason> seasons, long reqVer)
        {
            if (_tmdbService == null || seasons.Count == 0) return new List<WatchmodeEpisode>();

            var numberedSeasons = seasons.Where(s => s.Number > 0).OrderBy(s => s.Number).ToList();
            if (numberedSeasons.Count == 0) numberedSeasons = seasons.OrderBy(s => s.Number).ToList();

            var toFetch = numberedSeasons.Count <= 3
                ? numberedSeasons
                : numberedSeasons.Take(1).ToList();

            var tasks = toFetch.Select(s => SafeFetchAsync(() => _tmdbService.GetTvSeasonAsync(tmdbId, s.Number), (TmdbSeasonDetailsResponse?)null)).ToList();
            var responses = await Task.WhenAll(tasks);

            if (reqVer != Volatile.Read(ref _loadRequestVersion)) return new List<WatchmodeEpisode>();

            var episodes = new List<WatchmodeEpisode>();
            foreach (var resp in responses)
            {
                if (resp != null)
                {
                    episodes.AddRange(resp.MapToWatchmodeEpisodes());
                }
            }
            return episodes;
        }

        public async Task<List<WatchmodeEpisode>> LoadSeasonEpisodesAsync(int seasonNumber)
        {
            if (_tmdbService == null || Details?.TmdbId is not > 0) return new List<WatchmodeEpisode>();

            var existing = Episodes.Where(e => e.SeasonNumber == seasonNumber).OrderBy(e => e.EpisodeNumber).ToList();
            if (existing.Count > 0) return existing;

            var seasonDetails = await SafeFetchAsync(() => _tmdbService.GetTvSeasonAsync(Details.TmdbId.Value, seasonNumber), (TmdbSeasonDetailsResponse?)null);
            if (seasonDetails == null) return new List<WatchmodeEpisode>();

            var mapped = seasonDetails.MapToWatchmodeEpisodes();
            if (mapped.Count > 0)
            {
                var updated = new List<WatchmodeEpisode>(Episodes);
                updated.AddRange(mapped);
                Episodes = updated;
            }
            return mapped;
        }

        private static bool IsTvMediaType(string? mediaType)
        {
            return string.Equals(mediaType, "tv", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(mediaType, "tv_series", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(mediaType, "tv_miniseries", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsMovieMediaType(string? detailsType, string? mediaTypeHint)
        {
            if (!string.IsNullOrWhiteSpace(detailsType))
            {
                return !IsTvMediaType(detailsType);
            }
            return !IsTvMediaType(mediaTypeHint);
        }

        private static async Task<T> SafeFetchAsync<T>(Func<Task<T>> action, T fallback)
        {
            try
            {
                var result = await action();
                return result ?? fallback;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StreamingDetailsViewModel] Optional sub-resource failed: {ex.Message}");
                return fallback;
            }
        }

        public async Task ChangeRegionAsync(string newRegion)
        {
            if (string.IsNullOrWhiteSpace(newRegion)) return;
            string normalized = RegionHelper.NormalizeIsoRegion(newRegion);
            if (string.Equals(normalized, SelectedRegion, StringComparison.OrdinalIgnoreCase)) return;
            SelectedRegion = normalized;

            try
            {
                string lookupId = WatchmodeId > 0
                    ? WatchmodeId.ToString()
                    : ((Details?.TmdbId.HasValue == true && Details.TmdbId.Value > 0)
                        ? $"tmdb_{(IsTvMediaType(Details.Type) ? "tv" : "movie")}-{Details.TmdbId.Value}"
                        : TitleIdFallback);
                Sources = await _watchmodeService.GetSourcesAsync(lookupId, SelectedRegion, Details?.Title ?? string.Empty);
                UpdateGroupedSources();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to reload sources for region {newRegion}: {ex.Message}");
            }
        }

        public async Task CheckLocalMediaAsync(string? title)
        {
            try
            {
                LocalMatch = await LocalMediaMatcher.FindMatchingMediaAsync(title);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CheckLocalMediaAsync error: {ex.Message}");
            }
        }

        public SavedStreamingItem? FindSavedItem()
        {
            if (_streamingLibrary?.SavedItems == null) return null;

            string wmIdStr = WatchmodeId > 0 ? WatchmodeId.ToString() : string.Empty;
            string fallback = TitleIdFallback ?? string.Empty;
            string tmdbFormattedId = Details?.TmdbId.HasValue == true && Details.TmdbId.Value > 0
                ? $"tmdb_{(Details.Type is "tv" or "tv_series" or "tv_miniseries" ? "tv" : "movie")}-{Details.TmdbId.Value}"
                : string.Empty;
            string tmdbRawId = Details?.TmdbId.HasValue == true && Details.TmdbId.Value > 0
                ? Details.TmdbId.Value.ToString()
                : string.Empty;

            return _streamingLibrary.SavedItems.Find(i =>
                (!string.IsNullOrEmpty(wmIdStr) && i.Id == wmIdStr) ||
                (!string.IsNullOrEmpty(fallback) && string.Equals(i.Id, fallback, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(tmdbFormattedId) && string.Equals(i.Id, tmdbFormattedId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(tmdbRawId) && i.Id == tmdbRawId) ||
                (Details != null && !string.IsNullOrEmpty(Details.Title) && string.Equals(i.Title, Details.Title, StringComparison.OrdinalIgnoreCase)));
        }

        public void UpdateLibraryStatus()
        {
            var savedItem = FindSavedItem();
            IsSaved = savedItem != null;
            SavedWatchlistCategory = savedItem?.Watchlist ?? string.Empty;
        }

        public void SaveToWatchlist(string category)
        {
            if (Details == null || _streamingLibrary == null) return;

            var existing = FindSavedItem();
            if (existing != null)
            {
                existing.Watchlist = category;
                _streamingLibrary.Save();
            }
            else
            {
                string saveId = !string.IsNullOrEmpty(TitleIdFallback)
                    ? TitleIdFallback
                    : (WatchmodeId > 0
                        ? WatchmodeId.ToString()
                        : (Details.TmdbId.HasValue && Details.TmdbId.Value > 0
                            ? $"tmdb_{(Details.Type is "tv" or "tv_series" or "tv_miniseries" ? "tv" : "movie")}-{Details.TmdbId.Value}"
                            : (Details.Id > 0 ? Details.Id.ToString() : "0")));

                _streamingLibrary.AddItem(new SavedStreamingItem
                {
                    Id = saveId,
                    Title = Details.Title ?? "Unknown Title",
                    Subtitle = Details.Year?.ToString() ?? string.Empty,
                    PosterUrl = Details.DisplayPoster ?? string.Empty,
                    Type = (Details.Type is "tv" or "tv_series" or "tv_miniseries") ? StreamingItemType.TvShow : StreamingItemType.Movie,
                    Watchlist = category
                });
            }

            UpdateLibraryStatus();
        }

        public void RemoveFromWatchlist()
        {
            if (Details == null || _streamingLibrary == null) return;
            var existing = FindSavedItem();
            if (existing != null)
            {
                _streamingLibrary.RemoveItem(existing.Id, existing.Type);
            }
            else
            {
                _streamingLibrary.RemoveItem(WatchmodeId.ToString(), (Details.Type is "tv" or "tv_series" or "tv_miniseries") ? StreamingItemType.TvShow : StreamingItemType.Movie);
            }
            UpdateLibraryStatus();
        }

        public Task<WatchmodePersonDetails?> GetPersonDetailsAsync(int personId, string? fullName)
        {
            return _watchmodeService.GetPersonDetailsAsync(personId, fullName ?? string.Empty, isTmdbPersonId: true, CancellationToken.None);
        }

        private void UpdateGroupedSources()
        {
            GroupedSources = StreamingProviderHelper.GroupAndFilterSources(Sources, SelectedRegion, Details);
            QualityBadges = StreamingProviderHelper.ComputeQualityBadges(Sources, Details);
        }

        public void Cleanup()
        {
            Interlocked.Increment(ref _loadRequestVersion);
            Cast?.Clear();
            Crew?.Clear();
            Seasons?.Clear();
            Episodes?.Clear();
            Sources?.Clear();
            SimilarTitles?.Clear();
            Releases?.Clear();
            Details = null;
            Scores = null;
            LocalMatch = null;
            GroupedSources = new();
            QualityBadges?.Clear();
        }

        public void CancelLoading() => Interlocked.Increment(ref _loadRequestVersion);

        private static int GetCrewPriority(WatchmodeCastCrew c)
        {
            if (string.Equals(c.Type, "Cast", StringComparison.OrdinalIgnoreCase)) return 0;
            string role = c.Role ?? "";
            if (role.Contains("Director", StringComparison.OrdinalIgnoreCase)) return 1;
            if (role.Contains("Writer", StringComparison.OrdinalIgnoreCase) || role.Contains("Screenplay", StringComparison.OrdinalIgnoreCase)) return 2;
            if (role.Contains("Producer", StringComparison.OrdinalIgnoreCase)) return 3;
            return 10;
        }
    }
}
