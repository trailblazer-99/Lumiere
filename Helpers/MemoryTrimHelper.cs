using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LumiereMediaPlayer.Helpers;

public enum MemoryTrimTier
{
    /// <summary>No reclamation requested.</summary>
    None = 0,
    /// <summary>Routine navigation: prune expired TTL entries and dead weak refs only. Zero forced GC.</summary>
    Light = 1,
    /// <summary>Playback stop, backdrop switch, minimize, or manual cache clear: release thumbnails,
    /// inactive GPU targets, and trim warm caches; optional non-blocking Gen 1 GC only when elevated.</summary>
    Normal = 2,
    /// <summary>Sustained minimized idle or Critical pressure: drop strong caches, release all offscreen
    /// GPU targets, ask hidden WebView2s to target Low memory, single non-blocking Gen 2 GC (no LOH compact).</summary>
    Deep = 3
}

/// <summary>
/// Tiered real-memory reclamation coordinator.
/// By design (Option A), never calls EmptyWorkingSet — relies strictly on freeing real
/// managed, native, GPU, and WebView2 allocations for honest metrics and stutter-free restores.
/// </summary>
public static class MemoryTrimHelper
{
    private readonly record struct TrimRegistration(string Name, Action<MemoryTrimTier> Callback);

    private static readonly object s_registryLock = new();
    private static readonly List<TrimRegistration> s_trimActions = new();
    private static readonly object s_stateLock = new();
    private static int _isTrimming;
    private static MemoryTrimTier _pendingTier = MemoryTrimTier.None;
    private static long _lastLightTrimTickMs = long.MinValue;
    private static Action<MemoryTrimTier, long, long, double>? s_completedCallback;

    private const long LightTrimDebounceMs = 1500L;
    private const long Gen1GcHeapThresholdBytes = 128L * 1024L * 1024L;

    internal static void SetCompletedCallback(Action<MemoryTrimTier, long, long, double>? callback)
    {
        s_completedCallback = callback;
    }

    /// <summary>
    /// Registers a cache or subsystem to participate in tiered memory trims.
    /// Dispose the returned token to unregister symmetrically.
    /// </summary>
    public static IDisposable RegisterTrimAction(string name, Action<MemoryTrimTier> callback)
    {
        if (string.IsNullOrWhiteSpace(name) || callback == null)
        {
            return NullDisposable.Instance;
        }

        var entry = new TrimRegistration(name, callback);
        lock (s_registryLock)
        {
            s_trimActions.Add(entry);
        }

        return new RegistrationToken(entry);
    }

    public static void Trim(MemoryTrimTier tier, bool forceGcIfElevated = true)
    {
        if (tier == MemoryTrimTier.None)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        long beforeManaged = GC.GetTotalMemory(forceFullCollection: false);

        try
        {
            // 1. Core built-in helpers
            try
            {
                ImageBindHelper.TrimCaches(tier);
            }
            catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

            if (tier >= MemoryTrimTier.Normal)
            {
                try
                {
                    if (App.Services != null)
                    {
                        AppServices.Playback?.TrimThumbnailCache(0);
                    }
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                try
                {
                    TvShowHelper.InvalidateConsolidatedCache();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                try
                {
                    Services.UpdateService.CleanStaleUpdatePackages();
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }

                try
                {
                    AppIconHelper.ClearIconHandles(keepActive: true);
                }
                catch (Exception ex) { ExceptionTelemetry.LogSwallowed(ex); }
            }

            // 2. Registered subsystem callbacks (caches, Lumen GPU targets, WebView2 pools)
            TrimRegistration[] snapshot;
            lock (s_registryLock)
            {
                snapshot = s_trimActions.Count > 0 ? s_trimActions.ToArray() : Array.Empty<TrimRegistration>();
            }

            for (int i = 0; i < snapshot.Length; i++)
            {
                try
                {
                    snapshot[i].Callback(tier);
                }
                catch (Exception ex)
                {
                    ExceptionTelemetry.LogSwallowed(ex);
                }
            }

            // 3. Measured, non-blocking GC only when justified — zero EmptyWorkingSet
            if (tier == MemoryTrimTier.Deep)
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
            }
            else if (tier == MemoryTrimTier.Normal && forceGcIfElevated && beforeManaged >= Gen1GcHeapThresholdBytes)
            {
                GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
            }
        }
        catch (Exception ex)
        {
            ExceptionTelemetry.LogSwallowed(ex);
        }
        finally
        {
            sw.Stop();
            long afterManaged = GC.GetTotalMemory(forceFullCollection: false);
            try
            {
                s_completedCallback?.Invoke(tier, beforeManaged, afterManaged, sw.Elapsed.TotalMilliseconds);
            }
            catch (Exception ex)
            {
                ExceptionTelemetry.LogSwallowed(ex, isExpected: true);
            }
        }
    }

    public static void TrimAsync(MemoryTrimTier tier, int delayMs = 250)
    {
        if (tier == MemoryTrimTier.None)
        {
            return;
        }

        if (tier == MemoryTrimTier.Light)
        {
            long now = Environment.TickCount64;
            long prev = Volatile.Read(ref _lastLightTrimTickMs);
            if (prev != long.MinValue && (now - prev) < LightTrimDebounceMs)
            {
                return;
            }
            Volatile.Write(ref _lastLightTrimTickMs, now);
        }

        lock (s_stateLock)
        {
            if (tier > _pendingTier)
            {
                _pendingTier = tier;
            }
        }

        if (Interlocked.CompareExchange(ref _isTrimming, 1, 0) != 0)
        {
            return; // Coalesce — running worker will pick up the escalated tier
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                }

                while (true)
                {
                    MemoryTrimTier runTier;
                    lock (s_stateLock)
                    {
                        runTier = _pendingTier;
                        _pendingTier = MemoryTrimTier.None;
                    }

                    if (runTier == MemoryTrimTier.None)
                    {
                        break;
                    }

                    Trim(runTier);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[MemoryTrimHelper] error: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _isTrimming, 0);
                MemoryTrimTier leftover;
                lock (s_stateLock)
                {
                    leftover = _pendingTier;
                }
                if (leftover != MemoryTrimTier.None)
                {
                    TrimAsync(leftover, delayMs: 50);
                }
            }
        });
    }

    /// <summary>Legacy shim — delegates to tiered real reclamation (no EmptyWorkingSet).</summary>
    public static void TrimWorkingSet(bool deep = false)
        => Trim(deep ? MemoryTrimTier.Deep : MemoryTrimTier.Light);

    /// <summary>Legacy shim — delegates to tiered real reclamation (no EmptyWorkingSet).</summary>
    public static void TrimWorkingSetAsync(int delayMs = 350, bool deep = false)
        => TrimAsync(deep ? MemoryTrimTier.Deep : MemoryTrimTier.Light, delayMs);

    internal static void ClearCallbacksForTests()
    {
        lock (s_registryLock)
        {
            s_trimActions.Clear();
        }
        lock (s_stateLock)
        {
            _pendingTier = MemoryTrimTier.None;
        }
        Volatile.Write(ref _lastLightTrimTickMs, long.MinValue);
        s_completedCallback = null;
    }

    private sealed class RegistrationToken(TrimRegistration entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (s_registryLock)
            {
                s_trimActions.Remove(entry);
            }
        }
    }

    private sealed class NullDisposable : IDisposable
    {
        public static readonly NullDisposable Instance = new();
        public void Dispose() { }
    }
}
