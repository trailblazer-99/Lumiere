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
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace LumiereMediaPlayer.Tests.Services;

[TestClass]
[DoNotParallelize]
public class MusicKeyedProvidersTests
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
            RequestedUrls.Add(request.RequestUri?.AbsoluteUri ?? string.Empty);
            return _responder(request, cancellationToken);
        }
    }

    [TestInitialize]
    public void ResetState()
    {
        SpotifyDeepLinkHelper.ClearDynamicCache();
        MusicEnrichmentService.ClearCache();
        HttpHelper.ClearCache();
    }

    [TestMethod]
    public async Task ResolveYouTubeMusicUrlAsync_ResolvesMusicCategoryVideoId()
    {
        string? capturedRoute = null;
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            capturedRoute = servicePath;
            return Task.FromResult("{\"items\":[{\"id\":{\"videoId\":\"4NRXx6U8ABQ\"}}]}");
        });

        string? url = await svc.ResolveYouTubeMusicUrlAsync("Blinding Lights", "The Weeknd");

        Assert.AreEqual("https://music.youtube.com/watch?v=4NRXx6U8ABQ", url);
        Assert.IsNotNull(capturedRoute);
        Assert.IsTrue(capturedRoute!.StartsWith("youtube/search?", StringComparison.Ordinal));
        Assert.IsTrue(capturedRoute.Contains("videoCategoryId=10", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ResolveTidalUrlAsync_UsesIsrcFirst_FallsBackToUs_AndParsesSearchResults()
    {
        var routes = new List<string>();
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            routes.Add(servicePath);
            if (servicePath.Contains("USUG11904206", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"data\":[{\"id\":\"124567890\",\"type\":\"tracks\"}]}");
            }
            if (servicePath.Contains("USUG11904207", StringComparison.Ordinal))
            {
                return Task.FromResult(servicePath.Contains("countryCode=US", StringComparison.Ordinal)
                    ? "{\"data\":[{\"id\":\"99887766\",\"type\":\"tracks\"}]}"
                    : "{\"data\":[]}");
            }
            if (servicePath.StartsWith("tidal/searchResults?", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "data": {
                    "id": "After Hours",
                    "type": "searchResults",
                    "relationships": {
                      "albums": {
                        "data": [ { "id": "55443322", "type": "albums" } ]
                      }
                    }
                  }
                }
                """);
            }
            return Task.FromResult(string.Empty);
        });

        string? direct = await svc.ResolveTidalUrlAsync("Blinding Lights", "Song", "The Weeknd", "USUG11904206", "IN");
        string? usFallback = await svc.ResolveTidalUrlAsync("Save Your Tears", "Song", "The Weeknd", "USUG11904207", "IN");
        string? albumSearch = await svc.ResolveTidalUrlAsync("After Hours", "Album", "The Weeknd", null, "US");

        Assert.AreEqual("https://tidal.com/browse/track/124567890", direct);
        Assert.AreEqual("https://tidal.com/browse/track/99887766", usFallback);
        Assert.AreEqual("https://tidal.com/browse/album/55443322", albumSearch);
        Assert.IsTrue(routes.Any(r => r.Contains("countryCode=IN") && r.Contains("USUG11904207")));
        Assert.IsTrue(routes.Any(r => r.Contains("countryCode=US") && r.Contains("USUG11904207")));
    }

    [TestMethod]
    public async Task GetDiscogsCreditsAsync_ExtractsTrackAndReleaseExtraArtists_AndStripsDisambiguation()
    {
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            if (servicePath.StartsWith("discogs/database/search?", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"results\":[{\"id\":424242,\"title\":\"The Weeknd - After Hours\"}]}");
            }
            if (servicePath.Equals("discogs/releases/424242", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "id": 424242,
                  "title": "After Hours",
                  "extraartists": [
                    { "name": "Max Martin (2)", "role": "Producer" }
                  ],
                  "tracklist": [
                    {
                      "title": "Blinding Lights",
                      "extraartists": [
                        { "name": "Serban Ghenea", "role": "Mixed By" }
                      ]
                    }
                  ]
                }
                """);
            }
            return Task.FromResult(string.Empty);
        });

        var credits = await svc.GetDiscogsCreditsAsync("Blinding Lights", "The Weeknd", "After Hours");

        Assert.AreEqual(2, credits.Count);
        Assert.IsTrue(credits.Any(c => c.Name == "Serban Ghenea" && c.Category == "Engineer"));
        Assert.IsTrue(credits.Any(c => c.Name == "Max Martin" && c.Category == "Producer"));
    }

    [TestMethod]
    public async Task GetGeniusTrackCreditsAsync_ExtractsProducerWriterCustomPerformancesAndUrl()
    {
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            if (servicePath.StartsWith("genius/search?", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "response": {
                    "hits": [
                      {
                        "result": {
                          "id": 777123,
                          "title": "Blinding Lights",
                          "url": "https://genius.com/The-weeknd-blinding-lights-lyrics",
                          "primary_artist": { "name": "The Weeknd" }
                        }
                      }
                    ]
                  }
                }
                """);
            }
            if (servicePath.Equals("genius/songs/777123?text_format=plain", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "response": {
                    "song": {
                      "id": 777123,
                      "url": "https://genius.com/The-weeknd-blinding-lights-lyrics",
                      "producer_artists": [ { "name": "Oscar Holter" } ],
                      "writer_artists": [ { "name": "Ahmad Balshe" } ],
                      "custom_performances": [
                        {
                          "label": "Mastering Engineer",
                          "artists": [ { "name": "Dave Kutch" } ]
                        }
                      ]
                    }
                  }
                }
                """);
            }
            return Task.FromResult(string.Empty);
        });

        var genius = await svc.GetGeniusTrackCreditsAsync("Blinding Lights", "The Weeknd");

        Assert.AreEqual("https://genius.com/The-weeknd-blinding-lights-lyrics", genius.GeniusUrl);
        Assert.AreEqual(3, genius.Credits.Count);
        Assert.IsTrue(genius.Credits.Any(c => c.Name == "Oscar Holter" && c.Category == "Producer"));
        Assert.IsTrue(genius.Credits.Any(c => c.Name == "Ahmad Balshe" && c.Category == "Lyricist"));
        Assert.IsTrue(genius.Credits.Any(c => c.Name == "Dave Kutch" && c.Category == "Engineer"));
    }

    [TestMethod]
    public async Task SpotifyDeepLinkHelper_ProxyIsrcLookup_AndHttpHelper412_NegativeCacheCorrectly()
    {
        bool prevUseProxy = ConfigService.Config.UseProxy;
        string prevBaseUrl = ConfigService.Config.ProxyBaseUrl;
        string prevToken = ConfigService.Config.ProxyAppToken;

        try
        {
            ConfigService.Config.UseProxy = true;
            ConfigService.Config.ProxyBaseUrl = "https://mock-proxy.local/api";
            ConfigService.Config.ProxyAppToken = "unit-test-token";

            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
                if (url.Contains("/spotify/search", StringComparison.Ordinal) && url.Contains("USXYZ2600001", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"tracks\":{\"items\":[{\"id\":\"7abcDEF123456\"}]}}", Encoding.UTF8, "application/json")
                    });
                }

                if (url.Contains("/genius/search", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PreconditionFailed)
                    {
                        Content = new StringContent("{\"error\":\"Missing GENIUS_ACCESS_TOKEN\"}", Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var mockClient = new HttpClient(handler);
            HttpHelper.SetHttpClientForTesting(mockClient);

            var (nativeUri, webUrl) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                "Unique Unindexed Song XYZ 2026",
                "track",
                "Test Artist",
                isrc: "USXYZ2600001");

            Assert.AreEqual("spotify:track:7abcDEF123456", nativeUri?.ToString());
            Assert.AreEqual("https://open.spotify.com/track/7abcDEF123456", webUrl);
            Assert.IsTrue(handler.RequestedUrls.Any(u => u.Contains("spotify/search", StringComparison.Ordinal) && u.Contains("USXYZ2600001", StringComparison.Ordinal)));

            // 412 PreconditionFailed (unconfigured optional proxy key) must short-circuit retries and negative-cache
            int countBefore412 = handler.RequestedUrls.Count;
            string miss1 = await HttpHelper.GetStringAsync("genius/search?q=missing", "", CancellationToken.None, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
            string miss2 = await HttpHelper.GetStringAsync("genius/search?q=missing", "", CancellationToken.None, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
            Assert.AreEqual(string.Empty, miss1);
            Assert.AreEqual(string.Empty, miss2);
            Assert.AreEqual(countBefore412 + 1, handler.RequestedUrls.Count);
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
    public async Task MusicEnrichmentService_DeezerById_NormalizedLrclib_AndMusicBrainzYouTubeMusicWorkEndToEnd()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
            if (url.Equals("https://api.deezer.com/track/99001", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                    {
                      "id": 99001,
                      "title": "Blinding Lights",
                      "isrc": "USUG11904206",
                      "link": "https://www.deezer.com/track/99001",
                      "artist": { "id": 27, "name": "The Weeknd" },
                      "contributors": [ { "name": "The Weeknd", "role": "Main" } ]
                    }
                    """, Encoding.UTF8, "application/json")
                });
            }

            if (url.StartsWith("https://lrclib.net/api/get", StringComparison.OrdinalIgnoreCase))
            {
                bool isNormalizedRetry = url.Contains("track_name=Blinding%20Lights&", StringComparison.Ordinal) ||
                                         url.EndsWith("track_name=Blinding%20Lights", StringComparison.Ordinal);
                if (isNormalizedRetry && !url.Contains("Remastered", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        {
                          "trackName": "Blinding Lights",
                          "artistName": "The Weeknd",
                          "syncedLyrics": "[00:13.00] I've been tryna call",
                          "plainLyrics": "I've been tryna call",
                          "instrumental": false
                        }
                        """, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var httpClient = new HttpClient(handler);
        var enrich = new MusicEnrichmentService(httpClient, (mbUrl, _) =>
        {
            if (mbUrl.Contains("/ws/2/recording?", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"recordings\":[{\"id\":\"mb-rec-1\"}]}");
            }
            if (mbUrl.Contains("/ws/2/recording/mb-rec-1", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "id": "mb-rec-1",
                  "isrcs": [ "USUG11904206" ],
                  "relations": [
                    {
                      "type": "free streaming",
                      "target-type": "url",
                      "url": { "resource": "https://www.youtube.com/watch?v=4NRXx6U8ABQ" }
                    },
                    {
                      "type": "lyrics",
                      "target-type": "url",
                      "url": { "resource": "https://genius.com/The-weeknd-blinding-lights-lyrics" }
                    }
                  ]
                }
                """);
            }
            return Task.FromResult(string.Empty);
        });

        var (dzTrack, dzCredits) = await enrich.GetDeezerTrackByIdAsync("dz_track_99001");
        Assert.AreEqual("USUG11904206", dzTrack?.Isrc);
        Assert.AreEqual("https://www.deezer.com/track/99001", dzTrack?.ExternalUrls?.Deezer);
        Assert.AreEqual(1, dzCredits.Count);

        var lyrics = await enrich.GetLyricsAsync(
            "Blinding Lights (Remastered 2024)",
            "The Weeknd feat. Daft Punk",
            "After Hours (Deluxe)",
            200);
        Assert.IsNotNull(lyrics);
        Assert.IsTrue(lyrics!.HasSyncedLyrics);

        var mb = await enrich.GetTrackCreditsAndUrlsAsync("Blinding Lights", "The Weeknd", null);
        Assert.AreEqual("https://www.youtube.com/watch?v=4NRXx6U8ABQ", mb.ExternalUrls.YouTube);
        Assert.AreEqual("https://music.youtube.com/watch?v=4NRXx6U8ABQ", mb.ExternalUrls.YouTubeMusic);
        Assert.AreEqual("https://genius.com/The-weeknd-blinding-lights-lyrics", mb.ExternalUrls.Genius);
    }

    [TestMethod]
    public async Task MusicApiService_RecoversDeezerIsrcForTidal_AndMergesMultiSourceCreditsWithAttribution()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.SearchMusicVideosAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>());
        streamingMock.Setup(s => s.GetStreamingLinksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<OdesliProvider>());

        var enrichMock = new Mock<IMusicEnrichmentService>();
        enrichMock.Setup(e => e.SearchDeezerTracksAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>
            {
                new()
                {
                    Id = "dz_track_99001",
                    DeezerId = "99001",
                    Name = "Midnight Horizon",
                    Artist = "Aria Nova",
                    ResultType = "Song",
                    ExternalUrls = new MusicApiExternalUrls { Deezer = "https://www.deezer.com/track/99001" }
                }
            });
        enrichMock.Setup(e => e.GetDeezerTrackByIdAsync("99001", It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                new MusicApiTrack
                {
                    Id = "dz_track_99001",
                    DeezerId = "99001",
                    Name = "Midnight Horizon",
                    Artist = "Aria Nova",
                    Isrc = "GBUM71900001",
                    ExternalUrls = new MusicApiExternalUrls { Deezer = "https://www.deezer.com/track/99001" }
                },
                new List<MusicCreditPerson>()));
        enrichMock.Setup(e => e.LookupDeezerTrackByIsrcAsync("GBUM71900001", It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                new MusicApiTrack
                {
                    Id = "dz_track_99001",
                    Isrc = "GBUM71900001",
                    ExternalUrls = new MusicApiExternalUrls { Deezer = "https://www.deezer.com/track/99001" }
                },
                new List<MusicCreditPerson> { new() { Name = "Aria Nova", Role = "Main", Category = "Artist" } }));
        enrichMock.Setup(e => e.GetTrackCreditsAndUrlsAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicTrackCreditsResult
            {
                Isrc = "GBUM71900001",
                Credits = new List<MusicCreditPerson> { new() { Name = "Max Martin", Role = "Producer", Category = "Producer" } }
            });
        enrichMock.Setup(e => e.GetArtistMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult());
        enrichMock.Setup(e => e.SearchDeezerArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetDeezerArtistAndRelatedAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((null, new List<MusicApiTrack>()));
        enrichMock.Setup(e => e.GetWikipediaSummaryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WikipediaSummaryDto?)null);
        enrichMock.Setup(e => e.GetWikidataExternalUrlsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicApiExternalUrls());
        enrichMock.Setup(e => e.GetListenBrainzSimilarArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetLyricsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicLyricsResult { TrackName = "Midnight Horizon", ArtistName = "Aria Nova", PlainLyrics = "Starlight" });

        string? receivedIsrcForTidal = null;
        var keyedMock = new Mock<IMusicKeyedProvidersService>();
        keyedMock.Setup(k => k.ResolveTidalUrlAsync("Midnight Horizon", "Song", "Aria Nova", It.IsAny<string?>(), "US", It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, string?, string, CancellationToken>((_, _, _, isrc, _, _) => receivedIsrcForTidal = isrc)
            .ReturnsAsync("https://tidal.com/browse/track/556677");
        keyedMock.Setup(k => k.ResolveYouTubeMusicUrlAsync("Midnight Horizon", "Aria Nova", false, It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://music.youtube.com/watch?v=99887766554");
        keyedMock.Setup(k => k.GetGeniusTrackCreditsAsync("Midnight Horizon", "Aria Nova", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GeniusCreditsResult
            {
                GeniusUrl = "https://genius.com/Aria-nova-midnight-horizon-lyrics",
                Credits = new List<MusicCreditPerson>
                {
                    new() { Name = "Max Martin", Role = "Co-Producer", Category = "Producer" },
                    new() { Name = "Oscar Holter", Role = "Writer", Category = "Lyricist" }
                }
            });
        keyedMock.Setup(k => k.GetDiscogsCreditsAsync("Midnight Horizon", "Aria Nova", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicCreditPerson>
            {
                new() { Name = "Serban Ghenea", Role = "Mixed By", Category = "Engineer" }
            });

        var svc = new MusicApiService(streamingMock.Object, enrichMock.Object, keyedMock.Object);

        var seed = new MusicApiTrack
        {
            Id = "991122",
            Name = "Midnight Horizon",
            Artist = "Aria Nova",
            ResultType = "Song",
            ExternalUrls = new MusicApiExternalUrls { AppleMusic = "https://music.apple.com/us/album/991122" }
        };

        var links = await svc.GetStreamingLinksAsync(seed, "US");
        Assert.AreEqual("GBUM71900001", receivedIsrcForTidal);
        Assert.IsTrue(links.Any(l => l.ServiceName == "Deezer" && l.Url == "https://www.deezer.com/track/99001" && l.IsCanonical));
        Assert.IsTrue(links.Any(l => l.ServiceName == "Tidal" && l.Url == "https://tidal.com/browse/track/556677" && l.IsCanonical));
        Assert.IsTrue(links.Any(l => l.ServiceName == "YouTube Music" && l.Url == "https://music.youtube.com/watch?v=99887766554" && l.IsCanonical));

        var bundleSeed = new MusicApiTrack
        {
            Id = "991122",
            Name = "Midnight Horizon",
            Artist = "Aria Nova",
            ResultType = "Song"
        };
        var bundle = await svc.GetDetailsBundleAsync(bundleSeed, "US");

        Assert.AreEqual("https://genius.com/Aria-nova-midnight-horizon-lyrics", bundle.GeniusUrl);
        Assert.AreEqual("Credits via MusicBrainz \u2022 Genius \u2022 Discogs \u2022 Deezer", bundle.CreditSourcesLabel);
        Assert.AreEqual(4, bundle.Credits.Count, "Max Martin duplicate across MusicBrainz and Genius should deduplicate by Name|Category.");
    }

    [TestMethod]
    public async Task ResolveYouTubeMusicForEntityAsync_ScoresOfficialVideo_ArtistChannel_AndAlbumPlaylist()
    {
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            if (servicePath.Contains("type=channel", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "items": [
                    { "id": { "channelId": "UCfannews" }, "snippet": { "title": "Dua Lipa Poland News" } },
                    { "id": { "channelId": "UC-J-KZfRV8c13fOCkhXdLiQ" }, "snippet": { "title": "Dua Lipa" } }
                  ]
                }
                """);
            }
            if (servicePath.Contains("type=playlist", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "items": [
                    { "id": { "playlistId": "PLfan123" }, "snippet": { "title": "Future Nostalgia Lyrics", "channelTitle": "FanUpdates" } },
                    { "id": { "playlistId": "PLNrotoZZ8BaouNABcO_A9Xkn_Nkz0PT11" }, "snippet": { "title": "Future Nostalgia", "channelTitle": "Dua Lipa" } }
                  ]
                }
                """);
            }
            return Task.FromResult("""
            {
              "items": [
                { "id": { "videoId": "oJQlayyv8UA" }, "snippet": { "title": "Dua Lipa - Levitating (Lyrics)", "channelTitle": "Ethereal Music" } },
                { "id": { "videoId": "TUVcZfQe-Kw" }, "snippet": { "title": "Dua Lipa - Levitating Featuring DaBaby (Official Music Video)", "channelTitle": "Dua Lipa" } }
              ]
            }
            """);
        });

        string? songUrl = await svc.ResolveYouTubeMusicForEntityAsync("Levitating", "Dua Lipa", "Song");
        string? artistUrl = await svc.ResolveYouTubeMusicForEntityAsync("Dua Lipa", "Dua Lipa", "Artist");
        string? albumUrl = await svc.ResolveYouTubeMusicForEntityAsync("Future Nostalgia", "Dua Lipa", "Album");

        Assert.AreEqual("https://music.youtube.com/watch?v=TUVcZfQe-Kw", songUrl);
        Assert.AreEqual("https://music.youtube.com/channel/UC-J-KZfRV8c13fOCkhXdLiQ", artistUrl);
        Assert.AreEqual("https://music.youtube.com/playlist?list=PLNrotoZZ8BaouNABcO_A9Xkn_Nkz0PT11", albumUrl);
    }

    [TestMethod]
    public async Task ResolveTidalWithIsrcAsync_SkipsWrongIncludedItemsAndRecoversIsrc_AndSpotifyVerifiesTitleAndArtist()
    {
        var svc = new MusicKeyedProvidersService((servicePath, _, _, _, _) =>
        {
            if (servicePath.StartsWith("tidal/searchResults?", StringComparison.Ordinal))
            {
                return Task.FromResult("""
                {
                  "data": [
                    {
                      "id": "search1",
                      "type": "searchResults",
                      "relationships": {
                        "tracks": {
                          "data": [
                            { "id": "121210884", "type": "tracks" },
                            { "id": "151571943", "type": "tracks" },
                            { "id": "160241489", "type": "tracks" }
                          ]
                        }
                      }
                    }
                  ],
                  "included": [
                    { "id": "121210884", "type": "tracks", "attributes": { "title": "Don't Start Now", "isrc": "GBAHT1901121", "popularity": 0.9 } },
                    { "id": "151571943", "type": "tracks", "attributes": { "title": "Levitating (Remix)", "isrc": "GBAHT2000584", "popularity": 0.6 } },
                    { "id": "160241489", "type": "tracks", "attributes": { "title": "Levitating", "isrc": "GBAHT1901299", "popularity": 0.85 } }
                  ]
                }
                """);
            }
            return Task.FromResult(string.Empty);
        });

        var tidalRes = await svc.ResolveTidalWithIsrcAsync("Levitating", "Song", "Dua Lipa", null, "IN");
        Assert.AreEqual("https://tidal.com/browse/track/160241489", tidalRes.Url);
        Assert.AreEqual("GBAHT1901299", tidalRes.RecoveredIsrc);

        // Spotify search parser skips wrong first track and picks second matching track + artist
        string spotifyJson = """
        {
          "tracks": {
            "items": [
              { "id": "wrongId111", "name": "Heat Waves", "artists": [ { "name": "Glass Animals" } ] },
              { "id": "58SZgPQmD9wdxkpY0tTPIc", "name": "Levitating", "artists": [ { "name": "Dua Lipa" } ] }
            ]
          }
        }
        """;
        var (spNative, spWeb) = SpotifyDeepLinkHelper.ParseSpotifyEntityIdResult(spotifyJson, "track", "Levitating", "Dua Lipa");
        Assert.AreEqual("spotify:track:58SZgPQmD9wdxkpY0tTPIc", spNative?.ToString());
        Assert.AreEqual("https://open.spotify.com/track/58SZgPQmD9wdxkpY0tTPIc", spWeb);
    }

    [TestMethod]
    public async Task AmbiguousMultiArtistSongs_RabRakha_RejectsWrongArtistsOnYouTubeAndSpotify()
    {
        // 1. YouTube: unrelated "Official Music Video | The Yellow Diary" must NEVER beat label upload mentioning requested artist
        var ytLabelSvc = new MusicKeyedProvidersService((_, _, _, _, _) => Task.FromResult("""
        {
          "items": [
            {
              "id": { "videoId": "bSx4yP0udeA" },
              "snippet": {
                "title": "Rab Raakha - Official Music Video | The Yellow Diary",
                "channelTitle": "Sony Music India",
                "description": "Rab Raakha by The Yellow Diary"
              }
            },
            {
              "id": { "videoId": "nkMxYTPjYao" },
              "snippet": {
                "title": "Rab Rakha Lyrical Video | Love Breakups Zindagi | Sonu Nigam | Shreya Ghoshal",
                "channelTitle": "T-Series",
                "description": "Sung by Sonu Nigam and Shreya Ghoshal"
              }
            }
          ]
        }
        """));

        string? labelPick = await ytLabelSvc.ResolveYouTubeMusicForEntityAsync(
            "Rab Rakha",
            "Sonu Nigam, Shreya Ghoshal, Salim Merchant & Shraddha Pandit",
            "Song");
        Assert.AreEqual("https://music.youtube.com/watch?v=nkMxYTPjYao", labelPick);

        // 2. YouTube: artist "- Topic" channel beats third-party official video and rejects unrelated artists
        var ytNoMatchSvc = new MusicKeyedProvidersService((_, _, _, _, _) => Task.FromResult("""
        {
          "items": [
            {
              "id": { "videoId": "bSx4yP0udeA" },
              "snippet": {
                "title": "Rab Raakha - Official Music Video | The Yellow Diary",
                "channelTitle": "Sony Music India"
              }
            }
          ]
        }
        """));
        string? noArtistMatch = await ytNoMatchSvc.ResolveYouTubeMusicForEntityAsync("Rab Rakha", "Varinder Brar", "Song");
        Assert.IsNull(noArtistMatch, "When no candidate matches the requested artist, YouTube Music should fall back to search instead of linking the wrong artist.");

        // 3. Spotify: strict artist+title match rejects single-word collisions and supports multi-artist & stripped title retries
        string spotifyWrongAndRight = """
        {
          "tracks": {
            "items": [
              { "id": "wrongSonuId", "name": "Rab Rakha", "artists": [ { "name": "Sonu Nigam" } ] },
              { "id": "4dkergpQ7D2fQoYUG0WRwy", "name": "Rab Rakha", "artists": [ { "name": "Varinder Brar" }, { "name": "Rav Dhaliwal" } ] }
            ]
          }
        }
        """;
        var (vbNative, vbWeb) = SpotifyDeepLinkHelper.ParseSpotifyEntityIdResult(
            spotifyWrongAndRight,
            "track",
            "Rab Rakha",
            "Varinder Brar & Rav Dhaliwal");
        Assert.AreEqual("spotify:track:4dkergpQ7D2fQoYUG0WRwy", vbNative?.ToString());
        Assert.AreEqual("https://open.spotify.com/track/4dkergpQ7D2fQoYUG0WRwy", vbWeb);

        // Stripped title fallback on proxy when parenthetical Live Acoustic fails initial exact filter
        bool prevUseProxy = ConfigService.Config.UseProxy;
        string prevBaseUrl = ConfigService.Config.ProxyBaseUrl;
        string prevToken = ConfigService.Config.ProxyAppToken;
        try
        {
            ConfigService.Config.UseProxy = true;
            ConfigService.Config.ProxyBaseUrl = "https://mock-proxy.local/api";
            ConfigService.Config.ProxyAppToken = "unit-test-token";

            var handler = new StubHttpMessageHandler((req, _) =>
            {
                string url = req.RequestUri?.AbsoluteUri ?? string.Empty;
                if (url.Contains("Live%20Acoustic", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"tracks\":{\"items\":[]}}", Encoding.UTF8, "application/json")
                    });
                }

                if (url.Contains("Panjabi%20Hit%20Squad", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""
                        {
                          "tracks": {
                            "items": [
                              { "id": "wrongSonuId", "name": "Rab Rakha", "artists": [ { "name": "Sonu Nigam" } ] },
                              { "id": "3XgxpfElYABhgOinls4qc3", "name": "Rab Rakha", "artists": [ { "name": "Panjabi Hit Squad" } ] }
                            ]
                          }
                        }
                        """, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"tracks\":{\"items\":[]}}", Encoding.UTF8, "application/json")
                });
            });

            using var mockClient = new HttpClient(handler);
            HttpHelper.SetHttpClientForTesting(mockClient);

            var (phsNative, phsWeb) = await SpotifyDeepLinkHelper.ResolveSpotifyDeepLinkAsync(
                "Rab Rakha (Live Acoustic) [feat. Alyssia]",
                "track",
                "Panjabi Hit Squad & Alyssia");

            Assert.AreEqual("spotify:track:3XgxpfElYABhgOinls4qc3", phsNative?.ToString());
            Assert.AreEqual("https://open.spotify.com/track/3XgxpfElYABhgOinls4qc3", phsWeb);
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
    public async Task SongDetailsBundle_NeverCopiesArtistSpotifyOrDeezerUrlsOntoSongItem()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.SearchMusicVideosAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>());
        streamingMock.Setup(s => s.GetStreamingLinksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<OdesliProvider>());

        var enrichMock = new Mock<IMusicEnrichmentService>();
        enrichMock.Setup(e => e.SearchDeezerTracksAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetArtistMetadataAsync("Sonu Nigam", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult
            {
                MusicBrainzId = "mb-sonu-artist",
                ExternalUrls = new MusicApiExternalUrls
                {
                    Spotify = "https://open.spotify.com/artist/4YRxDV8wJFPHPTeXepOstw",
                    Wikipedia = "https://en.wikipedia.org/wiki/Sonu_Nigam",
                    Deezer = "https://www.deezer.com/artist/12345"
                }
            });
        enrichMock.Setup(e => e.GetDeezerArtistAndRelatedAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                new MusicApiTrack
                {
                    Name = "Sonu Nigam",
                    ResultType = "Artist",
                    ExternalUrls = new MusicApiExternalUrls { Deezer = "https://www.deezer.com/artist/12345" }
                },
                new List<MusicApiTrack>()));
        enrichMock.Setup(e => e.SearchDeezerArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack> { new() { DeezerId = "12345", Name = "Sonu Nigam", ResultType = "Artist" } });
        enrichMock.Setup(e => e.GetTrackCreditsAndUrlsAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicTrackCreditsResult());
        enrichMock.Setup(e => e.GetWikipediaSummaryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WikipediaSummaryDto?)null);
        enrichMock.Setup(e => e.GetWikidataExternalUrlsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicApiExternalUrls { Spotify = "https://open.spotify.com/artist/4YRxDV8wJFPHPTeXepOstw" });
        enrichMock.Setup(e => e.GetListenBrainzSimilarArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetLyricsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MusicLyricsResult?)null);

        var svc = new MusicApiService(streamingMock.Object, enrichMock.Object);
        var songSeed = new MusicApiTrack
        {
            Id = "1121759783",
            Name = "Rab Rakha",
            Artist = "Sonu Nigam, Shreya Ghoshal, Salim Merchant & Shraddha Pandit",
            ResultType = "Song",
            ExternalUrls = new MusicApiExternalUrls
            {
                AppleMusic = "https://music.apple.com/in/album/rab-rakha/1121759780?i=1121759783"
            }
        };

        var bundle = await svc.GetDetailsBundleAsync(songSeed, "IN");

        Assert.IsNull(bundle.Item.ExternalUrls?.Spotify, "Song item must NEVER inherit artist Spotify URL from artist metadata.");
        Assert.IsNull(bundle.Item.ExternalUrls?.Deezer, "Song item must NEVER inherit artist Deezer URL from artist metadata.");
        Assert.AreEqual("https://en.wikipedia.org/wiki/Sonu_Nigam", bundle.Item.ExternalUrls?.Wikipedia);
        Assert.IsNull(bundle.Item.MusicBrainzId, "Song item must not adopt artist MBID when recording MBID is absent.");
    }

    [TestMethod]
    public async Task GetStreamingLinksAsync_OrdersPlatformsAccordingToUserPreference()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.GetStreamingLinksAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<OdesliProvider>());

        var enrichMock = new Mock<IMusicEnrichmentService>();
        enrichMock.Setup(e => e.SearchDeezerTracksAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.LookupDeezerTrackByIsrcAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(((MusicApiTrack?)null, new List<MusicCreditPerson>()));

        var keyedMock = new Mock<IMusicKeyedProvidersService>();
        keyedMock.Setup(k => k.ResolveTidalUrlAsync("Test Song", "Song", "Test Artist", null, "IN", It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://tidal.com/browse/track/111");
        keyedMock.Setup(k => k.ResolveYouTubeMusicUrlAsync("Test Song", "Test Artist", false, It.IsAny<CancellationToken>()))
            .ReturnsAsync("https://music.youtube.com/watch?v=abc123def45");

        var svc = new MusicApiService(streamingMock.Object, enrichMock.Object, keyedMock.Object);
        var track = new MusicApiTrack
        {
            Id = "100",
            Name = "Test Song",
            Artist = "Test Artist",
            ResultType = "Song",
            ExternalUrls = new MusicApiExternalUrls
            {
                Deezer = "https://www.deezer.com/track/222",
                Tidal = "https://tidal.com/browse/track/111",
                Spotify = "https://open.spotify.com/track/333",
                YouTubeMusic = "https://music.youtube.com/watch?v=abc123def45",
                AppleMusic = "https://music.apple.com/in/album/test/444?i=100"
            }
        };

        var links = await svc.GetStreamingLinksAsync(track, "IN");
        var names = links.Select(l => l.ServiceName).ToList();

        CollectionAssert.AreEqual(
            new List<string>
            {
                "Apple Music",
                "Spotify",
                "YouTube Music",
                "Amazon Music (IN)",
                "Tidal",
                "Deezer"
            },
            names);
    }

    [TestMethod]
    public async Task GetWikipediaSummaryAsync_RejectsDisambiguationAndNameListPages()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string u = req.RequestUri!.AbsoluteUri;
            string json = u switch
            {
                _ when u.EndsWith("/summary/Pritam", StringComparison.OrdinalIgnoreCase) => """
                {
                  "type": "standard",
                  "title": "Pritam",
                  "description": "Name list",
                  "extract": "Pritam is a given name of Indian origin. Notable people with the name include:Pritam Chakraborty, Indian composer"
                }
                """,
                _ when u.EndsWith("/summary/Rockstar", StringComparison.OrdinalIgnoreCase) => """
                {
                  "type": "disambiguation",
                  "title": "Rockstar",
                  "description": "Topics referred to by the same term",
                  "extract": "Rockstar may refer to:"
                }
                """,
                _ when u.Contains("Pritam_Chakraborty", StringComparison.OrdinalIgnoreCase) => """
                {
                  "type": "standard",
                  "title": "Pritam Chakraborty",
                  "description": "Indian musician and composer",
                  "extract": "Pritam Chakraborty, also popularly known mononymously as Pritam, is an Indian composer."
                }
                """,
                _ => "{}"
            };

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var client = new HttpClient(handler);
        var enrichment = new MusicEnrichmentService(client, (_, _) => Task.FromResult("{}"));

        Assert.IsNull(await enrichment.GetWikipediaSummaryAsync("Pritam"));
        Assert.IsNull(await enrichment.GetWikipediaSummaryAsync("Rockstar"));

        var valid = await enrichment.GetWikipediaSummaryAsync("Pritam Chakraborty");
        Assert.IsNotNull(valid);
        Assert.AreEqual("Pritam Chakraborty", valid!.Title);
        StringAssert.Contains(valid.Extract, "Indian composer");
    }

    [TestMethod]
    public async Task GetWikidataExternalUrlsAsync_ExtractsEnwikiSitelink_And_ReleaseGroupResolvesSoundtrack()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string u = req.RequestUri!.AbsoluteUri;
            string json = u.Contains("Q3633978", StringComparison.OrdinalIgnoreCase)
                ? """
                {
                  "entities": {
                    "Q3633978": {
                      "sitelinks": {
                        "enwiki": { "site": "enwiki", "title": "Pritam Chakraborty" }
                      },
                      "claims": {}
                    }
                  }
                }
                """
                : "{}";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        string mbSearch = """
        {
          "release-groups": [
            {
              "id": "dd354593-dc2c-46ca-8baa-9831dd69701e",
              "score": 100,
              "title": "Jab Harry Met Sejal",
              "artist-credit": [{ "name": "Pritam" }]
            }
          ]
        }
        """;
        string mbDetail = """
        {
          "id": "dd354593-dc2c-46ca-8baa-9831dd69701e",
          "relations": [
            {
              "type": "wikidata",
              "url": { "resource": "https://www.wikidata.org/wiki/Q123983050" }
            }
          ]
        }
        """;

        using var client = new HttpClient(handler);
        var enrichment = new MusicEnrichmentService(client, (url, _) =>
        {
            if (url.Contains("/ws/2/release-group?query=", StringComparison.OrdinalIgnoreCase))
            {
                Assert.IsTrue(url.Contains("Jab%20Harry%20Met%20Sejal", StringComparison.OrdinalIgnoreCase));
                return Task.FromResult(mbSearch);
            }
            if (url.Contains("/ws/2/release-group/dd354593-dc2c-46ca-8baa-9831dd69701e", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(mbDetail);
            }
            return Task.FromResult("{}");
        });

        var wdUrls = await enrichment.GetWikidataExternalUrlsAsync("Q3633978");
        Assert.AreEqual("https://en.wikipedia.org/wiki/Pritam_Chakraborty", wdUrls.Wikipedia);

        var rgMeta = await enrichment.GetReleaseGroupMetadataAsync(
            "Jab Harry Met Sejal (Original Motion Picture Soundtrack)",
            "Pritam");
        Assert.AreEqual("dd354593-dc2c-46ca-8baa-9831dd69701e", rgMeta.MusicBrainzId);
        Assert.AreEqual("Q123983050", rgMeta.WikidataId);
    }

    [TestMethod]
    public async Task DetailsBundle_PrefersAlbumSummary_FallsBackViaWikidata_AndHidesActiveYearsOnAlbums()
    {
        var streamingMock = new Mock<IMusicStreamingService>();
        streamingMock.Setup(s => s.LookupCollectionTracksAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>());
        streamingMock.Setup(s => s.SearchMusicRegionalAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>());
        streamingMock.Setup(s => s.SearchMusicVideosAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ITunesTrack>());

        var enrichMock = new Mock<IMusicEnrichmentService>();
        enrichMock.Setup(e => e.SearchDeezerArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetListenBrainzSimilarArtistsAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MusicApiTrack>());
        enrichMock.Setup(e => e.GetArtistMetadataAsync("Pritam", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult
            {
                MusicBrainzId = "52db98c1-0cc9-4aab-9f2d-ea8d359234f3",
                WikidataId = "Q3633978",
                CountryArea = "India",
                ActiveYears = "1971 - Present"
            });
        enrichMock.Setup(e => e.GetReleaseGroupMetadataAsync(
                "Jab Harry Met Sejal (Original Motion Picture Soundtrack)",
                "Pritam",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult
            {
                MusicBrainzId = "dd354593-dc2c-46ca-8baa-9831dd69701e",
                WikidataId = "Q123983050"
            });
        enrichMock.Setup(e => e.GetWikidataExternalUrlsAsync("Q3633978", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicApiExternalUrls
            {
                Wikipedia = "https://en.wikipedia.org/wiki/Pritam_Chakraborty"
            });
        enrichMock.Setup(e => e.GetWikidataExternalUrlsAsync("Q123983050", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicApiExternalUrls
            {
                Wikipedia = "https://en.wikipedia.org/wiki/Jab_Harry_Met_Sejal_(soundtrack)"
            });
        enrichMock.Setup(e => e.GetWikipediaSummaryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string q, CancellationToken _) => q switch
            {
                _ when q.Contains("Jab_Harry_Met_Sejal", StringComparison.OrdinalIgnoreCase) => new WikipediaSummaryDto
                {
                    Type = "standard",
                    Title = "Jab Harry Met Sejal (soundtrack)",
                    Description = "2017 soundtrack album by Pritam",
                    Extract = "Jab Harry Met Sejal is the soundtrack to the 2017 film of the same name."
                },
                _ when q.Contains("Pritam_Chakraborty", StringComparison.OrdinalIgnoreCase) => new WikipediaSummaryDto
                {
                    Type = "standard",
                    Title = "Pritam Chakraborty",
                    Description = "Indian musician and composer",
                    Extract = "Pritam Chakraborty is an Indian music composer."
                },
                _ => new WikipediaSummaryDto
                {
                    Type = "standard",
                    Title = "Pritam",
                    Description = "Name list",
                    Extract = "Pritam is a given name of Indian origin. Notable people with the name include:Pritam Chakraborty"
                }
            });

        var svc = new MusicApiService(streamingMock.Object, enrichMock.Object);

        // 1. Album prefers its own soundtrack summary and suppresses artist birth/active lifespan
        var albumSeed = new MusicApiTrack
        {
            Id = "album-jhms",
            Name = "Jab Harry Met Sejal (Original Motion Picture Soundtrack)",
            Artist = "Pritam",
            ResultType = "Album",
            TrackCount = 13,
            RecordLabel = "Sony Music India"
        };
        var albumBundle = await svc.GetDetailsBundleAsync(albumSeed, "IN");
        Assert.AreEqual("Jab Harry Met Sejal is the soundtrack to the 2017 film of the same name.", albumBundle.BioSummary);
        Assert.AreEqual("https://en.wikipedia.org/wiki/Jab_Harry_Met_Sejal_(soundtrack)", albumBundle.Item.ExternalUrls?.Wikipedia);
        Assert.AreEqual("India", albumBundle.CountryArea);
        Assert.IsNull(albumBundle.ActiveYears);

        // 2. When no album article exists, falls back via artist QID enwiki sitelink instead of bare name list
        enrichMock.Setup(e => e.GetReleaseGroupMetadataAsync(
                "No Wiki Album",
                "Pritam",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult());
        var fallbackAlbumSeed = new MusicApiTrack
        {
            Id = "album-no-wiki",
            Name = "No Wiki Album",
            Artist = "Pritam",
            ResultType = "Album",
            TrackCount = 6,
            RecordLabel = "Sony Music"
        };
        var fallbackAlbumBundle = await svc.GetDetailsBundleAsync(fallbackAlbumSeed, "IN");
        Assert.AreEqual("Pritam Chakraborty is an Indian music composer.", fallbackAlbumBundle.BioSummary);
        Assert.IsNull(fallbackAlbumBundle.ActiveYears);

        // 3. Even if no Wikidata sitelink exists and bare name returns a Name list, reject it cleanly to factual fallback
        enrichMock.Setup(e => e.GetArtistMetadataAsync("BareName", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MusicArtistMetadataResult { CountryArea = "India" });
        var nameListSeed = new MusicApiTrack
        {
            Id = "album-bare-name",
            Name = "Some Album",
            Artist = "BareName",
            ResultType = "Album",
            TrackCount = 8,
            RecordLabel = "Test Label"
        };
        var bareBundle = await svc.GetDetailsBundleAsync(nameListSeed, "IN");
        Assert.IsFalse((bareBundle.BioSummary ?? string.Empty).Contains("given name", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(bareBundle.BioSummary, "Contains 8 tracks.");

        // 4. Artist page preserves ActiveYears and resolves composer bio
        var artistSeed = new MusicApiTrack
        {
            Id = "artist-pritam",
            Name = "Pritam",
            Artist = "Pritam",
            ResultType = "Artist"
        };
        var artistBundle = await svc.GetDetailsBundleAsync(artistSeed, "IN");
        Assert.AreEqual("Pritam Chakraborty is an Indian music composer.", artistBundle.BioSummary);
        Assert.AreEqual("1971 - Present", artistBundle.ActiveYears);
    }
}
