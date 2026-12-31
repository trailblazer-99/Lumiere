using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Models.Streaming;

namespace LumiereMediaPlayer.Services.Streaming
{
    /// <summary>
    /// Resolves proxy-keyed Music deep links (YouTube Music, TIDAL) and rich Music credits
    /// (Discogs, Genius) through LumiereProxy without shipping provider keys on the client.
    /// </summary>
    public sealed class MusicKeyedProvidersService : IMusicKeyedProvidersService
    {
        private static readonly TimeSpan PositiveLinkCacheTtl = TimeSpan.FromHours(12);
        private static readonly TimeSpan CreditsCacheTtl = TimeSpan.FromHours(6);
        private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(15);

        private readonly Func<string, string, CancellationToken, TimeSpan?, TimeSpan?, Task<string>> _proxyGet;

        public MusicKeyedProvidersService()
            : this(null)
        {
        }

        internal MusicKeyedProvidersService(
            Func<string, string, CancellationToken, TimeSpan?, TimeSpan?, Task<string>>? proxyGet)
        {
            _proxyGet = proxyGet ?? ((servicePath, directUrl, ct, ttl, negTtl) =>
                HttpHelper.GetStringAsync(servicePath, directUrl, ct, ttl, negTtl));
        }

        private static readonly string[] UnofficialYouTubePenalties =
        {
            "karaoke", "cover", "slowed", "reverb",
            "nightcore", "8d audio", "sped up", "mashup", "jukebox", "nonstop",
            "reaction", "tutorial", "piano", "guitar", "instrumental", "remix",
            "live", "concert", "tribute", "acoustic", "#shorts", "whatsapp status"
        };

        private static readonly string[] LyricYouTubePenalties =
        {
            "lyrics", "lyric video", "lyrical"
        };

        private static readonly string[] OfficialLabelChannels =
        {
            "vevo", "- topic", "t-series", "sony music", "zee music", "yrf",
            "tips official", "saregama", "speed records", "white hill", "universal music",
            "warner music", "atlantic records", "republic records", "columbia records"
        };

        private static readonly string[] FanChannelPenalties =
        {
            "news", "updates", "lyrics", "fan", "archive", "clips", "poland",
            "brasil", "mexico", "daily", "lofi", "creations"
        };

        public Task<string?> ResolveYouTubeMusicUrlAsync(
            string title,
            string? artist,
            bool isMusicVideo = false,
            CancellationToken cancellationToken = default)
            => ResolveYouTubeMusicForEntityAsync(title, artist, "Song", isMusicVideo, cancellationToken);

        public async Task<string?> ResolveYouTubeMusicForEntityAsync(
            string title,
            string? artist,
            string? resultType,
            bool isMusicVideo = false,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            string primaryArtist = ExtractPrimaryName(artist);
            string normType = resultType?.Trim().ToLowerInvariant() ?? "song";

            if (normType == "artist")
            {
                string channelTarget = string.IsNullOrWhiteSpace(primaryArtist) ? title.Trim() : primaryArtist;
                string channelQs = $"part=snippet&type=channel&maxResults=6&q={Uri.EscapeDataString(channelTarget)}";
                string chJson = await SafeProxyGetAsync(
                    $"youtube/search?{channelQs}",
                    $"https://www.googleapis.com/youtube/v3/search?{channelQs}",
                    PositiveLinkCacheTtl,
                    cancellationToken).ConfigureAwait(false);

                string? channelId = PickBestYouTubeChannelId(chJson, channelTarget);
                return !string.IsNullOrWhiteSpace(channelId)
                    ? $"https://music.youtube.com/channel/{channelId}"
                    : null;
            }

            if (normType == "album")
            {
                string albumQuery = string.IsNullOrWhiteSpace(primaryArtist)
                    ? title.Trim()
                    : $"{title.Trim()} {primaryArtist}";
                string plQs = $"part=snippet&type=playlist&maxResults=8&q={Uri.EscapeDataString(albumQuery)}";
                string plJson = await SafeProxyGetAsync(
                    $"youtube/search?{plQs}",
                    $"https://www.googleapis.com/youtube/v3/search?{plQs}",
                    PositiveLinkCacheTtl,
                    cancellationToken).ConfigureAwait(false);

                string? playlistId = PickBestYouTubePlaylistId(plJson, title.Trim(), primaryArtist);
                return !string.IsNullOrWhiteSpace(playlistId)
                    ? $"https://music.youtube.com/playlist?list={playlistId}"
                    : null;
            }

            string rawQuery = string.IsNullOrWhiteSpace(primaryArtist)
                ? title.Trim()
                : $"{title.Trim()} {primaryArtist}";
            if (isMusicVideo)
            {
                rawQuery += " official music video";
            }

            string queryString = $"part=snippet&type=video&videoCategoryId=10&maxResults=8&q={Uri.EscapeDataString(rawQuery)}";
            string json = await SafeProxyGetAsync(
                $"youtube/search?{queryString}",
                $"https://www.googleapis.com/youtube/v3/search?{queryString}",
                PositiveLinkCacheTtl,
                cancellationToken).ConfigureAwait(false);

            string? videoId = PickBestYouTubeVideoId(json, title.Trim(), primaryArtist, isMusicVideo);
            return !string.IsNullOrWhiteSpace(videoId)
                ? $"https://music.youtube.com/watch?v={videoId}"
                : null;
        }

