using System;
using System.Collections.Generic;
using System.Linq;
using LumiereMediaPlayer.Helpers;

namespace LumiereMediaPlayer.Services.Diagnostics;

/// <summary>
/// Pure, headless-testable memory budget policy and linear regression leak detector.
/// Thresholds are soft diagnostic ceilings calibrated against live Release x64 baselines.
/// </summary>
public sealed record MemoryBudgetThresholds(
    long ElevatedPrivateBytes = 420L * 1024L * 1024L,
    long CriticalPrivateBytes = 900L * 1024L * 1024L,
    long ElevatedManagedHeapBytes = 180L * 1024L * 1024L,
    long CriticalManagedHeapBytes = 420L * 1024L * 1024L,
    long ElevatedGpuEstimateBytes = 180L * 1024L * 1024L,
    double LeakSlopeMbPerMin = 4.0,
    double MinLeakWindowMinutes = 5.0,
    int MinLeakSamples = 6,
    int MinMonotonicStepsForLeak = 4,
    double MinLeakNetDeltaMb = 25.0,
    double SystemHighLoadRatio = 0.88,
    double MinLeakPositiveStepRatio = 0.60);

public readonly record struct MemoryPolicyEvaluation(
    MemoryAlertLevel AlertLevel,
    MemoryTrimTier RecommendedTrim,
    double PrivateSlopeMbPerMin,
    double ManagedSlopeMbPerMin,
    double WindowMinutes,
    string Summary);

public static class MemoryBudgetPolicy
{
    public static MemoryBudgetThresholds Default { get; } = new();

