using System;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Services;

/// <summary>
/// Abstraction over UI thread dispatcher queue for pure MVVM decoupling and headless unit testability.
/// </summary>
public interface IUiDispatcherQueue
{
    /// <summary>Gets a value indicating whether the current thread is the UI thread.</summary>
    bool HasThreadAccess { get; }

    /// <summary>Enqueues an action on the UI thread without awaiting completion.</summary>
    bool TryEnqueue(Action action);

    /// <summary>Enqueues an action on the UI thread and awaits its execution.</summary>
    Task EnqueueAsync(Action action);

    /// <summary>Enqueues a function on the UI thread and awaits its return value.</summary>
    Task<T> EnqueueAsync<T>(Func<T> func);

    /// <summary>Enqueues an asynchronous function on the UI thread and awaits its return value.</summary>
    Task<T> EnqueueAsync<T>(Func<Task<T>> asyncFunc);
}
