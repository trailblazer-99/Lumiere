using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.Helpers
{
    public static class StreamingRouter
    {
        public static async Task<string?> ResolveTrailerOrSearchUrlAsync(
            ITmdbService tmdbService,
            int tmdbId,
            string mediaType,
            string fallbackQuery,
            string? knownTrailerUrl = null)
        {
            if (!string.IsNullOrWhiteSpace(knownTrailerUrl))
            {
                return knownTrailerUrl;
            }

            if (tmdbId > 0)
            {
                try
                {
                    string? officialUrl = await tmdbService.GetOfficialTrailerUrlAsync(tmdbId, mediaType);
                    if (!string.IsNullOrWhiteSpace(officialUrl))
                    {
                        return officialUrl;
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (!string.IsNullOrWhiteSpace(fallbackQuery))
            {
                return $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(fallbackQuery)}";
            }

            return null;
        }
        public static Uri? GetNativeUri(string webLink)
        {
            if (string.IsNullOrEmpty(webLink))
                return null;

            try
            {
                var uri = new Uri(webLink);
                var host = uri.Host.ToLower();

                if (host.Contains("netflix.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:title|watch)/(\d+)");
                    if (match.Success)
                    {
                        return new Uri($"netflix://title/{match.Groups[1].Value}");
                    }
                    var jbvMatch = Regex.Match(uri.Query, @"[?&]jbv=(\d+)", RegexOptions.IgnoreCase);
                    if (jbvMatch.Success)
                    {
                        return new Uri($"netflix://title/{jbvMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"netflix:search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("spotify.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:intl-[a-z]{2}/)?(track|album|artist|playlist|show|episode)/([a-zA-Z0-9]+)");
                    if (match.Success)
                    {
                        return new Uri($"spotify:{match.Groups[1].Value}:{match.Groups[2].Value}");
                    }

                    var matchSearch = Regex.Match(uri.AbsolutePath, @"/search/(.+)");
                    if (matchSearch.Success)
                    {
                        return new Uri($"spotify:search:{matchSearch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"spotify:search:{qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("disneyplus.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:video|play|movies|series|browse)/(?:[a-zA-Z0-9-]+/)?([a-zA-Z0-9-]+)");
                    if (match.Success)
                    {
                        return new Uri($"disneyplus://video/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"disneyplus://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("primevideo.com") || ((host.Contains("amazon.com") || host.Contains("amazon.")) && !host.Contains("music.amazon.")))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"(?:/detail/|/gp/video/detail/|/gp/product/|/dp/)/?([a-zA-Z0-9_.-]{8,64})");
                    if (match.Success)
                    {
                        var id = match.Groups[1].Value;
                        if (host.Contains("primevideo.com"))
                        {
                            return new Uri($"primevideo://watch?gti={id}");
                        }
                        else
                        {
                            return new Uri($"amazonvideo://watch?asin={id}");
                        }
                    }
                    else
                    {
                        // Parse query parameters as fallback
                        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                        var gti = query["gti"];
                        var asin = query["asin"];
                        if (!string.IsNullOrEmpty(gti))
                        {
                            return new Uri($"primevideo://watch?gti={gti}");
                        }
                        if (!string.IsNullOrEmpty(asin))
                        {
                            return new Uri($"amazonvideo://watch?asin={asin}");
                        }
                        var q = query["q"] ?? query["k"] ?? query["phrase"] ?? query["search_query"] ?? query["keywords"] ?? query["term"] ?? query["query"];
                        if (!string.IsNullOrEmpty(q))
                        {
                            return new Uri($"primevideo://search?q={Uri.EscapeDataString(q)}");
                        }
                    }
                }
                else if (host.Contains("hulu.com"))
                {
                    var matchWatch = Regex.Match(uri.AbsolutePath, @"/watch/([a-zA-Z0-9-]+)");
                    if (matchWatch.Success)
                    {
                        return new Uri($"hulu://w/{matchWatch.Groups[1].Value}");
                    }
                    var matchSeries = Regex.Match(uri.AbsolutePath, @"/(?:series|movie)/(?:[a-zA-Z0-9-]+-)?([a-zA-Z0-9-]+)");
                    if (matchSeries.Success)
                    {
                        return new Uri($"hulu://series/{matchSeries.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"hulu://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("max.com") || host.Contains("hbomax.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:movie|show|video|page)?/?([a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}|[a-zA-Z0-9]+)$");
                    if (match.Success && !uri.AbsolutePath.Contains("search"))
                    {
                        var id = match.Groups[1].Value;
                        if (host.Contains("hbomax"))
                            return new Uri($"hbomax://page/urn:hbo:page:{id}");
                        else
                            return new Uri($"max://page/{id}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"max://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("paramountplus.com"))
                {
                    var matchMovie = Regex.Match(uri.AbsolutePath, @"/movies/(?:video/|[^/]+/)?([a-zA-Z0-9]+)");
                    if (matchMovie.Success)
                    {
                        return new Uri($"paramountplus://movies/{matchMovie.Groups[1].Value}");
                    }
                    var matchShows = Regex.Match(uri.AbsolutePath, @"/shows/([a-zA-Z0-9_-]+)");
                    if (matchShows.Success)
                    {
                        return new Uri($"paramountplus://shows/{matchShows.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"paramountplus://search/?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("peacocktv.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/watch/(?:playback/vod|asset(?:/[^/]+)+)/([a-zA-Z0-9-]+)");
                    if (match.Success)
                    {
                        return new Uri($"peacock://watch/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"peacock://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("tubitv.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:movies|series|tv-shows)/([0-9]+)");
                    if (match.Success)
                    {
                        return new Uri($"tubitv://show/{match.Groups[1].Value}");
                    }
                    var searchMatch = Regex.Match(uri.AbsolutePath, @"/search/(.+)", RegexOptions.IgnoreCase);
                    if (searchMatch.Success)
                    {
                        return new Uri($"tubitv://search?q={searchMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("pluto.tv"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/on-demand/(?:movies|series)/[^/]+/([a-zA-Z0-9-]+)");
                    if (match.Success)
                    {
                        return new Uri($"plutotv://vod/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"plutotv://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("tv.apple.com"))
                {
                    if (webLink.Contains("/search", StringComparison.OrdinalIgnoreCase))
                    {
                        var qMatch = System.Text.RegularExpressions.Regex.Match(uri.Query, @"[?&]term=([^&]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (qMatch.Success)
                        {
                            // Route directly to the native Apple TV Windows app's internal search page
                            return new Uri($"videos://search?term={qMatch.Groups[1].Value}");
                        }
                        return uri;
                    }

                    // The Apple TV Windows app registers the custom protocol scheme 'videos://'
                    // Replaces https:// with videos:// so the app navigates directly to the designated title page
                    string cleanUrl = CleanFallbackUrl(webLink);
                    string nativeUrl = cleanUrl.Replace("https://", "videos://", StringComparison.OrdinalIgnoreCase)
                                               .Replace("http://", "videos://", StringComparison.OrdinalIgnoreCase);
                    return new Uri(nativeUrl);
                }
                else if (host.Contains("music.apple.com"))
                {
                    // The Apple Music Windows app registers the custom protocol scheme 'musics://'
                    string cleanUrl = CleanFallbackUrl(webLink);
                    string nativeUrl = cleanUrl.Replace("https://", "musics://", StringComparison.OrdinalIgnoreCase)
                                               .Replace("http://", "musics://", StringComparison.OrdinalIgnoreCase);
                    return new Uri(nativeUrl);
                }
                else if (host.Contains("itunes.apple.com"))
                {
                    string cleanUrl = CleanFallbackUrl(webLink);
                    if (cleanUrl.Contains("/movie/") || cleanUrl.Contains("/tv-season/"))
                    {
                        // Route to Apple TV Windows app
                        string nativeUrl = cleanUrl.Replace("https://", "videos://", StringComparison.OrdinalIgnoreCase)
                                                   .Replace("http://", "videos://", StringComparison.OrdinalIgnoreCase);
                        return new Uri(nativeUrl);
                    }
                    else
                    {
                        // The Apple Music/iTunes Windows app registers the custom protocol scheme 'itunes://'
                        string nativeUrl = cleanUrl.Replace("https://", "itunes://", StringComparison.OrdinalIgnoreCase)
                                                   .Replace("http://", "itunes://", StringComparison.OrdinalIgnoreCase);
                        return new Uri(nativeUrl);
                    }
                }
                else if (host.Contains("crunchyroll.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:[a-z]{2}(?:-[a-z]{2})?/)?(?:series|watch)/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase);
                    if (match.Success)
                    {
                        return new Uri($"crunchyroll://series/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"crunchyroll://search?q={qMatch.Groups[1].Value}");
                    }
                    var slug = uri.AbsolutePath.Trim('/').Split('/').LastOrDefault();
                    if (!string.IsNullOrEmpty(slug) && slug.Length > 2 && !slug.Equals("search", StringComparison.OrdinalIgnoreCase))
                    {
                        return new Uri($"crunchyroll://search?q={Uri.EscapeDataString(slug.Replace('-', ' '))}");
                    }
                }
                else if (host.Contains("vudu.com") || host.Contains("fandango.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:content|movies|watch)/[a-zA-Z0-9_-]+/([0-9]+)");
                    if (match.Success)
                    {
                        return new Uri($"vudu://watch/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&](?:searchString|q)=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"vudu://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("hotstar.com"))
                {
                    var qMatch = Regex.Match(uri.Query, @"[?&](?:q|search_query|searchQuery)=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"hotstar://search?q={qMatch.Groups[1].Value}");
                    }
                    var idMatch = Regex.Match(uri.AbsolutePath, @"(?:/in)?/(?:movies|shows|sports|watch)?(?:/[^/]+)?/(\d+)");
                    if (idMatch.Success)
                    {
                        return new Uri($"hotstar://content/{idMatch.Groups[1].Value}");
                    }
                    var rawIdMatch = Regex.Match(uri.AbsolutePath, @"/(\d{5,})");
                    if (rawIdMatch.Success)
                    {
                        return new Uri($"hotstar://content/{rawIdMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("jiocinema.com"))
                {
                    var searchMatch = Regex.Match(uri.AbsolutePath, @"/search/(.+)");
                    if (searchMatch.Success)
                    {
                        return new Uri($"jiocinema://search?q={searchMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"jiocinema://search?q={qMatch.Groups[1].Value}");
                    }
                    var idMatch = Regex.Match(uri.AbsolutePath, @"/(?:movies|tv-shows|tv|watch)?(?:/[^/]+)?/(\d+)");
                    if (idMatch.Success)
                    {
                        return new Uri($"jiocinema://content/{idMatch.Groups[1].Value}");
                    }
                    var rawIdMatch = Regex.Match(uri.AbsolutePath, @"/(\d{5,})");
                    if (rawIdMatch.Success)
                    {
                        return new Uri($"jiocinema://content/{rawIdMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("zee5.com"))
                {
                    var idMatch = Regex.Match(uri.AbsolutePath, @"/([0-9a-zA-Z-]+)$");
                    if (idMatch.Success && !uri.AbsolutePath.Contains("search"))
                    {
                        return new Uri($"zee5://content/{idMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"zee5://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("sonyliv.com"))
                {
                    var idMatch = Regex.Match(uri.AbsolutePath, @"/(\d{6,})");
                    if (idMatch.Success)
                    {
                        return new Uri($"sonyliv://watch/{idMatch.Groups[1].Value}");
                    }
                    var pathSearch = Regex.Match(uri.AbsolutePath, @"/search/(.+)", RegexOptions.IgnoreCase);
                    if (pathSearch.Success)
                    {
                        return new Uri($"sonyliv://search?q={pathSearch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"sonyliv://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (!host.Contains("music.youtube.com") && (host.Contains("youtube.com") || host.Contains("youtu.be")))
                {
                    if (host.Contains("youtu.be"))
                    {
                        var shortId = uri.AbsolutePath.Trim('/');
                        if (!string.IsNullOrEmpty(shortId) && shortId.Length >= 6)
                        {
                            return new Uri($"vnd.youtube://{shortId}");
                        }
                    }
                    var vMatch = Regex.Match(uri.Query, @"[?&]v=([^&]+)", RegexOptions.IgnoreCase);
                    if (vMatch.Success)
                    {
                        return new Uri($"vnd.youtube://{vMatch.Groups[1].Value}");
                    }
                    var embedOrShortsMatch = Regex.Match(uri.AbsolutePath, @"/(?:embed|shorts|v)/([a-zA-Z0-9_-]+)");
                    if (embedOrShortsMatch.Success)
                    {
                        return new Uri($"vnd.youtube://{embedOrShortsMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&](?:q|search_query)=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"vnd.youtube://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("discoveryplus.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:show|video)/([a-zA-Z0-9_-]+)");
                    if (match.Success)
                    {
                        return new Uri($"discoveryplus://show/{match.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"discoveryplus://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("bbc.co.uk") && uri.AbsolutePath.Contains("iplayer"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/episode/([a-zA-Z0-9]+)");
                    if (match.Success)
                    {
                        return new Uri($"bbc-iplayer://episode/{match.Groups[1].Value}");
                    }
                }
                else if (host.Contains("dazn.com"))
                {
                    return new Uri("dazn://");
                }
                else if (host.Contains("f1tv.formula1.com") || host.Contains("formula1.com"))
                {
                    return new Uri("f1tv://");
                }
                else if (host.Contains("tv.youtube.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/watch/([a-zA-Z0-9_-]+)");
                    if (match.Success)
                    {
                        return new Uri($"youtubetv://watch/{match.Groups[1].Value}");
                    }
                }
                else if (host.Contains("tidal.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(track|album|artist|video)/([0-9]+)", RegexOptions.IgnoreCase);
                    if (match.Success)
                    {
                        return new Uri($"tidal://{match.Groups[1].Value.ToLowerInvariant()}/{match.Groups[2].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"tidal://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("music.amazon."))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(?:albums|tracks|artists)/([a-zA-Z0-9_]+)");
                    if (match.Success)
                    {
                        return new Uri($"amzn-music://play?asin={match.Groups[1].Value}");
                    }
                    var searchMatch = Regex.Match(uri.AbsolutePath, @"/search/(.+)", RegexOptions.IgnoreCase);
                    if (searchMatch.Success)
                    {
                        return new Uri($"amznmp3://search?q={searchMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&](?:q|k|keywords|search_query)=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"amznmp3://search?q={qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("deezer.com"))
                {
                    var match = Regex.Match(uri.AbsolutePath, @"/(track|album|artist)/([0-9]+)");
                    if (match.Success)
                    {
                        return new Uri($"deezer://www.deezer.com/{match.Groups[1].Value}/{match.Groups[2].Value}");
                    }
                    var searchMatch = Regex.Match(uri.AbsolutePath, @"/search/(.+)", RegexOptions.IgnoreCase);
                    if (searchMatch.Success)
                    {
                        return new Uri($"deezer://search/{searchMatch.Groups[1].Value}");
                    }
                    var qMatch = Regex.Match(uri.Query, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success)
                    {
                        return new Uri($"deezer://search/{qMatch.Groups[1].Value}");
                    }
                }
                else if (host.Contains("soundcloud.com"))
                {
                    return new Uri($"soundcloud://{uri.AbsolutePath.Trim('/')}{uri.Query}");
                }
                else if (host.Contains("plex.tv"))
                {
                    return new Uri("plex://");
                }

                return uri;
            }
            catch
            {
                return null;
            }
        }

        public static string CleanFallbackUrl(string webLink)
        {
            if (string.IsNullOrEmpty(webLink))
                return webLink;

            try
            {
                // If a native protocol URI was passed in, convert known ones to https:// for the fallback web URL
                if (webLink.StartsWith("videos://", StringComparison.OrdinalIgnoreCase))
                    webLink = "https://" + webLink.Substring(9);
                else if (webLink.StartsWith("musics://", StringComparison.OrdinalIgnoreCase))
                    webLink = "https://" + webLink.Substring(9);
                else if (webLink.StartsWith("itunes://", StringComparison.OrdinalIgnoreCase))
                    webLink = "https://" + webLink.Substring(9);
                else if (webLink.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = webLink.Split(':');
                    if (parts.Length >= 3 && !parts[1].Equals("search", StringComparison.OrdinalIgnoreCase))
                    {
                        webLink = $"https://open.spotify.com/{parts[1]}/{parts[2]}";
                    }
                    else if (parts.Length >= 3 && parts[1].Equals("search", StringComparison.OrdinalIgnoreCase))
                    {
                        webLink = $"https://open.spotify.com/search/{parts[2]}";
                    }
                }

                var uri = new Uri(webLink);
                var host = uri.Host.ToLower();

                if (host.Contains("tv.apple.com") || host.Contains("music.apple.com") || host.Contains("itunes.apple.com"))
                {
                    if (!string.IsNullOrEmpty(uri.Query) && !uri.AbsolutePath.Contains("/search", StringComparison.OrdinalIgnoreCase))
                    {
                        if (uri.Query.Contains("action=play", StringComparison.OrdinalIgnoreCase))
                            return uri.GetLeftPart(UriPartial.Path) + "?action=play";
                        else if (host.Contains("tv.apple.com"))
                            return uri.GetLeftPart(UriPartial.Path) + "?ctx_brand=tvs.sbd.4000";
                        else if (host.Contains("music.apple.com"))
                        {
                            var trackMatch = Regex.Match(uri.Query, @"[?&]i=([^&]+)", RegexOptions.IgnoreCase);
                            if (trackMatch.Success)
                            {
                                return uri.GetLeftPart(UriPartial.Path) + $"?i={trackMatch.Groups[1].Value}";
                            }
                            return uri.GetLeftPart(UriPartial.Path);
                        }
                        else
                            return uri.GetLeftPart(UriPartial.Path);
                    }
                    else if (host.Contains("tv.apple.com") && !uri.AbsolutePath.Contains("/search", StringComparison.OrdinalIgnoreCase))
                    {
                        return uri.GetLeftPart(UriPartial.Path);
                    }
                }

                else if (host.Contains("spotify.com") && !uri.AbsolutePath.Contains("/search", StringComparison.OrdinalIgnoreCase))
                {
                    return SpotifyDeepLinkHelper.CleanSpotifyUrl(webLink);
                }

                return webLink;
            }
            catch
            {
                return webLink;
            }
        }

        internal static bool ShouldLaunchNativeUri(Uri? nativeUri, string? fallbackCleanUrl)
        {
            if (nativeUri == null ||
                string.Equals(nativeUri.ToString(), fallbackCleanUrl, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (nativeUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                nativeUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (nativeUri.Scheme.Equals("spotify", StringComparison.OrdinalIgnoreCase) &&
                nativeUri.OriginalString.Contains(":search:", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Windows Apple TV app ('videos://') displays "No content available" for iOS-style
            // 'videos://search?term=...' routes and legacy 'itunes.apple.com/id...' URLs;
            // only launch native 'videos://' for verified canonical tv.apple.com 'umc.cmc.' items.
            if (nativeUri.Scheme.Equals("videos", StringComparison.OrdinalIgnoreCase))
            {
                string raw = nativeUri.AbsoluteUri;
                return raw.Contains("tv.apple.com/", StringComparison.OrdinalIgnoreCase) &&
                       raw.Contains("umc.cmc.", StringComparison.OrdinalIgnoreCase);
            }

            return true;
        }

        public static async System.Threading.Tasks.Task LaunchStreamUriAsync(Uri? nativeUri, string fallbackCleanUrl)
        {
            bool allowNativeLaunch = ShouldLaunchNativeUri(nativeUri, fallbackCleanUrl);
            bool isAppleTvNative = allowNativeLaunch &&
                                   nativeUri != null &&
                                   nativeUri.Scheme.Equals("videos", StringComparison.OrdinalIgnoreCase);

            if (isAppleTvNative)
            {
                try
                {
                    LumiereMediaPlayer.Services.AppleTvLifecycleService.Instance.NotifyAppleTvLaunched();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[StreamingRouter] Failed to notify Apple TV lifecycle: {ex.Message}");
                }
            }

            if ((nativeUri != null && nativeUri.Scheme.Equals("videos", StringComparison.OrdinalIgnoreCase) && nativeUri.Query.Contains("term=", StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(fallbackCleanUrl) && fallbackCleanUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) && fallbackCleanUrl.Contains("/search", StringComparison.OrdinalIgnoreCase)))
            {
                string rawTerm = "";
                if (nativeUri != null && nativeUri.Query.Contains("term=", StringComparison.OrdinalIgnoreCase))
                {
                    var qMatch = Regex.Match(nativeUri.Query, @"[?&]term=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success) rawTerm = qMatch.Groups[1].Value;
                }
                else if (!string.IsNullOrEmpty(fallbackCleanUrl))
                {
                    var qMatch = Regex.Match(fallbackCleanUrl, @"[?&]term=([^&]+)", RegexOptions.IgnoreCase);
                    if (qMatch.Success) rawTerm = qMatch.Groups[1].Value;
                }

                if (!string.IsNullOrEmpty(rawTerm))
                {
                    try
                    {
                        string unescaped = Uri.UnescapeDataString(rawTerm);
                        var regionMatch = !string.IsNullOrEmpty(fallbackCleanUrl)
                            ? Regex.Match(fallbackCleanUrl, @"tv\.apple\.com/([a-z]{2})/search", RegexOptions.IgnoreCase)
                            : Match.Empty;
                        string targetRegion = regionMatch.Success
                            ? regionMatch.Groups[1].Value.ToLowerInvariant()
                            : AppleTvDeepLinkHelper.GetCurrentRegion();
                        string canonicalUrl = await AppleTvDeepLinkHelper.ResolveAppleTvUrlAsync(unescaped, "tvShow", null, targetRegion);
                        if (!string.IsNullOrEmpty(canonicalUrl) && !canonicalUrl.Contains("/search", StringComparison.OrdinalIgnoreCase))
                        {
                            nativeUri = GetNativeUri(canonicalUrl);
                            fallbackCleanUrl = canonicalUrl;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[StreamingRouter] Apple TV API resolve failed: {ex.Message}");
                    }
                }
            }

            allowNativeLaunch = ShouldLaunchNativeUri(nativeUri, fallbackCleanUrl);

            if (TryResolveInAppWebViewRoute(nativeUri, fallbackCleanUrl, out string inAppPageKey, out string inAppWebUrl) &&
                App.MainWindowInstance != null)
            {
                try
                {
                    if (inAppPageKey == PageKeys.StreamYouTube)
                    {
                        App.MainWindowInstance.NavigateToYouTube(inAppWebUrl);
                        return;
                    }
                    if (inAppPageKey == PageKeys.StreamNetflix)
                    {
                        App.MainWindowInstance.NavigateToNetflix(inAppWebUrl);
                        return;
                    }
                    if (inAppPageKey == PageKeys.StreamPrimeVideo)
                    {
                        App.MainWindowInstance.NavigateToPrimeVideo(inAppWebUrl);
                        return;
                    }
                    if (inAppPageKey == PageKeys.StreamTwitch)
                    {
                        App.MainWindowInstance.NavigateToTwitch(inAppWebUrl);
                        return;
                    }
                }
                catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
            }

            bool launched = false;
            if (allowNativeLaunch && nativeUri != null)
            {
                try
                {
                    var support = await Windows.System.Launcher.QueryUriSupportAsync(nativeUri, Windows.System.LaunchQuerySupportType.Uri);
                    if (support == Windows.System.LaunchQuerySupportStatus.Available)
                    {
                        launched = await Windows.System.Launcher.LaunchUriAsync(nativeUri);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[StreamingRouter] QueryUriSupportAsync failed: {ex.Message}");
                }
            }

            if (!launched && !string.IsNullOrEmpty(fallbackCleanUrl))
            {
                try
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(fallbackCleanUrl));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[StreamingRouter] Fallback HTTPS launch failed: {ex.Message}");
                }
            }
        }

        internal static bool IsPrimeVideoWebHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string lower = host.Trim().ToLowerInvariant();
            if (lower.Equals("primevideo.com", StringComparison.Ordinal) ||
                lower.EndsWith(".primevideo.com", StringComparison.Ordinal))
            {
                return true;
            }

            if (lower.StartsWith("music.amazon.", StringComparison.Ordinal) ||
                lower.Contains(".music.amazon.", StringComparison.Ordinal))
            {
                return false;
            }

            return Regex.IsMatch(lower, @"^(?:[a-z0-9-]+\.)*amazon\.(?:com|co\.[a-z]{2}|com\.[a-z]{2}|[a-z]{2,3})$", RegexOptions.CultureInvariant);
        }

        internal static bool TryResolveInAppWebViewRoute(
            Uri? nativeUri,
            string fallbackCleanUrl,
            out string targetPageKey,
            out string targetWebUrl)
        {
            targetPageKey = string.Empty;
            targetWebUrl = string.Empty;

            if (!string.IsNullOrWhiteSpace(fallbackCleanUrl) &&
                Uri.TryCreate(fallbackCleanUrl.Trim(), UriKind.Absolute, out var webUri) &&
                (string.Equals(webUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(webUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
            {
                string host = webUri.Host;
                if (!host.Contains("music.youtube.com", StringComparison.OrdinalIgnoreCase) &&
                    (host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                     host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
                     host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)))
                {
                    targetPageKey = PageKeys.StreamYouTube;
                    targetWebUrl = webUri.ToString();
                    return true;
                }

                if (host.Equals("netflix.com", StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith(".netflix.com", StringComparison.OrdinalIgnoreCase))
                {
                    targetPageKey = PageKeys.StreamNetflix;
                    targetWebUrl = EnsureHttpsUrl(webUri);
                    return true;
                }

                if (IsPrimeVideoWebHost(host))
                {
                    targetPageKey = PageKeys.StreamPrimeVideo;
                    targetWebUrl = EnsureHttpsUrl(webUri);
                    return true;
                }

                if (TwitchUrlHelper.IsTwitchHost(host))
                {
                    targetPageKey = PageKeys.StreamTwitch;
                    targetWebUrl = EnsureHttpsUrl(webUri);
                    return true;
                }
            }

            if (nativeUri != null)
            {
                string scheme = nativeUri.Scheme.ToLowerInvariant();
                if (scheme == "netflix")
                {
                    targetPageKey = PageKeys.StreamNetflix;
                    targetWebUrl = ReconstructNetflixWebUrl(nativeUri);
                    return true;
                }

                if (scheme == "primevideo" || scheme == "amazonvideo")
                {
                    targetPageKey = PageKeys.StreamPrimeVideo;
                    targetWebUrl = ReconstructPrimeVideoWebUrl(nativeUri, scheme);
                    return true;
                }
            }

            return false;
        }

        private static string EnsureHttpsUrl(Uri uri)
        {
            if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                var builder = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 };
                return builder.Uri.ToString();
            }
            return uri.ToString();
        }

        private static string ReconstructNetflixWebUrl(Uri nativeUri)
        {
            string raw = nativeUri.ToString();
            var titleMatch = Regex.Match(raw, @"title/(\d+)", RegexOptions.IgnoreCase);
            if (titleMatch.Success)
            {
                return $"https://www.netflix.com/title/{titleMatch.Groups[1].Value}";
            }
            var qMatch = Regex.Match(raw, @"[?&]q=([^&]+)", RegexOptions.IgnoreCase);
            if (qMatch.Success)
            {
                return $"https://www.netflix.com/search?q={qMatch.Groups[1].Value}";
            }
            return "https://www.netflix.com";
        }

        private static string ReconstructPrimeVideoWebUrl(Uri nativeUri, string scheme)
        {
            var query = System.Web.HttpUtility.ParseQueryString(nativeUri.Query);
            string? gti = query["gti"];
            if (!string.IsNullOrWhiteSpace(gti))
            {
                return $"https://www.primevideo.com/detail/{Uri.EscapeDataString(gti)}";
            }
            string? asin = query["asin"];
            if (!string.IsNullOrWhiteSpace(asin))
            {
                return $"https://www.amazon.com/gp/video/detail/{Uri.EscapeDataString(asin)}";
            }
            string? q = query["q"];
            if (!string.IsNullOrWhiteSpace(q))
            {
                return $"https://www.primevideo.com/search/ref=atv_sr_sug_?phrase={Uri.EscapeDataString(q)}";
            }
            return scheme == "amazonvideo" ? "https://www.amazon.com/gp/video" : "https://www.primevideo.com";
        }
    }
}

