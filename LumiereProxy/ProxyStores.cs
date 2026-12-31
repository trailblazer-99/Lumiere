using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace Lumiere.Proxy;

/// <summary>
/// Pluggable rate-limiter seam for <see cref="ApiProxyFunction"/>.
/// Defaults to <see cref="InMemoryRateLimiter"/> for single-instance hosting and can be swapped
/// for an Azure Table Storage or Redis implementation when scaling across multiple instances.
/// </summary>
public interface IRateLimiter
{
    string ProviderName { get; }

    bool TryConsume(string bucketGroup, string clientIp, int maxPerMinute);
}

/// <summary>
/// Thread-safe fixed-window per-IP rate limiter for single-instance Azure Functions hosts.
/// </summary>
public sealed class InMemoryRateLimiter : IRateLimiter
{
    private const int MaxTrackedClients = 4096;
    private readonly ConcurrentDictionary<string, RateLimitBucket> _buckets = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _utcNow;

    private sealed class RateLimitBucket
    {
        public readonly object Sync = new();
        public DateTimeOffset WindowStartUtc;
        public int Count;
    }

    public InMemoryRateLimiter() : this(() => DateTimeOffset.UtcNow)
    {
    }

    public InMemoryRateLimiter(Func<DateTimeOffset> utcNow)
    {
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
    }

    public string ProviderName => "in-memory";

    public bool TryConsume(string bucketGroup, string clientIp, int maxPerMinute)
    {
        string key = $"{bucketGroup}|{clientIp}";
        DateTimeOffset now = _utcNow();

        if (_buckets.Count > MaxTrackedClients)
        {
            foreach (var kvp in _buckets)
            {
                if ((now - kvp.Value.WindowStartUtc) > TimeSpan.FromMinutes(2))
                {
                    _buckets.TryRemove(kvp.Key, out _);
                }
            }
        }

        var bucket = _buckets.GetOrAdd(key, _ => new RateLimitBucket { WindowStartUtc = now });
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
}

/// <summary>
/// Pluggable OAuth token cache seam for <see cref="ApiProxyFunction"/>.
/// Defaults to <see cref="InMemoryOAuthTokenStore"/> and can be swapped for a distributed
/// cache when scaling across multiple Function App instances.
/// </summary>
public interface IOAuthTokenStore
{
    string ProviderName { get; }

    Task<string> GetOrAcquireAsync(
        string providerKey,
        bool forceRefresh,
        Func<CancellationToken, Task<(string AccessToken, DateTimeOffset ExpiresAtUtc)>> acquireAsync,
        CancellationToken cancellationToken);
}

/// <summary>
/// Thread-safe per-provider in-memory OAuth token cache with per-key async locking.
/// </summary>
public sealed class InMemoryOAuthTokenStore : IOAuthTokenStore
{
    private readonly ConcurrentDictionary<string, TokenEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _utcNow;

    private sealed class TokenEntry
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        public string? Token;
        public DateTimeOffset ExpiresAtUtc = DateTimeOffset.MinValue;
    }

    public InMemoryOAuthTokenStore() : this(() => DateTimeOffset.UtcNow)
    {
    }

    public InMemoryOAuthTokenStore(Func<DateTimeOffset> utcNow)
    {
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
    }

    public string ProviderName => "in-memory";

    public async Task<string> GetOrAcquireAsync(
        string providerKey,
        bool forceRefresh,
        Func<CancellationToken, Task<(string AccessToken, DateTimeOffset ExpiresAtUtc)>> acquireAsync,
        CancellationToken cancellationToken)
    {
        var entry = _entries.GetOrAdd(providerKey, _ => new TokenEntry());
        await entry.Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && !string.IsNullOrEmpty(entry.Token) && _utcNow() < entry.ExpiresAtUtc)
            {
                return entry.Token;
            }

            var (accessToken, expiresAtUtc) = await acquireAsync(cancellationToken).ConfigureAwait(false);
            entry.Token = accessToken;
            entry.ExpiresAtUtc = expiresAtUtc;
            return accessToken;
        }
        finally
        {
            entry.Lock.Release();
        }
    }
}
