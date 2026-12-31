using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Pure URL-only router, ISO-8601 duration parser, chapter extractor, and formatting helper
/// for ToS-compliant Native &lt;-&gt; Web YouTube handoff.
/// </summary>
public static partial class YouTubeUrlHelper
{
    public const string YouTubeHomeUrl = "https://www.youtube.com";
    public const string HostedEmbedBaseUrl = "https://trailblazer-99.github.io/Lumiere/embed/youtube.html";
    public const string LocalEmbedVirtualHost = "youtube-embed.lumiere.local";
    public const string LocalEmbedBaseUrl = "https://youtube-embed.lumiere.local/youtube.html";
    public const string TermsOfServiceUrl = "https://www.youtube.com/t/terms";
    public const string GooglePrivacyPolicyUrl = "https://policies.google.com/privacy";
    public const string GooglePermissionsUrl = "https://myaccount.google.com/permissions";

    private static readonly Dictionary<string, string> UnsupportedWebOnlyPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["account"] = "YouTube account settings are available in Web mode only.",
        ["paid_memberships"] = "Memberships and billing are available in Web mode only.",
        ["premium"] = "YouTube Premium management is available in Web mode only.",
        ["reporthistory"] = "Report history is available in Web mode only.",
        ["studio"] = "YouTube Studio is available in Web mode only.",
        ["upload"] = "Uploading videos is available in Web mode only."
    };

    public static bool IsYouTubeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        string normalized = host.Trim().ToLowerInvariant();
        return normalized.Equals("youtube.com", StringComparison.Ordinal) ||
               normalized.EndsWith(".youtube.com", StringComparison.Ordinal) ||
               normalized.Equals("youtu.be", StringComparison.Ordinal) ||
               normalized.Equals("youtube-nocookie.com", StringComparison.Ordinal) ||
               normalized.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal);
    }

    public static string SanitizeYouTubeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return YouTubeHomeUrl;
        }

        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            IsYouTubeHost(uri.Host))
        {
            return uri.ToString();
        }

        return YouTubeHomeUrl;
    }

    public static YouTubeRoute ParseUrl(string? rawUrl)
    {
        string safe = SanitizeYouTubeUrl(rawUrl);
        if (!Uri.TryCreate(safe, UriKind.Absolute, out Uri? uri))
        {
            return new YouTubeRoute(YouTubeRouteKind.Home, OriginalWebUrl: YouTubeHomeUrl);
        }

        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQueryString(uri.Query);
        int start = ParseTimestampSeconds(GetQueryValue(query, "t") ?? GetQueryValue(query, "start"));

        // youtu.be/<videoId>
        if (host.Equals("youtu.be", StringComparison.Ordinal))
        {
            if (segments.Length >= 1 && IsValidVideoId(segments[0]))
            {
                return new YouTubeRoute(
                    YouTubeRouteKind.Watch,
                    VideoId: segments[0],
                    PlaylistId: GetValidPlaylistId(GetQueryValue(query, "list")),
                    StartSeconds: start,
                    OriginalWebUrl: safe);
            }
            return new YouTubeRoute(YouTubeRouteKind.Home, OriginalWebUrl: safe);
        }

        // Studio host
        if (host.StartsWith("studio.", StringComparison.Ordinal))
        {
            return new YouTubeRoute(
                YouTubeRouteKind.ExternalWeb,
                OriginalWebUrl: safe,
                UnsupportedReason: UnsupportedWebOnlyPaths["studio"]);
        }

        if (segments.Length == 0)
        {
            return new YouTubeRoute(YouTubeRouteKind.Home, OriginalWebUrl: safe);
        }

        string first = segments[0];
        if (UnsupportedWebOnlyPaths.TryGetValue(first, out string? unsupported))
        {
            return new YouTubeRoute(YouTubeRouteKind.ExternalWeb, OriginalWebUrl: safe, UnsupportedReason: unsupported);
        }

        // /watch?v=...
        if (first.Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            string? v = GetQueryValue(query, "v");
            if (IsValidVideoId(v))
            {
                return new YouTubeRoute(
                    YouTubeRouteKind.Watch,
                    VideoId: v,
                    PlaylistId: GetValidPlaylistId(GetQueryValue(query, "list")),
                    StartSeconds: start,
                    OriginalWebUrl: safe);
            }
        }

        // /shorts/<id>
        if (first.Equals("shorts", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length >= 2 && IsValidVideoId(segments[1]))
            {
                return new YouTubeRoute(YouTubeRouteKind.Short, VideoId: segments[1], OriginalWebUrl: safe);
            }
            return new YouTubeRoute(YouTubeRouteKind.Short, OriginalWebUrl: safe);
        }

        // /live/<id> or /embed/<id>
        if ((first.Equals("live", StringComparison.OrdinalIgnoreCase) ||
             first.Equals("embed", StringComparison.OrdinalIgnoreCase)) &&
            segments.Length >= 2 &&
            IsValidVideoId(segments[1]))
        {
            return new YouTubeRoute(
                YouTubeRouteKind.Watch,
                VideoId: segments[1],
                PlaylistId: GetValidPlaylistId(GetQueryValue(query, "list")),
                StartSeconds: start,
                OriginalWebUrl: safe);
        }

        // /playlist?list=...
        if (first.Equals("playlist", StringComparison.OrdinalIgnoreCase))
        {
            string? listId = GetValidPlaylistId(GetQueryValue(query, "list"));
            if (!string.IsNullOrEmpty(listId))
            {
                return new YouTubeRoute(YouTubeRouteKind.Playlist, PlaylistId: listId, OriginalWebUrl: safe);
            }
        }

        // /results?search_query=...
        if (first.Equals("results", StringComparison.OrdinalIgnoreCase))
        {
            string? q = GetQueryValue(query, "search_query");
            return new YouTubeRoute(
                YouTubeRouteKind.Search,
                SearchQuery: string.IsNullOrWhiteSpace(q) ? string.Empty : q.Trim(),
                OriginalWebUrl: safe);
        }

        // /channel/UC...
        if (first.Equals("channel", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2 && !string.IsNullOrWhiteSpace(segments[1]))
        {
            return new YouTubeRoute(YouTubeRouteKind.Channel, ChannelId: segments[1].Trim(), OriginalWebUrl: safe);
        }

        // /@handle
        if (first.StartsWith("@", StringComparison.Ordinal) && first.Length > 1)
        {
            return new YouTubeRoute(YouTubeRouteKind.Handle, Handle: first, OriginalWebUrl: safe);
        }

        // /feed/subscriptions | /feed/you | /feed/library | /feed/history | /feed/playlists
        if (first.Equals("feed", StringComparison.OrdinalIgnoreCase) && segments.Length >= 2)
        {
            string sub = segments[1].ToLowerInvariant();
            if (sub == "subscriptions") return new YouTubeRoute(YouTubeRouteKind.Subscriptions, OriginalWebUrl: safe);
            if (sub is "you" or "library" or "history" or "playlists") return new YouTubeRoute(YouTubeRouteKind.Library, OriginalWebUrl: safe);
        }

        return new YouTubeRoute(YouTubeRouteKind.Home, OriginalWebUrl: safe);
    }

    public static bool IsValidVideoId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        string trimmed = id.Trim();
        return trimmed.Length == 11 && VideoIdRegex().IsMatch(trimmed);
    }

    private static string? GetValidPlaylistId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        return trimmed.Length >= 2 && trimmed.Length <= 64 && PlaylistIdRegex().IsMatch(trimmed) ? trimmed : null;
    }

    public static string BuildEmbedShimUrl(
        string baseUrl,
        string? videoId,
        string? playlistId,
        int startSeconds,
        bool autoplay,
        bool loop,
        bool isDark,
        string origin,
        bool ccForce = false,
        string? ccLang = null,
        double playbackRate = 1.0)
    {
        var sb = new StringBuilder(baseUrl);
        sb.Append(baseUrl.Contains('?') ? '&' : '?');
        var query = new List<string>(10);
        if (!string.IsNullOrWhiteSpace(videoId)) query.Add($"v={Uri.EscapeDataString(videoId.Trim())}");
        if (!string.IsNullOrWhiteSpace(playlistId)) query.Add($"list={Uri.EscapeDataString(playlistId.Trim())}");
        if (startSeconds > 0) query.Add($"start={startSeconds}");
        query.Add($"autoplay={(autoplay ? "1" : "0")}");
        if (loop) query.Add("loop=1");
        query.Add($"theme={(isDark ? "dark" : "light")}");
        if (!string.IsNullOrWhiteSpace(origin)) query.Add($"origin={Uri.EscapeDataString(origin)}");
        if (ccForce) query.Add("cc=1");
        if (!string.IsNullOrWhiteSpace(ccLang) && !string.Equals(ccLang.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
        {
            query.Add($"cclang={Uri.EscapeDataString(ccLang.Trim())}");
        }
        double clampedRate = Math.Clamp(playbackRate, 0.25, 2.0);
        if (Math.Abs(clampedRate - 1.0) > 0.001)
        {
            query.Add($"rate={clampedRate.ToString("0.##", CultureInfo.InvariantCulture)}");
        }
        sb.Append(string.Join('&', query));
        return sb.ToString();
    }

    public static string FormatQualityLabel(string? qualityCode) => (qualityCode?.Trim().ToLowerInvariant()) switch
    {
        "highres" => "4K+",
        "hd2160" => "2160p (4K)",
        "hd1440" => "1440p",
        "hd1080" => "1080p",
        "hd720" => "720p",
        "large" => "480p",
        "medium" => "360p",
        "small" => "240p",
        "tiny" => "144p",
        _ => "Auto"
    };

    public static string BuildWatchWebUrl(string? videoId, int startSeconds = 0, string? playlistId = null)
    {
        if (string.IsNullOrWhiteSpace(videoId)) return YouTubeHomeUrl;
        var sb = new StringBuilder("https://www.youtube.com/watch?v=");
        sb.Append(Uri.EscapeDataString(videoId.Trim()));
        if (!string.IsNullOrWhiteSpace(playlistId))
        {
            sb.Append("&list=").Append(Uri.EscapeDataString(playlistId.Trim()));
        }
        if (startSeconds > 0)
        {
            sb.Append("&t=").Append(startSeconds).Append('s');
        }
        return sb.ToString();
    }

    public static string GetOriginFromUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            return $"{uri.Scheme}://{uri.Authority}";
        }
        return "https://trailblazer-99.github.io";
    }

    /// <summary>
    /// Converts a canonical channel ID (<c>UC...</c>) to its standard Uploads (<c>UU...</c>),
    /// Shorts (<c>UUSH...</c>), or Long-Form (<c>UULF...</c>) system playlist IDs.
    /// Callers must always fall back gracefully to <c>UU...</c> if <c>UUSH</c>/<c>UULF</c> is empty or 404.
    /// </summary>
    public static string ToChannelPlaylistId(string? channelId, string prefix)
    {
        if (string.IsNullOrWhiteSpace(channelId) || channelId.Length < 3 ||
            !channelId.StartsWith("UC", StringComparison.Ordinal))
        {
            return string.Empty;
        }
        return string.Concat(prefix, channelId.AsSpan(2));
    }

    public static int ParseIsoDurationSeconds(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return 0;
        Match m = IsoDurationRegex().Match(iso.Trim());
        if (!m.Success) return 0;
        int days = ParseGroupInt(m.Groups["d"]);
        int hours = ParseGroupInt(m.Groups["h"]);
        int minutes = ParseGroupInt(m.Groups["m"]);
        int seconds = ParseGroupInt(m.Groups["s"]);
        long total = (days * 86400L) + (hours * 3600L) + (minutes * 60L) + seconds;
        return total > int.MaxValue ? int.MaxValue : (int)total;

        static int ParseGroupInt(Group g) =>
            g.Success && int.TryParse(g.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
    }

    public static string FormatSeconds(int totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        int h = totalSeconds / 3600;
        int m = (totalSeconds % 3600) / 60;
        int s = totalSeconds % 60;
        return h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:D2}:{s:D2}")
            : string.Create(CultureInfo.InvariantCulture, $"{m}:{s:D2}");
    }

    public static int ParseTimestampSeconds(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        string value = raw.Trim();
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int plainSeconds))
        {
            return Math.Max(0, plainSeconds);
        }

        if (value.Contains(':'))
        {
            string[] parts = value.Split(':');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ss))
            {
                return Math.Max(0, (mm * 60) + ss);
            }
            if (parts.Length == 3 &&
                int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hh) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mm3) &&
                int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ss3))
            {
                return Math.Max(0, (hh * 3600) + (mm3 * 60) + ss3);
            }
        }

        Match hms = HmsTimestampRegex().Match(value);
        if (hms.Success && (hms.Groups["h"].Success || hms.Groups["m"].Success || hms.Groups["s"].Success))
        {
            int h = hms.Groups["h"].Success ? int.Parse(hms.Groups["h"].Value, CultureInfo.InvariantCulture) : 0;
            int m = hms.Groups["m"].Success ? int.Parse(hms.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            int s = hms.Groups["s"].Success ? int.Parse(hms.Groups["s"].Value, CultureInfo.InvariantCulture) : 0;
            return Math.Max(0, (h * 3600) + (m * 60) + s);
        }

        return 0;
    }

    public static bool IsShortCandidate(int durationSeconds, bool isLive) =>
        !isLive && durationSeconds > 0 && durationSeconds <= 61;

    /// <summary>
    /// Extracts YouTube-style timestamp chapters from a video description (requires >= 2 distinct timestamps,
    /// starting cleanly and ordered ascending).
    /// </summary>
    public static List<YouTubeChapterItem> ParseChapters(string? description, int durationSeconds = 0)
    {
        var result = new List<YouTubeChapterItem>();
        if (string.IsNullOrWhiteSpace(description)) return result;

        var seenSeconds = new HashSet<int>();
        string[] lines = description.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            Match m = ChapterLineRegex().Match(line);
            if (!m.Success) continue;

            int sec = ParseTimestampSeconds(m.Groups["time"].Value);
            if (durationSeconds > 0 && sec >= durationSeconds) continue;
            string title = m.Groups["title"].Value.Trim(' ', '-', '–', '—', '|', ':');
            if (string.IsNullOrWhiteSpace(title)) continue;
            if (seenSeconds.Add(sec))
            {
                result.Add(new YouTubeChapterItem(sec, title, FormatSeconds(sec)));
            }
        }

        result.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));
        return result.Count >= 2 ? result : [];
    }

    public static string FormatCompactCount(long count)
    {
        if (count < 0) count = 0;
        if (count >= 1_000_000_000) return string.Create(CultureInfo.InvariantCulture, $"{count / 1_000_000_000.0:0.#}B");
        if (count >= 1_000_000) return string.Create(CultureInfo.InvariantCulture, $"{count / 1_000_000.0:0.#}M");
        if (count >= 1_000) return string.Create(CultureInfo.InvariantCulture, $"{count / 1_000.0:0.#}K");
        return count.ToString(CultureInfo.InvariantCulture);
    }

    public static string FormatRelativeTime(DateTimeOffset? publishedUtc, DateTimeOffset? nowUtc = null)
    {
        if (!publishedUtc.HasValue) return string.Empty;
        TimeSpan delta = (nowUtc ?? DateTimeOffset.UtcNow) - publishedUtc.Value;
        if (delta.TotalSeconds < 60) return "Just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 7) return $"{(int)delta.TotalDays}d ago";
        if (delta.TotalDays < 30) return $"{Math.Max(1, (int)(delta.TotalDays / 7))}w ago";
        if (delta.TotalDays < 365) return $"{Math.Max(1, (int)(delta.TotalDays / 30))}mo ago";
        int years = Math.Max(1, (int)(delta.TotalDays / 365));
        return $"{years}y ago";
    }

    public static string BuildVideoMetaLine(long viewCount, DateTimeOffset? publishedUtc, bool isLive, bool isUpcoming)
    {
        string views = isLive
            ? (viewCount > 0 ? $"{FormatCompactCount(viewCount)} watching" : "Live now")
            : isUpcoming
                ? "Upcoming"
                : $"{FormatCompactCount(viewCount)} views";
        string rel = isLive || isUpcoming ? string.Empty : FormatRelativeTime(publishedUtc);
        return string.IsNullOrEmpty(rel) ? views : $"{views} · {rel}";
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query)) return dict;
        string trimmed = query.TrimStart('?');
        foreach (string part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0)
            {
                dict[Uri.UnescapeDataString(part.Replace('+', ' '))] = string.Empty;
            }
            else
            {
                string k = Uri.UnescapeDataString(part[..eq].Replace('+', ' '));
                string v = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
                dict[k] = v;
            }
        }
        return dict;
    }

    private static string? GetQueryValue(Dictionary<string, string> query, string key) =>
        query.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")]
    private static partial Regex PlaylistIdRegex();

    [GeneratedRegex(@"^P(?:(?<d>\d+)D)?(?:T(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)S)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex IsoDurationRegex();

    [GeneratedRegex(@"^(?:(?<h>\d+)h)?(?:(?<m>\d+)m)?(?:(?<s>\d+)s)?$", RegexOptions.IgnoreCase)]
    private static partial Regex HmsTimestampRegex();

    [GeneratedRegex(@"^(?:[\(\[]?\s*)?(?<time>\d{1,2}:\d{2}(?::\d{2})?)(?:\s*[\)\]]?)\s*[-–—|:]?\s+(?<title>.+)$")]
    private static partial Regex ChapterLineRegex();
}
