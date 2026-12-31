using System;
using System.Threading;
using LumiereMediaPlayer.Services;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Lightweight, UI-independent single-shot debounce scheduler.
/// Uses <see cref="System.Threading.Timer"/> internally and optionally marshals callbacks onto
/// an <see cref="IUiDispatcherQueue"/>, eliminating WinUI <c>DispatcherTimer</c> dependencies
/// from ViewModels and making debounce behavior deterministic in unit tests.
/// </summary>
public sealed class DebounceScheduler : IDisposable
{
    private readonly TimeSpan _interval;
    private readonly Action _callback;
    private readonly IUiDispatcherQueue? _dispatcher;
    private readonly Timer _timer;
    private int _disposed;

    public DebounceScheduler(TimeSpan interval, Action callback, IUiDispatcherQueue? dispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _interval = interval < TimeSpan.Zero ? TimeSpan.Zero : interval;
        _callback = callback;
        _dispatcher = dispatcher;
        _timer = new Timer(OnTimerTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Schedule()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _timer.Change(_interval, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Disposed concurrently during shutdown.
        }
    }

    public void Cancel()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Disposed concurrently during shutdown.
        }
    }

    private void OnTimerTick(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_dispatcher != null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    _callback();
                }
            });
            return;
        }

        _callback();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _timer.Dispose();
    }
}
