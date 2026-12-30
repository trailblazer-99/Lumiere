using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.Helpers;

public static class VideoMetadataHelper
{
    private static readonly ITmdbService _sharedTmdbService = new TmdbService();

    private static readonly HashSet<string> GenericMediaFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "videos", "my videos", "movies", "my movies", "films", "cinema",
        "tv", "tv shows", "tv series", "shows", "series", "anime",
        "downloads", "desktop", "documents", "onedrive", "media",
        "library", "libraries", "users", "public", "shared", "temp", "tmp",
        "new folder", "other", "misc", "watch", "streams", "vod",
        "ripped", "rips", "torrents", "completed", "incoming",
        "4k", "uhd", "hdr", "1080p", "2160p"
    };

    private sealed record SeriesFolderContext(string SeriesTitle, int? SeasonNumber, bool HasExplicitSeasonFolder);
    private sealed record ShowEpisodeCandidate(string ShowCandidate, string EpisodeCandidate, int? EpisodeNumberHint, bool IsExplicitSeparator);

    public static string CleanVideoTitle(string rawTitle, bool stripYear = true)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return string.Empty;

        string title = rawTitle;
        try
        {
            string ext = Path.GetExtension(rawTitle);
            if (!string.IsNullOrEmpty(ext) && MediaFormatRegistry.IsKnownVideoMetadataExtension(ext))
            {
                title = Path.GetFileNameWithoutExtension(rawTitle);
            }
            else
            {
                title = Path.GetFileName(rawTitle);
            }
        }
        catch
        {
            title = rawTitle;
        }

        // Strip square brackets containing release groups or tags (e.g. [1080p], [YTS.MX], [BluRay])
        title = Regex.Replace(title, @"\[[^\]]*\]", " ");

        // Replace dots, underscores, hyphens with spaces
        title = title.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');

        // Regex patterns for common torrent release group/quality tags
        string[] tags = new string[] {
            "1080p", "720p", "480p", "2160p", "4k", "8k", "bluray", "bdrip", "brrip", "webrip", "web-rip",
            "webdl", "web-dl", "web", "dvdrip", "hdrip", "hdtv", "uhd", "hdr", "hdr10", "hdr10plus", "hdr10+",
            "dv", "dovi", "dolby", "vision", "atmos", "imax", "remux", "x264", "x265", "h264", "h265", "hevc", "av1",
            "xvid", "divx", "aac", "dts", "dd5", "ddp5", "ddp", "ac3", "eac3", "flac", "truehd", "yts", "yify",
            "axxo", "rarbg", "tgx", "subbed", "dubbed", "multi", "dual-audio", "dual audio", "dual", "criterion",
            "remastered", "extended", "directors cut", "director's cut", "unrated", "proper", "repack", "10bit", "8bit",
            "60fps", "esub", "esubs", "subs"
        };

        foreach (var tag in tags)
        {
            title = Regex.Replace(title, @"\b" + Regex.Escape(tag) + @"\b", " ", RegexOptions.IgnoreCase);
        }

        if (stripYear)
        {
            // Clean up any realistic release year like 19xx or 20xx (with optional surrounding parentheses/brackets)
            // and strip everything after it, provided the year isn't the entire title (e.g. "1917") or the start ("2001 A Space Odyssey")
            int maxReleaseYear = DateTime.UtcNow.Year + 2;
            var yearMatch = Regex.Match(title, @"[\(\[]?\b(19\d{2}|20\d{2})\b[\)\]]?");
            if (yearMatch.Success && yearMatch.Index > 0 && int.TryParse(Regex.Match(yearMatch.Value, @"\d{4}").Value, out int yr) && yr <= maxReleaseYear)
            {
                title = title.Substring(0, yearMatch.Index);
            }
        }

        // Clean up double spaces, punctuation leftovers and trim
        title = Regex.Replace(title, @"\s+", " ").Trim();
        title = title.Trim(' ', '-', '_', '.', ':', ';', ',', '(', ')', '[', ']');

        return title;
    }

    public static string NormalizeLookupText(string value)
    {
        value = Path.GetFileNameWithoutExtension(value);
        value = value.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');
        value = Regex.Replace(value, @"\[[^\]]*\]|\([^\)]*\)", " ");
        value = Regex.Replace(value, @"\b(19|20)\d{2}\b", " ");
        value = Regex.Replace(value, @"\b(season|series)\s*\d+\b", " ", RegexOptions.IgnoreCase);
        value = Regex.Replace(value, @"\bS\d{1,2}\b", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(value, @"\s+", " ").Trim();
    }

    public static int? TryInferSeasonFromPath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;

        try
        {
            var directory = Path.GetDirectoryName(sourcePath);
            while (!string.IsNullOrWhiteSpace(directory))
            {
                var name = Path.GetFileName(directory);
                var match = Regex.Match(name, @"\b(?:season|series)\s*(\d{1,2})\b|\bS(\d{1,2})\b", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    var value = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                    if (int.TryParse(value, out var season)) return season;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

        return null;
    }

    public static string InferSeriesTitleFromPath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return string.Empty;

        try
        {
            var directory = Path.GetDirectoryName(sourcePath);
            while (!string.IsNullOrWhiteSpace(directory))
            {
                var folderName = Path.GetFileName(directory);
                if (Regex.IsMatch(folderName, @"\b(?:season|series|specials?|extras?|disc|cd|part)\s*\d{0,2}\b|\bS\d{1,2}\b", RegexOptions.IgnoreCase))
                {
                    directory = Path.GetDirectoryName(directory);
                    continue;
                }
                return NormalizeLookupText(folderName);
            }
            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static (string CleanTitle, int? Year, bool IsTvShow) CleanTitleAndExtractYear(string rawTitle, string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return (string.Empty, null, false);

        string filename = Path.GetFileNameWithoutExtension(rawTitle);

        // 1. Detect TV show patterns
        bool isTvShow = false;
        string? seriesTitle = null;

        bool isClip = Regex.IsMatch(filename, @"(?:^|[\s._-])(?:Screen[\s._-]?Recording|Screen[\s._-]?Capture|Recording|Capture|Webcam|Zoom[\s._-]?\d+|VID_\d+|Clip[\s._-]?\d+)", RegexOptions.IgnoreCase);
        bool hasMovieYear = Regex.IsMatch(filename, @"[\(\[]\s*(19\d{2}|20\d{2})\s*[\)\]]|\b(19\d{2}|20\d{2})\b(?:\s+(?:1080p|720p|4k|2160p|8k|uhd|hdr|bluray|web|brrip|remux|dvd))", RegexOptions.IgnoreCase);
        bool hasExplicitTvPattern = Regex.IsMatch(filename, @"\b(?:[sS]\d{1,2}[-._\s]*[eE]\d{1,3}|\d{1,2}x\d{1,3}|(?:Season|Series)\s*\d+)\b", RegexOptions.IgnoreCase);

        if (!isClip && (!hasMovieYear || hasExplicitTvPattern))
        {
            var tvMatch = Regex.Match(
                filename,
                @"^(?<series>.*?)\b(?:S(?<season>\d{1,2})\s*E(?<episode>\d{1,3})|(?<season>\d{1,2})x(?<episode>\d{1,3})|(?:Season|Series)\s*(?<season>\d{1,2})\s*(?:Episode|Ep)\s*(?<episode>\d{1,3}))\b",
                RegexOptions.IgnoreCase);

            if (tvMatch.Success)
            {
                isTvShow = true;
                var captured = tvMatch.Groups["series"].Value;
                if (!string.IsNullOrWhiteSpace(captured))
                {
                    seriesTitle = CleanVideoTitle(captured);
                }
            }
            else if (Regex.IsMatch(filename, @"\b(?:S\d{1,2}E\d{1,2}|\d{1,2}x\d{1,2}|(?:Episode|Ep)\s*\d+)\b", RegexOptions.IgnoreCase))
            {
                isTvShow = true;
            }
            else if (TryInferSeasonFromPath(sourcePath) != null)
            {
                isTvShow = true;
            }
        }

        if (isTvShow)
        {
            if (string.IsNullOrWhiteSpace(seriesTitle))
            {
                seriesTitle = InferSeriesTitleFromPath(sourcePath);
            }
            if (string.IsNullOrWhiteSpace(seriesTitle))
            {
                seriesTitle = CleanVideoTitle(filename);
            }
            return (seriesTitle, null, true);
        }

        // 2. Movie: Extract potential release year and clean title
        int? year = null;
        string candidate = filename.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');

        // Check for year delimited by parens/brackets, e.g. (2024), [1999]
        var bracketYearMatch = Regex.Match(candidate, @"[\(\[]\s*(19\d{2}|20\d{2})\s*[\)\]]");
        if (bracketYearMatch.Success && int.TryParse(bracketYearMatch.Groups[1].Value, out int byr))
        {
            year = byr;
            candidate = candidate.Substring(0, bracketYearMatch.Index);
        }
        else
        {
            // Check for year followed by scene tags or at end of title
            int maxReleaseYear = DateTime.UtcNow.Year + 2;
            var tagYearMatch = Regex.Match(candidate, @"\b(19\d{2}|20\d{2})\b(?:\s+(?:1080p|720p|4k|2160p|8k|uhd|hdr|hdr10|hdr10plus|dv|dovi|dolby|vision|bluray|web|brrip|dvd|remux|x264|x265|hevc|proper|imax|atmos)|\s*$)", RegexOptions.IgnoreCase);
            if (tagYearMatch.Success && int.TryParse(tagYearMatch.Groups[1].Value, out int tyr) && tyr <= maxReleaseYear)
            {
                // Ensure the year isn't the entire title (e.g. "1917") or the start of the title ("2001 A Space Odyssey")
                if (tagYearMatch.Index > 0)
                {
                    year = tyr;
                    candidate = candidate.Substring(0, tagYearMatch.Index);
                }
            }
        }

        string cleanMovieTitle = CleanVideoTitle(candidate, stripYear: false);
        if (string.IsNullOrWhiteSpace(cleanMovieTitle))
        {
            cleanMovieTitle = CleanVideoTitle(filename, stripYear: false);
            if (string.IsNullOrWhiteSpace(cleanMovieTitle)) cleanMovieTitle = filename;
        }

        return (cleanMovieTitle, year, false);
    }

    public static int ComputeLevenshteinDistance(string s, string t)
    {
        if (string.IsNullOrEmpty(s)) return string.IsNullOrEmpty(t) ? 0 : t.Length;
        if (string.IsNullOrEmpty(t)) return s.Length;

        int n = s.Length;
        int m = t.Length;
        int[] d0 = new int[m + 1];
        int[] d1 = new int[m + 1];

        for (int j = 0; j <= m; j++) d0[j] = j;

        for (int i = 0; i < n; i++)
        {
            d1[0] = i + 1;
            for (int j = 0; j < m; j++)
            {
                int cost = (s[i] == t[j]) ? 0 : 1;
                d1[j + 1] = Math.Min(Math.Min(d1[j] + 1, d0[j + 1] + 1), d0[j] + cost);
            }
            for (int j = 0; j <= m; j++) d0[j] = d1[j];
        }

        return d0[m];
    }

    public static bool IsLikelyPersonalOrScreenRecording(string? title, string? sourcePath = null)
    {
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            var pLower = sourcePath.ToLowerInvariant();
            if (pLower.Contains(@"\steamapps\") || pLower.Contains(@"/steamapps/") ||
                pLower.Contains(@"\steamlibrary\") || pLower.Contains(@"/steamlibrary/") ||
                pLower.Contains(@"\content\movies\") || pLower.Contains(@"/content/movies/") ||
                pLower.Contains(@"\content\videos\") || pLower.Contains(@"/content/videos/") ||
                pLower.Contains(@"\epic games\") || pLower.Contains(@"\riot games\") ||
                pLower.Contains(@"\ubisoft\") || pLower.Contains(@"\origin games\"))
            {
                return true;
            }

            try
            {
                var dir = Path.GetDirectoryName(sourcePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    var dirParts = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var part in dirParts)
                    {
                        var p = part.Trim().ToLowerInvariant();
                        if (p is "captures" or "screen recordings" or "screen-recordings" or "screen_recordings" or "recordings" or "recorded calls"
                              or "camera roll" or "dcim" or "obs" or "bandicam" or "camtasia" or "loom" or "sharex" or "shadowplay"
                              or "zoom" or "microsoft teams" or "teams" or "webex" or "action!" or "d3dgear" or "fraps")
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        }

        var rawName = !string.IsNullOrWhiteSpace(sourcePath) ? sourcePath : (title ?? "");
        var filename = Path.GetFileNameWithoutExtension(rawName);

        if (string.IsNullOrWhiteSpace(filename)) return false;
        var norm = filename.Trim().ToLowerInvariant();

        // Lumiere app recordings, dev clips, and testing
        if (norm.StartsWith("lumiere") || norm.Contains("lumiere_") || norm.Contains("lumiere ") || norm.Contains("lumiere-"))
        {
            return true;
        }

        // Screen recording keywords
        if (norm.StartsWith("screen recording") ||
            norm.StartsWith("screen_recording") ||
            norm.StartsWith("screenrecording") ||
            norm.StartsWith("screen-recording") ||
            norm.StartsWith("screen capture") ||
            norm.StartsWith("screencapture") ||
            norm.StartsWith("screencast") ||
            norm.StartsWith("screen clip") ||
            norm.StartsWith("screenclip") ||
            norm.StartsWith("recording") ||
            norm.StartsWith("record_") ||
            norm.StartsWith("rec_") ||
            norm.StartsWith("recorded_") ||
            norm.StartsWith("desktop 20") ||
            norm.EndsWith(".dvr") ||
            norm.Contains(".dvr.") ||
            norm.Contains(" dvr"))
        {
            return true;
        }

        // Recording tools & software
        if (norm.StartsWith("obs ") || norm.StartsWith("obs_") ||
            norm.StartsWith("bandicam") || norm.StartsWith("fraps") ||
            norm.StartsWith("camtasia") || norm.StartsWith("loom_") ||
            norm.StartsWith("loom ") || norm.StartsWith("sharex") ||
            norm.StartsWith("shadowplay") || norm.StartsWith("geforce_") ||
            norm.StartsWith("radeon_") || norm.StartsWith("action_"))
        {
            return true;
        }

        // Meeting software recordings
        if (norm.StartsWith("zoom_") || norm.StartsWith("zoom ") ||
            norm.StartsWith("teams_") || norm.StartsWith("webex_") ||
            norm.StartsWith("gmt20") || norm.Contains("_recording"))
        {
            return true;
        }

        // Camera / Smartphone raw recordings: VID_20261122, MOV_0001, DSC_0001, IMG_1234, PXL_2026, GOPR, etc.
        if (Regex.IsMatch(norm, @"^(?:vid|mov|dsc|img|pxl|mvi|sam|clip|trim|v)[_-]\d+", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(norm, @"^(?:gopr|gp\d{2})\d+", RegexOptions.IgnoreCase))
        {
            return true;
        }

        // Timestamp-only filenames: 2026-11-22 19-30-00, 20261122_193000, 2026.11.22-19.30.00
        if (Regex.IsMatch(norm, @"^(?:19|20)\d{2}[-_.]\d{2}[-_.]\d{2}(?:[-_. ]\d{2}[-_.]\d{2}[-_.]\d{2})?$") ||
            Regex.IsMatch(norm, @"^\d{8}[-_]\d{6}$"))
        {
            return true;
        }

        // Generic non-commercial names
        if (Regex.IsMatch(norm, @"^(?:test|demo|sample|untitled|temp|output|draft|export|render|presentation|screentest)(?:[ _-].*)?$", RegexOptions.IgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static TmdbMedia? PickBestTmdbMatch(IEnumerable<TmdbMedia>? results, string cleanTitle, int? targetYear = null)
    {
        if (results == null) return null;
        var list = results.ToList();
        if (list.Count == 0) return null;

        string normTarget = LocalMediaMatcher.CleanTitleForComparison(cleanTitle);
        if (string.IsNullOrWhiteSpace(normTarget)) return null;

        TmdbMedia? bestItem = null;
        double bestScore = -1;

        foreach (var item in list)
        {
            string itemTitle = item.DisplayTitle;
            string normItem = LocalMediaMatcher.CleanTitleForComparison(itemTitle);
            if (string.IsNullOrWhiteSpace(normItem)) continue;

            double score = 0;

            int maxLen = Math.Max(normTarget.Length, normItem.Length);
            int levDist = ComputeLevenshteinDistance(normTarget, normItem);
            double levSim = maxLen > 0 ? 1.0 - ((double)levDist / maxLen) : 0.0;

            // 1. Title matching
            if (string.Equals(normTarget, normItem, StringComparison.OrdinalIgnoreCase))
            {
                score += 100;
            }
            else if (levSim >= 0.85)
            {
                score += 85 * levSim;
            }
            else
            {
                double ratio = (double)Math.Min(normTarget.Length, normItem.Length) / maxLen;
                if (ratio >= 0.65 && (normItem.StartsWith(normTarget, StringComparison.OrdinalIgnoreCase) ||
                                      normTarget.StartsWith(normItem, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 60 * ratio;
                }
                else if (ratio >= 0.75 && (normItem.Contains(normTarget, StringComparison.OrdinalIgnoreCase) ||
                                           normTarget.Contains(normItem, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 40 * ratio;
                }

                var wordsTarget = normTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var wordsItem = normItem.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int common = wordsTarget.Intersect(wordsItem, StringComparer.OrdinalIgnoreCase).Count();
                int total = wordsTarget.Union(wordsItem, StringComparer.OrdinalIgnoreCase).Count();
                if (total > 0)
                {
                    double tokenSim = (double)common / total;
                    if (tokenSim >= 0.5)
                    {
                        score += tokenSim * 50;
                    }
                }
            }

            // 2. Year matching bonus / penalty
            if (targetYear.HasValue && !string.IsNullOrEmpty(item.DisplayDate))
            {
                if (item.DisplayDate.Length >= 4 && int.TryParse(item.DisplayDate.Substring(0, 4), out int itemYear))
                {
                    int diff = Math.Abs(itemYear - targetYear.Value);
                    if (diff == 0) score += 50;
                    else if (diff == 1) score += 25;
                    else if (diff > 2) score -= Math.Min(50, diff * 10);
                }
            }

            // 3. Small vote average tie-breaker
            score += Math.Clamp(item.VoteAverage, 0, 5);

            // 4. Sequence number mismatch penalty (e.g. "lumiere 1" vs "lumiere" or "clip 2" vs "clip")
            var targetSeqMatch = Regex.Match(normTarget, @"\b(\d+)\b$");
            var itemSeqMatch = Regex.Match(normItem, @"\b(\d+)\b$");
            if (targetSeqMatch.Success && !itemSeqMatch.Success)
            {
                score -= 60;
            }
            else if (!targetSeqMatch.Success && itemSeqMatch.Success)
            {
                score -= 30;
            }
            else if (targetSeqMatch.Success && itemSeqMatch.Success && targetSeqMatch.Groups[1].Value != itemSeqMatch.Groups[1].Value)
            {
                score -= 80;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestItem = item;
            }
        }

        const double MinimumMatchScore = 65.0;
        return (bestScore >= MinimumMatchScore) ? bestItem : null;
    }

    public static EpisodeLookup? TryCreateEpisodeLookup(MediaItem item)
    {
        if (item == null || IsLikelyPersonalOrScreenRecording(item.Title, item.SourcePath)) return null;

        var filename = Path.GetFileNameWithoutExtension(item.SourcePath ?? item.Title);
        if (string.IsNullOrWhiteSpace(filename)) return null;

        var season = 0;
        var episode = 0;
        var seriesTitle = string.Empty;

        var match = Regex.Match(
            filename,
            @"^(?<series>.*?)\bS(?<season>\d{1,2})\s*E(?<episode>\d{1,3})\b",
            RegexOptions.IgnoreCase);

        if (!match.Success)
        {
            match = Regex.Match(
                filename,
                @"^(?<series>.*?)\b(?<season>\d{1,2})x(?<episode>\d{1,3})\b",
                RegexOptions.IgnoreCase);
        }

        if (!match.Success)
        {
            match = Regex.Match(
                filename,
                @"^(?<series>.*?)\bSeason\s*(?<season>\d{1,2})\s*Episode\s*(?<episode>\d{1,3})\b",
                RegexOptions.IgnoreCase);
        }

        if (match.Success)
        {
            int.TryParse(match.Groups["season"].Value, out season);
            int.TryParse(match.Groups["episode"].Value, out episode);
            seriesTitle = NormalizeLookupText(match.Groups["series"].Value);
        }
        else
        {
            match = Regex.Match(
                filename,
                @"\bEpisode\s*(?<episode>\d{1,3})\b(?:\s*[-:]\s*(?<episodeTitle>.+))?",
                RegexOptions.IgnoreCase);

            if (match.Success)
            {
                season = TryInferSeasonFromPath(item.SourcePath) ?? 1;
                int.TryParse(match.Groups["episode"].Value, out episode);
            }
        }

        if (season <= 0 || episode <= 0)
        {
            if (!string.IsNullOrWhiteSpace(item.SeriesTitle) && item.SeasonNumber > 0 && item.EpisodeNumber > 0)
            {
                return new EpisodeLookup(item.SeriesTitle.Trim(), item.SeasonNumber, item.EpisodeNumber);
            }
            return null;
        }

        if (string.IsNullOrWhiteSpace(seriesTitle))
        {
            seriesTitle = InferSeriesTitleFromPath(item.SourcePath);
        }

        if (string.IsNullOrWhiteSpace(seriesTitle))
        {
            seriesTitle = item.SeriesTitle ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(seriesTitle)) return null;

        return new EpisodeLookup(seriesTitle, season, episode);
    }

    public static bool IsPlaceholderDirector(string? director)
    {
        if (string.IsNullOrWhiteSpace(director)) return false;
        string trimmed = director.Trim();
        return trimmed.Equals("Movie", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("TV Episode", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsFilmOrSeries(MediaItem? item)
    {
        if (item == null || item.Kind != MediaKind.Video || item.IsFolder) return false;
        if (IsLikelyPersonalOrScreenRecording(item.Title, item.SourcePath)) return false;

        if (item.IsSeries ||
            !string.IsNullOrWhiteSpace(item.SeriesTitle) ||
            TryCreateEpisodeLookup(item) != null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.PosterUrl) &&
            item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.BackdropUrl) &&
            item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.LogoUrl) ||
            !string.IsNullOrWhiteSpace(item.OfficialTitle) ||
            !string.IsNullOrWhiteSpace(item.Genre) ||
            !string.IsNullOrWhiteSpace(item.Description) ||
            (!string.IsNullOrWhiteSpace(item.Director) && !IsPlaceholderDirector(item.Director)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.ReleaseYear) &&
            item.ReleaseYear.Trim().Length == 4 &&
            int.TryParse(item.ReleaseYear.Trim(), out int parsedYear) &&
            parsedYear >= 1900 && parsedYear <= DateTime.UtcNow.Year + 2)
        {
            return true;
        }

        var (_, detectedYear, isTvShow) = CleanTitleAndExtractYear(item.Title, item.SourcePath);
        return isTvShow || detectedYear.HasValue;
    }

    private static void ApplyPropertyUpdate(Action applyAction)
    {
        var dispatcher = App.MainWindowInstance?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(() => applyAction());
        }
        else
        {
            applyAction();
        }
    }

    private static string? ResolveDirectorsFromCrew(IEnumerable<TmdbCrewMember>? crew, bool allowCreatorFallback)
    {
        if (crew == null) return null;
        var list = crew.Where(c => !string.IsNullOrWhiteSpace(c?.Name)).ToList();
        if (list.Count == 0) return null;

        var directors = list
            .Where(c => string.Equals(c.Job, "Director", StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Name!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (directors.Count == 0 && allowCreatorFallback)
        {
            directors = list
                .Where(c => string.Equals(c.Job, "Creator", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.Job, "Executive Producer", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToList();
        }

        return directors.Count > 0 ? string.Join(", ", directors) : null;
    }

    private static string? ResolveTvCreatorsOrDirectors(TmdbEpisode? episode, TmdbTvDetails? tvDetails, TmdbCreditsResponse? tvCredits)
    {
        string? epDirectors = ResolveDirectorsFromCrew(episode?.Crew, allowCreatorFallback: false);
        if (!string.IsNullOrWhiteSpace(epDirectors)) return epDirectors;

        if (tvDetails?.CreatedBy != null && tvDetails.CreatedBy.Count > 0)
        {
            var creators = tvDetails.CreatedBy
                .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Name!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();
            if (creators.Count > 0) return string.Join(", ", creators);
        }

        if (tvDetails?.AggregateCredits?.Crew != null && tvDetails.AggregateCredits.Crew.Count > 0)
        {
            static int JobPriority(TmdbAggregateCrewMember member)
            {
                var jobs = member.Jobs;
                if (jobs == null || jobs.Count == 0) return 99;
                if (jobs.Any(j => string.Equals(j.Job, "Creator", StringComparison.OrdinalIgnoreCase))) return 0;
                if (jobs.Any(j => string.Equals(j.Job, "Director", StringComparison.OrdinalIgnoreCase))) return 1;
                if (jobs.Any(j => string.Equals(j.Job, "Executive Producer", StringComparison.OrdinalIgnoreCase))) return 2;
                return 99;
            }

            var ranked = tvDetails.AggregateCredits.Crew
                .Where(c => !string.IsNullOrWhiteSpace(c.Name) && JobPriority(c) < 99)
                .OrderBy(JobPriority)
                .ThenByDescending(c => c.TotalEpisodeCount)
                .Select(c => c.Name!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToList();

            if (ranked.Count > 0) return string.Join(", ", ranked);
        }

        return ResolveDirectorsFromCrew(tvCredits?.Crew, allowCreatorFallback: true);
    }

    private static string? FormatExplicitGenres(IEnumerable<TmdbGenre>? genres)
    {
        if (genres == null) return null;
        var names = genres
            .Where(g => !string.IsNullOrWhiteSpace(g?.Name))
            .Select(g => g.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    public static TmdbMedia? SelectBestMatch(IEnumerable<TmdbMedia> results, string query, string? year = null)
    {
        int? parsedYear = null;
        if (!string.IsNullOrEmpty(year) && int.TryParse(year, out int y)) parsedYear = y;
        return PickBestTmdbMatch(results, query, parsedYear);
    }

    private static bool IsRemoteHttpUri(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         value.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    public static async Task<bool> PopulateTmdbDataAsync(MediaItem item, ITmdbService? tmdbService = null)
    {
        if (item == null || item.IsFolder) return false;

        string? lookupPath = item.IsLumexStream || IsRemoteHttpUri(item.SourcePath) ? null : item.SourcePath;

        if (!item.IsLumexStream && IsLikelyPersonalOrScreenRecording(item.Title, lookupPath))
        {
            bool healed = false;
            string fallbackYear = !string.IsNullOrEmpty(item.FileExtension) ? item.FileExtension.TrimStart('.').ToUpperInvariant() : "VIDEO";

            bool hasBogusData = (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                !string.IsNullOrEmpty(item.LogoUrl) ||
                                !string.IsNullOrEmpty(item.Director) ||
                                !string.IsNullOrEmpty(item.Description) ||
                                !string.IsNullOrEmpty(item.Genre) ||
                                (!string.IsNullOrEmpty(item.ReleaseYear) && item.ReleaseYear.Length == 4 && !Regex.IsMatch(item.Title ?? "", @"\b" + item.ReleaseYear + @"\b"));

            if (hasBogusData)
            {
                ApplyPropertyUpdate(() =>
                {
                    if (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.PosterUrl = null;
                    }
                    if (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.BackdropUrl = null;
                    }
                    item.LogoUrl = null;
                    item.OfficialTitle = null;
                    item.Director = null;
                    item.Description = null;
                    item.Genre = null;
                    item.ReleaseYear = fallbackYear;
                });
                SyncWithRecentlyPlayed(item, null, fallbackYear, null, null, clearIfEmpty: true);
                healed = true;
            }

            if (string.IsNullOrEmpty(item.PosterUrl) || item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) || !File.Exists(item.PosterUrl) ||
                string.IsNullOrEmpty(item.BackdropUrl) || item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var localThumb = await MediaMetadataScanner.ExtractThumbnailAsync(item, force: true);
                if (!string.IsNullOrEmpty(localThumb))
                {
                    item.PosterUrl = localThumb;
                    if (string.IsNullOrEmpty(item.BackdropUrl) || item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.BackdropUrl = localThumb;
                    }
                    if (string.IsNullOrEmpty(item.ReleaseYear) || item.ReleaseYear.Length == 4)
                    {
                        item.ReleaseYear = fallbackYear;
                    }

                    App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                    {
                        item.PosterUrl = localThumb;
                        if (string.IsNullOrEmpty(item.BackdropUrl) || item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            item.BackdropUrl = localThumb;
                        }
                        if (string.IsNullOrEmpty(item.ReleaseYear) || item.ReleaseYear.Length == 4)
                        {
                            item.ReleaseYear = fallbackYear;
                        }
                    });
                    SyncWithRecentlyPlayed(item, localThumb, fallbackYear, localThumb, null, clearIfEmpty: true);
                    healed = true;
                }
            }

            return healed;
        }

        var tmdb = tmdbService ?? _sharedTmdbService;

        string? year = null;
        if (!string.IsNullOrEmpty(lookupPath))
        {
            var match = YearMatchRegex.Match(Path.GetFileName(lookupPath));
            if (match.Success) year = match.Groups[1].Value;
        }
        if (string.IsNullOrEmpty(year) && !string.IsNullOrEmpty(item.Title))
        {
            var match = YearMatchRegex.Match(item.Title);
            if (match.Success) year = match.Groups[1].Value;
        }

        var episodeLookup = TryCreateEpisodeLookup(item);
        bool hasOnlineMetadata = !string.IsNullOrEmpty(item.PosterUrl) &&
                                 item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                                 !string.IsNullOrEmpty(item.LogoUrl);
        bool needsDetailsRefresh = IsPlaceholderDirector(item.Director) ||
                                   string.IsNullOrWhiteSpace(item.OfficialTitle) ||
                                   string.IsNullOrWhiteSpace(item.Description);
        string titleSource = !string.IsNullOrWhiteSpace(lookupPath) ? Path.GetFileNameWithoutExtension(lookupPath) : (item.Title ?? string.Empty);
        bool exactOfficialTitleMatch = !string.IsNullOrWhiteSpace(item.OfficialTitle) &&
                                       string.Equals(
                                           LocalMediaMatcher.CleanTitleForComparison(CleanVideoTitle(titleSource)),
                                           LocalMediaMatcher.CleanTitleForComparison(item.OfficialTitle),
                                           StringComparison.OrdinalIgnoreCase);

        if (hasOnlineMetadata && !needsDetailsRefresh && episodeLookup == null)
        {
            var ct = CleanVideoTitle(titleSource);
            if (!string.IsNullOrEmpty(year) && !string.IsNullOrEmpty(item.ReleaseYear) && item.ReleaseYear.Length == 4 && item.ReleaseYear != year)
            {
                // Bypassed early return to correct incorrect metadata match
            }
            else if (!exactOfficialTitleMatch &&
                     !string.IsNullOrEmpty(ct) && !string.IsNullOrEmpty(item.Description) &&
                     !item.Description.Contains(ct, StringComparison.OrdinalIgnoreCase) &&
                     !LocalMediaMatcher.IsTitleMatch(ct, item.Description))
            {
                // Bypassed early return because online description has zero correlation with clean title (e.g. false matches like Lumiere 1)
            }
            else
            {
                return false;
            }
        }
        else if (hasOnlineMetadata && !needsDetailsRefresh && episodeLookup != null && !string.IsNullOrWhiteSpace(item.Director))
        {
            return false;
        }

        // Default fallback to show file format (only when missing so existing years/labels aren't clobbered)
        if (string.IsNullOrEmpty(item.ReleaseYear) || (item.ReleaseYear.Length != 4 && !string.Equals(item.ReleaseYear, "VIDEO", StringComparison.OrdinalIgnoreCase)))
        {
            item.ReleaseYear = !string.IsNullOrEmpty(item.FileExtension) ? item.FileExtension.TrimStart('.').ToUpper() : "VIDEO";
        }

        try
        {
            if (episodeLookup != null)
            {
                var tvResults = await tmdb.SearchTvShowsAsync(episodeLookup.SeriesTitle);
                var show = SelectBestMatch(tvResults, episodeLookup.SeriesTitle, year);
                if (show == null) return false;

                var episode = await tmdb.GetTvEpisodeAsync(show.Id, episodeLookup.SeasonNumber, episodeLookup.EpisodeNumber);
                return await ApplyTvMetadataAsync(
                    item, tmdb, show, episode,
                    preloadedDetails: null,
                    resolvedSeasonNumber: episodeLookup.SeasonNumber,
                    resolvedEpisodeNumber: episodeLookup.EpisodeNumber,
                    fallbackSeriesTitle: episodeLookup.SeriesTitle,
                    markAsEpisode: true);
            }

            string rawName = !string.IsNullOrWhiteSpace(lookupPath) ? Path.GetFileNameWithoutExtension(lookupPath) : (item.Title ?? string.Empty);
            var cleanTitle = CleanVideoTitle(!string.IsNullOrWhiteSpace(lookupPath) ? lookupPath : (item.Title ?? string.Empty));
            if (string.IsNullOrWhiteSpace(cleanTitle)) return false;

            var folderContext = !string.IsNullOrWhiteSpace(lookupPath) ? TryInferSeriesFolderContext(lookupPath, rawName) : null;
            var tvSearchCache = new Dictionary<string, List<TmdbMedia>>(StringComparer.OrdinalIgnoreCase);

            // 1. Inside a non-generic show/season folder without an explicit movie year, check Show + Episode Name first
            // so titles shared with unrelated movies (e.g. "The Duel") match the series episode instead.
            if (folderContext != null && (folderContext.HasExplicitSeasonFolder || string.IsNullOrEmpty(year)))
            {
                var folderMatch = await TryResolveEpisodeByShowAndNameAsync(
                    tmdb, tvSearchCache, folderContext.SeriesTitle, folderContext.SeasonNumber, rawName, null);
                if (folderMatch != null)
                {
                    return await ApplyTvMetadataAsync(
                        item, tmdb, folderMatch.Value.Show, folderMatch.Value.Episode,
                        folderMatch.Value.Details, folderMatch.Value.SeasonNumber, folderMatch.Value.EpisodeNumber,
                        folderMatch.Value.Show.Name ?? folderContext.SeriesTitle, markAsEpisode: true);
                }
            }

            // 2. Standard TMDB movie lookup
            var results = await tmdb.SearchMoviesAsync(cleanTitle);
            var bestMatch = SelectBestMatch(results, cleanTitle, year);
            if (bestMatch != null)
            {
                return await ApplyMovieMetadataAsync(item, tmdb, bestMatch);
            }

            // 3. Fallback to TV Show + Episode Name splits (or Show-only) when movie search finds no confident match
            var resolvedTv = await TryResolveUnnumberedTvAsync(tmdb, tvSearchCache, rawName, cleanTitle, folderContext);
            if (resolvedTv != null)
            {
                return await ApplyTvMetadataAsync(
                    item, tmdb, resolvedTv.Value.Show, resolvedTv.Value.Episode,
                    resolvedTv.Value.Details, resolvedTv.Value.SeasonNumber, resolvedTv.Value.EpisodeNumber,
                    resolvedTv.Value.FallbackSeriesTitle, resolvedTv.Value.MarkAsEpisode);
            }

            // No high-confidence movie or TV match on TMDB!
            string fallbackYear = !string.IsNullOrEmpty(item.FileExtension) ? item.FileExtension.TrimStart('.').ToUpperInvariant() : "VIDEO";
            bool hasBogusData = (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                !string.IsNullOrEmpty(item.LogoUrl) ||
                                IsPlaceholderDirector(item.Director) ||
                                (!string.IsNullOrEmpty(item.ReleaseYear) && item.ReleaseYear.Length == 4 && (string.IsNullOrEmpty(year) || item.ReleaseYear != year));

            if (hasBogusData)
            {
                ApplyPropertyUpdate(() =>
                {
                    if (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.PosterUrl = null;
                    }
                    if (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.BackdropUrl = null;
                    }
                    item.LogoUrl = null;
                    item.OfficialTitle = null;
                    item.Director = null;
                    item.Description = null;
                    item.Genre = null;
                    item.ReleaseYear = fallbackYear;
                });
                SyncWithRecentlyPlayed(item, null, fallbackYear, null, null, clearIfEmpty: true);

                var localThumb = await MediaMetadataScanner.ExtractThumbnailAsync(item, force: true);
                if (!string.IsNullOrEmpty(localThumb))
                {
                    item.PosterUrl = localThumb;
                    if (string.IsNullOrEmpty(item.BackdropUrl) || item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        item.BackdropUrl = localThumb;
                    }

                    App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                    {
                        item.PosterUrl = localThumb;
                        if (string.IsNullOrEmpty(item.BackdropUrl) || item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            item.BackdropUrl = localThumb;
                        }
                    });
                    SyncWithRecentlyPlayed(item, localThumb, fallbackYear, localThumb, null, clearIfEmpty: true);
                }
                return true;
            }
            // 2. If it is a personal video/screen recording missing a static preview (e.g. Sprint Attack), extract it now!
            else if (string.IsNullOrEmpty(item.PosterUrl) || !File.Exists(item.PosterUrl) || string.IsNullOrEmpty(item.BackdropUrl))
            {
                var localThumb = await MediaMetadataScanner.ExtractThumbnailAsync(item);
                if (!string.IsNullOrEmpty(localThumb))
                {
                    item.PosterUrl = localThumb;
                    if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = localThumb;

                    App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                    {
                        item.PosterUrl = localThumb;
                        if (string.IsNullOrEmpty(item.BackdropUrl)) item.BackdropUrl = localThumb;
                    });
                    SyncWithRecentlyPlayed(item, localThumb, item.ReleaseYear, localThumb, null);
                    return true;
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
        return false;
    }

    public static async Task<(TmdbMedia? BestMatch, bool IsTvShow, string CleanTitle)> ResolveInternetMetadataMatchAsync(
        MediaItem video,
        ITmdbService? tmdbService = null,
        CancellationToken cancellationToken = default)
    {
        if (video == null || string.IsNullOrWhiteSpace(video.Title))
        {
            return (null, false, string.Empty);
        }

        var tmdb = tmdbService ?? _sharedTmdbService;
        if (!string.IsNullOrWhiteSpace(video.SeriesTitle))
        {
            var knownTv = await tmdb.SearchTvShowsAsync(video.SeriesTitle.Trim());
            var knownMatch = PickBestTmdbMatch(knownTv, video.SeriesTitle.Trim(), null);
            if (knownMatch != null)
            {
                return (knownMatch, true, video.SeriesTitle.Trim());
            }
        }

        var (cleanTitle, year, isTvShow) = CleanTitleAndExtractYear(video.Title, video.SourcePath);
        if (string.IsNullOrWhiteSpace(cleanTitle) || cancellationToken.IsCancellationRequested)
        {
            return (null, isTvShow, cleanTitle);
        }

        string? yearStr = year?.ToString();
        var tvSearchCache = new Dictionary<string, List<TmdbMedia>>(StringComparer.OrdinalIgnoreCase);

        if (isTvShow)
        {
            var tvResults = await SearchTvShowsCachedAsync(tmdb, tvSearchCache, cleanTitle);
            var tvMatch = SelectBestMatch(tvResults, cleanTitle, yearStr);
            if (tvMatch != null) return (tvMatch, true, cleanTitle);

            var movieFallback = await tmdb.SearchMoviesAsync(cleanTitle, year);
            var movieFallbackMatch = PickBestTmdbMatch(movieFallback, cleanTitle, year);
            if (movieFallbackMatch != null) return (movieFallbackMatch, false, cleanTitle);

            return (null, true, cleanTitle);
        }

        string rawName = Path.GetFileNameWithoutExtension(!string.IsNullOrWhiteSpace(video.SourcePath) ? video.SourcePath : video.Title);
        var folderContext = TryInferSeriesFolderContext(video.SourcePath, rawName);

        if (folderContext != null && (folderContext.HasExplicitSeasonFolder || !year.HasValue))
        {
            var folderMatch = await TryResolveEpisodeByShowAndNameAsync(
                tmdb, tvSearchCache, folderContext.SeriesTitle, folderContext.SeasonNumber, rawName, null, cancellationToken);
            if (folderMatch != null)
            {
                return (folderMatch.Value.Show, true, folderMatch.Value.Show.DisplayTitle);
            }
        }

        if (year.HasValue)
        {
            var datedMovies = await tmdb.SearchMoviesAsync(cleanTitle, year);
            var datedMatch = PickBestTmdbMatch(datedMovies, cleanTitle, year);
            if (datedMatch != null) return (datedMatch, false, cleanTitle);
        }

        var movies = await tmdb.SearchMoviesAsync(cleanTitle, null);
        var movieMatch = PickBestTmdbMatch(movies, cleanTitle, year);
        if (movieMatch != null) return (movieMatch, false, cleanTitle);

        var tvFallback = await TryResolveUnnumberedTvAsync(tmdb, tvSearchCache, rawName, cleanTitle, folderContext, cancellationToken);
        if (tvFallback != null)
        {
            return (tvFallback.Value.Show, true, tvFallback.Value.Show.DisplayTitle);
        }

        return (null, false, cleanTitle);
    }

    private static async Task<bool> ApplyTvMetadataAsync(
        MediaItem item,
        ITmdbService tmdb,
        TmdbMedia show,
        TmdbEpisode? episode,
        TmdbTvDetails? preloadedDetails,
        int? resolvedSeasonNumber,
        int? resolvedEpisodeNumber,
        string? fallbackSeriesTitle,
        bool markAsEpisode)
    {
        var tvDetails = preloadedDetails ?? await tmdb.GetTvFullDetailsAsync(show.Id);
        TmdbCreditsResponse? tvCredits = null;
        if ((episode?.Crew == null || episode.Crew.Count == 0) &&
            (tvDetails?.CreatedBy == null || tvDetails.CreatedBy.Count == 0) &&
            (tvDetails?.AggregateCredits?.Crew == null || tvDetails.AggregateCredits.Crew.Count == 0))
        {
            tvCredits = await tmdb.GetCreditsAsync(show.Id, "tv");
        }
        var (cleanBackdrop, showLogo) = await tmdb.GetTvShowBackdropAndLogoAsync(show.Id);

        string? posterPath = !string.IsNullOrEmpty(show.PosterPath) ? show.PosterPath : tvDetails?.PosterPath;
        string? newPosterUrl = !string.IsNullOrEmpty(posterPath)
            ? $"https://image.tmdb.org/t/p/w500{posterPath}"
            : null;

        string? episodeStillUrl = markAsEpisode && !string.IsNullOrEmpty(episode?.StillPath)
            ? $"https://image.tmdb.org/t/p/w780{episode.StillPath}"
            : null;

        string? newBackdropUrl = cleanBackdrop;
        if (string.IsNullOrEmpty(newBackdropUrl))
        {
            string? rawBackdrop = !string.IsNullOrEmpty(show.BackdropPath) ? show.BackdropPath : tvDetails?.BackdropPath;
            if (!string.IsNullOrEmpty(rawBackdrop))
            {
                newBackdropUrl = $"https://image.tmdb.org/t/p/w1280{rawBackdrop}";
            }
            else if (!string.IsNullOrEmpty(episodeStillUrl))
            {
                newBackdropUrl = episodeStillUrl;
            }
        }
        string? newLogoUrl = showLogo;

        string? showName = !string.IsNullOrWhiteSpace(tvDetails?.Name)
            ? tvDetails.Name.Trim()
            : (!string.IsNullOrWhiteSpace(show.Name) ? show.Name.Trim() : fallbackSeriesTitle);
        string? newEpisodeTitle = markAsEpisode && !string.IsNullOrWhiteSpace(episode?.Name) ? episode.Name.Trim() : null;
        string? newOfficialTitle = markAsEpisode ? (newEpisodeTitle ?? showName) : showName;
        string? newDirector = ResolveTvCreatorsOrDirectors(episode, tvDetails, tvCredits);
        string? newReleaseYear = null;

        var airDate = markAsEpisode ? episode?.AirDate : null;
        if (!string.IsNullOrEmpty(airDate) && airDate.Length >= 4)
        {
            newReleaseYear = airDate.Substring(0, 4);
        }
        else
        {
            var showAirDate = !string.IsNullOrEmpty(show.FirstAirDate) ? show.FirstAirDate : tvDetails?.FirstAirDate;
            if (!string.IsNullOrEmpty(showAirDate) && showAirDate.Length >= 4)
            {
                newReleaseYear = showAirDate.Substring(0, 4);
            }
        }

        string? newOverview = markAsEpisode && !string.IsNullOrWhiteSpace(episode?.Overview)
            ? episode.Overview
            : (!string.IsNullOrWhiteSpace(tvDetails?.Overview) ? tvDetails.Overview : show.Overview);
        string? newGenre = FormatExplicitGenres(tvDetails?.Genres)
            ?? await ResolveGenresAsync(show.GenreIds, tmdb, isTv: true);

        ApplyPropertyUpdate(() =>
        {
            if (!string.IsNullOrEmpty(newPosterUrl)) item.PosterUrl = newPosterUrl;
            if (!string.IsNullOrEmpty(newBackdropUrl)) item.BackdropUrl = newBackdropUrl;
            if (!string.IsNullOrEmpty(newLogoUrl)) item.LogoUrl = newLogoUrl;
            if (!string.IsNullOrEmpty(episodeStillUrl) && string.IsNullOrEmpty(item.EpisodeStillUrl))
                item.EpisodeStillUrl = episodeStillUrl;
            if (markAsEpisode)
            {
                if (!string.IsNullOrEmpty(showName)) item.SeriesTitle = showName;
                if (resolvedSeasonNumber.HasValue && resolvedSeasonNumber.Value > 0) item.SeasonNumber = resolvedSeasonNumber.Value;
                if (resolvedEpisodeNumber.HasValue && resolvedEpisodeNumber.Value > 0) item.EpisodeNumber = resolvedEpisodeNumber.Value;
                if (!string.IsNullOrEmpty(newEpisodeTitle)) item.EpisodeTitle = newEpisodeTitle;
            }
            if (!string.IsNullOrEmpty(newOfficialTitle)) item.OfficialTitle = newOfficialTitle;
            if (!string.IsNullOrEmpty(newDirector))
                item.Director = newDirector;
            else if (IsPlaceholderDirector(item.Director))
                item.Director = null;
            if (!string.IsNullOrEmpty(newReleaseYear)) item.ReleaseYear = newReleaseYear;
            if (!string.IsNullOrEmpty(newOverview)) item.Description = newOverview;
            if (!string.IsNullOrEmpty(newGenre)) item.Genre = newGenre;
        });

        SyncWithRecentlyPlayed(
            item, newPosterUrl, newReleaseYear, newBackdropUrl, newLogoUrl,
            clearIfEmpty: false,
            director: newDirector,
            description: newOverview,
            genre: newGenre,
            officialTitle: newOfficialTitle,
            seriesTitle: markAsEpisode ? showName : null,
            episodeTitle: newEpisodeTitle,
            seasonNumber: markAsEpisode ? resolvedSeasonNumber : null,
            episodeNumber: markAsEpisode ? resolvedEpisodeNumber : null);
        return true;
    }

    private static async Task<bool> ApplyMovieMetadataAsync(MediaItem item, ITmdbService tmdb, TmdbMedia bestMatch)
    {
        var movieDetails = await tmdb.GetMovieFullDetailsAsync(bestMatch.Id);
        var credits = movieDetails?.Credits;
        if (credits?.Crew == null || credits.Crew.Count == 0)
        {
            credits = await tmdb.GetCreditsAsync(bestMatch.Id, "movie");
        }
        var (cleanBackdrop, movieLogo) = await tmdb.GetMovieBackdropAndLogoAsync(bestMatch.Id);

        string? posterPath = !string.IsNullOrEmpty(movieDetails?.PosterPath) ? movieDetails.PosterPath : bestMatch.PosterPath;
        string? newPosterUrl = !string.IsNullOrEmpty(posterPath)
            ? $"https://image.tmdb.org/t/p/w500{posterPath}"
            : null;

        string? newBackdropUrl = cleanBackdrop;
        if (string.IsNullOrEmpty(newBackdropUrl))
        {
            string? rawBackdrop = !string.IsNullOrEmpty(movieDetails?.BackdropPath) ? movieDetails.BackdropPath : bestMatch.BackdropPath;
            if (!string.IsNullOrEmpty(rawBackdrop))
            {
                newBackdropUrl = $"https://image.tmdb.org/t/p/w1280{rawBackdrop}";
            }
        }

        string? newLogoUrl = movieLogo;
        string? newReleaseYear = null;
        string? relDate = !string.IsNullOrEmpty(movieDetails?.ReleaseDate)
            ? movieDetails.ReleaseDate
            : (!string.IsNullOrEmpty(bestMatch.ReleaseDate) ? bestMatch.ReleaseDate : bestMatch.FirstAirDate);
        if (!string.IsNullOrEmpty(relDate) && relDate.Length >= 4)
        {
            newReleaseYear = relDate.Substring(0, 4);
        }

        string? newOfficialTitle = !string.IsNullOrWhiteSpace(movieDetails?.Title)
            ? movieDetails.Title.Trim()
            : (!string.IsNullOrWhiteSpace(bestMatch.Title) ? bestMatch.Title.Trim() : null);
        string? newDirector = ResolveDirectorsFromCrew(credits?.Crew, allowCreatorFallback: false);
        string? newOverview = !string.IsNullOrWhiteSpace(movieDetails?.Overview) ? movieDetails.Overview : bestMatch.Overview;
        string? newGenre = FormatExplicitGenres(movieDetails?.Genres)
            ?? await ResolveGenresAsync(bestMatch.GenreIds, tmdb, isTv: false);
        int? newCollectionId = movieDetails?.BelongsToCollection?.Id > 0
            ? movieDetails.BelongsToCollection.Id
            : null;
        string? newCollectionName = !string.IsNullOrWhiteSpace(movieDetails?.BelongsToCollection?.Name)
            ? movieDetails.BelongsToCollection.Name.Trim()
            : null;

        ApplyPropertyUpdate(() =>
        {
            if (!string.IsNullOrEmpty(newPosterUrl)) item.PosterUrl = newPosterUrl;
            if (!string.IsNullOrEmpty(newBackdropUrl)) item.BackdropUrl = newBackdropUrl;
            if (!string.IsNullOrEmpty(newLogoUrl)) item.LogoUrl = newLogoUrl;
            if (!string.IsNullOrEmpty(newOfficialTitle)) item.OfficialTitle = newOfficialTitle;
            if (!string.IsNullOrEmpty(newDirector))
                item.Director = newDirector;
            else if (IsPlaceholderDirector(item.Director))
                item.Director = null;
            if (!string.IsNullOrEmpty(newReleaseYear)) item.ReleaseYear = newReleaseYear;
            if (!string.IsNullOrEmpty(newOverview)) item.Description = newOverview;
            if (!string.IsNullOrEmpty(newGenre)) item.Genre = newGenre;
            if (newCollectionId.HasValue) item.CollectionId = newCollectionId;
            if (!string.IsNullOrEmpty(newCollectionName)) item.CollectionName = newCollectionName;
            // Ensure confirmed movies never keep stale default TV episode numbers.
            if (!item.IsSeries && string.IsNullOrWhiteSpace(item.SeriesTitle))
            {
                item.SeasonNumber = 0;
                item.EpisodeNumber = 0;
            }
        });

        SyncWithRecentlyPlayed(
            item, newPosterUrl, newReleaseYear, newBackdropUrl, newLogoUrl,
            clearIfEmpty: false,
            director: newDirector,
            description: newOverview,
            genre: newGenre,
            officialTitle: newOfficialTitle,
            collectionId: newCollectionId,
            collectionName: newCollectionName);
        return true;
    }

    private static SeriesFolderContext? TryInferSeriesFolderContext(string? sourcePath, string rawFilenameWithoutExt)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;

        try
        {
            int? seasonHint = TryInferSeasonFromPath(sourcePath);
            bool hasSeasonFolder = seasonHint.HasValue;
            string seriesFolder = InferSeriesTitleFromPath(sourcePath);
            if (string.IsNullOrWhiteSpace(seriesFolder)) return null;

            string normSeries = LocalMediaMatcher.CleanTitleForComparison(seriesFolder);
            if (string.IsNullOrWhiteSpace(normSeries) ||
                GenericMediaFolders.Contains(normSeries) ||
                Regex.IsMatch(normSeries, @"^\d{4}$"))
            {
                return null;
            }

            string cleanFile = CleanVideoTitle(rawFilenameWithoutExt, stripYear: true);
            string normFile = LocalMediaMatcher.CleanTitleForComparison(cleanFile);
            if (!hasSeasonFolder && string.Equals(normSeries, normFile, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new SeriesFolderContext(seriesFolder, seasonHint, hasSeasonFolder);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<List<TmdbMedia>> SearchTvShowsCachedAsync(
        ITmdbService tmdb,
        Dictionary<string, List<TmdbMedia>> cache,
        string query)
    {
        string trimmed = query.Trim();
        if (cache.TryGetValue(trimmed, out var cached)) return cached;

        var results = await tmdb.SearchTvShowsAsync(trimmed);
        cache[trimmed] = results ?? new List<TmdbMedia>();
        return cache[trimmed];
    }

    private static async Task<(TmdbMedia Show, TmdbTvDetails? Details, TmdbEpisode? Episode, int SeasonNumber, int EpisodeNumber)?> TryResolveEpisodeByShowAndNameAsync(
        ITmdbService tmdb,
        Dictionary<string, List<TmdbMedia>> tvSearchCache,
        string showCandidate,
        int? seasonHint,
        string rawEpisodeText,
        int? explicitEpHint,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(showCandidate) || string.IsNullOrWhiteSpace(rawEpisodeText)) return null;

        var (epHintFromText, epClean) = CleanEpisodeSegment(rawEpisodeText);
        if (string.IsNullOrWhiteSpace(epClean)) return null;

        var tvResults = await SearchTvShowsCachedAsync(tmdb, tvSearchCache, showCandidate);
        var show = PickBestTmdbMatch(tvResults, showCandidate, null);
        if (show == null || cancellationToken.IsCancellationRequested) return null;

        var (details, matchedEp) = await FindBestEpisodeByNameAsync(
            tmdb, show.Id, seasonHint, epClean, explicitEpHint ?? epHintFromText, cancellationToken);
        if (matchedEp == null || cancellationToken.IsCancellationRequested) return null;

        var fullEpisode = await tmdb.GetTvEpisodeAsync(show.Id, matchedEp.SeasonNumber, matchedEp.EpisodeNumber)
            ?? new TmdbEpisode
            {
                Id = matchedEp.Episode.Id,
                Name = matchedEp.Episode.Name,
                Overview = matchedEp.Episode.Overview ?? string.Empty,
                AirDate = matchedEp.Episode.AirDate,
                StillPath = matchedEp.Episode.StillPath,
                SeasonNumber = matchedEp.SeasonNumber,
                EpisodeNumber = matchedEp.EpisodeNumber
            };
        return (show, details, fullEpisode, matchedEp.SeasonNumber, matchedEp.EpisodeNumber);
    }

    private static async Task<(TmdbMedia Show, TmdbTvDetails? Details, TmdbEpisode? Episode, int? SeasonNumber, int? EpisodeNumber, string? FallbackSeriesTitle, bool MarkAsEpisode)?> TryResolveUnnumberedTvAsync(
        ITmdbService tmdb,
        Dictionary<string, List<TmdbMedia>> tvSearchCache,
        string rawFilenameWithoutExt,
        string cleanFullTitle,
        SeriesFolderContext? folderContext,
        CancellationToken cancellationToken = default)
    {
        var splits = BuildShowEpisodeCandidates(rawFilenameWithoutExt);

        // 1. Explicit delimiter splits first (e.g. "Star Wars - Visions - Lop & Ocho", "A Knight of the Seven Kingdoms - Seven")
        foreach (var split in splits.Where(s => s.IsExplicitSeparator))
        {
            if (cancellationToken.IsCancellationRequested) return null;
            var match = await TryResolveEpisodeByShowAndNameAsync(
                tmdb, tvSearchCache, split.ShowCandidate, folderContext?.SeasonNumber, split.EpisodeCandidate, split.EpisodeNumberHint, cancellationToken);
            if (match != null)
            {
                return (match.Value.Show, match.Value.Details, match.Value.Episode,
                    match.Value.SeasonNumber, match.Value.EpisodeNumber,
                    match.Value.Show.Name ?? split.ShowCandidate, true);
            }
        }

        // 2. Full filename as a TV show title (e.g. "Star Wars - Visions.mkv")
        var fullShowResults = await SearchTvShowsCachedAsync(tmdb, tvSearchCache, cleanFullTitle);
        var fullShow = PickBestTmdbMatch(fullShowResults, cleanFullTitle, null);
        if (fullShow != null)
        {
            return (fullShow, null, null, null, null, fullShow.Name ?? cleanFullTitle, false);
        }

        // 3. Progressive word splits for space/dot-separated files (e.g. "Star.Wars.Visions.Lop.and.Ocho.mkv")
        foreach (var split in splits.Where(s => !s.IsExplicitSeparator))
        {
            if (cancellationToken.IsCancellationRequested) return null;
            var match = await TryResolveEpisodeByShowAndNameAsync(
                tmdb, tvSearchCache, split.ShowCandidate, folderContext?.SeasonNumber, split.EpisodeCandidate, split.EpisodeNumberHint, cancellationToken);
            if (match != null)
            {
                return (match.Value.Show, match.Value.Details, match.Value.Episode,
                    match.Value.SeasonNumber, match.Value.EpisodeNumber,
                    match.Value.Show.Name ?? split.ShowCandidate, true);
            }
        }

        // 4. Explicit Season folder fallback (e.g. "Star Wars Visions/Season 1/CustomName.mkv")
        if (folderContext?.HasExplicitSeasonFolder == true)
        {
            var folderShowResults = await SearchTvShowsCachedAsync(tmdb, tvSearchCache, folderContext.SeriesTitle);
            var folderShow = PickBestTmdbMatch(folderShowResults, folderContext.SeriesTitle, null);
            if (folderShow != null)
            {
                return (folderShow, null, null, null, null, folderShow.Name ?? folderContext.SeriesTitle, false);
            }
        }

        return null;
    }

    private static List<ShowEpisodeCandidate> BuildShowEpisodeCandidates(string rawTitleWithoutExt)
    {
        var results = new List<ShowEpisodeCandidate>();
        if (string.IsNullOrWhiteSpace(rawTitleWithoutExt)) return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddCandidate(string showRaw, string epRaw, int? epNumHint, bool isExplicit)
        {
            string showClean = CleanTvShowSegment(showRaw);
            var (hintFromEp, epClean) = CleanEpisodeSegment(epRaw);
            int? finalHint = epNumHint ?? hintFromEp;
            if (string.IsNullOrWhiteSpace(showClean) || string.IsNullOrWhiteSpace(epClean)) return;

            string key = $"{showClean}|{epClean}|{isExplicit}";
            if (seen.Add(key))
            {
                results.Add(new ShowEpisodeCandidate(showClean, epClean, finalHint, isExplicit));
            }
        }

        string withoutBrackets = Regex.Replace(rawTitleWithoutExt, @"\[[^\]]*\]", " ").Trim();
        var segments = Regex.Split(withoutBrackets, @"\s+[-–—:]\s+|_+[-–—]+_+")
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();

        if (segments.Length >= 2)
        {
            for (int split = segments.Length - 1; split >= 1; split--)
            {
                string showRaw = string.Join(" ", segments.Take(split));
                string epRaw = string.Join(" ", segments.Skip(split));
                AddCandidate(showRaw, epRaw, null, isExplicit: true);
            }
        }

        string cleanNoYear = CleanVideoTitle(rawTitleWithoutExt, stripYear: false);
        var words = cleanNoYear.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is >= 2 and <= 10)
        {
            int maxShowWords = Math.Min(words.Length - 1, 5);
            for (int k = maxShowWords; k >= 1; k--)
            {
                string showRaw = string.Join(" ", words.Take(k));
                string epRaw = string.Join(" ", words.Skip(k));
                AddCandidate(showRaw, epRaw, null, isExplicit: false);
            }
        }

        return results;
    }

    private static string CleanTvShowSegment(string rawShowSegment)
    {
        if (string.IsNullOrWhiteSpace(rawShowSegment)) return string.Empty;
        string stripped = Regex.Replace(rawShowSegment, @"[\(\[]\s*(?:19|20)\d{2}\s*[\)\]]", " ");
        return CleanVideoTitle(stripped, stripYear: true);
    }

    private static (int? EpisodeNumberHint, string CleanEpisode) CleanEpisodeSegment(string rawEpisodeSegment)
    {
        if (string.IsNullOrWhiteSpace(rawEpisodeSegment)) return (null, string.Empty);

        string s = Regex.Replace(rawEpisodeSegment, @"\[[^\]]*\]|\(\s*(?:19|20)\d{2}\s*\)", " ").Trim();
        int? epHint = null;

        var delimitedNum = Regex.Match(s, @"^(?<ep>\d{1,3})\s*[-._)]\s*(?<rest>.+)$");
        if (delimitedNum.Success && int.TryParse(delimitedNum.Groups["ep"].Value, out int parsedDelim) && parsedDelim > 0 && parsedDelim < 300)
        {
            epHint = parsedDelim;
            s = delimitedNum.Groups["rest"].Value;
        }
        else
        {
            var zeroPaddedNum = Regex.Match(s, @"^(?<ep>0\d{1,2})\s+(?<rest>[A-Za-z].+)$");
            if (zeroPaddedNum.Success && int.TryParse(zeroPaddedNum.Groups["ep"].Value, out int parsedPad) && parsedPad > 0)
            {
                epHint = parsedPad;
                s = zeroPaddedNum.Groups["rest"].Value;
            }
        }

        return (epHint, CleanVideoTitle(s, stripYear: false));
    }

    private sealed record MatchedEpisodeCandidate(int SeasonNumber, int EpisodeNumber, TmdbEpisodeSummary Episode, double Score);

    private static async Task<(TmdbTvDetails? Details, MatchedEpisodeCandidate? Match)> FindBestEpisodeByNameAsync(
        ITmdbService tmdb,
        int showId,
        int? seasonHint,
        string episodeCandidate,
        int? episodeNumberHint,
        CancellationToken cancellationToken = default)
    {
        string normTarget = LocalMediaMatcher.CleanTitleForComparison(episodeCandidate);
        if (string.IsNullOrWhiteSpace(normTarget)) return (null, null);

        var tvDetails = await tmdb.GetTvFullDetailsAsync(showId, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return (tvDetails, null);

        var regularSeasons = (tvDetails?.Seasons ?? new List<TmdbTvSeasonSummary>())
            .Where(s => s.SeasonNumber > 0)
            .Select(s => s.SeasonNumber)
            .Distinct()
            .OrderBy(n => n)
            .ToList();

        bool hasSpecials = tvDetails?.Seasons?.Any(s => s.SeasonNumber == 0) == true;
        if (regularSeasons.Count == 0)
        {
            regularSeasons.Add(seasonHint is > 0 ? seasonHint.Value : 1);
        }

        var orderedSeasons = new List<int>();
        if (seasonHint.HasValue && seasonHint.Value >= 0)
        {
            orderedSeasons.Add(seasonHint.Value);
        }
        foreach (int sNum in regularSeasons)
        {
            if (!orderedSeasons.Contains(sNum)) orderedSeasons.Add(sNum);
        }

        const int MaxSeasonsToScan = 25;
        const double MinimumEpisodeMatchScore = 72.0;

        MatchedEpisodeCandidate? best = null;
        foreach (int sNum in orderedSeasons.Take(MaxSeasonsToScan))
        {
            if (cancellationToken.IsCancellationRequested) break;
            var seasonData = await tmdb.GetTvSeasonAsync(showId, sNum, cancellationToken);
            if (seasonData?.Episodes == null || seasonData.Episodes.Count == 0) continue;

            foreach (var ep in seasonData.Episodes)
            {
                double score = ScoreEpisodeNameMatch(normTarget, episodeNumberHint, ep);
                if (score >= MinimumEpisodeMatchScore && (best == null || score > best.Score))
                {
                    int resolvedEpNum = ep.EpisodeNumber > 0 ? ep.EpisodeNumber : (episodeNumberHint ?? 1);
                    best = new MatchedEpisodeCandidate(sNum, resolvedEpNum, ep, score);
                }
            }

            if (best != null && best.Score >= 95.0)
            {
                return (tvDetails, best);
            }
        }

        if (best == null && hasSpecials && !orderedSeasons.Contains(0) && !cancellationToken.IsCancellationRequested)
        {
            var specials = await tmdb.GetTvSeasonAsync(showId, 0, cancellationToken);
            if (specials?.Episodes != null)
            {
                foreach (var ep in specials.Episodes)
                {
                    double score = ScoreEpisodeNameMatch(normTarget, episodeNumberHint, ep);
                    if (score >= MinimumEpisodeMatchScore && (best == null || score > best.Score))
                    {
                        int resolvedEpNum = ep.EpisodeNumber > 0 ? ep.EpisodeNumber : (episodeNumberHint ?? 1);
                        best = new MatchedEpisodeCandidate(0, resolvedEpNum, ep, score);
                    }
                }
            }
        }

        return (tvDetails, best);
    }

    private static double ScoreEpisodeNameMatch(string normTarget, int? episodeNumberHint, TmdbEpisodeSummary? episode)
    {
        if (episode == null || string.IsNullOrWhiteSpace(episode.Name)) return 0;

        string normEp = LocalMediaMatcher.CleanTitleForComparison(episode.Name);
        if (string.IsNullOrWhiteSpace(normEp)) return 0;

        static string StripArticle(string s)
        {
            if (s.StartsWith("the ", StringComparison.OrdinalIgnoreCase)) return s.Substring(4);
            if (s.StartsWith("a ", StringComparison.OrdinalIgnoreCase)) return s.Substring(2);
            if (s.StartsWith("an ", StringComparison.OrdinalIgnoreCase)) return s.Substring(3);
            return s;
        }

        double score = 0;
        if (string.Equals(normTarget, normEp, StringComparison.OrdinalIgnoreCase))
        {
            score = 100.0;
        }
        else
        {
            string compactTarget = normTarget.Replace(" ", "");
            string compactEp = normEp.Replace(" ", "");
            if (compactTarget.Length >= 4 && string.Equals(compactTarget, compactEp, StringComparison.OrdinalIgnoreCase))
            {
                score = 95.0;
            }
            else
            {
                string stripTarget = StripArticle(normTarget);
                string stripEp = StripArticle(normEp);
                if (stripTarget.Length >= 3 && stripEp.Length >= 3 &&
                    string.Equals(stripTarget, stripEp, StringComparison.OrdinalIgnoreCase))
                {
                    score = 92.0;
                }
                else if (normTarget.Length >= 4 && normEp.Length >= 4)
                {
                    int maxLen = Math.Max(normTarget.Length, normEp.Length);
                    int levDist = ComputeLevenshteinDistance(normTarget, normEp);
                    double levSim = maxLen > 0 ? 1.0 - ((double)levDist / maxLen) : 0.0;
                    if (levSim >= 0.85)
                    {
                        score = 85.0 * levSim;
                    }
                }
            }
        }

        if (score > 0 && episodeNumberHint.HasValue && episode.EpisodeNumber == episodeNumberHint.Value)
        {
            score += 10.0;
        }

        return score;
    }

    private static readonly Dictionary<int, string> TmdbGenreNames = new()
    {
        { 28, "Action" },
        { 12, "Adventure" },
        { 16, "Animation" },
        { 35, "Comedy" },
        { 80, "Crime" },
        { 99, "Documentary" },
        { 18, "Drama" },
        { 10751, "Family" },
        { 14, "Fantasy" },
        { 36, "History" },
        { 27, "Horror" },
        { 10402, "Music" },
        { 9648, "Mystery" },
        { 10749, "Romance" },
        { 878, "Science Fiction" },
        { 10770, "TV Movie" },
        { 53, "Thriller" },
        { 10752, "War" },
        { 37, "Western" },
        { 10759, "Action & Adventure" },
        { 10762, "Kids" },
        { 10763, "News" },
        { 10764, "Reality" },
        { 10765, "Sci-Fi & Fantasy" },
        { 10766, "Soap" },
        { 10767, "Talk" },
        { 10768, "War & Politics" }
    };

    private static readonly Regex YearMatchRegex = new(@"\b((?:19|20)\d{2})\b", RegexOptions.Compiled);

    private const int MaxGenreCacheEntries = 256;
    private static readonly ConcurrentDictionary<int, string> _movieGenreCache = new();
    private static readonly ConcurrentDictionary<int, string> _tvGenreCache = new();
    private static readonly IDisposable _genreCacheTrimToken = MemoryTrimHelper.RegisterTrimAction(
        "VideoMetadataHelper.GenreCache",
        tier =>
        {
            if (tier >= MemoryTrimTier.Deep)
            {
                _movieGenreCache?.Clear();
                _tvGenreCache?.Clear();
            }
        });

    private static async Task<string?> ResolveGenresAsync(IEnumerable<int>? genreIds, ITmdbService tmdb, bool isTv)
    {
        if (genreIds == null) return null;
        var ids = genreIds.ToList();
        if (ids.Count == 0) return null;

        var cache = isTv ? _tvGenreCache : _movieGenreCache;
        _ = _genreCacheTrimToken;
        if (cache.IsEmpty)
        {
            try
            {
                var remoteGenres = isTv
                    ? await tmdb.GetTvGenresAsync()
                    : await tmdb.GetMovieGenresAsync();
                if (remoteGenres != null)
                {
                    foreach (var g in remoteGenres)
                    {
                        if (g.Id > 0 && !string.IsNullOrWhiteSpace(g.Name) && cache.Count < MaxGenreCacheEntries)
                        {
                            cache.TryAdd(g.Id, g.Name.Trim());
                        }
                    }
                }
            }
            catch
            {
                // Fall back to static TMDB genre table if offline
            }
        }

        var names = new List<string>(ids.Count);
        foreach (int id in ids)
        {
            if (cache.TryGetValue(id, out var dynamicName))
            {
                names.Add(dynamicName);
            }
            else if (TmdbGenreNames.TryGetValue(id, out var staticName))
            {
                names.Add(staticName);
            }
        }

        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    public static void SyncWithRecentlyPlayed(
        MediaItem sourceItem,
        string? posterUrl,
        string? releaseYear,
        string? backdropUrl = null,
        string? logoUrl = null,
        bool clearIfEmpty = false,
        string? director = null,
        string? description = null,
        string? genre = null,
        string? officialTitle = null,
        string? seriesTitle = null,
        string? episodeTitle = null,
        int? seasonNumber = null,
        int? episodeNumber = null,
        int? collectionId = null,
        string? collectionName = null)
    {
        if (sourceItem == null) return;
        try
        {
            if (App.Services == null) return;
            var history = AppServices.History?.RecentlyPlayed;
            if (history == null) return;
            var recentMatch = history.FirstOrDefault(h =>
                (!string.IsNullOrEmpty(h.SourcePath) && string.Equals(h.SourcePath, sourceItem.SourcePath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(h.Id) && string.Equals(h.Id, sourceItem.Id, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(h.Title) && string.Equals(h.Title, sourceItem.Title, StringComparison.OrdinalIgnoreCase)));

            if (recentMatch != null)
            {
                void UpdateHistoryItem()
                {
                    if (clearIfEmpty)
                    {
                        recentMatch.PosterUrl = posterUrl;
                        recentMatch.BackdropUrl = backdropUrl;
                        recentMatch.LogoUrl = logoUrl;
                        recentMatch.ReleaseYear = releaseYear;
                        recentMatch.OfficialTitle = null;
                        recentMatch.Director = null;
                        recentMatch.Description = null;
                        recentMatch.Genre = null;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(posterUrl)) recentMatch.PosterUrl = posterUrl;
                        if (!string.IsNullOrEmpty(backdropUrl)) recentMatch.BackdropUrl = backdropUrl;
                        if (!string.IsNullOrEmpty(logoUrl)) recentMatch.LogoUrl = logoUrl;
                        if (!string.IsNullOrEmpty(releaseYear)) recentMatch.ReleaseYear = releaseYear;
                        if (!string.IsNullOrEmpty(officialTitle)) recentMatch.OfficialTitle = officialTitle;
                        if (!string.IsNullOrEmpty(seriesTitle)) recentMatch.SeriesTitle = seriesTitle;
                        if (!string.IsNullOrEmpty(episodeTitle)) recentMatch.EpisodeTitle = episodeTitle;
                        if (seasonNumber.HasValue && seasonNumber.Value > 0) recentMatch.SeasonNumber = seasonNumber.Value;
                        if (episodeNumber.HasValue && episodeNumber.Value > 0) recentMatch.EpisodeNumber = episodeNumber.Value;
                        if (collectionId.HasValue && collectionId.Value > 0) recentMatch.CollectionId = collectionId.Value;
                        if (!string.IsNullOrEmpty(collectionName)) recentMatch.CollectionName = collectionName;
                        if (!string.IsNullOrEmpty(director))
                            recentMatch.Director = director;
                        else if (IsPlaceholderDirector(recentMatch.Director))
                            recentMatch.Director = null;
                        if (!string.IsNullOrEmpty(description)) recentMatch.Description = description;
                        if (!string.IsNullOrEmpty(genre)) recentMatch.Genre = genre;
                    }
                    _ = AppServices.History.SaveHistoryAsync();
                }

                var dispatcher = App.MainWindowInstance?.DispatcherQueue;
                if (dispatcher != null && !dispatcher.HasThreadAccess)
                {
                    dispatcher.TryEnqueue(UpdateHistoryItem);
                }
                else
                {
                    UpdateHistoryItem();
                }
            }
        }
        catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
    }
}

public sealed record EpisodeLookup(string SeriesTitle, int SeasonNumber, int EpisodeNumber);