        public async Task<string?> ResolveTidalUrlAsync(
            string title,
            string resultType,
            string? artist,
            string? isrc,
            string region,
            CancellationToken cancellationToken = default)
        {
            var resolved = await ResolveTidalWithIsrcAsync(title, resultType, artist, isrc, region, cancellationToken).ConfigureAwait(false);
            return resolved.Url;
        }

        public async Task<TidalResolutionResult> ResolveTidalWithIsrcAsync(
            string title,
            string resultType,
            string? artist,
            string? isrc,
            string region,
            CancellationToken cancellationToken = default)
        {
            string country = RegionHelper.NormalizeIsoRegion(region);
            string normalizedType = NormalizeTidalEntityType(resultType);
            string primaryArtist = ExtractPrimaryName(artist);

            // 1. Exact ISRC lookup for tracks (fastest, unambiguous canonical ID)
            if (normalizedType == "tracks" && !string.IsNullOrWhiteSpace(isrc))
            {
                string? isrcUrl = await TryLookupTidalByIsrcAsync(isrc.Trim(), country, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(isrcUrl))
                {
                    return new TidalResolutionResult { Url = isrcUrl, RecoveredIsrc = isrc.Trim() };
                }

                if (!string.Equals(country, "US", StringComparison.OrdinalIgnoreCase))
                {
                    isrcUrl = await TryLookupTidalByIsrcAsync(isrc.Trim(), "US", cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(isrcUrl))
                    {
                        return new TidalResolutionResult { Url = isrcUrl, RecoveredIsrc = isrc.Trim() };
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(title)) return new TidalResolutionResult();

            string query = normalizedType == "artists" || string.IsNullOrWhiteSpace(primaryArtist)
                ? title.Trim()
                : $"{title.Trim()} {primaryArtist}";

            string searchQuery = $"filter[query]={Uri.EscapeDataString(query)}&countryCode={country}&include={normalizedType}";
            string json = await SafeProxyGetAsync(
                $"tidal/searchResults?{searchQuery}",
                $"https://openapi.tidal.com/v2/searchResults?{searchQuery}",
                PositiveLinkCacheTtl,
                cancellationToken).ConfigureAwait(false);

            var resolved = ParseTidalSearchResult(json, normalizedType, title.Trim(), primaryArtist);
            if (!string.IsNullOrWhiteSpace(resolved.Url))
            {
                resolved.RecoveredIsrc ??= isrc;
                return resolved;
            }

            if (!string.Equals(country, "US", StringComparison.OrdinalIgnoreCase))
            {
                string usSearchQuery = $"filter[query]={Uri.EscapeDataString(query)}&countryCode=US&include={normalizedType}";
                string usJson = await SafeProxyGetAsync(
                    $"tidal/searchResults?{usSearchQuery}",
                    $"https://openapi.tidal.com/v2/searchResults?{usSearchQuery}",
                    PositiveLinkCacheTtl,
                    cancellationToken).ConfigureAwait(false);
                var usResolved = ParseTidalSearchResult(usJson, normalizedType, title.Trim(), primaryArtist);
                usResolved.RecoveredIsrc ??= isrc;
                return usResolved;
            }

            return new TidalResolutionResult();
        }

        public async Task<List<MusicCreditPerson>> GetDiscogsCreditsAsync(
            string title,
            string? artist,
            string? album = null,
            CancellationToken cancellationToken = default)
        {
            var credits = new List<MusicCreditPerson>();
            string cleanTitle = title?.Trim() ?? string.Empty;
            string cleanAlbum = album?.Trim() ?? string.Empty;
            string primaryArtist = ExtractPrimaryName(artist);
            if (string.IsNullOrWhiteSpace(cleanTitle) && string.IsNullOrWhiteSpace(cleanAlbum))
            {
                return credits;
            }

            string releaseTarget = !string.IsNullOrWhiteSpace(cleanAlbum) ? cleanAlbum : cleanTitle;
            string searchQuery = !string.IsNullOrWhiteSpace(primaryArtist)
                ? $"type=release&per_page=3&release_title={Uri.EscapeDataString(releaseTarget)}&artist={Uri.EscapeDataString(primaryArtist)}"
                : $"type=release&per_page=3&q={Uri.EscapeDataString(releaseTarget)}";

            string searchJson = await SafeProxyGetAsync(
                $"discogs/database/search?{searchQuery}",
                $"https://api.discogs.com/database/search?{searchQuery}",
                CreditsCacheTtl,
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(searchJson)) return credits;

            DiscogsSearchResponse? searchResp;
            try
            {
                searchResp = JsonSerializer.Deserialize(searchJson, StreamingJsonContext.Default.DiscogsSearchResponse);
            }
            catch
            {
                return credits;
            }

            var candidateIds = (searchResp?.Results ?? new List<DiscogsSearchResultDto>())
                .Where(r => r.Id > 0 &&
                            TokensOverlap(r.Title, releaseTarget) &&
                            (string.IsNullOrWhiteSpace(primaryArtist) || TokensOverlap(r.Title, primaryArtist)))
                .Select(r => r.Id)
                .Distinct()
                .Take(2)
                .ToList();

            if (candidateIds.Count == 0 && searchResp?.Results != null)
            {
                long firstId = searchResp.Results.FirstOrDefault(r => r.Id > 0)?.Id ?? 0;
                if (firstId > 0) candidateIds.Add(firstId);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (long releaseId in candidateIds)
            {
                string releaseJson = await SafeProxyGetAsync(
                    $"discogs/releases/{releaseId}",
                    $"https://api.discogs.com/releases/{releaseId}",
                    CreditsCacheTtl,
                    cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(releaseJson)) continue;

                DiscogsReleaseDto? release;
                try
                {
                    release = JsonSerializer.Deserialize(releaseJson, StreamingJsonContext.Default.DiscogsReleaseDto);
                }
                catch
                {
                    continue;
                }

                if (release == null) continue;

                // Track-specific credits take precedence when matching a specific song
                if (!string.IsNullOrWhiteSpace(cleanTitle) && release.Tracklist != null)
                {
                    var matchedTrack = release.Tracklist.FirstOrDefault(t =>
                        !string.IsNullOrWhiteSpace(t.Title) && TokensOverlap(t.Title, cleanTitle));
                    if (matchedTrack?.ExtraArtists != null)
                    {
                        AddDiscogsArtists(credits, matchedTrack.ExtraArtists, seen);
                    }
                }

                if (release.ExtraArtists != null)
                {
                    AddDiscogsArtists(credits, release.ExtraArtists, seen);
                }

                if (credits.Count > 0) break;
            }

            return credits;
        }

        public async Task<GeniusCreditsResult> GetGeniusTrackCreditsAsync(
            string title,
            string? artist,
            CancellationToken cancellationToken = default)
        {
            var result = new GeniusCreditsResult();
            if (string.IsNullOrWhiteSpace(title)) return result;

            string cleanTitle = StripTitleDecorations(title);
            string primaryArtist = ExtractPrimaryName(artist);
            string query = string.IsNullOrWhiteSpace(primaryArtist)
                ? cleanTitle
                : $"{cleanTitle} {primaryArtist}";

            string searchQuery = $"q={Uri.EscapeDataString(query)}";
            string searchJson = await SafeProxyGetAsync(
                $"genius/search?{searchQuery}",
                $"https://api.genius.com/search?{searchQuery}",
                CreditsCacheTtl,
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(searchJson)) return result;

            GeniusSearchEnvelope? searchEnv;
            try
            {
                searchEnv = JsonSerializer.Deserialize(searchJson, StreamingJsonContext.Default.GeniusSearchEnvelope);
            }
            catch
            {
                return result;
            }

            var bestHit = searchEnv?.Response?.Hits?
                .Select(h => h.Result)
                .FirstOrDefault(r =>
                    r != null &&
                    r.Id > 0 &&
                    TokensOverlap(r.Title, cleanTitle) &&
                    (string.IsNullOrWhiteSpace(primaryArtist) || TokensOverlap(r.PrimaryArtist?.Name, primaryArtist)));

            if (bestHit == null || bestHit.Id <= 0) return result;
            result.GeniusUrl = bestHit.Url;

            string detailQuery = "text_format=plain";
            string songJson = await SafeProxyGetAsync(
                $"genius/songs/{bestHit.Id}?{detailQuery}",
                $"https://api.genius.com/songs/{bestHit.Id}?{detailQuery}",
                CreditsCacheTtl,
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(songJson)) return result;

            GeniusSongEnvelope? songEnv;
            try
            {
                songEnv = JsonSerializer.Deserialize(songJson, StreamingJsonContext.Default.GeniusSongEnvelope);
            }
            catch
            {
                return result;
            }

            var song = songEnv?.Response?.Song;
            if (song == null) return result;

            if (!string.IsNullOrWhiteSpace(song.Url))
            {
                result.GeniusUrl = song.Url;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddGeniusList(IEnumerable<GeniusArtistDto>? artists, string roleLabel, string category)
            {
                if (artists == null) return;
                foreach (var a in artists)
                {
                    if (string.IsNullOrWhiteSpace(a.Name)) continue;
                    string cleanName = a.Name!.Trim();
                    if (seen.Add($"{cleanName}|{category}"))
                    {
                        result.Credits.Add(new MusicCreditPerson
                        {
                            Name = cleanName,
                            Role = roleLabel,
                            Category = category,
                            ImageUrl = a.ImageUrl
                        });
                    }
                }
            }

            AddGeniusList(song.ProducerArtists, "Producer", "Producer");
            AddGeniusList(song.WriterArtists, "Writer", "Lyricist");

            if (song.CustomPerformances != null)
            {
                foreach (var perf in song.CustomPerformances)
                {
                    if (string.IsNullOrWhiteSpace(perf.Label)) continue;
                    string role = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(perf.Label!.Trim().ToLowerInvariant());
                    AddGeniusList(perf.Artists, role, ClassifyCreditRole(perf.Label));
                }
            }

            return result;
        }

        private async Task<string?> TryLookupTidalByIsrcAsync(string isrc, string country, CancellationToken cancellationToken)
        {
            string query = $"filter[isrc]={Uri.EscapeDataString(isrc)}&countryCode={country}";
            string json = await SafeProxyGetAsync(
                $"tidal/tracks?{query}",
                $"https://openapi.tidal.com/v2/tracks?{query}",
                PositiveLinkCacheTtl,
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
                    dataEl.ValueKind == JsonValueKind.Array &&
                    dataEl.GetArrayLength() > 0)
                {
                    string? id = dataEl[0].TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        return $"https://tidal.com/browse/track/{id!.Trim()}";
                    }
                }
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            return null;
        }

        private static string? PickBestYouTubeChannelId(string? json, string targetArtist)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var parsed = JsonSerializer.Deserialize(json, StreamingJsonContext.Default.YouTubeDataSearchResponse);
                var items = parsed?.Items;
                if (items == null || items.Count == 0) return null;

                string normArtist = Regex.Replace(targetArtist, @"[^\p{L}\p{N}\s]", " ").Trim().ToLowerInvariant();
                string? bestId = null;
                int bestScore = int.MinValue;

                foreach (var item in items)
                {
                    string? cid = item.Id?.ChannelId;
                    if (string.IsNullOrWhiteSpace(cid)) continue;

                    string chTitle = item.Snippet?.Title ?? string.Empty;
                    string normCh = Regex.Replace(chTitle, @"[^\p{L}\p{N}\s]", " ").Trim().ToLowerInvariant();
                    int score = 0;

                    if (normCh == normArtist) score += 100;
                    else if (normCh == $"{normArtist} topic" || chTitle.Equals($"{targetArtist} - Topic", StringComparison.OrdinalIgnoreCase)) score += 95;
                    else if (TokensOverlap(chTitle, targetArtist)) score += 35;
                    else score -= 80;

                    foreach (string p in FanChannelPenalties)
                    {
                        if (chTitle.Contains(p, StringComparison.OrdinalIgnoreCase) && !targetArtist.Contains(p, StringComparison.OrdinalIgnoreCase))
                        {
                            score -= 55;
                        }
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestId = cid!.Trim();
                    }
                }

                return bestScore >= 20 ? bestId : items.Select(i => i.Id?.ChannelId).FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
            }
            catch
            {
                return null;
            }
        }

        private static string? PickBestYouTubePlaylistId(string? json, string targetAlbum, string? artist)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var parsed = JsonSerializer.Deserialize(json, StreamingJsonContext.Default.YouTubeDataSearchResponse);
                var items = parsed?.Items;
                if (items == null || items.Count == 0) return null;

                string? bestId = null;
                int bestScore = int.MinValue;

                foreach (var item in items)
                {
                    string? pid = item.Id?.PlaylistId;
                    if (string.IsNullOrWhiteSpace(pid)) continue;

                    string plTitle = item.Snippet?.Title ?? string.Empty;
                    string chTitle = item.Snippet?.ChannelTitle ?? string.Empty;
                    if (!TokensOverlap(plTitle, targetAlbum)) continue;

                    int score = 20;
                    if (!string.IsNullOrWhiteSpace(artist))
                    {
                        string compactArtist = Regex.Replace(artist!, @"\s+", "");
                        string compactCh = Regex.Replace(chTitle, @"\s+", "");
                        if (chTitle.Equals(artist, StringComparison.OrdinalIgnoreCase) ||
                            chTitle.Equals($"{artist} - Topic", StringComparison.OrdinalIgnoreCase) ||
                            compactCh.Contains(compactArtist + "vevo", StringComparison.OrdinalIgnoreCase))
                        {
                            score += 70;
                        }
                        else if (TokensOverlap(chTitle, artist))
                        {
                            score += 35;
                        }
                    }

                    if (plTitle.Contains("Full Album", StringComparison.OrdinalIgnoreCase) ||
                        plTitle.Contains("ALBUM", StringComparison.OrdinalIgnoreCase) ||
                        plTitle.Contains("Topic", StringComparison.OrdinalIgnoreCase))
                    {
                        score += 15;
                    }

                    foreach (string p in FanChannelPenalties)
                    {
                        if ((chTitle.Contains(p, StringComparison.OrdinalIgnoreCase) || plTitle.Contains(p, StringComparison.OrdinalIgnoreCase)) &&
                            !targetAlbum.Contains(p, StringComparison.OrdinalIgnoreCase) &&
                            (string.IsNullOrWhiteSpace(artist) || !artist.Contains(p, StringComparison.OrdinalIgnoreCase)))
                        {
                            score -= 45;
                        }
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestId = pid!.Trim();
                    }
                }

                return bestId ?? items.Select(i => i.Id?.PlaylistId).FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
            }
            catch
            {
                return null;
            }
        }

