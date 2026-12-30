using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LumiereMediaPlayer.Helpers;
using LumiereMediaPlayer.Models.Streaming;
using LumiereMediaPlayer.Services.Networking;

namespace LumiereMediaPlayer.Services.Streaming
{
    public sealed class MusicEnrichmentService : IMusicEnrichmentService
    {
        private const string AppUserAgent = "LumiereMediaPlayer/1.0 (+https://github.com/trailblazer-99/Lumiere)";
        private const int MaxCacheEntries = 320;
        private static readonly TimeSpan ShortCacheTtl = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan LongCacheTtl = TimeSpan.FromHours(6);
        private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(5);
        private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

        private static HttpClient ResolveDefaultClient() =>
            SharedHttpClients.Resolve("LumiereMusicEnrichment", TimeSpan.FromSeconds(14));

        private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, string Payload, bool IsEmpty)> _cache =
            new(StringComparer.Ordinal);

        private readonly HttpClient _httpClient;
        private readonly Func<string, CancellationToken, Task<string>> _musicBrainzGet;

        public MusicEnrichmentService()
            : this(ResolveDefaultClient(), null)
        {
        }

        internal MusicEnrichmentService(
            HttpClient httpClient,
            Func<string, CancellationToken, Task<string>>? musicBrainzGet = null)
        {
            _httpClient = httpClient ?? ResolveDefaultClient();
            _musicBrainzGet = musicBrainzGet ?? ((url, ct) => SpotifyDeepLinkHelper.FetchMusicBrainzJsonAsync(url, ct));
        }

        private static readonly IDisposable _trimToken = Helpers.MemoryTrimHelper.RegisterTrimAction(
            "MusicEnrichmentService.Cache",
            tier =>
            {
                if (tier >= Helpers.MemoryTrimTier.Deep) ClearCache();
            });

        internal static void ClearCache() => _cache.Clear();