    public static MemoryPolicyEvaluation Evaluate(
        IReadOnlyList<MemorySnapshot> samples,
        MemoryBudgetThresholds? thresholds = null)
    {
        var t = thresholds ?? Default;
        if (samples == null || samples.Count == 0)
        {
            return new MemoryPolicyEvaluation(MemoryAlertLevel.Healthy, MemoryTrimTier.None, 0.0, 0.0, 0.0, "No samples recorded yet.");
        }

        MemorySnapshot latest = samples[^1];
        double windowMinutes = samples.Count >= 2
            ? Math.Max(0.0, (latest.TimestampUtc - samples[0].TimestampUtc).TotalMinutes)
            : 0.0;

        double privateSlope = ComputeSlopeMbPerMin(samples, static s => s.PrivateBytes);
        double managedSlope = ComputeSlopeMbPerMin(samples, static s => s.ManagedHeapBytes);
        double netPrivateDeltaMb = samples.Count >= 2
            ? (latest.PrivateBytes - samples[0].PrivateBytes) / (1024.0 * 1024.0)
            : 0.0;

        bool systemUnderPressure = latest.HighMemoryLoadThresholdBytes > 0 &&
            (latest.MemoryLoadBytes > 0
                ? latest.MemoryLoadBytes >= latest.HighMemoryLoadThresholdBytes
                : latest.TotalAvailableMemoryBytes > 0 &&
                  latest.TotalCommittedBytes >= (long)(latest.TotalAvailableMemoryBytes * t.SystemHighLoadRatio));

        if (latest.PrivateBytes >= t.CriticalPrivateBytes ||
            latest.ManagedHeapBytes >= t.CriticalManagedHeapBytes ||
            systemUnderPressure)
        {
            string reason = systemUnderPressure
                ? "System memory load threshold exceeded"
                : latest.PrivateBytes >= t.CriticalPrivateBytes
                    ? $"Private bytes {latest.PrivateMb:F1} MB >= critical {t.CriticalPrivateBytes / (1024.0 * 1024.0):F0} MB"
                    : $"Managed heap {latest.ManagedHeapMb:F1} MB >= critical {t.CriticalManagedHeapBytes / (1024.0 * 1024.0):F0} MB";
            return new MemoryPolicyEvaluation(MemoryAlertLevel.Critical, MemoryTrimTier.Deep, privateSlope, managedSlope, windowMinutes, reason);
        }

        // Evaluate sustained leak on trailing steady-state window (excluding initial Startup ramp when enough history exists).
        IReadOnlyList<MemorySnapshot> leakWindow = SelectSteadyStateLeakWindow(samples, t);
        double leakWindowMinutes = leakWindow.Count >= 2
            ? Math.Max(0.0, (leakWindow[^1].TimestampUtc - leakWindow[0].TimestampUtc).TotalMinutes)
            : 0.0;
        double leakNetDeltaMb = leakWindow.Count >= 2
            ? (leakWindow[^1].PrivateBytes - leakWindow[0].PrivateBytes) / (1024.0 * 1024.0)
            : 0.0;
        double leakPrivateSlope = ComputeSlopeMbPerMin(leakWindow, static s => s.PrivateBytes);
        double leakManagedSlope = ComputeSlopeMbPerMin(leakWindow, static s => s.ManagedHeapBytes);
        int leakPositiveSteps = CountPositiveSteps(leakWindow);
        int leakTotalSteps = Math.Max(1, leakWindow.Count - 1);

        bool isMonotonicLeak = leakWindow.Count >= t.MinLeakSamples &&
            leakWindowMinutes >= t.MinLeakWindowMinutes &&
            leakNetDeltaMb >= t.MinLeakNetDeltaMb &&
            leakPrivateSlope >= t.LeakSlopeMbPerMin &&
            leakPositiveSteps >= t.MinMonotonicStepsForLeak &&
            (leakPositiveSteps / (double)leakTotalSteps) >= t.MinLeakPositiveStepRatio;

        if (isMonotonicLeak)
        {
            return new MemoryPolicyEvaluation(
                MemoryAlertLevel.LeakSuspect,
                MemoryTrimTier.Normal,
                leakPrivateSlope,
                leakManagedSlope,
                leakWindowMinutes,
                $"Sustained growth +{leakNetDeltaMb:F1} MB over {leakWindowMinutes:F1} min (private {leakPrivateSlope:F2} MB/min, managed {leakManagedSlope:F2} MB/min)");
        }

        if (latest.PrivateBytes >= t.ElevatedPrivateBytes ||
            latest.ManagedHeapBytes >= t.ElevatedManagedHeapBytes ||
            latest.EstimatedGpuBytes >= t.ElevatedGpuEstimateBytes)
        {
            return new MemoryPolicyEvaluation(
                MemoryAlertLevel.Elevated,
                MemoryTrimTier.Normal,
                privateSlope,
                managedSlope,
                windowMinutes,
                $"Elevated footprint (private {latest.PrivateMb:F1} MB, managed {latest.ManagedHeapMb:F1} MB, GPU est. {latest.EstimatedGpuMb:F1} MB)");
        }

        return new MemoryPolicyEvaluation(
            MemoryAlertLevel.Healthy,
            MemoryTrimTier.None,
            privateSlope,
            managedSlope,
            windowMinutes,
            $"Within budget (private {latest.PrivateMb:F1} MB, managed {latest.ManagedHeapMb:F1} MB, GPU est. {latest.EstimatedGpuMb:F1} MB)");
    }

    public static MemoryTrendReport BuildTrendReport(
        IReadOnlyList<MemorySnapshot> samples,
        long peakPrivateBytes,
        MemoryBudgetThresholds? thresholds = null)
    {
        var eval = Evaluate(samples, thresholds);
        if (samples == null || samples.Count == 0)
        {
            return new MemoryTrendReport(0, 0.0, 0, 0, peakPrivateBytes, 0.0, 0.0, 0, 0, 0, eval.AlertLevel, eval.Summary, Array.Empty<MemorySubsystemStats>());
        }

        MemorySnapshot first = samples[0];
        MemorySnapshot latest = samples[^1];
        var topSubsystems = latest.Subsystems
            .OrderByDescending(s => s.EstimatedBytes)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .Take(12)
            .ToArray();

        return new MemoryTrendReport(
            samples.Count,
            Math.Round(eval.WindowMinutes, 2),
            first.PrivateBytes,
            latest.PrivateBytes,
            Math.Max(peakPrivateBytes, latest.PrivateBytes),
            Math.Round(eval.PrivateSlopeMbPerMin, 3),
            Math.Round(eval.ManagedSlopeMbPerMin, 3),
            latest.EstimatedGpuBytes,
            latest.WebView2PrivateBytes,
            latest.WebView2ProcessCount,
            eval.AlertLevel,
            eval.Summary,
            topSubsystems);
    }