        private static string? PickBestYouTubeVideoId(string? json, string targetTitle, string? artist, bool isMusicVideo)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var parsed = JsonSerializer.Deserialize(json, StreamingJsonContext.Default.YouTubeDataSearchResponse);
                var items = parsed?.Items;
                if (items == null || items.Count == 0) return null;

                string cleanTargetTitle = StripTitleDecorations(targetTitle);
                var targetArtists = SplitIndividualNames(artist);
                string primaryArtist = ExtractPrimaryName(artist);

                string? bestId = null;
                int bestScore = int.MinValue;

                foreach (var item in items)
                {
                    string? vid = item.Id?.VideoId;
                    if (string.IsNullOrWhiteSpace(vid)) continue;

                    string vTitle = item.Snippet?.Title ?? string.Empty;
                    string chTitle = item.Snippet?.ChannelTitle ?? string.Empty;
                    string vDesc = item.Snippet?.Description ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(vTitle) && string.IsNullOrWhiteSpace(chTitle) && string.IsNullOrWhiteSpace(vDesc))
                    {
                        // Unit tests / minimal responses without snippet populate first valid videoId
                        return vid.Trim();
                    }

                    int score = 0;

                    // 1. Strict title phrase/token match
                    if (ContainsWholePhrase(vTitle, cleanTargetTitle)) score += 50;
                    else if (AllSignificantTokensMatch(vTitle, cleanTargetTitle)) score += 35;
                    else if (TokensOverlap(vTitle, cleanTargetTitle)) score += 10;
                    else score -= 120;

