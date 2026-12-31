using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Streaming;
using LumiereMediaPlayer.Services.Diagnostics;

namespace LumiereMediaPlayer.Helpers
{
    public record QualityBadgeDescriptor(string Text, string Tooltip);

    public class GroupedStreamingSources
    {
        public List<WatchmodeSource> SubscriptionSources { get; set; } = new();
        public List<WatchmodeSource> FreeSources { get; set; } = new();
        public List<WatchmodeSource> PurchaseSources { get; set; } = new();

        public bool HasAnySources =>
            SubscriptionSources.Count > 0 || FreeSources.Count > 0 || PurchaseSources.Count > 0;
    }

    public static class StreamingProviderHelper
    {
        public static int GetFormatPriority(string? format)
        {
            return (format?.ToUpperInvariant()) switch
            {
                "4K" => 3,
                "HD" => 2,
                "SD" => 1,
                _ => 0
            };
        }

        public static bool IsAppleOriginal(WatchmodeDetails? details)
        {
            if (details == null) return false;
            if (details.NetworkNames?.Any(n => n != null && n.Contains("apple", StringComparison.OrdinalIgnoreCase)) == true)
                return true;
            if (details.StudioNames?.Any(s => s != null && s.Contains("apple", StringComparison.OrdinalIgnoreCase)) == true)
                return true;

            string clean = details.Title?.Trim() ?? "";
            var knownAppleOriginals = new[]
            {
                "Presumed Innocent", "Ted Lasso", "Severance", "The Morning Show", "For All Mankind",
                "Slow Horses", "Shrinking", "Silo", "Foundation", "Bad Monkey", "Pachinko",
                "Hijack", "Black Bird", "Dark Matter", "Sugar", "Masters of the Air",
                "Monarch: Legacy of Monsters", "See", "Servant", "Mythic Quest", "Dickinson",
                "Physical", "Invasion", "Lady in the Lake", "Defending Jacob", "Platonic",
                "Palm Royale", "The Afterparty", "Schmigadoon!", "Trying", "Loot",
                "Wolfs", "The Instigators", "Argylle", "Napoleon", "Killers of the Flower Moon",
                "CODA", "Greyhound", "Finch", "Spirited", "Tetris", "Ghosted", "The Family Plan",
                "Fly Me to the Moon", "Sharper", "The Banker", "Cherry"
            };

            return knownAppleOriginals.Any(t => string.Equals(clean, t, StringComparison.OrdinalIgnoreCase) ||
                                                clean.StartsWith(t, StringComparison.OrdinalIgnoreCase));
        }

