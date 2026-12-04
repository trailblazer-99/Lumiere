using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class ApiArchitectureOverhaulTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        public int CallCount => _callCount;
        private int _callCount;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return _responder(request, cancellationToken);
        }
    }

    [TestMethod]
    public async Task HttpHelper_GetCoalescesInFlight_CachesTtlAndNegativeResponses_AndCachesPost()
    {
        bool prevUseProxy = ConfigService.Config.UseProxy;
        string prevBaseUrl = ConfigService.Config.ProxyBaseUrl;
        string prevToken = ConfigService.Config.ProxyAppToken;

        HttpHelper.ClearCache();
        try
        {
            ConfigService.Config.UseProxy = true;
            ConfigService.Config.ProxyBaseUrl = "https://mock-proxy.local/api";
            ConfigService.Config.ProxyAppToken = "test-token";

            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new StubHttpMessageHandler(async (req, ct) =>
            {
                if (req.RequestUri!.AbsolutePath.Contains("/coalesce"))
                {
                    await gate.Task.WaitAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"ok\":1}", Encoding.UTF8, "application/json")
                    };
                }

                if (req.RequestUri.AbsolutePath.Contains("/missing"))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.Contains("/search"))
                {
                    string body = await req.Content!.ReadAsStringAsync(ct);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{{\"echo\":{body}}}", Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            });

            using var mockClient = new HttpClient(handler);
            HttpHelper.SetHttpClientForTesting(mockClient);

            // 1. 4 concurrent GETs to identical endpoint coalesce into 1 HTTP call
            var concurrentTasks = Enumerable.Range(0, 4)
                .Select(_ => HttpHelper.GetStringAsync("tmdb/coalesce", "", CancellationToken.None, TimeSpan.FromMinutes(5)))
                .ToArray();
            gate.SetResult(true);
            var results = await Task.WhenAll(concurrentTasks);

            Assert.IsTrue(results.All(r => r == "{\"ok\":1}"));
            Assert.AreEqual(1, handler.CallCount, "Concurrent GETs to same route must coalesce to 1 network request.");

            // 2. Subsequent GET hits positive TTL cache (0 additional HTTP calls)
            string cachedHit = await HttpHelper.GetStringAsync("tmdb/coalesce", "", CancellationToken.None, TimeSpan.FromMinutes(5));
            Assert.AreEqual("{\"ok\":1}", cachedHit);
            Assert.AreEqual(1, handler.CallCount);

            // 3. 404 negative cache suppresses retries for negativeCacheTtl
            int callsBeforeNeg = handler.CallCount;
            string miss1 = await HttpHelper.GetStringAsync("tmdb/missing", "", CancellationToken.None, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(2));
            string miss2 = await HttpHelper.GetStringAsync("tmdb/missing", "", CancellationToken.None, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(2));
            Assert.AreEqual(string.Empty, miss1);
            Assert.AreEqual(string.Empty, miss2);
            Assert.AreEqual(callsBeforeNeg + 1, handler.CallCount, "404 response must be negatively cached.");

            // 4. POST caches by body SHA-256
            int callsBeforePost = handler.CallCount;
            string p1 = await HttpHelper.PostStringAsync("musicapi/search", "{\"track\":\"Time\"}", "", CancellationToken.None, TimeSpan.FromMinutes(5));
            string p2 = await HttpHelper.PostStringAsync("musicapi/search", "{\"track\":\"Time\"}", "", CancellationToken.None, TimeSpan.FromMinutes(5));
            string p3 = await HttpHelper.PostStringAsync("musicapi/search", "{\"track\":\"Other\"}", "", CancellationToken.None, TimeSpan.FromMinutes(5));
            Assert.AreEqual(p1, p2);
            Assert.AreNotEqual(p1, p3);
            Assert.AreEqual(callsBeforePost + 2, handler.CallCount, "Distinct POST JSON bodies must cache independently.");

            // 5. Retry-After header delta parsing
            using var resp429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp429.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
            Assert.AreEqual(4000, HttpHelper.ParseRetryAfterMs(resp429, 1000));
        }
        finally
        {
            HttpHelper.SetHttpClientForTesting(null);
            HttpHelper.ClearCache();
            ConfigService.Config.UseProxy = prevUseProxy;
            ConfigService.Config.ProxyBaseUrl = prevBaseUrl;
            ConfigService.Config.ProxyAppToken = prevToken;
        }
    }

    [TestMethod]
    public void RegionHelper_SupportsInternationalIsoRegions_WhileKeepingUiPrefNormalizerIntact()
    {
        Assert.AreEqual("DE", RegionHelper.NormalizeIsoRegion("de"));
        Assert.AreEqual("JP", RegionHelper.NormalizeIsoRegion(" jp "));
        Assert.AreEqual("FR", RegionHelper.NormalizeIsoRegion("FR"));
        Assert.IsTrue(RegionHelper.IsValidIsoRegion("BR"));
        Assert.IsFalse(RegionHelper.IsValidIsoRegion("123"));

        var regions = RegionHelper.GetAllRegions();
        Assert.IsTrue(regions.Count >= 20);
        Assert.IsTrue(regions.Any(r => r.Code == "DE"));
        Assert.IsTrue(regions.Any(r => r.Code == "JP"));

        // UI preference bucket helper stays backward-compatible
        Assert.AreEqual("US", StreamingRegionPreferences.NormalizeRegion("DE"));
        Assert.AreEqual("IN", StreamingRegionPreferences.NormalizeRegion("in"));
        Assert.AreEqual("878", StreamingRegionPreferences.GetTmdbGenreId("Science Fiction", isTvShow: false)?.ToString());
        Assert.AreEqual("10765", StreamingRegionPreferences.GetTmdbGenreId("Science Fiction", isTvShow: true)?.ToString());
    }

    [TestMethod]
    public void StreamingProviderHelper_DistinguishesAddonFromBuyRent_AvoidsFakeBadges_AndFormatsCurrencies()
    {
        var details = new WatchmodeDetails { Title = "Dune: Part Two", Year = 2024 };
        var sources = new List<WatchmodeSource>
        {
            new() { SourceId = 1, Name = "Apple TV+ Channel", Type = "sub_addon", Region = "US" },
            new() { SourceId = 2, Name = "Prime Video", Type = "rent", Region = "US", Price = 3.99 },
            new() { SourceId = 3, Name = "Apple TV Store", Type = "buy", Region = "US", Price = 14.99 }
        };

        var grouped = StreamingProviderHelper.GroupAndFilterSources(sources, "US", details);
        Assert.AreEqual(1, grouped.SubscriptionSources.Count, "sub_addon should appear in SubscriptionSources.");
        Assert.AreEqual(2, grouped.PurchaseSources.Count, "rent and buy on the same provider/region must remain separate in PurchaseSources.");

        // Sources without Format metadata must NOT fabricate Dolby Vision / Atmos / 4K badges
        var badges = StreamingProviderHelper.ComputeQualityBadges(
            new List<WatchmodeSource> { new() { Name = "Netflix", Type = "sub" } },
            new WatchmodeDetails { Year = 2025 });
        Assert.AreEqual(0, badges.Count);

        Assert.AreEqual("\u20B9", StreamingProviderHelper.GetCurrencySymbol("IN"));
        Assert.AreEqual("\u20AC", StreamingProviderHelper.GetCurrencySymbol("DE"));
        string jpSymbol = StreamingProviderHelper.GetCurrencySymbol("JP");
        Assert.IsTrue(jpSymbol is "\u00A5" or "\uFFE5");
    }

    [TestMethod]
    public void WatchmodeModels_TmdbMappings_AvoidsInvalidPosterFallback_AndMapsPersonBioAndEpisodes()
    {
        var titleWithNoPoster = new WatchmodeTitle { Id = 0, TmdbId = 550, Title = "Fight Club" };
        Assert.IsNull(titleWithNoPoster.PosterUrl, "Must not synthesize invalid image.tmdb.org/{TmdbId}.jpg URL.");

        var movieDetails = new TmdbMovieDetails
        {
            Id = 27205,
            ImdbId = "tt1375666",
            Title = "Inception",
            VoteAverage = 8.4,
            Runtime = 148,
            ReleaseDate = "2010-07-16",
            Videos = new TmdbVideosResponse
            {
                Results = new List<TmdbVideoItem>
                {
                    new() { Site = "YouTube", Type = "Teaser", Official = false, Key = "teaser1" },
                    new() { Site = "YouTube", Type = "Trailer", Official = true, Key = "YoHD9XEInc0" }
                }
            },
            ReleaseDates = new TmdbReleaseDatesContainer
            {
                Results = new List<TmdbCountryReleaseDates>
                {
                    new()
                    {
                        Iso3166_1 = "US",
                        ReleaseDates = new List<TmdbReleaseDateItem>
                        {
                            new() { Certification = "PG-13", ReleaseDate = "2010-07-16T00:00:00.000Z", Type = 3 }
                        }
                    }
                }
            }
        };

        var mappedMovie = movieDetails.MapToWatchmodeDetails();
        Assert.AreEqual(0, mappedMovie.Id);
        Assert.AreEqual(27205, mappedMovie.TmdbId);
        Assert.AreEqual("PG-13", mappedMovie.UsRating);
        Assert.AreEqual("https://www.youtube.com/watch?v=YoHD9XEInc0", mappedMovie.Trailer);

        var personDetails = new TmdbPersonDetails
        {
            Id = 287,
            Name = "Brad Pitt",
            Biography = "American actor and film producer.",
            Birthday = "1963-12-18",
            PlaceOfBirth = "Shawnee, Oklahoma, USA",
            KnownForDepartment = "Acting",
            ProfilePath = "/brad.jpg",
            CombinedCredits = new TmdbCombinedCreditsResponse
            {
                Cast = new List<TmdbCreditItem>
                {
                    new() { Id = 550, Title = "Fight Club", MediaType = "movie", VoteCount = 29000, VoteAverage = 8.4, Popularity = 80 }
                }
            }
        };

        var mappedPerson = personDetails.MapToWatchmodePersonDetails();
        Assert.AreEqual("Brad Pitt", mappedPerson.FullName);
        Assert.AreEqual("American actor and film producer.", mappedPerson.Biography);
        Assert.AreEqual("1963-12-18", mappedPerson.Birthday);
        Assert.AreEqual("Shawnee, Oklahoma, USA", mappedPerson.PlaceOfBirth);
        Assert.AreEqual("https://image.tmdb.org/t/p/w185/brad.jpg", mappedPerson.HeadshotUrl);
        Assert.AreEqual(1, mappedPerson.KnownFor.Count);
    }

    [TestMethod]
    public async Task WatchmodeService_RoutesTmdbPersonDirectly_AndUsesContentRatingsForTvReleases()
    {
        WatchmodeService.ClearMetadataCaches();
        var tmdbMock = new Mock<ITmdbService>();

        tmdbMock.Setup(t => t.GetPersonFullDetailsAsync(101, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbPersonDetails
            {
                Id = 101,
                Name = "Bryan Cranston",
                Biography = "Acclaimed actor.",
                Birthday = "1956-03-07",
                PlaceOfBirth = "Hollywood, CA",
                CombinedCredits = new TmdbCombinedCreditsResponse
                {
                    Cast = new List<TmdbCreditItem>
                    {
                        new() { Id = 1396, Name = "Breaking Bad", MediaType = "tv", VoteCount = 14000, VoteAverage = 8.9, Order = 0, EpisodeCount = 62 }
                    }
                }
            });

        tmdbMock.Setup(t => t.GetTvFullDetailsAsync(1396, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbTvDetails
            {
                Id = 1396,
                Name = "Breaking Bad",
                FirstAirDate = "2008-01-20",
                ContentRatings = new TmdbContentRatingsContainer
                {
                    Results = new List<TmdbContentRatingItem>
                    {
                        new() { Iso3166_1 = "US", Rating = "TV-MA" },
                        new() { Iso3166_1 = "IN", Rating = "A" }
                    }
                }
            });

        var svc = new WatchmodeService(tmdbMock.Object);

        var person = await svc.GetPersonDetailsAsync(101, "Bryan Cranston", isTmdbPersonId: true);
        Assert.IsNotNull(person);
        Assert.AreEqual("Acclaimed actor.", person.Biography);
        Assert.AreEqual(1, person.KnownFor.Count);
        Assert.AreEqual("Breaking Bad", person.KnownFor[0].Title);
        tmdbMock.Verify(t => t.GetPersonFullDetailsAsync(101, It.IsAny<CancellationToken>()), Times.Once);

        var releases = await svc.GetReleasesAsync(0, 1396, "tv");
        Assert.AreEqual(2, releases.Count);
        Assert.IsTrue(releases.Any(r => r.Region == "US" && r.Platform == "TV Rated TV-MA"));
        tmdbMock.Verify(t => t.GetTvFullDetailsAsync(1396, It.IsAny<CancellationToken>()), Times.Once);
        tmdbMock.Verify(t => t.GetMovieFullDetailsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task WatchmodeSyncService_MatchesTmdbAndNumericIds_AndThrottles24HourCooldown()
    {
        string tempMeta = Path.Combine(Path.GetTempPath(), $"lumiere_sync_test_{Guid.NewGuid():N}.json");
        try
        {
            DateTime fakeNow = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
            var saved = new List<SavedStreamingItem>
            {
                new() { Id = "tmdb_movie-27205", Title = "Inception", Type = StreamingItemType.Movie, Subtitle = "2010" },
                new() { Id = "101", Title = "Old Title", Type = StreamingItemType.Movie, Subtitle = "2020" }
            };

            var libMock = new Mock<IStreamingLibraryService>();
            libMock.SetupGet(l => l.SavedItems).Returns(saved);

            var wmMock = new Mock<IWatchmodeService>();
            wmMock.Setup(w => w.GetChangesAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new WatchmodeChangesResponse
                {
                    Changes = new List<WatchmodeChangeItem>
                    {
                        new() { Id = 999, TmdbId = 27205, Type = "movie", Title = "Inception" },
                        new() { Id = 101, TmdbId = 555, Type = "movie", Title = "New Title" }
                    }
                });
            wmMock.Setup(w => w.GetDetailsAsync(999))
                .ReturnsAsync(new WatchmodeDetails { Id = 999, TmdbId = 27205, Title = "Inception", Year = 2010 });
            wmMock.Setup(w => w.GetDetailsAsync(101))
                .ReturnsAsync(new WatchmodeDetails { Id = 101, TmdbId = 555, Title = "New Title", Year = 2021 });

            var sync = new WatchmodeSyncService(wmMock.Object, libMock.Object, tempMeta, () => fakeNow);

            await sync.SyncLibraryAsync();
            Assert.AreEqual("New Title", saved[1].Title);
            wmMock.Verify(w => w.GetChangesAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            wmMock.Verify(w => w.GetDetailsAsync(999), Times.Once);

            // Second call 3 hours later must skip /changes/
            fakeNow = fakeNow.AddHours(3);
            await sync.SyncLibraryAsync();
            wmMock.Verify(w => w.GetChangesAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Once);
        }
        finally
        {
            if (File.Exists(tempMeta)) File.Delete(tempMeta);
        }
    }

    [TestMethod]
    public async Task MusicApiService_ParsesPostPublicSearch_MergesCrossPlatformByIsrc_AndEnrichesViaOdesli()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.GetStreamingLinksAsync("https://open.spotify.com/track/00uqj8HXl0hWr3tnxC0NZ5", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<OdesliProvider>
            {
                new() { Name = "appleMusic", Url = "https://music.apple.com/us/album/blinding-lights/1499378108?i=1499378117" },
                new() { Name = "youtubeMusic", Url = "https://music.youtube.com/watch?v=fHI8X4OXluQ" }
            });

        string capturedPath = "";
        string capturedBody = "";
        string publicSearchPayload = JsonSerializer.Serialize(new MusicApiPublicSearchResponse
        {
            Status = "success",
            Tracks = new List<MusicApiPublicTrackItem>
            {
                new()
                {
                    Source = "spotify",
                    Status = "success",
                    Data = new MusicApiPublicTrackData
                    {
                        ExternalId = "00uqj8HXl0hWr3tnxC0NZ5",
                        Name = "Blinding Lights",
                        ArtistNames = new List<string> { "The Weeknd" },
                        AlbumName = "After Hours",
                        Isrc = "USUG11904206",
                        PreviewUrl = "https://cdn.example/preview.mp3",
                        Duration = 200040,
                        Url = "https://open.spotify.com/track/00uqj8HXl0hWr3tnxC0NZ5"
                    }
                },
                new()
                {
                    Source = "deezer",
                    Status = "success",
                    Data = new MusicApiPublicTrackData
                    {
                        ExternalId = "815950052",
                        Name = "Blinding Lights",
                        ArtistNames = new List<string> { "The Weeknd" },
                        Isrc = "USUG11904206",
                        Url = "https://www.deezer.com/track/815950052"
                    }
                }
            }
        });

        var svc = new MusicApiService(
            streamingMock.Object,
            postTransport: (path, body, _, _) =>
            {
                capturedPath = path;
                capturedBody = body;
                return Task.FromResult(publicSearchPayload);
            },
            getTransport: (_, _, _) => Task.FromResult(string.Empty),
            isMusicApiAvailable: () => true);

        var tracks = await svc.SearchTracksAsync("Blinding Lights - The Weeknd", "Songs", 20);
        Assert.AreEqual("musicapi/search", capturedPath);
        Assert.IsTrue(capturedBody.Contains("\"Blinding Lights\""));
        Assert.AreEqual(1, tracks.Count, "Spotify + Deezer results sharing ISRC must aggregate into one track.");
        Assert.IsTrue(tracks[0].HasPreview);
        Assert.IsTrue(tracks[0].HasSpotify);
        Assert.IsTrue(tracks[0].HasDeezer);
        Assert.AreEqual("3:20", tracks[0].FormattedDuration);

        // Odesli must run and add Apple Music + YouTube Music links
        var links = await svc.GetStreamingLinksAsync(tracks[0]);
        Assert.IsTrue(links.Any(l => l.ServiceName == "Spotify"));
        Assert.IsTrue(links.Any(l => l.ServiceName == "Deezer"));
        Assert.IsTrue(links.Any(l => l.ServiceName == "Apple Music"));
        Assert.IsTrue(links.Any(l => l.ServiceName == "YouTube Music"));
    }

    [TestMethod]
    public async Task SpotifyDeepLinkHelper_DoesNotCacheSearchFallbacks_AndStreamingRouterHandlesYtMusicAndAppleTrack()
    {
        SpotifyDeepLinkHelper.ClearDynamicCache();
        string uniqueObscure = "NonExistentTrackOverhaulCheck987654";
        var (nativeUri, _) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(uniqueObscure, "track", "Nobody");
        Assert.IsNotNull(nativeUri);
        Assert.IsTrue(nativeUri.ToString().Contains(":search:"));
        Assert.IsFalse(SpotifyDeepLinkHelper.IsDynamicCached($"track|{uniqueObscure}|Nobody"));

        // music.youtube.com must stay HTTP/HTTPS rather than vnd.youtube:// video protocol
        var ytMusicUri = StreamingRouter.GetNativeUri("https://music.youtube.com/watch?v=dQw4w9WgXcQ");
        Assert.IsNotNull(ytMusicUri);
        Assert.AreEqual("https", ytMusicUri.Scheme);

        // CleanFallbackUrl preserves track query parameter ?i= on music.apple.com while stripping tracking params
        string cleanedAppleSong = StreamingRouter.CleanFallbackUrl("https://music.apple.com/us/album/after-hours/1499378108?i=1499378117&uo=4");
        Assert.AreEqual("https://music.apple.com/us/album/after-hours/1499378108?i=1499378117", cleanedAppleSong);
    }

    [TestMethod]
    public async Task StreamingMusicViewModel_InitialDefaults_DoNotConcatenatePopRock_AndSavedItemRoundTrips()
    {
        var musicApiMock = new Mock<IMusicApiService>();
        musicApiMock.Setup(m => m.SearchTracksAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        var musicStreamingMock = new Mock<IMusicStreamingService>();
        var vm = new StreamingMusicViewModel(musicApiMock.Object, musicStreamingMock.Object);

        Assert.AreEqual(string.Empty, vm.SearchQuery);
        vm.SelectedGenre = "Rock";
        await vm.PerformSearchCommand.ExecuteAsync(string.Empty);
        musicApiMock.Verify(m => m.SearchTracksAsync("Rock", "Songs", 50, It.IsAny<CancellationToken>()), Times.Once);
        musicApiMock.Verify(m => m.SearchTracksAsync("Pop Rock", It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        var moviesVm = new StreamingMoviesViewModel { IsActiveView = false };
        moviesVm.SelectedRegion = "GB";
        Assert.IsFalse(moviesVm.IsLoading, "Hidden catalog view must not begin background loading on region change while inactive.");

        var track = new MusicApiTrack
        {
            Id = "track-42",
            Name = "Midnight City",
            Artist = "M83",
            Album = "Hurry Up, We're Dreaming",
            ArtworkUrl = "https://img.example/600.jpg",
            PreviewUrl = "https://cdn.example/preview.m4a",
            DurationMs = 243000,
            Isrc = "FR6V81100021",
            ArtistId = "311",
            AlbumId = "422",
            ResultType = "Songs",
            ExternalUrls = new MusicApiExternalUrls
            {
                Spotify = "https://open.spotify.com/track/6GyFP1nfCDB8lbD2bG0Hq9",
                YouTubeMusic = "https://music.youtube.com/watch?v=dX3k_QDnzHE",
                Deezer = "https://www.deezer.com/track/123"
            }
        };

        var saved = SavedStreamingItem.FromMusicApiTrack(track);
        var roundTripped = saved.ToMusicApiTrack();
        Assert.AreEqual(track.PreviewUrl, roundTripped.PreviewUrl);
        Assert.AreEqual(track.Isrc, roundTripped.Isrc);
        Assert.AreEqual(track.DurationMs, roundTripped.DurationMs);
        Assert.AreEqual(track.AlbumId, roundTripped.AlbumId);
        Assert.AreEqual(track.ArtistId, roundTripped.ArtistId);
        Assert.AreEqual(track.ExternalUrls.YouTubeMusic, roundTripped.ExternalUrls?.YouTubeMusic);
        Assert.AreEqual(track.ExternalUrls.Deezer, roundTripped.ExternalUrls?.Deezer);
    }

    [TestMethod]
    public async Task VideoViewModel_BatchesTvSeasonFetches_OneCallPerDistinctSeason()
    {
        var mockSession = new Mock<IPlaybackSession>();
        mockSession.Setup(s => s.Queue).Returns(new List<MediaItem>());
        mockSession.Setup(s => s.CurrentIndex).Returns(-1);
        var mockSettings = new Mock<ISettingsService>();
        mockSettings.Setup(s => s.Current).Returns(new AppSettings());
        var mockHdr = new Mock<IHdrPipelineService>();
        var mockPicker = new Mock<IFilePickerService>();
        var mockTmdb = new Mock<ITmdbService>();

        mockTmdb.Setup(t => t.SearchTvShowsAsync("Breaking Bad", null))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 1396, Name = "Breaking Bad", PosterPath = "/bb.jpg" }
            });
        mockTmdb.Setup(t => t.GetTvShowBackdropAndLogoAsync(1396))
            .ReturnsAsync(("https://image.tmdb.org/t/p/w1280/bg.jpg", "https://image.tmdb.org/t/p/w500/logo.png"));
        mockTmdb.Setup(t => t.GetTvSeasonAsync(1396, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbSeasonDetailsResponse
            {
                Episodes = new List<TmdbEpisodeSummary>
                {
                    new() { EpisodeNumber = 1, Name = "Pilot", StillPath = "/s1e1.jpg" },
                    new() { EpisodeNumber = 2, Name = "Cat's in the Bag...", StillPath = "/s1e2.jpg" },
                    new() { EpisodeNumber = 3, Name = "...And the Bag's in the River", StillPath = "/s1e3.jpg" }
                }
            });
        mockTmdb.Setup(t => t.GetTvSeasonAsync(1396, 2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbSeasonDetailsResponse
            {
                Episodes = new List<TmdbEpisodeSummary>
                {
                    new() { EpisodeNumber = 1, Name = "Seven Thirty-Seven", StillPath = "/s2e1.jpg" }
                }
            });

        using var playbackVm = new PlaybackViewModel(mockSession.Object);
        using var videoVm = new VideoViewModel(playbackVm, mockHdr.Object, mockSettings.Object, mockTmdb.Object, mockPicker.Object);

        var ep1 = new MediaItem { Title = "Breaking Bad S01E01", SeasonNumber = 1, EpisodeNumber = 1, Kind = MediaKind.Video };
        var ep2 = new MediaItem { Title = "Breaking Bad S01E02", SeasonNumber = 1, EpisodeNumber = 2, Kind = MediaKind.Video };
        var ep3 = new MediaItem { Title = "Breaking Bad S01E03", SeasonNumber = 1, EpisodeNumber = 3, Kind = MediaKind.Video };
        var ep4 = new MediaItem { Title = "Breaking Bad S02E01", SeasonNumber = 2, EpisodeNumber = 1, Kind = MediaKind.Video };

        var seriesItem = new MediaItem
        {
            Title = "Breaking Bad",
            Kind = MediaKind.Video,
            IsSeries = true,
            Episodes = new List<MediaItem> { ep1, ep2, ep3, ep4 }
        };

        bool modified = await videoVm.PopulateTmdbDataAsync(seriesItem);

        Assert.IsTrue(modified);
        Assert.AreEqual("Pilot", ep1.EpisodeTitle);
        Assert.AreEqual("Cat's in the Bag...", ep2.EpisodeTitle);
        Assert.AreEqual("...And the Bag's in the River", ep3.EpisodeTitle);
        Assert.AreEqual("Seven Thirty-Seven", ep4.EpisodeTitle);

        mockTmdb.Verify(t => t.GetTvSeasonAsync(1396, 1, It.IsAny<CancellationToken>()), Times.Once);
        mockTmdb.Verify(t => t.GetTvSeasonAsync(1396, 2, It.IsAny<CancellationToken>()), Times.Once);
        mockTmdb.Verify(t => t.GetTvEpisodeAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()), Times.Never);
    }

    [TestMethod]
    public async Task PerformSearchAsync_ExactOrCredibleTitleBeatsPersonHijack_WhileLegitimatePersonSearchStillWorks()
    {
        var wmMock = new Mock<IWatchmodeService>();
        var tmdbMock = new Mock<ITmdbService>();

        // Case 1: "Dark" matches both a minor TMDB person alias & popular TV show -> TV show titles must win.
        tmdbMock.Setup(t => t.SearchTvShowsAsync("Dark", null))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 70523, Name = "Dark", VoteCount = 6500, VoteAverage = 8.4, PosterPath = "/dark.jpg" },
                new() { Id = 196322, Name = "Dark Matter", VoteCount = 1200, VoteAverage = 7.9, PosterPath = "/dm.jpg" }
            });
        tmdbMock.Setup(t => t.SearchPersonAsync("Dark"))
            .ReturnsAsync(new List<TmdbPerson>
            {
                new()
                {
                    Id = 9001,
                    Name = "Darko Novak",
                    Popularity = 2.8,
                    KnownFor = new List<TmdbMedia>
                    {
                        new() { Id = 555001, Name = "The Lucio Mafia Origins", VoteCount = 0, PosterPath = "/lucio.jpg" }
                    }
                },
                new()
                {
                    Id = 9002,
                    Name = "Dark",
                    Popularity = 2.1,
                    KnownFor = new List<TmdbMedia>
                    {
                        new() { Id = 555002, Name = "The Lucio Mafia Origins", VoteCount = 0, PosterPath = "/lucio.jpg" }
                    }
                }
            });

        using var tvVm = new StreamingTvShowsViewModel(wmMock.Object, tmdbMock.Object);
        await tvVm.PerformSearchCommand.ExecuteAsync("Dark");

        Assert.AreEqual(2, tvVm.TvShows.Count);
        Assert.IsTrue(tvVm.TvShows.Any(s => s.Title == "Dark"));
        Assert.IsTrue(tvVm.TvShows.Any(s => s.Title == "Dark Matter"));
        Assert.IsFalse(tvVm.TvShows.Any(s => s.Title == "The Lucio Mafia Origins"));
        tmdbMock.Verify(t => t.GetPersonTvCreditsAsync(It.IsAny<int>()), Times.Never);

        // Case 2: "Christopher Nolan" exact person query returns director filmography over a weak 2-vote doc clip.
        tmdbMock.Setup(t => t.SearchMoviesAsync("Christopher Nolan", null))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 88801, Title = "Christopher Nolan", VoteCount = 2, VoteAverage = 6.0, PosterPath = "/doc.jpg" }
            });
        tmdbMock.Setup(t => t.SearchPersonAsync("Christopher Nolan"))
            .ReturnsAsync(new List<TmdbPerson>
            {
                new()
                {
                    Id = 525,
                    Name = "Christopher Nolan",
                    Popularity = 45.2,
                    KnownFor = new List<TmdbMedia>
                    {
                        new() { Id = 157336, Title = "Interstellar", VoteCount = 34000, VoteAverage = 8.4 }
                    }
                }
            });
        tmdbMock.Setup(t => t.GetPersonMovieCreditsAsync(525))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 872585, Title = "Oppenheimer", VoteCount = 9000, VoteAverage = 8.1, PosterPath = "/opp.jpg" },
                new() { Id = 157336, Title = "Interstellar", VoteCount = 34000, VoteAverage = 8.4, PosterPath = "/int.jpg" }
            });

        using var moviesVm = new StreamingMoviesViewModel(wmMock.Object, tmdbMock.Object);
        await moviesVm.PerformSearchCommand.ExecuteAsync("Christopher Nolan");

        Assert.AreEqual(2, moviesVm.Movies.Count);
        Assert.IsTrue(moviesVm.Movies.Any(m => m.Title == "Oppenheimer"));
        Assert.IsTrue(moviesVm.Movies.Any(m => m.Title == "Interstellar"));
        tmdbMock.Verify(t => t.GetPersonMovieCreditsAsync(525), Times.Once);

        // Helper boundary checks: single-word partial match never hijacks existing title results.
        var rejectedPartial = StreamingCatalogViewModelBase.SelectMatchedPerson(
            new[] { new TmdbPerson { Id = 99, Name = "Darko", Popularity = 8.0, KnownFor = new() { new() { Id = 1, Name = "Show" } } } },
            "Dark",
            hasTitleResults: true);
        Assert.IsNull(rejectedPartial);
    }

    [TestMethod]
    public void AppleTvDeepLinkHelper_StrictMatching_RejectsUnrelatedTitlesAndSubstringHijacks()
    {
        string unrelatedFeaturedHtml = """
            <a href="https://tv.apple.com/in/movie/the-gorge/umc.cmc.5g0rge123">The Gorge</a>
            <a href="https://tv.apple.com/in/show/ted-lasso/umc.cmc.vtoh0mn0xn7t3c643xqonfzy">Ted Lasso</a>
            """;

        string? odysseyPick = AppleTvDeepLinkHelper.SelectBestPathFromSearchHtml(unrelatedFeaturedHtml, "The Odyssey", "movie");
        Assert.IsNull(odysseyPick, "Unrelated featured Apple TV card sharing 'the' must never hijack 'The Odyssey'.");

        string exactHtml = unrelatedFeaturedHtml + "<a href=\"/in/movie/the-odyssey/umc.cmc.ody999\">The Odyssey</a>";
        string? matchedOdyssey = AppleTvDeepLinkHelper.SelectBestPathFromSearchHtml(exactHtml, "The Odyssey", "movie");
        Assert.AreEqual("movie/the-odyssey/umc.cmc.ody999", matchedOdyssey);

        Assert.IsFalse(AppleTvDeepLinkHelper.TitlesMatchStrictly("The Gorge", "The Odyssey"));
        Assert.IsFalse(AppleTvDeepLinkHelper.TitlesMatchStrictly("Odyssey", "The Odyssey"));
        Assert.IsTrue(AppleTvDeepLinkHelper.TitlesMatchStrictly("The Odyssey (2026)", "The Odyssey"));

        Assert.IsNull(AppleTvDeepLinkHelper.GetKnownCanonicalPath("See You Yesterday"), "Arbitrary words starting with 'See' must not match Apple TV+'s 'See'.");
        Assert.AreEqual("show/ted-lasso/umc.cmc.vtoh0mn0xn7t3c643xqonfzy", AppleTvDeepLinkHelper.GetKnownCanonicalPath("Ted Lasso: Season 3"));
    }

    [TestMethod]
    public async Task WatchmodeSourcesAndTmdbProviders_PreserveRegionalDeepLinks_AndSearchUrls()
    {
        bool prevUseProxy = ConfigService.Config.UseProxy;
        string prevBaseUrl = ConfigService.Config.ProxyBaseUrl;
        string prevToken = ConfigService.Config.ProxyAppToken;

        HttpHelper.ClearCache();
        WatchmodeService.ClearMetadataCaches();
        try
        {
            ConfigService.Config.UseProxy = true;
            ConfigService.Config.ProxyBaseUrl = "https://mock-proxy.local/api";
            ConfigService.Config.ProxyAppToken = "test-token";

            bool hitDetailsWithoutRegionsParam = false;
            bool hitRegionalSourcesEndpointUppercase = false;
            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string pathAndQuery = req.RequestUri!.PathAndQuery;
                if (pathAndQuery.Contains("title/701/details/", StringComparison.OrdinalIgnoreCase))
                {
                    hitDetailsWithoutRegionsParam =
                        pathAndQuery.Contains("append_to_response=sources", StringComparison.OrdinalIgnoreCase) &&
                        !pathAndQuery.Contains("regions=", StringComparison.OrdinalIgnoreCase);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """
                            {
                              "id": 701,
                              "title": "Sample Film",
                              "type": "movie",
                              "sources": [
                                { "source_id": 203, "name": "Netflix", "type": "sub", "region": "US", "web_url": "https://www.netflix.com/title/701" }
                              ]
                            }
                            """,
                            Encoding.UTF8,
                            "application/json")
                    });
                }

                if (pathAndQuery.Contains("title/701/sources/", StringComparison.OrdinalIgnoreCase) &&
                    pathAndQuery.Contains("regions=IN", StringComparison.Ordinal))
                {
                    hitRegionalSourcesEndpointUppercase = true;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """
                            [
                              { "source_id": 447, "name": "JioHotstar", "type": "sub", "region": "IN", "web_url": "https://www.hotstar.com/in/movies/sample-film/1260999000" }
                            ]
                            """,
                            Encoding.UTF8,
                            "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var mockClient = new HttpClient(handler);
            HttpHelper.SetHttpClientForTesting(mockClient);

            var wm = new WatchmodeService(new Mock<ITmdbService>().Object);
            var details = await wm.GetDetailsWithSourcesAsync(701, "IN");
            Assert.IsNotNull(details);
            Assert.IsTrue(hitDetailsWithoutRegionsParam, "GetDetailsWithSourcesAsync must omit regions= so Free tier country restrictions never HTTP 400 details.");

            var inSources = await wm.GetSourcesAsync(701, "IN", "Sample Film");
            Assert.IsTrue(hitRegionalSourcesEndpointUppercase, "GetSourcesAsync must query uppercase /sources/?regions=IN when cached bundle omitted IN.");
            Assert.IsTrue(inSources.Any(s => s.Region == "IN" && s.Name == "JioHotstar" && s.WebUrl!.Contains("1260999000")));

            // TMDB fallback provider mapping builds direct provider search URLs for regional providers (instead of themoviedb.org/watch)
            var tmdbRegion = new TmdbProviderRegion
            {
                Link = "https://www.themoviedb.org/movie/10/watch?locale=IN",
                Flatrate = new List<TmdbProvider>
                {
                    new() { ProviderId = 232, ProviderName = "Zee5" },
                    new() { ProviderId = 237, ProviderName = "Sony Liv" }
                }
            };
            var mapped = tmdbRegion.MapToWatchmodeSources("IN", "Sample Film");
            Assert.AreEqual("https://www.zee5.com/search?q=Sample%20Film", mapped[0].WebUrl);
            Assert.AreEqual("https://www.sonyliv.com/search/Sample%20Film", mapped[1].WebUrl);
        }
        finally
        {
            HttpHelper.SetHttpClientForTesting(null);
            HttpHelper.ClearCache();
            WatchmodeService.ClearMetadataCaches();
            ConfigService.Config.UseProxy = prevUseProxy;
            ConfigService.Config.ProxyBaseUrl = prevBaseUrl;
            ConfigService.Config.ProxyAppToken = prevToken;
        }
    }

    [TestMethod]
    public void WatchmodeFreePlaceholderAndAppleTvRouting_FallbackSafelyToHttpsWithoutNoContentErrors()
    {
        var details = new WatchmodeDetails { Title = "The Odyssey", Type = "movie" };

        var zeePlaceholder = new WatchmodeSource
        {
            Name = "ZEE5",
            Type = "sub",
            Region = "IN",
            WebUrl = "Deeplinks available for paid plans only."
        };
        var primePlaceholder = new WatchmodeSource
        {
            Name = "Amazon Video",
            Type = "rent",
            Region = "IN",
            WebUrl = "Deeplinks available for paid plans only."
        };
        var applePlaceholder = new WatchmodeSource
        {
            Name = "Apple TV",
            Type = "buy",
            Region = "IN",
            WebUrl = "Deeplinks available for paid plans only."
        };

        Assert.AreEqual("https://www.zee5.com/search?q=The%20Odyssey", StreamingProviderHelper.ResolveProviderUrl(zeePlaceholder, details));
        Assert.AreEqual("https://www.primevideo.com/search/ref=atv_sr_sug_?phrase=The%20Odyssey", StreamingProviderHelper.ResolveProviderUrl(primePlaceholder, details));
        Assert.AreEqual("https://tv.apple.com/in/search?term=The%20Odyssey", StreamingProviderHelper.ResolveProviderUrl(applePlaceholder, details));

        // Windows Apple TV app only handles canonical tv.apple.com/umc.cmc. deep links natively;
        // search URIs and legacy itunes.apple.com URLs must stay on HTTPS browser fallback.
        Assert.IsTrue(StreamingRouter.ShouldLaunchNativeUri(
            new Uri("videos://tv.apple.com/in/movie/the-odyssey/umc.cmc.abc123"),
            "https://tv.apple.com/in/movie/the-odyssey/umc.cmc.abc123"));
        Assert.IsFalse(StreamingRouter.ShouldLaunchNativeUri(
            new Uri("videos://search/?term=The%20Odyssey"),
            "https://tv.apple.com/in/search?term=The%20Odyssey"));
        Assert.IsFalse(StreamingRouter.ShouldLaunchNativeUri(
            new Uri("videos://itunes.apple.com/in/movie/the-odyssey/id123456"),
            "https://itunes.apple.com/in/movie/the-odyssey/id123456"));
    }

    [TestMethod]
    public async Task WatchmodeService_FreeTierHttp400OnRegion_RetriesUnfilteredSourcesAndCatalog()
    {
        bool prevUseProxy = ConfigService.Config.UseProxy;
        string prevBaseUrl = ConfigService.Config.ProxyBaseUrl;
        string prevToken = ConfigService.Config.ProxyAppToken;

        HttpHelper.ClearCache();
        WatchmodeService.ClearMetadataCaches();
        try
        {
            ConfigService.Config.UseProxy = true;
            ConfigService.Config.ProxyBaseUrl = "https://mock-proxy.local/api";
            ConfigService.Config.ProxyAppToken = "test-token";

            int regional400Hits = 0;
            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string pathAndQuery = req.RequestUri!.PathAndQuery;
                if (pathAndQuery.Contains("list-titles/", StringComparison.OrdinalIgnoreCase))
                {
                    if (pathAndQuery.Contains("regions=IN", StringComparison.Ordinal))
                    {
                        regional400Hits++;
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """
                            {
                              "titles": [
                                { "id": 1389534, "title": "The Odyssey", "year": 2026, "type": "movie", "tmdb_id": 1368337 }
                              ]
                            }
                            """,
                            Encoding.UTF8,
                            "application/json")
                    });
                }

                if (pathAndQuery.Contains("title/888/sources/", StringComparison.OrdinalIgnoreCase) ||
                    pathAndQuery.Contains("title/889/sources/", StringComparison.OrdinalIgnoreCase))
                {
                    if (pathAndQuery.Contains("regions=IN", StringComparison.Ordinal))
                    {
                        regional400Hits++;
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """
                            [
                              { "source_id": 26, "name": "Amazon Video", "type": "rent", "region": "IN", "web_url": "https://www.primevideo.com/detail/0ODYSSEYEXAMPLE" }
                            ]
                            """,
                            Encoding.UTF8,
                            "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var mockClient = new HttpClient(handler);
            HttpHelper.SetHttpClientForTesting(mockClient);

            var wm = new WatchmodeService(new Mock<ITmdbService>().Object);
            var catalog = await wm.ListMoviesAsync(1, 20, "IN");
            Assert.AreEqual(1, catalog.Count);
            Assert.AreEqual(1389534, catalog[0].Id);
            Assert.AreEqual(1, regional400Hits);

            // Second page & sources call for same unsupported region must skip regions=IN (0 extra 400 calls)
            var page2 = await wm.ListMoviesAsync(2, 20, "IN");
            Assert.AreEqual(1, page2.Count);

            var sources = await wm.GetSourcesAsync(888, "IN", "The Odyssey");
            Assert.AreEqual(1, sources.Count);
            Assert.AreEqual("https://www.primevideo.com/detail/0ODYSSEYEXAMPLE", sources[0].WebUrl);
            Assert.AreEqual(1, regional400Hits, "Unsupported Free-tier region must be remembered after first HTTP 400 so tokens are not wasted.");
        }
        finally
        {
            HttpHelper.SetHttpClientForTesting(null);
            HttpHelper.ClearCache();
            WatchmodeService.ClearMetadataCaches();
            ConfigService.Config.UseProxy = prevUseProxy;
            ConfigService.Config.ProxyBaseUrl = prevBaseUrl;
            ConfigService.Config.ProxyAppToken = prevToken;
        }
    }

    [TestMethod]
    public async Task StreamingDetailsViewModel_PrioritizesWatchmodeSourcesBeforeTmdbSearchFallback()
    {
        var wmMock = new Mock<IWatchmodeService>();
        var tmdbMock = new Mock<ITmdbService>();
        var libMock = new Mock<IStreamingLibraryService>();
        libMock.SetupGet(l => l.SavedItems).Returns(new List<SavedStreamingItem>());

        wmMock.Setup(w => w.ResolveWatchmodeIdAsync("tmdb_movie-550", It.IsAny<string?>()))
            .ReturnsAsync(4242);
        wmMock.Setup(w => w.GetDetailsWithSourcesAsync(4242, "IN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WatchmodeDetails
            {
                Id = 4242,
                TmdbId = 550,
                Title = "Fight Club",
                Type = "movie",
                Sources = new List<WatchmodeSource>
                {
                    new() { SourceId = 203, Name = "Netflix", Type = "sub", Region = "US", WebUrl = "https://www.netflix.com/title/26004747" }
                }
            });
        wmMock.Setup(w => w.GetSourcesAsync("4242", "IN", "Fight Club"))
            .ReturnsAsync(new List<WatchmodeSource>
            {
                new() { SourceId = 26, Name = "Prime Video", Type = "rent", Region = "IN", WebUrl = "https://www.primevideo.com/detail/0FIGHTCLUBDIRECT" }
            });

        tmdbMock.Setup(t => t.GetMovieFullDetailsAsync(550, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TmdbMovieDetails
            {
                Id = 550,
                Title = "Fight Club",
                ReleaseDate = "1999-10-15",
                WatchProviders = new TmdbProviderResponse
                {
                    Results = new Dictionary<string, TmdbProviderRegion>
                    {
                        ["IN"] = new()
                        {
                            Rent = new List<TmdbProvider> { new() { ProviderId = 119, ProviderName = "Amazon Video" } }
                        }
                    }
                }
            });

        var vm = new StreamingDetailsViewModel(wmMock.Object, libMock.Object, tmdbMock.Object);
        await vm.LoadDetailsAsync(-1, "IN", "tmdb_movie-550");

        wmMock.Verify(w => w.GetSourcesAsync("4242", "IN", "Fight Club"), Times.Once);
        Assert.AreEqual(1, vm.GroupedSources.PurchaseSources.Count);
        Assert.AreEqual("https://www.primevideo.com/detail/0FIGHTCLUBDIRECT", vm.GroupedSources.PurchaseSources[0].WebUrl);
    }

    [TestMethod]
    public async Task StreamingCatalogViewModel_UsesWatchmodePrimaryForDiscoverAndSearchWithTmdbFallback()
    {
        var wmMock = new Mock<IWatchmodeService>();
        var tmdbMock = new Mock<ITmdbService>();

        wmMock.Setup(w => w.ListMoviesAsync(1, 20, "IN", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(new List<WatchmodeTitle>
            {
                new() { Id = 1389534, Title = "The Odyssey", Year = 2026, Type = "movie", TmdbId = 1368337 },
                new() { Id = 999001, Title = "No TMDB ID Film", Year = 2025, Type = "movie", TmdbId = null }
            });

        wmMock.Setup(w => w.SearchAsync("The Odyssey", "movie"))
            .ReturnsAsync(new List<WatchmodeTitle>
            {
                new() { Id = 1389534, Title = "The Odyssey", Year = 2026, Type = "movie", TmdbId = 1368337 }
            });
        tmdbMock.Setup(t => t.SearchMoviesAsync("The Ody"))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 1368337, Title = "The Odyssey", VoteCount = 120 }
            });
        tmdbMock.Setup(t => t.SearchMoviesAsync("The Odyssey"))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 1368337, Title = "The Odyssey", VoteCount = 120 },
                new() { Id = 999999, Title = "Odyssey Alternate", VoteCount = 40 }
            });
        tmdbMock.Setup(t => t.SearchPersonAsync("The Odyssey"))
            .ReturnsAsync(new List<TmdbPerson>());

        using var vm = new StreamingMoviesViewModel(wmMock.Object, tmdbMock.Object);
        vm.SelectedRegion = "IN";
        await vm.LoadFeedAsync();
        await Task.Delay(50);

        Assert.AreEqual(2, vm.Movies.Count);
        Assert.AreEqual(1389534, vm.Movies[0].Id, "Discover must preserve native Watchmode IDs as primary.");
        wmMock.Verify(w => w.GetDetailsAsync(It.IsAny<int>()), Times.Never, "Catalog browsing must never spend Watchmode /details/ credits in background.");
        wmMock.Verify(w => w.GetDetailsWithSourcesAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        tmdbMock.Verify(
            t => t.DiscoverMoviesPagedAsync(
                It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<double?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // Typing autocomplete must use TMDB (0 Watchmode search credits while typing)
        var suggestions = await vm.WatchmodeSearchSuggestionsAsync("The Ody");
        CollectionAssert.Contains(suggestions, "The Odyssey");
        wmMock.Verify(w => w.SearchAsync("The Ody", It.IsAny<string>()), Times.Never);

        await vm.PerformSearchAsync("The Odyssey");
        Assert.AreEqual(2, vm.Movies.Count);
        Assert.AreEqual(1389534, vm.Movies[0].Id, "Search must put native Watchmode match first and deduplicate TMDB matches sharing TmdbId.");
        Assert.AreEqual(999999, vm.Movies[1].TmdbId);

        // Homonym collision guard: an unrelated Watchmode indie sharing the title must not erase or outrank a distinct credible TMDB blockbuster.
        wmMock.Setup(w => w.SearchAsync("The Odyssey Homonym", "movie"))
            .ReturnsAsync(new List<WatchmodeTitle>
            {
                new() { Id = 88001, Title = "The Odyssey Homonym", Year = 2026, Type = "movie", TmdbId = 111111 }
            });
        tmdbMock.Setup(t => t.SearchMoviesAsync("The Odyssey Homonym"))
            .ReturnsAsync(new List<TmdbMedia>
            {
                new() { Id = 222222, Title = "The Odyssey Homonym", ReleaseDate = "2026-07-17", VoteCount = 500 }
            });
        tmdbMock.Setup(t => t.SearchPersonAsync("The Odyssey Homonym"))
            .ReturnsAsync(new List<TmdbPerson>());

        await vm.PerformSearchAsync("The Odyssey Homonym");
        Assert.AreEqual(2, vm.Movies.Count, "Distinct TmdbId movies sharing a title must both be preserved.");
        Assert.AreEqual(222222, vm.Movies[0].TmdbId, "Credible TMDB blockbuster must rank ahead of mismatched same-title Watchmode entry.");
        Assert.AreEqual(88001, vm.Movies[1].Id);
    }
}
