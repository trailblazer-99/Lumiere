using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Helpers
{
    public static class SpotifyDeepLinkHelper
    {
        private static HttpClient _httpClient => Services.Networking.SharedHttpClients.Resolve("LumiereDeepLink", TimeSpan.FromSeconds(5));

        private const int MaxDynamicCacheEntries = 300;
        private static readonly ConcurrentDictionary<string, ((Uri? NativeUri, string WebUrl) Value, long TickMs)> _dynamicCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly IDisposable _trimToken = MemoryTrimHelper.RegisterTrimAction(
            "SpotifyDeepLinkHelper.Cache",
            tier =>
            {
                if (tier >= MemoryTrimTier.Deep) ClearDynamicCache();
                else if (tier == MemoryTrimTier.Normal) PruneOldest(MaxDynamicCacheEntries / 2);
            });

        private static void PruneOldest(int targetCount)
        {
            if (_dynamicCache.Count <= targetCount) return;
            var toRemove = _dynamicCache
                .OrderBy(kvp => kvp.Value.TickMs)
                .Take(_dynamicCache.Count - targetCount)
                .Select(kvp => kvp.Key)
                .ToList();
            for (int i = 0; i < toRemove.Count; i++)
            {
                _dynamicCache.TryRemove(toRemove[i], out _);
            }
        }

        private static void CacheDynamic(string key, (Uri? NativeUri, string WebUrl) result)
        {
            _ = _trimToken;
            if (result.NativeUri == null ||
                result.NativeUri.ToString().Contains(":search:", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (_dynamicCache.Count >= MaxDynamicCacheEntries)
            {
                PruneOldest(MaxDynamicCacheEntries - 50);
            }
            _dynamicCache[key] = (result, Environment.TickCount64);
        }

        internal static bool IsDynamicCached(string key) => _dynamicCache.ContainsKey(key);
        internal static void ClearDynamicCache() => _dynamicCache.Clear();

        private const string MusicBrainzUserAgent = "LumiereMediaPlayer/1.0 (+https://github.com/trailblazer-99/Lumiere)";
        private static readonly SemaphoreSlim _mbThrottleLock = new(1, 1);
        private static DateTime _lastMusicBrainzRequestUtc = DateTime.MinValue;

        // Spotify Client Credentials cached token
        private static string? _cachedAccessToken;
        private static DateTime _tokenExpiresAt = DateTime.MinValue;
        private static readonly SemaphoreSlim _tokenLock = new(1, 1);

        // Pre-indexed database of verified canonical Spotify paths (verified via Spotify oEmbed / MusicBrainz / Wikidata)
        private static readonly Dictionary<string, string> _canonicalDatabase = new(StringComparer.OrdinalIgnoreCase)
        {
            // === VERIFIED TRACKS (keyed with artist so same-title tracks by other artists never collide) ===
            ["Birds of a Feather Billie Eilish"] = "track/6dOtVTDdiauQNBQEDOtlAB",
            ["Birds of Feather Billie Eilish"] = "track/6dOtVTDdiauQNBQEDOtlAB",
            ["BIRDS OF A FEATHER Billie Eilish"] = "track/6dOtVTDdiauQNBQEDOtlAB",
            ["Flowers Miley Cyrus"] = "track/4DHcnVTT87F0zZhRPYmZ3B",
            ["Good Luck, Babe! Chappell Roan"] = "track/0WbMK4wrZ1wFSty9F7FCgu",
            ["Good Luck Babe Chappell Roan"] = "track/0WbMK4wrZ1wFSty9F7FCgu",
            ["Die With A Smile Lady Gaga Bruno Mars"] = "track/2plbrEY59IikOBgBGLjaoe",
            ["Die With A Smile Lady Gaga"] = "track/2plbrEY59IikOBgBGLjaoe",
            ["Blinding Lights The Weeknd"] = "track/00uqj8HXl0hWr3tnxC0NZ5",
            ["Shape of You Ed Sheeran"] = "track/7qiZfU4dY1lWllzX7mPBI3",
            ["As It Was Harry Styles"] = "track/4LRPiXqCikLlN15c3yImP7",
            ["Bohemian Rhapsody Queen"] = "track/7tFiyTwD0nx5a1eklYtX2J",
            ["Watermelon Sugar Harry Styles"] = "track/6UelLqGlWMcVH1E5c4H7lY",
            ["Save Your Tears The Weeknd"] = "track/5QO79kh1waicV47BqGRL3g",
            ["Levitating Dua Lipa"] = "track/463CkQjx2Zk1yXoBuierM9",
            ["Don't Start Now Dua Lipa"] = "track/3PfIrDoz19wz7qK7tYeu62",
            ["Dance Monkey Tones And I"] = "track/2XU0oxnq2qxCpomAAuJY8K",
            ["God's Plan Drake"] = "track/6DCZcSspjsKoFjzjrWoCdn",
            ["Circles Post Malone"] = "track/21jGcNKet2qwijlDFuPiPb",
            ["Closer The Chainsmokers"] = "track/7BKLCZ1jbUBVqRi2FVlTVw",
            ["Counting Stars OneRepublic"] = "track/2tpWsVSb9UEmDRxAl1zhX1",
            ["Shallow Lady Gaga Bradley Cooper"] = "track/2VxeLyX666F8uXCJ0dZF8B",
            ["Sweater Weather The Neighbourhood"] = "track/2QjOHCTQ1Jl3zawyYOpxh6",
            ["Hotel California Eagles"] = "track/40riOy7x9W7GXjyGp4pjAv",

            // === VERIFIED ARTISTS ===
            ["Billie Eilish"] = "artist/6qqNVTkY8uBg9cP3Jd7DAH",
            ["Sabrina Carpenter"] = "artist/74KM79TiuVKeVCqs8QtB0B",
            ["Taylor Swift"] = "artist/06HL4z0CvFAxyc27GXpf02",
            ["The Weeknd"] = "artist/1Xyo4u8uXC1ZmMpatF05PJ",
            ["Ed Sheeran"] = "artist/6eUKZXaKkcviH0Ku9w2n3V",
            ["Drake"] = "artist/3TVXtAsR1Inumwj472S9r4",
            ["Post Malone"] = "artist/246dkjvS1zLTtiykXe5h60",
            ["Justin Bieber"] = "artist/1uNFoZAHBGtllmzznpCI3s",
            ["Dua Lipa"] = "artist/6M2wZ9GZgrQXHCFfjv46we",
            ["Bruno Mars"] = "artist/0du5cEVh5yTK9QJze8zA0C",
            ["Imagine Dragons"] = "artist/53XhwfbYqKCa1cC15pYq2q",
            ["Queen"] = "artist/1dfeR4HaWDbWqFHLkxsg1d",
            ["Harry Styles"] = "artist/6KImCVD70vtIoJWnq6nGn3",
            ["Adele"] = "artist/4dpARuHxo51G3z768sgnrY",
            ["Kendrick Lamar"] = "artist/2YZyLoL8N0Wb9xBt1NhZWg",
            ["Travis Scott"] = "artist/0Y5tJX1MQlPlqiwlOH1tJY",
            ["Kanye West"] = "artist/5K4W6rqBFWDnAN6FQUkS6x",
            ["Bad Bunny"] = "artist/4q3ewBCX7sLwd24euuV69X",
            ["Olivia Rodrigo"] = "artist/1McMsnEElThX1knmY4oliG",
            ["Morgan Wallen"] = "artist/4oUHIQIBe0LHzYfvXNW4QM",
            ["Beyoncé"] = "artist/6vWDO969PvNqNYHIOW5v0m",
            ["Charli xcx"] = "artist/25uiPmTg16RbhZWAqwLBy5",
            ["Daft Punk"] = "artist/4tZwfgrHOc3mvqYlEYSvVi",
            ["BTS"] = "artist/3Nrfpe0tUJi4K4DXYWgMUX",
            ["Maroon 5"] = "artist/04gDigrS5kc9YWfZHwBETP",
            ["SZA"] = "artist/7tYKF4w9nC0nq9CsPZTHyP",
            ["Lana Del Rey"] = "artist/00FQb4jTyendYWaN8pK0wa",
            ["Katy Perry"] = "artist/6jJ0s89eD6GaHleKKya26X",
            ["Nirvana"] = "artist/6olE6TJLqED3rqDCT0FyPh",
            ["Pink Floyd"] = "artist/0k17h0D3J5VfsdmQ1iZtE9",
            ["Linkin Park"] = "artist/6XyY86QOPPrYVGvF9ch6wz",

            // === VERIFIED ALBUMS ===
            ["GNX Kendrick Lamar"] = "album/0hvT3yIEysuuvkK73vgdcW",
            ["After Hours The Weeknd"] = "album/1wSmi4DMuPu5fG7xtyspT2",
            ["Midnights Taylor Swift"] = "album/151w1FgRZfnKZA9FEcg9Z3",
            ["Abbey Road The Beatles"] = "album/0ETFjACtuP2ADo6LFhL6HN",
            ["Starboy The Weeknd"] = "album/2ODvWsOgouMbaA5xf0RkJe",

            // === VERIFIED PLAYLISTS ===
            ["Today's Top Hits"] = "playlist/37i9dQZF1DXcBWIGoYBM5M",
            ["Top 50 - Global"] = "playlist/37i9dQZEVXbMDoHDwVN2tF",
            ["Top 50 - USA"] = "playlist/37i9dQZEVXbLRQDuF5jeBp",
            ["Mega Hit Mix"] = "playlist/37i9dQZF1DXbYM3nMM0oPk",
            ["All Out 2010s"] = "playlist/37i9dQZF1DX5Ejj0EkURtP",
            ["All Out 2000s"] = "playlist/37i9dQZF1DX4o1oenSJRJd",
            ["All Out 80s"] = "playlist/37i9dQZF1DX4UtSsGT1Sbe",
            ["Rock Classics"] = "playlist/37i9dQZF1DWXRqgorJj26U",
            ["Peaceful Piano"] = "playlist/37i9dQZF1DX4sWSpwq3LiO",
            ["RapCaviar"] = "playlist/37i9dQZF1DX0XUsuxWHRQd",
            ["Viva Latino"] = "playlist/37i9dQZF1DX10zKzsJ2jva",
            ["Pop Rising"] = "playlist/37i9dQZF1DWUa8ZRTfalHk",
            ["Beast Mode"] = "playlist/37i9dQZF1DX76Wlfdnj7AP",
            ["Deep Focus"] = "playlist/37i9dQZF1DWZeKCadgRdKQ"
        };

        static SpotifyDeepLinkHelper()
        {
            if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                _httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", MusicBrainzUserAgent);
            }
        }

        private static string NormalizeMatchString(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            string cleaned = Regex.Replace(s, @"\s*[\(\[][^\)\]]*[\)\]]", " ");
            cleaned = Regex.Replace(cleaned, @"[^\p{L}\p{N}\s]", " ");
            cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim().ToLowerInvariant();
            return cleaned;
        }

        private static string StripMinorWords(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var filtered = new List<string>(words.Length);
            foreach (var w in words)
            {
                if (w != "a" && w != "an" && w != "the" && w != "of")
                {
                    filtered.Add(w);
                }
            }
            return string.Join(" ", filtered);
        }

        /// <summary>
        /// Cleans tracking query parameters from Spotify URLs.
        /// </summary>
        public static string CleanSpotifyUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;
            try
            {
                var uri = new Uri(url);
                if (uri.Host.Contains("spotify.com", StringComparison.OrdinalIgnoreCase))
                {
                    return uri.GetLeftPart(UriPartial.Path);
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return url;
        }

        /// <summary>
        /// Checks the pre-indexed database for verified canonical paths.
        /// For tracks and albums, enforces artist consistency when an artist is supplied so
        /// same-title works by unrelated artists never resolve to the wrong entity.
        /// </summary>
        public static string? GetKnownCanonicalPath(string title, string type = "track", string? artist = null)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            string cleanTitle = title.Trim();
            string cleanArtist = (artist ?? string.Empty).Split(',', '&')[0].Trim();
            bool isTrackOrAlbum = type.Equals("track", StringComparison.OrdinalIgnoreCase) ||
                                  type.Equals("album", StringComparison.OrdinalIgnoreCase);

            // Check title + artist combined
            if (!string.IsNullOrEmpty(cleanArtist))
            {
                string combined = $"{cleanTitle} {cleanArtist}";
                if (_canonicalDatabase.TryGetValue(combined, out var matchCombined) &&
                    matchCombined.StartsWith(type + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return matchCombined;
                }
            }

            // Direct key lookup for artists/playlists or artistless track/album lookups
            if (!isTrackOrAlbum || string.IsNullOrEmpty(cleanArtist))
            {
                if (_canonicalDatabase.TryGetValue(cleanTitle, out var matchTitle) &&
                    matchTitle.StartsWith(type + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return matchTitle;
                }
            }

            if (type.Equals("artist", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(cleanArtist))
            {
                if (_canonicalDatabase.TryGetValue(cleanArtist, out var matchArtist) &&
                    matchArtist.StartsWith("artist/", StringComparison.OrdinalIgnoreCase))
                {
                    return matchArtist;
                }
            }

            // Normalized token matching
            string normTitle = NormalizeMatchString(cleanTitle);
            string strippedTitle = StripMinorWords(normTitle);
            string normArtist = NormalizeMatchString(cleanArtist);
            string strippedArtist = StripMinorWords(normArtist);

            if (string.IsNullOrEmpty(normTitle)) return null;

            foreach (var kvp in _canonicalDatabase)
            {
                if (!kvp.Value.StartsWith(type + "/", StringComparison.OrdinalIgnoreCase)) continue;

                string dbNorm = NormalizeMatchString(kvp.Key);
                string dbStripped = StripMinorWords(dbNorm);

                if (isTrackOrAlbum)
                {
                    if (!string.IsNullOrEmpty(normArtist))
                    {
                        bool titleMatches = dbNorm.StartsWith(normTitle + " ", StringComparison.Ordinal) ||
                                            (!string.IsNullOrEmpty(strippedTitle) && dbStripped.StartsWith(strippedTitle + " ", StringComparison.Ordinal));
                        bool artistMatches = dbNorm.Contains(normArtist, StringComparison.Ordinal) ||
                                             (!string.IsNullOrEmpty(strippedArtist) && dbStripped.Contains(strippedArtist, StringComparison.Ordinal));
                        if (titleMatches && artistMatches)
                        {
                            return kvp.Value;
                        }
                    }
                    else
                    {
                        if (dbNorm == normTitle ||
                            dbNorm.StartsWith(normTitle + " ", StringComparison.Ordinal) ||
                            (!string.IsNullOrEmpty(strippedTitle) && (dbStripped == strippedTitle || dbStripped.StartsWith(strippedTitle + " ", StringComparison.Ordinal))))
                        {
                            return kvp.Value;
                        }
                    }
                }
                else
                {
                    if (normTitle == dbNorm ||
                        (!string.IsNullOrEmpty(strippedTitle) && strippedTitle == dbStripped))
                    {
                        return kvp.Value;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Resolves a true Spotify deep link (native URI and web URL) for any track, album, artist, or playlist.
        /// Guaranteed not to fall back to a generic search page when a true entity can be identified.
        /// </summary>
        public static async Task<(Uri? NativeUri, string WebUrl)> ResolveSpotifyDeepLinkAsync(
            string title,
            string type = "track",
            string? artist = null,
            string? album = null,
            string? currentUrl = null,
            string? isrc = null,
            CancellationToken cancellationToken = default)
        {
            string cleanTitle = title?.Trim() ?? "";
            string cleanArtist = artist?.Trim() ?? "";
            string cleanType = NormalizeType(type);
            string cleanIsrc = isrc?.Trim() ?? "";

            // 1. If currentUrl already has a valid canonical Spotify path matching cleanType, strip tracking and return directly
            if (!string.IsNullOrWhiteSpace(currentUrl))
            {
                var directMatch = Regex.Match(currentUrl, @"open\.spotify\.com/(?:intl-[a-z]{2}/)?(track|album|artist|playlist)/([a-zA-Z0-9]+)", RegexOptions.IgnoreCase);
                if (directMatch.Success &&
                    string.Equals(directMatch.Groups[1].Value, cleanType, StringComparison.OrdinalIgnoreCase))
                {
                    string entityType = directMatch.Groups[1].Value.ToLowerInvariant();
                    string entityId = directMatch.Groups[2].Value;
                    string canonicalWeb = $"https://open.spotify.com/{entityType}/{entityId}";
                    var nativeUri = new Uri($"spotify:{entityType}:{entityId}");
                    return (nativeUri, canonicalWeb);
                }

                if (currentUrl.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase) && !currentUrl.Contains(":search:", StringComparison.OrdinalIgnoreCase))
                {
                    var nativeMatch = Regex.Match(currentUrl, @"spotify:(track|album|artist|playlist):([a-zA-Z0-9]+)", RegexOptions.IgnoreCase);
                    if (nativeMatch.Success &&
                        string.Equals(nativeMatch.Groups[1].Value, cleanType, StringComparison.OrdinalIgnoreCase))
                    {
                        string entityType = nativeMatch.Groups[1].Value.ToLowerInvariant();
                        string entityId = nativeMatch.Groups[2].Value;
                        return (new Uri(currentUrl), $"https://open.spotify.com/{entityType}/{entityId}");
                    }
                }
            }

            // 2. Check pre-indexed canonical database (0 ms instant response)
            string? knownPath = GetKnownCanonicalPath(cleanTitle, cleanType, cleanArtist);
            if (!string.IsNullOrEmpty(knownPath))
            {
                string canonicalWeb = $"https://open.spotify.com/{knownPath}";
                string nativeProtocol = $"spotify:{knownPath.Replace('/', ':')}";
                return (new Uri(nativeProtocol), canonicalWeb);
            }

            // 3. Check dynamic in-memory cache
            string cacheKey = string.IsNullOrEmpty(cleanIsrc)
                ? $"{cleanType}:{cleanTitle}:{cleanArtist}"
                : $"{cleanType}:{cleanTitle}:{cleanArtist}:{cleanIsrc}";
            if (_dynamicCache.TryGetValue(cacheKey, out var cached))
            {
                return cached.Value;
            }

            // 4. Try official Spotify Web API via LumiereProxy (or local credentials fallback when proxy disabled)
            var spotifyApiResult = await TryResolveViaSpotifyApiAsync(cleanTitle, cleanType, cleanArtist, cleanIsrc, cancellationToken);
            if (spotifyApiResult.NativeUri != null)
            {
                CacheDynamic(cacheKey, spotifyApiResult);
                return spotifyApiResult;
            }

            // 5. Try MusicBrainz (ISRC-first + strict score) & Wikidata Open API resolution (100% free, no key required)
            try
            {
                var mbResult = await TryResolveViaMusicBrainzAsync(cleanTitle, cleanType, cleanArtist, album, cleanIsrc, cancellationToken);
                if (mbResult.NativeUri != null)
                {
                    CacheDynamic(cacheKey, mbResult);
                    return mbResult;
                }

                var wdResult = await TryResolveViaWikidataAsync(cleanTitle, cleanType, cleanArtist, cancellationToken);
                if (wdResult.NativeUri != null)
                {
                    CacheDynamic(cacheKey, wdResult);
                    return wdResult;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (null, string.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SpotifyDeepLinkHelper] Open API lookup failed: {ex.Message}");
            }

            // 6. Safe fallback with explicit search query (not cached so transient failures can retry cleanly)
            string query = string.IsNullOrWhiteSpace(cleanArtist) ? cleanTitle : $"{cleanTitle} {cleanArtist}";
            string encoded = Uri.EscapeDataString(query);
            var fallbackNative = new Uri($"spotify:search:{encoded}");
            string fallbackWeb = $"https://open.spotify.com/search/{encoded}";
            return (fallbackNative, fallbackWeb);
        }

        public static async Task<string> ResolveSpotifyUrlAsync(string query, string type = "track")
        {
            var (_, webUrl) = await ResolveSpotifyDeepLinkAsync(query, type);
            return webUrl;
        }

        private static string NormalizeType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return "track";
            string lower = type.Trim().ToLowerInvariant();
            return lower switch
            {
                "songs" or "song" or "track" or "tracks" => "track",
                "albums" or "album" => "album",
                "artists" or "artist" => "artist",
                "playlists" or "playlist" => "playlist",
                _ => "track"
            };
        }

        #region Spotify Web API Resolver

        private static async Task<string?> GetSpotifyAccessTokenAsync()
        {
            var config = ConfigService.Config;
            string? clientId = config.SpotifyClientId ?? Environment.GetEnvironmentVariable("SPOTIFY_CLIENT_ID");
            string? clientSecret = config.SpotifyClientSecret ?? Environment.GetEnvironmentVariable("SPOTIFY_CLIENT_SECRET");

            if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(clientSecret))
            {
                return null;
            }

            if (!string.IsNullOrEmpty(_cachedAccessToken) && DateTime.UtcNow < _tokenExpiresAt)
            {
                return _cachedAccessToken;
            }

            await _tokenLock.WaitAsync();
            try
            {
                if (!string.IsNullOrEmpty(_cachedAccessToken) && DateTime.UtcNow < _tokenExpiresAt)
                {
                    return _cachedAccessToken;
                }

                using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token");
                req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = clientId,
                    ["client_secret"] = clientSecret
                });

                using var resp = await _httpClient.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("access_token", out var tokenProp))
                    {
                        _cachedAccessToken = tokenProp.GetString();
                        int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expProp) ? expProp.GetInt32() : 3600;
                        _tokenExpiresAt = DateTime.UtcNow.AddSeconds(expiresIn - 60);
                        return _cachedAccessToken;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SpotifyDeepLinkHelper] Token request failed: {ex.Message}");
            }
            finally
            {
                _tokenLock.Release();
            }

            return null;
        }

        private static async Task<(Uri? NativeUri, string WebUrl)> TryResolveViaSpotifyApiAsync(
            string title,
            string type,
            string? artist,
            string? isrc,
            CancellationToken cancellationToken)
        {
            var config = ConfigService.Config;
            bool canUseProxy = config.UseProxy && !string.IsNullOrWhiteSpace(config.ProxyBaseUrl);

            string primaryArtist = ExtractPrimaryArtistForQuery(artist);
            string strippedTitle = Regex.Replace(title, @"\s*[\(\[][^\)\]]*[\)\]]", " ").Trim();
            strippedTitle = Regex.Replace(strippedTitle, @"\s+", " ");

            var queriesToTry = new List<string>();
            if (type == "artist")
            {
                queriesToTry.Add(!string.IsNullOrEmpty(primaryArtist) ? primaryArtist : title);
            }
            else if (type == "album")
            {
                queriesToTry.Add(!string.IsNullOrEmpty(primaryArtist) ? $"album:{title} artist:{primaryArtist}" : $"album:{title}");
                if (!string.IsNullOrEmpty(strippedTitle) && !string.Equals(strippedTitle, title, StringComparison.OrdinalIgnoreCase))
                {
                    queriesToTry.Add(!string.IsNullOrEmpty(primaryArtist) ? $"album:{strippedTitle} artist:{primaryArtist}" : $"album:{strippedTitle}");
                }
            }
            else
            {
                queriesToTry.Add(!string.IsNullOrEmpty(primaryArtist) ? $"track:{title} artist:{primaryArtist}" : title);
                if (!string.IsNullOrEmpty(strippedTitle) && !string.Equals(strippedTitle, title, StringComparison.OrdinalIgnoreCase))
                {
                    queriesToTry.Add(!string.IsNullOrEmpty(primaryArtist) ? $"track:{strippedTitle} artist:{primaryArtist}" : strippedTitle);
                }
                if (!string.IsNullOrEmpty(primaryArtist) && !string.IsNullOrEmpty(strippedTitle))
                {
                    queriesToTry.Add($"{strippedTitle} {primaryArtist}");
                }
            }

            string market = LumiereMediaPlayer.Services.Streaming.RegionHelper.GetDefaultDetectedRegion();

            try
            {
                if (canUseProxy)
                {
                    if (type == "track" && !string.IsNullOrWhiteSpace(isrc))
                    {
                        string isrcQuery = $"q={Uri.EscapeDataString($"isrc:{isrc.Trim()}")}&type=track&limit=1";
                        string isrcJson = await HttpHelper.GetStringAsync(
                            $"spotify/search?{isrcQuery}",
                            $"https://api.spotify.com/v1/search?{isrcQuery}",
                            cancellationToken,
                            TimeSpan.FromHours(6),
                            TimeSpan.FromMinutes(15)).ConfigureAwait(false);

                        var isrcResult = ParseSpotifyEntityIdResult(isrcJson, "track", title, artist);
                        if (isrcResult.NativeUri != null)
                        {
                            return isrcResult;
                        }
                    }

                    foreach (string q in queriesToTry)
                    {
                        string qStr = $"q={Uri.EscapeDataString(q)}&type={type}&market={Uri.EscapeDataString(market)}&limit=5";
                        string proxyJson = await HttpHelper.GetStringAsync(
                            $"spotify/search?{qStr}",
                            $"https://api.spotify.com/v1/search?{qStr}",
                            cancellationToken,
                            TimeSpan.FromHours(6),
                            TimeSpan.FromMinutes(15)).ConfigureAwait(false);

                        var proxyResult = ParseSpotifyEntityIdResult(proxyJson, type, title, artist);
                        if (proxyResult.NativeUri != null)
                        {
                            return proxyResult;
                        }
                    }
                }

                string? token = await GetSpotifyAccessTokenAsync();
                if (string.IsNullOrEmpty(token)) return (null, string.Empty);

                if (type == "track" && !string.IsNullOrWhiteSpace(isrc))
                {
                    string isrcUrl = $"https://api.spotify.com/v1/search?q={Uri.EscapeDataString($"isrc:{isrc.Trim()}")}&type=track&limit=1";
                    var directIsrc = await SendDirectSpotifySearchAsync(isrcUrl, "track", token, title, artist, cancellationToken);
                    if (directIsrc.NativeUri != null)
                    {
                        return directIsrc;
                    }
                }

                foreach (string q in queriesToTry)
                {
                    string qStr = $"q={Uri.EscapeDataString(q)}&type={type}&market={Uri.EscapeDataString(market)}&limit=5";
                    string url = $"https://api.spotify.com/v1/search?{qStr}";
                    var directRes = await SendDirectSpotifySearchAsync(url, type, token, title, artist, cancellationToken);
                    if (directRes.NativeUri != null)
                    {
                        return directRes;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (null, string.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SpotifyDeepLinkHelper] Spotify Web API search failed: {ex.Message}");
            }

            return (null, string.Empty);
        }

        private static async Task<(Uri? NativeUri, string WebUrl)> SendDirectSpotifySearchAsync(
            string url,
            string type,
            string token,
            string? expectedTitle,
            string? expectedArtist,
            CancellationToken cancellationToken)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (null, string.Empty);
            string json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseSpotifyEntityIdResult(json, type, expectedTitle, expectedArtist);
        }

        internal static (Uri? NativeUri, string WebUrl) ParseSpotifyEntityIdResult(
            string? json,
            string type,
            string? expectedTitle = null,
            string? expectedArtist = null)
        {
            if (string.IsNullOrWhiteSpace(json)) return (null, string.Empty);

            try
            {
                using var doc = JsonDocument.Parse(json);
                string containerProp = type switch
                {
                    "artist" => "artists",
                    "album" => "albums",
                    "playlist" => "playlists",
                    _ => "tracks"
                };

                if (doc.RootElement.TryGetProperty(containerProp, out var container) &&
                    container.TryGetProperty("items", out var items) &&
                    items.ValueKind == JsonValueKind.Array &&
                    items.GetArrayLength() > 0)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (!VerifySpotifyItemMatch(item, type, expectedTitle, expectedArtist)) continue;

                        if (item.TryGetProperty("id", out var idProp))
                        {
                            string id = idProp.GetString() ?? "";
                            if (!string.IsNullOrEmpty(id))
                            {
                                string canonicalWeb = $"https://open.spotify.com/{type}/{id}";
                                return (new Uri($"spotify:{type}:{id}"), canonicalWeb);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            return (null, string.Empty);
        }

        private static bool VerifySpotifyItemMatch(JsonElement item, string type, string? expectedTitle, string? expectedArtist)
        {
            if (!string.IsNullOrWhiteSpace(expectedTitle) &&
                item.TryGetProperty("name", out var nameProp) &&
                nameProp.ValueKind == JsonValueKind.String)
            {
                string itemName = nameProp.GetString() ?? string.Empty;
                if (!TokensMatchStrict(itemName, expectedTitle!)) return false;
            }

            if ((type == "track" || type == "album") &&
                !string.IsNullOrWhiteSpace(expectedArtist) &&
                item.TryGetProperty("artists", out var artistsEl) &&
                artistsEl.ValueKind == JsonValueKind.Array &&
                artistsEl.GetArrayLength() > 0)
            {
                var expectedParts = SplitIndividualArtists(expectedArtist!);
                bool anyArtistMatch = false;
                foreach (var a in artistsEl.EnumerateArray())
                {
                    if (a.TryGetProperty("name", out var aNameEl) && aNameEl.ValueKind == JsonValueKind.String)
                    {
                        string candArtist = aNameEl.GetString() ?? string.Empty;
                        if (expectedParts.Any(exp => TokensMatchStrict(candArtist, exp)))
                        {
                            anyArtistMatch = true;
                            break;
                        }
                    }
                }
                if (!anyArtistMatch) return false;
            }

            return true;
        }

        private static string ExtractPrimaryArtistForQuery(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            string cleaned = Regex.Replace(artist, @"\s*(?:[\(\[]?\s*(?:feat\.?|ft\.?|featuring)\b[^\)\]]*[\)\]]?)", "", RegexOptions.IgnoreCase);
            return cleaned.Split(',', '&')[0].Trim();
        }

        private static List<string> SplitIndividualArtists(string raw)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return result;

            foreach (string part in Regex.Split(raw, @"\s*(?:,|&|\bfeat\.?|\bft\.?|\bfeaturing\b)\s*", RegexOptions.IgnoreCase))
            {
                string t = part.Trim();
                if (!string.IsNullOrWhiteSpace(t)) result.Add(t);
            }
            return result;
        }

        private static bool TokensMatch(string left, string right) => TokensMatchStrict(left, right);

        private static bool TokensMatchStrict(string left, string right)
        {
            string normL = StripMinorWords(NormalizeMatchString(left));
            string normR = StripMinorWords(NormalizeMatchString(right));
            if (string.IsNullOrEmpty(normL) || string.IsNullOrEmpty(normR)) return false;
            if (normL.Equals(normR, StringComparison.Ordinal)) return true;
            if ($" {normL} ".Contains($" {normR} ", StringComparison.Ordinal) ||
                $" {normR} ".Contains($" {normL} ", StringComparison.Ordinal))
            {
                return true;
            }

            var setL = new HashSet<string>(normL.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            var setR = new HashSet<string>(normR.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            if (setL.Count == 0 || setR.Count == 0) return false;

            var smaller = setL.Count <= setR.Count ? setL : setR;
            var larger = setL.Count <= setR.Count ? setR : setL;
            return smaller.All(t => larger.Contains(t));
        }

        #endregion

        #region MusicBrainz Open Resolver

        internal static async Task<string> FetchMusicBrainzJsonAsync(string url, CancellationToken cancellationToken = default)
        {
            await _mbThrottleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    double elapsedMs = (DateTime.UtcNow - _lastMusicBrainzRequestUtc).TotalMilliseconds;
                    if (elapsedMs < 1200)
                    {
                        await Task.Delay((int)Math.Ceiling(1200 - elapsedMs), cancellationToken).ConfigureAwait(false);
                    }

                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", MusicBrainzUserAgent);
                    using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
                    _lastMusicBrainzRequestUtc = DateTime.UtcNow;

                    if ((int)resp.StatusCode == 503 && attempt == 0)
                    {
                        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }

                return string.Empty;
            }
            finally
            {
                _mbThrottleLock.Release();
            }
        }

        public static string BuildRegionalAmazonMusicSearchUrl(string query, string? region)
        {
            string iso = LumiereMediaPlayer.Services.Streaming.RegionHelper.NormalizeIsoRegion(region);
            string domain = iso switch
            {
                "IN" => "music.amazon.in",
                "GB" => "music.amazon.co.uk",
                "DE" => "music.amazon.de",
                "FR" => "music.amazon.fr",
                "IT" => "music.amazon.it",
                "ES" => "music.amazon.es",
                "CA" => "music.amazon.ca",
                "AU" => "music.amazon.com.au",
                "JP" => "music.amazon.co.jp",
                "BR" => "music.amazon.com.br",
                "MX" => "music.amazon.com.mx",
                _ => "music.amazon.com"
            };
            return $"https://{domain}/search/{Uri.EscapeDataString(query.Trim())}";
        }

        private static Task<string> GetMusicBrainzJsonAsync(string url) => FetchMusicBrainzJsonAsync(url, CancellationToken.None);

        private static async Task<(Uri? NativeUri, string WebUrl)> TryResolveViaMusicBrainzAsync(
            string title,
            string type,
            string? artist,
            string? album,
            string? isrc,
            CancellationToken cancellationToken)
        {
            if (type.Equals("artist", StringComparison.OrdinalIgnoreCase))
            {
                string artistQuery = !string.IsNullOrEmpty(artist) ? artist : title;
                string mbArtistUrl = $"https://musicbrainz.org/ws/2/artist?query=artist:%22{Uri.EscapeDataString(artistQuery)}%22&limit=5&fmt=json";

                var json = await FetchMusicBrainzJsonAsync(mbArtistUrl, cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("artists", out var artists))
                {
                    foreach (var cand in artists.EnumerateArray())
                    {
                        if (!PassesMusicBrainzCandidate(cand, artistQuery, null, isArtist: true)) continue;
                        string mbid = cand.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                        if (string.IsNullOrEmpty(mbid)) continue;

                        string detailUrl = $"https://musicbrainz.org/ws/2/artist/{mbid}?inc=url-rels&fmt=json";
                        var detailJson = await FetchMusicBrainzJsonAsync(detailUrl, cancellationToken).ConfigureAwait(false);
                        using var detailDoc = JsonDocument.Parse(detailJson);
                        var extracted = ExtractSpotifyEntityFromRelations(detailDoc.RootElement, "artist");
                        if (extracted.NativeUri != null) return extracted;
                        break;
                    }
                }
            }
            else if (type.Equals("album", StringComparison.OrdinalIgnoreCase))
            {
                string albumQuery = string.IsNullOrWhiteSpace(artist)
                    ? $"releasegroup:%22{Uri.EscapeDataString(title)}%22"
                    : $"releasegroup:%22{Uri.EscapeDataString(title)}%22%20AND%20artist:%22{Uri.EscapeDataString(artist)}%22";

                string mbRgUrl = $"https://musicbrainz.org/ws/2/release-group?query={albumQuery}&limit=5&fmt=json";
                var json = await FetchMusicBrainzJsonAsync(mbRgUrl, cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("release-groups", out var rgs))
                {
                    foreach (var cand in rgs.EnumerateArray())
                    {
                        if (!PassesMusicBrainzCandidate(cand, title, artist, isArtist: false)) continue;
                        string rgid = cand.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                        if (string.IsNullOrEmpty(rgid)) continue;

                        string detailUrl = $"https://musicbrainz.org/ws/2/release-group/{rgid}?inc=url-rels+releases&fmt=json";
                        var detailJson = await FetchMusicBrainzJsonAsync(detailUrl, cancellationToken).ConfigureAwait(false);
                        using var detailDoc = JsonDocument.Parse(detailJson);

                        var rgMatch = ExtractSpotifyEntityFromRelations(detailDoc.RootElement, "album");
                        if (rgMatch.NativeUri != null) return rgMatch;

                        if (detailDoc.RootElement.TryGetProperty("releases", out var releases))
                        {
                            int checkedRel = 0;
                            foreach (var rel in releases.EnumerateArray())
                            {
                                if (checkedRel++ >= 2) break;
                                string relId = rel.TryGetProperty("id", out var rIdEl) ? rIdEl.GetString() ?? "" : "";
                                if (string.IsNullOrEmpty(relId)) continue;

                                string relDetailUrl = $"https://musicbrainz.org/ws/2/release/{relId}?inc=url-rels&fmt=json";
                                var relDetailJson = await FetchMusicBrainzJsonAsync(relDetailUrl, cancellationToken).ConfigureAwait(false);
                                using var relDoc = JsonDocument.Parse(relDetailJson);
                                var relMatch = ExtractSpotifyEntityFromRelations(relDoc.RootElement, "album");
                                if (relMatch.NativeUri != null) return relMatch;
                            }
                        }
                        break;
                    }
                }
            }
            else if (type.Equals("track", StringComparison.OrdinalIgnoreCase))
            {
                // Prefer exact MusicBrainz ISRC lookup first
                if (!string.IsNullOrWhiteSpace(isrc))
                {
                    string isrcUrl = $"https://musicbrainz.org/ws/2/isrc/{Uri.EscapeDataString(isrc.Trim())}?inc=url-rels&fmt=json";
                    var isrcJson = await FetchMusicBrainzJsonAsync(isrcUrl, cancellationToken).ConfigureAwait(false);
                    using var isrcDoc = JsonDocument.Parse(isrcJson);
                    if (isrcDoc.RootElement.TryGetProperty("recordings", out var isrcRecs))
                    {
                        foreach (var rec in isrcRecs.EnumerateArray())
                        {
                            var match = ExtractSpotifyEntityFromRelations(rec, "track");
                            if (match.NativeUri != null) return match;
                        }
                    }
                }

                string trackQuery = string.IsNullOrWhiteSpace(artist)
                    ? $"recording:%22{Uri.EscapeDataString(title)}%22"
                    : $"recording:%22{Uri.EscapeDataString(title)}%22%20AND%20artist:%22{Uri.EscapeDataString(artist)}%22";

                string mbRecUrl = $"https://musicbrainz.org/ws/2/recording?query={trackQuery}&limit=5&fmt=json";
                var json = await FetchMusicBrainzJsonAsync(mbRecUrl, cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("recordings", out var recordings))
                {
                    int inspectCount = 0;
                    foreach (var recCand in recordings.EnumerateArray())
                    {
                        if (inspectCount >= 2) break;
                        if (!PassesMusicBrainzCandidate(recCand, title, artist, isArtist: false)) continue;
                        string recId = recCand.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                        if (string.IsNullOrEmpty(recId)) continue;

                        inspectCount++;
                        string recDetailUrl = $"https://musicbrainz.org/ws/2/recording/{recId}?inc=url-rels&fmt=json";
                        var recDetailJson = await FetchMusicBrainzJsonAsync(recDetailUrl, cancellationToken).ConfigureAwait(false);
                        using var recDoc = JsonDocument.Parse(recDetailJson);
                        var trackMatch = ExtractSpotifyEntityFromRelations(recDoc.RootElement, "track");
                        if (trackMatch.NativeUri != null) return trackMatch;
                    }
                }
            }

            return (null, string.Empty);
        }

        private static bool PassesMusicBrainzCandidate(JsonElement el, string expectedTitle, string? expectedArtist, bool isArtist)
        {
            if (el.TryGetProperty("score", out var scoreEl) &&
                scoreEl.ValueKind == JsonValueKind.Number &&
                scoreEl.GetInt32() < 85)
            {
                return false;
            }

            string? candTitle = el.TryGetProperty("title", out var tEl) ? tEl.GetString()
                : (el.TryGetProperty("name", out var nEl) ? nEl.GetString() : null);
            if (!string.IsNullOrWhiteSpace(candTitle) && !TokensMatch(candTitle!, expectedTitle))
            {
                return false;
            }

            if (!isArtist && !string.IsNullOrWhiteSpace(expectedArtist) &&
                el.TryGetProperty("artist-credit", out var acEl) &&
                acEl.ValueKind == JsonValueKind.Array &&
                acEl.GetArrayLength() > 0)
            {
                bool artistMatched = false;
                foreach (var entry in acEl.EnumerateArray())
                {
                    string? acName = entry.TryGetProperty("name", out var nProp) ? nProp.GetString()
                        : (entry.TryGetProperty("artist", out var aObj) && aObj.TryGetProperty("name", out var anProp) ? anProp.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(acName) && TokensMatch(acName!, expectedArtist!))
                    {
                        artistMatched = true;
                        break;
                    }
                }
                if (!artistMatched) return false;
            }

            return true;
        }

        private static (Uri? NativeUri, string WebUrl) ExtractSpotifyEntityFromRelations(JsonElement element, string entityType)
        {
            if (!element.TryGetProperty("relations", out var relations) || relations.ValueKind != JsonValueKind.Array)
            {
                return (null, string.Empty);
            }

            string pattern = $@"open\.spotify\.com/(?:intl-[a-z]{{2}}/)?{Regex.Escape(entityType)}/([a-zA-Z0-9]+)";
            foreach (var rel in relations.EnumerateArray())
            {
                if (rel.TryGetProperty("url", out var urlObj) && urlObj.TryGetProperty("resource", out var res))
                {
                    string r = res.GetString() ?? "";
                    var match = Regex.Match(r, pattern, RegexOptions.IgnoreCase);
                    if (match.Success)
                    {
                        string id = match.Groups[1].Value;
                        return (new Uri($"spotify:{entityType}:{id}"), $"https://open.spotify.com/{entityType}/{id}");
                    }
                }
            }

            return (null, string.Empty);
        }

        private static async Task<(Uri? NativeUri, string WebUrl)> TryResolveViaWikidataAsync(
            string title,
            string type,
            string? artist,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(title) || type == "playlist") return (null, string.Empty);

            string propId = type switch
            {
                "artist" => "P1902",
                "album" => "P2205",
                "track" => "P2207",
                _ => string.Empty
            };
            if (string.IsNullOrEmpty(propId)) return (null, string.Empty);

            string searchQuery = type == "artist" || string.IsNullOrWhiteSpace(artist)
                ? title
                : $"{title} {artist}";

            string searchUrl = $"https://www.wikidata.org/w/api.php?action=wbsearchentities&search={Uri.EscapeDataString(searchQuery)}&language=en&limit=4&format=json";
            using var searchReq = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            using var searchResp = await _httpClient.SendAsync(searchReq, cancellationToken).ConfigureAwait(false);
            if (!searchResp.IsSuccessStatusCode) return (null, string.Empty);

            string searchJson = await searchResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var candidateQids = new List<string>();
            using (var searchDoc = JsonDocument.Parse(searchJson))
            {
                if (!searchDoc.RootElement.TryGetProperty("search", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    return (null, string.Empty);
                }

                foreach (var hit in arr.EnumerateArray())
                {
                    string? qid = hit.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    string? label = hit.TryGetProperty("label", out var lEl) ? lEl.GetString() : null;
                    string? desc = hit.TryGetProperty("description", out var dEl) ? dEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(qid) || string.IsNullOrWhiteSpace(label)) continue;
                    if (!TokensMatch(label!, title)) continue;

                    if (type == "artist")
                    {
                        bool looksMusical = string.IsNullOrWhiteSpace(desc) ||
                                            desc.Contains("singer", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("musician", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("band", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("rapper", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("songwriter", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("producer", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("artist", StringComparison.OrdinalIgnoreCase) ||
                                            desc.Contains("group", StringComparison.OrdinalIgnoreCase);
                        if (!looksMusical) continue;
                    }
                    else if (!string.IsNullOrWhiteSpace(artist) &&
                             !string.IsNullOrWhiteSpace(desc) &&
                             (desc.Contains("album", StringComparison.OrdinalIgnoreCase) ||
                              desc.Contains("song", StringComparison.OrdinalIgnoreCase) ||
                              desc.Contains("single", StringComparison.OrdinalIgnoreCase)) &&
                             desc.Contains(" by ", StringComparison.OrdinalIgnoreCase) &&
                             !TokensMatch(desc, artist!))
                    {
                        continue;
                    }

                    candidateQids.Add(qid!);
                }
            }

            if (candidateQids.Count == 0) return (null, string.Empty);

            string idsParam = string.Join("|", candidateQids.Take(3));
            string entUrl = $"https://www.wikidata.org/w/api.php?action=wbgetentities&ids={Uri.EscapeDataString(idsParam)}&props=claims&format=json";
            using var entReq = new HttpRequestMessage(HttpMethod.Get, entUrl);
            using var entResp = await _httpClient.SendAsync(entReq, cancellationToken).ConfigureAwait(false);
            if (!entResp.IsSuccessStatusCode) return (null, string.Empty);

            string entJson = await entResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var entDoc = JsonDocument.Parse(entJson);
            if (!entDoc.RootElement.TryGetProperty("entities", out var entities)) return (null, string.Empty);

            foreach (var qid in candidateQids.Take(3))
            {
                if (!entities.TryGetProperty(qid, out var entity) ||
                    !entity.TryGetProperty("claims", out var claims) ||
                    !claims.TryGetProperty(propId, out var claimArr) ||
                    claimArr.ValueKind != JsonValueKind.Array ||
                    claimArr.GetArrayLength() == 0)
                {
                    continue;
                }

                var snak = claimArr[0];
                if (snak.TryGetProperty("mainsnak", out var ms) &&
                    ms.TryGetProperty("datavalue", out var dv) &&
                    dv.TryGetProperty("value", out var val) &&
                    val.ValueKind == JsonValueKind.String)
                {
                    string? spId = val.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(spId))
                    {
                        return (new Uri($"spotify:{type}:{spId}"), $"https://open.spotify.com/{type}/{spId}");
                    }
                }
            }

            return (null, string.Empty);
        }

        #endregion
    }
}
