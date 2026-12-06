using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Lumiere.Application.Streaming.Ports;

namespace Lumiere.Infrastructure.Streaming.Transport;

/// <summary>
/// Thread-safe token bucket limiter enforcing the Host's configured upload bitrate cap.
/// </summary>
public sealed class TokenBucketRateLimiter : IBandwidthLimiter
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _bytesPerSecond;
    private double _availableTokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public void SetLimitBitsPerSecond(long bitsPerSecond)
    {
        long bytesPerSec = bitsPerSecond <= 0 ? 0 : Math.Max(64 * 1024, bitsPerSecond / 8);
        Interlocked.Exchange(ref _bytesPerSecond, bytesPerSec);
    }

    public async ValueTask WaitForBudgetAsync(int byteCount, CancellationToken ct)
    {
        long limit = Interlocked.Read(ref _bytesPerSecond);
        if (limit <= 0 || byteCount <= 0)
        {
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            limit = Interlocked.Read(ref _bytesPerSecond);
            if (limit <= 0)
            {
                return;
            }

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                long now = Stopwatch.GetTimestamp();
                double elapsedSec = (double)(now - _lastTimestamp) / Stopwatch.Frequency;
                _lastTimestamp = now;

                double maxBurst = Math.Max(limit * 0.5, 512 * 1024);
                _availableTokens = Math.Min(maxBurst, _availableTokens + (elapsedSec * limit));

                if (_availableTokens >= byteCount)
                {
                    _availableTokens -= byteCount;
                    return;
                }

                double deficit = byteCount - _availableTokens;
                int waitMs = Math.Clamp((int)Math.Ceiling((deficit / limit) * 1000.0), 5, 250);
                await Task.Delay(waitMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
