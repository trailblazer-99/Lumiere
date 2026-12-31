using LumiereMediaPlayer.Helpers;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Services
{
    public static class HttpHelper
    {
        private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(16);
        private static readonly TimeSpan DefaultNegativeCacheTtl = TimeSpan.FromMinutes(2);
        private const int MaxCacheEntries = 512;

        private sealed record CacheEntry(string Value, DateTime ExpiresUtc, bool IsNegative);

        private static readonly HttpClient _defaultHttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
        private static HttpClient? _testHttpClient;

        internal static void SetHttpClientForTesting(HttpClient? client)
        {
            _testHttpClient = client;
        }

        private static HttpClient ActiveHttpClient => _testHttpClient ?? _defaultHttpClient;
        private static readonly object _cacheLock = new();
        private static readonly Dictionary<string, CacheEntry> _responseCache = new(StringComparer.Ordinal);
        private static readonly LinkedList<string> _cacheOrder = new();
        private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlightGets = new(StringComparer.Ordinal);
        private static long _lastRateLimitUtcTicks;

        /// <summary>
        /// Indicates whether the proxy recently reported a 429 rate limit (within 30 seconds).
        /// </summary>
        public static bool IsRateLimited =>
            (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastRateLimitUtcTicks)) < TimeSpan.FromSeconds(30).Ticks;

        /// <summary>
        /// Clears the in-memory HTTP response cache and rate-limit window (primarily for testing/refresh).
        /// </summary>
        private static readonly IDisposable _trimToken = Helpers.MemoryTrimHelper.RegisterTrimAction(
            "HttpHelper.ResponseCache",
            tier =>
            {
                if (tier >= Helpers.MemoryTrimTier.Deep) ClearCache();
            });

        public static void ClearCache()
        {
            lock (_cacheLock)
            {
                _responseCache.Clear();
                _cacheOrder.Clear();
            }
            Interlocked.Exchange(ref _lastRateLimitUtcTicks, 0);
        }

        /// <summary>
        /// Sends a GET request through LumiereProxy with optional TTL caching and automatic in-flight deduplication.
        /// </summary>
        public static Task<string> GetStringAsync(
            string servicePath,
            string directUrl,
            CancellationToken cancellationToken = default)
        {
            return GetStringAsync(servicePath, directUrl, cancellationToken, cacheTtl: null, negativeCacheTtl: null);
        }

        /// <summary>
        /// Sends a GET request through LumiereProxy with explicit positive/negative cache lifetimes and request coalescing.
        /// </summary>
        public static async Task<string> GetStringAsync(
            string servicePath,
            string directUrl,
            CancellationToken cancellationToken,
            TimeSpan? cacheTtl,
            TimeSpan? negativeCacheTtl = null)
        {
            if (cancellationToken.IsCancellationRequested) return string.Empty;

            string cacheKey = $"GET:{servicePath}";
            if (TryGetCached(cacheKey, out var cached))
            {
                return cached;
            }

            if (IsRateLimited)
            {
                System.Diagnostics.Debug.WriteLine($"[HttpHelper] Skipping GET due to active rate-limit window: {servicePath}");
                return string.Empty;
            }

            var lazyTask = _inFlightGets.GetOrAdd(cacheKey, _ => new Lazy<Task<string>>(() =>
                ExecuteProxyRequestAsync(
                    HttpMethod.Get,
                    servicePath,
                    jsonBody: null,
                    cacheKey: cacheKey,
                    cacheTtl: cacheTtl,
                    negativeCacheTtl: negativeCacheTtl ?? (cacheTtl.HasValue ? DefaultNegativeCacheTtl : null),
                    timeout: DefaultRequestTimeout,
                    CancellationToken.None),
                LazyThreadSafetyMode.ExecutionAndPublication));

            try
            {
                return await lazyTask.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return string.Empty;
            }
            finally
            {
                if (lazyTask.IsValueCreated && lazyTask.Value.IsCompleted)
                {
                    _inFlightGets.TryRemove(new KeyValuePair<string, Lazy<Task<string>>>(cacheKey, lazyTask));
                }
            }
        }

        /// <summary>
        /// Sends a POST JSON request through LumiereProxy with retry/rate-limit handling and optional response caching.
        /// </summary>
        public static Task<string> PostStringAsync(
            string servicePath,
            string jsonBody,
            string directUrl = "",
            CancellationToken cancellationToken = default,
            TimeSpan? cacheTtl = null)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromResult(string.Empty);

            string cacheKey = cacheTtl.HasValue ? BuildPostCacheKey(servicePath, jsonBody) : string.Empty;
            if (!string.IsNullOrEmpty(cacheKey) && TryGetCached(cacheKey, out var cached))
            {
                return Task.FromResult(cached);
            }

            if (IsRateLimited)
            {
                System.Diagnostics.Debug.WriteLine($"[HttpHelper] Skipping POST due to active rate-limit window: {servicePath}");
                return Task.FromResult(string.Empty);
            }

            return ExecuteProxyRequestAsync(
                HttpMethod.Post,
                servicePath,
                jsonBody,
                cacheKey,
                cacheTtl,
                negativeCacheTtl: null,
                DefaultRequestTimeout,
                cancellationToken);
        }

        private static async Task<string> ExecuteProxyRequestAsync(
            HttpMethod method,
            string servicePath,
            string? jsonBody,
            string cacheKey,
            TimeSpan? cacheTtl,
            TimeSpan? negativeCacheTtl,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            var config = ConfigService.Config;
            if (!config.UseProxy || string.IsNullOrEmpty(config.ProxyBaseUrl))
            {
                throw new InvalidOperationException("Azure Proxy is not configured or disabled. Direct calls are not permitted.");
            }

            string proxyUrl = config.ProxyBaseUrl.TrimEnd('/') + "/" + servicePath.TrimStart('/');
            const int maxRetries = 3;
            int delayMs = 1000;

            for (int i = 0; i < maxRetries; i++)
            {
                if (cancellationToken.IsCancellationRequested) return string.Empty;

                try
                {
                    using var request = new HttpRequestMessage(method, proxyUrl);
                    request.Headers.Add("X-Lumiere-App-Token", config.ProxyAppToken);
                    if (method == HttpMethod.Post)
                    {
                        request.Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json");
                    }

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(timeout);

                    using var response = await ActiveHttpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        string payload = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                        if (cacheTtl.HasValue && !string.IsNullOrEmpty(cacheKey))
                        {
                            SetCached(cacheKey, payload, cacheTtl.Value, isNegative: false);
                        }
                        return payload;
                    }

                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound ||
                        response.StatusCode == System.Net.HttpStatusCode.PreconditionFailed ||
                        response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        if (negativeCacheTtl.HasValue && !string.IsNullOrEmpty(cacheKey))
                        {
                            SetCached(cacheKey, string.Empty, negativeCacheTtl.Value, isNegative: true);
                        }
                        return string.Empty;
                    }

                    if (response.StatusCode == (System.Net.HttpStatusCode)429)
                    {
                        Interlocked.Exchange(ref _lastRateLimitUtcTicks, DateTime.UtcNow.Ticks);
                        if (i < maxRetries - 1 && !cancellationToken.IsCancellationRequested)
                        {
                            int waitMs = ParseRetryAfterMs(response, delayMs);
                            await Task.Delay(waitMs, cancellationToken).ConfigureAwait(false);
                            delayMs = Math.Min(delayMs * 2, 15000);
                            continue;
                        }

                        System.Diagnostics.Debug.WriteLine($"[HttpHelper] Proxy rate limit (429) reached for {servicePath}");
                        return string.Empty;
                    }

                    // Permanent client errors (4xx excluding 429)
                    if ((int)response.StatusCode >= 400 && (int)response.StatusCode < 500)
                    {
                        System.Diagnostics.Debug.WriteLine($"[HttpHelper] Client error {(int)response.StatusCode} for {servicePath}");
                        return string.Empty;
                    }

                    // 5xx server/gateway errors: retry with backoff
                    if (i < maxRetries - 1 && !cancellationToken.IsCancellationRequested)
                    {
                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                        delayMs *= 2;
                        continue;
                    }

                    return string.Empty;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return string.Empty;
                }
                catch (Exception ex) when ((ex is HttpRequestException || ex is TaskCanceledException) && i < maxRetries - 1 && !cancellationToken.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine($"[HttpHelper] Transient proxy error on attempt {i + 1} for {servicePath}: {ex.Message}. Retrying...");
                    try
                    {
                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return string.Empty;
                    }
                    delayMs *= 2;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[HttpHelper] Request exception for {servicePath}: {ex.Message}");
                    return string.Empty;
                }
            }

            return string.Empty;
        }

        internal static int ParseRetryAfterMs(HttpResponseMessage response, int fallbackMs)
        {
            try
            {
                var retryAfter = response.Headers.RetryAfter;
                if (retryAfter != null)
                {
                    if (retryAfter.Delta.HasValue)
                    {
                        return (int)Math.Clamp(retryAfter.Delta.Value.TotalMilliseconds, 500, 15000);
                    }
                    if (retryAfter.Date.HasValue)
                    {
                        var deltaMs = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
                        if (deltaMs > 0)
                        {
                            return (int)Math.Clamp(deltaMs, 500, 15000);
                        }
                    }
                }
            }
            catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }

            return fallbackMs;
        }

        private static string BuildPostCacheKey(string servicePath, string jsonBody)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(jsonBody ?? string.Empty));
            return $"POST:{servicePath}:{Convert.ToHexString(hash)}";
        }

        private static bool TryGetCached(string key, out string value)
        {
            lock (_cacheLock)
            {
                if (_responseCache.TryGetValue(key, out var entry))
                {
                    if (DateTime.UtcNow <= entry.ExpiresUtc)
                    {
                        _cacheOrder.Remove(key);
                        _cacheOrder.AddFirst(key);
                        value = entry.Value;
                        return true;
                    }

                    _responseCache.Remove(key);
                    _cacheOrder.Remove(key);
                }
            }

            value = string.Empty;
            return false;
        }

        private static void SetCached(string key, string value, TimeSpan ttl, bool isNegative)
        {
            if (ttl <= TimeSpan.Zero) return;

            lock (_cacheLock)
            {
                _ = _trimToken;
                if (_responseCache.ContainsKey(key))
                {
                    _cacheOrder.Remove(key);
                }
                else if (_responseCache.Count >= MaxCacheEntries)
                {
                    var oldest = _cacheOrder.Last?.Value;
                    if (oldest != null)
                    {
                        _cacheOrder.RemoveLast();
                        _responseCache.Remove(oldest);
                    }
                }

                _cacheOrder.AddFirst(key);
                _responseCache[key] = new CacheEntry(value, DateTime.UtcNow + ttl, isNegative);
            }
        }
    }
}
