using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
public class MusicConcoctionIntegrationTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
        public List<string> RequestedUrls { get; } = new();

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri?.ToString() ?? string.Empty);
            return _responder(request, cancellationToken);
        }
    }

    [TestInitialize]
    public void ResetCaches()
    {
        MusicStreamingService.ClearCache();
        MusicEnrichmentService.ClearCache();
    }

    [TestMethod]
    public async Task MusicStreamingService_ParsesGenreRss_MusicVideos_AndShortCircuits401Odesli()
    {
        string genreRssJson = """
        {
          "feed": {
            "entry": [
              {
                "im:name": { "label": "KALYANI (Remix)" },
                "im:artist": { "label": "Shreya Ghoshal", "attributes": { "href": "https://music.apple.com/in/artist/shreya-ghoshal/257282" } },
                "im:collection": { "im:name": { "label": "KALYANI - Single" } },
                "im:image": [
                  { "label": "https://is1-ssl.mzstatic.com/image/thumb/cover/55x55bb.jpg" },
                  { "label": "https://is1-ssl.mzstatic.com/image/thumb/cover/170x170bb.jpg" }
                ],
                "rights": { "label": "Universal Music India" },
                "category": { "attributes": { "label": "Pop" } },
                "im:releaseDate": { "label": "2026-07-01T00:00:00-07:00" },
                "id": { "attributes": { "im:id": "6786654320" } },
                "link": [
                  { "attributes": { "rel": "alternate", "href": "https://music.apple.com/in/album/kalyani/6786654317?i=6786654320" } },
                  { "attributes": { "rel": "enclosure", "href": "https://audio-ssl.itunes.apple.com/preview.m4a" }, "im:duration": { "label": "30000" } }
                ]
              }
            ]
          }
        }
        """;

        string mvSearchJson = """
        {
          "results": [
            {
              "wrapperType": "track",
              "kind": "music-video",
              "trackId": 1495409676,
              "artistId": 479756766,
              "artistName": "The Weeknd",
              "trackName": "Blinding Lights",
              "trackViewUrl": "https://music.apple.com/in/music-video/blinding-lights/1495409676",
              "previewUrl": "https://video-ssl.itunes.apple.com/sample.1920w.h264lc.U.p.m4v",
              "artworkUrl100": "https://is1-ssl.mzstatic.com/image/thumb/video/100x100bb.jpg",
              "trackTimeMillis": 262527,
              "primaryGenreName": "R&B/Soul"
            }
          ]
        }
        """;

        int odesliCallCount = 0;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/in/rss/topsongs/", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(genreRssJson, Encoding.UTF8, "application/json")
                });
            }
            if (url.Contains("entity=musicVideo", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(mvSearchJson, Encoding.UTF8, "application/json")
                });
            }
            if (url.Contains("api.song.link", StringComparison.OrdinalIgnoreCase))
            {
                odesliCallCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("{\"statusCode\":401,\"code\":\"PUBLIC_API_ACCESS_DEPRECATED\"}", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var client = new HttpClient(handler);
        var svc = new MusicStreamingService(client);

        var genreTracks = await svc.GetGenreChartTracksAsync("IN", 14, "topsongs", 50);
        Assert.AreEqual(1, genreTracks.Count);
        Assert.AreEqual("KALYANI (Remix)", genreTracks[0].TrackName);
        Assert.AreEqual("https://audio-ssl.itunes.apple.com/preview.m4a", genreTracks[0].PreviewUrl);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/thumb/cover/600x600bb.jpg", genreTracks[0].ArtworkUrl100);
        Assert.AreEqual(6786654317, genreTracks[0].CollectionId);
        Assert.AreEqual(257282, genreTracks[0].ArtistId);

        var mvTracks = await svc.SearchMusicVideosAsync("Blinding Lights", "IN", 5);
        Assert.AreEqual(1, mvTracks.Count);
        var mappedMv = MusicApiTrack.FromITunesTrack(mvTracks[0]);
        Assert.AreEqual("Music Video", mappedMv.ResultType);
        Assert.IsTrue(mappedMv.HasMusicVideoPreview);
        Assert.IsFalse(mappedMv.HasPreview, "MusicVideo previewUrl should map to MusicVideoPreviewUrl cleanly without masquerading as audio PreviewUrl.");

        // After first 401 from Odesli, subsequent calls short-circuit cleanly
        var firstLinks = await svc.GetStreamingLinksAsync("https://music.apple.com/us/album/1?i=2");
        var secondLinks = await svc.GetStreamingLinksAsync("https://music.apple.com/us/album/3?i=4");
        Assert.AreEqual(0, firstLinks.Count);
        Assert.AreEqual(0, secondLinks.Count);
        Assert.AreEqual(1, odesliCallCount, "401 Odesli deprecated state must short-circuit subsequent requests.");
    }

    [TestMethod]
    public async Task MusicEnrichmentService_HandlesDeezerGeoBlocks_MusicBrainzCredits_Wikidata_AndLrclib()
    {
        string dzEmpty = "{\"data\":[],\"total\":0}";
        string dzPlaylist = """
        {
          "data": [
            {
              "id": 8785334162,
              "title": "TOP INDIA",
              "nb_tracks": 20,
              "link": "https://www.deezer.com/playlist/8785334162",
              "picture_xl": "https://cdn.example/pl.jpg",
              "user": { "name": "Deezer IN" }
            }
          ]
        }
        """;
        string dzIsrc = """
        {
          "id": 1809903557,
          "readable": false,
          "title": "Blinding Lights",
          "isrc": "USUG11904206",
          "link": "https://www.deezer.com/track/1809903557",
          "duration": 201,
          "preview": "",
          "contributors": [{ "id": 1, "name": "The Weeknd", "role": "Main" }]
        }
        """;
        string mbIsrcDetail = """
        {
          "isrc": "USUG11904206",
          "recordings": [
            {
              "id": "rec-1",
              "title": "Blinding Lights",
              "relations": [
                { "target-type": "artist", "type": "producer", "attributes": [], "artist": { "id": "a1", "name": "Max Martin" } },
                {
                  "target-type": "work",
                  "work": {
                    "relations": [
                      { "target-type": "artist", "type": "lyricist", "attributes": [], "artist": { "id": "a2", "name": "Belly" } },
                      { "target-type": "artist", "type": "composer", "attributes": [], "artist": { "id": "a3", "name": "Oscar Holter" } }
                    ]
                  }
                },
                { "target-type": "url", "url": { "resource": "https://open.spotify.com/track/0VjIjW4GlUZAMYd2vXMi3b" } }
              ]
            }
          ]
        }
        """;
        string wikiJson = """
        {
          "title": "The Weeknd",
          "extract": "Canadian singer and songwriter.",
          "wikibase_item": "Q2121062"
        }
        """;
        string wdJson = """
        {
          "entities": {
            "Q2121062": {
              "claims": {
                "P1902": [{ "mainsnak": { "datavalue": { "value": "1Xyo4u8uXC1ZmMpatF05PJ" } } }],
                "P2722": [{ "mainsnak": { "datavalue": { "value": "4050205" } } }],
                "P2397": [{ "mainsnak": { "datavalue": { "value": "UC0WP5P-ufpRfjbNrmOWwLBQ" } } }]
              }
            }
          }
        }
        """;
        string lrcJson = """
        {
          "id": 390,
          "trackName": "Blinding Lights",
          "artistName": "The Weeknd",
          "instrumental": false,
          "plainLyrics": "I said ooh, I'm blinded by the lights",
          "syncedLyrics": "[01:12.00] I said ooh, I'm blinded by the lights"
        }
        """;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string u = req.RequestUri!.ToString();
            string payload = u switch
            {
                _ when u.Contains("api.deezer.com/chart") || u.Contains("api.deezer.com/search/track") => dzEmpty,
                _ when u.Contains("api.deezer.com/search/playlist") => dzPlaylist,
                _ when u.Contains("api.deezer.com/track/isrc:") => dzIsrc,
                _ when u.Contains("wikipedia.org/api/rest_v1/page/summary") => wikiJson,
                _ when u.Contains("wikidata.org/wiki/Special:EntityData") => wdJson,
                _ when u.Contains("lrclib.net/api/get") => lrcJson,
                _ => "{}"
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        });

        using var client = new HttpClient(handler);
        var enrichment = new MusicEnrichmentService(client, (url, _) =>
            Task.FromResult(url.Contains("/ws/2/isrc/") ? mbIsrcDetail : "{}"));

        // Geo-blocked India chart / track search returns clean empty list
        Assert.AreEqual(0, (await enrichment.GetDeezerChartTracksAsync()).Count);
        Assert.AreEqual(0, (await enrichment.SearchDeezerTracksAsync("Blinding Lights")).Count);

        // Playlists & ISRC work globally
        var playlists = await enrichment.SearchDeezerPlaylistsAsync("top india");
        Assert.AreEqual(1, playlists.Count);
        Assert.AreEqual("Playlist", playlists[0].ResultType);
        Assert.AreEqual("TOP INDIA", playlists[0].Name);

        var credits = await enrichment.GetTrackCreditsAndUrlsAsync("Blinding Lights", "The Weeknd", "USUG11904206");
        Assert.IsTrue(credits.Credits.Any(c => c.Name == "Max Martin" && c.Category == "Producer"));
        Assert.IsTrue(credits.Credits.Any(c => c.Name == "Belly" && c.Category == "Lyricist"));
        Assert.IsTrue(credits.Credits.Any(c => c.Name == "Oscar Holter" && c.Category == "Composer"));
        Assert.AreEqual("https://open.spotify.com/track/0VjIjW4GlUZAMYd2vXMi3b", credits.ExternalUrls.Spotify);

        var wiki = await enrichment.GetWikipediaSummaryAsync("The Weeknd");
        Assert.AreEqual("Q2121062", wiki?.WikibaseItem);

        var wdUrls = await enrichment.GetWikidataExternalUrlsAsync("Q2121062");
        Assert.AreEqual("https://open.spotify.com/artist/1Xyo4u8uXC1ZmMpatF05PJ", wdUrls.Spotify);
        Assert.AreEqual("https://www.deezer.com/artist/4050205", wdUrls.Deezer);

        var lyrics = await enrichment.GetLyricsAsync("Blinding Lights", "The Weeknd");
        Assert.IsNotNull(lyrics);
        Assert.IsTrue(lyrics.HasSyncedLyrics);
        Assert.IsTrue(lyrics.HasPlainLyrics);
    }

    [TestMethod]
    public async Task KeylessMusicApiService_ResolvesRegionalAmazonUrls_GenreRss_AndViewModelLifecycle()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.GetGenreChartTracksAsync("IN", 1262, "topsongs", 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>
            {
                new() { TrackId = 101, TrackName = "Tum Hi Ho", ArtistName = "Arijit Singh", ReleaseDate = "2013-04-08", TrackTimeMillis = 262000, PrimaryGenreName = "Indian" },
                new() { TrackId = 102, TrackName = "Kesariya", ArtistName = "Arijit Singh", ReleaseDate = "2022-07-17", TrackTimeMillis = 268000, PrimaryGenreName = "Indian" }
            });
        streamingMock.Setup(s => s.GetChartTracksAsync("IN", 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>
            {
                new() { TrackId = 102, TrackName = "Kesariya", ArtistName = "Arijit Singh", TrackViewUrl = "https://music.apple.com/in/album/kesariya/1?i=102" }
            });

        var enrichmentMock = new Mock<IMusicEnrichmentService>();
        enrichmentMock.Setup(e => e.GetDeezerChartTracksAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());

        var svc = new MusicApiService(streamingMock.Object, null, null, isMusicApiAvailable: () => false, enrichmentMock.Object);

        var page = await svc.QueryCatalogAsync(new MusicSearchOptions
        {
            Region = "IN",
            Genre = "Indian / Bollywood",
            Filter = "Songs",
            SortBy = "Newest Releases",
            Page = 1,
            PageSize = 30
        });
        Assert.AreEqual(2, page.Items.Count);
        Assert.AreEqual("Kesariya", page.Items[0].Name, "Newest Releases sort must order 2022 before 2013.");

        // Keyless links include regional Amazon India fallback cleanly
        var sample = page.Items[0];
        var linksIn = await svc.GetStreamingLinksAsync(sample, "IN");
        var linksGb = await svc.GetStreamingLinksAsync(sample, "GB");
        Assert.IsTrue(linksIn.Any(l => l.ServiceName.Contains("Amazon Music") && l.Url.Contains("music.amazon.in")));
        Assert.IsTrue(linksGb.Any(l => l.ServiceName.Contains("Amazon Music") && l.Url.Contains("music.amazon.co.uk")));

        // Regional dynamic genres adapt IN vs US
        var inGenres = StreamingRegionPreferences.GetMusicGenresForRegion("IN");
        var usGenres = StreamingRegionPreferences.GetMusicGenresForRegion("US");
        Assert.IsTrue(inGenres.Contains("Indian / Bollywood") && inGenres.Contains("Tamil") && inGenres.Contains("Punjabi"));
        Assert.IsFalse(usGenres.Contains("Punjabi"));

        // SavedStreamingItem extended music round-trip preserves video preview URL & label
        var fullTrack = new MusicApiTrack
        {
            Id = "999",
            Name = "Blinding Lights",
            Artist = "The Weeknd",
            Album = "After Hours",
            ReleaseDate = "2020-03-20",
            PrimaryGenre = "R&B/Soul",
            RecordLabel = "Republic Records",
            MusicVideoPreviewUrl = "https://video-ssl.itunes.apple.com/test.m4v",
            MusicVideoUrl = "https://music.apple.com/us/music-video/blinding-lights/1495409676"
        };
        var roundTrip = SavedStreamingItem.FromMusicApiTrack(fullTrack).ToMusicApiTrack();
        Assert.AreEqual(fullTrack.MusicVideoPreviewUrl, roundTrip.MusicVideoPreviewUrl);
        Assert.AreEqual(fullTrack.RecordLabel, roundTrip.RecordLabel);
        Assert.AreEqual(fullTrack.PrimaryGenre, roundTrip.PrimaryGenre);
    }

    [TestMethod]
    public async Task StreamingMusicViewModel_DynamicGenres_IsActiveViewGating_Pagination_AndSurpriseMe()
    {
        var savedCatalogRequests = new List<MusicSearchOptions>();
        var nextFeedSignal = new TaskCompletionSource<MusicSearchOptions>(TaskCreationOptions.RunContinuationsAsynchronously);

        var apiMock = new Mock<IMusicApiService>();
        apiMock.Setup(a => a.QueryCatalogAsync(It.IsAny<MusicSearchOptions>(), It.IsAny<CancellationToken>()))
            .Returns((MusicSearchOptions opt, CancellationToken _) =>
            {
                savedCatalogRequests.Add(opt);
                var result = new MusicCatalogPageResult
                {
                    Items = new List<MusicApiTrack>
                    {
                        new() { Id = $"trk_{opt.Region}_{opt.Filter}_{opt.Page}", Name = "Kesariya", Artist = "Arijit Singh", ResultType = opt.Filter }
                    },
                    EstimatedTotalPages = 3,
                    HasMore = opt.Page < 3
                };
                nextFeedSignal.TrySetResult(opt);
                return Task.FromResult(result);
            });
        apiMock.Setup(a => a.GetTrendingBundleAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicTrendingBundle());

        var streamingMock = new Mock<IMusicStreamingService>();

        using var vm = new StreamingMusicViewModel(apiMock.Object, streamingMock.Object);
        vm.SelectedRegion = "US";
        vm.IsActiveView = true;

        await vm.InitializeAndLoadAsync();
        Assert.IsTrue(vm.Tracks.Count >= 1);
        Assert.IsTrue(vm.CanGoNext);
        Assert.IsFalse(vm.Genres.Contains("Punjabi"), "US region should not show India-specific Punjabi genre.");

        // Deactivate view and switch region to IN: Genres must update dynamically while reload stays deferred
        int countBeforeDeactivatedSwitch = savedCatalogRequests.Count;
        vm.IsActiveView = false;
        vm.SelectedRegion = "IN";
        Assert.IsTrue(vm.Genres.Contains("Indian / Bollywood") && vm.Genres.Contains("Tamil") && vm.Genres.Contains("Punjabi"));
        await Task.Delay(50);
        Assert.AreEqual(countBeforeDeactivatedSwitch, savedCatalogRequests.Count, "Inactive view must defer catalog reload on region change.");

        // Reactivate view and trigger QuickFilterPlaylists + NextPage
        vm.IsActiveView = true;

        nextFeedSignal = new TaskCompletionSource<MusicSearchOptions>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.QuickFilterPlaylistsCommand.Execute(null);
        var completed = await Task.WhenAny(nextFeedSignal.Task, Task.Delay(3000));
        Assert.AreSame(nextFeedSignal.Task, completed, "QuickFilterPlaylistsCommand must reload catalog feed.");
        var plReq = await nextFeedSignal.Task;
        Assert.AreEqual("Playlists", vm.ActiveQuickFilter);
        Assert.AreEqual("Playlists", plReq.Filter);
        Assert.AreEqual(1, plReq.Page);

        nextFeedSignal = new TaskCompletionSource<MusicSearchOptions>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.NextPageCommand.Execute(null);
        completed = await Task.WhenAny(nextFeedSignal.Task, Task.Delay(3000));
        Assert.AreSame(nextFeedSignal.Task, completed, "NextPageCommand must advance to page 2.");
        var p2Req = await nextFeedSignal.Task;
        Assert.AreEqual(2, p2Req.Page);

        MusicApiTrack? surprisePick = null;
        vm.OnSurpriseMeRequested += pick => surprisePick = pick;
        await vm.SurpriseMeAsync();
        Assert.IsNotNull(surprisePick);
    }

    [TestMethod]
    public async Task StreamingMusicDetailsViewModel_LoadDetails_RegionalLinks_AndLibraryCategories()
    {
        var savedStore = new List<SavedStreamingItem>();
        var libraryMock = new Mock<IStreamingLibraryService>();
        libraryMock.SetupGet(l => l.SavedItems).Returns(savedStore);
        libraryMock.Setup(l => l.AddItem(It.IsAny<SavedStreamingItem>()))
            .Callback<SavedStreamingItem>(item => savedStore.Add(item));
        libraryMock.Setup(l => l.RemoveItem(It.IsAny<string>(), StreamingItemType.Music))
            .Callback<string, StreamingItemType>((id, type) =>
                savedStore.RemoveAll(i => i.Type == type && string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase)));

        var seed = new MusicApiTrack
        {
            Id = "6786654320",
            Name = "Kesariya",
            Artist = "Arijit Singh",
            Album = "Brahmastra",
            Isrc = "INS182201501",
            ResultType = "Track"
        };

        var apiMock = new Mock<IMusicApiService>();
        apiMock.Setup(a => a.GetDetailsBundleAsync(It.IsAny<MusicApiTrack>(), "IN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicDetailBundle
            {
                Item = seed,
                Region = "IN",
                BioSummary = "Indian playback singer.",
                Genres = new List<string> { "Indian", "Pop" },
                ReleaseDate = "2022-07-17",
                RecordLabel = "Sony Music India",
                CountryArea = "India",
                Lyrics = new MusicLyricsResult { PlainLyrics = "Kesariya tera ishq hai piya", SyncedLyrics = "[00:15.00] Kesariya" },
                Tracklist = new List<MusicApiTrack> { seed },
                Credits = new List<MusicCreditPerson> { new() { Role = "Composer", Name = "Pritam", Category = "Composer" } },
                DiscographyAlbums = new List<MusicApiTrack> { new() { Id = "alb1", Name = "Brahmastra", ResultType = "Album" } },
                SimilarArtists = new List<MusicApiTrack> { new() { Id = "art2", Name = "Shreya Ghoshal", ResultType = "Artist" } },
                MusicVideos = new List<MusicApiTrack> { new() { Id = "mv1", Name = "Kesariya Video", ResultType = "Music Video", MusicVideoPreviewUrl = "https://video-ssl.itunes.apple.com/mv.m4v" } }
            });
        apiMock.Setup(a => a.GetStreamingLinksAsync(It.IsAny<MusicApiTrack>(), "IN", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicStreamingLink>
            {
                new() { ServiceName = "Amazon Music", Url = "https://music.amazon.in/search/Kesariya" }
            });
        apiMock.Setup(a => a.GetStreamingLinksAsync(It.IsAny<MusicApiTrack>(), "GB", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicStreamingLink>
            {
                new() { ServiceName = "Amazon Music", Url = "https://music.amazon.co.uk/search/Kesariya" }
            });

        using var vm = new StreamingMusicDetailsViewModel(apiMock.Object, libraryMock.Object);
        await vm.LoadDetailsAsync(seed, "IN");

        Assert.AreEqual("IN", vm.SelectedRegion);
        Assert.AreEqual("Indian playback singer.", vm.BioSummary);
        Assert.AreEqual("Sony Music India", vm.RecordLabelText);
        Assert.AreEqual(1, vm.Credits.Count);
        Assert.AreEqual(1, vm.MusicVideos.Count);
        Assert.IsTrue(vm.Lyrics?.HasSyncedLyrics == true);
        Assert.IsTrue(vm.StreamingLinks.Any(l => l.Url.Contains("music.amazon.in")));
        Assert.IsFalse(vm.IsSaved);

        vm.SaveToLibrary("Listening");
        Assert.IsTrue(vm.IsSaved);
        Assert.AreEqual("Listening", vm.SavedWatchlistCategory);
        Assert.AreEqual(1, savedStore.Count);

        vm.SaveToLibrary("Favorites");
        Assert.AreEqual("Favorites", vm.SavedWatchlistCategory);
        Assert.AreEqual("Favorites", savedStore[0].Watchlist);

        vm.RemoveFromLibrary();
        Assert.IsFalse(vm.IsSaved);
        Assert.AreEqual(string.Empty, vm.SavedWatchlistCategory);
        Assert.AreEqual(0, savedStore.Count);

        await vm.ChangeRegionAsync("GB");
        Assert.AreEqual("GB", vm.SelectedRegion);
        Assert.IsTrue(vm.StreamingLinks.Any(l => l.Url.Contains("music.amazon.co.uk")));
    }
}