        private async Task<string?> GetCachedStringAsync(string url, TimeSpan ttl, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (_cache.TryGetValue(url, out var cached) && DateTime.UtcNow < cached.ExpiresUtc)
            {
                return cached.IsEmpty ? null : cached.Payload;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", AppUserAgent);
                using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    CacheEntry(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                    return null;
                }

                string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body))
                {
                    CacheEntry(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                    return null;
                }

                CacheEntry(url, body, ttl, isEmpty: false);
                return body;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEnrichment] HTTP GET failed ({url}): {ex.Message}");
                return null;
            }
        }

        private async Task<string?> GetMusicBrainzCachedAsync(string url, CancellationToken cancellationToken)
        {
            if (_cache.TryGetValue(url, out var cached) && DateTime.UtcNow < cached.ExpiresUtc)
            {
                return cached.IsEmpty ? null : cached.Payload;
            }

            try
            {
                string json = await _musicBrainzGet(url, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json))
                {
                    CacheEntry(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                    return null;
                }

                CacheEntry(url, json, LongCacheTtl, isEmpty: false);
                return json;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEnrichment] MusicBrainz failed ({url}): {ex.Message}");
                CacheEntry(url, string.Empty, NegativeCacheTtl, isEmpty: true);
                return null;
            }
        }

        private static void CacheEntry(string key, string value, TimeSpan ttl, bool isEmpty)
        {
            _ = _trimToken;
            if (_cache.Count >= MaxCacheEntries)
            {
                foreach (var oldKey in _cache.Keys.Take(64).ToList())
                {
                    _cache.TryRemove(oldKey, out _);
                }
            }
            _cache[key] = (DateTime.UtcNow.Add(ttl), value, isEmpty);
        }

        // ── DEEZER PUBLIC API ──────────────────────────────────────────────────────────────────

        public async Task<List<MusicApiTrack>> SearchDeezerTracksAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new();
            string url = $"https://api.deezer.com/search/track?q={Uri.EscapeDataString(query.Trim())}&limit={Math.Clamp(limit, 1, 50)}&index={Math.Max(0, offset)}";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerTrackDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerTrack).Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> SearchDeezerAlbumsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new();
            string url = $"https://api.deezer.com/search/album?q={Uri.EscapeDataString(query.Trim())}&limit={Math.Clamp(limit, 1, 50)}&index={Math.Max(0, offset)}";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerAlbumDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerAlbum).Where(a => !string.IsNullOrWhiteSpace(a.Name)).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> SearchDeezerArtistsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new();
            string url = $"https://api.deezer.com/search/artist?q={Uri.EscapeDataString(query.Trim())}&limit={Math.Clamp(limit, 1, 50)}&index={Math.Max(0, offset)}";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerArtistDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerArtist).Where(a => !string.IsNullOrWhiteSpace(a.Name)).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> SearchDeezerPlaylistsAsync(string query, int limit = 25, int offset = 0, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query)) return new();
            string url = $"https://api.deezer.com/search/playlist?q={Uri.EscapeDataString(query.Trim())}&limit={Math.Clamp(limit, 1, 50)}&index={Math.Max(0, offset)}";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerPlaylistDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerPlaylist).Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> GetDeezerChartTracksAsync(int limit = 25, CancellationToken cancellationToken = default)
        {
            string url = $"https://api.deezer.com/chart/0/tracks?limit={Math.Clamp(limit, 1, 50)}";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerTrackDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerTrack).Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> GetDeezerGenreArtistsAsync(int deezerGenreId, int limit = 20, CancellationToken cancellationToken = default)
        {
            if (deezerGenreId <= 0) return new();
            string url = $"https://api.deezer.com/genre/{deezerGenreId}/artists?limit={Math.Clamp(limit, 1, 40)}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerArtistDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerArtist).Where(a => !string.IsNullOrWhiteSpace(a.Name)).Take(limit).ToList() ?? new();
        }

        public async Task<List<MusicApiTrack>> GetDeezerPlaylistTracksAsync(string playlistId, int limit = 50, CancellationToken cancellationToken = default)
        {
            string cleanId = CleanPrefixedId(playlistId, "dz_playlist_");
            if (string.IsNullOrWhiteSpace(cleanId)) return new();

            string url = $"https://api.deezer.com/playlist/{Uri.EscapeDataString(cleanId)}/tracks?limit={Math.Clamp(limit, 1, 50)}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<DeezerListResponse<DeezerTrackDto>>(json, _jsonOptions);
            return resp?.Data?.Select(MusicApiTrack.FromDeezerTrack).Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToList() ?? new();
        }

        public async Task<MusicDeezerAlbumResult> GetDeezerAlbumDetailsAsync(string albumId, CancellationToken cancellationToken = default)
        {
            var result = new MusicDeezerAlbumResult();
            string cleanId = CleanPrefixedId(albumId, "dz_album_");
            if (string.IsNullOrWhiteSpace(cleanId)) return result;

            string url = $"https://api.deezer.com/album/{Uri.EscapeDataString(cleanId)}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return result;

            var dto = JsonSerializer.Deserialize<DeezerAlbumDto>(json, _jsonOptions);
            if (dto == null || dto.Id <= 0) return result;

            result.Album = MusicApiTrack.FromDeezerAlbum(dto);
            if (dto.Tracks?.Data != null)
            {
                result.Tracks = dto.Tracks.Data.Select(t =>
                {
                    var mapped = MusicApiTrack.FromDeezerTrack(t);
                    if (string.IsNullOrWhiteSpace(mapped.Album)) mapped.Album = dto.Title ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(mapped.ArtworkUrl)) mapped.ArtworkUrl = dto.BestCover;
                    if (string.IsNullOrWhiteSpace(mapped.ReleaseDate)) mapped.ReleaseDate = dto.ReleaseDate;
                    if (string.IsNullOrWhiteSpace(mapped.RecordLabel)) mapped.RecordLabel = dto.Label;
                    return mapped;
                }).ToList();
            }
            return result;
        }

        public async Task<(MusicApiTrack? Track, List<MusicCreditPerson> Credits)> LookupDeezerTrackByIsrcAsync(string isrc, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(isrc)) return (null, new List<MusicCreditPerson>());

            string url = $"https://api.deezer.com/track/isrc:{Uri.EscapeDataString(isrc.Trim())}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            return ParseDeezerTrackWithContributors(json);
        }

        public async Task<(MusicApiTrack? Track, List<MusicCreditPerson> Credits)> GetDeezerTrackByIdAsync(string trackId, CancellationToken cancellationToken = default)
        {
            string cleanId = CleanPrefixedId(trackId, "dz_track_");
            cleanId = CleanPrefixedId(cleanId, "dz_");
            if (string.IsNullOrWhiteSpace(cleanId)) return (null, new List<MusicCreditPerson>());

            string url = $"https://api.deezer.com/track/{Uri.EscapeDataString(cleanId)}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            return ParseDeezerTrackWithContributors(json);
        }

        private (MusicApiTrack? Track, List<MusicCreditPerson> Credits) ParseDeezerTrackWithContributors(string? json)
        {
            var credits = new List<MusicCreditPerson>();
            if (string.IsNullOrWhiteSpace(json)) return (null, credits);

            var dto = JsonSerializer.Deserialize<DeezerTrackDto>(json, _jsonOptions);
            if (dto == null || dto.Id <= 0) return (null, credits);

            if (dto.Contributors != null)
            {
                foreach (var c in dto.Contributors)
                {
                    if (string.IsNullOrWhiteSpace(c.Name)) continue;
                    credits.Add(new MusicCreditPerson
                    {
                        Name = c.Name!.Trim(),
                        Role = !string.IsNullOrWhiteSpace(c.Role) ? c.Role!.Trim() : "Featured / Contributor",
                        Category = "Artist",
                        ImageUrl = c.PictureMedium
                    });
                }
            }

            return (MusicApiTrack.FromDeezerTrack(dto), credits);
        }

        public async Task<(MusicApiTrack? Artist, List<MusicApiTrack> RelatedArtists)> GetDeezerArtistAndRelatedAsync(string artistId, int limit = 15, CancellationToken cancellationToken = default)
        {
            string cleanId = CleanPrefixedId(artistId, "dz_artist_");
            if (string.IsNullOrWhiteSpace(cleanId)) return (null, new());

            var artistTask = GetCachedStringAsync($"https://api.deezer.com/artist/{Uri.EscapeDataString(cleanId)}", LongCacheTtl, cancellationToken);
            var relatedTask = GetCachedStringAsync($"https://api.deezer.com/artist/{Uri.EscapeDataString(cleanId)}/related?limit={Math.Clamp(limit, 1, 30)}", LongCacheTtl, cancellationToken);
            await Task.WhenAll(artistTask, relatedTask).ConfigureAwait(false);

            MusicApiTrack? artistTrack = null;
            if (!string.IsNullOrWhiteSpace(artistTask.Result))
            {
                var dto = JsonSerializer.Deserialize<DeezerArtistDto>(artistTask.Result, _jsonOptions);
                if (dto != null && dto.Id > 0) artistTrack = MusicApiTrack.FromDeezerArtist(dto);
            }

            var relatedList = new List<MusicApiTrack>();
            if (!string.IsNullOrWhiteSpace(relatedTask.Result))
            {
                var relResp = JsonSerializer.Deserialize<DeezerListResponse<DeezerArtistDto>>(relatedTask.Result, _jsonOptions);
                if (relResp?.Data != null)
                {
                    relatedList = relResp.Data.Select(MusicApiTrack.FromDeezerArtist).Take(limit).ToList();
                }
            }

            return (artistTrack, relatedList);
        }

        // ── MUSICBRAINZ CREDITS, ISRCS & METADATA ──────────────────────────────────────────────

        public async Task<List<MusicApiTrack>> SearchMusicBrainzCreditsAsync(string query, string roleFilter, int limit = 15, CancellationToken cancellationToken = default)
        {
            var results = new List<MusicApiTrack>();
            if (string.IsNullOrWhiteSpace(query)) return results;

            string trimmed = query.Trim();
            string roleCategory = roleFilter?.Trim().ToLowerInvariant() switch
            {
                "lyricists" or "lyricist" => "Lyricist",
                "composers" or "composer" => "Composer",
                _ => "Producer"
            };

            // Search artist first so MusicBrainz returns accurate works/recordings credited to them
            string mbArtistJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/artist?query=artist:%22{Uri.EscapeDataString(trimmed)}%22&limit=1&fmt=json",
                cancellationToken).ConfigureAwait(false);

            string? creatorMbid = null;
            string creatorName = trimmed;
            if (!string.IsNullOrWhiteSpace(mbArtistJson))
            {
                using var artistDoc = JsonDocument.Parse(mbArtistJson);
                if (artistDoc.RootElement.TryGetProperty("artists", out var artists) && artists.GetArrayLength() > 0)
                {
                    var first = artists[0];
                    creatorMbid = first.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (first.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                        creatorName = nameEl.GetString()!;
                }
            }

            string recQuery = !string.IsNullOrWhiteSpace(creatorMbid)
                ? $"arid:{Uri.EscapeDataString(creatorMbid!)}"
                : $"%22{Uri.EscapeDataString(trimmed)}%22";

            string mbRecUrl = $"https://musicbrainz.org/ws/2/recording?query={recQuery}&limit={Math.Clamp(limit, 1, 25)}&fmt=json";
            string? recJson = await GetMusicBrainzCachedAsync(mbRecUrl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(recJson)) return results;

            using var recDoc = JsonDocument.Parse(recJson);
            if (!recDoc.RootElement.TryGetProperty("recordings", out var recordings)) return results;

            foreach (var rec in recordings.EnumerateArray())
            {
                string title = rec.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;

                string artistDisplay = ExtractArtistCredit(rec);
                if (string.IsNullOrWhiteSpace(artistDisplay)) artistDisplay = creatorName;

                string? isrc = null;
                if (rec.TryGetProperty("isrcs", out var isrcArr) && isrcArr.ValueKind == JsonValueKind.Array && isrcArr.GetArrayLength() > 0)
                {
                    isrc = isrcArr[0].GetString();
                }

                string? releaseTitle = null;
                string? releaseDate = null;
                if (rec.TryGetProperty("releases", out var relArr) && relArr.ValueKind == JsonValueKind.Array && relArr.GetArrayLength() > 0)
                {
                    var rel0 = relArr[0];
                    releaseTitle = rel0.TryGetProperty("title", out var rt) ? rt.GetString() : null;
                    releaseDate = rel0.TryGetProperty("date", out var rd) ? rd.GetString() : null;
                }

                string mbid = rec.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                int? durationMs = rec.TryGetProperty("length", out var lenEl) && lenEl.ValueKind == JsonValueKind.Number
                    ? lenEl.GetInt32()
                    : null;

                results.Add(new MusicApiTrack
                {
                    Id = !string.IsNullOrWhiteSpace(mbid) ? $"mb_{mbid}" : $"mb_{title}_{artistDisplay}",
                    MusicBrainzId = mbid,
                    Name = title,
                    Artist = artistDisplay,
                    Album = releaseTitle ?? string.Empty,
                    ReleaseDate = releaseDate,
                    DurationMs = durationMs,
                    Isrc = isrc,
                    ResultType = roleCategory,
                    ExternalUrls = new MusicApiExternalUrls
                    {
                        MusicBrainz = !string.IsNullOrWhiteSpace(mbid) ? $"https://musicbrainz.org/recording/{mbid}" : null
                    }
                });
            }

            return results.Take(limit).ToList();
        }

        public async Task<MusicTrackCreditsResult> GetTrackCreditsAndUrlsAsync(
            string trackName,
            string? artistName,
            string? isrc,
            CancellationToken cancellationToken = default)
        {
            var result = new MusicTrackCreditsResult { Isrc = isrc };

            if (!string.IsNullOrWhiteSpace(isrc))
            {
                string isrcUrl = $"https://musicbrainz.org/ws/2/isrc/{Uri.EscapeDataString(isrc.Trim())}?inc=url-rels+artist-rels+work-rels+work-level-rels+releases&fmt=json";
                string? json = await GetMusicBrainzCachedAsync(isrcUrl, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("recordings", out var recs) && recs.GetArrayLength() > 0)
                    {
                        foreach (var rec in recs.EnumerateArray())
                        {
                            ParseRecordingElement(rec, result);
                        }
                        if (result.Credits.Count > 0 || !string.IsNullOrWhiteSpace(result.ExternalUrls.Spotify))
                        {
                            return result;
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(trackName)) return result;

            string query = string.IsNullOrWhiteSpace(artistName)
                ? $"recording:%22{Uri.EscapeDataString(trackName.Trim())}%22"
                : $"recording:%22{Uri.EscapeDataString(trackName.Trim())}%22%20AND%20artist:%22{Uri.EscapeDataString(artistName.Trim())}%22";

            string? searchJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/recording?query={query}&limit=5&fmt=json",
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(searchJson)) return result;

            string? mbid = null;
            using (var doc = JsonDocument.Parse(searchJson))
            {
                if (doc.RootElement.TryGetProperty("recordings", out var recs) && recs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var rec in recs.EnumerateArray())
                    {
                        if (!PassesMusicBrainzEntityMatch(rec, trackName, artistName, isArtist: false)) continue;
                        mbid = rec.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(mbid)) continue;

                        if (string.IsNullOrWhiteSpace(result.Isrc) &&
                            rec.TryGetProperty("isrcs", out var isrcs) &&
                            isrcs.ValueKind == JsonValueKind.Array &&
                            isrcs.GetArrayLength() > 0)
                        {
                            result.Isrc = isrcs[0].GetString();
                        }
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(mbid)) return result;
            result.MusicBrainzId = mbid;
            result.ExternalUrls.MusicBrainz = $"https://musicbrainz.org/recording/{mbid}";

            string? detailJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/recording/{mbid}?inc=artist-rels+work-rels+work-level-rels+url-rels+isrcs&fmt=json",
                cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(detailJson))
            {
                using var detailDoc = JsonDocument.Parse(detailJson);
                ParseRecordingElement(detailDoc.RootElement, result);
            }

            return result;
        }

        public async Task<MusicArtistMetadataResult> GetArtistMetadataAsync(string artistName, CancellationToken cancellationToken = default)
        {
            var result = new MusicArtistMetadataResult();
            if (string.IsNullOrWhiteSpace(artistName)) return result;

            string cleanName = artistName.Split(',', '&')[0].Trim();
            string? searchJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/artist?query=artist:%22{Uri.EscapeDataString(cleanName)}%22&limit=5&fmt=json",
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(searchJson)) return result;

            string? mbid = null;
            using (var doc = JsonDocument.Parse(searchJson))
            {
                if (doc.RootElement.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array)
                {
                    foreach (var art in artists.EnumerateArray())
                    {
                        if (!PassesMusicBrainzEntityMatch(art, cleanName, null, isArtist: true)) continue;
                        mbid = art.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(mbid)) break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(mbid)) return result;
            result.MusicBrainzId = mbid;
            result.ExternalUrls.MusicBrainz = $"https://musicbrainz.org/artist/{mbid}";

            string? detailJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/artist/{mbid}?inc=url-rels+genres&fmt=json",
                cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(detailJson)) return result;

            using var detailDoc = JsonDocument.Parse(detailJson);
            var root = detailDoc.RootElement;

            if (root.TryGetProperty("area", out var areaEl) && areaEl.TryGetProperty("name", out var areaName))
                result.CountryArea = areaName.GetString();
            else if (root.TryGetProperty("country", out var cEl))
                result.CountryArea = cEl.GetString();

            if (root.TryGetProperty("life-span", out var lifeEl))
            {
                string? begin = lifeEl.TryGetProperty("begin", out var bEl) ? bEl.GetString() : null;
                bool ended = lifeEl.TryGetProperty("ended", out var eEl) && eEl.ValueKind == JsonValueKind.True;
                string? end = lifeEl.TryGetProperty("end", out var endEl) ? endEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(begin))
                {
                    string startYear = begin!.Length >= 4 ? begin.Substring(0, 4) : begin;
                    string endLabel = ended && !string.IsNullOrWhiteSpace(end)
                        ? (end!.Length >= 4 ? end.Substring(0, 4) : end)
                        : "Present";
                    result.ActiveYears = $"{startYear} - {endLabel}";
                }
            }

            if (root.TryGetProperty("genres", out var genresArr) && genresArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in genresArr.EnumerateArray().Take(6))
                {
                    if (g.TryGetProperty("name", out var gn) && !string.IsNullOrWhiteSpace(gn.GetString()))
                    {
                        result.Genres.Add(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(gn.GetString()!));
                    }
                }
            }

            if (root.TryGetProperty("relations", out var rels))
            {
                ExtractUrlRelations(rels, result.ExternalUrls, slug => result.WikipediaSlug ??= slug, qid => result.WikidataId ??= qid);
            }

            return result;
        }

        public async Task<MusicArtistMetadataResult> GetReleaseGroupMetadataAsync(
            string albumTitle,
            string? artistName,
            CancellationToken cancellationToken = default)
        {
            var result = new MusicArtistMetadataResult();
            if (string.IsNullOrWhiteSpace(albumTitle)) return result;

            string trimmedTitle = albumTitle.Trim();
            string normalizedTitle = NormalizeAlbumTitleForMetadata(trimmedTitle);
            string cleanArtist = string.IsNullOrWhiteSpace(artistName)
                ? string.Empty
                : artistName.Split(',', '&')[0].Trim();

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(normalizedTitle)) candidates.Add(normalizedTitle);
            if (!string.Equals(trimmedTitle, normalizedTitle, StringComparison.OrdinalIgnoreCase)) candidates.Add(trimmedTitle);

            string? rgMbid = null;
            foreach (string candidate in candidates)
            {
                string query = string.IsNullOrWhiteSpace(cleanArtist)
                    ? $"releasegroup:%22{Uri.EscapeDataString(candidate)}%22"
                    : $"releasegroup:%22{Uri.EscapeDataString(candidate)}%22%20AND%20artist:%22{Uri.EscapeDataString(cleanArtist)}%22";
                string? searchJson = await GetMusicBrainzCachedAsync(
                    $"https://musicbrainz.org/ws/2/release-group?query={query}&limit=5&fmt=json",
                    cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(searchJson)) continue;

                using var doc = JsonDocument.Parse(searchJson);
                if (doc.RootElement.TryGetProperty("release-groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                {
                    foreach (var rg in groups.EnumerateArray())
                    {
                        if (!PassesMusicBrainzEntityMatch(rg, candidate, cleanArtist, isArtist: false)) continue;
                        rgMbid = rg.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(rgMbid)) break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(rgMbid)) break;
            }

            if (string.IsNullOrWhiteSpace(rgMbid)) return result;
            result.MusicBrainzId = rgMbid;
            result.ExternalUrls.MusicBrainz = $"https://musicbrainz.org/release-group/{rgMbid}";

            string? detailJson = await GetMusicBrainzCachedAsync(
                $"https://musicbrainz.org/ws/2/release-group/{rgMbid}?inc=url-rels&fmt=json",
                cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(detailJson)) return result;

            using var detailDoc = JsonDocument.Parse(detailJson);
            if (detailDoc.RootElement.TryGetProperty("relations", out var rels))
            {
                ExtractUrlRelations(rels, result.ExternalUrls, slug => result.WikipediaSlug ??= slug, qid => result.WikidataId ??= qid);
            }

            return result;
        }

        // ── LISTENBRAINZ EXPLORE & SIMILAR ARTISTS ─────────────────────────────────────────────

        public async Task<List<MusicApiTrack>> GetListenBrainzFreshReleasesAsync(int days = 14, int limit = 25, CancellationToken cancellationToken = default)
        {
            string url = $"https://api.listenbrainz.org/1/explore/fresh-releases/?days={Math.Clamp(days, 1, 30)}&sort=release_date";
            string? json = await GetCachedStringAsync(url, ShortCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var resp = JsonSerializer.Deserialize<ListenBrainzFreshReleasesResponse>(json, _jsonOptions);
            var rawReleases = resp?.Payload?.Releases;
            if (rawReleases == null || rawReleases.Count == 0) return new();

            return rawReleases
                .Where(r => !string.IsNullOrWhiteSpace(r.ReleaseName))
                .OrderByDescending(r => !string.IsNullOrWhiteSpace(r.CaaReleaseMbid))
                .ThenByDescending(r => r.ReleaseDate)
                .Take(limit)
                .Select(r =>
                {
                    string? cover = !string.IsNullOrWhiteSpace(r.CaaReleaseMbid)
                        ? $"https://coverartarchive.org/release/{r.CaaReleaseMbid}/front-500"
                        : null;
                    return new MusicApiTrack
                    {
                        Id = !string.IsNullOrWhiteSpace(r.ReleaseMbid) ? $"lb_{r.ReleaseMbid}" : $"{r.ReleaseName}|{r.ArtistCreditName}",
                        MusicBrainzId = r.ReleaseMbid,
                        Name = r.ReleaseName ?? string.Empty,
                        Artist = r.ArtistCreditName ?? string.Empty,
                        Album = r.ReleaseName ?? string.Empty,
                        ArtworkUrl = cover,
                        ReleaseDate = r.ReleaseDate,
                        ResultType = "Album",
                        ExternalUrls = new MusicApiExternalUrls
                        {
                            MusicBrainz = !string.IsNullOrWhiteSpace(r.ReleaseMbid) ? $"https://musicbrainz.org/release/{r.ReleaseMbid}" : null
                        }
                    };
                })
                .ToList();
        }

        public async Task<List<MusicApiTrack>> GetListenBrainzSimilarArtistsAsync(string artistMbid, int limit = 15, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(artistMbid)) return new();
            const string algo = "session_based_days_7500_session_300_contribution_5_threshold_10_limit_100_filter_True_skip_30";
            string url = $"https://labs.api.listenbrainz.org/similar-artists/json?artist_mbids={Uri.EscapeDataString(artistMbid.Trim())}&algorithm={algo}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return new();

            var list = JsonSerializer.Deserialize<List<ListenBrainzSimilarArtistDto>>(json, _jsonOptions);
            if (list == null) return new();

            return list
                .Where(a => !string.IsNullOrWhiteSpace(a.Name))
                .OrderByDescending(a => a.Score)
                .Take(limit)
                .Select(a => new MusicApiTrack
                {
                    Id = !string.IsNullOrWhiteSpace(a.ArtistMbid) ? $"mb_artist_{a.ArtistMbid}" : a.Name!,
                    MusicBrainzId = a.ArtistMbid,
                    Name = a.Name!,
                    Artist = a.Name!,
                    Description = a.Comment,
                    ResultType = "Artist",
                    ExternalUrls = new MusicApiExternalUrls
                    {
                        MusicBrainz = !string.IsNullOrWhiteSpace(a.ArtistMbid) ? $"https://musicbrainz.org/artist/{a.ArtistMbid}" : null
                    }
                })
                .ToList();
        }

        // ── WIKIPEDIA & WIKIDATA ───────────────────────────────────────────────────────────────

        internal static bool IsDisambiguationOrNameList(WikipediaSummaryDto? dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Extract)) return true;

            if (string.Equals(dto.Type, "disambiguation", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string desc = dto.Description?.Trim() ?? string.Empty;
            if (desc.Length > 0 &&
                (desc.Contains("name list", StringComparison.OrdinalIgnoreCase) ||
                 desc.Contains("disambiguation", StringComparison.OrdinalIgnoreCase) ||
                 desc.Contains("topics referred to by the same term", StringComparison.OrdinalIgnoreCase) ||
                 desc.Equals("given name", StringComparison.OrdinalIgnoreCase) ||
                 desc.Equals("surname", StringComparison.OrdinalIgnoreCase) ||
                 desc.Equals("family name", StringComparison.OrdinalIgnoreCase) ||
                 desc.Contains("given name", StringComparison.OrdinalIgnoreCase) ||
                 desc.Contains("family name", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            string extract = dto.Extract.Trim();
            return extract.Contains("may refer to:", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("most commonly refers to:", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a given name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a male given name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a female given name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a unisex given name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a surname", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("is a family name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("notable people with the name include", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("notable people with this name", StringComparison.OrdinalIgnoreCase) ||
                   extract.Contains("notable people with the surname", StringComparison.OrdinalIgnoreCase);
        }

        public async Task<WikipediaSummaryDto?> GetWikipediaSummaryAsync(string titleOrSlug, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(titleOrSlug)) return null;
            string slug = titleOrSlug.Trim();
            if (slug.Contains("wikipedia.org/wiki/", StringComparison.OrdinalIgnoreCase))
            {
                int idx = slug.IndexOf("/wiki/", StringComparison.OrdinalIgnoreCase);
                slug = slug.Substring(idx + 6);
            }
            else
            {
                slug = slug.Replace(' ', '_');
            }

            int fragmentOrQuery = slug.IndexOfAny(['?', '#']);
            if (fragmentOrQuery >= 0)
            {
                slug = slug.Substring(0, fragmentOrQuery);
            }
            if (string.IsNullOrWhiteSpace(slug)) return null;

            string url = $"https://en.wikipedia.org/api/rest_v1/page/summary/{Uri.EscapeDataString(Uri.UnescapeDataString(slug))}";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return null;

            var dto = JsonSerializer.Deserialize<WikipediaSummaryDto>(json, _jsonOptions);
            return IsDisambiguationOrNameList(dto) ? null : dto;
        }

        public async Task<MusicApiExternalUrls> GetWikidataExternalUrlsAsync(string wikidataId, CancellationToken cancellationToken = default)
        {
            var urls = new MusicApiExternalUrls();
            if (string.IsNullOrWhiteSpace(wikidataId)) return urls;

            string qid = wikidataId.Trim();
            string url = $"https://www.wikidata.org/wiki/Special:EntityData/{Uri.EscapeDataString(qid)}.json";
            string? json = await GetCachedStringAsync(url, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return urls;

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("entities", out var entities) || !entities.TryGetProperty(qid, out var entity))
                return urls;

            if (entity.TryGetProperty("sitelinks", out var sitelinks) &&
                sitelinks.TryGetProperty("enwiki", out var enwiki) &&
                enwiki.TryGetProperty("title", out var wikiTitleEl))
            {
                string? wikiTitle = wikiTitleEl.GetString();
                if (!string.IsNullOrWhiteSpace(wikiTitle))
                {
                    urls.Wikipedia ??= $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(wikiTitle.Trim().Replace(' ', '_'))}";
                }
            }

            if (!entity.TryGetProperty("claims", out var claims))
                return urls;

            string? spotifyArtist = ReadWikidataClaimString(claims, "P1902");
            string? spotifyAlbum = ReadWikidataClaimString(claims, "P2205");
            string? spotifyTrack = ReadWikidataClaimString(claims, "P2207");
            string? appleArtist = ReadWikidataClaimString(claims, "P2850");
            string? deezerArtist = ReadWikidataClaimString(claims, "P2722");
            string? ytChannel = ReadWikidataClaimString(claims, "P2397");
            string? officialSite = ReadWikidataClaimString(claims, "P856");

            if (!string.IsNullOrWhiteSpace(spotifyTrack)) urls.Spotify = $"https://open.spotify.com/track/{spotifyTrack}";
            else if (!string.IsNullOrWhiteSpace(spotifyAlbum)) urls.Spotify = $"https://open.spotify.com/album/{spotifyAlbum}";
            else if (!string.IsNullOrWhiteSpace(spotifyArtist)) urls.Spotify = $"https://open.spotify.com/artist/{spotifyArtist}";

            if (!string.IsNullOrWhiteSpace(appleArtist)) urls.AppleMusic ??= $"https://music.apple.com/artist/{appleArtist}";
            if (!string.IsNullOrWhiteSpace(deezerArtist)) urls.Deezer ??= $"https://www.deezer.com/artist/{deezerArtist}";
            if (!string.IsNullOrWhiteSpace(ytChannel)) urls.YouTube ??= $"https://www.youtube.com/channel/{ytChannel}";
            if (!string.IsNullOrWhiteSpace(officialSite)) urls.OfficialWebsite = officialSite;

            return urls;
        }

        // ── LRCLIB FREE LYRICS ─────────────────────────────────────────────────────────────────

        public async Task<MusicLyricsResult?> GetLyricsAsync(
            string trackName,
            string artistName,
            string? albumName = null,
            int? durationSeconds = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(trackName)) return null;

            string cleanTrack = trackName.Trim();
            string cleanArtist = (artistName ?? string.Empty).Split(',')[0].Trim();

            var exactOrSearch = await QueryLrclibCandidateAsync(
                cleanTrack,
                cleanArtist,
                albumName,
                durationSeconds,
                cancellationToken).ConfigureAwait(false);
            if (exactOrSearch != null) return exactOrSearch;

            // Retry with normalized track/artist (stripping Remastered/Deluxe/feat. suffixes)
            string normalizedTrack = NormalizeTitleForLyrics(cleanTrack);
            string normalizedArtist = NormalizeArtistForLyrics(cleanArtist);
            if (!string.Equals(normalizedTrack, cleanTrack, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(normalizedArtist, cleanArtist, StringComparison.OrdinalIgnoreCase))
            {
                return await QueryLrclibCandidateAsync(
                    normalizedTrack,
                    normalizedArtist,
                    null,
                    durationSeconds,
                    cancellationToken).ConfigureAwait(false);
            }

            return null;
        }

        private async Task<MusicLyricsResult?> QueryLrclibCandidateAsync(
            string cleanTrack,
            string cleanArtist,
            string? albumName,
            int? durationSeconds,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(cleanTrack)) return null;

            string getUrl = $"https://lrclib.net/api/get?artist_name={Uri.EscapeDataString(cleanArtist)}&track_name={Uri.EscapeDataString(cleanTrack)}";
            if (!string.IsNullOrWhiteSpace(albumName))
                getUrl += $"&album_name={Uri.EscapeDataString(albumName.Trim())}";
            if (durationSeconds is > 0)
                getUrl += $"&duration={durationSeconds.Value}";

            string? json = await GetCachedStringAsync(getUrl, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var exact = JsonSerializer.Deserialize<LrclibTrackResponse>(json, _jsonOptions);
                var mapped = MapLrclib(exact);
                if (mapped != null) return mapped;
            }

            string searchUrl = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(cleanTrack)}&artist_name={Uri.EscapeDataString(cleanArtist)}";
            string? searchJson = await GetCachedStringAsync(searchUrl, LongCacheTtl, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(searchJson))
            {
                var list = JsonSerializer.Deserialize<List<LrclibTrackResponse>>(searchJson, _jsonOptions);
                var best = list?
                    .OrderByDescending(x => !string.IsNullOrWhiteSpace(x.SyncedLyrics))
                    .ThenByDescending(x => !string.IsNullOrWhiteSpace(x.PlainLyrics))
                    .FirstOrDefault();
                return MapLrclib(best);
            }

            return null;
        }

        internal static string NormalizeAlbumTitleForMetadata(string title)
        {
            string cleaned = NormalizeTitleForLyrics(title);
            if (string.IsNullOrWhiteSpace(cleaned)) return string.Empty;

            cleaned = Regex.Replace(
                cleaned,
                @"\s*[\(\[]\s*(?:original\s+motion\s+picture\s+soundtrack|original\s+soundtrack|original\s+score|soundtrack|ost|special\s+edition|expanded\s+edition|collector'?s\s+edition|bonus\s+track\s+version|ep|single)[^\)\]]*[\)\]]",
                string.Empty,
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(
                cleaned,
                @"\s*-\s*(?:original\s+motion\s+picture\s+soundtrack|original\s+soundtrack|original\s+score|soundtrack|ost|ep|single)$",
                string.Empty,
                RegexOptions.IgnoreCase);
            return Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
        }

        internal static string NormalizeTitleForLyrics(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;
            string cleaned = Regex.Replace(
                title,
                @"\s*[\(\[]\s*(?:feat\.?|ft\.?|featuring|with|remaster(?:ed)?|deluxe|radio\s*edit|single\s*version|album\s*version|live|acoustic|mono|stereo|\d{4}\s*remaster)[^\)\]]*[\)\]]",
                string.Empty,
                RegexOptions.IgnoreCase);
            cleaned = Regex.Replace(
                cleaned,
                @"\s*-\s*(?:remaster(?:ed)?(?:\s+\d{4})?|single\s*version|radio\s*edit|live|acoustic|deluxe(?:\s+edition)?)$",
                string.Empty,
                RegexOptions.IgnoreCase);
            return Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
        }

        internal static string NormalizeArtistForLyrics(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return string.Empty;
            string cleaned = Regex.Replace(
                artist,
                @"\s*(?:[\(\[]\s*(?:feat\.?|ft\.?|featuring|with)\b[^\)\]]*[\)\]]|\b(?:feat\.?|ft\.?|featuring)\b.+)$",
                string.Empty,
                RegexOptions.IgnoreCase);
            return cleaned.Trim();
        }

        // ── PRIVATE PARSING HELPERS ────────────────────────────────────────────────────────────

        private static MusicLyricsResult? MapLrclib(LrclibTrackResponse? dto)
        {
            if (dto == null) return null;
            if (!dto.Instrumental && string.IsNullOrWhiteSpace(dto.PlainLyrics) && string.IsNullOrWhiteSpace(dto.SyncedLyrics))
                return null;

            return new MusicLyricsResult
            {
                TrackName = dto.TrackName ?? string.Empty,
                ArtistName = dto.ArtistName ?? string.Empty,
                PlainLyrics = dto.PlainLyrics,
                SyncedLyrics = dto.SyncedLyrics,
                IsInstrumental = dto.Instrumental,
                Source = "LRCLIB"
            };
        }

        private static void ParseRecordingElement(JsonElement recEl, MusicTrackCreditsResult result)
        {
            if (recEl.TryGetProperty("id", out var idEl) && !string.IsNullOrWhiteSpace(idEl.GetString()))
            {
                result.MusicBrainzId ??= idEl.GetString();
                result.ExternalUrls.MusicBrainz ??= $"https://musicbrainz.org/recording/{result.MusicBrainzId}";
            }

            if (recEl.TryGetProperty("isrcs", out var isrcsEl) && isrcsEl.ValueKind == JsonValueKind.Array && isrcsEl.GetArrayLength() > 0)
            {
                result.Isrc ??= isrcsEl[0].GetString();
            }

            if (!recEl.TryGetProperty("relations", out var rels) || rels.ValueKind != JsonValueKind.Array)
                return;

            var seen = new HashSet<string>(
                result.Credits.Select(c => $"{c.Name}|{c.Category}"),
                StringComparer.OrdinalIgnoreCase);

            void CollectFromRelations(JsonElement relationsArray)
            {
                foreach (var rel in relationsArray.EnumerateArray())
                {
                    string relType = rel.TryGetProperty("type", out var typeEl) ? typeEl.GetString() ?? "" : "";
                    string targetType = rel.TryGetProperty("target-type", out var ttEl) ? ttEl.GetString() ?? "" : "";

                    if (targetType.Equals("artist", StringComparison.OrdinalIgnoreCase) &&
                        rel.TryGetProperty("artist", out var artistObj) &&
                        artistObj.TryGetProperty("name", out var nameEl))
                    {
                        string? name = nameEl.GetString();
                        string? artistMbid = artistObj.TryGetProperty("id", out var aid) ? aid.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            string category = CategorizeCreditRole(relType);
                            string key = $"{name.Trim()}|{category}";
                            if (seen.Add(key))
                            {
                                result.Credits.Add(new MusicCreditPerson
                                {
                                    Name = name.Trim(),
                                    Role = FormatRoleLabel(relType, rel),
                                    Category = category,
                                    MusicBrainzId = artistMbid
                                });
                            }
                        }
                    }
                    else if (targetType.Equals("work", StringComparison.OrdinalIgnoreCase) &&
                             rel.TryGetProperty("work", out var workObj) &&
                             workObj.TryGetProperty("relations", out var workRels) &&
                             workRels.ValueKind == JsonValueKind.Array)
                    {
                        CollectFromRelations(workRels);
                    }
                    else if (targetType.Equals("url", StringComparison.OrdinalIgnoreCase) &&
                             rel.TryGetProperty("url", out var urlObj) &&
                             urlObj.TryGetProperty("resource", out var resEl))
                    {
                        string? raw = resEl.GetString();
                        AssignMusicBrainzUrl(raw, result.ExternalUrls);
                        if (string.IsNullOrWhiteSpace(result.WikidataId))
                        {
                            result.WikidataId = TryExtractWikidataId(raw);
                        }
                    }
                }
            }

            CollectFromRelations(rels);
        }

        private static string CategorizeCreditRole(string relType)
        {
            string lower = relType.ToLowerInvariant();
            if (lower.Contains("producer")) return "Producer";
            if (lower.Contains("composer") || lower.Contains("arranger")) return "Composer";
            if (lower.Contains("lyricist") || lower.Contains("writer")) return "Lyricist";
            if (lower.Contains("engineer") || lower.Contains("mix") || lower.Contains("master")) return "Engineer";
            return "Artist";
        }

        private static string FormatRoleLabel(string relType, JsonElement rel)
        {
            string baseLabel = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(relType.Replace('_', ' '));
            if (rel.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Array && attrs.GetArrayLength() > 0)
            {
                var attrList = new List<string>();
                foreach (var a in attrs.EnumerateArray())
                {
                    if (!string.IsNullOrWhiteSpace(a.GetString())) attrList.Add(a.GetString()!);
                }
                if (attrList.Count > 0) return $"{baseLabel} ({string.Join(", ", attrList)})";
            }
            return baseLabel;
        }

        private static void ExtractUrlRelations(
            JsonElement rels,
            MusicApiExternalUrls urls,
            Action<string> onWikipedia,
            Action<string> onWikidata)
        {
            foreach (var rel in rels.EnumerateArray())
            {
                if (!rel.TryGetProperty("url", out var urlObj) || !urlObj.TryGetProperty("resource", out var resEl))
                    continue;
                string? raw = resEl.GetString();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                AssignMusicBrainzUrl(raw, urls);

                if (raw.Contains("en.wikipedia.org/wiki/", StringComparison.OrdinalIgnoreCase))
                {
                    urls.Wikipedia ??= raw;
                    onWikipedia(raw);
                }
                else
                {
                    string? qid = TryExtractWikidataId(raw);
                    if (!string.IsNullOrWhiteSpace(qid))
                    {
                        onWikidata(qid);
                    }
                }
            }
        }

        private static string? TryExtractWikidataId(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw) ||
                !raw.Contains("wikidata.org/wiki/", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var qMatch = Regex.Match(raw, @"wikidata\.org/wiki/(Q\d+)", RegexOptions.IgnoreCase);
            return qMatch.Success ? qMatch.Groups[1].Value : null;
        }

        private static void AssignMusicBrainzUrl(string? url, MusicApiExternalUrls urls)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (url.Contains("open.spotify.com/", StringComparison.OrdinalIgnoreCase)) urls.Spotify ??= url;
            else if (url.Contains("music.apple.com/", StringComparison.OrdinalIgnoreCase)) urls.AppleMusic ??= url;
            else if (url.Contains("deezer.com/", StringComparison.OrdinalIgnoreCase)) urls.Deezer ??= url;
            else if (url.Contains("music.youtube.com/", StringComparison.OrdinalIgnoreCase)) urls.YouTubeMusic ??= url;
            else if (url.Contains("youtube.com/", StringComparison.OrdinalIgnoreCase) || url.Contains("youtu.be/", StringComparison.OrdinalIgnoreCase))
            {
                urls.YouTube ??= url;
                string? videoId = ExtractYouTubeVideoId(url);
                if (!string.IsNullOrWhiteSpace(videoId))
                {
                    urls.YouTubeMusic ??= $"https://music.youtube.com/watch?v={videoId}";
                }
            }
            else if (url.Contains("tidal.com/", StringComparison.OrdinalIgnoreCase)) urls.Tidal ??= url;
            else if (url.Contains("soundcloud.com/", StringComparison.OrdinalIgnoreCase)) urls.SoundCloud ??= url;
            else if (url.Contains("music.amazon.", StringComparison.OrdinalIgnoreCase)) urls.AmazonMusic ??= url;
            else if (url.Contains("genius.com/", StringComparison.OrdinalIgnoreCase)) urls.Genius ??= url;
            else if (url.Contains("wikipedia.org/wiki/", StringComparison.OrdinalIgnoreCase)) urls.Wikipedia ??= url;
        }

        internal static string? ExtractYouTubeVideoId(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var match = Regex.Match(
                url,
                @"(?:youtube\.com/watch\?(?:.*&)?v=|youtu\.be/|music\.youtube\.com/watch\?(?:.*&)?v=)([A-Za-z0-9_-]{11})",
                RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string ExtractArtistCredit(JsonElement recEl)
        {
            if (!recEl.TryGetProperty("artist-credit", out var ac) || ac.ValueKind != JsonValueKind.Array)
                return string.Empty;

            var sb = new System.Text.StringBuilder();
            foreach (var entry in ac.EnumerateArray())
            {
                if (entry.TryGetProperty("name", out var n)) sb.Append(n.GetString());
                else if (entry.TryGetProperty("artist", out var a) && a.TryGetProperty("name", out var an)) sb.Append(an.GetString());
                if (entry.TryGetProperty("joinphrase", out var jp)) sb.Append(jp.GetString());
            }
            return sb.ToString().Trim();
        }

        private static string? ReadWikidataClaimString(JsonElement claims, string propId)
        {
            if (!claims.TryGetProperty(propId, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
                return null;
            if (arr[0].TryGetProperty("mainsnak", out var snak) &&
                snak.TryGetProperty("datavalue", out var dv) &&
                dv.TryGetProperty("value", out var val) &&
                val.ValueKind == JsonValueKind.String)
            {
                return val.GetString();
            }
            return null;
        }

        private static bool PassesMusicBrainzEntityMatch(JsonElement entity, string expectedTitle, string? expectedArtist, bool isArtist)
        {
            if (entity.TryGetProperty("score", out var scoreEl) &&
                scoreEl.ValueKind == JsonValueKind.Number &&
                scoreEl.GetInt32() < 85)
            {
                return false;
            }

            string? candName = entity.TryGetProperty("title", out var tEl) ? tEl.GetString()
                : (entity.TryGetProperty("name", out var nEl) ? nEl.GetString() : null);

            if (!string.IsNullOrWhiteSpace(candName) && !WordsOverlapMb(candName!, expectedTitle))
            {
                return false;
            }

            if (!isArtist && !string.IsNullOrWhiteSpace(expectedArtist))
            {
                string credited = ExtractArtistCredit(entity);
                if (!string.IsNullOrWhiteSpace(credited) && !WordsOverlapMb(credited, expectedArtist!))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool WordsOverlapMb(string left, string right)
        {
            var leftWords = Regex.Split(left.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 2).ToHashSet();
            var rightWords = Regex.Split(right.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 2).ToHashSet();
            if (leftWords.Count == 0 || rightWords.Count == 0)
            {
                return left.Contains(right, StringComparison.OrdinalIgnoreCase) ||
                       right.Contains(left, StringComparison.OrdinalIgnoreCase);
            }

            var smaller = leftWords.Count <= rightWords.Count ? leftWords : rightWords;
            var larger = leftWords.Count <= rightWords.Count ? rightWords : leftWords;
            return smaller.All(w => larger.Contains(w));
        }

        private static string CleanPrefixedId(string id, string prefix)
        {
            if (string.IsNullOrWhiteSpace(id)) return string.Empty;
            string trimmed = id.Trim();
            return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(prefix.Length)
                : trimmed;
        }
    }
}
