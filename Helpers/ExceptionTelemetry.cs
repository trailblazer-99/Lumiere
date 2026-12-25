using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using LumiereMediaPlayer.Services.Diagnostics;
using Microsoft.Extensions.Logging;

namespace LumiereMediaPlayer.Helpers;

/// <summary>
/// Thread-safe, per-call-site rate-limited telemetry for non-fatal caught exceptions.
/// Replaces silent empty <c>catch {}</c> blocks without flooding <c>debug.log</c> on hot paths.
/// </summary>
public static class ExceptionTelemetry
{
    public readonly record struct ExceptionCounterSnapshot(
        string CallSite,
        long TotalCount,
        long SuppressedCount,
        string LastExceptionType,
        string LastMessage,
        DateTimeOffset LastSeenUtc);

    private sealed class CounterEntry
    {
        public readonly object Sync = new();
        public long TotalCount;
        public long SuppressedSinceLastLog;
        public long TotalSuppressed;
        public long LastLogTicksMs = long.MinValue;
        public string LastExceptionType = string.Empty;
        public string LastMessage = string.Empty;
        public DateTimeOffset LastSeenUtc;
    }

    private const int MaxTrackedCallSites = 512;
    private static readonly TimeSpan DefaultThrottleWindow = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<string, CounterEntry> s_counters = new(StringComparer.Ordinal);
    private static Func<long> s_clockMs = () => Environment.TickCount64;
    private static TimeSpan s_throttleWindow = DefaultThrottleWindow;

    public static void LogSwallowed(
        Exception ex,
        ILogger? logger = null,
        bool isExpected = false,
        [CallerMemberName] string memberName = "",
        [CallerFilePath] string filePath = "",
        [CallerLineNumber] int lineNumber = 0)
    {
        if (ex == null)
        {
            return;
        }

        string file = string.IsNullOrEmpty(filePath) ? "Unknown" : Path.GetFileName(filePath);
        string callSite = $"{file}:{lineNumber} ({memberName})";
        bool suppressLog = isExpected || ex is OperationCanceledException;

        var entry = GetOrCreateEntry(callSite);
        long suppressedToReport = 0;
        bool shouldEmit = false;
        long nowMs = s_clockMs();

        lock (entry.Sync)
        {
            entry.TotalCount++;
            entry.LastExceptionType = ex.GetType().Name;
            entry.LastMessage = ex.Message ?? string.Empty;
            entry.LastSeenUtc = DateTimeOffset.UtcNow;

            if (suppressLog)
            {
                entry.TotalSuppressed++;
                return;
            }

            long windowMs = (long)s_throttleWindow.TotalMilliseconds;
            if (entry.LastLogTicksMs == long.MinValue || (nowMs - entry.LastLogTicksMs) >= windowMs)
            {
                suppressedToReport = entry.SuppressedSinceLastLog;
                entry.SuppressedSinceLastLog = 0;
                entry.LastLogTicksMs = nowMs;
                shouldEmit = true;
            }
            else
            {
                entry.SuppressedSinceLastLog++;
                entry.TotalSuppressed++;
            }
        }

        if (!shouldEmit)
        {
            return;
        }

        string suffix = suppressedToReport > 0 ? $" (+{suppressedToReport} suppressed)" : string.Empty;
        string msg = $"[Swallowed] {callSite}: {ex.GetType().Name}: {ex.Message}{suffix}";
        Debug.WriteLine(msg);

        if (logger != null)
        {
            logger.LogWarning("{CallSite}: {ExceptionType}: {Message}{Suffix}", callSite, ex.GetType().Name, ex.Message, suffix);
        }
        else
        {
            LumiereDiagnosticsLogger.Log(msg);
        }
    }

    public static IReadOnlyList<ExceptionCounterSnapshot> GetTopCounters(int maxCount = 25)
    {
        if (maxCount <= 0)
        {
            return Array.Empty<ExceptionCounterSnapshot>();
        }

        var list = new List<ExceptionCounterSnapshot>(s_counters.Count);
        foreach (var kvp in s_counters)
        {
            var entry = kvp.Value;
            lock (entry.Sync)
            {
                list.Add(new ExceptionCounterSnapshot(
                    kvp.Key,
                    entry.TotalCount,
                    entry.TotalSuppressed,
                    entry.LastExceptionType,
                    entry.LastMessage,
                    entry.LastSeenUtc));
            }
        }

        return list
            .OrderByDescending(c => c.TotalCount)
            .ThenBy(c => c.CallSite, StringComparer.Ordinal)
            .Take(maxCount)
            .ToList();
    }

    private static CounterEntry GetOrCreateEntry(string callSite)
    {
        if (s_counters.TryGetValue(callSite, out var existing))
        {
            return existing;
        }

        if (s_counters.Count >= MaxTrackedCallSites)
        {
            // Keep memory strictly bounded; reuse an overflow bucket.
            return s_counters.GetOrAdd("<overflow>", static _ => new CounterEntry());
        }

        return s_counters.GetOrAdd(callSite, static _ => new CounterEntry());
    }

    internal static void ConfigureForTests(Func<long>? clockMs, TimeSpan? throttleWindow)
    {
        s_counters.Clear();
        s_clockMs = clockMs ?? (() => Environment.TickCount64);
        s_throttleWindow = throttleWindow ?? DefaultThrottleWindow;
    }

    internal static void ResetForTests()
    {
        ConfigureForTests(null, null);
    }
}
