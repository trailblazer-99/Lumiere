using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services;
using LumiereMediaPlayer.Services.Streaming;

namespace LumiereMediaPlayer.Helpers;

public static class VideoMetadataHelper
{
    private static readonly ITmdbService _sharedTmdbService = new TmdbService();

    private static readonly HashSet<string> KnownVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".m2ts", ".vob", ".iso", ".mpg", ".mpeg"
    };

    public static string CleanVideoTitle(string rawTitle, bool stripYear = true)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return string.Empty;

        string title = rawTitle;
        try
        {
            string ext = Path.GetExtension(rawTitle);
            if (!string.IsNullOrEmpty(ext) && KnownVideoExtensions.Contains(ext))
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
        catch
        {
        }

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
            catch { }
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

            if (!match.Success) return null;

            season = TryInferSeasonFromPath(item.SourcePath) ?? 1;
            int.TryParse(match.Groups["episode"].Value, out episode);
        }

        if (season <= 0 || episode <= 0) return null;

        if (string.IsNullOrWhiteSpace(seriesTitle))
        {
            seriesTitle = InferSeriesTitleFromPath(item.SourcePath);
        }

        if (string.IsNullOrWhiteSpace(seriesTitle)) return null;

        return new EpisodeLookup(seriesTitle, season, episode);
    }

    public static TmdbMedia? SelectBestMatch(IEnumerable<TmdbMedia> results, string query, string? year = null)
    {
        int? parsedYear = null;
        if (!string.IsNullOrEmpty(year) && int.TryParse(year, out int y)) parsedYear = y;
        return PickBestTmdbMatch(results, query, parsedYear);
    }

    public static async Task<bool> PopulateTmdbDataAsync(MediaItem item, ITmdbService? tmdbService = null)
    {
        if (item == null || item.IsFolder) return false;

        if (IsLikelyPersonalOrScreenRecording(item.Title, item.SourcePath))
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
                if (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    item.PosterUrl = null;
                }
                if (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    item.BackdropUrl = null;
                }
                item.LogoUrl = null;
                item.Director = null;
                item.Description = null;
                item.Genre = null;
                item.ReleaseYear = fallbackYear;

                App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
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
        var yearRegex = new Regex(@"\b((?:19|20)\d{2})\b");
        if (!string.IsNullOrEmpty(item.SourcePath))
        {
            var match = yearRegex.Match(Path.GetFileName(item.SourcePath));
            if (match.Success) year = match.Groups[1].Value;
        }
        if (string.IsNullOrEmpty(year) && !string.IsNullOrEmpty(item.Title))
        {
            var match = yearRegex.Match(item.Title);
            if (match.Success) year = match.Groups[1].Value;
        }

        var episodeLookup = TryCreateEpisodeLookup(item);
        bool hasOnlineMetadata = !string.IsNullOrEmpty(item.PosterUrl) &&
                                 item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                                 !string.IsNullOrEmpty(item.LogoUrl);
        if (hasOnlineMetadata && episodeLookup == null)
        {
            var fn = Path.GetFileNameWithoutExtension(item.SourcePath ?? item.Title);
            var ct = CleanVideoTitle(fn);
            if (!string.IsNullOrEmpty(year) && !string.IsNullOrEmpty(item.ReleaseYear) && item.ReleaseYear.Length == 4 && item.ReleaseYear != year)
            {
                // Bypassed early return to correct incorrect metadata match
            }
            else if (!string.IsNullOrEmpty(ct) && !string.IsNullOrEmpty(item.Description) &&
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

        // Default fallback to show file format
        if (string.IsNullOrEmpty(item.ReleaseYear) || item.ReleaseYear.Length != 4)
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
                var (cleanBackdrop, showLogo) = await tmdb.GetTvShowBackdropAndLogoAsync(show.Id);

                string? newPosterUrl = null;
                if (!string.IsNullOrEmpty(show.PosterPath))
                {
                    newPosterUrl = $"https://image.tmdb.org/t/p/w500{show.PosterPath}";
                }

                string? newBackdropUrl = cleanBackdrop;
                if (string.IsNullOrEmpty(newBackdropUrl))
                {
                    if (!string.IsNullOrEmpty(show.BackdropPath))
                    {
                        newBackdropUrl = $"https://image.tmdb.org/t/p/w1280{show.BackdropPath}";
                    }
                    else if (!string.IsNullOrEmpty(episode?.StillPath))
                    {
                        newBackdropUrl = $"https://image.tmdb.org/t/p/w780{episode.StillPath}";
                    }
                }
                string? newLogoUrl = showLogo;

                string newDirector = $"TV Episode S{episodeLookup.SeasonNumber:00}E{episodeLookup.EpisodeNumber:00}";
                string? newReleaseYear = null;

                var airDate = episode?.AirDate;
                if (!string.IsNullOrEmpty(airDate) && airDate.Length >= 4)
                {
                    newReleaseYear = airDate.Substring(0, 4);
                }
                else if (!string.IsNullOrEmpty(show.FirstAirDate) && show.FirstAirDate.Length >= 4)
                {
                    newReleaseYear = show.FirstAirDate.Substring(0, 4);
                }

                string? newOverview = !string.IsNullOrWhiteSpace(episode?.Overview) ? episode.Overview : show.Overview;
                string? newGenre = await ResolveGenresAsync(show.GenreIds, tmdb, isTv: true);

                App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!string.IsNullOrEmpty(newPosterUrl)) item.PosterUrl = newPosterUrl;
                    if (!string.IsNullOrEmpty(newBackdropUrl)) item.BackdropUrl = newBackdropUrl;
                    if (!string.IsNullOrEmpty(newLogoUrl)) item.LogoUrl = newLogoUrl;
                    item.Director = newDirector;
                    if (!string.IsNullOrEmpty(newReleaseYear)) item.ReleaseYear = newReleaseYear;
                    if (!string.IsNullOrEmpty(newOverview)) item.Description = newOverview;
                    if (!string.IsNullOrEmpty(newGenre)) item.Genre = newGenre;
                });

                SyncWithRecentlyPlayed(item, newPosterUrl, newReleaseYear, newBackdropUrl, newLogoUrl);
                return true;
            }

            var filename = Path.GetFileNameWithoutExtension(item.Title);
            var cleanTitle = CleanVideoTitle(filename);
            if (string.IsNullOrWhiteSpace(cleanTitle)) return false;

            var results = await tmdb.SearchMoviesAsync(cleanTitle);
            var bestMatch = SelectBestMatch(results, cleanTitle, year);
            if (bestMatch != null)
            {
                var (cleanBackdrop, movieLogo) = await tmdb.GetMovieBackdropAndLogoAsync(bestMatch.Id);
                string? newLogoUrl = movieLogo;
                string? newPosterUrl = null;
                if (!string.IsNullOrEmpty(bestMatch.PosterPath))
                {
                    newPosterUrl = $"https://image.tmdb.org/t/p/w500{bestMatch.PosterPath}";
                }

                string? newBackdropUrl = cleanBackdrop;
                if (string.IsNullOrEmpty(newBackdropUrl) && !string.IsNullOrEmpty(bestMatch.BackdropPath))
                {
                    newBackdropUrl = $"https://image.tmdb.org/t/p/w1280{bestMatch.BackdropPath}";
                }

                string? newReleaseYear = null;
                if (!string.IsNullOrEmpty(bestMatch.ReleaseDate) && bestMatch.ReleaseDate.Length >= 4)
                {
                    newReleaseYear = bestMatch.ReleaseDate.Substring(0, 4);
                }
                else if (!string.IsNullOrEmpty(bestMatch.FirstAirDate) && bestMatch.FirstAirDate.Length >= 4)
                {
                    newReleaseYear = bestMatch.FirstAirDate.Substring(0, 4);
                }

                string? newOverview = bestMatch.Overview;
                string? newGenre = await ResolveGenresAsync(bestMatch.GenreIds, tmdb, isTv: false);

                App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                {
                    if (!string.IsNullOrEmpty(newPosterUrl)) item.PosterUrl = newPosterUrl;
                    if (!string.IsNullOrEmpty(newBackdropUrl)) item.BackdropUrl = newBackdropUrl;
                    if (!string.IsNullOrEmpty(newLogoUrl)) item.LogoUrl = newLogoUrl;
                    item.Director = "Movie";
                    if (!string.IsNullOrEmpty(newReleaseYear)) item.ReleaseYear = newReleaseYear;
                    if (!string.IsNullOrEmpty(newOverview)) item.Description = newOverview;
                    if (!string.IsNullOrEmpty(newGenre)) item.Genre = newGenre;
                });

                SyncWithRecentlyPlayed(item, newPosterUrl, newReleaseYear, newBackdropUrl, newLogoUrl);
                return true;
            }
            else
            {
                // No high-confidence movie match on TMDB!
                string fallbackYear = !string.IsNullOrEmpty(item.FileExtension) ? item.FileExtension.TrimStart('.').ToUpperInvariant() : "VIDEO";
                bool hasBogusData = (!string.IsNullOrEmpty(item.PosterUrl) && item.PosterUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                    (!string.IsNullOrEmpty(item.BackdropUrl) && item.BackdropUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ||
                                    !string.IsNullOrEmpty(item.LogoUrl) ||
                                    (!string.IsNullOrEmpty(item.ReleaseYear) && item.ReleaseYear.Length == 4 && (string.IsNullOrEmpty(year) || item.ReleaseYear != year));

                if (hasBogusData)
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
                    item.Director = null;
                    item.Description = null;
                    item.Genre = null;
                    item.ReleaseYear = fallbackYear;

                    App.MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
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
        }
        catch { }
        return false;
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

    private static readonly ConcurrentDictionary<int, string> _movieGenreCache = new();
    private static readonly ConcurrentDictionary<int, string> _tvGenreCache = new();

    private static async Task<string?> ResolveGenresAsync(IEnumerable<int>? genreIds, ITmdbService tmdb, bool isTv)
    {
        if (genreIds == null) return null;
        var ids = genreIds.ToList();
        if (ids.Count == 0) return null;

        var cache = isTv ? _tvGenreCache : _movieGenreCache;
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
                        if (g.Id > 0 && !string.IsNullOrWhiteSpace(g.Name))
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

    public static void SyncWithRecentlyPlayed(MediaItem sourceItem, string? posterUrl, string? releaseYear, string? backdropUrl = null, string? logoUrl = null, bool clearIfEmpty = false)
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
        catch { }
    }
}

public sealed record EpisodeLookup(string SeriesTitle, int SeasonNumber, int EpisodeNumber);