    public static bool ShouldAutoTrim(
        MemoryPolicyEvaluation evaluation,
        DateTimeOffset nowUtc,
        DateTimeOffset lastAutoTrimUtc,
        TimeSpan normalCooldown,
        TimeSpan deepCooldown)
    {
        if (evaluation.RecommendedTrim == MemoryTrimTier.None)
        {
            return false;
        }

        TimeSpan elapsed = nowUtc - lastAutoTrimUtc;
        if (evaluation.RecommendedTrim == MemoryTrimTier.Deep)
        {
            return elapsed >= deepCooldown;
        }

        return elapsed >= normalCooldown;
    }

    public static double ComputeSlopeMbPerMin(IReadOnlyList<MemorySnapshot> samples, Func<MemorySnapshot, long> selector)
    {
        if (samples == null || samples.Count < 3)
        {
            return 0.0;
        }

        DateTimeOffset t0 = samples[0].TimestampUtc;
        if ((samples[^1].TimestampUtc - t0).TotalMinutes < 1.0)
        {
            return 0.0;
        }
        int n = samples.Count;
        double sumX = 0.0;
        double sumY = 0.0;
        double sumXX = 0.0;
        double sumXY = 0.0;

        for (int i = 0; i < n; i++)
        {
            double x = (samples[i].TimestampUtc - t0).TotalMinutes;
            double y = selector(samples[i]) / (1024.0 * 1024.0);
            sumX += x;
            sumY += y;
            sumXX += x * x;
            sumXY += x * y;
        }

        double denom = (n * sumXX) - (sumX * sumX);
        if (Math.Abs(denom) < 1e-9)
        {
            return 0.0;
        }

        return ((n * sumXY) - (sumX * sumY)) / denom;
    }

    private static IReadOnlyList<MemorySnapshot> SelectSteadyStateLeakWindow(IReadOnlyList<MemorySnapshot> samples, MemoryBudgetThresholds t)
    {
        if (samples.Count <= t.MinLeakSamples)
        {
            return samples;
        }

        int startIdx = 0;
        if (string.Equals(samples[0].Reason, "Startup", StringComparison.OrdinalIgnoreCase))
        {
            DateTimeOffset cutoff = samples[0].TimestampUtc.AddMinutes(2.0);
            int candidate = 1;
            while (candidate < samples.Count && samples[candidate].TimestampUtc < cutoff)
            {
                candidate++;
            }
            if ((samples.Count - candidate) >= t.MinLeakSamples &&
                (samples[^1].TimestampUtc - samples[candidate].TimestampUtc).TotalMinutes >= t.MinLeakWindowMinutes)
            {
                startIdx = candidate;
            }
        }

        if (startIdx == 0)
        {
            return samples;
        }

        var slice = new MemorySnapshot[samples.Count - startIdx];
        for (int i = 0; i < slice.Length; i++)
        {
            slice[i] = samples[startIdx + i];
        }
        return slice;
    }

    private static int CountPositiveSteps(IReadOnlyList<MemorySnapshot> samples)
    {
        int positive = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            // Ignore tiny < 0.5 MB GC jitter when evaluating monotonic growth.
            if (samples[i].PrivateBytes - samples[i - 1].PrivateBytes >= 512L * 1024L)
            {
                positive++;
            }
        }
        return positive;
    }
}