        public static bool IsDisneyOrStarWarsTitle(WatchmodeDetails? details, List<WatchmodeSource>? allSources = null)
        {
            if (details == null && (allSources == null || allSources.Count == 0)) return false;

            if (details != null)
            {
                bool hasExplicitDisneyNetwork = details.NetworkNames?.Any(n => n != null && (
                    n.Contains("disney", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("hotstar", StringComparison.OrdinalIgnoreCase))) == true;

                // Standalone Sony/Columbia/Universal/Warner/Paramount films (such as Spider-Man) are not Disney+ JioHotstar exclusives.
                bool hasCompetingDistributorStudio = !hasExplicitDisneyNetwork &&
                    details.StudioNames?.Any(s => s != null && (
                        s.Contains("sony", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("columbia", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("universal", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("warner", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("paramount", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("lionsgate", StringComparison.OrdinalIgnoreCase))) == true;

                string clean = details.Title?.Trim() ?? "";
                bool isSonyMarvelTitle = !hasExplicitDisneyNetwork && (
                    clean.Contains("Spider-Man", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Spiderman", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Venom", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Morbius", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Madame Web", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Kraven", StringComparison.OrdinalIgnoreCase));

                if (hasCompetingDistributorStudio || isSonyMarvelTitle)
                {
                    return false;
                }

                if (details.NetworkNames?.Any(n => n != null && (
                    n.Contains("disney", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("lucasfilm", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("marvel", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("star wars", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("hotstar", StringComparison.OrdinalIgnoreCase))) == true)
                    return true;

                if (details.StudioNames?.Any(s => s != null && (
                    s.Contains("disney", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("lucasfilm", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("marvel", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("pixar", StringComparison.OrdinalIgnoreCase) ||
                    s.Contains("star wars", StringComparison.OrdinalIgnoreCase))) == true)
                    return true;

                if (clean.Contains("Mandalorian", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Star Wars", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Ahsoka", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Andor", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Obi-Wan", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Boba Fett", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Loki", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("WandaVision", StringComparison.OrdinalIgnoreCase) ||
                    clean.Contains("Grogu", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // Only infer from sources already in India ("IN"); foreign Disney+ availability does not imply Indian Hotstar rights.
            if (allSources != null && allSources.Any(s =>
                string.Equals(s.Region, "IN", StringComparison.OrdinalIgnoreCase) &&
                s.Name != null &&
                (s.Name.Contains("Disney", StringComparison.OrdinalIgnoreCase) ||
                 s.Name.Contains("Hotstar", StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }

            return false;
        }

        public static int GetProviderPriority(WatchmodeSource source, WatchmodeDetails? details, string? region = null)
        {
            if (source == null || string.IsNullOrEmpty(source.Name)) return 100;
            var lower = source.Name.ToLowerInvariant();

            bool isAddOnOrChannel = lower.Contains("channel") || lower.Contains("add-on") || lower.Contains("addon") ||
                                    lower.Contains("on prime") || lower.Contains("on roku") || lower.Contains("on apple") ||
                                    string.Equals(source.Type, "addon", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(source.Type, "sub_addon", StringComparison.OrdinalIgnoreCase);

            if (!isAddOnOrChannel && details != null)
            {
                bool isApple = IsAppleOriginal(details);
                bool isNetflix = (details.NetworkNames?.Any(n => n.Contains("netflix", StringComparison.OrdinalIgnoreCase)) ?? false) ||
                                 (details.StudioNames?.Any(s => s.Contains("netflix", StringComparison.OrdinalIgnoreCase)) ?? false);
                bool isPrime = (details.NetworkNames?.Any(n => n.Contains("amazon", StringComparison.OrdinalIgnoreCase) || n.Contains("prime", StringComparison.OrdinalIgnoreCase)) ?? false) ||
                               (details.StudioNames?.Any(s => s.Contains("amazon", StringComparison.OrdinalIgnoreCase) || s.Contains("prime", StringComparison.OrdinalIgnoreCase)) ?? false);
                bool isDisney = (details.NetworkNames?.Any(n => n.Contains("disney", StringComparison.OrdinalIgnoreCase)) ?? false) ||
                                (details.StudioNames?.Any(s => s.Contains("disney", StringComparison.OrdinalIgnoreCase)) ?? false) ||
                                IsDisneyOrStarWarsTitle(details, null);
                bool isMax = (details.NetworkNames?.Any(n => n.Contains("hbo", StringComparison.OrdinalIgnoreCase) || n.Contains("max", StringComparison.OrdinalIgnoreCase)) ?? false) ||
                             (details.StudioNames?.Any(s => s.Contains("hbo", StringComparison.OrdinalIgnoreCase) || s.Contains("max", StringComparison.OrdinalIgnoreCase)) ?? false);

                if (isApple && lower.Contains("apple")) return 0;
                if (isNetflix && lower.Contains("netflix")) return 0;
                if (isPrime && (lower.Contains("prime") || lower.Contains("amazon"))) return 0;
                if (isDisney && (lower.Contains("disney") || lower.Contains("hotstar"))) return 0;
                if (isMax && (lower.Contains("max") || lower.Contains("hbo"))) return 0;
            }

            int tierOffset = isAddOnOrChannel ? 50 : 0;
            if (string.Equals(source.Type, "rent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source.Type, "buy", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source.Type, "purchase", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source.Type, "tvod", StringComparison.OrdinalIgnoreCase))
            {
                tierOffset = 80;
            }

            int baseRank = StreamingRegionPreferences.GetRegionalProviderPriority(source.Name, region);
            return tierOffset + baseRank;
        }

        internal static bool IsPlaceholderOrInvalidUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return true;

            string trimmed = url.Trim();
            if (trimmed.Contains("Deeplinks available", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("TV links available", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("paid plans only", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                   (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));
        }

        public static string ResolveProviderUrl(WatchmodeSource source, WatchmodeDetails? details)
        {
            string webUrl = IsPlaceholderOrInvalidUrl(source.WebUrl) ? "" : source.WebUrl!.Trim();

            // If WebUrl is missing, placeholder, or too short, check if mobile URLs have a valid deep link
            if (string.IsNullOrWhiteSpace(webUrl) || webUrl.Length < 30)
            {
                if (!IsPlaceholderOrInvalidUrl(source.AndroidUrl) && source.AndroidUrl!.Length > 28)
                    webUrl = source.AndroidUrl.Trim();
                else if (!IsPlaceholderOrInvalidUrl(source.IosUrl) && source.IosUrl!.Length > 28)
                    webUrl = source.IosUrl.Trim();
            }

            string name = source.Name?.ToLowerInvariant() ?? "";
            bool isPrime = name.Contains("prime") || name.Contains("amazon");

            if (isPrime)
            {
                string query = !string.IsNullOrWhiteSpace(details?.Title) ? details.Title.Trim() : "";
                string encoded = Uri.EscapeDataString(query);

                bool isAmazonUrl = webUrl.Contains("primevideo.com", StringComparison.OrdinalIgnoreCase) ||
                                   webUrl.Contains("amazon.com", StringComparison.OrdinalIgnoreCase) ||
                                   webUrl.Contains("amazon.", StringComparison.OrdinalIgnoreCase) ||
                                   webUrl.Contains("a.co", StringComparison.OrdinalIgnoreCase);

                // If webUrl was set to Apple TV or is invalid/generic, rewrite to Prime Video for this title
                if (!isAmazonUrl || webUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) || webUrl.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase))
                {
                    webUrl = !string.IsNullOrEmpty(query)
                        ? $"https://www.primevideo.com/search/ref=atv_sr_sug_?phrase={encoded}"
                        : "https://www.primevideo.com";
                }
            }
            else if (name.Contains("apple") && !name.Contains("roku"))
            {
                string targetRegion = !string.IsNullOrWhiteSpace(source.Region)
                    ? source.Region.Trim().ToLowerInvariant()
                    : AppleTvDeepLinkHelper.GetCurrentRegion();
                string cleanTitle = details?.Title?.Trim() ?? "";

                string? knownPath = AppleTvDeepLinkHelper.GetKnownCanonicalPath(cleanTitle);
                if (!string.IsNullOrEmpty(knownPath))
                {
                    webUrl = $"https://tv.apple.com/{targetRegion}/{knownPath}";
                }
                else if (webUrl.Contains("tv.apple.com", StringComparison.OrdinalIgnoreCase) || webUrl.Contains("itunes.apple.com", StringComparison.OrdinalIgnoreCase))
                {
                    webUrl = AppleTvDeepLinkHelper.RewriteUrlRegion(webUrl, targetRegion);
                }
            }

            if (name.Contains("crunchyroll"))
            {
                if (string.IsNullOrWhiteSpace(webUrl) ||
                    webUrl.Equals("https://www.crunchyroll.com", StringComparison.OrdinalIgnoreCase) ||
                    webUrl.Equals("http://www.crunchyroll.com", StringComparison.OrdinalIgnoreCase) ||
                    webUrl.Equals("https://crunchyroll.com", StringComparison.OrdinalIgnoreCase))
                {
                    string searchQuery = !string.IsNullOrWhiteSpace(details?.Title) ? details.Title : "";
                    webUrl = !string.IsNullOrWhiteSpace(searchQuery)
                        ? $"https://www.crunchyroll.com/search?q={Uri.EscapeDataString(searchQuery)}"
                        : "https://www.crunchyroll.com";
                }
            }

            if (name.Contains("hotstar"))
            {
                var hotstarIdMatch = Regex.Match(webUrl, @"/(\d{6,})");
                if (hotstarIdMatch.Success)
                {
                    string hotstarId = hotstarIdMatch.Groups[1].Value;
                    string titleSlug = "";
                    if (!string.IsNullOrWhiteSpace(details?.Title))
                    {
                        titleSlug = Regex.Replace(details.Title.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
                    }
                    if (string.IsNullOrEmpty(titleSlug)) titleSlug = "title";

                    string mediaType = (details?.Type?.Equals("movie", StringComparison.OrdinalIgnoreCase) == true) ? "movies" : "shows";
                    webUrl = $"https://www.hotstar.com/in/{mediaType}/{titleSlug}/{hotstarId}";
                    LumiereDiagnosticsLogger.Log($"Hotstar URL upgraded to canonical deep link: {webUrl}");
                }
            }

            if (name.Contains("jiocinema") || name.Contains("jio cinema"))
            {
                var jioIdMatch = Regex.Match(webUrl, @"/(\d{6,})");
                if (jioIdMatch.Success)
                {
                    string jioId = jioIdMatch.Groups[1].Value;
                    string titleSlug = "";
                    if (!string.IsNullOrWhiteSpace(details?.Title))
                    {
                        titleSlug = Regex.Replace(details.Title.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
                    }
                    if (string.IsNullOrEmpty(titleSlug)) titleSlug = "title";

                    string mediaType = (details?.Type?.Equals("movie", StringComparison.OrdinalIgnoreCase) == true) ? "movies" : "tv-shows";
                    webUrl = $"https://www.jiocinema.com/{mediaType}/{titleSlug}/{jioId}";
                    LumiereDiagnosticsLogger.Log($"JioCinema URL upgraded to canonical deep link: {webUrl}");
                }
            }

            // Check if it's missing or just a root domain
            bool isRootDomain = false;
            if (Uri.TryCreate(webUrl, UriKind.Absolute, out var parsedUri))
            {
                var trimmedPath = parsedUri.AbsolutePath.Trim('/');
                isRootDomain = string.IsNullOrEmpty(trimmedPath) || (trimmedPath.Length == 2 && name.Contains("apple"));
            }

            if (string.IsNullOrWhiteSpace(webUrl) || (isRootDomain && string.IsNullOrEmpty(parsedUri?.Query)))
            {
                string query = !string.IsNullOrWhiteSpace(details?.Title) ? details.Title.Trim() : "";
                string built = BuildProviderSearchUrl(source.Name, query, source.Region, fallbackToGoogle: true);
                if (!string.IsNullOrEmpty(built))
                {
                    webUrl = built;
                }
            }

            return webUrl;
        }

        public static string BuildProviderSearchUrl(string? providerName, string? title, string? regionCode = null, bool fallbackToGoogle = true)
        {
            string name = providerName?.ToLowerInvariant() ?? "";
            string query = title?.Trim() ?? "";
            string encoded = Uri.EscapeDataString(query);
            bool hasQuery = !string.IsNullOrEmpty(query);
            string appleRegion = !string.IsNullOrWhiteSpace(regionCode)
                ? regionCode.Trim().ToLowerInvariant()
                : AppleTvDeepLinkHelper.GetCurrentRegion();

            if (name.Contains("netflix"))
                return hasQuery ? $"https://www.netflix.com/search?q={encoded}" : "https://www.netflix.com";
            if (name.Contains("prime") || name.Contains("amazon"))
                return hasQuery ? $"https://www.primevideo.com/search/ref=atv_sr_sug_?phrase={encoded}" : "https://www.primevideo.com";
            if (name.Contains("disney") && !name.Contains("hotstar"))
                return hasQuery ? $"https://www.disneyplus.com/search?q={encoded}" : "https://www.disneyplus.com";
            if (name.Contains("hotstar"))
                return hasQuery ? $"https://www.hotstar.com/in/explore?search_query={encoded}" : "https://www.hotstar.com";
            if (name.Contains("jiocinema") || name.Contains("jio cinema") || name.Equals("jio", StringComparison.OrdinalIgnoreCase))
                return hasQuery ? $"https://www.jiocinema.com/search/{encoded}" : "https://www.jiocinema.com";
            if (name.Contains("hulu"))
                return hasQuery ? $"https://www.hulu.com/search?q={encoded}" : "https://www.hulu.com";
            if (name.Contains("max") || name.Contains("hbo"))
                return hasQuery ? $"https://play.max.com/search?q={encoded}" : "https://play.max.com";
            if (name.Contains("paramount"))
                return hasQuery ? $"https://www.paramountplus.com/search/?q={encoded}" : "https://www.paramountplus.com";
            if (name.Contains("peacock"))
                return hasQuery ? $"https://www.peacocktv.com/watch/search?q={encoded}" : "https://www.peacocktv.com";
            if (name.Contains("youtube"))
                return hasQuery ? $"https://www.youtube.com/results?search_query={encoded}" : "https://www.youtube.com";
            if (name.Contains("google play"))
                return hasQuery ? $"https://play.google.com/store/search?q={encoded}&c=movies" : "https://play.google.com/store/movies";
            if (name.Contains("crunchyroll") || name.Contains("funimation"))
                return hasQuery ? $"https://www.crunchyroll.com/search?q={encoded}" : "https://www.crunchyroll.com";
            if (name.Contains("vudu") || name.Contains("fandango"))
                return hasQuery ? $"https://www.vudu.com/content/movies/search?minVisible=0&returnUrl=%252F&searchString={encoded}" : "https://www.vudu.com";
            if (name.Contains("zee5") || name.Contains("zee 5"))
                return hasQuery ? $"https://www.zee5.com/search?q={encoded}" : "https://www.zee5.com";
            if (name.Contains("sonyliv") || name.Contains("sony liv"))
                return hasQuery ? $"https://www.sonyliv.com/search/{encoded}" : "https://www.sonyliv.com";
            if (name.Contains("discovery"))
                return hasQuery ? $"https://www.discoveryplus.com/search?q={encoded}" : "https://www.discoveryplus.com";
            if (name.Contains("tubi"))
                return hasQuery ? $"https://tubitv.com/search/{encoded}" : "https://tubitv.com";
            if (name.Contains("pluto"))
                return hasQuery ? $"https://pluto.tv/search/details?q={encoded}" : "https://pluto.tv";
            if (name.Contains("bbc") || name.Contains("iplayer"))
                return hasQuery ? $"https://www.bbc.co.uk/iplayer/search?q={encoded}" : "https://www.bbc.co.uk/iplayer";
            if (name.Contains("itvx") || name.Equals("itv", StringComparison.OrdinalIgnoreCase))
                return hasQuery ? $"https://www.itv.com/watch?q={encoded}" : "https://www.itv.com";
            if (name.Contains("channel 4"))
                return hasQuery ? $"https://www.channel4.com/search?q={encoded}" : "https://www.channel4.com";
            if (name.Contains("crave"))
                return hasQuery ? $"https://www.crave.ca/en/search?q={encoded}" : "https://www.crave.ca";
            if (name.Contains("stan"))
                return hasQuery ? $"https://www.stan.com.au/search?q={encoded}" : "https://www.stan.com.au";
            if (name.Contains("binge"))
                return hasQuery ? $"https://binge.com.au/search?q={encoded}" : "https://binge.com.au";
            if (name.Contains("iview") || name.Contains("abc"))
                return hasQuery ? $"https://iview.abc.net.au/search?q={encoded}" : "https://iview.abc.net.au";
            if (name.Contains("apple") || name.Contains("itunes"))
            {
                string? knownPath = AppleTvDeepLinkHelper.GetKnownCanonicalPath(query);
                return !string.IsNullOrEmpty(knownPath)
                    ? $"https://tv.apple.com/{appleRegion}/{knownPath}"
                    : (hasQuery ? $"https://tv.apple.com/{appleRegion}/search?term={encoded}" : $"https://tv.apple.com/{appleRegion}/");
            }

            if (fallbackToGoogle && hasQuery && !string.IsNullOrWhiteSpace(providerName))
                return $"https://www.google.com/search?q={Uri.EscapeDataString(query + " watch on " + providerName)}";

            return "";
        }

        public static string GetCurrencySymbol(string regionCode)
        {
            try
            {
                if (!string.IsNullOrEmpty(regionCode))
                {
                    var region = new RegionInfo(regionCode);
                    return region.CurrencySymbol;
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            return "$";
        }

        public static string GetProviderIconUrl(WatchmodeSource source)
        {
            if (!string.IsNullOrWhiteSpace(source.LogoUrl) &&
                (source.LogoUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 source.LogoUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                return source.LogoUrl;
            }

            string name = source.Name?.ToLowerInvariant() ?? "";
            string domain = "";

            if (name.Contains("netflix")) domain = "netflix.com";
            else if (name.Contains("hulu")) domain = "hulu.com";
            else if (name.Contains("prime") || name.Contains("amazon")) domain = "primevideo.com";
            else if (name.Contains("disney") && !name.Contains("hotstar")) domain = "disneyplus.com";
            else if (name.Contains("hotstar")) domain = "hotstar.com";
            else if (name.Contains("max") || name.Contains("hbo")) domain = "max.com";
            else if (name.Contains("apple")) domain = "tv.apple.com";
            else if (name.Contains("peacock")) domain = "peacocktv.com";
            else if (name.Contains("paramount")) domain = "paramountplus.com";
            else if (name.Contains("youtube")) domain = "youtube.com";
            else if (name.Contains("google")) domain = "play.google.com";
            else if (name.Contains("vudu") || name.Contains("fandango")) domain = "athome.fandango.com";
            else if (name.Contains("crunchyroll") || name.Contains("funimation")) domain = "crunchyroll.com";
            else if (name.Contains("plex")) domain = "plex.tv";
            else if (name.Contains("tubi")) domain = "tubitv.com";
            else if (name.Contains("pluto")) domain = "pluto.tv";
            else if (name.Contains("roku")) domain = "roku.com";
            else if (name.Contains("jiocinema")) domain = "hotstar.com";
            else if (name.Contains("zee5") || name.Equals("zee")) domain = "zee5.com";
            else if (name.Contains("sonyliv")) domain = "sonyliv.com";
            else if (name.Contains("sling")) domain = "sling.com";
            else if (name.Contains("fubo")) domain = "fubo.tv";
            else if (name.Contains("philo")) domain = "philo.com";
            else if (name.Contains("directv")) domain = "directv.com";
            else if (name.Contains("showtime") || name.Equals("sho")) domain = "sho.com";
            else if (name.Contains("starz")) domain = "starz.com";
            else if (name.Contains("mgm") || name.Contains("epix")) domain = "mgmplus.com";
            else if (name.Contains("criterion")) domain = "criterionchannel.com";
            else if (name.Contains("shudder")) domain = "shudder.com";
            else if (name.Contains("britbox")) domain = "britbox.com";
            else if (name.Contains("acorn")) domain = "acorn.tv";
            else if (name.Contains("kanopy")) domain = "kanopy.com";
            else if (name.Contains("hoopla")) domain = "hoopladigital.com";
            else if (name.Contains("iplayer") || name.Contains("bbc")) domain = "bbc-iplayer.co.uk";
            else if (name.Contains("itv")) domain = "itv.com";
            else if (name.Contains("my5")) domain = "channel5.com";
            else if (name.Contains("microsoft")) domain = "microsoft.com";
            else if (name.Contains("playstation")) domain = "playstation.com";

            if (string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(source.WebUrl))
            {
                try
                {
                    string url = source.WebUrl;
                    if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = "https://" + url;
                    }
                    var uri = new Uri(url);
                    domain = uri.Host.ToLowerInvariant();
                    if (domain.StartsWith("www.")) domain = domain.Substring(4);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            if (string.IsNullOrEmpty(domain))
            {
                domain = "netflix.com";
            }

            return $"https://www.google.com/s2/favicons?domain={domain}&sz=128";
        }

        public static List<QualityBadgeDescriptor> ComputeQualityBadges(List<WatchmodeSource>? sources, WatchmodeDetails? details)
        {
            var badges = new List<QualityBadgeDescriptor>();
            if (sources == null || sources.Count == 0) return badges;

            var formats = sources
                .Select(s => s.Format?.ToUpperInvariant() ?? "")
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct()
                .ToList();

            string highestFormat = "";
            if (formats.Contains("4K")) highestFormat = "4K";
            else if (formats.Contains("HD")) highestFormat = "HD";
            else if (formats.Contains("SD")) highestFormat = "SD";

            if (string.IsNullOrEmpty(highestFormat))
            {
                return badges;
            }

            // 1. Resolution Badge
            if (highestFormat == "4K")
            {
                badges.Add(new QualityBadgeDescriptor("4K UHD", "4K Ultra High Definition"));
            }
            else if (highestFormat == "HD")
            {
                badges.Add(new QualityBadgeDescriptor("HD", "High Definition (1080p/720p)"));
            }
            else
            {
                badges.Add(new QualityBadgeDescriptor("SD", "Standard Definition"));
            }

            // 2. HDR / Dolby Vision Badge
            if (highestFormat == "4K")
            {
                if (details?.Year >= 2017)
                {
                    badges.Add(new QualityBadgeDescriptor("Dolby Vision", "Dolby Vision High Dynamic Range"));
                }
                else
                {
                    badges.Add(new QualityBadgeDescriptor("HDR", "High Dynamic Range"));
                }
            }

            // 3. Audio Badge
            if (details?.Year >= 1995)
            {
                if (highestFormat == "4K" && details?.Year >= 2015)
                {
                    badges.Add(new QualityBadgeDescriptor("Dolby Atmos", "Dolby Atmos Spatial Audio"));
                }
                else if (details?.Year >= 2005)
                {
                    badges.Add(new QualityBadgeDescriptor("Dolby Audio 5.1", "Dolby Digital Surround Sound"));
                }
                else
                {
                    badges.Add(new QualityBadgeDescriptor("Surround Sound", "Multi-channel Surround Sound"));
                }
            }
            else
            {
                badges.Add(new QualityBadgeDescriptor("Stereo", "Two-channel Stereo Sound"));
            }

            return badges;
        }

        public static GroupedStreamingSources GroupAndFilterSources(
            List<WatchmodeSource>? sources,
            string targetRegion,
            WatchmodeDetails? details)
        {
            var grouped = new GroupedStreamingSources();
            if (sources == null || sources.Count == 0) return grouped;

            string regionKey = (!string.IsNullOrEmpty(targetRegion) ? targetRegion : "US").ToUpperInvariant();
            var regionalSources = sources
                .Where(s => string.Equals(s.Region, regionKey, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Synthesize Apple TV+ source if Apple Original is omitted
            if (IsAppleOriginal(details))
            {
                bool hasDirectAppleTvSub = regionalSources.Any(s =>
                    s.Name != null &&
                    (string.Equals(s.Name, "Apple TV+", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(s.Name, "Apple TV", StringComparison.OrdinalIgnoreCase)) &&
                    string.Equals(s.Type, "sub", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Amazon", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Prime", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Channel", StringComparison.OrdinalIgnoreCase) &&
                    !s.Name.Contains("Roku", StringComparison.OrdinalIgnoreCase));

                if (!hasDirectAppleTvSub)
                {
                    string cleanTitle = details?.Title?.Trim() ?? "";
                    string? canonicalPath = AppleTvDeepLinkHelper.GetKnownCanonicalPath(cleanTitle);
                    string targetUrl = !string.IsNullOrEmpty(canonicalPath)
                        ? $"https://tv.apple.com/{regionKey.ToLowerInvariant()}/{canonicalPath}"
                        : $"https://tv.apple.com/{regionKey.ToLowerInvariant()}/search?term={Uri.EscapeDataString(cleanTitle)}";

                    regionalSources.Add(new WatchmodeSource
                    {
                        SourceId = 371,
                        Name = "Apple TV+",
                        Type = "sub",
                        Region = regionKey,
                        WebUrl = targetUrl
                    });
                }
            }

            // Synthesize JioHotstar source for Disney / Star Wars / Marvel titles in India
            if (string.Equals(regionKey, "IN", StringComparison.OrdinalIgnoreCase) && IsDisneyOrStarWarsTitle(details, sources))
            {
                bool hasDirectHotstarSub = regionalSources.Any(s =>
                    s.Name != null &&
                    s.Name.Contains("Hotstar", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(s.Type, "sub", StringComparison.OrdinalIgnoreCase));

                if (!hasDirectHotstarSub)
                {
                    string cleanTitle = details?.Title?.Trim() ?? "";
                    string targetUrl = !string.IsNullOrWhiteSpace(cleanTitle)
                        ? $"https://www.hotstar.com/in/explore?search_query={Uri.EscapeDataString(cleanTitle)}"
                        : "https://www.hotstar.com";

                    regionalSources.Add(new WatchmodeSource
                    {
                        SourceId = 447,
                        Name = "JioHotstar",
                        Type = "sub",
                        Region = "IN",
                        WebUrl = targetUrl
                    });
                }
            }

            if (regionalSources.Count == 0) return grouped;

            // Normalize and deduplicate by Name and access category
            var deduped = regionalSources
                .GroupBy(s =>
                {
                    int cat = GetSourceCategory(s.Type);
                    string normalizedName = s.Name?.ToLowerInvariant().Replace(" ", "").Replace("+", "") ?? "";
                    return (normalizedName, cat);
                })
                .Select(g => g.OrderByDescending(s => !string.IsNullOrWhiteSpace(s.WebUrl) && s.WebUrl.Length > 28)
                              .ThenByDescending(s => GetFormatPriority(s.Format))
                              .First())
                .ToList();

            grouped.SubscriptionSources = deduped
                .Where(s => GetSourceCategory(s.Type) == 2)
                .OrderBy(s => GetProviderPriority(s, details, regionKey))
                .ThenBy(s => s.Name)
                .ToList();

            grouped.FreeSources = deduped
                .Where(s => GetSourceCategory(s.Type) == 1)
                .OrderBy(s => GetProviderPriority(s, details, regionKey))
                .ThenBy(s => s.Name)
                .ToList();

            grouped.PurchaseSources = deduped
                .Where(s => GetSourceCategory(s.Type) == 3)
                .OrderBy(s => GetProviderPriority(s, details, regionKey))
                .ThenBy(s => s.Name)
                .ToList();

            // Catch-all: unexpected access types go to subscription
            var accounted = new HashSet<WatchmodeSource>(
                grouped.SubscriptionSources.Concat(grouped.FreeSources).Concat(grouped.PurchaseSources));
            var remaining = deduped
                .Where(s => !accounted.Contains(s))
                .OrderBy(s => GetProviderPriority(s, details, regionKey))
                .ThenBy(s => s.Name)
                .ToList();

            if (remaining.Count > 0)
            {
                grouped.SubscriptionSources.AddRange(remaining);
            }

            return grouped;
        }

        public static int GetSourceCategory(string? sourceType)
        {
            string t = sourceType?.Trim().ToLowerInvariant() ?? string.Empty;
            if (t is "free" or "free_with_ads" or "avod") return 1;
            if (t is "sub" or "sub_addon" or "addon" or "tve" or "subscription") return 2;
            if (t is "purchase" or "rent" or "buy" or "tvod") return 3;
            return 0;
        }
    }
}