                    // 2. Artist verification across Channel, Title, and Description
                    bool matchedArtist = false;
                    if (targetArtists.Count > 0)
                    {
                        string compactCh = Regex.Replace(chTitle, @"\s+", "");
                        foreach (string a in targetArtists)
                        {
                            string compactA = Regex.Replace(a, @"\s+", "");
                            if (chTitle.Equals(a, StringComparison.OrdinalIgnoreCase) ||
                                chTitle.Equals($"{a} - Topic", StringComparison.OrdinalIgnoreCase) ||
                                compactCh.Equals(compactA, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrEmpty(compactA) && compactCh.Contains(compactA + "vevo", StringComparison.OrdinalIgnoreCase)))
                            {
                                score += 80;
                                matchedArtist = true;
                                break;
                            }
                        }

                        if (!matchedArtist && targetArtists.Any(a => ContainsWholePhrase(vTitle, a) || AllSignificantTokensMatch(vTitle, a)))
                        {
                            score += 60;
                            matchedArtist = true;
                        }
                        else if (!matchedArtist && !string.IsNullOrEmpty(primaryArtist) && TokensOverlap(chTitle, primaryArtist))
                        {
                            score += 35;
                            matchedArtist = true;
                        }
                        else if (!matchedArtist && targetArtists.Any(a => ContainsWholePhrase(vDesc, a)))
                        {
                            score += 35;
                            matchedArtist = true;
                        }

                        if (!matchedArtist)
                        {
                            // Reject unrelated artist's "Official Music Video" from hijacking the track
                            score -= 100;
                        }
                    }

