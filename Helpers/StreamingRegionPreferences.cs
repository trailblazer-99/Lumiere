using System;
using System.Collections.Generic;
using System.Linq;

namespace LumiereMediaPlayer.Helpers
{
    public record RegionQuickActionDescriptor(
        string SurpriseToolTip
    );

    public record RegionQuickFilterDescriptor(
        string TopRatedLabel,
        string TopRatedToolTip,
        string FreeLabel,
        string FreeToolTip
    );

    /// <summary>
    /// Centralized engine providing region-preferential configurations for Movies and TV Shows.
    /// Handles services, genres, access types, ratings, sorting, quick actions, and quick filters.
    /// </summary>
    public static class StreamingRegionPreferences
    {
        // ── 1. SERVICE / PROVIDERS ────────────────────────────────────────────────────────────

        private static readonly Dictionary<string, string> GlobalProviderIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            // Global / Multi-Region
            { "Netflix", "203" },
            { "Prime Video", "26" },
            { "Disney+", "372" },
            { "Apple TV+", "371" },
            { "Crunchyroll", "376" },
            { "Paramount+", "444" },
            { "YouTube", "398" },

            // US
            { "Max", "387" },
            { "Hulu", "157" },
            { "Peacock", "389" },
            { "Tubi", "73" },
            { "Pluto TV", "300" },

            // India (IN)
            { "JioHotstar", "447" },
            { "Hotstar", "447" },
            { "JioCinema", "447" },
            { "SonyLIV", "459" },
            { "ZEE5", "450" },

            // United Kingdom (GB)
            { "BBC iPlayer", "108" },
            { "ITVX", "113" },
            { "Channel 4", "114" },
            { "NOW", "395" },
            { "Discovery+", "445" },

            // Canada (CA)
            { "Crave", "380" },
            { "CBC Gem", "390" },

            // Australia (AU)
            { "Stan", "383" },
            { "Binge", "443" },
            { "ABC iview", "115" }
        };

        public static List<string> GetProviderOptions(string region)
        {
            string reg = NormalizeRegion(region);
            return reg switch
            {
                "IN" => new List<string>
                {
                    "All Services", "JioHotstar", "JioCinema", "Prime Video", "Netflix", "SonyLIV", "ZEE5", "Apple TV+", "Crunchyroll"
                },
                "GB" => new List<string>
                {
                    "All Services", "BBC iPlayer", "ITVX", "Channel 4", "NOW", "Netflix", "Prime Video", "Disney+", "Apple TV+", "Paramount+", "Crunchyroll"
                },
                "CA" => new List<string>
                {
                    "All Services", "Crave", "CBC Gem", "Netflix", "Prime Video", "Disney+", "Apple TV+", "Paramount+", "Tubi", "Crunchyroll"
                },
                "AU" => new List<string>
                {
                    "All Services", "Stan", "Binge", "ABC iview", "Netflix", "Prime Video", "Disney+", "Apple TV+", "Paramount+", "Crunchyroll"
                },
                _ => new List<string> // US / Default
                {
                    "All Services", "Netflix", "Prime Video", "Disney+", "Max", "Hulu", "Apple TV+", "Paramount+", "Peacock", "Tubi", "Pluto TV", "Crunchyroll"
                }
            };
        }

        public static string? GetProviderId(string providerName)
        {
            if (string.IsNullOrWhiteSpace(providerName) || providerName.Equals("All Services", StringComparison.OrdinalIgnoreCase))
                return null;

            if (GlobalProviderIdMap.TryGetValue(providerName, out var id))
                return id;

            return null;
        }

