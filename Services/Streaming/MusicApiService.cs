using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using Microsoft.Extensions.DependencyInjection;

namespace LumiereMediaPlayer.Services.Streaming
{
    public class MusicStreamingLink
    {
        public string ServiceName { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string IconUrl { get; set; } = string.Empty;
        public bool IsCanonical { get; set; }
    }

    public interface IMusicApiService
    {
        Task<List<MusicApiTrack>> SearchTracksAsync(string query, string filter, int limit = 50, CancellationToken cancellationToken = default);
        Task<MusicApiTrack?> LookupByIsrcAsync(string isrc, CancellationToken cancellationToken = default);
        Task<List<MusicStreamingLink>> GetStreamingLinksAsync(MusicApiTrack track, CancellationToken cancellationToken = default);

        Task<List<MusicStreamingLink>> GetStreamingLinksAsync(MusicApiTrack track, string region, CancellationToken cancellationToken = default)
            => GetStreamingLinksAsync(track, cancellationToken);

        Task<MusicCatalogPageResult> QueryCatalogAsync(MusicSearchOptions options, CancellationToken cancellationToken = default)
            => Task.FromResult(new MusicCatalogPageResult());

        Task<MusicTrendingBundle> GetTrendingBundleAsync(string region, int limit = 30, CancellationToken cancellationToken = default)
            => Task.FromResult(new MusicTrendingBundle());

        Task<MusicDetailBundle> GetDetailsBundleAsync(MusicApiTrack seed, string region, CancellationToken cancellationToken = default)
            => Task.FromResult(new MusicDetailBundle { Item = seed, Region = region });
    }

    public class MusicApiService : IMusicApiService
    {
        private const string BaseUrl = "https://api.musicapi.com/public";
        private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan LookupCacheTtl = TimeSpan.FromMinutes(30);
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly IMusicStreamingService _musicStreamingService;
        private readonly IMusicEnrichmentService _enrichmentService;
        private readonly IMusicKeyedProvidersService? _keyedProvidersService;
        private readonly Func<string, string, CancellationToken, TimeSpan?, Task<string>> _postTransport;
        private readonly Func<string, CancellationToken, TimeSpan?, Task<string>> _getTransport;
        private readonly Func<bool> _isMusicApiAvailable;
        private readonly bool _skipFallbackEnrichment;

        public MusicApiService() : this(null, null, null)
        {
        }

        [ActivatorUtilitiesConstructor]
        public MusicApiService(
            IMusicStreamingService? musicStreamingService,
            IMusicEnrichmentService? enrichmentService = null,
            IMusicKeyedProvidersService? keyedProvidersService = null)
            : this(musicStreamingService, null, null, null, enrichmentService, keyedProvidersService)
        {
        }

        internal MusicApiService(
            IMusicStreamingService? musicStreamingService,
            Func<string, string, CancellationToken, TimeSpan?, Task<string>>? postTransport,
            Func<string, CancellationToken, TimeSpan?, Task<string>>? getTransport,
            Func<bool>? isMusicApiAvailable = null,
            IMusicEnrichmentService? enrichmentService = null,
            IMusicKeyedProvidersService? keyedProvidersService = null)
        {
            _musicStreamingService = musicStreamingService ?? ResolveDefaultService<IMusicStreamingService>(() => new MusicStreamingService());
            _enrichmentService = enrichmentService ?? ResolveDefaultService<IMusicEnrichmentService>(() => new MusicEnrichmentService());
            bool hasInjectedMocksWithoutDi = keyedProvidersService == null &&
                                             App.Services == null &&
                                             (musicStreamingService != null || postTransport != null || getTransport != null || enrichmentService != null);
            _keyedProvidersService = keyedProvidersService ??
                                     (hasInjectedMocksWithoutDi ? null : ResolveDefaultService<IMusicKeyedProvidersService>(() => new MusicKeyedProvidersService()));
            _postTransport = postTransport ?? ((servicePath, jsonBody, ct, ttl) =>
                HttpHelper.PostStringAsync(servicePath, jsonBody, $"{BaseUrl}/{servicePath.Replace("musicapi/", string.Empty, StringComparison.OrdinalIgnoreCase)}", ct, ttl));
            _getTransport = getTransport ?? ((servicePath, ct, ttl) =>
                HttpHelper.GetStringAsync(servicePath, $"{BaseUrl}/{servicePath.Replace("musicapi/", string.Empty, StringComparison.OrdinalIgnoreCase)}", ct, ttl));
            _isMusicApiAvailable = isMusicApiAvailable ?? IsMusicApiConfigured;
            // Preserve offline determinism for unit tests that inject custom HTTP transports without a mock enrichment service.
            _skipFallbackEnrichment = enrichmentService == null && (postTransport != null || getTransport != null);
        }