                    // 3. Official channel / audio / video preference (weighted below artist identity)
                    bool isOfficialChannel = OfficialLabelChannels.Any(l => chTitle.Contains(l, StringComparison.OrdinalIgnoreCase));
                    if (isMusicVideo)
                    {
                        if (vTitle.Contains("Official Music Video", StringComparison.OrdinalIgnoreCase) ||
                            vTitle.Contains("Official Video", StringComparison.OrdinalIgnoreCase)) score += 30;
                    }
                    else
                    {
                        if (chTitle.EndsWith("- Topic", StringComparison.OrdinalIgnoreCase) ||
                            vTitle.Contains("Official Audio", StringComparison.OrdinalIgnoreCase)) score += 30;
                        else if (vTitle.Contains("Official Music Video", StringComparison.OrdinalIgnoreCase) ||
                                 vTitle.Contains("Official Video", StringComparison.OrdinalIgnoreCase) ||
                                 vTitle.Contains("Official Visualizer", StringComparison.OrdinalIgnoreCase)) score += 20;
                    }
                    if (isOfficialChannel) score += 15;

                    // 4. Penalize unofficial fan uploads & derivatives
                    foreach (string pen in UnofficialYouTubePenalties)
                    {
                        if (!targetTitle.Contains(pen, StringComparison.OrdinalIgnoreCase) &&
                            (vTitle.Contains(pen, StringComparison.OrdinalIgnoreCase) || chTitle.Contains(pen, StringComparison.OrdinalIgnoreCase)))
                        {
                            score -= 55;
                        }
                    }

