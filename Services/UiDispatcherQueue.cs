using LumiereMediaPlayer.Helpers;
using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Production implementation of <see cref="IUiDispatcherQueue"/> wrapping WinUI 3's <see cref="DispatcherQueue"/>
/// with graceful headless fallback for unit test runners.
/// </summary>
public sealed class UiDispatcherQueue : IUiDispatcherQueue
{
    private DispatcherQueue? _queue;

    public UiDispatcherQueue() : this(null)
    {
    }

    public UiDispatcherQueue(DispatcherQueue? queue)
    {
        _queue = queue ?? GetCurrentDispatcherQueueSafe();
    }

    public void Initialize(DispatcherQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public bool HasThreadAccess => ResolveQueue()?.HasThreadAccess ?? true;

    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var q = ResolveQueue();
        if (q != null)
        {
            return q.TryEnqueue(() => ExecuteSafe(action));
        }

        // Headless test runner fallback
        Task.Run(action);
        return true;
    }

    private static void ExecuteSafe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not AccessViolationException)
        {
            System.Diagnostics.Debug.WriteLine($"[UiDispatcherQueue] Unhandled callback error: {ex}");
            try { App.LogCrash("UiDispatcherQueue", ex.Message, ex.ToString()); } catch (Exception swEx) { ExceptionTelemetry.LogSwallowed(swEx); }
        }
    }

    public Task EnqueueAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var q = ResolveQueue();
        if (q == null || q.HasThreadAccess)
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        var tcs = new TaskCompletionSource();
        bool enqueued = q.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (!enqueued)
        {
            tcs.SetException(new InvalidOperationException("Failed to enqueue action to DispatcherQueue."));
        }

        return tcs.Task;
    }

    public Task<T> EnqueueAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);

        var q = ResolveQueue();
        if (q == null || q.HasThreadAccess)
        {
            try
            {
                return Task.FromResult(func());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        var tcs = new TaskCompletionSource<T>();
        bool enqueued = q.TryEnqueue(() =>
        {
            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (!enqueued)
        {
            tcs.SetException(new InvalidOperationException("Failed to enqueue function to DispatcherQueue."));
        }

        return tcs.Task;
    }

    public Task<T> EnqueueAsync<T>(Func<Task<T>> asyncFunc)
    {
        ArgumentNullException.ThrowIfNull(asyncFunc);

        var q = ResolveQueue();
        if (q == null || q.HasThreadAccess)
        {
            return asyncFunc();
        }

        var tcs = new TaskCompletionSource<T>();
        bool enqueued = q.TryEnqueue(async () =>
        {
            try
            {
                var result = await asyncFunc().ConfigureAwait(false);
                tcs.SetResult(result);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (!enqueued)
        {
            tcs.SetException(new InvalidOperationException("Failed to enqueue async function to DispatcherQueue."));
        }

        return tcs.Task;
    }

    private DispatcherQueue? ResolveQueue() =>
        _queue ?? App.MainDispatcher ?? GetCurrentDispatcherQueueSafe();

    private static DispatcherQueue? GetCurrentDispatcherQueueSafe()
    {
        try
        {
            return DispatcherQueue.GetForCurrentThread();
        }
        catch
        {
            return null;
        }
    }
}
