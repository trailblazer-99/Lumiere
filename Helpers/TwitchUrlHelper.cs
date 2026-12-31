using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure URL-only router and formatting helper for ToS-compliant Native &lt;-&gt; Web Twitch handoff.
/// Never reads DOM state; operates exclusively on canonical URLs and official query parameters.
/// </summary>
public static partial class TwitchUrlHelper
{
    public const string TwitchHomeUrl = "https://www.twitch.tv";
    public const string HostedEmbedBaseUrl = "https://trailblazer-99.github.io/Lumiere/embed/twitch.html";
    public const string HostedEmbedParentDomain = "trailblazer-99.github.io";
    public const string LocalEmbedVirtualHost = "twitch-embed.lumiere.local";
    public const string LocalEmbedBaseUrl = "https://twitch-embed.lumiere.local/twitch.html";

    private static readonly HashSet<string> ReservedTopLevelPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "activate",
        "annual-recap",
        "bits",
        "downloads",
        "drops",
        "friends",
        "inventory",
        "jobs",
        "login",
        "messages",
        "moderator",
        "p",
        "payments",
        "popout",
        "predictions",
        "prime",
        "products",
        "security",
        "settings",
        "signup",
        "store",
        "subs",
        "subscriptions",
        "turbo",
        "u",
        "wallet"
    };

    private static readonly Dictionary<string, string> UnsupportedReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["drops"] = "Drops progress and claiming are available in Web mode only (not exposed by Twitch Helix).",
        ["inventory"] = "Drops inventory is available in Web mode only.",
        ["subscriptions"] = "Managing subscriptions and gifts is available in Web mode only.",
        ["subs"] = "Managing subscriptions and gifts is available in Web mode only.",
        ["wallet"] = "Wallet, Bits, and checkout are available in Web mode only.",
        ["payments"] = "Billing and payments are available in Web mode only.",
        ["bits"] = "Bits checkout and cheering purchases are available in Web mode only.",
        ["predictions"] = "Viewer predictions are available in Web mode only.",
        ["settings"] = "Twitch account settings are available in Web mode only.",
        ["turbo"] = "Twitch Turbo management is available in Web mode only.",
        ["prime"] = "Prime Gaming features are available in Web mode only.",
        ["moderator"] = "Mod View is available in Web mode."
    };

    public static bool IsTwitchHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        string normalized = host.Trim().ToLowerInvariant();
        return normalized.Equals("twitch.tv", StringComparison.Ordinal) ||
               normalized.EndsWith(".twitch.tv", StringComparison.Ordinal);
    }

    public static TwitchRoute ParseUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            !IsTwitchHost(uri.Host))
        {
            return new TwitchRoute(TwitchRouteKind.Live, OriginalWebUrl: TwitchHomeUrl);
        }

        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQueryString(uri.Query);

        // clips.twitch.tv/<slug>
        if (host.Equals("clips.twitch.tv", StringComparison.Ordinal))
        {
            if (segments.Length >= 1 && !string.IsNullOrWhiteSpace(segments[0]))
            {
                return new TwitchRoute(
                    TwitchRouteKind.Clip,
                    ClipSlug: segments[0],
                    OriginalWebUrl: uri.ToString());
            }

            return new TwitchRoute(TwitchRouteKind.Live, OriginalWebUrl: TwitchHomeUrl);
        }

        if (segments.Length == 0)
        {
            return new TwitchRoute(TwitchRouteKind.Live, OriginalWebUrl: uri.ToString());
        }

        string first = segments[0];

        // /videos/<id>?t=1h2m3s
        if (first.Equals("videos", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length >= 2 && IsNumericId(segments[1]))
            {
                int? ts = query.TryGetValue("t", out string? tRaw) ? ParseTwitchTimestamp(tRaw) : null;
                return new TwitchRoute(
                    TwitchRouteKind.Video,
                    VideoId: segments[1],
                    TimestampSeconds: ts,
                    OriginalWebUrl: uri.ToString());
            }

            return new TwitchRoute(TwitchRouteKind.Live, OriginalWebUrl: uri.ToString());
        }

        // /search?term=...
        if (first.Equals("search", StringComparison.OrdinalIgnoreCase))
        {
            query.TryGetValue("term", out string? term);
            return new TwitchRoute(
                TwitchRouteKind.Search,
                SearchQuery: string.IsNullOrWhiteSpace(term) ? null : term,
                OriginalWebUrl: uri.ToString());
        }

        // /directory/...
        if (first.Equals("directory", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length == 1)
            {
                return new TwitchRoute(TwitchRouteKind.Browse, OriginalWebUrl: uri.ToString());
            }

            if (segments[1].Equals("following", StringComparison.OrdinalIgnoreCase))
            {
                return new TwitchRoute(TwitchRouteKind.Following, OriginalWebUrl: uri.ToString());
            }

            if (segments.Length >= 3 &&
                (segments[1].Equals("category", StringComparison.OrdinalIgnoreCase) ||
                 segments[1].Equals("game", StringComparison.OrdinalIgnoreCase)))
            {
                string rawCat = Uri.UnescapeDataString(segments[2]);
                return new TwitchRoute(
                    TwitchRouteKind.Category,
                    CategorySlugOrId: rawCat,
                    CategoryDisplayName: PrettifySlug(rawCat),
                    OriginalWebUrl: uri.ToString());
            }

            return new TwitchRoute(TwitchRouteKind.Browse, OriginalWebUrl: uri.ToString());
        }

        // /<broadcaster>/clip/<slug>
        if (segments.Length >= 3 && segments[1].Equals("clip", StringComparison.OrdinalIgnoreCase))
        {
            return new TwitchRoute(
                TwitchRouteKind.Clip,
                ChannelLogin: first.ToLowerInvariant(),
                ClipSlug: segments[2],
                OriginalWebUrl: uri.ToString());
        }

        // /<broadcaster>/videos
        if (segments.Length >= 2 && segments[1].Equals("videos", StringComparison.OrdinalIgnoreCase) && !ReservedTopLevelPaths.Contains(first))
        {
            return new TwitchRoute(
                TwitchRouteKind.Channel,
                ChannelLogin: first.ToLowerInvariant(),
                OriginalWebUrl: uri.ToString());
        }

        // /<broadcaster>/about or /<broadcaster>/schedule -> open channel view
        if (segments.Length >= 2 &&
            (segments[1].Equals("about", StringComparison.OrdinalIgnoreCase) ||
             segments[1].Equals("schedule", StringComparison.OrdinalIgnoreCase) ||
             segments[1].Equals("home", StringComparison.OrdinalIgnoreCase)) &&
            !ReservedTopLevelPaths.Contains(first))
        {
            return new TwitchRoute(
                TwitchRouteKind.Channel,
                ChannelLogin: first.ToLowerInvariant(),
                OriginalWebUrl: uri.ToString());
        }

        // Reserved Web-only routes (Drops, Channel Points/Predictions, Wallet, Subscriptions, Settings, etc.)
        if (ReservedTopLevelPaths.Contains(first))
        {
            string reason = UnsupportedReasons.TryGetValue(first, out string? custom)
                ? custom
                : "This Twitch page is available in Web mode only.";
            return new TwitchRoute(
                TwitchRouteKind.UnsupportedWebOnly,
                OriginalWebUrl: uri.ToString(),
                UnsupportedReason: reason);
        }

        // Single-segment channel login
        if (ChannelLoginRegex().IsMatch(first))
        {
            return new TwitchRoute(
                TwitchRouteKind.Channel,
                ChannelLogin: first.ToLowerInvariant(),
                OriginalWebUrl: uri.ToString());
        }

        return new TwitchRoute(
            TwitchRouteKind.UnsupportedWebOnly,
            OriginalWebUrl: uri.ToString(),
            UnsupportedReason: "This Twitch page is available in Web mode only.");
    }

    public static string ToWebUrl(TwitchRoute? route)
    {
        if (route == null)
        {
            return TwitchHomeUrl;
        }

        return route.Kind switch
        {
            TwitchRouteKind.Channel when !string.IsNullOrWhiteSpace(route.ChannelLogin)
                => $"https://www.twitch.tv/{Uri.EscapeDataString(route.ChannelLogin.Trim().ToLowerInvariant())}",

            TwitchRouteKind.Video when !string.IsNullOrWhiteSpace(route.VideoId)
                => route.TimestampSeconds is > 0
                    ? $"https://www.twitch.tv/videos/{Uri.EscapeDataString(route.VideoId.Trim())}?t={FormatTwitchTimestamp(route.TimestampSeconds.Value)}"
                    : $"https://www.twitch.tv/videos/{Uri.EscapeDataString(route.VideoId.Trim())}",

            TwitchRouteKind.Clip when !string.IsNullOrWhiteSpace(route.ClipSlug)
                => !string.IsNullOrWhiteSpace(route.ChannelLogin)
                    ? $"https://www.twitch.tv/{Uri.EscapeDataString(route.ChannelLogin.Trim().ToLowerInvariant())}/clip/{Uri.EscapeDataString(route.ClipSlug.Trim())}"
                    : $"https://clips.twitch.tv/{Uri.EscapeDataString(route.ClipSlug.Trim())}",

            TwitchRouteKind.Category when !string.IsNullOrWhiteSpace(route.CategorySlugOrId) || !string.IsNullOrWhiteSpace(route.CategoryDisplayName)
                => $"https://www.twitch.tv/directory/category/{Uri.EscapeDataString(SlugifyCategory(route.CategoryDisplayName ?? route.CategorySlugOrId!))}",

            TwitchRouteKind.Search when !string.IsNullOrWhiteSpace(route.SearchQuery)
                => $"https://www.twitch.tv/search?term={Uri.EscapeDataString(route.SearchQuery.Trim())}",

            TwitchRouteKind.Following => "https://www.twitch.tv/directory/following",
            TwitchRouteKind.Browse => "https://www.twitch.tv/directory",
            TwitchRouteKind.UnsupportedWebOnly when !string.IsNullOrWhiteSpace(route.OriginalWebUrl) => route.OriginalWebUrl,
            _ => TwitchHomeUrl
        };
    }

    public static string BuildEmbedShimUrl(string baseEmbedUrl, TwitchRoute route, string parentDomain, bool isDark, bool initialMuted = false)
    {
        var sb = new StringBuilder(baseEmbedUrl);
        sb.Append(baseEmbedUrl.Contains('?') ? '&' : '?');
        sb.Append("parent=").Append(Uri.EscapeDataString(parentDomain));
        sb.Append("&theme=").Append(isDark ? "dark" : "light");
        if (initialMuted)
        {
            sb.Append("&muted=1");
        }

        switch (route.Kind)
        {
            case TwitchRouteKind.Channel when !string.IsNullOrWhiteSpace(route.ChannelLogin):
                sb.Append("&channel=").Append(Uri.EscapeDataString(route.ChannelLogin.Trim().ToLowerInvariant()));
                break;

            case TwitchRouteKind.Video when !string.IsNullOrWhiteSpace(route.VideoId):
                sb.Append("&video=").Append(Uri.EscapeDataString(route.VideoId.Trim()));
                if (route.TimestampSeconds is > 0)
                {
                    sb.Append("&t=").Append(FormatTwitchTimestamp(route.TimestampSeconds.Value));
                }
                break;

            case TwitchRouteKind.Clip when !string.IsNullOrWhiteSpace(route.ClipSlug):
                sb.Append("&clip=").Append(Uri.EscapeDataString(route.ClipSlug.Trim()));
                break;
        }

        return sb.ToString();
    }

    public static string GetParentDomainFromUrl(string? url, string fallback = HostedEmbedParentDomain)
    {
        if (!string.IsNullOrWhiteSpace(url) &&
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        return fallback;
    }

    public static int? ParseTwitchTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int directSeconds))
        {
            return directSeconds >= 0 ? directSeconds : null;
        }

        Match match = TimestampRegex().Match(trimmed);
        if (!match.Success)
        {
            return null;
        }

        int hours = ParseGroupInt(match.Groups["h"]);
        int minutes = ParseGroupInt(match.Groups["m"]);
        int seconds = ParseGroupInt(match.Groups["s"]);

        if (!match.Groups["h"].Success && !match.Groups["m"].Success && !match.Groups["s"].Success)
        {
            return null;
        }

        return (hours * 3600) + (minutes * 60) + seconds;
    }

    public static string FormatTwitchTimestamp(double seconds)
    {
        int total = Math.Max(0, (int)Math.Floor(seconds));
        int h = total / 3600;
        int m = (total % 3600) / 60;
        int s = total % 60;
        return $"{h}h{m}m{s}s";
    }

    public static string FormatDuration(string? twitchDuration)
    {
        if (string.IsNullOrWhiteSpace(twitchDuration))
        {
            return string.Empty;
        }

        int? parsed = ParseTwitchTimestamp(twitchDuration);
        if (parsed == null)
        {
            return twitchDuration;
        }

        int total = parsed.Value;
        int h = total / 3600;
        int m = (total % 3600) / 60;
        int s = total % 60;
        return h > 0 ? $"{h}:{m:D2}:{s:D2}" : $"{m}:{s:D2}";
    }

    public static string FormatUptime(DateTimeOffset? startedAt, DateTimeOffset? now = null)
    {
        if (startedAt == null)
        {
            return string.Empty;
        }

        TimeSpan elapsed = (now ?? DateTimeOffset.UtcNow) - startedAt.Value;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "Just live";
        }

        int totalMinutes = (int)elapsed.TotalMinutes;
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;
        return h > 0 ? $"{h}h {m:D2}m" : $"{m}m";
    }

    public static string FormatFollowDuration(DateTimeOffset? followedAt, DateTimeOffset? now = null)
    {
        if (followedAt == null)
        {
            return string.Empty;
        }

        TimeSpan elapsed = (now ?? DateTimeOffset.UtcNow) - followedAt.Value;
        if (elapsed.TotalDays < 1)
        {
            return "Following · today";
        }
        if (elapsed.TotalDays < 30)
        {
            int days = Math.Max(1, (int)elapsed.TotalDays);
            return $"Following · {days}d";
        }
        int totalMonths = (int)Math.Floor(elapsed.TotalDays / 30.4375);
        int years = totalMonths / 12;
        int months = totalMonths % 12;
        if (years > 0)
        {
            return months > 0 ? $"Following · {years}y {months}m" : $"Following · {years}y";
        }
        return $"Following · {Math.Max(1, totalMonths)}m";
    }

    public static string FormatViewerCount(int count)
    {
        if (count < 0) count = 0;
        if (count >= 1_000_000)
        {
            return (count / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }
        if (count >= 1_000)
        {
            return (count / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
        }
        return count.ToString(CultureInfo.InvariantCulture);
    }

    public static string ResolveThumbnailUrl(string? template, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        return template
            .Replace("%{width}", width.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("%{height}", height.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{width}", width.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{height}", height.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildEmoteUrl(string emoteId, string format = "static", string themeMode = "dark", string scale = "2.0")
    {
        if (string.IsNullOrWhiteSpace(emoteId))
        {
            return string.Empty;
        }

        string safeFormat = string.Equals(format, "animated", StringComparison.OrdinalIgnoreCase) ? "animated" : "static";
        string safeTheme = string.Equals(themeMode, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        return $"https://static-cdn.jtvnw.net/emoticons/v2/{Uri.EscapeDataString(emoteId)}/{safeFormat}/{safeTheme}/{scale}";
    }

    /// <summary>
    /// Splits plain chat text into plain runs and strictly-HTTPS clickable link tokens.
    /// Rejects http://, javascript:, and non-URI text safely.
    /// </summary>
    public static IReadOnlyList<(string Text, bool IsLink)> SplitTextWithHttpsLinks(string? text)
    {
        var parts = new List<(string Text, bool IsLink)>();
        if (string.IsNullOrEmpty(text))
        {
            return parts;
        }

        int cursor = 0;
        foreach (Match match in HttpsUrlRegex().Matches(text))
        {
            if (match.Index > cursor)
            {
                parts.Add((text[cursor..match.Index], false));
            }

            string candidate = match.Value;
            string trimmed = candidate.TrimEnd('.', ',', ';', '!', '?', ')', ']');
            if (trimmed.Length > 8 && Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
                string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                parts.Add((trimmed, true));
                if (trimmed.Length < candidate.Length)
                {
                    parts.Add((candidate[trimmed.Length..], false));
                }
            }
            else
            {
                parts.Add((candidate, false));
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < text.Length)
        {
            parts.Add((text[cursor..], false));
        }

        return parts;
    }

    /// <summary>
    /// Ensures chat usernames stay legible on both Light and Dark surfaces without losing Twitch hue identity.
    /// </summary>
    public static (byte R, byte G, byte B) AdjustUsernameColorForTheme(string? hex, bool isDarkTheme)
    {
        byte r = 145, g = 70, b = 255; // Fallback Twitch purple
        if (!string.IsNullOrWhiteSpace(hex))
        {
            string clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6 &&
                byte.TryParse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte pr) &&
                byte.TryParse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte pg) &&
                byte.TryParse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte pb))
            {
                r = pr;
                g = pg;
                b = pb;
            }
        }

        static double Linearize(byte c)
        {
            double s = c / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        static double RelativeLuminance(byte cr, byte cg, byte cb)
            => (0.2126 * Linearize(cr)) + (0.7152 * Linearize(cg)) + (0.0722 * Linearize(cb));

        static double ContrastRatio(double l1, double l2)
            => (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);

        // Actual chat surface luminance: Dark #1E1233 (L≈0.0086), Light #F0E7FF (L≈0.834).
        double bgLum = isDarkTheme ? RelativeLuminance(0x1E, 0x12, 0x33) : RelativeLuminance(0xF0, 0xE7, 0xFF);
        double fgLum = RelativeLuminance(r, g, b);
        if (ContrastRatio(fgLum, bgLum) >= 4.5)
        {
            return (r, g, b);
        }

        double target = isDarkTheme ? 255.0 : 0.0;
        double baseR = r, baseG = g, baseB = b;
        for (int step = 1; step <= 20; step++)
        {
            double t = step / 20.0;
            byte nr = (byte)Math.Clamp(Math.Round(baseR + ((target - baseR) * t)), 0, 255);
            byte ng = (byte)Math.Clamp(Math.Round(baseG + ((target - baseG) * t)), 0, 255);
            byte nb = (byte)Math.Clamp(Math.Round(baseB + ((target - baseB) * t)), 0, 255);
            if (ContrastRatio(RelativeLuminance(nr, ng, nb), bgLum) >= 4.5)
            {
                return (nr, ng, nb);
            }
        }

        return isDarkTheme ? ((byte)245, (byte)240, (byte)255) : ((byte)24, (byte)16, (byte)36);
    }

    private static string SlugifyCategory(string categoryName)
    {
        string lower = categoryName.Trim().ToLowerInvariant();
        string slug = NonSlugCharsRegex().Replace(lower, "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? lower : slug;
    }

    private static string PrettifySlug(string slug)
    {
        string replaced = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return string.IsNullOrWhiteSpace(replaced) ? slug : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(replaced);
    }

    private static bool IsNumericId(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (char c in value)
        {
            if (c < '0' || c > '9') return false;
        }
        return true;
    }

    private static int ParseGroupInt(Group group) =>
        group.Success && int.TryParse(group.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        string trimmed = query.TrimStart('?');
        foreach (string pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            string key = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
            string val = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            result[key] = val;
        }
        return result;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_]{2,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelLoginRegex();

    [GeneratedRegex(@"^(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharsRegex();

    [GeneratedRegex(@"https://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HttpsUrlRegex();
}
