using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Lumiere.Proxy
{
    public class ApiProxyFunction
    {
        private const string LumiereProxyUserAgent = "LumiereMediaPlayer/1.0 (+https://github.com/trailblazer-99/Lumiere)";
        private static readonly Regex SafeEndpointRegex = new(@"^[a-zA-Z0-9_\-\.\/:]+$", RegexOptions.Compiled);
        private static readonly Regex SafeGeminiPathRegex = new(@"^v1(?:beta)?/models/[a-zA-Z0-9._-]+:generateContent$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SafeMusicApiIsrcRegex = new(@"^isrc/[A-Za-z0-9\-]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RateLimitBucket> _rateBuckets = new(StringComparer.Ordinal);
        private const int MaxTrackedRateLimitClients = 4096;
        private const int MaxResponseBodyBytes = 8 * 1024 * 1024;

        private sealed class RateLimitBucket
        {
            public readonly object Sync = new();
            public DateTimeOffset WindowStartUtc;
            public int Count;
        }

        private sealed class MissingProxyConfigurationException : Exception
        {
            public MissingProxyConfigurationException(string message) : base(message) { }
        }

        private sealed class OAuthTokenState
        {
            public readonly SemaphoreSlim Lock = new(1, 1);
            public string? Token;
            public DateTimeOffset ExpiresAt = DateTimeOffset.MinValue;
        }

        private static readonly OAuthTokenState _spotifyTokenState = new();
        private static readonly OAuthTokenState _tidalTokenState = new();

        private readonly ILogger<ApiProxyFunction> _logger;
        private readonly HttpClient _httpClient;

        public ApiProxyFunction(ILogger<ApiProxyFunction> logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClient = httpClientFactory.CreateClient();
        }

        [Function("Proxy")]
        public async Task<IActionResult> Run(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post", Route = "{service}/{*remainder}")] HttpRequest req,
            string service,
            string remainder)
        {
            // 0. Version endpoint for troubleshooting deployment
            if (service.Equals("version", StringComparison.OrdinalIgnoreCase))
            {
                return new OkObjectResult(new { Version = "2.3.0", Status = "TMDB, Watchmode, Gemini, MusicAPI, Spotify, YouTube, TIDAL, Discogs, Genius, Lumex Proxy" });
            }

            // 1. Verify Secret App Token using constant-time comparison (prevents timing attacks and unauthorized proxy abuse)
            string? expectedToken = Environment.GetEnvironmentVariable("APP_TOKEN");
            if (string.IsNullOrEmpty(expectedToken) ||
                !req.Headers.TryGetValue("X-Lumiere-App-Token", out var appToken) ||
                string.IsNullOrEmpty(appToken) ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(appToken.ToString()),
                    Encoding.UTF8.GetBytes(expectedToken)))
            {
                _logger.LogWarning("Unauthorized access attempt. Invalid or missing X-Lumiere-App-Token.");
                return new UnauthorizedResult();
            }

            if (!TryConsumeRateLimit(req, service, remainder))
            {
                return new StatusCodeResult(StatusCodes.Status429TooManyRequests);
            }

            // 2. Validate and sanitize remainder route parameter (prevents SSRF and path traversal)
            if (string.IsNullOrWhiteSpace(remainder))
            {
                _logger.LogWarning("Invalid request: remainder route parameter is empty.");
                return new BadRequestObjectResult("Invalid endpoint path.");
            }

            string unescapedRemainder;
            try
            {
                unescapedRemainder = Uri.UnescapeDataString(remainder);
            }
            catch
            {
                _logger.LogWarning("Malformed URL encoding in remainder.");
                return new BadRequestObjectResult("Invalid endpoint format.");
            }

            // Reject path traversal sequences
            if (remainder.Contains("..") || unescapedRemainder.Contains(".."))
            {
                _logger.LogWarning("Path traversal attempt detected in remainder: {Remainder}", TruncateForLog(remainder));
                return new BadRequestObjectResult("Path traversal is not permitted.");
            }

            // Reject backslashes and control characters
            if (remainder.Contains('\\') || unescapedRemainder.Contains('\\') ||
                remainder.Any(char.IsControl) || unescapedRemainder.Any(char.IsControl))
            {
                _logger.LogWarning("Invalid characters or control sequences detected in remainder.");
                return new BadRequestObjectResult("Invalid characters in request.");
            }

            // Reject scheme and authority injection (prevent SSRF)
            if (remainder.Contains("://") || unescapedRemainder.Contains("://") ||
                remainder.StartsWith("//") || unescapedRemainder.StartsWith("//"))
            {
                _logger.LogWarning("Protocol or host specification detected in remainder: {Remainder}", TruncateForLog(remainder));
                return new BadRequestObjectResult("Absolute URLs or protocol schemes are not allowed in endpoint path.");
            }

            // 3. Separate endpoint path and query parameters cleanly
            string endpointPath;
            string remainderQuery = "";
            int questionMarkIndex = remainder.IndexOf('?');
            if (questionMarkIndex >= 0)
            {
                endpointPath = remainder.Substring(0, questionMarkIndex);
                remainderQuery = remainder.Substring(questionMarkIndex + 1);
            }
            else
            {
                endpointPath = remainder;
            }

            endpointPath = endpointPath.TrimStart('/');
            if (string.IsNullOrWhiteSpace(endpointPath) || endpointPath.Contains("//") || !SafeEndpointRegex.IsMatch(endpointPath))
            {
                _logger.LogWarning("Invalid endpoint path format: {EndpointPath}", TruncateForLog(endpointPath));
                return new BadRequestObjectResult("Invalid endpoint path format.");
            }

            // Combine query strings properly (without duplicate '?' or corrupted connectors)
            string reqQuery = (req.QueryString.HasValue && !string.IsNullOrEmpty(req.QueryString.Value))
                ? req.QueryString.Value.TrimStart('?')
                : "";

            string combinedQuery = "";
            if (!string.IsNullOrEmpty(remainderQuery) && !string.IsNullOrEmpty(reqQuery))
            {
                combinedQuery = $"{remainderQuery}&{reqQuery}";
            }
            else if (!string.IsNullOrEmpty(remainderQuery))
            {
                combinedQuery = remainderQuery;
            }
            else if (!string.IsNullOrEmpty(reqQuery))
            {
                combinedQuery = reqQuery;
            }

            const int MaxRequestBodyBytes = 1024 * 1024; // 1 MB cap
            if (endpointPath.Contains("..", StringComparison.Ordinal) || endpointPath.Contains("://", StringComparison.Ordinal))
            {
                return new BadRequestObjectResult("Invalid upstream endpoint path.");
            }

            string targetUrl;
            HttpResponseMessage? response = null;

            try
            {
                switch (service.ToLowerInvariant())
                {
                    case "tmdb":
                        EnsureGetMethod(req);
                        string tmdbKey = Environment.GetEnvironmentVariable("TMDB_API_KEY") ?? "";
                        targetUrl = BuildTargetUrl("https://api.themoviedb.org/3", endpointPath, combinedQuery, "api_key", tmdbKey);
                        response = await _httpClient.GetAsync(targetUrl, req.HttpContext.RequestAborted);
                        break;

                    case "watchmode":
                        EnsureGetMethod(req);
                        string watchmodeKey = Environment.GetEnvironmentVariable("WATCHMODE_API_KEY") ?? "";
                        targetUrl = BuildTargetUrl("https://api.watchmode.com/v1", endpointPath, combinedQuery, "apiKey", watchmodeKey);
                        using (var watchmodeReq = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                        {
                            response = await _httpClient.SendAsync(watchmodeReq, req.HttpContext.RequestAborted);
                        }
                        break;

                    case "musicapi":
                        bool isPublicSearch = req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) &&
                                              endpointPath.Equals("search", StringComparison.OrdinalIgnoreCase);
                        bool isPublicIsrc = req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) &&
                                            SafeMusicApiIsrcRegex.IsMatch(endpointPath);
                        if (!isPublicSearch && !isPublicIsrc)
                        {
                            return new BadRequestObjectResult("Only MusicAPI public 'search' (POST) and 'isrc/*' (GET) endpoints are permitted.");
                        }

                        targetUrl = BuildTargetUrl("https://api.musicapi.com/public", endpointPath, combinedQuery);
                        var musicMethod = isPublicSearch ? HttpMethod.Post : HttpMethod.Get;

                        using (var musicReq = new HttpRequestMessage(musicMethod, targetUrl))
                        {
                            string musicClientId = Environment.GetEnvironmentVariable("MUSIC_CLIENT_ID")
                                                   ?? Environment.GetEnvironmentVariable("MUSIC_API_KEY")
                                                   ?? "";
                            if (string.IsNullOrWhiteSpace(musicClientId))
                            {
                                throw new InvalidOperationException("MUSIC_CLIENT_ID environment variable is not configured.");
                            }
                            musicReq.Headers.TryAddWithoutValidation("Authorization", $"Token {musicClientId}");

                            if (musicMethod == HttpMethod.Post)
                            {
                                var (tooLarge, requestBody) = await ReadBoundedBodyAsync(req, MaxRequestBodyBytes);
                                if (tooLarge)
                                {
                                    return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
                                }
                                musicReq.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
                            }

                            response = await _httpClient.SendAsync(musicReq, req.HttpContext.RequestAborted);
                        }
                        break;

                    case "gemini":
                        if (!req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase) ||
                            !SafeGeminiPathRegex.IsMatch(endpointPath))
                        {
                            return new BadRequestObjectResult("Only Gemini ':generateContent' POST endpoints are permitted.");
                        }

                        string geminiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
                        targetUrl = BuildTargetUrl("https://generativelanguage.googleapis.com", endpointPath, combinedQuery, "key", geminiKey);
                        var (geminiTooLarge, geminiBody) = await ReadBoundedBodyAsync(req, MaxRequestBodyBytes);
                        if (geminiTooLarge)
                        {
                            return new StatusCodeResult(StatusCodes.Status413PayloadTooLarge);
                        }

                        using (var postContent = new StringContent(geminiBody, Encoding.UTF8, "application/json"))
                        {
                            response = await _httpClient.PostAsync(targetUrl, postContent, req.HttpContext.RequestAborted);
                        }
                        break;

                    case "spotify":
                        EnsureGetMethod(req);
                        targetUrl = BuildTargetUrl("https://api.spotify.com/v1", endpointPath, combinedQuery);
                        response = await SendOAuthBearerGetAsync(
                            targetUrl,
                            "https://accounts.spotify.com/api/token",
                            "SPOTIFY_CLIENT_ID",
                            "SPOTIFY_CLIENT_SECRET",
                            _spotifyTokenState,
                            acceptHeader: "application/json",
                            req.HttpContext.RequestAborted);
                        break;

                    case "youtube":
                        EnsureGetMethod(req);
                        if (!endpointPath.Equals("search", StringComparison.OrdinalIgnoreCase) &&
                            !endpointPath.Equals("videos", StringComparison.OrdinalIgnoreCase))
                        {
                            return new BadRequestObjectResult("Only YouTube Data API v3 'search' and 'videos' endpoints are permitted.");
                        }

                        string youtubeKey = Environment.GetEnvironmentVariable("YOUTUBE_API_KEY") ?? "";
                        if (string.IsNullOrWhiteSpace(youtubeKey))
                        {
                            throw new MissingProxyConfigurationException("YOUTUBE_API_KEY is not configured.");
                        }

                        targetUrl = BuildTargetUrl("https://www.googleapis.com/youtube/v3", endpointPath, combinedQuery, "key", youtubeKey);
                        response = await _httpClient.GetAsync(targetUrl, req.HttpContext.RequestAborted);
                        break;

                    case "tidal":
                        EnsureGetMethod(req);
                        targetUrl = BuildTargetUrl("https://openapi.tidal.com/v2", endpointPath, combinedQuery);
                        response = await SendOAuthBearerGetAsync(
                            targetUrl,
                            "https://auth.tidal.com/v1/oauth2/token",
                            "TIDAL_CLIENT_ID",
                            "TIDAL_CLIENT_SECRET",
                            _tidalTokenState,
                            acceptHeader: "application/vnd.api+json",
                            req.HttpContext.RequestAborted);
                        break;

                    case "discogs":
                        EnsureGetMethod(req);
                        string discogsToken = Environment.GetEnvironmentVariable("DISCOGS_TOKEN") ?? "";
                        if (string.IsNullOrWhiteSpace(discogsToken))
                        {
                            throw new MissingProxyConfigurationException("DISCOGS_TOKEN is not configured.");
                        }

                        targetUrl = BuildTargetUrl("https://api.discogs.com", endpointPath, combinedQuery);
                        using (var discogsReq = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                        {
                            discogsReq.Headers.TryAddWithoutValidation("Authorization", $"Discogs token={discogsToken}");
                            discogsReq.Headers.TryAddWithoutValidation("User-Agent", LumiereProxyUserAgent);
                            response = await _httpClient.SendAsync(discogsReq, req.HttpContext.RequestAborted);
                        }
                        break;

                    case "genius":
                        EnsureGetMethod(req);
                        string geniusToken = Environment.GetEnvironmentVariable("GENIUS_ACCESS_TOKEN") ?? "";
                        if (string.IsNullOrWhiteSpace(geniusToken))
                        {
                            throw new MissingProxyConfigurationException("GENIUS_ACCESS_TOKEN is not configured.");
                        }

                        targetUrl = BuildTargetUrl("https://api.genius.com", endpointPath, combinedQuery);
                        using (var geniusReq = new HttpRequestMessage(HttpMethod.Get, targetUrl))
                        {
                            geniusReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {geniusToken}");
                            geniusReq.Headers.TryAddWithoutValidation("User-Agent", LumiereProxyUserAgent);
                            response = await _httpClient.SendAsync(geniusReq, req.HttpContext.RequestAborted);
                        }
                        break;

                    case "lumex":
                        return await LumexSignalingStore.HandleAsync(req, endpointPath, _httpClient, req.HttpContext.RequestAborted);

                    default:
                        _logger.LogWarning("Route '{Service}' not recognized.", service);
                        return new NotFoundObjectResult("Service Route Not Found");
                }

                ForwardSafeResponseHeaders(response, req.HttpContext.Response.Headers);

                var (respTooLarge, content) = await ReadBoundedResponseAsync(response, MaxResponseBodyBytes, req.HttpContext.RequestAborted);
                if (respTooLarge)
                {
                    return new StatusCodeResult(StatusCodes.Status502BadGateway);
                }

                var result = new ContentResult
                {
                    Content = content,
                    ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json",
                    StatusCode = (int)response.StatusCode
                };
                return result;
            }
            catch (MissingProxyConfigurationException ex)
            {
                _logger.LogInformation("Optional upstream configuration absent for service '{Service}': {Message}", service, ex.Message);
                return new StatusCodeResult(StatusCodes.Status412PreconditionFailed);
            }
            catch (ArgumentException ex)
            {
                return new BadRequestObjectResult(ex.Message);
            }
            catch (OperationCanceledException ex)
            {
                _logger.LogWarning(ex, "Upstream proxy request timed out or was cancelled for service '{Service}'.", service);
                return new StatusCodeResult(StatusCodes.Status504GatewayTimeout);
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Upstream HTTP transport error for service '{Service}': {ErrorMessage}", service, ex.Message);
                return new StatusCodeResult(StatusCodes.Status502BadGateway);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Proxy configuration error for service '{Service}': {ErrorMessage}", service, ex.Message);
                return new StatusCodeResult(StatusCodes.Status500InternalServerError);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled proxy error for service '{Service}': {ErrorMessage}", service, ex.Message);
                return new StatusCodeResult(StatusCodes.Status500InternalServerError);
            }
            finally
            {
                response?.Dispose();
            }
        }

        private static async Task<(bool TooLarge, string Body)> ReadBoundedBodyAsync(HttpRequest req, int maxBytes)
        {
            if (req.ContentLength.HasValue && req.ContentLength.Value > maxBytes)
            {
                return (true, string.Empty);
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int totalRead = 0;
            int read;
            while ((read = await req.Body.ReadAsync(chunk, 0, chunk.Length, req.HttpContext.RequestAborted)) > 0)
            {
                totalRead += read;
                if (totalRead > maxBytes)
                {
                    return (true, string.Empty);
                }
                buffer.Write(chunk, 0, read);
            }

            return (false, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
        }

        private static void ForwardSafeResponseHeaders(HttpResponseMessage upstream, IHeaderDictionary downstreamHeaders)
        {
            string[] safeHeaders =
            [
                "Retry-After",
                "Cache-Control",
                "ETag",
                "X-RateLimit-Limit",
                "X-RateLimit-Remaining",
                "X-RateLimit-Reset"
            ];

            foreach (var headerName in safeHeaders)
            {
                if (upstream.Headers.TryGetValues(headerName, out var values))
                {
                    downstreamHeaders[headerName] = values.ToArray();
                }
                else if (upstream.Content.Headers.TryGetValues(headerName, out var contentValues))
                {
                    downstreamHeaders[headerName] = contentValues.ToArray();
                }
            }
        }

        private static string BuildTargetUrl(string baseEndpoint, string path, string combinedQuery, string? authParamName = null, string? authParamValue = null)
        {
            var urlBuilder = new StringBuilder();
            urlBuilder.Append(baseEndpoint.TrimEnd('/'));
            urlBuilder.Append('/');
            urlBuilder.Append(path.TrimStart('/'));

            var queryParts = new List<string>();
            if (!string.IsNullOrEmpty(combinedQuery))
            {
                foreach (var pair in combinedQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    string keyName = eq >= 0 ? pair[..eq] : pair;
                    if (string.Equals(keyName, "api_key", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(keyName, "apiKey", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(keyName, "key", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(authParamName) && string.Equals(keyName, authParamName, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    queryParts.Add(pair);
                }
            }
            if (!string.IsNullOrEmpty(authParamName) && !string.IsNullOrEmpty(authParamValue))
            {
                queryParts.Add($"{authParamName}={Uri.EscapeDataString(authParamValue)}");
            }

            if (queryParts.Count > 0)
            {
                urlBuilder.Append('?');
                urlBuilder.Append(string.Join("&", queryParts));
            }

            return urlBuilder.ToString();
        }

        private static string? _cachedMusicJwt;
        private static DateTimeOffset _musicJwtExpiry = DateTimeOffset.MinValue;
        private static readonly object _jwtLock = new();

        private string GenerateMusicApiJwt()
        {
            lock (_jwtLock)
            {
                if (!string.IsNullOrEmpty(_cachedMusicJwt) && DateTimeOffset.UtcNow < _musicJwtExpiry)
                {
                    return _cachedMusicJwt;
                }

                string clientId = Environment.GetEnvironmentVariable("MUSIC_CLIENT_ID") ?? "";
                string keyId = Environment.GetEnvironmentVariable("MUSIC_KEY_ID") ?? "";
                string privateKeyPem = (Environment.GetEnvironmentVariable("MUSIC_PRIVATE_KEY_PEM") ?? "")
                    .Replace("\\n", "\n")
                    .Replace("\\r", "");

                if (string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(privateKeyPem))
                {
                    throw new InvalidOperationException("MusicAPI environment variables (MUSIC_CLIENT_ID, MUSIC_KEY_ID, MUSIC_PRIVATE_KEY_PEM) are not fully configured in the environment settings.");
                }

                using var ecdsa = System.Security.Cryptography.ECDsa.Create();
                ecdsa.ImportFromPem(privateKeyPem);

                var header = new { typ = "JWT", alg = "ES256", kid = keyId };
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var payload = new
                {
                    iss = clientId,
                    iat = now,
                    exp = now + 3600 // 1 hour expiration
                };

                string headerJson = System.Text.Json.JsonSerializer.Serialize(header);
                string payloadJson = System.Text.Json.JsonSerializer.Serialize(payload);

                string headerBase64 = Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(headerJson));
                string payloadBase64 = Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(payloadJson));

                string stringToSign = $"{headerBase64}.{payloadBase64}";
                byte[] signatureBytes = ecdsa.SignData(
                    System.Text.Encoding.UTF8.GetBytes(stringToSign),
                    System.Security.Cryptography.HashAlgorithmName.SHA256,
                    System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                string signatureBase64 = Base64UrlEncode(signatureBytes);

                string jwt = $"{stringToSign}.{signatureBase64}";
                _cachedMusicJwt = jwt;
                _musicJwtExpiry = DateTimeOffset.UtcNow.AddMinutes(50); // Refresh 10 mins before expiry
                return jwt;
            }
        }

        private static void InvalidateMusicApiJwtCache()
        {
            lock (_jwtLock)
            {
                _cachedMusicJwt = null;
                _musicJwtExpiry = DateTimeOffset.MinValue;
            }
        }

        private static string Base64UrlEncode(byte[] input)
        {
            return Convert.ToBase64String(input)
                .Replace("=", "")
                .Replace("+", "-")
                .Replace("/", "_");
        }

        private static string TruncateForLog(string value) =>
            value.Length <= 120 ? value : value[..120] + "...";

        private static bool TryConsumeRateLimit(HttpRequest req, string service, string remainder)
        {
            string svc = service.ToLowerInvariant();
            string bucketGroup = svc;
            int maxPerMinute = 180;
            if (svc == "gemini")
            {
                maxPerMinute = 20;
            }
            else if (svc == "lumex")
            {
                if (remainder.StartsWith("pair", StringComparison.OrdinalIgnoreCase))
                {
                    bucketGroup = "lumex_pair";
                    maxPerMinute = 20;
                }
                else if (remainder.StartsWith("ice-servers", StringComparison.OrdinalIgnoreCase))
                {
                    bucketGroup = "lumex_ice";
                    maxPerMinute = 30;
                }
                else
                {
                    bucketGroup = "lumex_signal";
                    maxPerMinute = 180;
                }
            }

            string clientIp = req.Headers.TryGetValue("X-Forwarded-For", out var xff) && !string.IsNullOrWhiteSpace(xff)
                ? xff.ToString().Split(',')[0].Trim()
                : (req.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            string key = $"{bucketGroup}|{clientIp}";
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (_rateBuckets.Count > MaxTrackedRateLimitClients)
            {
                foreach (var kvp in _rateBuckets)
                {
                    if ((now - kvp.Value.WindowStartUtc) > TimeSpan.FromMinutes(2))
                    {
                        _rateBuckets.TryRemove(kvp.Key, out _);
                    }
                }
            }

            var bucket = _rateBuckets.GetOrAdd(key, _ => new RateLimitBucket { WindowStartUtc = now });
            lock (bucket.Sync)
            {
                if ((now - bucket.WindowStartUtc) >= TimeSpan.FromMinutes(1))
                {
                    bucket.WindowStartUtc = now;
                    bucket.Count = 0;
                }

                bucket.Count++;
                return bucket.Count <= maxPerMinute;
            }
        }

        private static async Task<(bool TooLarge, string Content)> ReadBoundedResponseAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
        {
            if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > maxBytes)
            {
                return (true, string.Empty);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            byte[] buf = new byte[8192];
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    return (true, string.Empty);
                }

                ms.Write(buf, 0, read);
            }

            return (false, Encoding.UTF8.GetString(ms.ToArray()));
        }

        private static void EnsureGetMethod(HttpRequest req)
        {
            if (!req.Method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Only HTTP GET requests are permitted on this route.");
            }
        }

        private async Task<HttpResponseMessage> SendOAuthBearerGetAsync(
            string targetUrl,
            string tokenEndpoint,
            string clientIdEnvName,
            string clientSecretEnvName,
            OAuthTokenState tokenState,
            string acceptHeader,
            CancellationToken cancellationToken)
        {
            string token = await GetClientCredentialsTokenAsync(
                tokenEndpoint,
                clientIdEnvName,
                clientSecretEnvName,
                tokenState,
                forceRefresh: false,
                cancellationToken);

            HttpResponseMessage resp = await ExecuteBearerGetAsync(targetUrl, token, acceptHeader, cancellationToken);
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                resp.Dispose();
                token = await GetClientCredentialsTokenAsync(
                    tokenEndpoint,
                    clientIdEnvName,
                    clientSecretEnvName,
                    tokenState,
                    forceRefresh: true,
                    cancellationToken);
                resp = await ExecuteBearerGetAsync(targetUrl, token, acceptHeader, cancellationToken);
            }

            return resp;
        }

        private async Task<HttpResponseMessage> ExecuteBearerGetAsync(
            string targetUrl,
            string token,
            string acceptHeader,
            CancellationToken cancellationToken)
        {
            using var upstreamReq = new HttpRequestMessage(HttpMethod.Get, targetUrl);
            upstreamReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            upstreamReq.Headers.TryAddWithoutValidation("Accept", acceptHeader);
            upstreamReq.Headers.TryAddWithoutValidation("User-Agent", LumiereProxyUserAgent);
            return await _httpClient.SendAsync(upstreamReq, cancellationToken);
        }

        private async Task<string> GetClientCredentialsTokenAsync(
            string tokenEndpoint,
            string clientIdEnvName,
            string clientSecretEnvName,
            OAuthTokenState state,
            bool forceRefresh,
            CancellationToken cancellationToken)
        {
            string clientId = Environment.GetEnvironmentVariable(clientIdEnvName) ?? "";
            string clientSecret = Environment.GetEnvironmentVariable(clientSecretEnvName) ?? "";
            if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                throw new MissingProxyConfigurationException($"{clientIdEnvName}/{clientSecretEnvName} environment variables are not configured.");
            }

            await state.Lock.WaitAsync(cancellationToken);
            try
            {
                if (!forceRefresh && !string.IsNullOrEmpty(state.Token) && DateTimeOffset.UtcNow < state.ExpiresAt)
                {
                    return state.Token;
                }

                string encodedCreds = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
                using var tokenReq = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint);
                tokenReq.Headers.Authorization = new AuthenticationHeaderValue("Basic", encodedCreds);
                tokenReq.Headers.TryAddWithoutValidation("User-Agent", LumiereProxyUserAgent);
                tokenReq.Content = new StringContent("grant_type=client_credentials", Encoding.UTF8, "application/x-www-form-urlencoded");

                using var tokenResp = await _httpClient.SendAsync(tokenReq, cancellationToken);
                if (!tokenResp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException($"OAuth token request to {tokenEndpoint} returned {(int)tokenResp.StatusCode}.");
                }

                string body = await tokenResp.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(body);
                string? accessToken = doc.RootElement.TryGetProperty("access_token", out var atEl) ? atEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(accessToken))
                {
                    throw new InvalidOperationException($"OAuth token response from {tokenEndpoint} omitted access_token.");
                }

                int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var expEl) && expEl.TryGetInt32(out int sec)
                    ? Math.Max(120, sec)
                    : 3600;

                state.Token = accessToken;
                state.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(expiresIn - 60);
                return accessToken;
            }
            finally
            {
                state.Lock.Release();
            }
        }
    }
}
