using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Helpers
{
    public static class AppleTvDeepLinkHelper
    {
        private static HttpClient _httpClient => Services.Networking.SharedHttpClients.Resolve("LumiereDeepLink", TimeSpan.FromSeconds(6));

        private const int MaxDynamicCacheEntries = 300;
        private static readonly ConcurrentDictionary<string, (string Url, long TickMs)> _dynamicCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, DateTime> _negativeCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly IDisposable _trimToken = MemoryTrimHelper.RegisterTrimAction(
            "AppleTvDeepLinkHelper.Cache",
            tier =>
            {
                if (tier >= MemoryTrimTier.Deep) ClearCaches();
                else PruneExpired();
            });

        internal static void ClearCaches()
        {
            _dynamicCache.Clear();
            _negativeCache.Clear();
        }

        internal static void PruneExpired()
        {
            DateTime cutoff = DateTime.UtcNow.AddHours(-1);
            foreach (var kvp in _negativeCache)
            {
                if (kvp.Value < cutoff)
                {
                    _negativeCache.TryRemove(kvp.Key, out _);
                }
            }
            if (_dynamicCache.Count > MaxDynamicCacheEntries)
            {
                var oldest = _dynamicCache.OrderBy(kvp => kvp.Value.TickMs).Take(_dynamicCache.Count - MaxDynamicCacheEntries + 50).Select(kvp => kvp.Key).ToList();
                for (int i = 0; i < oldest.Count; i++) _dynamicCache.TryRemove(oldest[i], out _);
            }
        }

        private static void CacheDynamic(string key, string url)
        {
            _ = _trimToken;
            if (_dynamicCache.Count >= MaxDynamicCacheEntries)
            {
                PruneExpired();
            }
            _dynamicCache[key] = (url, Environment.TickCount64);
        }

        // Pre-indexed database of canonical Apple TV+ paths for immediate, zero-latency resolution
        private static readonly Dictionary<string, string> _canonicalDatabase = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Ted Lasso"] = "show/ted-lasso/umc.cmc.vtoh0mn0xn7t3c643xqonfzy",
            ["Severance"] = "show/severance/umc.cmc.1srk2goyh2q2zdxcx605w8vtx",
            ["The Morning Show"] = "show/the-morning-show/umc.cmc.25tn3v8ku4b39tr6ccgb8nl6m",
            ["Slow Horses"] = "show/slow-horses/umc.cmc.2szz3fdt71tl1ulnbp8utgq5o",
            ["Shrinking"] = "show/shrinking/umc.cmc.apzybj6eqf6pzccd97kev7bs",
            ["Silo"] = "show/silo/umc.cmc.3yksgc857px0k0rqe5zd4jice",
            ["Foundation"] = "show/foundation/umc.cmc.5983fipzqbicvrve6jdfep4x3",
            ["Presumed Innocent"] = "show/presumed-innocent/umc.cmc.5hnqrhwtzt3esr7rb1wq2ppvn",
            ["Bad Monkey"] = "show/bad-monkey/umc.cmc.2qoep59s6qukjonprttysfs8x",
            ["Wolfs"] = "movie/wolfs/umc.cmc.c3xhu25rw4jxxxzq4oio6snu",
            ["Killers of the Flower Moon"] = "movie/killers-of-the-flower-moon/umc.cmc.5x1fg9vferlfeutzpq6rra1zf",
            ["CODA"] = "movie/coda/umc.cmc.3eh9r5iz32ggdm4ccvw5igiir",
            ["For All Mankind"] = "show/for-all-mankind/umc.cmc.6wsi780sz5tdbqcf11k76mkp7",
            ["Black Bird"] = "show/black-bird/umc.cmc.30gx1y8nwthydkrvhqu156p3",
            ["Dark Matter"] = "show/dark-matter/umc.cmc.4luj45vtqpmjsvb6sc2675oeg",
            ["Masters of the Air"] = "show/masters-of-the-air/umc.cmc.7bxcni0vwgll9kmicq738k5q2",
            ["Monarch: Legacy of Monsters"] = "show/monarch-legacy-of-monsters/umc.cmc.62l8x0ixrhyq3yaqa5y8yo7ew",
            ["Hijack"] = "show/hijack/umc.cmc.1dg08zn0g3zx52hs8npoj5qe3",
            ["Pachinko"] = "show/pachinko/umc.cmc.17vf6g68dy89kk1l1nnb6min4",
            ["Sugar"] = "show/sugar/umc.cmc.4r6q7tdquewehwvb3rzl0k3dt",
            ["Napoleon"] = "movie/napoleon/umc.cmc.25k80oxl3vo69c8rimk8v81s1",
            ["Argylle"] = "movie/argylle/umc.cmc.3qy6j44hfqtekx6fx3yzh9w8i",
            ["Greyhound"] = "movie/greyhound/umc.cmc.o5z5ztufuu3uv8lx7m0jcega",
            ["Finch"] = "movie/finch/umc.cmc.47dkj9f2ho3h8dwxixflz65q5",
            ["Spirited"] = "movie/spirited/umc.cmc.3lp7wqowerzdbej98tveildi3",
            ["The Instigators"] = "movie/the-instigators/umc.cmc.3ocr6483492qm53io2bsy2o69",
            ["Fly Me to the Moon"] = "movie/fly-me-to-the-moon/umc.cmc.7bwrikjdeik56bk49vlr7c1h6",
            ["Tetris"] = "movie/tetris/umc.cmc.4evmgcam356pzgxs2l7a18d7b",
            ["The Family Plan"] = "movie/the-family-plan/umc.cmc.6o6y3wel2lez2tkdu2cv8dzd1",
            ["Ghosted"] = "movie/ghosted/umc.cmc.6nodv9rf3ltfk2ar3pfc8hced",
            ["Palm Royale"] = "show/palm-royale/umc.cmc.6vwg3ce7ovsexa3a6r7f6qk49",
            ["Lady in the Lake"] = "show/lady-in-the-lake/umc.cmc.2j4grqjj59olekp9vdrmjtodq",
            ["Defending Jacob"] = "show/defending-jacob/umc.cmc.5h5mr0shyyqqahqdv55ywyilr",
            ["Platonic"] = "show/platonic/umc.cmc.y7bc18x7co813l8i2tlsyb4l",
            ["See"] = "show/see/umc.cmc.3s4mgg2y7h95fks9gnc4pw13m",
            ["Servant"] = "show/servant/umc.cmc.4y25wuby7pck9o6vaubbbk7gb",
            ["Mythic Quest"] = "show/mythic-quest/umc.cmc.1nfdfd5zlk05fo1bwwetzldy3",
            ["Dickinson"] = "show/dickinson/umc.cmc.1ogyy5s2agasxa5qztabrlykn",
            ["Physical"] = "show/physical/umc.cmc.6gdc6v4vwyaab7klocftv2s10",
            ["Invasion"] = "show/invasion/umc.cmc.70b7z97fv7azfzn5baqnj88p6",
            ["The Afterparty"] = "show/the-afterparty/umc.cmc.5wg8cnigwrkfzbdruaufzb6b0",
            ["Schmigadoon!"] = "show/schmigadoon/umc.cmc.1tqmf2znhr4oui4vo69ircyui",
            ["Trying"] = "show/trying/umc.cmc.6muy4la7lj1omu5nci4bt2m66",
            ["Loot"] = "show/loot/umc.cmc.5erbujil1mpazuerhr1udnk45",
            ["Sharper"] = "movie/sharper/umc.cmc.5ud0ivpwgqw2st0u4z73gwpar",
            ["The Banker"] = "movie/the-banker/umc.cmc.2f8qhsa039voq5x0iwn1eixj1",
            ["Cherry"] = "movie/cherry/umc.cmc.40gvwq6hnbilmnxuutvmejx4r"
        };

        static AppleTvDeepLinkHelper()
        {
            if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            }
        }

        public static string GetCurrentRegion()
        {
            try
            {
                string detected = LumiereMediaPlayer.Services.Streaming.RegionHelper.GetDefaultDetectedRegion();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    return detected.Trim().ToLowerInvariant();
                }

                string osRegion = RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant();
                if (!string.IsNullOrEmpty(osRegion)) return osRegion;
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return "us";
        }

        public static string? GetKnownCanonicalPath(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            string clean = title.Trim();
            if (_canonicalDatabase.TryGetValue(clean, out var path)) return path;

            // Strip trailing parenthetical expressions like "(2024)" or "(Season 1)"
            string stripped = Regex.Replace(clean, @"\s*[\(\[][^\)\]]*[\)\]]", "").Trim();
            if (!string.IsNullOrEmpty(stripped) && _canonicalDatabase.TryGetValue(stripped, out var strippedPath))
            {
                return strippedPath;
            }

            // Match only when followed by explicit subtitle/season separators (never arbitrary trailing words)
            foreach (var kvp in _canonicalDatabase)
            {
                if (clean.StartsWith(kvp.Key, StringComparison.OrdinalIgnoreCase))
                {
                    if (clean.Length == kvp.Key.Length)
                    {
                        return kvp.Value;
                    }

                    string tail = clean.Substring(kvp.Key.Length).TrimStart();
                    if (tail.StartsWith(':') || tail.StartsWith('-') || tail.StartsWith('–') || tail.StartsWith('—') ||
                        tail.StartsWith('(') || tail.StartsWith('[') ||
                        tail.StartsWith("Season ", StringComparison.OrdinalIgnoreCase) ||
                        tail.StartsWith("Part ", StringComparison.OrdinalIgnoreCase) ||
                        tail.StartsWith("Series ", StringComparison.OrdinalIgnoreCase))
                    {
                        return kvp.Value;
                    }
                }
            }

            return null;
        }

        private static string NormalizeTitle(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string withoutParens = Regex.Replace(text, @"\s*[\(\[][^\)\]]*[\)\]]", " ");
            string collapsed = Regex.Replace(withoutParens.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
            return collapsed;
        }

        private static string ToUrlSlug(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string withoutParens = Regex.Replace(text, @"\s*[\(\[][^\)\]]*[\)\]]", " ");
            return Regex.Replace(withoutParens.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        }

        internal static bool TitlesMatchStrictly(string? candidateTitle, string? queryTitle)
        {
            if (string.IsNullOrWhiteSpace(candidateTitle) || string.IsNullOrWhiteSpace(queryTitle)) return false;

            string normCandidate = NormalizeTitle(candidateTitle);
            string normQuery = NormalizeTitle(queryTitle);
            if (string.IsNullOrEmpty(normCandidate) || string.IsNullOrEmpty(normQuery)) return false;

            if (string.Equals(normCandidate, normQuery, StringComparison.Ordinal))
            {
                return true;
            }

            string trimmedCandidate = candidateTitle.Trim();
            string trimmedQuery = queryTitle.Trim();
            if (trimmedCandidate.StartsWith(trimmedQuery + ":", StringComparison.OrdinalIgnoreCase) ||
                trimmedCandidate.StartsWith(trimmedQuery + " -", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        internal static string? SelectBestPathFromSearchHtml(string html, string cleanTitle, string mediaType)
        {
            if (string.IsNullOrWhiteSpace(html) || string.IsNullOrWhiteSpace(cleanTitle)) return null;

            string titleSlug = ToUrlSlug(cleanTitle);
            if (string.IsNullOrEmpty(titleSlug)) return null;

            string expectedSegment = mediaType.Equals("movie", StringComparison.OrdinalIgnoreCase) ? "movie/" : "show/";
            var matches = Regex.Matches(html, @"(?:https://tv\.apple\.com)?/[a-z]{2}/((show|movie)/([a-zA-Z0-9_-]+)/umc\.cmc\.[a-zA-Z0-9]+)");

            string? matchedFallbackType = null;
            foreach (Match m in matches)
            {
                string fullPath = m.Groups[1].Value;
                string urlSlug = m.Groups[3].Value.ToLowerInvariant();

                bool isExactSlug = string.Equals(urlSlug, titleSlug, StringComparison.Ordinal);
                bool isYearOrSeasonVariant = urlSlug.StartsWith(titleSlug + "-", StringComparison.Ordinal) &&
                    Regex.IsMatch(urlSlug.Substring(titleSlug.Length + 1), @"^(?:\d{4}|season-\d+|part-\d+)$");

                if (!isExactSlug && !isYearOrSeasonVariant)
                {
                    continue;
                }

                if (fullPath.StartsWith(expectedSegment, StringComparison.OrdinalIgnoreCase))
                {
                    return fullPath;
                }

                matchedFallbackType ??= fullPath;
            }

            return matchedFallbackType;
        }

        public static async Task<string> ResolveAppleTvUrlAsync(string title, string mediaType = "movie", string? currentUrl = null, string? region = null)
        {
            string targetRegion = string.IsNullOrWhiteSpace(region) ? GetCurrentRegion() : region.ToLowerInvariant();
            string cleanTitle = title?.Trim() ?? "";

            // 1. If currentUrl already has a valid canonical show or movie path with umc.cmc, simply ensure correct region
            if (!string.IsNullOrWhiteSpace(currentUrl) &&
                currentUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) &&
                (currentUrl.Contains("/show/", StringComparison.OrdinalIgnoreCase) || currentUrl.Contains("/movie/", StringComparison.OrdinalIgnoreCase)) &&
                !currentUrl.Contains("/search", StringComparison.OrdinalIgnoreCase))
            {
                return RewriteUrlRegion(currentUrl, targetRegion);
            }

            // 2. Check pre-indexed database
            string? knownPath = GetKnownCanonicalPath(cleanTitle);
            if (!string.IsNullOrEmpty(knownPath))
            {
                return $"https://tv.apple.com/{targetRegion}/{knownPath}";
            }

            // 3. Check dynamic in-memory cache & short negative search cache
            string cacheKey = $"{cleanTitle}_{targetRegion}_{mediaType}";
            if (_dynamicCache.TryGetValue(cacheKey, out var cachedEntry))
            {
                return cachedEntry.Url;
            }

            string searchFallbackUrl = $"https://tv.apple.com/{targetRegion}/search?term={Uri.EscapeDataString(cleanTitle)}";
            if (_negativeCache.TryGetValue(cacheKey, out DateTime expiresUtc))
            {
                if (DateTime.UtcNow < expiresUtc) return searchFallbackUrl;
                _negativeCache.TryRemove(cacheKey, out _);
            }

            // 4. Prefer structured iTunes Search API first using targetRegion with strict title match
            try
            {
                string itunesMediaType = mediaType.Equals("movie", StringComparison.OrdinalIgnoreCase) ? "movie" : "tvShow";
                string itunesUrl = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(cleanTitle)}&media={itunesMediaType}&country={targetRegion}&limit=5";

                var json = await _httpClient.GetStringAsync(itunesUrl);
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("results", out var results) && results.GetArrayLength() > 0)
                {
                    foreach (var item in results.EnumerateArray())
                    {
                        string name = "";
                        if (item.TryGetProperty("trackName", out var tn)) name = tn.GetString() ?? "";
                        else if (item.TryGetProperty("collectionName", out var cn)) name = cn.GetString() ?? "";

                        if (TitlesMatchStrictly(name, cleanTitle))
                        {
                            string directUrl = "";
                            if (item.TryGetProperty("trackViewUrl", out var tvu)) directUrl = tvu.GetString() ?? "";
                            else if (item.TryGetProperty("collectionViewUrl", out var cvu)) directUrl = cvu.GetString() ?? "";

                            if (!string.IsNullOrEmpty(directUrl))
                            {
                                if (directUrl.Contains("tv.apple.com/", StringComparison.OrdinalIgnoreCase) &&
                                    directUrl.Contains("umc.cmc.", StringComparison.OrdinalIgnoreCase))
                                {
                                    CacheDynamic(cacheKey, directUrl);
                                    return directUrl;
                                }

                                // Legacy itunes.apple.com/movie/.../id... links fail inside the Windows Apple TV app;
                                // inspect page HTML once to see if it links/redirects to a canonical tv.apple.com/umc.cmc. URL.
                                try
                                {
                                    var itunesHtml = await _httpClient.GetStringAsync(directUrl);
                                    string? upgradedPath = SelectBestPathFromSearchHtml(itunesHtml, cleanTitle, mediaType);
                                    if (!string.IsNullOrEmpty(upgradedPath))
                                    {
                                        string canonicalUrl = $"https://tv.apple.com/{targetRegion}/{upgradedPath}";
                                        CacheDynamic(cacheKey, canonicalUrl);
                                        return canonicalUrl;
                                    }
                                }
                                catch (Exception upgradeEx)
                                {
                                    System.Diagnostics.Debug.WriteLine($"[AppleTvDeepLinkHelper] Legacy iTunes upgrade skipped: {upgradeEx.Message}");
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppleTvDeepLinkHelper] iTunes API failed: {ex.Message}");
            }

            // 5. Fallback: inspect regional tv.apple.com search HTML only for strict title slug matches
            try
            {
                var response = await _httpClient.GetStringAsync(searchFallbackUrl);
                string? bestPath = SelectBestPathFromSearchHtml(response, cleanTitle, mediaType);

                if (!string.IsNullOrEmpty(bestPath))
                {
                    string resolvedUrl = $"https://tv.apple.com/{targetRegion}/{bestPath}";
                    CacheDynamic(cacheKey, resolvedUrl);
                    return resolvedUrl;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppleTvDeepLinkHelper] Web search failed: {ex.Message}");
            }

            // 6. Safe fallback with explicit region search term (never redirect to an unrelated featured title)
            _negativeCache[cacheKey] = DateTime.UtcNow.AddMinutes(5);
            return searchFallbackUrl;
        }

        public static string RewriteUrlRegion(string url, string targetRegion)
        {
            if (string.IsNullOrWhiteSpace(url)) return url;

            var match = Regex.Match(url, @"((?:tv|itunes)\.apple\.com)/([a-zA-Z]{2})(/|$)");
            if (match.Success)
            {
                string foundRegion = match.Groups[2].Value;
                if (!foundRegion.Equals(targetRegion, StringComparison.OrdinalIgnoreCase))
                {
                    return Regex.Replace(url, @"((?:tv|itunes)\.apple\.com/)[a-zA-Z]{2}(/|$)", $"$1{targetRegion}$2");
                }
                return url;
            }

            return Regex.Replace(url, @"(tv\.apple\.com|itunes\.apple\.com)(/|$)", $"$1/{targetRegion}/");
        }
    }
}