        public static int GetRegionalProviderPriority(string providerName, string? region)
        {
            if (string.IsNullOrWhiteSpace(providerName)) return 50;
            string lower = providerName.ToLowerInvariant();
            string reg = NormalizeRegion(region);

            if (reg == "IN")
            {
                if (lower.Contains("hotstar")) return 1;
                if (lower.Contains("jiocinema") || lower.Contains("jio cinema")) return 2;
                if (lower.Contains("prime") || lower.Contains("amazon")) return 3;
                if (lower.Contains("netflix")) return 4;
                if (lower.Contains("sonyliv") || lower.Contains("sony liv")) return 5;
                if (lower.Contains("zee5") || lower.Contains("zee 5")) return 6;
                if (lower.Contains("apple")) return 7;
                if (lower.Contains("crunchyroll")) return 8;
                return 30;
            }
            if (reg == "GB")
            {
                if (lower.Contains("iplayer") || lower.Contains("bbc")) return 1;
                if (lower.Contains("itv")) return 2;
                if (lower.Contains("channel 4") || lower.Contains("all 4")) return 3;
                if (lower.Contains("now")) return 4;
                if (lower.Contains("netflix")) return 5;
                if (lower.Contains("prime") || lower.Contains("amazon")) return 6;
                if (lower.Contains("disney")) return 7;
                if (lower.Contains("apple")) return 8;
                if (lower.Contains("paramount")) return 9;
                return 30;
            }
            if (reg == "CA")
            {
                if (lower.Contains("crave")) return 1;
                if (lower.Contains("cbc") || lower.Contains("gem")) return 2;
                if (lower.Contains("netflix")) return 3;
                if (lower.Contains("prime") || lower.Contains("amazon")) return 4;
                if (lower.Contains("disney")) return 5;
                if (lower.Contains("apple")) return 6;
                if (lower.Contains("paramount")) return 7;
                return 30;
            }
            if (reg == "AU")
            {
                if (lower.Contains("stan")) return 1;
                if (lower.Contains("binge")) return 2;
                if (lower.Contains("iview") || lower.Contains("abc")) return 3;
                if (lower.Contains("netflix")) return 4;
                if (lower.Contains("prime") || lower.Contains("amazon")) return 5;
                if (lower.Contains("disney")) return 6;
                if (lower.Contains("apple")) return 7;
                return 30;
            }

            // US / Default
            if (lower.Contains("apple")) return 1;
            if (lower.Contains("netflix")) return 2;
            if (lower.Contains("prime") || lower.Contains("amazon")) return 3;
            if (lower.Contains("disney")) return 4;
            if (lower.Contains("max") || lower.Contains("hbo")) return 5;
            if (lower.Contains("hulu")) return 6;
            if (lower.Contains("paramount")) return 7;
            if (lower.Contains("peacock")) return 8;
            if (lower.Contains("youtube")) return 9;
            if (lower.Contains("vudu") || lower.Contains("fandango")) return 10;
            if (lower.Contains("tubi")) return 11;
            if (lower.Contains("pluto")) return 12;

            return 40;
        }

        // ── 2. TV NETWORKS ────────────────────────────────────────────────────────────────────