        private static T ResolveDefaultService<T>(Func<T> fallback) where T : class
        {
            try
            {
                if (App.Services?.GetService(typeof(T)) is T svc)
                {
                    return svc;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return fallback();
        }

        private static bool IsMusicApiConfigured()
        {
            // Paid MusicAPI.com infrastructure is disabled by default in favor of our free multi-API concoction
            // unless explicitly enabled via test injection.
            return false;
        }

        // ── PUBLIC SEARCH & DISCOVER ORCHESTRATION ──────────────────────────────────────────────

        public async Task<List<MusicApiTrack>> SearchTracksAsync(
            string query,
            string filter,
            int limit = 50,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<MusicApiTrack>();

            string normalizedFilter = (filter ?? "Songs").Trim();
            string filterLower = normalizedFilter.ToLowerInvariant();
            bool supportsMusicApiFilter = filterLower is "songs" or "albums" or "artists" or "playlists";

            if (_isMusicApiAvailable() && supportsMusicApiFilter)
            {
                try
                {
                    var requestPayload = BuildPublicSearchRequest(query, filterLower);
                    string jsonBody = JsonSerializer.Serialize(requestPayload, _jsonOptions);
                    string json = await _postTransport("musicapi/search", jsonBody, cancellationToken, SearchCacheTtl).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var publicResp = JsonSerializer.Deserialize<MusicApiPublicSearchResponse>(json, _jsonOptions);
                        var items = publicResp?.Tracks != null && publicResp.Tracks.Count > 0
                            ? publicResp.Tracks
                            : publicResp?.Results;

                        if (items != null && items.Count > 0)
                        {
                            var grouped = MusicApiTrack.FromMusicApiPublicItems(items, normalizedFilter);
                            if (grouped.Count > 0)
                            {
                                return grouped.Take(limit).ToList();
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"MusicApi Search Error (falling back to free multi-API stack): {ex.Message}");
                }
            }

            var catalogPage = await QueryCatalogAsync(new MusicSearchOptions
            {
                Query = query,
                Filter = normalizedFilter,
                Region = RegionHelper.GetDefaultDetectedRegion(),
                Page = 1,
                PageSize = limit
            }, cancellationToken).ConfigureAwait(false);

            return catalogPage.Items.Take(limit).ToList();
        }

        public async Task<MusicCatalogPageResult> QueryCatalogAsync(
            MusicSearchOptions options,
            CancellationToken cancellationToken = default)
        {
            string region = RegionHelper.NormalizeIsoRegion(options?.Region);
            string filter = string.IsNullOrWhiteSpace(options?.Filter) ? "Songs" : options!.Filter.Trim();
            string filterLower = filter.ToLowerInvariant();
            string genre = options?.Genre ?? "All Genres";
            string sortBy = options?.SortBy ?? "Popularity";
            string quickFilter = options?.QuickFilter ?? string.Empty;
            string query = options?.Query?.Trim() ?? string.Empty;
            int page = Math.Max(1, options?.Page ?? 1);
            int pageSize = Math.Clamp(options?.PageSize ?? 30, 5, 50);
            int offset = (page - 1) * pageSize;

            List<MusicApiTrack> results;
            bool hasMore = false;
            int totalPages = page;

            if (string.IsNullOrWhiteSpace(query))
            {
                (results, hasMore, totalPages) = await BrowseDiscoverAsync(region, filter, filterLower, genre, quickFilter, page, pageSize, offset, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                (results, hasMore, totalPages) = await ExecuteSearchMultiApiAsync(query, region, filter, filterLower, genre, page, pageSize, offset, cancellationToken).ConfigureAwait(false);
            }

            results = ApplySorting(results, sortBy);

            return new MusicCatalogPageResult
            {
                Items = results.Take(pageSize).ToList(),
                HasMore = hasMore,
                EstimatedTotalPages = Math.Max(page, totalPages)
            };
        }

        private async Task<(List<MusicApiTrack> Items, bool HasMore, int TotalPages)> BrowseDiscoverAsync(
            string region,
            string filter,
            string filterLower,
            string genre,
            string quickFilter,
            int page,
            int pageSize,
            int offset,
            CancellationToken cancellationToken)
        {
            var genreDesc = StreamingRegionPreferences.ResolveMusicGenre(genre);
            List<MusicApiTrack> all = new();

            if (string.Equals(quickFilter, "MusicVideos", StringComparison.OrdinalIgnoreCase) || filterLower == "music videos")
            {
                string seed = genreDesc != null
                    ? genreDesc.SearchTerm
                    : StreamingRegionPreferences.GetMusicSurpriseSeedQuery(region, page - 1);
                var mv = await _musicStreamingService.SearchMusicVideosAsync(seed, region, 40, cancellationToken).ConfigureAwait(false);
                all = mv.Select(t =>
                {
                    var mapped = MusicApiTrack.FromITunesTrack(t);
                    mapped.ResultType = "Music Video";
                    return mapped;
                }).ToList();
            }
            else if (string.Equals(quickFilter, "Playlists", StringComparison.OrdinalIgnoreCase) || filterLower == "playlists")
            {
                string plQuery = genreDesc != null
                    ? $"{genreDesc.SearchTerm} {StreamingRegionPreferences.GetDefaultPlaylistQueryForRegion(region)}"
                    : StreamingRegionPreferences.GetDefaultPlaylistQueryForRegion(region);

                var deezerPlaylists = await _enrichmentService.SearchDeezerPlaylistsAsync(plQuery, pageSize, offset, cancellationToken).ConfigureAwait(false);
                if (deezerPlaylists.Count > 0)
                {
                    return (deezerPlaylists, deezerPlaylists.Count >= pageSize, deezerPlaylists.Count >= pageSize ? page + 1 : page);
                }

                var mixFallback = await _musicStreamingService.SearchPlaylistsAsync(plQuery, pageSize).ConfigureAwait(false);
                all = mixFallback.Select(t =>
                {
                    var mapped = MusicApiTrack.FromITunesTrack(t);
                    mapped.ResultType = "Playlist";
                    return mapped;
                }).ToList();
            }
            else if (string.Equals(quickFilter, "NewReleases", StringComparison.OrdinalIgnoreCase))
            {
                var appleAlbumsTask = _musicStreamingService.GetChartAlbumsAsync(region, 30, cancellationToken);
                var listenBrainzTask = _enrichmentService.GetListenBrainzFreshReleasesAsync(14, 20, cancellationToken);
                await Task.WhenAll(appleAlbumsTask, listenBrainzTask).ConfigureAwait(false);

                var combined = new List<MusicApiTrack>();
                combined.AddRange(appleAlbumsTask.Result.Select(t =>
                {
                    var mapped = MusicApiTrack.FromITunesTrack(t);
                    mapped.ResultType = "Album";
                    return mapped;
                }));
                combined.AddRange(listenBrainzTask.Result);
                all = DeduplicateTracks(combined);
            }
            else if (genreDesc != null)
            {
                if (filterLower == "artists")
                {
                    var dzArtistsTask = _enrichmentService.GetDeezerGenreArtistsAsync(genreDesc.DeezerGenreId, 25, cancellationToken);
                    var itArtistsTask = _musicStreamingService.SearchMusicRegionalAsync(genreDesc.SearchTerm, "musicArtist", region, 20, 0, null, cancellationToken);
                    await Task.WhenAll(dzArtistsTask, itArtistsTask).ConfigureAwait(false);
                    all = MergeTracksPreferPrimary(
                        dzArtistsTask.Result,
                        itArtistsTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Artist"; return m; }));
                }
                else
                {
                    string feedType = filterLower == "albums" ? "topalbums" : "topsongs";
                    var genreChart = await _musicStreamingService.GetGenreChartTracksAsync(region, genreDesc.ITunesGenreId, feedType, 50, cancellationToken).ConfigureAwait(false);
                    if (genreChart.Count > 0)
                    {
                        all = genreChart.Select(t =>
                        {
                            var mapped = MusicApiTrack.FromITunesTrack(t);
                            mapped.ResultType = filterLower == "albums" ? "Album" : "Song";
                            return mapped;
                        }).ToList();
                    }
                    else
                    {
                        string entity = filterLower == "albums" ? "album" : "song";
                        var searchFallback = await _musicStreamingService.SearchMusicRegionalAsync(genreDesc.SearchTerm, entity, region, 45, 0, null, cancellationToken).ConfigureAwait(false);
                        all = searchFallback.Select(t =>
                        {
                            var mapped = MusicApiTrack.FromITunesTrack(t);
                            mapped.ResultType = filterLower == "albums" ? "Album" : "Song";
                            return mapped;
                        }).ToList();
                    }
                }
            }
            else if (filterLower == "albums")
            {
                var albums = await _musicStreamingService.GetChartAlbumsAsync(region, 50, cancellationToken).ConfigureAwait(false);
                all = albums.Select(t =>
                {
                    var mapped = MusicApiTrack.FromITunesTrack(t);
                    mapped.ResultType = "Album";
                    return mapped;
                }).ToList();
            }
            else if (filterLower == "artists")
            {
                // Derive real regional charting artists, then upgrade portraits with Deezer 1000x1000 artist lookup
                var chartSongs = await _musicStreamingService.GetChartTracksAsync(region, 40, cancellationToken).ConfigureAwait(false);
                var uniqueArtists = chartSongs
                    .Where(t => !string.IsNullOrWhiteSpace(t.ArtistName))
                    .GroupBy(t => t.ArtistName.Split(',', '&')[0].Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Take(20)
                    .ToList();

                var artistCards = uniqueArtists.Select(t =>
                {
                    string cleanArtist = t.ArtistName.Split(',', '&')[0].Trim();
                    return new MusicApiTrack
                    {
                        Id = t.ArtistId > 0 ? t.ArtistId.ToString()! : cleanArtist,
                        ArtistId = t.ArtistId > 0 ? t.ArtistId.ToString() : null,
                        Name = cleanArtist,
                        Artist = cleanArtist,
                        ArtworkUrl = t.HighResArtworkUrl,
                        PrimaryGenre = t.PrimaryGenreName,
                        ResultType = "Artist",
                        ExternalUrls = new MusicApiExternalUrls
                        {
                            AppleMusic = t.ArtistLinkUrl ?? t.ArtistViewUrl
                        }
                    };
                }).ToList();

                var dzTop = await _enrichmentService.SearchDeezerArtistsAsync(artistCards.FirstOrDefault()?.Name ?? "hits", 8, 0, cancellationToken).ConfigureAwait(false);
                all = artistCards.Count > 0 ? artistCards : dzTop;
            }
            else
            {
                var songsTask = _musicStreamingService.GetChartTracksAsync(region, 50, cancellationToken);
                var dzChartTask = _enrichmentService.GetDeezerChartTracksAsync(25, cancellationToken);
                await Task.WhenAll(songsTask, dzChartTask).ConfigureAwait(false);

                all = MergeTracksPreferPrimary(
                    songsTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }),
                    dzChartTask.Result);
            }

            if (all.Count == 0) return (new List<MusicApiTrack>(), false, 1);

            int totalPgs = Math.Max(1, (int)Math.Ceiling(all.Count / (double)pageSize));
            if (offset >= all.Count) offset = 0;
            var paged = all.Skip(offset).Take(pageSize).ToList();
            return (paged, page < totalPgs, totalPgs);
        }

        private async Task<(List<MusicApiTrack> Items, bool HasMore, int TotalPages)> ExecuteSearchMultiApiAsync(
            string query,
            string region,
            string filter,
            string filterLower,
            string genre,
            int page,
            int pageSize,
            int offset,
            CancellationToken cancellationToken)
        {
            var genreDesc = StreamingRegionPreferences.ResolveMusicGenre(genre);
            string scopedQuery = genreDesc != null && !query.Contains(genreDesc.Name, StringComparison.OrdinalIgnoreCase)
                ? $"{query} {genreDesc.SearchTerm}"
                : query;

            List<MusicApiTrack> items;

            switch (filterLower)
            {
                case "artists":
                    {
                        var itTask = _musicStreamingService.SearchMusicRegionalAsync(scopedQuery, "musicArtist", region, pageSize, offset, null, cancellationToken);
                        var dzTask = _enrichmentService.SearchDeezerArtistsAsync(scopedQuery, pageSize, offset, cancellationToken);
                        await Task.WhenAll(itTask, dzTask).ConfigureAwait(false);

                        var dzMapped = dzTask.Result;
                        var itMapped = itTask.Result.Select(t =>
                        {
                            var m = MusicApiTrack.FromITunesTrack(t);
                            m.ResultType = "Artist";
                            return m;
                        });
                        // Prefer Deezer for Artists because Deezer has 1000x1000 photos & fan counts, merged with iTunes IDs/URLs
                        items = MergeTracksPreferPrimary(dzMapped, itMapped);
                        break;
                    }

                case "albums":
                    {
                        var itTask = _musicStreamingService.SearchMusicRegionalAsync(scopedQuery, "album", region, pageSize, offset, null, cancellationToken);
                        var dzTask = _enrichmentService.SearchDeezerAlbumsAsync(scopedQuery, pageSize, offset, cancellationToken);
                        await Task.WhenAll(itTask, dzTask).ConfigureAwait(false);

                        items = MergeTracksPreferPrimary(
                            itTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Album"; return m; }),
                            dzTask.Result);
                        break;
                    }

                case "playlists":
                    {
                        var dzPlaylists = await _enrichmentService.SearchDeezerPlaylistsAsync(scopedQuery, pageSize, offset, cancellationToken).ConfigureAwait(false);
                        if (dzPlaylists.Count > 0)
                        {
                            items = dzPlaylists;
                        }
                        else
                        {
                            var mixFallback = await _musicStreamingService.SearchPlaylistsAsync(scopedQuery, pageSize).ConfigureAwait(false);
                            items = mixFallback.Select(t =>
                            {
                                var m = MusicApiTrack.FromITunesTrack(t);
                                m.ResultType = "Playlist";
                                return m;
                            }).ToList();
                        }
                        break;
                    }

                case "music videos":
                    {
                        var mv = await _musicStreamingService.SearchMusicVideosAsync(scopedQuery, region, pageSize, cancellationToken).ConfigureAwait(false);
                        items = mv.Select(t =>
                        {
                            var m = MusicApiTrack.FromITunesTrack(t);
                            m.ResultType = "Music Video";
                            return m;
                        }).ToList();
                        break;
                    }

                case "producers":
                case "lyricists":
                    {
                        var mbTracks = await _enrichmentService.SearchMusicBrainzCreditsAsync(query, filter, Math.Min(12, pageSize), cancellationToken).ConfigureAwait(false);
                        if (mbTracks.Count > 0)
                        {
                            await HydrateTracksWithITunesArtworkAndPreviewsAsync(mbTracks, region, maxHydrations: 8, cancellationToken).ConfigureAwait(false);
                            items = mbTracks;
                        }
                        else
                        {
                            string roleWord = filterLower == "producers" ? "producer" : "lyricist";
                            var fallback = await _musicStreamingService.SearchMusicRegionalAsync($"{query} {roleWord}", "song", region, pageSize, offset, null, cancellationToken).ConfigureAwait(false);
                            items = fallback.Select(t =>
                            {
                                var m = MusicApiTrack.FromITunesTrack(t);
                                m.ResultType = filter;
                                return m;
                            }).ToList();
                        }
                        break;
                    }

                case "composers":
                    {
                        var itTask = _musicStreamingService.SearchMusicRegionalAsync(query, "song", region, pageSize, offset, "composerTerm", cancellationToken);
                        var mbTask = _enrichmentService.SearchMusicBrainzCreditsAsync(query, "Composer", 8, cancellationToken);
                        await Task.WhenAll(itTask, mbTask).ConfigureAwait(false);

                        var mbHydrated = mbTask.Result;
                        if (mbHydrated.Count > 0 && itTask.Result.Count < 5)
                        {
                            await HydrateTracksWithITunesArtworkAndPreviewsAsync(mbHydrated, region, maxHydrations: 6, cancellationToken).ConfigureAwait(false);
                        }

                        items = MergeTracksPreferPrimary(
                            itTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Composer"; return m; }),
                            mbHydrated);
                        break;
                    }

                default: // Songs
                    {
                        var itTask = _musicStreamingService.SearchMusicRegionalAsync(scopedQuery, "song", region, pageSize, offset, null, cancellationToken);
                        var dzTask = _enrichmentService.SearchDeezerTracksAsync(scopedQuery, pageSize, offset, cancellationToken);
                        await Task.WhenAll(itTask, dzTask).ConfigureAwait(false);

                        items = MergeTracksPreferPrimary(
                            itTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }),
                            dzTask.Result);
                        break;
                    }
            }

            bool hasMore = items.Count >= Math.Max(8, pageSize - 2) && page < 5;
            return (items, hasMore, hasMore ? page + 1 : page);
        }

        // ── TRENDING HERO & GRID BUNDLE ──────────────────────────────────────────────────────────

        public async Task<MusicTrendingBundle> GetTrendingBundleAsync(string region, int limit = 30, CancellationToken cancellationToken = default)
        {
            string normalizedRegion = RegionHelper.NormalizeIsoRegion(region);
            var songsTask = _musicStreamingService.GetChartTracksAsync(normalizedRegion, Math.Clamp(limit, 10, 50), cancellationToken);
            var albumsTask = _musicStreamingService.GetChartAlbumsAsync(normalizedRegion, 15, cancellationToken);
            await Task.WhenAll(songsTask, albumsTask).ConfigureAwait(false);

            var topSongs = songsTask.Result.Select(t =>
            {
                var mapped = MusicApiTrack.FromITunesTrack(t);
                mapped.ArtworkUrl = t.GetArtworkUrl(1000) ?? mapped.ArtworkUrl;
                mapped.ResultType = "Song";
                return mapped;
            }).ToList();

            var topAlbums = albumsTask.Result.Select(t =>
            {
                var mapped = MusicApiTrack.FromITunesTrack(t);
                mapped.ArtworkUrl = t.GetArtworkUrl(1000) ?? mapped.ArtworkUrl;
                mapped.ResultType = "Album";
                return mapped;
            }).ToList();

            var hero = new List<MusicApiTrack>();
            hero.AddRange(topSongs.Take(3));
            hero.AddRange(topAlbums.Take(2));
            if (hero.Count < 5)
            {
                hero.AddRange(topSongs.Skip(3).Take(5 - hero.Count));
            }

            // Enrich first hero item with 1080p music video preview when available
            if (hero.Count > 0)
            {
                try
                {
                    var mvMatches = await _musicStreamingService.SearchMusicVideosAsync($"{hero[0].Name} {hero[0].DisplayArtist}", normalizedRegion, 1, cancellationToken).ConfigureAwait(false);
                    if (mvMatches.Count > 0 && !string.IsNullOrWhiteSpace(mvMatches[0].PreviewUrl))
                    {
                        hero[0].MusicVideoPreviewUrl ??= mvMatches[0].PreviewUrl;
                        hero[0].MusicVideoUrl ??= mvMatches[0].TrackViewUrl;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            var grid = new List<MusicApiTrack>();
            grid.AddRange(topSongs.Skip(3));
            grid.AddRange(topAlbums);

            return new MusicTrendingBundle
            {
                HeroItems = DeduplicateTracks(hero),
                GridItems = DeduplicateTracks(grid)
            };
        }

        // ── DEDICATED DETAILS BUNDLE ORCHESTRATOR ────────────────────────────────────────────────

        public async Task<MusicDetailBundle> GetDetailsBundleAsync(
            MusicApiTrack seed,
            string region,
            CancellationToken cancellationToken = default)
        {
            string normalizedRegion = RegionHelper.NormalizeIsoRegion(region);
            var item = CloneTrack(seed);
            var bundle = new MusicDetailBundle
            {
                Item = item,
                Region = normalizedRegion,
                ReleaseDate = item.ReleaseDate,
                RecordLabel = item.RecordLabel,
                Genres = item.Genres?.Count > 0
                    ? new List<string>(item.Genres)
                    : (!string.IsNullOrWhiteSpace(item.PrimaryGenre) ? new List<string> { item.PrimaryGenre! } : new List<string>())
            };

            string primaryArtist = item.DisplayArtist.Split(',', '&')[0].Trim();
            bool isArtist = string.Equals(item.ResultType, "Artist", StringComparison.OrdinalIgnoreCase);
            bool isAlbum = string.Equals(item.ResultType, "Album", StringComparison.OrdinalIgnoreCase);
            bool isPlaylist = string.Equals(item.ResultType, "Playlist", StringComparison.OrdinalIgnoreCase);
            bool isTrackLike = !isArtist && !isAlbum && !isPlaylist;

            // Recover missing ISRC and Deezer link keyless before Credits/Lyrics/Link fanout where helpful
            item.ExternalUrls ??= new MusicApiExternalUrls();
            if ((isTrackLike || isAlbum) &&
                (string.IsNullOrWhiteSpace(item.Isrc) || string.IsNullOrWhiteSpace(item.ExternalUrls.Deezer)))
            {
                await TryResolveDeezerEntityAndIsrcAsync(item, cancellationToken).ConfigureAwait(false);
            }
            if (isTrackLike &&
                string.IsNullOrWhiteSpace(item.Isrc) &&
                _keyedProvidersService is MusicKeyedProvidersService concretePreTidal &&
                !string.IsNullOrWhiteSpace(item.Name))
            {
                var preTidal = await concretePreTidal.ResolveTidalWithIsrcAsync(item.Name, item.ResultType ?? "Song", item.DisplayArtist, null, normalizedRegion, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(preTidal.RecoveredIsrc))
                {
                    item.Isrc = preTidal.RecoveredIsrc;
                }
                if (!string.IsNullOrWhiteSpace(preTidal.Url))
                {
                    item.ExternalUrls.Tidal ??= preTidal.Url;
                }
            }

            // Fire parallel non-blocking enrichment calls
            var tracklistTask = ResolveTracklistAndDiscographyAsync(item, normalizedRegion, bundle, cancellationToken);
            var artistMetaTask = !string.IsNullOrWhiteSpace(primaryArtist) || isArtist
                ? _enrichmentService.GetArtistMetadataAsync(isArtist ? item.Name : primaryArtist, cancellationToken)
                : Task.FromResult(new MusicArtistMetadataResult());
            var releaseGroupMetaTask = isAlbum && !string.IsNullOrWhiteSpace(item.Name)
                ? _enrichmentService.GetReleaseGroupMetadataAsync(item.Name, primaryArtist, cancellationToken)
                : Task.FromResult(new MusicArtistMetadataResult());
            var creditsTask = isTrackLike
                ? _enrichmentService.GetTrackCreditsAndUrlsAsync(item.Name, primaryArtist, item.Isrc, cancellationToken)
                : Task.FromResult(new MusicTrackCreditsResult());
            var discogsCreditsTask = _keyedProvidersService != null && (isTrackLike || isAlbum)
                ? _keyedProvidersService.GetDiscogsCreditsAsync(item.Name, primaryArtist, item.Album, cancellationToken)
                : Task.FromResult(new List<MusicCreditPerson>());
            var geniusCreditsTask = _keyedProvidersService != null && isTrackLike
                ? _keyedProvidersService.GetGeniusTrackCreditsAsync(item.Name, primaryArtist, cancellationToken)
                : Task.FromResult(new GeniusCreditsResult());
            var lyricsTask = isTrackLike
                ? _enrichmentService.GetLyricsAsync(item.Name, primaryArtist, item.Album, item.DurationMs.HasValue ? item.DurationMs.Value / 1000 : null, cancellationToken)
                : Task.FromResult<MusicLyricsResult?>(null);
            var videoTask = !isPlaylist
                ? _musicStreamingService.SearchMusicVideosAsync(isArtist ? item.Name : $"{item.Name} {primaryArtist}", normalizedRegion, 4, cancellationToken)
                : Task.FromResult(new List<ITunesTrack>());
            var localTask = ResolveLocalAudioMatchAsync(item);
            var deezerArtistTask = (!string.IsNullOrWhiteSpace(primaryArtist) || isArtist)
                ? ResolveDeezerArtistRelatedAsync(item, isArtist ? item.Name : primaryArtist, cancellationToken)
                : Task.FromResult<(MusicApiTrack? Artist, List<MusicApiTrack> Related)>((null, new()));

            await Task.WhenAll(tracklistTask, artistMetaTask, releaseGroupMetaTask, creditsTask, discogsCreditsTask, geniusCreditsTask, lyricsTask, videoTask, localTask, deezerArtistTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return bundle;

            // Merge Artist Metadata (ActiveYears stays Artist-only so Albums/Songs don't display birth/formation spans)
            var artistMeta = artistMetaTask.Result ?? new MusicArtistMetadataResult();
            var releaseGroupMeta = releaseGroupMetaTask.Result ?? new MusicArtistMetadataResult();
            var mbCredits = creditsTask.Result ?? new MusicTrackCreditsResult();

            bundle.CountryArea = artistMeta.CountryArea;
            bundle.ActiveYears = isArtist ? artistMeta.ActiveYears : null;
            if (isArtist)
            {
                item.MusicBrainzId ??= artistMeta.MusicBrainzId;
            }
            else if (isAlbum && !string.IsNullOrWhiteSpace(releaseGroupMeta.MusicBrainzId))
            {
                item.MusicBrainzId ??= releaseGroupMeta.MusicBrainzId;
            }

            if (artistMeta.Genres.Count > 0)
            {
                foreach (var g in artistMeta.Genres)
                {
                    if (!bundle.Genres.Contains(g, StringComparer.OrdinalIgnoreCase)) bundle.Genres.Add(g);
                }
            }

            item.ExternalUrls ??= new MusicApiExternalUrls();
            if (isAlbum)
            {
                MergeExternalUrls(item.ExternalUrls, releaseGroupMeta.ExternalUrls);
            }
            else if (isTrackLike)
            {
                MergeExternalUrls(item.ExternalUrls, mbCredits.ExternalUrls);
            }

            if (isArtist)
            {
                MergeExternalUrls(item.ExternalUrls, artistMeta.ExternalUrls);
            }
            else
            {
                MergeArtistReferenceUrlsOnly(item.ExternalUrls, artistMeta.ExternalUrls);
            }

            // Merge Track Credits (MusicBrainz -> Genius -> Discogs -> Deezer Contributors)
            var creditSources = new List<string>();
            if (!string.IsNullOrWhiteSpace(mbCredits.Isrc)) item.Isrc ??= mbCredits.Isrc;
            if (isTrackLike && !string.IsNullOrWhiteSpace(mbCredits.MusicBrainzId))
            {
                item.MusicBrainzId ??= mbCredits.MusicBrainzId;
            }
            if (MergeCreditsDedup(bundle.Credits, mbCredits.Credits))
            {
                creditSources.Add("MusicBrainz");
            }

            // Fetch Wikipedia Summary + Wikidata links + ListenBrainz similar artists in parallel.
            // For Albums/Songs, prefer the release/track's own Wikipedia summary (including Wikidata enwiki sitelinks),
            // falling back to the artist's disambiguated bio and never accepting disambiguation/name-list pages.
            string? entityWikiSlug = isAlbum
                ? (releaseGroupMeta.WikipediaSlug ?? releaseGroupMeta.ExternalUrls.Wikipedia)
                : (isTrackLike ? mbCredits.ExternalUrls.Wikipedia : null);
            string? entityWikidataId = isAlbum
                ? releaseGroupMeta.WikidataId
                : (isTrackLike ? mbCredits.WikidataId : null);

            var entityWikiTask = !isArtist && !string.IsNullOrWhiteSpace(entityWikiSlug)
                ? _enrichmentService.GetWikipediaSummaryAsync(entityWikiSlug!, cancellationToken)
                : Task.FromResult<WikipediaSummaryDto?>(null);
            var entityWikidataTask = !isArtist && !string.IsNullOrWhiteSpace(entityWikidataId)
                ? _enrichmentService.GetWikidataExternalUrlsAsync(entityWikidataId!, cancellationToken)
                : Task.FromResult(new MusicApiExternalUrls());
            var artistWikiTask = !string.IsNullOrWhiteSpace(artistMeta.WikipediaSlug)
                ? _enrichmentService.GetWikipediaSummaryAsync(artistMeta.WikipediaSlug!, cancellationToken)
                : Task.FromResult<WikipediaSummaryDto?>(null);
            var artistWikidataTask = !string.IsNullOrWhiteSpace(artistMeta.WikidataId)
                ? _enrichmentService.GetWikidataExternalUrlsAsync(artistMeta.WikidataId!, cancellationToken)
                : Task.FromResult(new MusicApiExternalUrls());
            var lbSimilarTask = !string.IsNullOrWhiteSpace(artistMeta.MusicBrainzId) && deezerArtistTask.Result.Related.Count < 4
                ? _enrichmentService.GetListenBrainzSimilarArtistsAsync(artistMeta.MusicBrainzId!, 12, cancellationToken)
                : Task.FromResult(new List<MusicApiTrack>());

            await Task.WhenAll(entityWikiTask, entityWikidataTask, artistWikiTask, artistWikidataTask, lbSimilarTask).ConfigureAwait(false);

            var entityWikidataUrls = entityWikidataTask.Result ?? new MusicApiExternalUrls();
            var artistWikidataUrls = artistWikidataTask.Result ?? new MusicApiExternalUrls();

            async Task<WikipediaSummaryDto?> ResolveValidatedSummaryAsync(
                WikipediaSummaryDto? preFetched,
                string? wikidataWikiUrl,
                string? fallbackQuery)
            {
                if (!MusicEnrichmentService.IsDisambiguationOrNameList(preFetched))
                {
                    return preFetched;
                }

                if (!string.IsNullOrWhiteSpace(wikidataWikiUrl))
                {
                    var fromSitelink = await _enrichmentService.GetWikipediaSummaryAsync(
                        wikidataWikiUrl!,
                        cancellationToken).ConfigureAwait(false);
                    if (!MusicEnrichmentService.IsDisambiguationOrNameList(fromSitelink))
                    {
                        return fromSitelink;
                    }
                }

                if (!string.IsNullOrWhiteSpace(fallbackQuery))
                {
                    var fromFallback = await _enrichmentService.GetWikipediaSummaryAsync(
                        fallbackQuery!,
                        cancellationToken).ConfigureAwait(false);
                    if (!MusicEnrichmentService.IsDisambiguationOrNameList(fromFallback))
                    {
                        return fromFallback;
                    }
                }

                return null;
            }

            WikipediaSummaryDto? wiki = null;
            if (!isArtist)
            {
                wiki = await ResolveValidatedSummaryAsync(
                    entityWikiTask.Result,
                    entityWikidataUrls.Wikipedia,
                    fallbackQuery: null).ConfigureAwait(false);

                if (wiki != null && !string.IsNullOrWhiteSpace(entityWikidataUrls.Wikipedia))
                {
                    item.ExternalUrls.Wikipedia = entityWikidataUrls.Wikipedia;
                }

                if (isAlbum)
                {
                    MergeExternalUrls(item.ExternalUrls, entityWikidataUrls);
                }
                else
                {
                    MergeArtistReferenceUrlsOnly(item.ExternalUrls, entityWikidataUrls);
                }
            }

            if (wiki == null)
            {
                string? artistFallbackQuery =
                    string.IsNullOrWhiteSpace(artistMeta.WikipediaSlug) &&
                    string.IsNullOrWhiteSpace(artistWikidataUrls.Wikipedia)
                        ? (isArtist ? item.Name : primaryArtist)
                        : null;

                wiki = await ResolveValidatedSummaryAsync(
                    artistWikiTask.Result,
                    artistWikidataUrls.Wikipedia,
                    artistFallbackQuery).ConfigureAwait(false);
            }

            if (wiki != null)
            {
                bundle.BioSummary = wiki.Extract;
                if (string.IsNullOrWhiteSpace(item.ArtworkUrl) && !string.IsNullOrWhiteSpace(wiki.OriginalImage?.Source ?? wiki.Thumbnail?.Source))
                {
                    item.ArtworkUrl = wiki.OriginalImage?.Source ?? wiki.Thumbnail?.Source;
                }
                if (string.IsNullOrWhiteSpace(artistMeta.WikidataId) && !string.IsNullOrWhiteSpace(wiki.WikibaseItem))
                {
                    var wdFallback = await _enrichmentService.GetWikidataExternalUrlsAsync(wiki.WikibaseItem!, cancellationToken).ConfigureAwait(false);
                    if (isArtist)
                    {
                        MergeExternalUrls(item.ExternalUrls, wdFallback);
                    }
                    else
                    {
                        MergeArtistReferenceUrlsOnly(item.ExternalUrls, wdFallback);
                    }
                }
            }

            if (isArtist)
            {
                MergeExternalUrls(item.ExternalUrls, artistWikidataUrls);
            }
            else
            {
                MergeArtistReferenceUrlsOnly(item.ExternalUrls, artistWikidataUrls);
            }

            var geniusRes = geniusCreditsTask.Result;
            if (!string.IsNullOrWhiteSpace(geniusRes.GeniusUrl))
            {
                bundle.GeniusUrl = geniusRes.GeniusUrl;
                item.ExternalUrls.Genius ??= geniusRes.GeniusUrl;
            }
            if (MergeCreditsDedup(bundle.Credits, geniusRes.Credits))
            {
                creditSources.Add("Genius");
            }

            if (MergeCreditsDedup(bundle.Credits, discogsCreditsTask.Result))
            {
                creditSources.Add("Discogs");
            }

            if (!string.IsNullOrWhiteSpace(item.Isrc))
            {
                var (dzTrack, dzContributors) = await _enrichmentService.LookupDeezerTrackByIsrcAsync(item.Isrc!, cancellationToken).ConfigureAwait(false);
                if (dzTrack != null)
                {
                    MergeExternalUrls(item.ExternalUrls, dzTrack.ExternalUrls ?? new MusicApiExternalUrls());
                    if (string.IsNullOrWhiteSpace(bundle.ReleaseDate)) bundle.ReleaseDate = dzTrack.ReleaseDate;
                    if (string.IsNullOrWhiteSpace(bundle.RecordLabel)) bundle.RecordLabel = dzTrack.RecordLabel;
                }
                if (MergeCreditsDedup(bundle.Credits, dzContributors))
                {
                    creditSources.Add("Deezer");
                }
            }

            if (creditSources.Count > 0)
            {
                bundle.CreditSourcesLabel = $"Credits via {string.Join(" \u2022 ", creditSources)}";
            }

            // Deezer Artist upgrade + Similar Artists
            var (dzArtist, dzRelated) = deezerArtistTask.Result;
            if (dzArtist != null)
            {
                if (isArtist && !string.IsNullOrWhiteSpace(dzArtist.ArtworkUrl)) item.ArtworkUrl = dzArtist.ArtworkUrl;
                item.FanCount ??= dzArtist.FanCount;
                if (isArtist)
                {
                    MergeExternalUrls(item.ExternalUrls, dzArtist.ExternalUrls ?? new MusicApiExternalUrls());
                }
            }
            bundle.SimilarArtists = MergeTracksPreferPrimary(dzRelated, lbSimilarTask.Result).Take(12).ToList();

            // Lyrics
            bundle.Lyrics = lyricsTask.Result;

            // Music Videos (Option 2A: official 1080p M4V preview courtesy of iTunes + YouTube link)
            var mvList = videoTask.Result
                .Select(v => { var m = MusicApiTrack.FromITunesTrack(v); m.ResultType = "Music Video"; return m; })
                .ToList();
            bundle.MusicVideos = mvList;
            var bestVideo = mvList.FirstOrDefault(v => v.HasMusicVideoPreview);
            if (bestVideo != null)
            {
                item.MusicVideoPreviewUrl ??= bestVideo.MusicVideoPreviewUrl;
                item.MusicVideoUrl ??= bestVideo.MusicVideoUrl ?? bestVideo.ExternalUrls?.AppleMusic;
            }

            // Local Audio Match
            bundle.LocalMatch = localTask.Result;

            // If bio still empty for Album/Playlist/Song, provide concise factual fallback summary
            if (string.IsNullOrWhiteSpace(bundle.BioSummary))
            {
                bundle.BioSummary = BuildFactualOverviewFallback(item, bundle);
            }

            item.ReleaseDate ??= bundle.ReleaseDate;
            item.RecordLabel ??= bundle.RecordLabel;

            return bundle;
        }

        private async Task ResolveTracklistAndDiscographyAsync(
            MusicApiTrack item,
            string region,
            MusicDetailBundle bundle,
            CancellationToken cancellationToken)
        {
            if (string.Equals(item.ResultType, "Playlist", StringComparison.OrdinalIgnoreCase))
            {
                string? plId = item.PlaylistId ?? item.DeezerId ?? (item.Id.StartsWith("dz_playlist_", StringComparison.OrdinalIgnoreCase) ? item.Id : null);
                if (!string.IsNullOrWhiteSpace(plId))
                {
                    var plTracks = await _enrichmentService.GetDeezerPlaylistTracksAsync(plId, 40, cancellationToken).ConfigureAwait(false);
                    await HydrateTracksWithITunesArtworkAndPreviewsAsync(plTracks, region, maxHydrations: 10, cancellationToken).ConfigureAwait(false);
                    bundle.Tracklist = plTracks;
                    return;
                }
            }

            if (string.Equals(item.ResultType, "Album", StringComparison.OrdinalIgnoreCase))
            {
                string? albId = item.AlbumId ?? item.Id;
                if (!string.IsNullOrWhiteSpace(albId) && albId.StartsWith("dz_album_", StringComparison.OrdinalIgnoreCase))
                {
                    var dzAlb = await _enrichmentService.GetDeezerAlbumDetailsAsync(albId, cancellationToken).ConfigureAwait(false);
                    if (dzAlb.Album != null)
                    {
                        bundle.ReleaseDate ??= dzAlb.Album.ReleaseDate;
                        bundle.RecordLabel ??= dzAlb.Album.RecordLabel;
                        MergeExternalUrls(item.ExternalUrls ??= new MusicApiExternalUrls(), dzAlb.Album.ExternalUrls ?? new MusicApiExternalUrls());
                    }
                    await HydrateTracksWithITunesArtworkAndPreviewsAsync(dzAlb.Tracks, region, maxHydrations: 10, cancellationToken).ConfigureAwait(false);
                    bundle.Tracklist = dzAlb.Tracks;
                    return;
                }

                if (!string.IsNullOrWhiteSpace(albId) && long.TryParse(albId, out _))
                {
                    var tracks = await _musicStreamingService.LookupCollectionTracksAsync(albId, region, 40, cancellationToken).ConfigureAwait(false);
                    bundle.Tracklist = tracks.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }).ToList();
                    return;
                }

                // Fallback search by album + artist
                var searched = await _musicStreamingService.SearchMusicRegionalAsync($"{item.Name} {item.DisplayArtist}", "song", region, 20, 0, null, cancellationToken).ConfigureAwait(false);
                bundle.Tracklist = searched.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }).ToList();
                return;
            }

            if (string.Equals(item.ResultType, "Artist", StringComparison.OrdinalIgnoreCase))
            {
                string? itunesArtistId = !string.IsNullOrWhiteSpace(item.ArtistId) && long.TryParse(item.ArtistId, out _)
                    ? item.ArtistId
                    : (long.TryParse(item.Id, out _) ? item.Id : null);

                if (string.IsNullOrWhiteSpace(itunesArtistId) && !string.IsNullOrWhiteSpace(item.Name))
                {
                    var found = await _musicStreamingService.SearchMusicRegionalAsync(item.Name, "musicArtist", region, 1, 0, null, cancellationToken).ConfigureAwait(false);
                    if (found.Count > 0 && found[0].ArtistId > 0)
                    {
                        itunesArtistId = found[0].ArtistId.ToString();
                        item.ArtistId = itunesArtistId;
                        item.ExternalUrls ??= new MusicApiExternalUrls();
                        item.ExternalUrls.AppleMusic ??= found[0].ArtistLinkUrl ?? found[0].TrackViewUrl;
                    }
                }

                if (!string.IsNullOrWhiteSpace(itunesArtistId))
                {
                    var topTask = _musicStreamingService.LookupArtistTopTracksAsync(itunesArtistId, region, 20, cancellationToken);
                    var discoTask = _musicStreamingService.LookupArtistDiscographyAsync(itunesArtistId, region, 16, cancellationToken);
                    await Task.WhenAll(topTask, discoTask).ConfigureAwait(false);

                    bundle.Tracklist = topTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }).ToList();
                    bundle.DiscographyAlbums = discoTask.Result.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Album"; return m; }).ToList();
                    return;
                }

                var fallbackSongs = await _musicStreamingService.SearchMusicRegionalAsync(item.Name, "song", region, 15, 0, null, cancellationToken).ConfigureAwait(false);
                bundle.Tracklist = fallbackSongs.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }).ToList();
                return;
            }

