using System;
using System.Collections.Generic;

namespace LumiereMediaPlayer.Services.Diagnostics;

/// <summary>
/// Bounded point-in-time memory breakdown reported by a single subsystem (cache, GPU pool, service).
/// </summary>
public readonly record struct MemorySubsystemStats(
    string Name,
    long EstimatedBytes,
    int ItemCount,
    string? Detail = null);

public enum MemoryAlertLevel
{
    Healthy,
    Elevated,
    LeakSuspect,
    Critical
}

/// <summary>
/// Immutable point-in-time memory snapshot spanning all 4 Lumière memory budgets:
/// Managed (.NET GC), Native/Process/Handles, GPU (reported subsystem estimates),
/// and Child WebView2 processes. Contains zero PII or local file paths.
/// </summary>
public sealed record MemorySnapshot(
    DateTimeOffset TimestampUtc,
    string Reason,
    long PrivateBytes,
    long WorkingSetBytes,
    long PeakWorkingSetBytes,
    long PagedMemoryBytes,
    int ThreadCount,
    int HandleCount,
    int UserObjects,
    int GdiObjects,
    long ManagedHeapBytes,
    long TotalCommittedBytes,
    long FragmentedBytes,
    long TotalAvailableMemoryBytes,
    long HighMemoryLoadThresholdBytes,
    int Gen0Collections,
    int Gen1Collections,
    int Gen2Collections,
    double PauseTimePercentage,
    long LohSizeBytes,
    long PohSizeBytes,
    int WebView2ProcessCount,
    long WebView2PrivateBytes,
    long WebView2WorkingSetBytes,
    long EstimatedGpuBytes,
    IReadOnlyList<MemorySubsystemStats> Subsystems,
    long LohFragmentedBytes = 0,
    long MemoryLoadBytes = 0)
{
    public double PrivateMb => PrivateBytes / (1024.0 * 1024.0);
    public double WorkingSetMb => WorkingSetBytes / (1024.0 * 1024.0);
    public double ManagedHeapMb => ManagedHeapBytes / (1024.0 * 1024.0);
    public double EstimatedGpuMb => EstimatedGpuBytes / (1024.0 * 1024.0);
    public double WebView2PrivateMb => WebView2PrivateBytes / (1024.0 * 1024.0);
    public double LohFragmentedMb => LohFragmentedBytes / (1024.0 * 1024.0);
    public double MemoryLoadMb => MemoryLoadBytes / (1024.0 * 1024.0);
}

public sealed record MemoryTrendReport(
    int SampleCount,
    double WindowMinutes,
    long StartPrivateBytes,
    long CurrentPrivateBytes,
    long PeakPrivateBytes,
    double PrivateSlopeMbPerMin,
    double ManagedSlopeMbPerMin,
    long EstimatedGpuBytes,
    long WebView2PrivateBytes,
    int WebView2ProcessCount,
    MemoryAlertLevel AlertLevel,
    string Reason,
    IReadOnlyList<MemorySubsystemStats> TopSubsystems);