        private static readonly Dictionary<string, string> GlobalNetworkIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "HBO", "4" },
            { "Netflix", "233" },
            { "AMC", "1" },
            { "FX", "33" },
            { "BBC One", "6" },
            { "BBC Two", "7" },
            { "Showtime", "15" },
            { "CBS", "13" },
            { "ABC", "10" },
            { "NBC", "12" },
            { "The CW", "17" },
            { "Fox", "14" },
            { "Syfy", "27" },
            { "ITV", "8" },
            { "Channel 4", "9" },
            { "Sky Atlantic", "18" },
            { "Channel 5", "19" },
            { "Star Plus", "210" },
            { "Zee TV", "211" },
            { "Sony Entertainment", "212" },
            { "Colors", "213" },
            { "CTV", "34" },
            { "CBC", "35" },
            { "Global TV", "36" },
            { "SBS", "38" },
            { "Nine Network", "39" },
            { "Seven Network", "40" },
            { "Network 10", "41" }
        };

        public static List<string> GetNetworkOptions(string region)
        {
            string reg = NormalizeRegion(region);
            return reg switch
            {
                "IN" => new List<string>
                {
                    "All Networks", "Star Plus", "Zee TV", "Sony Entertainment", "Colors", "Netflix", "HBO", "BBC One"
                },
                "GB" => new List<string>
                {
                    "All Networks", "BBC One", "BBC Two", "ITV", "Channel 4", "Sky Atlantic", "Channel 5", "Netflix", "HBO"
                },
                "CA" => new List<string>
                {
                    "All Networks", "CTV", "CBC", "Global TV", "HBO", "Netflix", "AMC", "FX"
                },
                "AU" => new List<string>
                {
                    "All Networks", "ABC", "SBS", "Nine Network", "Seven Network", "Network 10", "HBO", "Netflix"
                },
                _ => new List<string> // US / Default
                {
                    "All Networks", "HBO", "Netflix", "AMC", "FX", "CBS", "NBC", "ABC", "Fox", "Showtime", "The CW", "Syfy"
                }
            };
        }

        public static string? GetNetworkId(string networkName)
        {
            if (string.IsNullOrWhiteSpace(networkName) || networkName.Equals("All Networks", StringComparison.OrdinalIgnoreCase))
                return null;

            if (GlobalNetworkIdMap.TryGetValue(networkName, out var id))
                return id;

            return null;
        }

        // ── 3. GENRES (ORDERED BY REGIONAL PREFERENCE) ──────────────────────────────────────────

        public static readonly Dictionary<string, int> GenreMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "Action", 1 },
            { "Adventure", 2 },
            { "Animation", 3 },
            { "Comedy", 4 },
            { "Crime", 5 },
            { "Documentary", 6 },
            { "Drama", 7 },
            { "Family", 8 },
            { "Fantasy", 9 },
            { "History", 10 },
            { "Horror", 11 },
            { "Music", 12 },
            { "Mystery", 13 },
            { "Romance", 14 },
            { "Science Fiction", 15 },
            { "Thriller", 17 },
            { "War", 18 },
            { "Western", 19 }
        };

        public static List<string> GetGenreOptions(string region)
        {
            string reg = NormalizeRegion(region);
            return reg switch
            {
                "IN" => new List<string>
                {
                    "All Genres", "Drama", "Action", "Comedy", "Romance", "Thriller", "Crime", "Music", "Family", "Fantasy", "Mystery", "Animation", "Adventure", "History", "Horror", "Science Fiction", "War", "Documentary", "Western"
                },
                "GB" => new List<string>
                {
                    "All Genres", "Crime", "Drama", "Mystery", "Comedy", "Documentary", "History", "Thriller", "Action", "Adventure", "Science Fiction", "Romance", "Family", "Animation", "War", "Horror", "Fantasy", "Music", "Western"
                },
                "CA" => new List<string>
                {
                    "All Genres", "Drama", "Comedy", "Action", "Documentary", "Science Fiction", "Thriller", "Crime", "Animation", "Adventure", "Family", "Horror", "Mystery", "Romance", "History", "Fantasy", "War", "Music", "Western"
                },
                "AU" => new List<string>
                {
                    "All Genres", "Action", "Drama", "Comedy", "Crime", "Thriller", "Documentary", "Science Fiction", "Adventure", "Horror", "Mystery", "Animation", "Family", "Romance", "War", "History", "Fantasy", "Music", "Western"
                },
                _ => new List<string> // US / Default
                {
                    "All Genres", "Action", "Comedy", "Science Fiction", "Drama", "Horror", "Animation", "Thriller", "Adventure", "Crime", "Fantasy", "Family", "Mystery", "Romance", "Documentary", "War", "History", "Music", "Western"
                }
            };
        }

        // ── 4. ACCESS TYPES ───────────────────────────────────────────────────────────────────

        public static List<string> GetAccessTypeOptions(string region)
        {
            string reg = NormalizeRegion(region);
            return reg switch
            {
                "IN" => new List<string>
                {
                    "All Access Types", "Free (AVOD)", "Subscription", "Rent or Buy"
                },
                "GB" => new List<string>
                {
                    "All Access Types", "Subscription", "Free to Stream", "Rent or Buy"
                },
                "CA" or "AU" => new List<string>
                {
                    "All Access Types", "Subscription", "Free to Stream", "Rent or Buy"
                },
                _ => new List<string> // US / Default
                {
                    "All Access Types", "Subscription", "Free with Ads", "Rent or Buy"
                }
            };
        }

        public static string MapAccessTypeToWatchmodeParam(string accessType)
        {
            if (string.IsNullOrWhiteSpace(accessType) || accessType.StartsWith("All", StringComparison.OrdinalIgnoreCase))
                return "sub,free,rent,buy";

            if (accessType.Contains("Free", StringComparison.OrdinalIgnoreCase))
                return "free";

            if (accessType.Equals("Subscription", StringComparison.OrdinalIgnoreCase))
                return "sub";

            if (accessType.Contains("Rent", StringComparison.OrdinalIgnoreCase) || accessType.Contains("Buy", StringComparison.OrdinalIgnoreCase))
                return "rent,buy";

            return "sub,free,rent,buy";
        }

        // ── 5. RATINGS (SCORE & REGIONAL CERTIFICATION) ────────────────────────────────────────

        public static List<string> GetRatingOptions(string region, bool isTvShow = false)
        {
            string reg = NormalizeRegion(region);
            var baseOptions = new List<string>
            {
                "All Ratings",
                "⭐ Top Rated (8.0+)",
                "⭐ Highly Rated (7.0+)",
                "⭐ Popular (6.0+)"
            };

            switch (reg)
            {
                case "IN":
                    baseOptions.Add("Universal (U)");
                    baseOptions.Add("Guidance (UA 7+ / 13+)");
                    baseOptions.Add("Young Adults (UA 16+)");
                    baseOptions.Add("Adults Only (A)");
                    break;

                case "GB":
                    baseOptions.Add("Universal (U / PG)");
                    baseOptions.Add("Teens (12 / 12A)");
                    baseOptions.Add("Older Teens (15)");
                    baseOptions.Add("Adults (18)");
                    break;

                case "CA":
                    baseOptions.Add("General (G / PG)");
                    baseOptions.Add("Teens (14A)");
                    baseOptions.Add("Mature (18A / R)");
                    break;

                case "AU":
                    baseOptions.Add("General (G / PG)");
                    baseOptions.Add("Mature Guidance (M)");
                    baseOptions.Add("Restricted (MA 15+ / R 18+)");
                    break;

                default: // US
                    if (isTvShow)
                    {
                        baseOptions.Add("Family (TV-G / TV-PG)");
                        baseOptions.Add("Teens (TV-14)");
                        baseOptions.Add("Mature (TV-MA)");
                    }
                    else
                    {
                        baseOptions.Add("Family (G / PG)");
                        baseOptions.Add("Teens (PG-13)");
                        baseOptions.Add("Mature (R / NC-17)");
                    }
                    break;
            }

            return baseOptions;
        }

        public static double? ParseMinUserRating(string ratingOption)
        {
            if (string.IsNullOrWhiteSpace(ratingOption)) return null;

            if (ratingOption.Contains("8.0")) return 8.0;
            if (ratingOption.Contains("7.0")) return 7.0;
            if (ratingOption.Contains("6.0")) return 6.0;

            return null;
        }

        public static bool MatchesCertification(string? ageRating, string selectedOption, string region)
        {
            if (string.IsNullOrWhiteSpace(selectedOption) || selectedOption.StartsWith("All", StringComparison.OrdinalIgnoreCase) || selectedOption.Contains("⭐"))
                return true;

            if (string.IsNullOrWhiteSpace(ageRating))
                return true; // Don't exclude items with missing rating data

            string clean = ageRating.ToUpperInvariant().Trim();
            string opt = selectedOption.ToLowerInvariant();

            // Universal / Family / General
            if (opt.Contains("universal") || opt.Contains("family") || opt.Contains("general"))
            {
                return clean.Contains("G") || clean.Contains("PG") || clean.Contains("TV-Y") || clean.Contains("TV-G") || clean.Contains("U");
            }

            // Teens / Guidance / 12 / 14
            if (opt.Contains("teens") || opt.Contains("guidance") || opt.Contains("12") || opt.Contains("14"))
            {
                return clean.Contains("PG-13") || clean.Contains("TV-14") || clean.Contains("12") || clean.Contains("14") || clean.Contains("UA") || clean.Contains("M");
            }

            // Older Teens / 15 / 16
            if (opt.Contains("older teens") || opt.Contains("15") || opt.Contains("16"))
            {
                return clean.Contains("15") || clean.Contains("16") || clean.Contains("MA");
            }

            // Mature / Adults / Restricted / 18
            if (opt.Contains("mature") || opt.Contains("adults") || opt.Contains("restricted") || opt.Contains("18"))
            {
                return clean.Contains("R") || clean.Contains("NC-17") || clean.Contains("TV-MA") || clean.Contains("18") || clean.Contains("A");
            }

            return true;
        }

        // ── 6. SORT BY ────────────────────────────────────────────────────────────────────────

        public static List<string> GetSortOptions(string region = "")
        {
            return new List<string>
            {
                "Popularity", "Trending Now", "New Releases", "Highest Rated", "Classic Releases"
            };
        }

        public static string MapSortOptionToWatchmodeParam(string sortOption)
        {
            if (string.IsNullOrWhiteSpace(sortOption)) return "popularity_desc";
            string lower = sortOption.ToLowerInvariant();

            if (lower.Contains("new") || lower.Contains("release date")) return "release_date_desc";
            if (lower.Contains("highest") || lower.Contains("user rating")) return "user_rating_desc";
            if (lower.Contains("classic")) return "release_date_asc";

            return "popularity_desc";
        }

        // ── 7. QUICK ACTIONS & QUICK FILTERS ──────────────────────────────────────────────────

        public static RegionQuickActionDescriptor GetQuickActions(string region, bool isTvShow = false)
        {
            string contentType = isTvShow ? "Show" : "Movie";
            string reg = NormalizeRegion(region);
            string regionName = reg switch
            {
                "IN" => "Indian / Regional",
                "GB" => "UK / British",
                "CA" => "Canadian",
                "AU" => "Australian",
                _ => ""
            };

            string tooltip = string.IsNullOrEmpty(regionName)
                ? $"Surprise Me (Pick a Random {contentType})"
                : $"Surprise Me (Pick a Random {regionName} {contentType})";

            return new RegionQuickActionDescriptor(SurpriseToolTip: tooltip);
        }

        public static RegionQuickFilterDescriptor GetQuickFilters(string region, bool isTvShow = false)
        {
            string reg = NormalizeRegion(region);
            string contentPlural = isTvShow ? "Shows" : "Movies";

            return reg switch
            {
                "IN" => new RegionQuickFilterDescriptor(
                    TopRatedLabel: "Top Rated",
                    TopRatedToolTip: $"Show 8.0+ Rated {contentPlural}",
                    FreeLabel: "Free Streams",
                    FreeToolTip: $"Show Free to Stream (AVOD) {contentPlural} in India"
                ),
                "GB" => new RegionQuickFilterDescriptor(
                    TopRatedLabel: "Top Rated",
                    TopRatedToolTip: $"Show 8.0+ Rated {contentPlural}",
                    FreeLabel: "Free on iPlayer",
                    FreeToolTip: $"Show Free to Stream {contentPlural} in the UK"
                ),
                "CA" => new RegionQuickFilterDescriptor(
                    TopRatedLabel: "Top Rated",
                    TopRatedToolTip: $"Show 8.0+ Rated {contentPlural}",
                    FreeLabel: "Free on Gem",
                    FreeToolTip: $"Show Free to Stream {contentPlural} in Canada"
                ),
                "AU" => new RegionQuickFilterDescriptor(
                    TopRatedLabel: "Top Rated",
                    TopRatedToolTip: $"Show 8.0+ Rated {contentPlural}",
                    FreeLabel: "Free on iview",
                    FreeToolTip: $"Show Free to Stream {contentPlural} in Australia"
                ),
                _ => new RegionQuickFilterDescriptor(
                    TopRatedLabel: "Top Rated",
                    TopRatedToolTip: $"Show 8.0+ Rated {contentPlural}",
                    FreeLabel: "Free with Ads",
                    FreeToolTip: $"Show Free to Stream (AVOD) {contentPlural}"
                )
            };
        }

        private static readonly Dictionary<string, int> GlobalTmdbProviderIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "Netflix", 8 },
            { "Prime Video", 9 },
            { "Amazon Prime Video", 119 },
            { "Disney+", 337 },
            { "Apple TV+", 350 },
            { "Crunchyroll", 283 },
            { "Paramount+", 531 },
            { "YouTube", 192 },
            { "Max", 1899 },
            { "Hulu", 15 },
            { "Peacock", 386 },
            { "Tubi", 73 },
            { "Pluto TV", 300 },
            { "JioHotstar", 2336 },
            { "Hotstar", 122 },
            { "JioCinema", 220 },
            { "SonyLIV", 237 },
            { "ZEE5", 232 },
            { "BBC iPlayer", 38 },
            { "ITVX", 41 },
            { "Channel 4", 103 },
            { "NOW", 39 },
            { "Discovery+", 520 },
            { "Crave", 230 },
            { "CBC Gem", 314 },
            { "Stan", 21 },
            { "Binge", 385 },
            { "ABC iview", 132 }
        };

        private static readonly Dictionary<string, int> GlobalTmdbNetworkIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "HBO", 49 },
            { "Netflix", 213 },
            { "AMC", 174 },
            { "FX", 88 },
            { "BBC One", 4 },
            { "BBC Two", 332 },
            { "Showtime", 67 },
            { "CBS", 16 },
            { "ABC", 2 },
            { "NBC", 6 },
            { "The CW", 71 },
            { "Fox", 19 },
            { "Syfy", 77 },
            { "ITV", 9 },
            { "Channel 4", 26 },
            { "Sky Atlantic", 1063 },
            { "Channel 5", 99 },
            { "Star Plus", 277 },
            { "Zee TV", 1133 },
            { "Colors", 1558 },
            { "CTV", 110 },
            { "CBC", 23 },
            { "Global TV", 109 },
            { "SBS", 234 },
            { "Nine Network", 45 },
            { "Seven Network", 118 },
            { "Network 10", 44 }
        };

        private static readonly Dictionary<string, int> TmdbMovieGenreIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "Action", 28 }, { "Adventure", 12 }, { "Animation", 16 }, { "Comedy", 35 },
            { "Crime", 80 }, { "Documentary", 99 }, { "Drama", 18 }, { "Family", 10751 },
            { "Fantasy", 14 }, { "History", 36 }, { "Horror", 27 }, { "Music", 10402 },
            { "Mystery", 9648 }, { "Romance", 10749 }, { "Science Fiction", 878 },
            { "Thriller", 53 }, { "War", 10752 }, { "Western", 37 }
        };

        private static readonly Dictionary<string, int> TmdbTvGenreIdMap = new(StringComparer.OrdinalIgnoreCase)
        {
            { "Action", 10759 }, { "Adventure", 10759 }, { "Animation", 16 }, { "Comedy", 35 },
            { "Crime", 80 }, { "Documentary", 99 }, { "Drama", 18 }, { "Family", 10751 },
            { "Fantasy", 10765 }, { "History", 36 }, { "Horror", 9648 }, { "Music", 10402 },
            { "Mystery", 9648 }, { "Romance", 10749 }, { "Science Fiction", 10765 },
            { "Thriller", 80 }, { "War", 10768 }, { "Western", 37 }
        };

        public static string? GetTmdbProviderId(string? providerName, string? region = null)
        {
            if (string.IsNullOrWhiteSpace(providerName) || providerName.Equals("All Services", StringComparison.OrdinalIgnoreCase))
                return null;

            if (string.Equals(NormalizeIsoRegion(region), "IN", StringComparison.OrdinalIgnoreCase) &&
                providerName.Equals("Prime Video", StringComparison.OrdinalIgnoreCase))
            {
                return "119";
            }

            return GlobalTmdbProviderIdMap.TryGetValue(providerName.Trim(), out int id) ? id.ToString() : null;
        }

        public static int? GetTmdbNetworkId(string? networkName)
        {
            if (string.IsNullOrWhiteSpace(networkName) || networkName.Equals("All Networks", StringComparison.OrdinalIgnoreCase))
                return null;

            return GlobalTmdbNetworkIdMap.TryGetValue(networkName.Trim(), out int id) ? id : null;
        }

        public static int? GetTmdbGenreId(string? genreName, bool isTvShow)
        {
            if (string.IsNullOrWhiteSpace(genreName) || genreName.Equals("All Genres", StringComparison.OrdinalIgnoreCase))
                return null;

            var map = isTvShow ? TmdbTvGenreIdMap : TmdbMovieGenreIdMap;
            return map.TryGetValue(genreName.Trim(), out int id) ? id : null;
        }

        public static int? MapWatchmodeGenreIdToTmdb(int watchmodeGenreId, bool isTvShow)
        {
            var pair = GenreMap.FirstOrDefault(kvp => kvp.Value == watchmodeGenreId);
            if (string.IsNullOrEmpty(pair.Key)) return null;
            return GetTmdbGenreId(pair.Key, isTvShow);
        }

        public static string MapAccessTypeToTmdbMonetization(string? accessType)
        {
            if (string.IsNullOrWhiteSpace(accessType) || accessType.StartsWith("All", StringComparison.OrdinalIgnoreCase))
                return "flatrate|free|ads|rent|buy";
            if (accessType.Contains("Free", StringComparison.OrdinalIgnoreCase))
                return "free|ads";
            if (accessType.Equals("Subscription", StringComparison.OrdinalIgnoreCase))
                return "flatrate";
            if (accessType.Contains("Rent", StringComparison.OrdinalIgnoreCase) || accessType.Contains("Buy", StringComparison.OrdinalIgnoreCase))
                return "rent|buy";
            return "flatrate|free|ads|rent|buy";
        }

        public static (string? Country, string? Certification) GetTmdbCertificationFilter(string? selectedOption, string? region, bool isTvShow)
        {
            if (string.IsNullOrWhiteSpace(selectedOption) ||
                selectedOption.StartsWith("All", StringComparison.OrdinalIgnoreCase) ||
                selectedOption.Contains("⭐"))
            {
                return (null, null);
            }

            string opt = selectedOption.ToLowerInvariant();
            string bucket = NormalizeRegion(region);

            if (isTvShow)
            {
                if (opt.Contains("family")) return ("US", "TV-G|TV-PG");
                if (opt.Contains("teens")) return ("US", "TV-14");
                if (opt.Contains("mature") || opt.Contains("restricted") || opt.Contains("adults")) return ("US", "TV-MA");
                return (null, null);
            }

            return bucket switch
            {
                "IN" => opt.Contains("universal") ? ("IN", "U")
                      : opt.Contains("guidance") ? ("IN", "UA|U/A 13+|UA 13+")
                      : opt.Contains("young") ? ("IN", "UA 16+|U/A 16+")
                      : opt.Contains("adults") ? ("IN", "A")
                      : (null, null),
                "GB" => opt.Contains("universal") ? ("GB", "U|PG")
                      : opt.Contains("older") ? ("GB", "15")
                      : opt.Contains("teens") ? ("GB", "12|12A")
                      : opt.Contains("adults") ? ("GB", "18")
                      : (null, null),
                "CA" => opt.Contains("general") ? ("CA", "G|PG")
                      : opt.Contains("teens") ? ("CA", "14A")
                      : opt.Contains("mature") ? ("CA", "18A|R")
                      : (null, null),
                "AU" => opt.Contains("general") ? ("AU", "G|PG")
                      : opt.Contains("mature") ? ("AU", "M")
                      : opt.Contains("restricted") ? ("AU", "MA 15+|R 18+")
                      : (null, null),
                _ => opt.Contains("family") ? ("US", "G|PG")
                   : opt.Contains("teens") ? ("US", "PG-13")
                   : opt.Contains("mature") ? ("US", "R|NC-17")
                   : (null, null)
            };
        }

        public static bool IsTrendingSort(string? sortOption)
        {
            return !string.IsNullOrWhiteSpace(sortOption) &&
                   sortOption.Contains("trending", StringComparison.OrdinalIgnoreCase);
        }

        public static string MapSortOptionToTmdbParam(string? sortOption, bool isTvShow)
        {
            if (string.IsNullOrWhiteSpace(sortOption)) return "popularity.desc";
            string lower = sortOption.ToLowerInvariant();
            string dateField = isTvShow ? "first_air_date" : "primary_release_date";

            if (lower.Contains("new") || lower.Contains("release date")) return $"{dateField}.desc";
            if (lower.Contains("highest") || lower.Contains("user rating")) return "vote_average.desc";
            if (lower.Contains("classic")) return $"{dateField}.asc";

            return "popularity.desc";
        }

        public static string NormalizeIsoRegion(string? region)
        {
            return LumiereMediaPlayer.Services.Streaming.RegionHelper.NormalizeIsoRegion(region);
        }

        public static string NormalizeRegion(string? region)
        {
            if (string.IsNullOrWhiteSpace(region)) return "US";
            var upper = region.Trim().ToUpperInvariant();
            if (upper is "US" or "GB" or "IN" or "CA" or "AU") return upper;
            return "US";
        }

        // ── MUSIC STREAMING REGIONAL PREFERENCES ─────────────────────────────────────────────

        public sealed record MusicGenreDescriptor(string Name, int ITunesGenreId, int DeezerGenreId, string SearchTerm);

        private static readonly Dictionary<string, MusicGenreDescriptor> MusicGenreMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Pop"] = new("Pop", 14, 132, "pop"),
            ["Rock"] = new("Rock", 21, 152, "rock"),
            ["Hip-Hop"] = new("Hip-Hop", 18, 116, "hip hop"),
            ["Electronic"] = new("Electronic", 7, 106, "electronic"),
            ["Dance"] = new("Dance", 17, 113, "dance"),
            ["R&B/Soul"] = new("R&B/Soul", 15, 165, "r&b"),
            ["Alternative"] = new("Alternative", 20, 85, "alternative"),
            ["Soundtrack"] = new("Soundtrack", 16, 173, "soundtrack"),
            ["Classical"] = new("Classical", 5, 98, "classical"),
            ["Jazz"] = new("Jazz", 11, 129, "jazz"),
            ["Country"] = new("Country", 6, 84, "country"),
            ["Metal"] = new("Metal", 1153, 464, "metal"),
            ["Reggae"] = new("Reggae", 24, 144, "reggae"),
            ["Indian / Bollywood"] = new("Indian / Bollywood", 1262, 81, "bollywood hindi"),
            ["Tamil"] = new("Tamil", 1264, 81, "tamil"),
            ["Punjabi"] = new("Punjabi", 1265, 81, "punjabi"),
            ["K-Pop"] = new("K-Pop", 51, 16, "k-pop"),
            ["J-Pop"] = new("J-Pop", 27, 16, "j-pop"),
            ["Latin"] = new("Latin", 12, 197, "latin")
        };

        public static List<string> GetMusicGenresForRegion(string? region)
        {
            string iso = NormalizeIsoRegion(region);
            return iso switch
            {
                "IN" => new List<string>
                {
                    "All Genres", "Indian / Bollywood", "Tamil", "Punjabi", "Pop", "Hip-Hop", "Rock",
                    "Soundtrack", "Electronic", "Dance", "R&B/Soul", "Classical", "Jazz", "K-Pop"
                },
                "GB" => new List<string>
                {
                    "All Genres", "Pop", "Rock", "Hip-Hop", "Electronic", "Dance", "Alternative",
                    "R&B/Soul", "Classical", "Jazz", "Metal", "Reggae", "Indian / Bollywood"
                },
                "JP" or "KR" => new List<string>
                {
                    "All Genres", "K-Pop", "J-Pop", "Pop", "Rock", "Hip-Hop", "Electronic",
                    "Dance", "R&B/Soul", "Soundtrack", "Classical", "Jazz"
                },
                "BR" or "MX" or "ES" => new List<string>
                {
                    "All Genres", "Latin", "Pop", "Rock", "Hip-Hop", "Electronic", "Dance",
                    "R&B/Soul", "Alternative", "Classical", "Jazz", "Reggae"
                },
                _ => new List<string>
                {
                    "All Genres", "Pop", "Rock", "Hip-Hop", "Electronic", "Dance", "R&B/Soul",
                    "Alternative", "Country", "Soundtrack", "Classical", "Jazz", "Metal", "Latin", "K-Pop"
                }
            };
        }

        public static MusicGenreDescriptor? ResolveMusicGenre(string? genreName)
        {
            if (string.IsNullOrWhiteSpace(genreName) || genreName.Equals("All Genres", StringComparison.OrdinalIgnoreCase))
                return null;
            return MusicGenreMap.TryGetValue(genreName.Trim(), out var d) ? d : null;
        }

        public static List<string> GetMusicSortOptions() => new()
        {
            "Popularity",
            "Newest Releases",
            "Title (A-Z)",
            "Duration"
        };

        public static string GetMusicSurpriseSeedQuery(string? region, int indexSeed)
        {
            string iso = NormalizeIsoRegion(region);
            string[] pool = iso switch
            {
                "IN" => new[] { "Arijit Singh", "Anirudh Ravichander", "A. R. Rahman", "Shreya Ghoshal", "Diljit Dosanjh", "Pritam" },
                "GB" => new[] { "Dua Lipa", "Coldplay", "Ed Sheeran", "Arctic Monkeys", "Fred again..", "RAYE" },
                _ => new[] { "The Weeknd", "Billie Eilish", "Kendrick Lamar", "Sabrina Carpenter", "Daft Punk", "Taylor Swift" }
            };
            return pool[Math.Abs(indexSeed) % pool.Length];
        }

        public static string GetDefaultPlaylistQueryForRegion(string? region)
        {
            string iso = NormalizeIsoRegion(region);
            return iso switch
            {
                "IN" => "top india bollywood",
                "GB" => "uk top hits",
                "JP" => "top japan",
                "KR" => "k-pop hits",
                "FR" => "top france",
                "DE" => "top germany",
                _ => "today top hits"
            };
        }
    }
}