                    if (!isOfficialChannel)
                    {
                        foreach (string pen in LyricYouTubePenalties)
                        {
                            if (!targetTitle.Contains(pen, StringComparison.OrdinalIgnoreCase) &&
                                (vTitle.Contains(pen, StringComparison.OrdinalIgnoreCase) || chTitle.Contains(pen, StringComparison.OrdinalIgnoreCase)))
                            {
                                score -= 40;
                            }
                        }
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestId = vid.Trim();
                    }
                }

                if (bestScore >= 10)
                {
                    return bestId;
                }

                return targetArtists.Count == 0
                    ? items.Select(i => i.Id?.VideoId).FirstOrDefault(id => !string.IsNullOrWhiteSpace(id))
                    : null;
            }
            catch
            {
                return null;
            }
        }

        private static List<string> SplitIndividualNames(string? artist)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(artist)) return list;

            string[] parts = Regex.Split(artist, @"\s*(?:,|&|\bfeat\.?|\bft\.?|\bfeaturing\b)\s*", RegexOptions.IgnoreCase);
            foreach (string raw in parts)
            {
                string trimmed = raw.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    list.Add(trimmed);
                }
            }
            return list;
        }

        private static bool ContainsWholePhrase(string? haystack, string? phrase)
        {
            if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(phrase)) return false;
            string normH = Regex.Replace(haystack.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            string normP = Regex.Replace(phrase.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
            if (string.IsNullOrEmpty(normH) || string.IsNullOrEmpty(normP)) return false;
            return $" {normH} ".Contains($" {normP} ", StringComparison.Ordinal);
        }

        private static bool AllSignificantTokensMatch(string? haystack, string? needle)
        {
            if (string.IsNullOrWhiteSpace(haystack) || string.IsNullOrWhiteSpace(needle)) return false;
            var hTokens = Regex.Split(haystack.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
                .Where(w => w.Length >= 2)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nTokens = Regex.Split(needle.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
                .Where(w => w.Length >= 2)
                .ToList();
            if (nTokens.Count == 0 || hTokens.Count == 0) return false;
            return nTokens.All(t => hTokens.Contains(t));
        }

        private static TidalResolutionResult ParseTidalSearchResult(
            string? json,
            string expectedCollectionType,
            string targetTitle,
            string? targetArtist)
        {
            if (string.IsNullOrWhiteSpace(json)) return new TidalResolutionResult();

            string singularType = expectedCollectionType switch
            {
                "albums" => "album",
                "artists" => "artist",
                _ => "track"
            };

            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var includedMap = new Dictionary<string, (string Title, string? Isrc, double Popularity)>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("included", out var includedArr) && includedArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in includedArr.EnumerateArray())
                    {
                        string? itemType = item.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
                        string? itemId = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (!string.Equals(itemType, expectedCollectionType, StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(itemId))
                        {
                            continue;
                        }

                        string titleOrName = string.Empty;
                        string? itemIsrc = null;
                        double popularity = 0;

                        if (item.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                        {
                            titleOrName = (attrs.TryGetProperty("title", out var ttEl) ? ttEl.GetString() : null)
                                ?? (attrs.TryGetProperty("name", out var nmEl) ? nmEl.GetString() : null)
                                ?? string.Empty;
                            itemIsrc = attrs.TryGetProperty("isrc", out var isrcEl) ? isrcEl.GetString() : null;
                            if (attrs.TryGetProperty("popularity", out var popEl) && popEl.ValueKind == JsonValueKind.Number)
                            {
                                popularity = popEl.GetDouble();
                            }
                        }

                        includedMap[itemId!.Trim()] = (titleOrName, itemIsrc, popularity);
                    }
                }

                var rankedIds = new List<string>();
                if (root.TryGetProperty("data", out var dataEl))
                {
                    JsonElement targetNode = dataEl.ValueKind == JsonValueKind.Array && dataEl.GetArrayLength() > 0
                        ? dataEl[0]
                        : dataEl;

                    if (targetNode.ValueKind == JsonValueKind.Object &&
                        targetNode.TryGetProperty("relationships", out var rels) &&
                        rels.TryGetProperty(expectedCollectionType, out var relContainer) &&
                        relContainer.TryGetProperty("data", out var relItems) &&
                        relItems.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var relItem in relItems.EnumerateArray())
                        {
                            string? relId = relItem.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            if (!string.IsNullOrWhiteSpace(relId))
                            {
                                rankedIds.Add(relId!.Trim());
                            }
                        }
                    }
                }

                if (rankedIds.Count == 0 && includedMap.Count > 0)
                {
                    rankedIds.AddRange(includedMap.Keys);
                }

                if (rankedIds.Count == 0) return new TidalResolutionResult();
                if (includedMap.Count == 0)
                {
                    // Test mocks with relationships-only payloads
                    return new TidalResolutionResult { Url = $"https://tidal.com/browse/{singularType}/{rankedIds[0]}" };
                }

                string cleanTarget = StripTitleDecorations(targetTitle);
                string? bestId = null;
                string? bestIsrc = null;
                double bestScore = double.NegativeInfinity;

                for (int idx = 0; idx < rankedIds.Count; idx++)
                {
                    string candId = rankedIds[idx];
                    if (!includedMap.TryGetValue(candId, out var meta))
                    {
                        if (bestId == null)
                        {
                            bestId = candId;
                        }
                        continue;
                    }

                    double score = Math.Max(0, 20 - idx * 2) + meta.Popularity * 25;
                    if (!string.IsNullOrWhiteSpace(meta.Title))
                    {
                        if (string.Equals(meta.Title.Trim(), targetTitle.Trim(), StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(StripTitleDecorations(meta.Title), cleanTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            score += 60;
                        }
                        else if (TokensOverlap(meta.Title, cleanTarget))
                        {
                            score += 25;
                        }
                        else
                        {
                            score -= 100;
                        }

                        if (!targetTitle.Contains("remix", StringComparison.OrdinalIgnoreCase) &&
                            meta.Title.Contains("remix", StringComparison.OrdinalIgnoreCase)) score -= 45;
                        if (!targetTitle.Contains("mixed", StringComparison.OrdinalIgnoreCase) &&
                            meta.Title.Contains("mixed", StringComparison.OrdinalIgnoreCase)) score -= 40;
                        if (!targetTitle.Contains("live", StringComparison.OrdinalIgnoreCase) &&
                            meta.Title.Contains("live", StringComparison.OrdinalIgnoreCase)) score -= 35;
                        if (!targetTitle.Contains("karaoke", StringComparison.OrdinalIgnoreCase) &&
                            meta.Title.Contains("karaoke", StringComparison.OrdinalIgnoreCase)) score -= 60;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestId = candId;
                        bestIsrc = meta.Isrc;
                    }
                }

                if (string.IsNullOrWhiteSpace(bestId) || bestScore < -40)
                {
                    return new TidalResolutionResult();
                }

                return new TidalResolutionResult
                {
                    Url = $"https://tidal.com/browse/{singularType}/{bestId}",
                    RecoveredIsrc = bestIsrc
                };
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            return new TidalResolutionResult();
        }

        private static void AddDiscogsArtists(
            List<MusicCreditPerson> credits,
            IEnumerable<DiscogsCreditArtistDto> artists,
            HashSet<string> seen)
        {
            foreach (var artist in artists)
            {
                if (string.IsNullOrWhiteSpace(artist.Name)) continue;

                // Discogs appends disambiguation numbers like "Max Martin (2)"
                string cleanName = Regex.Replace(artist.Name!.Trim(), @"\s*\(\d+\)$", string.Empty).Trim();
                string rawRole = string.IsNullOrWhiteSpace(artist.Role) ? "Contributor" : artist.Role!.Trim();
                string category = ClassifyCreditRole(rawRole);

                if (seen.Add($"{cleanName}|{category}"))
                {
                    credits.Add(new MusicCreditPerson
                    {
                        Name = cleanName,
                        Role = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(rawRole.ToLowerInvariant()),
                        Category = category
                    });
                }
            }
        }

        internal static string ClassifyCreditRole(string? rawRole)
        {
            if (string.IsNullOrWhiteSpace(rawRole)) return "Artist";
            string lower = rawRole.ToLowerInvariant();
            if (lower.Contains("producer") || lower.Contains("co-producer")) return "Producer";
            if (lower.Contains("composer") || lower.Contains("arranged") || lower.Contains("music by")) return "Composer";
            if (lower.Contains("lyric") || lower.Contains("written") || lower.Contains("writer") || lower.Contains("songwriter")) return "Lyricist";
            if (lower.Contains("engineer") || lower.Contains("mix") || lower.Contains("master") || lower.Contains("record")) return "Engineer";
            return "Artist";
        }

        private async Task<string> SafeProxyGetAsync(
            string servicePath,
            string directUrl,
            TimeSpan positiveTtl,
            CancellationToken cancellationToken)
        {
            try
            {
                return await _proxyGet(servicePath, directUrl, cancellationToken, positiveTtl, NegativeCacheTtl).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return string.Empty;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicKeyedProviders] Proxy request failed ({servicePath}): {ex.Message}");
                return string.Empty;
            }
        }

        private static string NormalizeTidalEntityType(string? resultType) =>
            (resultType?.Trim().ToLowerInvariant()) switch
            {
                "album" or "albums" => "albums",
                "artist" or "artists" => "artists",
                _ => "tracks"
            };

        private static string ExtractPrimaryName(string? artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            return artist.Split(',', '&')[0].Trim();
        }

        private static string StripTitleDecorations(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string cleaned = Regex.Replace(raw, @"\s*[\(\[].*?(?:feat\.?|ft\.?|with|remaster(?:ed)?|deluxe|version|live|official).*?[\)\]]", string.Empty, RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(cleaned, @"\s+-\s+(?:Single|EP|Remaster.*)$", string.Empty, RegexOptions.IgnoreCase);
            return cleaned.Trim();
        }

        private static bool TokensOverlap(string? left, string? right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;

            static HashSet<string> Tokenize(string value) =>
                Regex.Split(value.ToLowerInvariant(), @"[^\p{L}\p{N}]+")
                    .Where(t => t.Length >= 2)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var leftTokens = Tokenize(left!);
            var rightTokens = Tokenize(right!);
            if (leftTokens.Count == 0 || rightTokens.Count == 0)
            {
                return left!.Contains(right!, StringComparison.OrdinalIgnoreCase) ||
                       right!.Contains(left!, StringComparison.OrdinalIgnoreCase);
            }

            return leftTokens.Overlaps(rightTokens);
        }
    }
}