            // Song / Music Video -> pull companion album tracks if AlbumId is numeric iTunes ID
            if (!string.IsNullOrWhiteSpace(item.AlbumId) && long.TryParse(item.AlbumId, out _))
            {
                var albumTracks = await _musicStreamingService.LookupCollectionTracksAsync(item.AlbumId, region, 20, cancellationToken).ConfigureAwait(false);
                bundle.Tracklist = albumTracks.Select(t => { var m = MusicApiTrack.FromITunesTrack(t); m.ResultType = "Song"; return m; }).ToList();
            }
        }

        private async Task<(MusicApiTrack? Artist, List<MusicApiTrack> Related)> ResolveDeezerArtistRelatedAsync(
            MusicApiTrack item,
            string artistName,
            CancellationToken cancellationToken)
        {
            string? dzId = !string.IsNullOrWhiteSpace(item.DeezerId) && string.Equals(item.ResultType, "Artist", StringComparison.OrdinalIgnoreCase)
                ? item.DeezerId
                : (item.ArtistId?.StartsWith("dz_artist_", StringComparison.OrdinalIgnoreCase) == true ? item.ArtistId : null);

            if (string.IsNullOrWhiteSpace(dzId) && !string.IsNullOrWhiteSpace(artistName))
            {
                var found = await _enrichmentService.SearchDeezerArtistsAsync(artistName, 1, 0, cancellationToken).ConfigureAwait(false);
                dzId = found?.FirstOrDefault()?.DeezerId;
            }

            if (string.IsNullOrWhiteSpace(dzId)) return (null, new List<MusicApiTrack>());
            return await _enrichmentService.GetDeezerArtistAndRelatedAsync(dzId, 12, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<MediaItem?> ResolveLocalAudioMatchAsync(MusicApiTrack seed)
        {
            if (seed == null || string.IsNullOrWhiteSpace(seed.Name)) return null;
            try
            {
                var audioTracks = MediaLibraryService.AudioTracks;
                if (audioTracks == null || audioTracks.Count == 0) return null;
                return await LocalMediaMatcher.FindMatchingMediaAsync(seed.Name, audioTracks).ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
        }

        private async Task HydrateTracksWithITunesArtworkAndPreviewsAsync(
            List<MusicApiTrack> tracks,
            string region,
            int maxHydrations,
            CancellationToken cancellationToken)
        {
            var targets = tracks
                .Where(t => !t.HasPreview || string.IsNullOrWhiteSpace(t.ArtworkUrl))
                .Take(maxHydrations)
                .ToList();

            if (targets.Count == 0) return;

            using var gate = new SemaphoreSlim(3, 3);
            var tasks = targets.Select(async track =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    string q = string.IsNullOrWhiteSpace(track.DisplayArtist) ? track.Name : $"{track.Name} {track.DisplayArtist}";
                    var hits = await _musicStreamingService.SearchMusicRegionalAsync(q, "song", region, 1, 0, null, cancellationToken).ConfigureAwait(false);
                    if (hits.Count > 0)
                    {
                        var hit = hits[0];
                        track.PreviewUrl ??= hit.PreviewUrl;
                        track.ArtworkUrl ??= hit.HighResArtworkUrl;
                        track.DurationMs ??= hit.TrackTimeMillis;
                        track.Album = string.IsNullOrWhiteSpace(track.Album) ? hit.CollectionName : track.Album;
                        track.AlbumId ??= hit.CollectionId?.ToString();
                        track.ArtistId ??= hit.ArtistId?.ToString();
                        track.ExternalUrls ??= new MusicApiExternalUrls();
                        track.ExternalUrls.AppleMusic ??= hit.TrackViewUrl;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
                finally
                {
                    gate.Release();
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        // ── ISRC & KEYLESS CROSS-PLATFORM STREAMING LINKS ────────────────────────────────────────

        public async Task<MusicApiTrack?> LookupByIsrcAsync(string isrc, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(isrc)) return null;

            if (_isMusicApiAvailable())
            {
                try
                {
                    string cleanIsrc = isrc.Trim();
                    string json = await _getTransport(
                        $"musicapi/isrc/{Uri.EscapeDataString(cleanIsrc)}",
                        cancellationToken,
                        LookupCacheTtl).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var resp = JsonSerializer.Deserialize<MusicApiPublicSearchResponse>(json, _jsonOptions);
                        var items = resp?.Tracks != null && resp.Tracks.Count > 0 ? resp.Tracks : resp?.Results;
                        var aggregated = MusicApiTrack.FromMusicApiPublicItems(items);
                        if (aggregated.Count > 0) return aggregated[0];
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"MusicApi ISRC Lookup Error: {ex.Message}");
                }
            }

            if (_skipFallbackEnrichment)
            {
                return null;
            }

            var (dzTrack, _) = await _enrichmentService.LookupDeezerTrackByIsrcAsync(isrc, cancellationToken).ConfigureAwait(false);
            var mbCredits = await _enrichmentService.GetTrackCreditsAndUrlsAsync(string.Empty, null, isrc, cancellationToken).ConfigureAwait(false);

            if (dzTrack != null)
            {
                dzTrack.ExternalUrls ??= new MusicApiExternalUrls();
                MergeExternalUrls(dzTrack.ExternalUrls, mbCredits.ExternalUrls);
                return dzTrack;
            }

            if (mbCredits.Credits.Count > 0 || !string.IsNullOrWhiteSpace(mbCredits.ExternalUrls.Spotify))
            {
                return new MusicApiTrack
                {
                    Id = mbCredits.MusicBrainzId ?? isrc.Trim(),
                    Isrc = isrc.Trim(),
                    MusicBrainzId = mbCredits.MusicBrainzId,
                    ExternalUrls = mbCredits.ExternalUrls
                };
            }

            return null;
        }

        public Task<List<MusicStreamingLink>> GetStreamingLinksAsync(MusicApiTrack track, CancellationToken cancellationToken = default)
            => GetStreamingLinksAsync(track, RegionHelper.GetDefaultDetectedRegion(), cancellationToken);

        public async Task<List<MusicStreamingLink>> GetStreamingLinksAsync(MusicApiTrack track, string region, CancellationToken cancellationToken = default)
        {
            var links = new List<MusicStreamingLink>();
            if (track == null) return links;

            string normalizedRegion = RegionHelper.NormalizeIsoRegion(region);
            track.ExternalUrls ??= new MusicApiExternalUrls();
            if (!string.Equals(track.ResultType, "Artist", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(track.ExternalUrls.Spotify) &&
                (track.ExternalUrls.Spotify!.Contains("/artist/", StringComparison.OrdinalIgnoreCase) ||
                 track.ExternalUrls.Spotify!.StartsWith("spotify:artist:", StringComparison.OrdinalIgnoreCase)))
            {
                track.ExternalUrls.Spotify = null;
            }
            AddExternalUrlsToLinks(track.ExternalUrls, links);

            // 1. Keyless Deezer direct-link & ISRC recovery if still missing
            if (!_skipFallbackEnrichment &&
                (string.IsNullOrWhiteSpace(track.ExternalUrls.Deezer) || string.IsNullOrWhiteSpace(track.Isrc)) &&
                !string.Equals(track.ResultType, "Playlist", StringComparison.OrdinalIgnoreCase))
            {
                await TryResolveDeezerEntityAndIsrcAsync(track, cancellationToken).ConfigureAwait(false);
                AddExternalUrlsToLinks(track.ExternalUrls, links);
            }

            // 2. Proxy-keyed TIDAL (with ISRC recovery) & YouTube Music typed resolution
            if (_keyedProvidersService != null && !string.IsNullOrWhiteSpace(track.Name))
            {
                bool isAlbumOrArtist = string.Equals(track.ResultType, "Album", StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(track.ResultType, "Artist", StringComparison.OrdinalIgnoreCase);
                bool needTidal = !HasService(links, "Tidal") || string.IsNullOrWhiteSpace(track.Isrc);
                bool needYtMusic = !HasService(links, "YouTube Music") ||
                                   (isAlbumOrArtist &&
                                    !string.IsNullOrWhiteSpace(track.ExternalUrls.YouTubeMusic) &&
                                    track.ExternalUrls.YouTubeMusic!.Contains("/watch", StringComparison.OrdinalIgnoreCase));

                if (needTidal || needYtMusic)
                {
                    bool isMusicVideo = string.Equals(track.ResultType, "Music Video", StringComparison.OrdinalIgnoreCase);

                    Task<TidalResolutionResult> tidalTask = needTidal
                        ? (_keyedProvidersService is MusicKeyedProvidersService concreteTidal
                            ? concreteTidal.ResolveTidalWithIsrcAsync(track.Name, track.ResultType ?? "Song", track.DisplayArtist, track.Isrc, normalizedRegion, cancellationToken)
                            : WrapTidalAsync(_keyedProvidersService, track.Name, track.ResultType ?? "Song", track.DisplayArtist, track.Isrc, normalizedRegion, cancellationToken))
                        : Task.FromResult(new TidalResolutionResult());

                    Task<string?> ytTask = needYtMusic
                        ? (_keyedProvidersService is MusicKeyedProvidersService concreteYt
                            ? concreteYt.ResolveYouTubeMusicForEntityAsync(track.Name, track.DisplayArtist, track.ResultType ?? "Song", isMusicVideo, cancellationToken)
                            : _keyedProvidersService.ResolveYouTubeMusicUrlAsync(track.Name, track.DisplayArtist, isMusicVideo, cancellationToken))
                        : Task.FromResult<string?>(null);

                    await Task.WhenAll(tidalTask, ytTask).ConfigureAwait(false);

                    var tidalRes = tidalTask.Result;
                    if (!string.IsNullOrWhiteSpace(tidalRes.RecoveredIsrc))
                    {
                        track.Isrc ??= tidalRes.RecoveredIsrc;
                    }
                    if (!string.IsNullOrWhiteSpace(tidalRes.Url))
                    {
                        track.ExternalUrls.Tidal ??= tidalRes.Url;
                        AddOrUpdateLink(links, "Tidal", tidalRes.Url!, isCanonical: true);
                    }
                    if (!string.IsNullOrWhiteSpace(ytTask.Result))
                    {
                        if (isAlbumOrArtist)
                        {
                            track.ExternalUrls.YouTubeMusic = ytTask.Result;
                            ForceSetLink(links, "YouTube Music", ytTask.Result!);
                        }
                        else
                        {
                            track.ExternalUrls.YouTubeMusic ??= ytTask.Result;
                            AddOrUpdateLink(links, "YouTube Music", ytTask.Result!, isCanonical: true);
                        }
                    }
                }
            }

            // 3. If ISRC was newly recovered (e.g. from TIDAL when Deezer search geo-blocked), run Deezer ISRC lookup
            if (!_skipFallbackEnrichment &&
                !string.IsNullOrWhiteSpace(track.Isrc) &&
                (!HasService(links, "Deezer") || NeedsMorePlatformLinks(links)))
            {
                var isrcMatch = await LookupByIsrcAsync(track.Isrc, cancellationToken).ConfigureAwait(false);
                if (isrcMatch?.ExternalUrls != null)
                {
                    MergeExternalUrls(track.ExternalUrls, isrcMatch.ExternalUrls);
                    AddExternalUrlsToLinks(isrcMatch.ExternalUrls, links);
                }
            }

            // 4. Resolve canonical Spotify link (verified DB -> LumiereProxy Spotify API w/ ISRC -> MusicBrainz ISRC -> Wikidata)
            if (!HasService(links, "Spotify"))
            {
                try
                {
                    string itemType = track.ResultType?.ToLowerInvariant() switch
                    {
                        "artist" => "artist",
                        "album" => "album",
                        "playlist" => "playlist",
                        _ => "track"
                    };

                    var (spotifyNative, spotifyWebUrl) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                        track.Name,
                        itemType,
                        track.DisplayArtist,
                        track.Album,
                        currentUrl: track.ExternalUrls.Spotify,
                        isrc: track.Isrc,
                        cancellationToken: cancellationToken).ConfigureAwait(false);

                    if (!string.IsNullOrWhiteSpace(spotifyWebUrl))
                    {
                        bool isSearchFallback = spotifyNative?.ToString().Contains(":search:", StringComparison.OrdinalIgnoreCase) == true ||
                                                spotifyWebUrl.Contains("/search/", StringComparison.OrdinalIgnoreCase);
                        if (!isSearchFallback)
                        {
                            track.ExternalUrls.Spotify ??= spotifyWebUrl;
                        }

                        AddOrUpdateLink(links, "Spotify", spotifyWebUrl, !isSearchFallback);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MusicApiService] Failed to resolve Spotify link: {ex.Message}");
                }
            }

            // 3. Preserve injected/custom Odesli mock hook for tests (production MusicStreamingService skips retired public 401 Odesli)
            if (NeedsMorePlatformLinks(links))
            {
                string? seedUrl = SelectCanonicalOdesliSeed(track);
                if (!string.IsNullOrWhiteSpace(seedUrl))
                {
                    var odesliLinks = await _musicStreamingService.GetStreamingLinksAsync(seedUrl, cancellationToken).ConfigureAwait(false);
                    if (odesliLinks != null)
                    {
                        foreach (var p in odesliLinks)
                        {
                            if (string.IsNullOrWhiteSpace(p.Url)) continue;
                            string displayName = NormalizeOdesliPlatformName(p.Name);
                            AddOrUpdateLink(links, displayName, p.Url, isCanonical: true);
                            ApplyPlatformUrl(track.ExternalUrls, displayName, p.Url);
                        }
                    }
                }
            }

            // 4. Deterministic keyless fallbacks for Apple Music, YouTube Music, Deezer & regional Amazon Music
            string queryTerm = string.IsNullOrWhiteSpace(track.DisplayArtist) || string.Equals(track.ResultType, "Artist", StringComparison.OrdinalIgnoreCase)
                ? track.Name
                : $"{track.Name} {track.DisplayArtist}";

            if (!HasService(links, "Apple Music") && !string.IsNullOrWhiteSpace(queryTerm))
            {
                string cc = normalizedRegion.ToLowerInvariant();
                AddOrUpdateLink(links, "Apple Music", $"https://music.apple.com/{cc}/search?term={Uri.EscapeDataString(queryTerm)}", isCanonical: false);
            }
            if (!HasService(links, "YouTube Music") && !string.IsNullOrWhiteSpace(queryTerm))
            {
                AddOrUpdateLink(links, "YouTube Music", $"https://music.youtube.com/search?q={Uri.EscapeDataString(queryTerm)}", isCanonical: false);
            }
            if (!HasService(links, "Deezer") && !string.IsNullOrWhiteSpace(queryTerm))
            {
                AddOrUpdateLink(links, "Deezer", $"https://www.deezer.com/search/{Uri.EscapeDataString(queryTerm)}", isCanonical: false);
            }
            if (!HasService(links, "Amazon Music") && !string.IsNullOrWhiteSpace(queryTerm))
            {
                AddOrUpdateLink(links, $"Amazon Music ({normalizedRegion})", SpotifyDeepLinkHelper.BuildRegionalAmazonMusicSearchUrl(queryTerm, normalizedRegion), isCanonical: false);
            }

            return SortStreamingLinks(links);
        }

        // ── PRIVATE HELPERS ────────────────────────────────────────────────────────────────────

        private static MusicApiPublicSearchRequest BuildPublicSearchRequest(string query, string filterLower)
        {
            string trimmed = query.Trim();
            string type = filterLower switch
            {
                "albums" => "album",
                "artists" => "artist",
                "playlists" => "playlist",
                _ => "track"
            };

            var req = new MusicApiPublicSearchRequest { Type = type };
            if (type == "artist")
            {
                req.Artist = trimmed;
            }
            else if (type == "album")
            {
                req.Album = trimmed;
            }
            else
            {
                int sep = trimmed.IndexOf(" - ", StringComparison.Ordinal);
                if (sep > 0 && sep + 3 < trimmed.Length)
                {
                    req.Track = trimmed.Substring(0, sep).Trim();
                    req.Artist = trimmed.Substring(sep + 3).Trim();
                }
                else
                {
                    req.Track = trimmed;
                }
            }
            return req;
        }

        private static List<MusicApiTrack> MergeTracksPreferPrimary(
            IEnumerable<MusicApiTrack> primary,
            IEnumerable<MusicApiTrack> secondary)
        {
            var merged = new List<MusicApiTrack>();
            var lookup = new Dictionary<string, MusicApiTrack>(StringComparer.OrdinalIgnoreCase);

            void Absorb(IEnumerable<MusicApiTrack> source)
            {
                foreach (var item in source)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Name)) continue;
                    string artistKey = (item.DisplayArtist ?? string.Empty).Split(',', '&')[0].Trim().ToLowerInvariant();
                    string titleKey = item.Name.Trim().ToLowerInvariant();
                    string composite = string.Equals(item.ResultType, "Artist", StringComparison.OrdinalIgnoreCase)
                        ? $"artist:{titleKey}"
                        : $"{titleKey}|{artistKey}";

                    if (!lookup.TryGetValue(composite, out var existing))
                    {
                        lookup[composite] = item;
                        merged.Add(item);
                    }
                    else
                    {
                        existing.PreviewUrl ??= item.PreviewUrl;
                        existing.ArtworkUrl ??= item.ArtworkUrl;
                        existing.Isrc ??= item.Isrc;
                        existing.DurationMs ??= item.DurationMs;
                        existing.ReleaseDate ??= item.ReleaseDate;
                        existing.RecordLabel ??= item.RecordLabel;
                        existing.FanCount ??= item.FanCount;
                        existing.Rank ??= item.Rank;
                        existing.DeezerId ??= item.DeezerId;
                        existing.ArtistId ??= item.ArtistId;
                        existing.AlbumId ??= item.AlbumId;
                        existing.MusicVideoPreviewUrl ??= item.MusicVideoPreviewUrl;
                        existing.MusicVideoUrl ??= item.MusicVideoUrl;
                        existing.ExternalUrls ??= new MusicApiExternalUrls();
                        if (item.ExternalUrls != null)
                        {
                            MergeExternalUrls(existing.ExternalUrls, item.ExternalUrls);
                        }
                    }
                }
            }

            Absorb(primary);
            Absorb(secondary);
            return merged;
        }

        private static List<MusicApiTrack> DeduplicateTracks(IEnumerable<MusicApiTrack> source)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<MusicApiTrack>();
            foreach (var item in source)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Name)) continue;
                string key = !string.IsNullOrWhiteSpace(item.Id)
                    ? $"{item.ResultType}:{item.Id}"
                    : $"{item.ResultType}:{item.Name}|{item.DisplayArtist}";
                if (seen.Add(key)) list.Add(item);
            }
            return list;
        }

        private static List<MusicApiTrack> ApplySorting(List<MusicApiTrack> tracks, string sortBy)
        {
            if (tracks.Count <= 1 || string.IsNullOrWhiteSpace(sortBy)) return tracks;
            string lower = sortBy.Trim().ToLowerInvariant();
            if (lower.Contains("newest"))
            {
                return tracks.OrderByDescending(t => t.ReleaseDate ?? string.Empty, StringComparer.Ordinal).ToList();
            }
            if (lower.Contains("title"))
            {
                return tracks.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (lower.Contains("duration"))
            {
                return tracks.OrderByDescending(t => t.DurationMs ?? 0).ToList();
            }
            return tracks;
        }

        private static MusicApiTrack CloneTrack(MusicApiTrack s) => new()
        {
            Id = s.Id,
            Name = s.Name,
            Artist = s.Artist,
            Album = s.Album,
            ArtworkUrl = s.ArtworkUrl,
            DurationMs = s.DurationMs,
            PreviewUrl = s.PreviewUrl,
            Isrc = s.Isrc,
            ArtistId = s.ArtistId,
            AlbumId = s.AlbumId,
            PrimaryGenre = s.PrimaryGenre,
            Genres = s.Genres != null ? new List<string>(s.Genres) : new List<string>(),
            ReleaseDate = s.ReleaseDate,
            RecordLabel = s.RecordLabel,
            TrackCount = s.TrackCount,
            FanCount = s.FanCount,
            Rank = s.Rank,
            ExplicitLyrics = s.ExplicitLyrics,
            DeezerId = s.DeezerId,
            PlaylistId = s.PlaylistId,
            MusicBrainzId = s.MusicBrainzId,
            MusicVideoUrl = s.MusicVideoUrl,
            MusicVideoPreviewUrl = s.MusicVideoPreviewUrl,
            Description = s.Description,
            ResultType = s.ResultType,
            ExternalUrls = s.ExternalUrls != null
                ? new MusicApiExternalUrls
                {
                    Spotify = s.ExternalUrls.Spotify,
                    AppleMusic = s.ExternalUrls.AppleMusic,
                    YouTubeMusic = s.ExternalUrls.YouTubeMusic,
                    AmazonMusic = s.ExternalUrls.AmazonMusic,
                    Tidal = s.ExternalUrls.Tidal,
                    Deezer = s.ExternalUrls.Deezer,
                    SoundCloud = s.ExternalUrls.SoundCloud,
                    YouTube = s.ExternalUrls.YouTube,
                    Wikipedia = s.ExternalUrls.Wikipedia,
                    MusicBrainz = s.ExternalUrls.MusicBrainz,
                    Genius = s.ExternalUrls.Genius,
                    OfficialWebsite = s.ExternalUrls.OfficialWebsite
                }
                : new MusicApiExternalUrls()
        };

        private static string BuildFactualOverviewFallback(MusicApiTrack item, MusicDetailBundle bundle)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.Description)) parts.Add(item.Description!);
            if (!string.IsNullOrWhiteSpace(item.Album) && !string.Equals(item.Album, item.Name, StringComparison.OrdinalIgnoreCase))
                parts.Add($"Featured on album \"{item.Album}\".");
            if (!string.IsNullOrWhiteSpace(bundle.CountryArea))
                parts.Add($"Origin: {bundle.CountryArea}.");
            if (!string.IsNullOrWhiteSpace(bundle.RecordLabel))
                parts.Add($"Label: {bundle.RecordLabel}.");
            if (item.TrackCount.HasValue && item.TrackCount.Value > 0)
                parts.Add($"Contains {item.TrackCount.Value} tracks.");
            return parts.Count > 0
                ? string.Join(" ", parts)
                : $"Stream {item.Name} across supported platforms or preview audio and video samples courtesy of iTunes.";
        }

        private static async Task<TidalResolutionResult> WrapTidalAsync(
            IMusicKeyedProvidersService service,
            string title,
            string resultType,
            string? artist,
            string? isrc,
            string region,
            CancellationToken cancellationToken)
        {
            string? url = await service.ResolveTidalUrlAsync(title, resultType, artist, isrc, region, cancellationToken).ConfigureAwait(false);
            return new TidalResolutionResult { Url = url, RecoveredIsrc = isrc };
        }

        private static void ForceSetLink(List<MusicStreamingLink> links, string serviceName, string url)
        {
            var existing = links.FirstOrDefault(l => string.Equals(l.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Url = url;
                existing.IsCanonical = !url.Contains("/search", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                links.Add(new MusicStreamingLink
                {
                    ServiceName = serviceName,
                    Url = url,
                    IconUrl = GetIconUrl(serviceName),
                    IsCanonical = !url.Contains("/search", StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        private static bool NeedsMorePlatformLinks(List<MusicStreamingLink> links)
        {
            if (links.Count <= 2) return true;
            return !HasService(links, "Apple Music") ||
                   !HasService(links, "YouTube Music") ||
                   !HasService(links, "Deezer") ||
                   !HasService(links, "Tidal");
        }

        private static bool HasService(List<MusicStreamingLink> links, string serviceName)
        {
            string normalized = serviceName.StartsWith("Amazon Music", StringComparison.OrdinalIgnoreCase)
                ? "Amazon Music"
                : serviceName;
            return links.Any(l =>
                string.Equals(l.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase) ||
                (normalized == "Amazon Music" && l.ServiceName.StartsWith("Amazon Music", StringComparison.OrdinalIgnoreCase)));
        }

        private static string? SelectCanonicalOdesliSeed(MusicApiTrack track)
        {
            static bool IsCanonical(string? url) =>
                !string.IsNullOrWhiteSpace(url) &&
                !url.Contains("/search", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(url, UriKind.Absolute, out _);

            if (IsCanonical(track.ExternalUrls?.Spotify)) return track.ExternalUrls!.Spotify;
            if (IsCanonical(track.ExternalUrls?.AppleMusic)) return track.ExternalUrls!.AppleMusic;
            if (IsCanonical(track.ExternalUrls?.Deezer)) return track.ExternalUrls!.Deezer;
            if (IsCanonical(track.ExternalUrls?.Tidal)) return track.ExternalUrls!.Tidal;
            if (IsCanonical(track.ExternalUrls?.YouTubeMusic)) return track.ExternalUrls!.YouTubeMusic;
            return IsCanonical(track.TrackViewUrl) ? track.TrackViewUrl : null;
        }

        private static void AddExternalUrlsToLinks(MusicApiExternalUrls urls, List<MusicStreamingLink> links)
        {
            AddIfPresent(links, "Apple Music", urls.AppleMusic);
            AddIfPresent(links, "Spotify", urls.Spotify);
            AddIfPresent(links, "YouTube Music", urls.YouTubeMusic);
            AddIfPresent(links, "Amazon Music", urls.AmazonMusic);
            AddIfPresent(links, "Tidal", urls.Tidal);
            AddIfPresent(links, "Deezer", urls.Deezer);
            AddIfPresent(links, "SoundCloud", urls.SoundCloud);
        }

        private static List<MusicStreamingLink> SortStreamingLinks(List<MusicStreamingLink> links)
        {
            if (links.Count <= 1) return links;
            return links.OrderBy(l => GetStreamingPlatformSortRank(l.ServiceName)).ToList();
        }

        private static int GetStreamingPlatformSortRank(string serviceName)
        {
            if (string.IsNullOrWhiteSpace(serviceName)) return 100;
            if (string.Equals(serviceName, "Apple Music", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(serviceName, "Spotify", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(serviceName, "YouTube Music", StringComparison.OrdinalIgnoreCase)) return 2;
            if (serviceName.StartsWith("Amazon Music", StringComparison.OrdinalIgnoreCase)) return 3;
            if (string.Equals(serviceName, "Tidal", StringComparison.OrdinalIgnoreCase)) return 4;
            if (string.Equals(serviceName, "Deezer", StringComparison.OrdinalIgnoreCase)) return 5;
            return 6;
        }

        private static void AddIfPresent(List<MusicStreamingLink> links, string serviceName, string? url)
        {
            if (string.IsNullOrWhiteSpace(url) || HasService(links, serviceName)) return;
            bool isCanonical = !url.Contains("/search", StringComparison.OrdinalIgnoreCase);
            links.Add(new MusicStreamingLink
            {
                ServiceName = serviceName,
                Url = url,
                IconUrl = GetIconUrl(serviceName),
                IsCanonical = isCanonical
            });
        }

        private static void AddOrUpdateLink(List<MusicStreamingLink> links, string serviceName, string url, bool isCanonical = true)
        {
            var existing = links.FirstOrDefault(l => string.Equals(l.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                links.Add(new MusicStreamingLink
                {
                    ServiceName = serviceName,
                    Url = url,
                    IconUrl = GetIconUrl(serviceName),
                    IsCanonical = isCanonical && !url.Contains("/search", StringComparison.OrdinalIgnoreCase)
                });
            }
            else if (existing.Url.Contains("/search/", StringComparison.OrdinalIgnoreCase) &&
                     !url.Contains("/search/", StringComparison.OrdinalIgnoreCase))
            {
                existing.Url = url;
                existing.IsCanonical = true;
            }
        }

        private async Task TryResolveDeezerEntityAndIsrcAsync(MusicApiTrack item, CancellationToken cancellationToken)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Name)) return;

            try
            {
                string type = item.ResultType?.Trim() ?? "Song";
                string primaryArtist = item.DisplayArtist.Split(',', '&')[0].Trim();
                string searchQ = string.Equals(type, "Artist", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(primaryArtist)
                    ? item.Name
                    : $"{item.Name} {primaryArtist}";

                List<MusicApiTrack> candidates = type.ToLowerInvariant() switch
                {
                    "artist" => await _enrichmentService.SearchDeezerArtistsAsync(searchQ, 3, 0, cancellationToken).ConfigureAwait(false),
                    "album" => await _enrichmentService.SearchDeezerAlbumsAsync(searchQ, 3, 0, cancellationToken).ConfigureAwait(false),
                    _ => await _enrichmentService.SearchDeezerTracksAsync(searchQ, 3, 0, cancellationToken).ConfigureAwait(false)
                };

                var match = candidates?.FirstOrDefault(c =>
                    !string.IsNullOrWhiteSpace(c.Name) &&
                    TitleArtistLooksConsistent(item.Name, primaryArtist, c.Name, c.DisplayArtist, type));
                if (match == null) return;

                item.ExternalUrls ??= new MusicApiExternalUrls();
                item.ExternalUrls.Deezer ??= match.ExternalUrls?.Deezer;
                item.DeezerId ??= match.DeezerId;
                item.Isrc ??= match.Isrc;

                if (string.IsNullOrWhiteSpace(item.Isrc) &&
                    !string.IsNullOrWhiteSpace(match.DeezerId) &&
                    !string.Equals(type, "Artist", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(type, "Album", StringComparison.OrdinalIgnoreCase))
                {
                    var (fullTrack, _) = await _enrichmentService.GetDeezerTrackByIdAsync(match.DeezerId!, cancellationToken).ConfigureAwait(false);
                    if (fullTrack != null)
                    {
                        item.Isrc ??= fullTrack.Isrc;
                        item.ExternalUrls.Deezer ??= fullTrack.ExternalUrls?.Deezer;
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        private static bool TitleArtistLooksConsistent(string targetTitle, string targetArtist, string candidateTitle, string candidateArtist, string type)
        {
            bool titleMatch = candidateTitle.Contains(targetTitle, StringComparison.OrdinalIgnoreCase) ||
                              targetTitle.Contains(candidateTitle, StringComparison.OrdinalIgnoreCase) ||
                              WordsOverlap(targetTitle, candidateTitle);
            if (!titleMatch) return false;
            if (string.Equals(type, "Artist", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(targetArtist))
            {
                return true;
            }
            return string.IsNullOrWhiteSpace(candidateArtist) ||
                   candidateArtist.Contains(targetArtist, StringComparison.OrdinalIgnoreCase) ||
                   targetArtist.Contains(candidateArtist, StringComparison.OrdinalIgnoreCase) ||
                   WordsOverlap(targetArtist, candidateArtist);
        }

        private static bool WordsOverlap(string a, string b)
        {
            var wordsA = System.Text.RegularExpressions.Regex.Split(a.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 2).ToHashSet();
            var wordsB = System.Text.RegularExpressions.Regex.Split(b.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 2).ToHashSet();
            return wordsA.Count > 0 && wordsA.Overlaps(wordsB);
        }

        private static bool MergeCreditsDedup(List<MusicCreditPerson> target, IEnumerable<MusicCreditPerson>? incoming)
        {
            if (incoming == null) return false;
            bool addedAny = false;
            foreach (var person in incoming)
            {
                if (string.IsNullOrWhiteSpace(person.Name)) continue;
                var existing = target.FirstOrDefault(x =>
                    string.Equals(x.Name, person.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.Category, person.Category, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    target.Add(person);
                    addedAny = true;
                }
                else
                {
                    existing.MusicBrainzId ??= person.MusicBrainzId;
                    existing.ImageUrl ??= person.ImageUrl;
                }
            }
            return addedAny;
        }

        private static void MergeArtistReferenceUrlsOnly(MusicApiExternalUrls target, MusicApiExternalUrls? source)
        {
            if (target == null || source == null) return;
            target.Wikipedia ??= source.Wikipedia;
            target.OfficialWebsite ??= source.OfficialWebsite;
        }

        private static void MergeExternalUrls(MusicApiExternalUrls target, MusicApiExternalUrls? source)
        {
            if (target == null || source == null) return;
            target.Spotify ??= source.Spotify;
            target.AppleMusic ??= source.AppleMusic;
            target.YouTubeMusic ??= source.YouTubeMusic;
            target.Deezer ??= source.Deezer;
            target.AmazonMusic ??= source.AmazonMusic;
            target.Tidal ??= source.Tidal;
            target.SoundCloud ??= source.SoundCloud;
            target.YouTube ??= source.YouTube;
            target.Wikipedia ??= source.Wikipedia;
            target.MusicBrainz ??= source.MusicBrainz;
            target.Genius ??= source.Genius;
            target.OfficialWebsite ??= source.OfficialWebsite;
        }

        private static void ApplyPlatformUrl(MusicApiExternalUrls urls, string serviceName, string url)
        {
            switch (serviceName)
            {
                case "Spotify": urls.Spotify ??= url; break;
                case "Apple Music": urls.AppleMusic ??= url; break;
                case "YouTube Music": urls.YouTubeMusic ??= url; break;
                case "Deezer": urls.Deezer ??= url; break;
                case "Amazon Music": urls.AmazonMusic ??= url; break;
                case "Tidal": urls.Tidal ??= url; break;
                case "SoundCloud": urls.SoundCloud ??= url; break;
            }
        }

        private static string NormalizeOdesliPlatformName(string raw)
        {
            return raw.Trim().ToLowerInvariant() switch
            {
                "spotify" => "Spotify",
                "applemusic" => "Apple Music",
                "youtubemusic" => "YouTube Music",
                "youtube" => "YouTube",
                "amazonmusic" => "Amazon Music",
                "tidal" => "Tidal",
                "deezer" => "Deezer",
                "soundcloud" => "SoundCloud",
                _ => raw
            };
        }

        private static string GetIconUrl(string serviceName)
        {
            string domain = "spotify.com";
            if (serviceName.Contains("apple", StringComparison.OrdinalIgnoreCase)) domain = "music.apple.com";
            else if (serviceName.Contains("youtube", StringComparison.OrdinalIgnoreCase)) domain = "music.youtube.com";
            else if (serviceName.Contains("deezer", StringComparison.OrdinalIgnoreCase)) domain = "deezer.com";
            else if (serviceName.Contains("amazon", StringComparison.OrdinalIgnoreCase)) domain = "music.amazon.com";
            else if (serviceName.Contains("tidal", StringComparison.OrdinalIgnoreCase)) domain = "tidal.com";
            else if (serviceName.Contains("soundcloud", StringComparison.OrdinalIgnoreCase)) domain = "soundcloud.com";
            else if (serviceName.Contains("spotify", StringComparison.OrdinalIgnoreCase)) domain = "spotify.com";

            return $"https://www.google.com/s2/favicons?domain={domain}&sz=128";
        }
    }
}
