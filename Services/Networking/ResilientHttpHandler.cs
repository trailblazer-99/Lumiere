using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LumiereMediaPlayer.Services.Networking;

/// <summary>
/// Bounded retry (exponential backoff + jitter, honoring <c>Retry-After</c>) and per-host
/// circuit breaker for idempotent outbound HTTP requests (<c>GET</c>/<c>HEAD</c>/<c>OPTIONS</c>).
/// </summary>
public sealed class ResilientHttpHandler : DelegatingHandler
{
    private readonly int _maxRetries;
    private readonly TimeSpan _baseDelay;
    private readonly TimeSpan _maxRetryAfter;
    private readonly int _circuitFailureThreshold;
    private readonly TimeSpan _circuitOpenDuration;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<double> _jitterUnit;
    private readonly ILogger? _logger;

    private readonly ConcurrentDictionary<string, CircuitState> _circuits = new(StringComparer.OrdinalIgnoreCase);

    private sealed class CircuitState
    {
        public readonly object Sync = new();
        public int ConsecutiveFailures;
        public DateTimeOffset OpenUntilUtc = DateTimeOffset.MinValue;
        public bool HalfOpenProbeInFlight;
    }

    public ResilientHttpHandler(
        int maxRetries = 2,
        TimeSpan? baseDelay = null,
        TimeSpan? maxRetryAfter = null,
        int circuitFailureThreshold = 5,
        TimeSpan? circuitOpenDuration = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<double>? jitterUnit = null,
        ILogger? logger = null)
    {
        _maxRetries = Math.Max(0, maxRetries);
        _baseDelay = baseDelay ?? TimeSpan.FromMilliseconds(250);
        _maxRetryAfter = maxRetryAfter ?? TimeSpan.FromSeconds(10);
        _circuitFailureThreshold = Math.Max(1, circuitFailureThreshold);
        _circuitOpenDuration = circuitOpenDuration ?? TimeSpan.FromSeconds(30);
        _delayAsync = delayAsync ?? Task.Delay;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _jitterUnit = jitterUnit ?? (() => Random.Shared.NextDouble());
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string host = request.RequestUri?.Host ?? string.Empty;
        bool hasCircuit = !string.IsNullOrEmpty(host);
        bool isHalfOpenProbe = false;

        if (hasCircuit && !TryAcquireCircuit(host, out isHalfOpenProbe, out DateTimeOffset openUntilUtc))
        {
            throw new HttpRequestException(
                $"Circuit breaker is open for host '{host}' until {openUntilUtc:O}.",
                inner: null,
                statusCode: HttpStatusCode.ServiceUnavailable);
        }

        bool canRetry = IsIdempotentMethod(request.Method) && request.Content == null;
        int maxAttempts = canRetry ? _maxRetries + 1 : 1;

        try
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                HttpResponseMessage? response = null;
                try
                {
                    response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    ReleaseHalfOpenIfNeeded(host, isHalfOpenProbe);
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    bool isLastAttempt = attempt + 1 >= maxAttempts;
                    if (!isLastAttempt)
                    {
                        TimeSpan delay = ComputeBackoffDelay(attempt, retryAfterHeader: null);
                        _logger?.LogWarning("Transient HTTP failure for {Host} (attempt {Attempt}/{Max}): {Error}. Retrying in {DelayMs}ms.",
                            host, attempt + 1, maxAttempts, ex.Message, (int)delay.TotalMilliseconds);
                        await _delayAsync(delay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (hasCircuit)
                    {
                        RecordFailure(host, isHalfOpenProbe);
                    }
                    throw;
                }

                if (IsTransientStatusCode(response.StatusCode))
                {
                    bool isLastAttempt = attempt + 1 >= maxAttempts;
                    if (!isLastAttempt)
                    {
                        TimeSpan delay = ComputeBackoffDelay(attempt, response.Headers.RetryAfter);
                        _logger?.LogWarning("Transient HTTP {StatusCode} from {Host} (attempt {Attempt}/{Max}). Retrying in {DelayMs}ms.",
                            (int)response.StatusCode, host, attempt + 1, maxAttempts, (int)delay.TotalMilliseconds);
                        response.Dispose();
                        await _delayAsync(delay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    if (hasCircuit && IsServerFaultStatus(response.StatusCode))
                    {
                        RecordFailure(host, isHalfOpenProbe);
                    }
                    else
                    {
                        ReleaseHalfOpenIfNeeded(host, isHalfOpenProbe);
                    }

                    return response;
                }

                if (hasCircuit)
                {
                    RecordSuccess(host);
                }
                return response;
            }
        }
        catch
        {
            ReleaseHalfOpenIfNeeded(host, isHalfOpenProbe);
            throw;
        }

        throw new InvalidOperationException("Unreachable HTTP retry state.");
    }

    private bool TryAcquireCircuit(string host, out bool isHalfOpenProbe, out DateTimeOffset openUntilUtc)
    {
        isHalfOpenProbe = false;
        openUntilUtc = DateTimeOffset.MinValue;

        if (!_circuits.TryGetValue(host, out var state))
        {
            return true;
        }

        DateTimeOffset now = _utcNow();
        lock (state.Sync)
        {
            if (state.OpenUntilUtc <= now)
            {
                if (state.OpenUntilUtc == DateTimeOffset.MinValue)
                {
                    return true;
                }

                if (state.HalfOpenProbeInFlight)
                {
                    openUntilUtc = now.AddSeconds(1);
                    return false;
                }

                state.HalfOpenProbeInFlight = true;
                isHalfOpenProbe = true;
                return true;
            }

            openUntilUtc = state.OpenUntilUtc;
            return false;
        }
    }

    private void RecordSuccess(string host)
    {
        if (!_circuits.TryGetValue(host, out var state))
        {
            return;
        }

        lock (state.Sync)
        {
            state.ConsecutiveFailures = 0;
            state.OpenUntilUtc = DateTimeOffset.MinValue;
            state.HalfOpenProbeInFlight = false;
        }
    }

    private void RecordFailure(string host, bool isHalfOpenProbe)
    {
        var state = _circuits.GetOrAdd(host, static _ => new CircuitState());
        DateTimeOffset now = _utcNow();
        bool justOpened = false;

        lock (state.Sync)
        {
            state.HalfOpenProbeInFlight = false;
            state.ConsecutiveFailures++;
            if (isHalfOpenProbe || state.ConsecutiveFailures >= _circuitFailureThreshold)
            {
                state.OpenUntilUtc = now.Add(_circuitOpenDuration);
                justOpened = true;
            }
        }

        if (justOpened)
        {
            _logger?.LogWarning("Circuit breaker opened for host {Host} for {Seconds}s after repeated transient failures.",
                host, (int)_circuitOpenDuration.TotalSeconds);
        }
    }

    private void ReleaseHalfOpenIfNeeded(string host, bool isHalfOpenProbe)
    {
        if (!isHalfOpenProbe || string.IsNullOrEmpty(host))
        {
            return;
        }

        if (_circuits.TryGetValue(host, out var state))
        {
            lock (state.Sync)
            {
                state.HalfOpenProbeInFlight = false;
            }
        }
    }

    private TimeSpan ComputeBackoffDelay(int attempt, System.Net.Http.Headers.RetryConditionHeaderValue? retryAfterHeader)
    {
        if (retryAfterHeader != null)
        {
            if (retryAfterHeader.Delta is { } delta && delta > TimeSpan.Zero)
            {
                return delta <= _maxRetryAfter ? delta : _maxRetryAfter;
            }
            if (retryAfterHeader.Date is { } date)
            {
                TimeSpan diff = date - _utcNow();
                if (diff > TimeSpan.Zero)
                {
                    return diff <= _maxRetryAfter ? diff : _maxRetryAfter;
                }
            }
        }

        double factor = Math.Pow(2.0, attempt);
        double jitter = 0.75 + (Math.Clamp(_jitterUnit(), 0.0, 1.0) * 0.5);
        double ms = _baseDelay.TotalMilliseconds * factor * jitter;
        return TimeSpan.FromMilliseconds(Math.Min(ms, _maxRetryAfter.TotalMilliseconds));
    }

    private static bool IsIdempotentMethod(HttpMethod method)
        => method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options;

    private static bool IsTransientStatusCode(HttpStatusCode code)
        => code is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static bool IsServerFaultStatus(HttpStatusCode code)
        => code is HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
}
